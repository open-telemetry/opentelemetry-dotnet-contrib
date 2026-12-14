// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.ServiceModel;
using System.ServiceModel.Channels;
using System.Xml;
using OpenTelemetry.Context;
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Instrumentation.Wcf.Implementation;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.Wcf.Tests;

[Collection("WCF")]
public class InstrumentedChannelAsyncCallbackTests
{
    private const string RuntimeContextSlotTypeVariable = "OTEL_WCF_TEST_CONTEXT_SLOT_TYPE";

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void UnavailableRequestSuppressionPreservesApplicationScopeAndExport(bool completeInCallback, bool suppressDispatcher)
    {
        using var callerScope = SuppressInstrumentationScope.Begin(false);
        var callerContext = ClientChannelExecutionContext.Capture();
        var suppressionValues = ClientChannelExecutionContext.CreateExplicitSuppressionValues(
            _ => throw new NotSupportedException("The SDK suppression value cannot be cloned."));
        Assert.Null(suppressionValues);
        Assert.False(Sdk.SuppressInstrumentation);

        var exported = new List<Activity>();
        using var provider = Sdk.CreateTracerProviderBuilder()
            .AddSource(WcfInstrumentationActivitySource.ActivitySource.Name)
            .AddInMemoryExporter(exported)
            .Build();
        using var activity = WcfInstrumentationActivitySource.ActivitySource.StartActivity(WcfInstrumentationActivitySource.OutgoingRequestActivityName);
        Assert.NotNull(activity);

        var state = new RequestTelemetryState(suppressionValues)
        {
            Activity = activity,
            IsOneWay = true,
        };
        state.EnterContext();

        using var dispatcherScope = suppressDispatcher ? SuppressInstrumentationScope.Begin() : null;
        var dispatcherValue = ClientChannelExecutionContext.GetSuppressionValue();
        if (completeInCallback)
        {
            var callback = AsyncResultWithTelemetryState.GetAsyncCallback(
                _ => Complete(), state, callerContext, new ClientChannelExecutionContext.BeginInvocation());
            Assert.NotNull(callback);
            var result = new FakeAsyncResult(asyncState: null);
            using var waitHandle = result.AsyncWaitHandle;
            callback(result);
        }
        else
        {
            Complete();
        }

        Assert.True(activity.IsStopped);
        Assert.Equal(suppressDispatcher, Sdk.SuppressInstrumentation);
        Assert.Same(dispatcherValue, ClientChannelExecutionContext.GetSuppressionValue());
        if (suppressDispatcher)
        {
            Assert.Empty(exported);
        }
        else
        {
            Assert.Same(activity, Assert.Single(exported));
        }

        void Complete()
        {
            Assert.Equal(suppressDispatcher, Sdk.SuppressInstrumentation);
            ClientChannelInstrumentation.AfterRequestCompleted(reply: null, state);
        }
    }

    [Fact]
    public void BeginRequest_CleansUpTelemetryWhenInnerBeginRequestThrows()
    {
        var stoppedActivities = new List<Activity>();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = stoppedActivities.Add,
        };
        ActivitySource.AddActivityListener(activityListener);

        WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions();

        try
        {
            var inner = new RecordingRequestChannel
            {
                BeginRequestException = new InvalidOperationException("BeginRequest failed."),
            };
            var channel = (IRequestChannel)new InstrumentedRequestChannel(inner);

            using var message = Message.CreateMessage(MessageVersion.Soap11, "urn:test");
            var exception = Assert.Throws<InvalidOperationException>(() => channel.BeginRequest(message, callback: null, state: null));

            Assert.Same(inner.BeginRequestException, exception);
            Assert.Equal(ActivityStatusCode.Error, Assert.Single(stoppedActivities).Status);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void PropagationFailureStopsTelemetryAndPreservesCallerContext(bool duplex, bool asynchronous)
    {
        var originalOptions = WcfInstrumentationActivitySource.Options;
        var originalPropagator = Propagators.DefaultTextMapPropagator;
        var stoppedActivities = new List<Activity>();
        using var listener = ListenToRecordedWcfStops(stoppedActivities);
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .SetSampler(new AlwaysOnSampler())
            .AddWcfInstrumentation()
            .Build();

        try
        {
            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };
            var propagationException = new InvalidOperationException("Propagation failed.");
            Sdk.SetDefaultTextMapPropagator(new ThrowingInjectPropagator(propagationException));

            using var request = CreateTwoWayRequest();
            using var caller = new Activity("Caller").Start();
            using var suppression = SuppressInstrumentationScope.Begin(false);
            var callerSuppression = RuntimeContext.GetValue(ClientChannelExecutionContext.SuppressionSlotName);
            var transportInvoked = false;
            Action invoke;

            if (duplex)
            {
                var inner = new RecordingDuplexChannel
                {
                    OnSend = () => transportInvoked = true,
                    OnBeginSend = (_, _) => transportInvoked = true,
                };
                var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(30));
                invoke = asynchronous
                    ? () => channel.BeginSend(request, callback: null, state: null)
                    : () => channel.Send(request);
            }
            else
            {
                var inner = new RecordingRequestChannel
                {
                    OnRequest = () => transportInvoked = true,
                    OnBeginRequest = (_, _) => transportInvoked = true,
                };
                var channel = (IRequestChannel)new InstrumentedRequestChannel(inner);
                invoke = asynchronous
                    ? () => channel.BeginRequest(request, callback: null, state: null)
                    : () =>
                    {
                        using var reply = channel.Request(request);
                    };
            }

            using (ExecutionContext.SuppressFlow())
            {
                Assert.Same(propagationException, Assert.Throws<InvalidOperationException>(invoke));
                Assert.False(transportInvoked);
                Assert.Same(caller, Activity.Current);
                Assert.Same(callerSuppression, RuntimeContext.GetValue(ClientChannelExecutionContext.SuppressionSlotName));
                Assert.False(Sdk.SuppressInstrumentation);
                Assert.True(ExecutionContext.IsFlowSuppressed());
                Assert.Equal(ActivityStatusCode.Error, Assert.Single(stoppedActivities).Status);
            }
        }
        finally
        {
            Sdk.SetDefaultTextMapPropagator(originalPropagator);
            WcfInstrumentationActivitySource.Options = originalOptions;
        }
    }

    [Fact]
    public void BeginRequest_AllowsNullAsyncCallback()
    {
        var inner = new RecordingRequestChannel();
        var channel = (IRequestChannel)new InstrumentedRequestChannel(inner);
        var state = new object();

        var asyncResult = channel.BeginRequest(
            Message.CreateMessage(MessageVersion.Soap11, "urn:test"),
            callback: null,
            state);

        Assert.NotNull(asyncResult);
        Assert.NotNull(inner.LastBeginRequestArgs);
        Assert.Null(inner.LastBeginRequestArgs[1]);
        Assert.Same(state, inner.LastBeginRequestArgs[2]);
    }

    [Fact]
    public void BeginRequest_AllowsSuppressedExecutionContextFlow()
    {
        var inner = new RecordingRequestChannel();
        var channel = (IRequestChannel)new InstrumentedRequestChannel(inner);
        var state = new object();

        using (ExecutionContext.SuppressFlow())
        {
            var asyncResult = channel.BeginRequest(
                Message.CreateMessage(MessageVersion.Soap11, "urn:test"),
                callback: null,
                state);

            Assert.NotNull(asyncResult);
        }

        Assert.NotNull(inner.LastBeginRequestArgs);
        Assert.Null(inner.LastBeginRequestArgs[1]);
        Assert.Same(state, inner.LastBeginRequestArgs[2]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BeginRequest_FailurePreservesCallerContextWhenExecutionContextFlowIsSuppressed(bool sampled)
    {
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .SetSampler(sampled ? new AlwaysOnSampler() : new AlwaysOffSampler())
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();

            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

            var inner = new RecordingRequestChannel { BeginRequestException = new InvalidOperationException("Begin failed.") };
            var channel = (IRequestChannel)new InstrumentedRequestChannel(inner);
            using var request = Message.CreateMessage(MessageVersion.Soap11, "urn:test");
            using var current = new Activity("Current").Start();

            using (ExecutionContext.SuppressFlow())
            {
                Assert.Throws<InvalidOperationException>(() => channel.BeginRequest(request, callback: null, state: null));

                Assert.Same(current, Activity.Current);
                Assert.False(Sdk.SuppressInstrumentation);
                Assert.True(ExecutionContext.IsFlowSuppressed());
            }

            Assert.Equal(sampled ? 1 : 0, stoppedActivities.Count);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    public void EndRequest_PreservesUnrelatedCallerContext(bool sampled, bool fails, bool suppressFlow)
    {
        try
        {
            var stoppedActivities = new List<Activity>();
            var exportedActivities = new List<Activity>();
            using var listener = ListenToRecordedWcfStops(stoppedActivities);
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .SetSampler(sampled ? new AlwaysOnSampler() : new AlwaysOffSampler())
                .AddInMemoryExporter(exportedActivities)
                .AddWcfInstrumentation()
                .Build();

            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

            var inner = new RecordingRequestChannel
            {
                EndRequestException = fails ? new TimeoutException("End failed.") : null,
            };
            var channel = (IRequestChannel)new InstrumentedRequestChannel(inner);
            using var request = Message.CreateMessage(MessageVersion.Soap11, "urn:test");
            var result = channel.BeginRequest(request, callback: null, state: null);

            using var current = new Activity("Current").Start();
            using var suppression = SuppressInstrumentationScope.Begin();

            void Complete()
            {
                if (fails)
                {
                    Assert.Throws<TimeoutException>(() => channel.EndRequest(result));
                }
                else
                {
                    using var reply = channel.EndRequest(result);
                }
            }

            if (suppressFlow)
            {
                using (ExecutionContext.SuppressFlow())
                {
                    Complete();
                    Assert.True(ExecutionContext.IsFlowSuppressed());
                }
            }
            else
            {
                Complete();
            }

            Assert.Same(current, Activity.Current);
            Assert.True(Sdk.SuppressInstrumentation);
            Assert.Empty(exportedActivities);
            Assert.Equal(sampled ? 1 : 0, stoppedActivities.Count);
            if (sampled)
            {
                Assert.Equal(fails ? ActivityStatusCode.Error : ActivityStatusCode.Unset, stoppedActivities[0].Status);
            }
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task EndRequest_InlineCallbackRestoresRequestContext(bool sampled, bool suppressFlow)
    {
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .SetSampler(sampled ? new AlwaysOnSampler() : new AlwaysOffSampler())
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();

            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

            using var queuedWorkGate = new ManualResetEventSlim();
            Activity? innerActivityAfterCallback = null;
            var innerSuppressionAfterCallback = false;
            Task<(Activity?, bool)>? queuedWork = null;
            var inner = new RecordingRequestChannel
            {
                OnBeginRequest = (callback, result) =>
                {
                    callback?.Invoke(result);
                    innerActivityAfterCallback = Activity.Current;
                    innerSuppressionAfterCallback = Sdk.SuppressInstrumentation;
                    queuedWork = Task.Run(
                        () =>
                        {
                            Assert.True(queuedWorkGate.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
                            return (Activity.Current, Sdk.SuppressInstrumentation);
                        },
                        TestContext.Current.CancellationToken);
                },
            };
            var channel = (IRequestChannel)new InstrumentedRequestChannel(inner);
            using var request = Message.CreateMessage(MessageVersion.Soap11, "urn:test");
            using var parent = new Activity("Parent").Start();
            var callbackInvoked = false;

            void Begin() => _ = channel.BeginRequest(
                request,
                result =>
                {
                    callbackInvoked = true;
                    Assert.Same(parent, Activity.Current);
                    Assert.False(Sdk.SuppressInstrumentation);
                    using var reply = channel.EndRequest(result);
                    Assert.Same(parent, Activity.Current);
                    Assert.False(Sdk.SuppressInstrumentation);
                },
                state: null);

            if (suppressFlow)
            {
                using (ExecutionContext.SuppressFlow())
                {
                    Begin();
                    Assert.True(ExecutionContext.IsFlowSuppressed());
                }
            }
            else
            {
                Begin();
            }

            Assert.True(callbackInvoked);
            Assert.Same(parent, Activity.Current);
            Assert.False(Sdk.SuppressInstrumentation);
            Assert.Equal(sampled ? 1 : 0, stoppedActivities.Count);
            Assert.Same(parent, innerActivityAfterCallback);
            Assert.False(innerSuppressionAfterCallback);

            queuedWorkGate.Set();
            Assert.NotNull(queuedWork);
            var completed = await Task.WhenAny(
                queuedWork,
                Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            Assert.Same(queuedWork, completed);
            var queuedContext = await queuedWork;
            Assert.Same(suppressFlow ? null : parent, queuedContext.Item1);
            Assert.False(queuedContext.Item2);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task EndRequest_ForeignCallbackDuringBeginCompletesOnce(bool sampled, bool suppressFlow)
    {
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .SetSampler(sampled ? new AlwaysOnSampler() : new AlwaysOffSampler())
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();

            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

            using var queuedWorkGate = new ManualResetEventSlim();
            Activity? workerActivityAfterCallback = null;
            var workerSuppressionAfterCallback = false;
            Task<(Activity?, bool)>? queuedWork = null;
            var inner = new RecordingRequestChannel
            {
                OnBeginRequest = (callback, result) => InvokeCallbackOnWorker(callback, result, () =>
                {
                    workerActivityAfterCallback = Activity.Current;
                    workerSuppressionAfterCallback = Sdk.SuppressInstrumentation;
                    queuedWork = Task.Run(
                        () =>
                        {
                            Assert.True(queuedWorkGate.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
                            return (Activity.Current, Sdk.SuppressInstrumentation);
                        },
                        TestContext.Current.CancellationToken);
                }),
            };
            var channel = (IRequestChannel)new InstrumentedRequestChannel(inner);
            using var request = Message.CreateMessage(MessageVersion.Soap11, "urn:test");
            using var parent = new Activity("Parent").Start();
            var callbackInvoked = false;

            void Begin() => _ = channel.BeginRequest(
                request,
                result =>
                {
                    callbackInvoked = true;
                    Assert.Same(suppressFlow ? null : parent, Activity.Current);
                    Assert.False(Sdk.SuppressInstrumentation);
                    using var reply = channel.EndRequest(result);
                },
                state: null);

            if (suppressFlow)
            {
                using (ExecutionContext.SuppressFlow())
                {
                    Begin();
                }
            }
            else
            {
                Begin();
            }

            Assert.True(callbackInvoked);
            Assert.Same(parent, Activity.Current);
            Assert.False(Sdk.SuppressInstrumentation);
            Assert.Equal(sampled ? 1 : 0, stoppedActivities.Count);
            Assert.Same(suppressFlow ? null : parent, workerActivityAfterCallback);
            Assert.False(workerSuppressionAfterCallback);

            queuedWorkGate.Set();
            Assert.NotNull(queuedWork);
            var completed = await Task.WhenAny(
                queuedWork,
                Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            Assert.Same(queuedWork, completed);
            var queuedContext = await queuedWork;
            Assert.Same(suppressFlow ? null : parent, queuedContext.Item1);
            Assert.False(queuedContext.Item2);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Fact]
    public void EndRequest_ForeignCallbackRecognizesRequestAfterInnerChangesActivity()
    {
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .SetSampler(new AlwaysOnSampler())
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();

            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

            using var innerActivity = new Activity("Inner");
            var inner = new RecordingRequestChannel
            {
                OnEndRequest = _ =>
                {
                    Assert.Same(innerActivity, Activity.Current);
                    Assert.True(Sdk.SuppressInstrumentation);
                    Activity.Current = null;
                },
                OnBeginRequest = (callback, result) => InvokeCallbackOnWorker(
                    callback,
                    result,
                    beforeCallback: () => innerActivity.Start(),
                    afterCallback: () =>
                    {
                        Assert.Same(innerActivity, Activity.Current);
                        Assert.False(Sdk.SuppressInstrumentation);
                    }),
            };
            var channel = (IRequestChannel)new InstrumentedRequestChannel(inner);
            using var request = Message.CreateMessage(MessageVersion.Soap11, "urn:test");
            using var parent = new Activity("Parent").Start();

            _ = channel.BeginRequest(
                request,
                result =>
                {
                    Assert.Same(parent, Activity.Current);
                    using var reply = channel.EndRequest(result);
                    Assert.Same(parent, Activity.Current);
                    Assert.False(Sdk.SuppressInstrumentation);
                },
                state: null);

            Assert.Same(parent, Activity.Current);
            Assert.False(Sdk.SuppressInstrumentation);
            Assert.Single(stoppedActivities);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EndRequest_ForeignCallbackCanCompleteAfterBeginReturns(bool sampled)
    {
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .SetSampler(sampled ? new AlwaysOnSampler() : new AlwaysOffSampler())
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();

            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

            using var callbackEntered = new ManualResetEventSlim();
            using var allowCompletion = new ManualResetEventSlim();
            Task? callbackTask = null;
            Activity? workerActivityAfterCallback = null;
            var workerSuppressionAfterCallback = false;
            var inner = new RecordingRequestChannel
            {
                OnBeginRequest = (callback, result) =>
                {
                    var initiatingThreadId = Environment.CurrentManagedThreadId;
                    callbackTask = Task.Run(
                        () =>
                        {
                            Assert.NotEqual(initiatingThreadId, Environment.CurrentManagedThreadId);
                            callback?.Invoke(result);
                            workerActivityAfterCallback = Activity.Current;
                            workerSuppressionAfterCallback = Sdk.SuppressInstrumentation;
                        },
                        TestContext.Current.CancellationToken);
                    Assert.True(callbackEntered.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
                },
            };
            var channel = (IRequestChannel)new InstrumentedRequestChannel(inner);
            using var request = Message.CreateMessage(MessageVersion.Soap11, "urn:test");
            using var parent = new Activity("Parent").Start();

            var result = channel.BeginRequest(
                request,
                callbackResult =>
                {
                    callbackEntered.Set();
                    Assert.True(allowCompletion.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
                    using var reply = channel.EndRequest(callbackResult);
                },
                state: null);

            Assert.NotNull(result);
            allowCompletion.Set();
            Assert.NotNull(callbackTask);
            var completed = await Task.WhenAny(
                callbackTask,
                Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            Assert.Same(callbackTask, completed);
            await callbackTask;

            Assert.Same(parent, workerActivityAfterCallback);
            Assert.False(workerSuppressionAfterCallback);
            Assert.Same(parent, Activity.Current);
            Assert.False(Sdk.SuppressInstrumentation);
            Assert.Equal(sampled ? 1 : 0, stoppedActivities.Count);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BeginRequest_LateCallbackUsesPreRequestContext(bool sampled)
    {
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .SetSampler(sampled ? new AlwaysOnSampler() : new AlwaysOffSampler())
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();

            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

            ExecutionContext? capturedBeginContext = null;
            AsyncCallback? innerCallback = null;
            IAsyncResult? innerResult = null;
            var inner = new RecordingRequestChannel
            {
                OnBeginRequest = (callback, result) =>
                {
                    capturedBeginContext = ExecutionContext.Capture();
                    innerCallback = callback;
                    innerResult = result;
                },
            };
            var channel = (IRequestChannel)new InstrumentedRequestChannel(inner);
            using var request = Message.CreateMessage(MessageVersion.Soap11, "urn:test");
            using var parent = new Activity("Parent").Start();
            var callbackInvoked = false;

            var result = channel.BeginRequest(
                request,
                _ =>
                {
                    callbackInvoked = true;
                    Assert.Same(parent, Activity.Current);
                    Assert.False(Sdk.SuppressInstrumentation);
                },
                state: null);

            using var reply = channel.EndRequest(result);
            Assert.NotNull(capturedBeginContext);
            Assert.NotNull(innerCallback);
            Assert.NotNull(innerResult);

            ExecutionContext.Run(capturedBeginContext, _ => innerCallback!(innerResult!), state: null);

            Assert.True(callbackInvoked);
            Assert.Same(parent, Activity.Current);
            Assert.False(Sdk.SuppressInstrumentation);
            Assert.Equal(sampled ? 1 : 0, stoppedActivities.Count);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public async Task BeginRequest_SuppressedFlowDoesNotCopyCallerContextIntoNonInlineCallback(
        bool completedSynchronously,
        bool suppressInstrumentation,
        bool callbackDuringBeginOnOtherThread)
    {
        try
        {
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .AddWcfInstrumentation()
                .Build();

            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

            AsyncCallback? innerCallback = null;
            IAsyncResult? innerResult = null;
            var inner = new RecordingRequestChannel
            {
                CompleteSynchronously = completedSynchronously,
                OnBeginRequest = (callback, result) =>
                {
                    if (callbackDuringBeginOnOtherThread)
                    {
                        using var callbackStarted = new ManualResetEventSlim();
                        var initiatingThreadId = Environment.CurrentManagedThreadId;
                        var callbackTask = Task.Run(
                            () =>
                            {
                                callbackStarted.Set();
                                Assert.NotEqual(initiatingThreadId, Environment.CurrentManagedThreadId);
                                callback!(result);
                            },
                            TestContext.Current.CancellationToken);
                        Assert.True(callbackStarted.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
                        callbackTask.GetAwaiter().GetResult();
                    }
                    else
                    {
                        innerCallback = callback;
                        innerResult = result;
                    }
                },
            };
            var channel = (IRequestChannel)new InstrumentedRequestChannel(inner);
            using var request = Message.CreateMessage(MessageVersion.Soap11, "urn:test");
            using var parent = new Activity("Parent").Start();
            using var callerSuppression = SuppressInstrumentationScope.Begin(suppressInstrumentation);
            var callerState = new object();
            var callerValue = new AsyncLocal<object?> { Value = callerState };
            var callbackInvoked = false;

            IAsyncResult result;
            using (ExecutionContext.SuppressFlow())
            {
                result = channel.BeginRequest(
                    request,
                    _ =>
                    {
                        callbackInvoked = true;
                        Assert.Null(Activity.Current);
                        Assert.False(Sdk.SuppressInstrumentation);
                        Assert.Null(callerValue.Value);
                    },
                    state: null);
            }

            using var reply = channel.EndRequest(result);
            if (!callbackDuringBeginOnOtherThread)
            {
                Assert.NotNull(innerCallback);
                Assert.NotNull(innerResult);

                Task callbackTask;
                using (ExecutionContext.SuppressFlow())
                {
                    callbackTask = Task.Run(() => innerCallback!(innerResult!), TestContext.Current.CancellationToken);
                }

                var completed = await Task.WhenAny(
                    callbackTask,
                    Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
                Assert.Same(callbackTask, completed);
                await callbackTask;
            }

            Assert.True(callbackInvoked);
            Assert.Same(parent, Activity.Current);
            Assert.Equal(suppressInstrumentation, Sdk.SuppressInstrumentation);
            Assert.Same(callerState, callerValue.Value);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void BeginRequest_SuppressedFlowDeferredSameThreadUsesCurrentContext(
        bool suppressAtBegin,
        bool suppressAtCallback)
    {
        try
        {
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .AddWcfInstrumentation()
                .Build();

            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

            AsyncCallback? innerCallback = null;
            IAsyncResult? innerResult = null;
            var inner = new RecordingRequestChannel
            {
                OnBeginRequest = (callback, result) =>
                {
                    innerCallback = callback;
                    innerResult = result;
                },
            };
            var channel = (IRequestChannel)new InstrumentedRequestChannel(inner);
            using var request = Message.CreateMessage(MessageVersion.Soap11, "urn:test");
            using var initiatingParent = new Activity("Initiating").Start();
            using var callbackParent = new Activity("Callback");
            var callbackState = new object();
            var ambient = new AsyncLocal<object?> { Value = new object() };
            var callbackInvoked = false;

            using (ExecutionContext.SuppressFlow())
            {
                IAsyncResult result;
                using (SuppressInstrumentationScope.Begin(suppressAtBegin))
                {
                    result = channel.BeginRequest(
                        request,
                        _ =>
                        {
                            callbackInvoked = true;
                            Assert.Same(callbackParent, Activity.Current);
                            Assert.Equal(suppressAtCallback, Sdk.SuppressInstrumentation);
                            Assert.Same(callbackState, ambient.Value);
                        },
                        state: null);
                }

                using var reply = channel.EndRequest(result);
                Assert.NotNull(innerCallback);
                Assert.NotNull(innerResult);

                callbackParent.Start();
                ambient.Value = callbackState;
                using (SuppressInstrumentationScope.Begin(suppressAtCallback))
                {
                    innerCallback(innerResult);
                    Assert.Same(callbackParent, Activity.Current);
                    Assert.Equal(suppressAtCallback, Sdk.SuppressInstrumentation);
                    Assert.Same(callbackState, ambient.Value);
                    Assert.True(ExecutionContext.IsFlowSuppressed());
                }
            }

            Assert.True(callbackInvoked);
            Assert.Same(callbackParent, Activity.Current);
            Assert.False(Sdk.SuppressInstrumentation);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Request_EnrichmentCanClearCurrentActivityWithoutLeakingContext(bool withTimeout, bool fails)
    {
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .SetSampler(new AlwaysOnSampler())
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();

            Activity? enrichedActivity = null;
            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions
            {
                SuppressDownstreamInstrumentation = true,
                Enrich = (activity, eventName, _) =>
                {
                    if (eventName == WcfEnrichEventNames.BeforeSendRequest)
                    {
                        enrichedActivity = activity;
                        Activity.Current = null;
                    }
                },
            };

            var inner = new RecordingRequestChannel
            {
                RequestException = fails ? new TimeoutException("Request failed.") : null,
            };
            var channel = (IRequestChannel)new InstrumentedRequestChannel(inner);
            using var request = Message.CreateMessage(MessageVersion.Soap11, "urn:test");
            using var parent = new Activity("Parent").Start();

            Message CallRequest() => withTimeout
                ? channel.Request(request, TimeSpan.FromSeconds(1))
                : channel.Request(request);

            if (fails)
            {
                Assert.Throws<TimeoutException>(CallRequest);
            }
            else
            {
                using var reply = CallRequest();
            }

            Assert.Same(parent, Activity.Current);
            Assert.False(Sdk.SuppressInstrumentation);
            Assert.NotNull(enrichedActivity);
            Assert.True(enrichedActivity.IsStopped);
            Assert.Equal(fails ? ActivityStatusCode.Error : ActivityStatusCode.Unset, Assert.Single(stoppedActivities).Status);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Fact]
    public void BeginSend_AllowsNullAsyncCallback()
    {
        var inner = new RecordingDuplexChannel();
        var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(1));
        var state = new object();

        var asyncResult = channel.BeginSend(
            Message.CreateMessage(MessageVersion.Soap11, "urn:test"),
            callback: null,
            state);

        Assert.NotNull(asyncResult);
        Assert.NotNull(inner.LastBeginSendArgs);
        Assert.Null(inner.LastBeginSendArgs[1]);
        Assert.Same(state, inner.LastBeginSendArgs[2]);
    }

    [Fact]
    public void BeginSend_AllowsSuppressedExecutionContextFlow()
    {
        var inner = new RecordingDuplexChannel();
        var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(1));
        var state = new object();

        using (ExecutionContext.SuppressFlow())
        {
            var asyncResult = channel.BeginSend(
                Message.CreateMessage(MessageVersion.Soap11, "urn:test"),
                callback: null,
                state);

            Assert.NotNull(asyncResult);
        }

        Assert.NotNull(inner.LastBeginSendArgs);
        Assert.Null(inner.LastBeginSendArgs[1]);
        Assert.Same(state, inner.LastBeginSendArgs[2]);
    }

    [Fact]
    public void BeginSend_OneWayStopsOnEndSend()
    {
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();

            var inner = new RecordingDuplexChannel();
            var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(1));
            var message = Message.CreateMessage(MessageVersion.Soap11, "urn:test");
            message.Properties.Add(
                TelemetryContextMessageProperty.Name,
                new TelemetryContextMessageProperty(new Dictionary<string, ActionMetadata>
                {
                    ["urn:test"] = new ActionMetadata(contractName: null, operationName: "Test", isOneWay: true),
                }));

            var result = channel.BeginSend(message, callback: null, state: null);

            Assert.Empty(stoppedActivities);

            channel.EndSend(result);

            var activity = Assert.Single(stoppedActivities);
            Assert.Equal(ActivityStatusCode.Unset, activity.Status);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Fact]
    public void EndSend_OneWayFailureMarksActivityAsError()
    {
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();

            var inner = new RecordingDuplexChannel
            {
                EndSendException = new InvalidOperationException("EndSend failed."),
            };
            var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(1));
            var message = Message.CreateMessage(MessageVersion.Soap11, "urn:test");
            message.Properties.Add(
                TelemetryContextMessageProperty.Name,
                new TelemetryContextMessageProperty(new Dictionary<string, ActionMetadata>
                {
                    ["urn:test"] = new ActionMetadata(contractName: null, operationName: "Test", isOneWay: true),
                }));

            var result = channel.BeginSend(message, callback: null, state: null);

            Assert.Throws<InvalidOperationException>(() => channel.EndSend(result));

            var activity = Assert.Single(stoppedActivities);
            Assert.Equal(ActivityStatusCode.Error, activity.Status);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    public void EndSend_OneWayPreservesUnrelatedCallerContext(bool sampled, bool fails, bool suppressFlow)
    {
        try
        {
            var stoppedActivities = new List<Activity>();
            var exportedActivities = new List<Activity>();
            using var listener = ListenToRecordedWcfStops(stoppedActivities);
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .SetSampler(sampled ? new AlwaysOnSampler() : new AlwaysOffSampler())
                .AddInMemoryExporter(exportedActivities)
                .AddWcfInstrumentation()
                .Build();

            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

            var inner = new RecordingDuplexChannel
            {
                EndSendException = fails ? new TimeoutException("End failed.") : null,
            };
            var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(30));
            using var request = CreateOneWayRequest();
            var result = channel.BeginSend(request, callback: null, state: null);

            using var current = new Activity("Current").Start();
            using var suppression = SuppressInstrumentationScope.Begin();

            void Complete()
            {
                if (fails)
                {
                    Assert.Throws<TimeoutException>(() => channel.EndSend(result));
                }
                else
                {
                    channel.EndSend(result);
                }
            }

            if (suppressFlow)
            {
                using (ExecutionContext.SuppressFlow())
                {
                    Complete();
                    Assert.True(ExecutionContext.IsFlowSuppressed());
                }
            }
            else
            {
                Complete();
            }

            Assert.Same(current, Activity.Current);
            Assert.True(Sdk.SuppressInstrumentation);
            Assert.Empty(exportedActivities);
            Assert.Equal(sampled ? 1 : 0, stoppedActivities.Count);
            if (sampled)
            {
                Assert.Equal(fails ? ActivityStatusCode.Error : ActivityStatusCode.Unset, stoppedActivities[0].Status);
            }
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task EndSend_InlineCallbackRestoresRequestContext(bool sampled, bool suppressFlow)
    {
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .SetSampler(sampled ? new AlwaysOnSampler() : new AlwaysOffSampler())
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();

            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

            using var queuedWorkGate = new ManualResetEventSlim();
            Activity? innerActivityAfterCallback = null;
            var innerSuppressionAfterCallback = false;
            Task<(Activity?, bool)>? queuedWork = null;
            var inner = new RecordingDuplexChannel
            {
                OnBeginSend = (callback, result) =>
                {
                    callback?.Invoke(result);
                    innerActivityAfterCallback = Activity.Current;
                    innerSuppressionAfterCallback = Sdk.SuppressInstrumentation;
                    queuedWork = Task.Run(
                        () =>
                        {
                            Assert.True(queuedWorkGate.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
                            return (Activity.Current, Sdk.SuppressInstrumentation);
                        },
                        TestContext.Current.CancellationToken);
                },
            };
            var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(30));
            using var request = CreateOneWayRequest();
            using var parent = new Activity("Parent").Start();
            var callbackInvoked = false;

            void Begin() => _ = channel.BeginSend(
                request,
                result =>
                {
                    callbackInvoked = true;
                    Assert.Same(parent, Activity.Current);
                    Assert.False(Sdk.SuppressInstrumentation);
                    channel.EndSend(result);
                    Assert.Same(parent, Activity.Current);
                    Assert.False(Sdk.SuppressInstrumentation);
                },
                state: null);

            if (suppressFlow)
            {
                using (ExecutionContext.SuppressFlow())
                {
                    Begin();
                    Assert.True(ExecutionContext.IsFlowSuppressed());
                }
            }
            else
            {
                Begin();
            }

            Assert.True(callbackInvoked);
            Assert.Same(parent, Activity.Current);
            Assert.False(Sdk.SuppressInstrumentation);
            Assert.Equal(sampled ? 1 : 0, stoppedActivities.Count);
            Assert.Same(parent, innerActivityAfterCallback);
            Assert.False(innerSuppressionAfterCallback);

            queuedWorkGate.Set();
            Assert.NotNull(queuedWork);
            var completed = await Task.WhenAny(
                queuedWork,
                Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            Assert.Same(queuedWork, completed);
            var queuedContext = await queuedWork;
            Assert.Same(suppressFlow ? null : parent, queuedContext.Item1);
            Assert.False(queuedContext.Item2);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task EndSend_ForeignCallbackDuringBeginCompletesOnce(bool sampled, bool suppressFlow)
    {
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .SetSampler(sampled ? new AlwaysOnSampler() : new AlwaysOffSampler())
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();

            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

            using var queuedWorkGate = new ManualResetEventSlim();
            Activity? workerActivityAfterCallback = null;
            var workerSuppressionAfterCallback = false;
            Task<(Activity?, bool)>? queuedWork = null;
            var inner = new RecordingDuplexChannel
            {
                OnBeginSend = (callback, result) => InvokeCallbackOnWorker(callback, result, () =>
                {
                    workerActivityAfterCallback = Activity.Current;
                    workerSuppressionAfterCallback = Sdk.SuppressInstrumentation;
                    queuedWork = Task.Run(
                        () =>
                        {
                            Assert.True(queuedWorkGate.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
                            return (Activity.Current, Sdk.SuppressInstrumentation);
                        },
                        TestContext.Current.CancellationToken);
                }),
            };
            var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(30));
            using var request = CreateOneWayRequest();
            using var parent = new Activity("Parent").Start();
            var callbackInvoked = false;

            void Begin() => _ = channel.BeginSend(
                request,
                result =>
                {
                    callbackInvoked = true;
                    Assert.Same(suppressFlow ? null : parent, Activity.Current);
                    Assert.False(Sdk.SuppressInstrumentation);
                    channel.EndSend(result);
                },
                state: null);

            if (suppressFlow)
            {
                using (ExecutionContext.SuppressFlow())
                {
                    Begin();
                }
            }
            else
            {
                Begin();
            }

            Assert.True(callbackInvoked);
            Assert.Same(parent, Activity.Current);
            Assert.False(Sdk.SuppressInstrumentation);
            Assert.Equal(sampled ? 1 : 0, stoppedActivities.Count);
            Assert.Same(suppressFlow ? null : parent, workerActivityAfterCallback);
            Assert.False(workerSuppressionAfterCallback);

            queuedWorkGate.Set();
            Assert.NotNull(queuedWork);
            var completed = await Task.WhenAny(
                queuedWork,
                Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            Assert.Same(queuedWork, completed);
            var queuedContext = await queuedWork;
            Assert.Same(suppressFlow ? null : parent, queuedContext.Item1);
            Assert.False(queuedContext.Item2);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void BeginSend_ForeignCallbackExceptionReleasesReservation(bool sampled, bool completeBeforeThrow)
    {
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .SetSampler(sampled ? new AlwaysOnSampler() : new AlwaysOffSampler())
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();

            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

            Activity? workerActivityAfterCallback = null;
            var workerSuppressionAfterCallback = false;
            var inner = new RecordingDuplexChannel
            {
                OnBeginSend = (callback, result) => InvokeCallbackOnWorker(callback, result, () =>
                {
                    workerActivityAfterCallback = Activity.Current;
                    workerSuppressionAfterCallback = Sdk.SuppressInstrumentation;
                }),
            };
            var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(30));
            using var request = CreateOneWayRequest();
            using var parent = new Activity("Parent").Start();
            var callbackFailure = new InvalidOperationException("Callback failed.");

            var exception = Assert.Throws<InvalidOperationException>(() => channel.BeginSend(
                request,
                result =>
                {
                    if (completeBeforeThrow)
                    {
                        channel.EndSend(result);
                    }

                    throw callbackFailure;
                },
                state: null));

            Assert.Same(callbackFailure, exception);
            if (completeBeforeThrow)
            {
                Assert.Same(parent, workerActivityAfterCallback);
                Assert.False(workerSuppressionAfterCallback);
            }

            Assert.Same(parent, Activity.Current);
            Assert.False(Sdk.SuppressInstrumentation);
            Assert.Equal(sampled ? 1 : 0, stoppedActivities.Count);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BeginSend_LateCallbackUsesPreRequestContext(bool sampled)
    {
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .SetSampler(sampled ? new AlwaysOnSampler() : new AlwaysOffSampler())
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();

            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

            ExecutionContext? capturedBeginContext = null;
            AsyncCallback? innerCallback = null;
            IAsyncResult? innerResult = null;
            var inner = new RecordingDuplexChannel
            {
                OnBeginSend = (callback, result) =>
                {
                    capturedBeginContext = ExecutionContext.Capture();
                    innerCallback = callback;
                    innerResult = result;
                },
            };
            var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(30));
            using var request = CreateOneWayRequest();
            using var parent = new Activity("Parent").Start();
            var callbackInvoked = false;

            var result = channel.BeginSend(
                request,
                _ =>
                {
                    callbackInvoked = true;
                    Assert.Same(parent, Activity.Current);
                    Assert.False(Sdk.SuppressInstrumentation);
                },
                state: null);

            channel.EndSend(result);
            Assert.NotNull(capturedBeginContext);
            Assert.NotNull(innerCallback);
            Assert.NotNull(innerResult);

            ExecutionContext.Run(capturedBeginContext, _ => innerCallback!(innerResult!), state: null);

            Assert.True(callbackInvoked);
            Assert.Same(parent, Activity.Current);
            Assert.False(Sdk.SuppressInstrumentation);
            Assert.Equal(sampled ? 1 : 0, stoppedActivities.Count);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public async Task BeginSend_SuppressedFlowDoesNotCopyCallerContextIntoNonInlineCallback(
        bool completedSynchronously,
        bool suppressInstrumentation,
        bool callbackDuringBeginOnOtherThread)
    {
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();

            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

            AsyncCallback? innerCallback = null;
            IAsyncResult? innerResult = null;
            var inner = new RecordingDuplexChannel
            {
                CompleteSynchronously = completedSynchronously,
                OnBeginSend = (callback, result) =>
                {
                    if (callbackDuringBeginOnOtherThread)
                    {
                        using var callbackStarted = new ManualResetEventSlim();
                        var initiatingThreadId = Environment.CurrentManagedThreadId;
                        var callbackTask = Task.Run(
                            () =>
                            {
                                callbackStarted.Set();
                                Assert.NotEqual(initiatingThreadId, Environment.CurrentManagedThreadId);
                                callback!(result);
                            },
                            TestContext.Current.CancellationToken);
                        Assert.True(callbackStarted.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
                        callbackTask.GetAwaiter().GetResult();
                    }
                    else
                    {
                        innerCallback = callback;
                        innerResult = result;
                    }
                },
            };
            var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(30));
            using var request = CreateOneWayRequest();
            using var parent = new Activity("Parent").Start();
            using var callerSuppression = SuppressInstrumentationScope.Begin(suppressInstrumentation);
            var callerState = new object();
            var callerValue = new AsyncLocal<object?> { Value = callerState };
            var callbackInvoked = false;

            IAsyncResult result;
            using (ExecutionContext.SuppressFlow())
            {
                result = channel.BeginSend(
                    request,
                    _ =>
                    {
                        callbackInvoked = true;
                        Assert.Null(Activity.Current);
                        Assert.False(Sdk.SuppressInstrumentation);
                        Assert.Null(callerValue.Value);
                    },
                    state: null);
            }

            channel.EndSend(result);
            if (!callbackDuringBeginOnOtherThread)
            {
                Assert.NotNull(innerCallback);
                Assert.NotNull(innerResult);

                Task callbackTask;
                using (ExecutionContext.SuppressFlow())
                {
                    callbackTask = Task.Run(() => innerCallback!(innerResult!), TestContext.Current.CancellationToken);
                }

                var completed = await Task.WhenAny(
                    callbackTask,
                    Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
                Assert.Same(callbackTask, completed);
                await callbackTask;
            }

            Assert.True(callbackInvoked);
            Assert.Same(parent, Activity.Current);
            Assert.Equal(suppressInstrumentation, Sdk.SuppressInstrumentation);
            Assert.Same(callerState, callerValue.Value);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void BeginSend_SuppressedFlowDeferredSameThreadUsesCurrentContext(
        bool suppressAtBegin,
        bool suppressAtCallback)
    {
        try
        {
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .AddWcfInstrumentation()
                .Build();

            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

            AsyncCallback? innerCallback = null;
            IAsyncResult? innerResult = null;
            var inner = new RecordingDuplexChannel
            {
                OnBeginSend = (callback, result) =>
                {
                    innerCallback = callback;
                    innerResult = result;
                },
            };
            var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(30));
            using var request = CreateOneWayRequest();
            using var initiatingParent = new Activity("Initiating").Start();
            using var callbackParent = new Activity("Callback");
            var callbackState = new object();
            var ambient = new AsyncLocal<object?> { Value = new object() };
            var callbackInvoked = false;

            using (ExecutionContext.SuppressFlow())
            {
                IAsyncResult result;
                using (SuppressInstrumentationScope.Begin(suppressAtBegin))
                {
                    result = channel.BeginSend(
                        request,
                        _ =>
                        {
                            callbackInvoked = true;
                            Assert.Same(callbackParent, Activity.Current);
                            Assert.Equal(suppressAtCallback, Sdk.SuppressInstrumentation);
                            Assert.Same(callbackState, ambient.Value);
                        },
                        state: null);
                }

                channel.EndSend(result);
                Assert.NotNull(innerCallback);
                Assert.NotNull(innerResult);

                callbackParent.Start();
                ambient.Value = callbackState;
                using (SuppressInstrumentationScope.Begin(suppressAtCallback))
                {
                    innerCallback(innerResult);
                    Assert.Same(callbackParent, Activity.Current);
                    Assert.Equal(suppressAtCallback, Sdk.SuppressInstrumentation);
                    Assert.Same(callbackState, ambient.Value);
                    Assert.True(ExecutionContext.IsFlowSuppressed());
                }
            }

            Assert.True(callbackInvoked);
            Assert.Same(callbackParent, Activity.Current);
            Assert.False(Sdk.SuppressInstrumentation);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Fact]
    public void EndSend_TwoWayFailureDoesNotCompleteTelemetryTwiceForLateReply()
    {
        var enrichEvents = new List<string>();
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();

            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions
            {
                Enrich = (_, eventName, _) => enrichEvents.Add(eventName),
            };

            var inner = new RecordingDuplexChannel
            {
                EndSendException = new TimeoutException("EndSend failed."),
            };
            var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(30));

            using var request = CreateTwoWayRequest();
            var result = channel.BeginSend(request, callback: null, state: null);

            Assert.Throws<TimeoutException>(() => channel.EndSend(result));
            Assert.Equal(ActivityStatusCode.Error, Assert.Single(stoppedActivities).Status);

            // The server processed the request anyway and its reply arrives after EndSend failed.
            inner.ReceiveMessage = CreateReply(request.Headers.MessageId!);
            using var reply = channel.Receive();

            Assert.Same(inner.ReceiveMessage, reply);
            Assert.DoesNotContain(WcfEnrichEventNames.AfterReceiveReply, enrichEvents);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Fact]
    public void EndSend_DoesNotCompleteTelemetryTwiceWhenReplyArrivesBeforeSendFailure()
    {
        var enrichEvents = new List<string>();
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();

            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions
            {
                Enrich = (_, eventName, _) => enrichEvents.Add(eventName),
            };

            var inner = new RecordingDuplexChannel
            {
                EndSendException = new TimeoutException("EndSend failed."),
            };
            var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(30));

            using var request = CreateTwoWayRequest();
            var result = channel.BeginSend(request, callback: null, state: null);

            // The reply completes the request before the send failure is reported to the caller.
            inner.ReceiveMessage = CreateReply(request.Headers.MessageId!);
            using var reply = channel.Receive();

            Assert.Single(stoppedActivities);

            Assert.Throws<TimeoutException>(() => channel.EndSend(result));

            var activity = Assert.Single(stoppedActivities);
            Assert.Equal(ActivityStatusCode.Unset, activity.Status);
            Assert.Equal(
                [WcfEnrichEventNames.BeforeSendRequest, WcfEnrichEventNames.AfterReceiveReply],
                enrichEvents);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EndSend_TwoWayRestoresOwningContextOnlyAfterReply(bool replyBeforeEnd)
    {
        try
        {
            var exported = new List<Activity>();
            using var provider = Sdk.CreateTracerProviderBuilder()
                .SetSampler(new AlwaysOnSampler())
                .AddInMemoryExporter(exported)
                .AddWcfInstrumentation()
                .Build();
            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

            var callerSlot = ClientChannelExecutionContext.GetSuppressionValue();
            using var callerActivity = new Activity("Caller").Start();
            Activity? requestActivity = null;
            ExecutionContext? requestContext = null;
            var inner = new RecordingDuplexChannel
            {
                OnBeginSend = (_, _) =>
                {
                    requestActivity = Activity.Current;
                    requestContext = ExecutionContext.Capture();
                },
            };
            var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(30));
            using var request = CreateTwoWayRequest();
            var result = channel.BeginSend(request, callback: null, state: null);
            Assert.NotNull(requestActivity);
            Assert.NotSame(callerActivity, requestActivity);
            Assert.NotNull(requestContext);

            void ReceiveReply()
            {
                inner.ReceiveMessage = CreateReply(request.Headers.MessageId!);
                using var reply = channel.Receive();
                Assert.Same(requestActivity, Assert.Single(exported));
            }

            if (replyBeforeEnd)
            {
                ReceiveReply();
            }

            ExecutionContext.Run(
                requestContext,
                _ =>
                {
                    Assert.Same(requestActivity, Activity.Current);
                    var requestSlot = ClientChannelExecutionContext.GetSuppressionValue();
                    Assert.NotSame(callerSlot, requestSlot);

                    channel.EndSend(result);

                    Assert.Same(replyBeforeEnd ? callerActivity : requestActivity, Activity.Current);
                    Assert.Same(replyBeforeEnd ? callerSlot : requestSlot, ClientChannelExecutionContext.GetSuppressionValue());
                },
                state: null);

            if (!replyBeforeEnd)
            {
                Assert.Empty(exported);
                ReceiveReply();
            }

            Assert.Same(requestActivity, Assert.Single(exported));
            Assert.Same(callerActivity, Activity.Current);
            Assert.Same(callerSlot, ClientChannelExecutionContext.GetSuppressionValue());
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DuplexSendWithoutMessageIdCompletesOnSuccessfulSend(bool asynchronous)
    {
        var originalOptions = WcfInstrumentationActivitySource.Options;
        var stoppedActivities = new List<Activity>();
        using var listener = ListenToRecordedWcfStops(stoppedActivities);
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .SetSampler(new AlwaysOnSampler())
            .AddWcfInstrumentation()
            .Build();

        var transport = new RecordingDuplexChannel();
        var channel = new InstrumentedDuplexChannel(transport, TimeSpan.FromSeconds(30));

        try
        {
            using var request = Message.CreateMessage(MessageVersion.Soap11, "urn:test");
            Assert.Null(request.Headers.MessageId);

            if (asynchronous)
            {
                var result = channel.BeginSend(request, callback: null, state: null);
                Assert.Empty(stoppedActivities);
                channel.EndSend(result);
            }
            else
            {
                channel.Send(request);
            }

            Assert.Equal(ActivityStatusCode.Unset, Assert.Single(stoppedActivities).Status);
        }
        finally
        {
            transport.RaiseClosed();
            WcfInstrumentationActivitySource.Options = originalOptions;
        }
    }

    [Fact]
    public void Send_TwoWayFailureWithoutMessageIdMarksActivityAsError()
    {
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();

            var inner = new RecordingDuplexChannel
            {
                SendException = new TimeoutException("Send failed."),
            };
            var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(30));

            // Without a MessageId no reply can be correlated, so the request is not tracked.
            using var message = Message.CreateMessage(MessageVersion.Soap11, "urn:test");
            Assert.Null(message.Headers.MessageId);

            Assert.Throws<TimeoutException>(() => channel.Send(message));

            Assert.Equal(ActivityStatusCode.Error, Assert.Single(stoppedActivities).Status);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Fact]
    public void Send_TwoWayFailureDoesNotCompleteTelemetryTwiceForLateReply()
    {
        var enrichEvents = new List<string>();
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();

            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions
            {
                Enrich = (_, eventName, _) => enrichEvents.Add(eventName),
            };

            var inner = new RecordingDuplexChannel
            {
                SendException = new TimeoutException("Send failed."),
            };
            var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(30));

            using var request = CreateTwoWayRequest();

            Assert.Throws<TimeoutException>(() => channel.Send(request));
            Assert.Equal(ActivityStatusCode.Error, Assert.Single(stoppedActivities).Status);

            // The server processed the request anyway and its reply arrives after Send failed.
            inner.ReceiveMessage = CreateReply(request.Headers.MessageId!);
            using var reply = channel.Receive();

            Assert.Same(inner.ReceiveMessage, reply);
            Assert.DoesNotContain(WcfEnrichEventNames.AfterReceiveReply, enrichEvents);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Fact]
    public void Send_TwoWayFailureRemovesTrackedTelemetryState()
    {
        try
        {
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .AddInMemoryExporter(new List<Activity>())
                .AddWcfInstrumentation()
                .Build();

            var inner = new RecordingDuplexChannel
            {
                SendException = new TimeoutException("Send failed."),
            };
            var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(30));

            using var request = CreateTwoWayRequest();

            Assert.Throws<TimeoutException>(() => channel.Send(request));

            // The state must not be kept until the telemetry timeout fires.
            Assert.Null(RequestTelemetryStateTracker.PopTelemetryState(CreateReply(request.Headers.MessageId!), channel.ReplyCorrelationScope));
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Fact]
    public async Task Send_TwoWayWithInfiniteTimeoutStaysTrackedWhenTelemetryTimerFires()
    {
        try
        {
            // The telemetry timer exports the first activity on another thread while this one polls for it.
            var stoppedActivities = new SynchronizedCollection<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();

            var inner = new RecordingDuplexChannel();
            var channel = new InstrumentedDuplexChannel(inner, TimeSpan.MaxValue);

            // WCF uses TimeSpan.MaxValue to disable a timeout; it is far beyond what Timer.Change accepts.
            using var request = CreateTwoWayRequest();
            channel.Send(request);

            // Makes the telemetry timer fire while the infinite-timeout request is still outstanding.
            using var timingOutRequest = CreateTwoWayRequest();
            channel.Send(timingOutRequest, TimeSpan.FromMilliseconds(100));

            for (var i = 0; i < 50 && stoppedActivities.Count == 0; i++)
            {
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }

            var stoppedActivity = Assert.Single(stoppedActivities);
            Assert.Equal(ActivityStatusCode.Error, stoppedActivity.Status);

            inner.ReceiveMessage = CreateReply(request.Headers.MessageId!);
            using var reply = channel.Receive();

            Assert.Equal(2, stoppedActivities.Count);
            Assert.Equal(ActivityStatusCode.Unset, stoppedActivities[1].Status);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Send_TwoWayCompletesAndReleasesOutstandingRequestsWhenChannelClosesOrFaults(bool fault)
    {
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();

            var inner = new RecordingDuplexChannel();
            var channel = new InstrumentedDuplexChannel(inner, TimeSpan.MaxValue);
            var otherInner = new RecordingDuplexChannel();
            var otherChannel = new InstrumentedDuplexChannel(otherInner, TimeSpan.MaxValue);

            using var request = CreateTwoWayRequest();
            channel.Send(request);

            using var otherRequest = CreateTwoWayRequest();
            otherChannel.Send(otherRequest);

            Assert.Empty(stoppedActivities);

            if (fault)
            {
                inner.RaiseFaulted();
            }
            else
            {
                inner.RaiseClosed();
            }

            // Only the requests of the channel that went away are completed, as errors.
            Assert.Equal(ActivityStatusCode.Error, Assert.Single(stoppedActivities).Status);
            Assert.Null(RequestTelemetryStateTracker.PopTelemetryState(CreateReply(request.Headers.MessageId!), channel.ReplyCorrelationScope));

            // The other channel's request is still tracked and completes when its reply arrives.
            otherInner.ReceiveMessage = CreateReply(otherRequest.Headers.MessageId!);
            using var reply = otherChannel.Receive();

            Assert.Equal(2, stoppedActivities.Count);
            Assert.Equal(ActivityStatusCode.Unset, stoppedActivities[1].Status);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Send_TwoWayDoesNotChangeAmbientContextWhenCompletingWithoutReply(
        bool suppressFlow,
        bool completeOnEndSend)
    {
        try
        {
            var stoppedActivities = new List<Activity>();
            var exportedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .AddInMemoryExporter(exportedActivities)
                .AddWcfInstrumentation()
                .Build();

            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

            var callerState = new object();
            var ambientState = new AsyncLocal<object?> { Value = callerState };
            bool? callbackFlowSuppressed = null;
            Task<object?>? callbackTask = null;
            using var activityListener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == WcfInstrumentationActivitySource.ActivitySource.Name,
                ActivityStopped = activity =>
                {
                    stoppedActivities.Add(activity);
                    callbackFlowSuppressed = ExecutionContext.IsFlowSuppressed();
                    callbackTask = Task.Run<object?>(() => ambientState.Value);
                },
            };
            ActivitySource.AddActivityListener(activityListener);

            var inner = new RecordingDuplexChannel();
            var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(30));

            using var request = CreateTwoWayRequest();
            IAsyncResult? result = null;
            if (completeOnEndSend)
            {
                result = channel.BeginSend(request, callback: null, state: null);
                inner.RaiseClosed();
                Assert.Empty(stoppedActivities);
            }
            else
            {
                channel.Send(request);
            }

            using var current = new Activity("Current").Start();
            using var suppression = SuppressInstrumentationScope.Begin();
            Assert.Same(current, Activity.Current);

            AsyncFlowControl? flowControl = suppressFlow ? ExecutionContext.SuppressFlow() : null;
            try
            {
                if (completeOnEndSend)
                {
                    channel.EndSend(result!);
                }
                else
                {
                    inner.RaiseClosed();
                }

                Assert.Equal(ActivityStatusCode.Error, Assert.Single(stoppedActivities).Status);
                Assert.Empty(exportedActivities);

                // Completing the request must not replace the current activity or end the caller's suppression.
                Assert.Same(current, Activity.Current);
                Assert.Same(callerState, ambientState.Value);
                Assert.True(Sdk.SuppressInstrumentation);
                Assert.Equal(suppressFlow, ExecutionContext.IsFlowSuppressed());
            }
            finally
            {
                flowControl?.Undo();
            }

            Assert.NotNull(callbackTask);
            var completed = await Task.WhenAny(
                callbackTask,
                Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            Assert.Same(callbackTask, completed);
            Assert.Same(suppressFlow ? null : callerState, await callbackTask);
            Assert.Equal(suppressFlow, callbackFlowSuppressed);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Fact]
    public void Send_TwoWayDoesNotCompleteTelemetryAgainWhenChannelClosesAfterReply()
    {
        var stoppedActivities = new List<Activity>();
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddInMemoryExporter(stoppedActivities)
            .AddWcfInstrumentation()
            .Build();

        var inner = new RecordingDuplexChannel();
        var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(30));

        using var request = CreateTwoWayRequest();
        channel.Send(request);

        inner.ReceiveMessage = CreateReply(request.Headers.MessageId!);
        using var reply = channel.Receive();

        Assert.Equal(ActivityStatusCode.Unset, Assert.Single(stoppedActivities).Status);

        inner.RaiseClosed();

        Assert.Equal(ActivityStatusCode.Unset, Assert.Single(stoppedActivities).Status);
    }

    [Fact]
    public void Send_TwoWayRecordsExceptionWhenChannelFaultsBeforeSendThrows()
    {
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();

            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { RecordException = true };

            var inner = new RecordingDuplexChannel { SendException = new TimeoutException("Send failed.") };
            inner.OnSend = inner.RaiseFaulted;
            var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(30));

            using var request = CreateTwoWayRequest();

            Assert.Throws<TimeoutException>(() => channel.Send(request));

            var activity = Assert.Single(stoppedActivities);
            Assert.Equal(ActivityStatusCode.Error, activity.Status);
            Assert.Contains(activity.Events, e => e.Name == "exception");
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Fact]
    public void EndSend_TwoWayRecordsExceptionWhenChannelFaultsBeforeEndSendThrows()
    {
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();

            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { RecordException = true };

            var inner = new RecordingDuplexChannel { EndSendException = new TimeoutException("EndSend failed.") };
            var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(30));

            using var request = CreateTwoWayRequest();
            var result = channel.BeginSend(request, callback: null, state: null);

            inner.RaiseFaulted();

            // The request is left for EndSend to complete, as it knows why the send failed.
            Assert.Empty(stoppedActivities);

            Assert.Throws<TimeoutException>(() => channel.EndSend(result));

            var activity = Assert.Single(stoppedActivities);
            Assert.Equal(ActivityStatusCode.Error, activity.Status);
            Assert.Contains(activity.Events, e => e.Name == "exception");
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Fact]
    public void Send_TwoWayCompletesTelemetryWhenChannelFaultsDuringSendThatSucceeds()
    {
        var stoppedActivities = new List<Activity>();
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddInMemoryExporter(stoppedActivities)
            .AddWcfInstrumentation()
            .Build();

        var inner = new RecordingDuplexChannel();
        inner.OnSend = inner.RaiseFaulted;
        var channel = new InstrumentedDuplexChannel(inner, TimeSpan.MaxValue);

        using var request = CreateTwoWayRequest();
        channel.Send(request);

        // No reply can arrive on a faulted channel, so the request must not be left outstanding.
        Assert.Equal(ActivityStatusCode.Error, Assert.Single(stoppedActivities).Status);
        Assert.Null(RequestTelemetryStateTracker.PopTelemetryState(CreateReply(request.Headers.MessageId!), channel.ReplyCorrelationScope));
    }

    [Fact]
    public void EndSend_TwoWayCompletesTelemetryWhenChannelFaultsBeforeEndSendThatSucceeds()
    {
        var stoppedActivities = new List<Activity>();
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddInMemoryExporter(stoppedActivities)
            .AddWcfInstrumentation()
            .Build();

        var inner = new RecordingDuplexChannel();
        var channel = new InstrumentedDuplexChannel(inner, TimeSpan.MaxValue);

        using var request = CreateTwoWayRequest();
        var result = channel.BeginSend(request, callback: null, state: null);

        inner.RaiseFaulted();

        Assert.Empty(stoppedActivities);

        channel.EndSend(result);

        Assert.Equal(ActivityStatusCode.Error, Assert.Single(stoppedActivities).Status);
        Assert.Null(RequestTelemetryStateTracker.PopTelemetryState(CreateReply(request.Headers.MessageId!), channel.ReplyCorrelationScope));
    }

    [Fact]
    public async Task TimeoutCallbackExceptionsDoNotEscapeTheTimerThread()
    {
        var invoked = 0;
        var allInvoked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        void OnTimedOut(RequestTelemetryState state)
        {
            if (Interlocked.Increment(ref invoked) == 2)
            {
                allInvoked.TrySetResult(true);
            }

            throw new InvalidOperationException("Callback failed.");
        }

        using var request1 = CreateTwoWayRequest();
        using var request2 = CreateTwoWayRequest();

        RequestTelemetryStateTracker.PushTelemetryState(request1, new RequestTelemetryState(), TimeSpan.FromMilliseconds(50), OnTimedOut);
        RequestTelemetryStateTracker.PushTelemetryState(request2, new RequestTelemetryState(), TimeSpan.FromMilliseconds(50), OnTimedOut);

        var completed = await Task.WhenAny(allInvoked.Task, Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Same(allInvoked.Task, completed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RequestTelemetryStateTracker_TimerDoesNotCaptureFirstRequestContext(bool suppressFlow)
    {
        var ambientValue = new AsyncLocal<object?> { Value = new object() };
        var observed = new TaskCompletionSource<(Activity?, bool, object?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var current = new Activity("Current").Start();
        using var suppression = SuppressInstrumentationScope.Begin();

        Timer CreateTimer() => RequestTelemetryStateTracker.CreateTimer(
            _ => observed.TrySetResult((Activity.Current, Sdk.SuppressInstrumentation, ambientValue.Value)));

        Timer timer;
        if (suppressFlow)
        {
            using (ExecutionContext.SuppressFlow())
            {
                timer = CreateTimer();
            }
        }
        else
        {
            timer = CreateTimer();
        }

        using (timer)
        {
            timer.Change(0, Timeout.Infinite);
            var completed = await Task.WhenAny(
                observed.Task,
                Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            Assert.Same(observed.Task, completed);

            var callbackContext = await observed.Task;
            Assert.Null(callbackContext.Item1);
            Assert.False(callbackContext.Item2);
            Assert.Null(callbackContext.Item3);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Receive_CorrelatesRepliesOnlyWithinTheSameScope(bool shareReplyCorrelationScope)
    {
        var originalOptions = WcfInstrumentationActivitySource.Options;
        var stoppedActivities = new List<Activity>();
        using var listener = ListenToRecordedWcfStops(stoppedActivities);
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .SetSampler(new AlwaysOnSampler())
            .AddWcfInstrumentation()
            .Build();

        var sharedScope = shareReplyCorrelationScope ? new object() : null;
        var originatingTransport = new RecordingDuplexChannel();
        var originatingChannel = new InstrumentedDuplexChannel(originatingTransport, TimeSpan.FromSeconds(30), replyCorrelationScope: sharedScope);
        var otherTransport = new RecordingDuplexChannel();
        var otherChannel = new InstrumentedDuplexChannel(otherTransport, TimeSpan.FromSeconds(30), replyCorrelationScope: sharedScope);

        try
        {
            using var request = CreateTwoWayRequest();
            originatingChannel.Send(request);

            using var otherReply = CreateReply(request.Headers.MessageId!);
            otherTransport.ReceiveMessage = otherReply;
            Assert.Same(otherReply, otherChannel.Receive());
            Assert.Equal(shareReplyCorrelationScope ? 1 : 0, stoppedActivities.Count);

            using var originatingReply = CreateReply(request.Headers.MessageId!);
            originatingTransport.ReceiveMessage = originatingReply;
            Assert.Same(originatingReply, originatingChannel.Receive());
            Assert.Equal(ActivityStatusCode.Unset, Assert.Single(stoppedActivities).Status);
        }
        finally
        {
            originatingTransport.RaiseClosed();
            WcfInstrumentationActivitySource.Options = originalOptions;
        }
    }

    [Fact]
    public void Receive_CorrelatesIdenticalMessageIdsIndependentlyAcrossScopes()
    {
        var originalOptions = WcfInstrumentationActivitySource.Options;
        var stoppedActivities = new List<Activity>();
        using var listener = ListenToRecordedWcfStops(stoppedActivities);
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .SetSampler(new AlwaysOnSampler())
            .AddWcfInstrumentation()
            .Build();

        Activity? firstActivity = null;
        Activity? secondActivity = null;
        var firstTransport = new RecordingDuplexChannel { OnSend = () => firstActivity = Activity.Current };
        var firstChannel = new InstrumentedDuplexChannel(firstTransport, TimeSpan.FromSeconds(30));
        var secondTransport = new RecordingDuplexChannel { OnSend = () => secondActivity = Activity.Current };
        var secondChannel = new InstrumentedDuplexChannel(secondTransport, TimeSpan.FromSeconds(30));

        try
        {
            using var firstRequest = CreateTwoWayRequest();
            using var secondRequest = CreateTwoWayRequest();
            secondRequest.Headers.MessageId = firstRequest.Headers.MessageId;
            firstChannel.Send(firstRequest);
            secondChannel.Send(secondRequest);
            Assert.NotNull(firstActivity);
            Assert.NotNull(secondActivity);
            Assert.NotSame(firstActivity, secondActivity);
            Assert.Empty(stoppedActivities);

            using var firstReply = CreateReply(firstRequest.Headers.MessageId!);
            firstTransport.ReceiveMessage = firstReply;
            Assert.Same(firstReply, firstChannel.Receive());
            Assert.Same(firstActivity, Assert.Single(stoppedActivities));

            using var secondReply = CreateReply(secondRequest.Headers.MessageId!);
            secondTransport.ReceiveMessage = secondReply;
            Assert.Same(secondReply, secondChannel.Receive());
            Assert.Equal(2, stoppedActivities.Count);
            Assert.Same(secondActivity, stoppedActivities[1]);
            Assert.All(stoppedActivities, activity => Assert.Equal(ActivityStatusCode.Unset, activity.Status));
        }
        finally
        {
            firstTransport.RaiseClosed();
            secondTransport.RaiseClosed();
            WcfInstrumentationActivitySource.Options = originalOptions;
        }
    }

    [Fact]
    public void Receive_PassesAmbiguousReplyThroughWithoutCompletingTheRequest()
    {
        var originalOptions = WcfInstrumentationActivitySource.Options;
        var stoppedActivities = new List<Activity>();
        using var listener = ListenToRecordedWcfStops(stoppedActivities);
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .SetSampler(new AlwaysOnSampler())
            .AddWcfInstrumentation()
            .Build();

        var transport = new RecordingDuplexChannel();
        var channel = new InstrumentedDuplexChannel(transport, TimeSpan.FromSeconds(30));

        try
        {
            using var request = CreateTwoWayRequest();
            channel.Send(request);

            using var unrelatedReply = CreateReply(new UniqueId(Guid.NewGuid()));
            transport.ReceiveMessage = unrelatedReply;
            Assert.Same(unrelatedReply, channel.Receive());
            Assert.Empty(stoppedActivities);

            using var ambiguousReply = CreateReply(request.Headers.MessageId!);
            var duplicateHeader = unrelatedReply.Headers.FindHeader("RelatesTo", "http://www.w3.org/2005/08/addressing");
            ambiguousReply.Headers.CopyHeaderFrom(unrelatedReply, duplicateHeader);
            Assert.Throws<MessageHeaderException>(() => ambiguousReply.Headers.RelatesTo);
            transport.ReceiveMessage = ambiguousReply;
            Assert.Same(ambiguousReply, channel.Receive());
            Assert.Empty(stoppedActivities);

            using var validReply = CreateReply(request.Headers.MessageId!);
            transport.ReceiveMessage = validReply;
            Assert.Same(validReply, channel.Receive());
            Assert.Equal(ActivityStatusCode.Unset, Assert.Single(stoppedActivities).Status);
        }
        finally
        {
            transport.RaiseClosed();
            WcfInstrumentationActivitySource.Options = originalOptions;
        }
    }

    [Fact]
    public void Receive_CompletesTelemetryWithoutReadingAnAmbiguousReplyAction()
    {
        var originalOptions = WcfInstrumentationActivitySource.Options;
        var stoppedActivities = new List<Activity>();
        using var listener = ListenToRecordedWcfStops(stoppedActivities);
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .SetSampler(new AlwaysOnSampler())
            .AddWcfInstrumentation()
            .Build();

        var transport = new RecordingDuplexChannel();
        var channel = new InstrumentedDuplexChannel(transport, TimeSpan.FromSeconds(30));

        try
        {
            using var request = CreateTwoWayRequest();
            channel.Send(request);

            using var reply = CreateReply(request.Headers.MessageId!);
            using var anotherMessage = Message.CreateMessage(MessageVersion.Soap11WSAddressing10, "urn:another-action");
            var duplicateHeader = anotherMessage.Headers.FindHeader("Action", "http://www.w3.org/2005/08/addressing");
            reply.Headers.CopyHeaderFrom(anotherMessage, duplicateHeader);
            Assert.Throws<MessageHeaderException>(() => reply.Headers.Action);

            transport.ReceiveMessage = reply;
            Assert.Same(reply, channel.Receive());
            var stoppedActivity = Assert.Single(stoppedActivities);
            Assert.Equal(ActivityStatusCode.Unset, stoppedActivity.Status);
            Assert.Null(stoppedActivity.GetTagItem(WcfInstrumentationConstants.AttributeSoapReplyAction));
        }
        finally
        {
            transport.RaiseClosed();
            WcfInstrumentationActivitySource.Options = originalOptions;
        }
    }

    [Fact]
    public void Send_TwoWaySuccessCompletesTelemetryWhenReplyArrives()
    {
        var enrichEvents = new List<string>();
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();

            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions
            {
                Enrich = (_, eventName, _) => enrichEvents.Add(eventName),
            };

            var inner = new RecordingDuplexChannel();
            var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(30));

            using var request = CreateTwoWayRequest();

            channel.Send(request);

            Assert.Empty(stoppedActivities);

            inner.ReceiveMessage = CreateReply(request.Headers.MessageId!);
            using var reply = channel.Receive();

            Assert.Single(stoppedActivities);
            Assert.Equal(
                [WcfEnrichEventNames.BeforeSendRequest, WcfEnrichEventNames.AfterReceiveReply],
                enrichEvents);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Receive_DoesNotChangeAmbientContextWhenReplyBelongsToAnotherCaller(bool sampled)
    {
        try
        {
            var stoppedActivities = new List<Activity>();
            var exportedActivities = new List<Activity>();
            using var listener = ListenToRecordedWcfStops(stoppedActivities);
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .SetSampler(sampled ? new AlwaysOnSampler() : new AlwaysOffSampler())
                .AddInMemoryExporter(exportedActivities)
                .AddWcfInstrumentation()
                .Build();

            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

            var inner = new RecordingDuplexChannel();
            var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(30));

            using var request = CreateTwoWayRequest();
            using (new Activity("OtherCaller").Start())
            {
                channel.Send(request);
            }

            using var current = new Activity("Current").Start();
            using var suppression = SuppressInstrumentationScope.Begin();

            inner.ReceiveMessage = CreateReply(request.Headers.MessageId!);
            using var reply = channel.Receive();

            Assert.Equal(sampled ? 1 : 0, stoppedActivities.Count);
            Assert.Empty(exportedActivities);
            Assert.Null(RequestTelemetryStateTracker.PopTelemetryState(reply, channel.ReplyCorrelationScope));
            Assert.Same(current, Activity.Current);
            Assert.True(Sdk.SuppressInstrumentation);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Send_TwoWayDoesNotChangeAmbientContextWhenExecutionContextFlowIsSuppressed(bool sampled)
    {
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .SetSampler(sampled ? new AlwaysOnSampler() : new AlwaysOffSampler())
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();

            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

            var inner = new RecordingDuplexChannel();
            var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(30));

            using var current = new Activity("Current").Start();
            using var request = CreateTwoWayRequest();

            using (ExecutionContext.SuppressFlow())
            {
                channel.Send(request);

                Assert.Same(current, Activity.Current);
                Assert.False(Sdk.SuppressInstrumentation);
                Assert.True(ExecutionContext.IsFlowSuppressed());

                inner.ReceiveMessage = CreateReply(request.Headers.MessageId!);
                using var reply = channel.Receive();

                Assert.Equal(sampled ? 1 : 0, stoppedActivities.Count);
                Assert.Same(current, Activity.Current);
                Assert.False(Sdk.SuppressInstrumentation);
                Assert.True(ExecutionContext.IsFlowSuppressed());
            }

            if (sampled)
            {
                Assert.Equal(current.SpanId, stoppedActivities[0].ParentSpanId);
            }
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Fact]
    public void Send_AllowsSuppressedExecutionContextFlow()
    {
        var inner = new RecordingDuplexChannel();
        var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(1));

        using (ExecutionContext.SuppressFlow())
        {
            channel.Send(Message.CreateMessage(MessageVersion.Soap11, "urn:test"));
        }

        Assert.True(inner.SendCalled);
    }

    [Fact]
    public void Send_AllowsNullInnerRemoteAddress()
    {
        var inner = new RecordingDuplexChannel { ReturnNullRemoteAddress = true };
        var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(1));

        channel.Send(Message.CreateMessage(MessageVersion.Soap11, "urn:test"));

        Assert.True(inner.SendCalled);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Send_FailurePreservesCallerContext(bool sampled)
    {
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .SetSampler(sampled ? new AlwaysOnSampler() : new AlwaysOffSampler())
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();

            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

            var inner = new RecordingDuplexChannel { SendException = new TimeoutException("Send failed.") };
            var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(30));
            using var request = CreateOneWayRequest();
            using var current = new Activity("Current").Start();

            Assert.Throws<TimeoutException>(() => channel.Send(request));

            Assert.Same(current, Activity.Current);
            Assert.False(Sdk.SuppressInstrumentation);
            Assert.Equal(sampled ? 1 : 0, stoppedActivities.Count);
            if (sampled)
            {
                Assert.Equal(ActivityStatusCode.Error, stoppedActivities[0].Status);
            }
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Fact]
    public void BeginReceive_AllowsNullAsyncCallback()
    {
        var inner = new RecordingDuplexChannel();
        var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(1));
        var state = new object();

        var asyncResult = channel.BeginReceive(callback: null, state);

        Assert.NotNull(asyncResult);
        Assert.NotNull(inner.LastBeginReceiveArgs);
        Assert.Null(inner.LastBeginReceiveArgs[0]);
        Assert.Same(state, inner.LastBeginReceiveArgs[1]);
    }

    [Fact]
    public void RequestAndEndRequest_PreserveCallerSynchronizationContext()
    {
        var previousSynchronizationContext = SynchronizationContext.Current;
        var callerSynchronizationContext = new TestSynchronizationContext();
        try
        {
            SynchronizationContext.SetSynchronizationContext(callerSynchronizationContext);
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .AddWcfInstrumentation()
                .Build();
            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

            var inner = new RecordingRequestChannel
            {
                OnRequest = () => Assert.Same(callerSynchronizationContext, SynchronizationContext.Current),
                OnEndRequest = _ => Assert.Same(callerSynchronizationContext, SynchronizationContext.Current),
            };
            var channel = (IRequestChannel)new InstrumentedRequestChannel(inner);
            using (var request = CreateOneWayRequest())
            using (var reply = channel.Request(request))
            {
                Assert.Same(callerSynchronizationContext, SynchronizationContext.Current);
            }

            using (var request = CreateOneWayRequest())
            using (var reply = channel.EndRequest(channel.BeginRequest(request, callback: null, state: null)))
            {
                Assert.Same(callerSynchronizationContext, SynchronizationContext.Current);
            }
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
            SynchronizationContext.SetSynchronizationContext(previousSynchronizationContext);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Begin_IndependentWorkerCallbackKeepsDispatcherContext(bool duplex, bool suppressDispatcherFlow)
    {
        try
        {
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .AddWcfInstrumentation()
                .Build();
            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

            var ambient = new AsyncLocal<object?> { Value = new object() };
            var dispatcherValue = new object();
            var dispatcherSynchronizationContext = new TestSynchronizationContext();
            Activity? dispatcherActivity = null;
            using var parent = new Activity("Parent").Start();
            using var request = CreateOneWayRequest();
            var invoked = false;

            void AssertDispatcherContext()
            {
                Assert.Same(dispatcherActivity, Activity.Current);
                Assert.True(Sdk.SuppressInstrumentation);
                Assert.Same(dispatcherValue, ambient.Value);
                Assert.Same(dispatcherSynchronizationContext, SynchronizationContext.Current);
                Assert.Equal(suppressDispatcherFlow, ExecutionContext.IsFlowSuppressed());
            }

            void Dispatch(AsyncCallback? callback, IAsyncResult result)
            {
                using (ExecutionContext.SuppressFlow())
                {
                    InvokeCallbackOnWorker(
                        innerResult =>
                        {
                            var previousSynchronizationContext = SynchronizationContext.Current;
                            SynchronizationContext.SetSynchronizationContext(dispatcherSynchronizationContext);
                            try
                            {
                                using var workerActivity = new Activity("Dispatcher").Start();
                                dispatcherActivity = workerActivity;
                                ambient.Value = dispatcherValue;
                                using var suppression = SuppressInstrumentationScope.Begin();
                                if (suppressDispatcherFlow)
                                {
                                    using var flowControl = ExecutionContext.SuppressFlow();
                                    callback!(innerResult);
                                    AssertDispatcherContext();
                                }
                                else
                                {
                                    callback!(innerResult);
                                    AssertDispatcherContext();
                                }
                            }
                            finally
                            {
                                SynchronizationContext.SetSynchronizationContext(previousSynchronizationContext);
                            }
                        },
                        result);
                }
            }

            void OnCompleted(IAsyncResult result)
            {
                invoked = true;
                AssertDispatcherContext();
            }

            if (duplex)
            {
                var channel = new InstrumentedDuplexChannel(new RecordingDuplexChannel { OnBeginSend = Dispatch }, TimeSpan.FromSeconds(30));
                channel.EndSend(channel.BeginSend(request, OnCompleted, state: null));
            }
            else
            {
                var channel = (IRequestChannel)new InstrumentedRequestChannel(new RecordingRequestChannel { OnBeginRequest = Dispatch });
                using var reply = channel.EndRequest(channel.BeginRequest(request, OnCompleted, state: null));
            }

            Assert.True(invoked);
            Assert.Same(parent, Activity.Current);
            Assert.False(Sdk.SuppressInstrumentation);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void End_InheritedCallbackKeepsDispatcherFlowAndRestoresInnerTelemetry(bool duplex, bool sampled)
        => AssertInheritedCallbackRestoresInnerTelemetry(duplex, sampled);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void End_OutsideCallbackRestoresCallerBaggageWhenSuppressingDownstream(bool duplex)
    {
        const string BaggageSlot = "otel.baggage";
        const string BaggageKey = "wcf-end";
        var originalOptions = WcfInstrumentationActivitySource.Options;
        _ = Baggage.Current;
        var originalBaggageSlot = RuntimeContext.GetValue(BaggageSlot);
        try
        {
            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };
            RuntimeContext.SetValue(BaggageSlot, null);
            Baggage.SetBaggage(BaggageKey, "caller");
            var callerSlot = RuntimeContext.GetValue(BaggageSlot);
            using var request = CreateOneWayRequest();

            void ObserveInnerEnd(IAsyncResult result)
            {
                Assert.True(Sdk.SuppressInstrumentation);
                Assert.Equal("caller", Baggage.GetBaggage(BaggageKey));
                Baggage.SetBaggage(BaggageKey, "transport");
            }

            if (duplex)
            {
                var inner = new RecordingDuplexChannel { OnEndSend = ObserveInnerEnd };
                var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(30));
                var result = channel.BeginSend(request, callback: null, state: null);
                channel.EndSend(result);
            }
            else
            {
                var inner = new RecordingRequestChannel { OnEndRequest = ObserveInnerEnd };
                var channel = (IRequestChannel)new InstrumentedRequestChannel(inner);
                var result = channel.BeginRequest(request, callback: null, state: null);
                using var reply = channel.EndRequest(result);
            }

            Assert.Same(callerSlot, RuntimeContext.GetValue(BaggageSlot));
            Assert.Equal("caller", Baggage.GetBaggage(BaggageKey));
            Assert.False(Sdk.SuppressInstrumentation);
        }
        finally
        {
            RuntimeContext.SetValue(BaggageSlot, originalBaggageSlot);
            WcfInstrumentationActivitySource.Options = originalOptions;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void End_DeferredCallbackUsesInnerContextWithBeginResult(bool duplex)
    {
        const string baggageSlotName = "otel.baggage";
        const string baggageKey = "wcf-callback";
        var originalOptions = WcfInstrumentationActivitySource.Options;
        _ = Baggage.Current;
        var originalBaggageSlot = RuntimeContext.GetValue(baggageSlotName);
        try
        {
            var stoppedActivities = new List<Activity>();
            using var provider = Sdk.CreateTracerProviderBuilder()
                .SetSampler(new AlwaysOnSampler())
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();
            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };
            using var callerActivity = new Activity("Caller").Start();
            using var request = CreateOneWayRequest();
            RuntimeContext.SetValue(baggageSlotName, null);
            Baggage.Current = default(Baggage).SetBaggage(baggageKey, "caller");
            ExecutionContext? requestContext = null;
            AsyncCallback? wrappedCallback = null;
            IAsyncResult? innerResult = null;
            IAsyncResult? beginResult = null;
            Activity? requestActivity = null;
            Activity? innerEndActivity = null;
            string? innerEndBaggage = null;

            void CaptureRequestContext(AsyncCallback? callback, IAsyncResult result)
            {
                requestContext = ExecutionContext.Capture();
                requestActivity = Activity.Current;
                wrappedCallback = callback;
                innerResult = result;
            }

            void ObserveInnerEnd(IAsyncResult result)
            {
                Assert.Same(innerResult, result);
                Assert.True(Sdk.SuppressInstrumentation);
                innerEndActivity = Activity.Current;
                innerEndBaggage = Baggage.GetBaggage(baggageKey);
            }

            void Complete(Action<IAsyncResult> end)
            {
                Assert.Same(callerActivity, Activity.Current);
                Assert.Equal("caller", Baggage.GetBaggage(baggageKey));
                Assert.False(Sdk.SuppressInstrumentation);
                Assert.NotNull(beginResult);
                end(beginResult);
                Assert.Same(callerActivity, Activity.Current);
                Assert.Equal("caller", Baggage.GetBaggage(baggageKey));
                Assert.False(Sdk.SuppressInstrumentation);
            }

            if (duplex)
            {
                var inner = new RecordingDuplexChannel { OnBeginSend = CaptureRequestContext, OnEndSend = ObserveInnerEnd };
                var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(30));
                beginResult = channel.BeginSend(request, _ => Complete(channel.EndSend), state: null);
            }
            else
            {
                var inner = new RecordingRequestChannel { OnBeginRequest = CaptureRequestContext, OnEndRequest = ObserveInnerEnd };
                var channel = (IRequestChannel)new InstrumentedRequestChannel(inner);
                beginResult = channel.BeginRequest(
                    request,
                    _ => Complete(result =>
                    {
                        using var reply = channel.EndRequest(result);
                    }),
                    state: null);
            }

            Assert.NotNull(requestContext);
            Assert.NotNull(wrappedCallback);
            Assert.NotNull(innerResult);
            Assert.NotNull(requestActivity);
            Assert.NotSame(callerActivity, requestActivity);
            ExecutionContext.Run(
                requestContext,
                _ =>
                {
                    RuntimeContext.SetValue(baggageSlotName, null);
                    Baggage.Current = default(Baggage).SetBaggage(baggageKey, "dispatcher");
                    wrappedCallback(innerResult);
                },
                state: null);

            Assert.Same(requestActivity, innerEndActivity);
            Assert.Equal("dispatcher", innerEndBaggage);
            Assert.Same(requestActivity, Assert.Single(stoppedActivities));
            Assert.Same(callerActivity, Activity.Current);
            Assert.Equal("caller", Baggage.GetBaggage(baggageKey));
            Assert.False(Sdk.SuppressInstrumentation);
        }
        finally
        {
            RuntimeContext.SetValue(baggageSlotName, originalBaggageSlot);
            WcfInstrumentationActivitySource.Options = originalOptions;
        }
    }

    [Fact]
    public async Task End_InheritedCallbackRestoresBaggageSlotInRuntimeContextProbes()
    {
        if (!ConfigureRuntimeContextSlot())
        {
            await RunInRuntimeContextProbesAsync(nameof(this.End_InheritedCallbackRestoresBaggageSlotInRuntimeContextProbes));
            return;
        }

        AssertInheritedCallbackRestoresInnerTelemetry(duplex: false, sampled: false);
        AssertInheritedCallbackRestoresInnerTelemetry(duplex: true, sampled: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Begin_InheritedCallbackPreservesIndependentSuppression(bool suppressDownstream)
    {
        const string slotName = "otel.suppress_instrumentation";
        try
        {
            using var provider = Sdk.CreateTracerProviderBuilder()
                .AddWcfInstrumentation()
                .Build();
            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions
            {
                SuppressDownstreamInstrumentation = suppressDownstream,
            };

            var invoked = false;
            object? dispatcherSlot = null;
            var inner = new RecordingRequestChannel
            {
                OnBeginRequest = (callback, result) =>
                {
                    Assert.Equal(suppressDownstream, Sdk.SuppressInstrumentation);
                    using var restoreDispatcherSlot = SuppressInstrumentationScope.Begin(false);
                    _ = SuppressInstrumentationScope.Enter();
                    dispatcherSlot = RuntimeContext.GetValue(slotName);
                    Assert.NotNull(dispatcherSlot);
                    callback!(result);
                    Assert.Same(dispatcherSlot, RuntimeContext.GetValue(slotName));
                },
                OnEndRequest = _ => Assert.Same(dispatcherSlot, RuntimeContext.GetValue(slotName)),
            };
            var channel = (IRequestChannel)new InstrumentedRequestChannel(inner);
            using var request = CreateOneWayRequest();
            _ = channel.BeginRequest(
                request,
                result =>
                {
                    invoked = true;
                    Assert.Same(dispatcherSlot, RuntimeContext.GetValue(slotName));
                    using var reply = channel.EndRequest(result);
                    Assert.Same(dispatcherSlot, RuntimeContext.GetValue(slotName));
                },
                state: null);

            Assert.True(invoked);
            Assert.False(Sdk.SuppressInstrumentation);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Fact]
    public void Begin_InheritedCallbackRestoresExactCallerSuppression()
    {
        const string slotName = "otel.suppress_instrumentation";
        try
        {
            using var provider = Sdk.CreateTracerProviderBuilder()
                .AddWcfInstrumentation()
                .Build();
            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };
            using var restoreCallerSlot = SuppressInstrumentationScope.Begin(false);
            _ = SuppressInstrumentationScope.Enter();
            var callerSlot = RuntimeContext.GetValue(slotName);
            Assert.NotNull(callerSlot);

            var inner = new RecordingRequestChannel
            {
                OnBeginRequest = (callback, result) =>
                {
                    Assert.NotSame(callerSlot, RuntimeContext.GetValue(slotName));
                    callback!(result);
                },
            };
            var channel = (IRequestChannel)new InstrumentedRequestChannel(inner);
            using var request = CreateOneWayRequest();
            _ = channel.BeginRequest(
                request,
                result =>
                {
                    Assert.Same(callerSlot, RuntimeContext.GetValue(slotName));
                    using var reply = channel.EndRequest(result);
                },
                state: null);
            Assert.Same(callerSlot, RuntimeContext.GetValue(slotName));
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Fact]
    public async Task Snapshot_RestoresDispatcherBaggageSlot()
    {
        const string baggageSlotName = "otel.baggage";
        if (!ConfigureRuntimeContextSlot())
        {
            await RunInRuntimeContextProbesAsync(nameof(this.Snapshot_RestoresDispatcherBaggageSlot));
            return;
        }

        _ = Baggage.Current;
        var originalSlot = RuntimeContext.GetValue(baggageSlotName);
        try
        {
            RuntimeContext.SetValue(baggageSlotName, null);
            Baggage.Current = Baggage.SetBaggage("wcf-callback", "caller");
            var callerSlot = RuntimeContext.GetValue(baggageSlotName);
            var snapshot = ClientChannelExecutionContext.Capture();

            foreach (var suppressFlow in new[] { false, true })
            {
                foreach (var throwInCallback in new[] { false, true })
                {
                    RuntimeContext.SetValue(baggageSlotName, null);
                    Baggage.Current = Baggage.SetBaggage("wcf-callback", "dispatcher");
                    var dispatcherSlot = RuntimeContext.GetValue(baggageSlotName);
                    Assert.NotSame(callerSlot, dispatcherSlot);

                    void InvokeCallback()
                    {
                        snapshot.Run(
                            () =>
                            {
                                Assert.Equal("caller", Baggage.GetBaggage("wcf-callback"));
                                Baggage.Current = Baggage.SetBaggage("wcf-callback", "callback");
                                if (throwInCallback)
                                {
                                    throw new InvalidOperationException("Callback failed.");
                                }
                            },
                            new ClientChannelExecutionContext.BeginInvocation());
                    }

                    if (suppressFlow)
                    {
                        using var flowControl = ExecutionContext.SuppressFlow();
                        if (throwInCallback)
                        {
                            Assert.Throws<InvalidOperationException>(InvokeCallback);
                        }
                        else
                        {
                            InvokeCallback();
                        }
                    }
                    else if (throwInCallback)
                    {
                        Assert.Throws<InvalidOperationException>(InvokeCallback);
                    }
                    else
                    {
                        InvokeCallback();
                    }

                    Assert.Same(dispatcherSlot, RuntimeContext.GetValue(baggageSlotName));
                    Assert.Equal("dispatcher", Baggage.GetBaggage("wcf-callback"));
                    RuntimeContext.SetValue(baggageSlotName, callerSlot);
                    Assert.Equal("caller", Baggage.GetBaggage("wcf-callback"));
                }
            }
        }
        finally
        {
            RuntimeContext.SetValue(baggageSlotName, originalSlot);
        }
    }

    [Fact]
    public async Task Begin_InheritedCallbacksHonorRegisteredBaggageCarrier()
    {
        if (!ConfigureRuntimeContextSlot())
        {
            await RunInRuntimeContextProbesAsync(nameof(this.Begin_InheritedCallbacksHonorRegisteredBaggageCarrier));
            return;
        }

        VerifyInheritedCallbackBaggage();
    }

    [Fact]
    public async Task Receive_UsesRequestBaggageWhenRequestActivityFlows()
    {
        if (!ConfigureRuntimeContextSlot())
        {
            await RunInRuntimeContextProbesAsync(nameof(this.Receive_UsesRequestBaggageWhenRequestActivityFlows));
            return;
        }

        VerifyReplyBaggageWithFlowedActivity();
    }

    [Fact]
    public async Task Begin_CallbackPreservesNestedExplicitSuppression()
    {
        if (!ConfigureRuntimeContextSlot())
        {
            await RunInRuntimeContextProbesAsync(nameof(this.Begin_CallbackPreservesNestedExplicitSuppression));
            return;
        }

        VerifyNestedExplicitSuppression();
    }

    [Fact]
    public async Task BeginAndEnd_RestoreCallerSuppressionSlot()
    {
        if (!ConfigureRuntimeContextSlot())
        {
            await RunInRuntimeContextProbesAsync(nameof(this.BeginAndEnd_RestoreCallerSuppressionSlot));
            return;
        }

        VerifyCallerSuppressionSlot();
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public void End_ForeignDispatcherKeepsItsOwnSuppression(bool duplex, bool suppressDownstream, bool suppressDispatcher)
    {
        const string requestName = "urn:test";
        var suppressionAtStop = new List<bool>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.DisplayName == requestName)
                {
                    suppressionAtStop.Add(Sdk.SuppressInstrumentation);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);

        try
        {
            var exported = new List<Activity>();
            using var provider = Sdk.CreateTracerProviderBuilder()
                .AddInMemoryExporter(exported)
                .AddWcfInstrumentation()
                .Build();
            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions
            {
                SuppressDownstreamInstrumentation = suppressDownstream,
            };

            using var request = CreateOneWayRequest();

            void CompleteOnDispatcher(IAsyncResult result, Action<IAsyncResult> complete)
            {
                InvokeCallbackOnWorker(
                    workerResult =>
                    {
                        using var dispatcher = new Activity("Dispatcher").Start();
                        using var suppression = SuppressInstrumentationScope.Begin(suppressDispatcher);
                        complete(workerResult);
                        Assert.Equal(suppressDispatcher, Sdk.SuppressInstrumentation);
                        Assert.Same(dispatcher, Activity.Current);
                    },
                    result);
            }

            if (duplex)
            {
                var channel = new InstrumentedDuplexChannel(new RecordingDuplexChannel(), TimeSpan.FromSeconds(30));
                CompleteOnDispatcher(channel.BeginSend(request, callback: null, state: null), channel.EndSend);
            }
            else
            {
                var channel = (IRequestChannel)new InstrumentedRequestChannel(new RecordingRequestChannel());
                CompleteOnDispatcher(
                    channel.BeginRequest(request, callback: null, state: null),
                    result =>
                    {
                        using var reply = channel.EndRequest(result);
                    });
            }

            Assert.Equal(suppressDispatcher, Assert.Single(suppressionAtStop));
            Assert.Equal(suppressDispatcher ? 0 : 1, exported.Count);
            Assert.False(Sdk.SuppressInstrumentation);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Begin_InheritedDeferredCallbackDoesNotRestoreStoppedCallerActivity(bool duplex)
    {
        try
        {
            using var provider = Sdk.CreateTracerProviderBuilder()
                .SetSampler(new AlwaysOnSampler())
                .AddWcfInstrumentation()
                .Build();
            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions();

            using var callerActivity = new Activity("Caller").Start();
            using var request = CreateOneWayRequest();
            ExecutionContext? requestContext = null;
            AsyncCallback? deferredCallback = null;
            IAsyncResult? innerResult = null;
            Activity? requestActivity = null;
            Activity? callbackActivity = null;
            var callbackInvoked = false;

            void Defer(AsyncCallback? callback, IAsyncResult result)
            {
                requestContext = ExecutionContext.Capture();
                deferredCallback = callback;
                innerResult = result;
                requestActivity = Activity.Current;
            }

            void DispatchAfterCallerStops(Func<AsyncCallback, IAsyncResult> begin, Action<IAsyncResult> end)
            {
                _ = begin(result =>
                {
                    callbackInvoked = true;
                    callbackActivity = Activity.Current;
                    end(result);
                });

                Assert.NotNull(requestContext);
                Assert.NotNull(deferredCallback);
                Assert.NotNull(innerResult);
                Assert.NotNull(requestActivity);
                Assert.Same(callerActivity, requestActivity.Parent);
                callerActivity.Stop();

                ExecutionContext.Run(
                    requestContext,
                    _ =>
                    {
                        Assert.Same(requestActivity, Activity.Current);
                        deferredCallback(innerResult);
                        Assert.Null(Activity.Current);
                    },
                    state: null);

                Assert.True(callbackInvoked);
                Assert.Null(callbackActivity);
                Assert.True(requestActivity.IsStopped);
            }

            if (duplex)
            {
                var channel = new InstrumentedDuplexChannel(new RecordingDuplexChannel { OnBeginSend = Defer }, TimeSpan.FromSeconds(30));
                DispatchAfterCallerStops(callback => channel.BeginSend(request, callback, state: null), channel.EndSend);
            }
            else
            {
                var channel = (IRequestChannel)new InstrumentedRequestChannel(new RecordingRequestChannel { OnBeginRequest = Defer });
                DispatchAfterCallerStops(
                    callback => channel.BeginRequest(request, callback, state: null),
                    result =>
                    {
                        using var reply = channel.EndRequest(result);
                    });
            }
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Fact]
    public void RequestContext_DoesNotRetainTelemetryState()
    {
        var (context, stateReference) = CaptureCompletedRequestContext();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(stateReference.TryGetTarget(out _));
        GC.KeepAlive(context);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void End_InheritedSuppressionStillExportsSpan(bool duplex)
    {
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .SetSampler(new AlwaysOnSampler())
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();
            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

            ExecutionContext? requestContext = null;
            void Dispatch(AsyncCallback? callback, IAsyncResult result)
            {
                Assert.True(Sdk.SuppressInstrumentation);
                requestContext = ExecutionContext.Capture();
                callback!(result);
            }

            using var request = CreateOneWayRequest();
            if (duplex)
            {
                var channel = new InstrumentedDuplexChannel(new RecordingDuplexChannel { OnBeginSend = Dispatch }, TimeSpan.FromSeconds(30));
                _ = channel.BeginSend(
                    request,
                    result => ExecutionContext.Run(
                        requestContext!,
                        _ =>
                        {
                            channel.EndSend(result);
                            Assert.False(Sdk.SuppressInstrumentation);
                        },
                        state: null),
                    state: null);
            }
            else
            {
                var channel = (IRequestChannel)new InstrumentedRequestChannel(new RecordingRequestChannel { OnBeginRequest = Dispatch });
                _ = channel.BeginRequest(
                    request,
                    result => ExecutionContext.Run(
                        requestContext!,
                        _ =>
                        {
                            using var reply = channel.EndRequest(result);
                            Assert.False(Sdk.SuppressInstrumentation);
                        },
                        state: null),
                    state: null);
            }

            Assert.Single(stoppedActivities);
            Assert.False(Sdk.SuppressInstrumentation);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Fact]
    public async Task EndRequest_ReservationReleaseBeforeStopStillExportsSpan()
    {
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .SetSampler(new AlwaysOnSampler())
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();
            using var enrichmentEntered = new ManualResetEventSlim();
            using var allowStop = new ManualResetEventSlim();
            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions
            {
                SuppressDownstreamInstrumentation = true,
                Enrich = (_, eventName, _) =>
                {
                    if (eventName == WcfEnrichEventNames.AfterReceiveReply)
                    {
                        enrichmentEntered.Set();
                        Assert.True(allowStop.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
                    }
                },
            };

            ExecutionContext? requestContext = null;
            Task? completionTask = null;
            var inner = new RecordingRequestChannel
            {
                OnBeginRequest = (callback, result) =>
                {
                    requestContext = ExecutionContext.Capture();
                    callback!(result);
                },
            };
            var channel = (IRequestChannel)new InstrumentedRequestChannel(inner);
            using var request = CreateOneWayRequest();
            _ = channel.BeginRequest(
                request,
                result =>
                {
                    using (ExecutionContext.SuppressFlow())
                    {
                        completionTask = Task.Run(
                            () => ExecutionContext.Run(
                                requestContext!,
                                _ =>
                                {
                                    using var reply = channel.EndRequest(result);
                                },
                                state: null),
                            TestContext.Current.CancellationToken);
                    }

                    Assert.True(enrichmentEntered.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
                },
                state: null);

            allowStop.Set();
            Assert.NotNull(completionTask);
            var completed = await Task.WhenAny(
                completionTask,
                Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            Assert.Same(completionTask, completed);
            await completionTask;
            Assert.Single(stoppedActivities);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EndRequest_PreservesSuppressionAlreadyOwnedByCaller(bool filtered)
    {
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .SetSampler(new AlwaysOnSampler())
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();
            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions
            {
                SuppressDownstreamInstrumentation = true,
                OutgoingRequestFilter = _ => !filtered,
            };

            var inner = new RecordingRequestChannel { OnBeginRequest = (callback, result) => callback!(result) };
            var channel = (IRequestChannel)new InstrumentedRequestChannel(inner);
            using var request = CreateOneWayRequest();
            using (SuppressInstrumentationScope.Begin())
            {
                _ = channel.BeginRequest(
                    request,
                    result =>
                    {
                        Assert.True(Sdk.SuppressInstrumentation);
                        using var reply = channel.EndRequest(result);
                        Assert.True(Sdk.SuppressInstrumentation);
                    },
                    state: null);

                Assert.True(Sdk.SuppressInstrumentation);
                Assert.Empty(stoppedActivities);
            }

            Assert.False(Sdk.SuppressInstrumentation);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Begin_InheritedCallbackMayRestoreExecutionContextFlow(bool duplex)
    {
        try
        {
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .AddWcfInstrumentation()
                .Build();
            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

            void Dispatch(AsyncCallback? callback, IAsyncResult result)
            {
                using (ExecutionContext.SuppressFlow())
                {
                    callback!(result);
                    Assert.True(ExecutionContext.IsFlowSuppressed());
                }
            }

            using var request = CreateOneWayRequest();
            if (duplex)
            {
                var channel = new InstrumentedDuplexChannel(new RecordingDuplexChannel { OnBeginSend = Dispatch }, TimeSpan.FromSeconds(30));
                _ = channel.BeginSend(
                    request,
                    result =>
                    {
                        Assert.True(ExecutionContext.IsFlowSuppressed());
                        ExecutionContext.RestoreFlow();
                        channel.EndSend(result);
                    },
                    state: null);
            }
            else
            {
                var channel = (IRequestChannel)new InstrumentedRequestChannel(new RecordingRequestChannel { OnBeginRequest = Dispatch });
                _ = channel.BeginRequest(
                    request,
                    result =>
                    {
                        Assert.True(ExecutionContext.IsFlowSuppressed());
                        ExecutionContext.RestoreFlow();
                        using var reply = channel.EndRequest(result);
                    },
                    state: null);
            }

            Assert.False(ExecutionContext.IsFlowSuppressed());
            Assert.False(Sdk.SuppressInstrumentation);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Fact]
    public void Begin_CallbackExecutionContextDoesNotRetainInnerActivity()
    {
        var (capturedContext, activityReference) = CaptureCompletedCallbackContext();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(activityReference.TryGetTarget(out _));
        GC.KeepAlive(capturedContext);
    }

    [Fact]
    public void EndInInnerContext_NestedCallbackKeepsItsOwnBaggage()
    {
        const string baggageSlotName = "otel.baggage";
        const string baggageKey = "wcf-callback";
        _ = Baggage.Current;
        var originalSlot = RuntimeContext.GetValue(baggageSlotName);
        try
        {
            SetBaggage("caller");
            Dispatch("outer-dispatcher", outerResult =>
                Dispatch("inner-dispatcher", _ =>
                    ((AsyncResultWithTelemetryState)outerResult).EndInInnerContext(
                        () => Assert.Equal("caller", Baggage.GetBaggage(baggageKey)))));
        }
        finally
        {
            RuntimeContext.SetValue(baggageSlotName, originalSlot);
        }

        static void SetBaggage(string value)
        {
            RuntimeContext.SetValue(baggageSlotName, null);
            Baggage.Current = Baggage.SetBaggage(baggageKey, value);
        }

        static void Dispatch(string dispatcherBaggage, AsyncCallback callback)
        {
            var callerContext = ClientChannelExecutionContext.Capture();
            var state = new RequestTelemetryState();
            state.EnterContext();
            try
            {
                var wrappedCallback = AsyncResultWithTelemetryState.GetAsyncCallback(
                    callback, state, callerContext, new ClientChannelExecutionContext.BeginInvocation());
                SetBaggage(dispatcherBaggage);
                wrappedCallback!(new FakeAsyncResult(asyncState: null));
            }
            finally
            {
                state.LeaveContext();
            }
        }
    }

    [Fact]
    public void EndRequest_OnAnotherWorkerKeepsItsOwnActivity()
    {
        const string baggageSlotName = "otel.baggage";
        const string baggageKey = "wcf-callback";
        _ = Baggage.Current;
        var originalBaggageSlot = RuntimeContext.GetValue(baggageSlotName);
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .SetSampler(new AlwaysOnSampler())
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();
            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

            var inner = new RecordingRequestChannel
            {
                OnBeginRequest = (callback, result) =>
                {
                    RuntimeContext.SetValue(baggageSlotName, null);
                    Baggage.Current = Baggage.SetBaggage(baggageKey, "dispatcher");
                    using var flowControl = ExecutionContext.SuppressFlow();
                    callback!(result);
                },
                OnEndRequest = _ =>
                {
                    Assert.Null(Activity.Current);
                    Assert.Equal("worker", Baggage.GetBaggage(baggageKey));
                },
            };
            var channel = (IRequestChannel)new InstrumentedRequestChannel(inner);
            using var request = CreateOneWayRequest();
            _ = channel.BeginRequest(
                request,
                result =>
                {
                    Assert.Null(Activity.Current);
                    var callbackThreadId = Environment.CurrentManagedThreadId;
                    Task.Factory.StartNew(
                        () =>
                        {
                            Assert.NotEqual(callbackThreadId, Environment.CurrentManagedThreadId);
                            Assert.Null(Activity.Current);
                            Baggage.Current = Baggage.SetBaggage(baggageKey, "worker");
                            using var reply = channel.EndRequest(result);
                            Assert.Equal("worker", Baggage.GetBaggage(baggageKey));
                        },
                        TestContext.Current.CancellationToken,
                        TaskCreationOptions.LongRunning,
                        TaskScheduler.Default).GetAwaiter().GetResult();
                    Assert.Null(Activity.Current);
                },
                state: null);

            Assert.Single(stoppedActivities);
            Assert.Null(Activity.Current);
        }
        finally
        {
            RuntimeContext.SetValue(baggageSlotName, originalBaggageSlot);
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    private static void AssertInheritedCallbackRestoresInnerTelemetry(bool duplex, bool sampled)
    {
        const string baggageSlotName = "otel.baggage";
        const string baggageKey = "wcf-callback";
        _ = Baggage.Current;
        var originalBaggageSlot = RuntimeContext.GetValue(baggageSlotName);
        try
        {
            var stoppedActivities = new List<Activity>();
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .SetSampler(sampled ? new AlwaysOnSampler() : new AlwaysOffSampler())
                .AddInMemoryExporter(stoppedActivities)
                .AddWcfInstrumentation()
                .Build();
            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

            using var parent = new Activity("Parent").Start();
            using var request = CreateOneWayRequest();
            var state = new object();
            var callerValue = new object();
            var dispatcherValue = new object();
            var ambient = new AsyncLocal<object?> { Value = callerValue };
            var originalCulture = System.Globalization.CultureInfo.CurrentCulture;
            var dispatcherCulture = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");
            RuntimeContext.SetValue(baggageSlotName, null);
            Baggage.Current = Baggage.SetBaggage(baggageKey, "caller");
            var callerBaggageSlot = RuntimeContext.GetValue(baggageSlotName);
            object? dispatcherBaggageSlot = null;
            IAsyncResult? expectedInnerResult = null;
            Activity? expectedInnerActivity = null;
            var completionCount = 0;

            void Dispatch(AsyncCallback? callback, IAsyncResult result)
            {
                Assert.True(Sdk.SuppressInstrumentation);
                expectedInnerResult = result;
                expectedInnerActivity = Activity.Current;
                Assert.Equal(!sampled, ReferenceEquals(parent, expectedInnerActivity));
                ambient.Value = dispatcherValue;
                System.Globalization.CultureInfo.CurrentCulture = dispatcherCulture;
                var previousSlot = RuntimeContext.GetValue(baggageSlotName);
                try
                {
                    RuntimeContext.SetValue(baggageSlotName, null);
                    Baggage.Current = Baggage.SetBaggage(baggageKey, "dispatcher");
                    dispatcherBaggageSlot = RuntimeContext.GetValue(baggageSlotName);
                    using (ExecutionContext.SuppressFlow())
                    {
                        callback!(result);
                        Assert.True(ExecutionContext.IsFlowSuppressed());
                    }

                    Assert.Same(parent, Activity.Current);
                    Assert.False(Sdk.SuppressInstrumentation);
                    Assert.Same(dispatcherValue, ambient.Value);
                    Assert.Equal(dispatcherCulture, System.Globalization.CultureInfo.CurrentCulture);
                    Assert.Same(dispatcherBaggageSlot, RuntimeContext.GetValue(baggageSlotName));
                    Assert.Equal("dispatcher", Baggage.GetBaggage(baggageKey));
                }
                finally
                {
                    RuntimeContext.SetValue(baggageSlotName, previousSlot);
                }
            }

            void AssertCallbackContext(object? callbackBaggageSlot)
            {
                Assert.True(ExecutionContext.IsFlowSuppressed());
                Assert.Null(ExecutionContext.Capture());
                Assert.Same(parent, Activity.Current);
                Assert.False(Sdk.SuppressInstrumentation);
                Assert.Same(dispatcherValue, ambient.Value);
                Assert.Equal(dispatcherCulture, System.Globalization.CultureInfo.CurrentCulture);
                Assert.Same(callbackBaggageSlot, RuntimeContext.GetValue(baggageSlotName));
                Assert.Equal("caller", Baggage.GetBaggage(baggageKey));
            }

            void ObserveInnerEnd(IAsyncResult result)
            {
                completionCount++;
                Assert.Same(expectedInnerResult, result);
                Assert.Same(state, result.AsyncState);
                Assert.True(ExecutionContext.IsFlowSuppressed());
                Assert.True(Sdk.SuppressInstrumentation);
                Assert.Same(expectedInnerActivity, Activity.Current);
                Assert.Equal("dispatcher", Baggage.GetBaggage(baggageKey));
                Assert.NotSame(dispatcherBaggageSlot, RuntimeContext.GetValue(baggageSlotName));
                Baggage.Current = Baggage.SetBaggage(baggageKey, "inner-end");
            }

            if (duplex)
            {
                var inner = new RecordingDuplexChannel { OnBeginSend = Dispatch, OnEndSend = ObserveInnerEnd };
                var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(30));
                _ = channel.BeginSend(
                    request,
                    result =>
                    {
                        var callbackBaggageSlot = RuntimeContext.GetValue(baggageSlotName);
                        AssertCallbackContext(callbackBaggageSlot);
                        channel.EndSend(result);
                        AssertCallbackContext(callbackBaggageSlot);
                        Baggage.Current = Baggage.SetBaggage(baggageKey, "callback");
                        Assert.Equal("callback", Baggage.GetBaggage(baggageKey));
                    },
                    state);
            }
            else
            {
                var inner = new RecordingRequestChannel { OnBeginRequest = Dispatch, OnEndRequest = ObserveInnerEnd };
                var channel = (IRequestChannel)new InstrumentedRequestChannel(inner);
                _ = channel.BeginRequest(
                    request,
                    result =>
                    {
                        var callbackBaggageSlot = RuntimeContext.GetValue(baggageSlotName);
                        AssertCallbackContext(callbackBaggageSlot);
                        using var reply = channel.EndRequest(result);
                        AssertCallbackContext(callbackBaggageSlot);
                        Baggage.Current = Baggage.SetBaggage(baggageKey, "callback");
                        Assert.Equal("callback", Baggage.GetBaggage(baggageKey));
                    },
                    state);
            }

            Assert.Equal(1, completionCount);
            Assert.Equal(sampled ? 1 : 0, stoppedActivities.Count);
            Assert.Same(parent, Activity.Current);
            Assert.False(Sdk.SuppressInstrumentation);
            Assert.False(ExecutionContext.IsFlowSuppressed());
            Assert.Same(callerValue, ambient.Value);
            Assert.Equal(originalCulture, System.Globalization.CultureInfo.CurrentCulture);
            Assert.Same(callerBaggageSlot, RuntimeContext.GetValue(baggageSlotName));
            Assert.Equal("caller", Baggage.GetBaggage(baggageKey));
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
            RuntimeContext.SetValue(baggageSlotName, originalBaggageSlot);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void VerifyReplyBaggageWithFlowedActivity()
    {
        const string slotName = "otel.baggage";
        const string key = "wcf-reply";
        var threadLocal = RuntimeContext.ContextSlotType == typeof(ThreadLocalRuntimeContextSlot<>);

        _ = Baggage.Current;
        var originalSlot = RuntimeContext.GetValue(slotName);
        var originalOptions = WcfInstrumentationActivitySource.Options;
        using var provider = Sdk.CreateTracerProviderBuilder()
            .SetSampler(new AlwaysOnSampler())
            .AddWcfInstrumentation()
            .Build();

        ExecutionContext? requestContext = null;
        Activity? requestActivity = null;
        var transport = new RecordingDuplexChannel
        {
            OnSend = () =>
            {
                requestContext = ExecutionContext.Capture();
                requestActivity = Activity.Current;
            },
        };
        var channel = new InstrumentedDuplexChannel(transport, TimeSpan.FromSeconds(30));
        try
        {
            string? replyBaggage = null;
            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions
            {
                Enrich = (_, eventName, _) =>
                {
                    if (eventName == WcfEnrichEventNames.AfterReceiveReply)
                    {
                        replyBaggage = Baggage.GetBaggage(key);
                        Baggage.Current = Baggage.Current.SetBaggage(key, "enrichment");
                    }
                },
            };

            RuntimeContext.SetValue(slotName, null);
            Baggage.Current = default(Baggage).SetBaggage(key, "sender");
            using var caller = new Activity("Caller").Start();
            using var request = CreateTwoWayRequest();
            channel.Send(request);
            Assert.NotNull(requestContext);
            Assert.NotNull(requestActivity);

            using var reply = CreateReply(request.Headers.MessageId!);
            transport.ReceiveMessage = reply;
            RuntimeContext.SetValue(slotName, null);
            Baggage.Current = default(Baggage).SetBaggage(key, "dispatcher");
            var dispatcherSlot = RuntimeContext.GetValue(slotName);
            ExecutionContext.Run(
                requestContext,
                _ =>
                {
                    Assert.Same(requestActivity, Activity.Current);
                    var priorSlot = RuntimeContext.GetValue(slotName);
                    var priorBaggage = threadLocal ? "dispatcher" : "sender";
                    Assert.Equal(priorBaggage, Baggage.GetBaggage(key));

                    Assert.Same(reply, channel.Receive());
                    Assert.Same(caller, Activity.Current);
                    Assert.Equal("sender", replyBaggage);
                    Assert.Same(priorSlot, RuntimeContext.GetValue(slotName));
                    Assert.Equal(priorBaggage, Baggage.GetBaggage(key));
                },
                state: null);

            Assert.True(requestActivity.IsStopped);
            Assert.Same(dispatcherSlot, RuntimeContext.GetValue(slotName));
            Assert.Equal("dispatcher", Baggage.GetBaggage(key));
        }
        finally
        {
            transport.RaiseClosed();
            WcfInstrumentationActivitySource.Options = originalOptions;
            RuntimeContext.SetValue(slotName, originalSlot);
        }
    }

    // Select the carrier before the .NET Framework JIT can initialize the baggage slot.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void VerifyInheritedCallbackBaggage()
    {
        const string slotName = "otel.baggage";
        const string key = "wcf-callback";
        var threadLocal = RuntimeContext.ContextSlotType == typeof(ThreadLocalRuntimeContextSlot<>);

        _ = Baggage.Current;
        var originalSlot = RuntimeContext.GetValue(slotName);
        using var provider = Sdk.CreateTracerProviderBuilder().AddWcfInstrumentation().Build();
        WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions();
        try
        {
            SetBaggage("caller");
            var callerSlot = RuntimeContext.GetValue(slotName);
            var callerContext = ExecutionContext.Capture()!;
            RuntimeContext.SetValue(slotName, null);
            object? flowedSlot = null;
            ExecutionContext.Run(callerContext, _ => flowedSlot = RuntimeContext.GetValue(slotName), state: null);
            Assert.Equal(!threadLocal, ReferenceEquals(callerSlot, flowedSlot));
            RuntimeContext.SetValue(slotName, callerSlot);

            // The default no longer matches the carrier of the registered baggage slot.
            RuntimeContext.ContextSlotType = threadLocal
                ? typeof(AsyncLocalRuntimeContextSlot<>)
                : typeof(ThreadLocalRuntimeContextSlot<>);

            using var parent = new Activity("Caller").Start();
            VerifyDispatch(inline: true, foreign: false);
            VerifyDispatch(inline: false, foreign: false);
            VerifyDispatch(inline: false, foreign: true);

            void VerifyDispatch(bool inline, bool foreign)
            {
                var initiatingThreadId = Environment.CurrentManagedThreadId;
                var expectedCallbackBaggage = threadLocal && !inline ? "dispatcher" : "caller";
                var completedCallbacks = 0;
                Action? replay = null;

                void Dispatch(AsyncCallback? callback, IAsyncResult result)
                {
                    var requestActivity = Activity.Current;
                    Assert.NotNull(requestActivity);
                    if (inline)
                    {
                        Invoke(result);
                    }
                    else if (foreign)
                    {
                        InvokeCallbackOnWorker(Invoke, result);
                    }
                    else
                    {
                        var requestContext = ExecutionContext.Capture()!;
                        replay = () => ExecutionContext.Run(requestContext, _ => Invoke(result), state: null);
                    }

                    void Invoke(IAsyncResult dispatcherResult)
                    {
                        Assert.Equal(foreign, initiatingThreadId != Environment.CurrentManagedThreadId);
                        Assert.Same(requestActivity, Activity.Current);
                        var previousSlot = RuntimeContext.GetValue(slotName);
                        try
                        {
                            SetBaggage("dispatcher");
                            var dispatcherSlot = RuntimeContext.GetValue(slotName);
                            callback!(dispatcherResult);
                            Assert.Same(dispatcherSlot, RuntimeContext.GetValue(slotName));
                            Assert.Equal("dispatcher", Baggage.GetBaggage(key));
                        }
                        finally
                        {
                            RuntimeContext.SetValue(slotName, previousSlot);
                        }
                    }
                }

                void ObserveCallback()
                {
                    completedCallbacks++;
                    Assert.Same(parent, Activity.Current);
                    Assert.Equal(expectedCallbackBaggage, Baggage.GetBaggage(key));
                    Baggage.Current = Baggage.Current.SetBaggage(key, "callback");
                }

                using var request = CreateOneWayRequest();
                var innerRequest = new RecordingRequestChannel { OnBeginRequest = Dispatch };
                var requestChannel = (IRequestChannel)new InstrumentedRequestChannel(innerRequest);
                _ = requestChannel.BeginRequest(
                    request,
                    result =>
                    {
                        ObserveCallback();
                        using var reply = requestChannel.EndRequest(result);
                    },
                    state: null);
                replay?.Invoke();
                replay = null;

                using var duplexRequest = CreateOneWayRequest();
                var innerDuplex = new RecordingDuplexChannel { OnBeginSend = Dispatch };
                var duplexChannel = new InstrumentedDuplexChannel(innerDuplex, TimeSpan.FromSeconds(30));
                _ = duplexChannel.BeginSend(
                    duplexRequest,
                    result =>
                    {
                        ObserveCallback();
                        duplexChannel.EndSend(result);
                    },
                    state: null);
                replay?.Invoke();
                Assert.Equal(2, completedCallbacks);
            }

            Assert.Same(callerSlot, RuntimeContext.GetValue(slotName));
            Assert.Equal("caller", Baggage.GetBaggage(key));
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
            RuntimeContext.SetValue(slotName, originalSlot);
        }

        static void SetBaggage(string value)
        {
            RuntimeContext.SetValue(slotName, null);
            Baggage.Current = default(Baggage).SetBaggage(key, value);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void VerifyNestedExplicitSuppression()
    {
        const string slotName = "otel.suppress_instrumentation";
        var threadLocal = RuntimeContext.ContextSlotType == typeof(ThreadLocalRuntimeContextSlot<>);

        ExecutionContext suppressedContext;
        using (SuppressInstrumentationScope.Begin())
        {
            suppressedContext = ExecutionContext.Capture()!;
        }

        var flowed = false;
        ExecutionContext.Run(suppressedContext, _ => flowed = Sdk.SuppressInstrumentation, state: null);
        Assert.Equal(!threadLocal, flowed);

        var exported = new List<Activity>();
        using var provider = Sdk.CreateTracerProviderBuilder()
            .AddInMemoryExporter(exported)
            .AddWcfInstrumentation()
            .Build();
        WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };
        try
        {
            foreach (var duplex in new[] { false, true })
            {
                foreach (var independentlySuppressed in new[] { false, true })
                {
                    RunScenario(duplex, independentlySuppressed, foreign: false);
                    if (!threadLocal)
                    {
                        RunScenario(duplex, independentlySuppressed, foreign: true);
                    }
                }
            }

            Assert.Equal(threadLocal ? 2 : 4, exported.Count);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }

        void RunScenario(bool duplex, bool independentlySuppressed, bool foreign)
        {
            var initialExportCount = exported.Count;
            Activity? requestActivity = null;
            object? dispatcherSlot = null;

            void Dispatch(AsyncCallback? callback, IAsyncResult result)
            {
                requestActivity = Activity.Current;
                Assert.NotNull(requestActivity);
                if (foreign)
                {
                    InvokeCallbackOnWorker(Invoke, result);
                }
                else
                {
                    Invoke(result);
                }

                void Invoke(IAsyncResult dispatcherResult)
                {
                    Assert.Same(requestActivity, Activity.Current);
                    Assert.True(Sdk.SuppressInstrumentation);

                    // WCF's scope must remain explicit when another instrumentor calls Enter.
                    var requestSlot = RuntimeContext.GetValue(slotName);
                    Assert.True(SuppressInstrumentationScope.Enter() < 0);
                    Assert.Same(requestSlot, RuntimeContext.GetValue(slotName));

                    using var dispatcherSuppression = independentlySuppressed ? SuppressInstrumentationScope.Begin(true) : null;
                    dispatcherSlot = RuntimeContext.GetValue(slotName);
                    callback!(dispatcherResult);
                    Assert.Equal(independentlySuppressed, Sdk.SuppressInstrumentation);
                    if (independentlySuppressed)
                    {
                        Assert.Same(dispatcherSlot, RuntimeContext.GetValue(slotName));
                    }
                }
            }

            void ObserveInnerEnd(IAsyncResult result)
            {
                Assert.True(Sdk.SuppressInstrumentation);
                if (independentlySuppressed)
                {
                    Assert.Same(dispatcherSlot, RuntimeContext.GetValue(slotName));
                }
            }

            void ObserveCallback()
            {
                Assert.Equal(independentlySuppressed, Sdk.SuppressInstrumentation);
                if (independentlySuppressed)
                {
                    Assert.Same(dispatcherSlot, RuntimeContext.GetValue(slotName));
                }
            }

            using var request = CreateOneWayRequest();
            if (duplex)
            {
                var inner = new RecordingDuplexChannel { OnBeginSend = Dispatch, OnEndSend = ObserveInnerEnd };
                var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(30));
                _ = channel.BeginSend(
                    request,
                    result =>
                    {
                        ObserveCallback();
                        channel.EndSend(result);
                        ObserveCallback();
                    },
                    state: null);
            }
            else
            {
                var inner = new RecordingRequestChannel { OnBeginRequest = Dispatch, OnEndRequest = ObserveInnerEnd };
                var channel = (IRequestChannel)new InstrumentedRequestChannel(inner);
                _ = channel.BeginRequest(
                    request,
                    result =>
                    {
                        ObserveCallback();
                        using var reply = channel.EndRequest(result);
                        ObserveCallback();
                    },
                    state: null);
            }

            Assert.NotNull(requestActivity);
            Assert.True(requestActivity.IsStopped);
            Assert.False(Sdk.SuppressInstrumentation);
            Assert.Equal(initialExportCount + (independentlySuppressed ? 0 : 1), exported.Count);
        }
    }

    // Keep SDK references out of the launching test so the .NET Framework JIT cannot
    // initialize suppression before the child selects the SDK context carrier.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void VerifyCallerSuppressionSlot()
    {
        const string suppressionSlotName = "otel.suppress_instrumentation";
        var threadLocal = RuntimeContext.ContextSlotType == typeof(ThreadLocalRuntimeContextSlot<>);

        Assert.False(Sdk.SuppressInstrumentation);
        ExecutionContext suppressedContext;
        using (SuppressInstrumentationScope.Begin())
        {
            suppressedContext = ExecutionContext.Capture()!;
        }

        var flowed = false;
        ExecutionContext.Run(suppressedContext, _ => flowed = Sdk.SuppressInstrumentation, null);
        Assert.Equal(!threadLocal, flowed);

        // The global default may differ from the type of the already registered suppression slot.
        RuntimeContext.ContextSlotType = threadLocal
            ? typeof(AsyncLocalRuntimeContextSlot<>)
            : typeof(ThreadLocalRuntimeContextSlot<>);

        var exported = new List<Activity>();
        using var provider = Sdk.CreateTracerProviderBuilder()
            .AddInMemoryExporter(exported)
            .AddWcfInstrumentation()
            .Build();
        WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };
        try
        {
            var traces = new List<(string Channel, bool CallerSuppressed, object? Before, object? AfterBegin, object? AfterEnd)>();
            foreach (var callerSuppressed in new[] { false, true })
            {
                using var restoreCallerSlot = SuppressInstrumentationScope.Begin(false);
                if (callerSuppressed)
                {
                    // Use a reference-counted SDK value distinct from WCF's explicit true value.
                    _ = SuppressInstrumentationScope.Enter();
                }

                var before = RuntimeContext.GetValue(suppressionSlotName);
                using (var request = CreateOneWayRequest())
                {
                    var inner = new RecordingRequestChannel
                    {
                        OnBeginRequest = (_, _) => Assert.True(Sdk.SuppressInstrumentation),
                        OnEndRequest = _ => Assert.True(Sdk.SuppressInstrumentation),
                    };
                    var channel = (IRequestChannel)new InstrumentedRequestChannel(inner);
                    var result = channel.BeginRequest(request, callback: null, state: null);
                    var afterBegin = RuntimeContext.GetValue(suppressionSlotName);
                    using var reply = channel.EndRequest(result);
                    traces.Add(("Request", callerSuppressed, before, afterBegin, RuntimeContext.GetValue(suppressionSlotName)));
                }

                RuntimeContext.SetValue(suppressionSlotName, before);
                using (var request = CreateOneWayRequest())
                {
                    var inner = new RecordingDuplexChannel
                    {
                        OnBeginSend = (_, _) => Assert.True(Sdk.SuppressInstrumentation),
                        OnEndSend = _ => Assert.True(Sdk.SuppressInstrumentation),
                    };
                    var channel = new InstrumentedDuplexChannel(inner, TimeSpan.FromSeconds(30));
                    var result = channel.BeginSend(request, callback: null, state: null);
                    var afterBegin = RuntimeContext.GetValue(suppressionSlotName);
                    channel.EndSend(result);
                    traces.Add(("Duplex", callerSuppressed, before, afterBegin, RuntimeContext.GetValue(suppressionSlotName)));
                }
            }

            Assert.All(traces, trace =>
            {
                Assert.True(ReferenceEquals(trace.Before, trace.AfterBegin), $"{trace.Channel} changed the caller slot during Begin (caller suppressed: {trace.CallerSuppressed}).");
                Assert.True(ReferenceEquals(trace.Before, trace.AfterEnd), $"{trace.Channel} changed the caller slot during End (caller suppressed: {trace.CallerSuppressed}).");
            });
            Assert.Equal(2, exported.Count);

            if (threadLocal)
            {
                ExecutionContext? requestContext = null;
                var inner = new RecordingRequestChannel
                {
                    OnBeginRequest = (_, _) => requestContext = ExecutionContext.Capture(),
                };
                var channel = (IRequestChannel)new InstrumentedRequestChannel(inner);
                using var request = CreateOneWayRequest();
                var result = channel.BeginRequest(request, callback: null, state: null);
                Assert.NotNull(requestContext);
                InvokeCallbackOnWorker(
                    workerResult => ExecutionContext.Run(
                        requestContext,
                        _ =>
                        {
                            using var suppression = SuppressInstrumentationScope.Begin();
                            var workerSlot = RuntimeContext.GetValue(suppressionSlotName);
                            using var reply = channel.EndRequest(workerResult);
                            Assert.Same(workerSlot, RuntimeContext.GetValue(suppressionSlotName));
                        },
                        state: null),
                    result);
                Assert.Equal(2, exported.Count);

                var dispatches = new List<(bool Foreign, object? Dispatcher, object? CallbackBefore, object? InnerEnd, object? CallbackAfter)>();
                foreach (var foreign in new[] { false, true })
                {
                    ExecutionContext? callbackContext = null;
                    AsyncCallback? wrappedCallback = null;
                    IAsyncResult? innerResult = null;
                    object? dispatcherSlot = null;
                    object? callbackBeforeEnd = null;
                    object? innerEndSlot = null;
                    object? callbackAfterEnd = null;
                    var callbackInner = new RecordingRequestChannel
                    {
                        OnBeginRequest = (callback, asyncResult) =>
                        {
                            callbackContext = ExecutionContext.Capture();
                            wrappedCallback = callback;
                            innerResult = asyncResult;
                        },
                        OnEndRequest = _ => innerEndSlot = RuntimeContext.GetValue(suppressionSlotName),
                    };
                    var callbackChannel = (IRequestChannel)new InstrumentedRequestChannel(callbackInner);
                    using var callbackRequest = CreateOneWayRequest();
                    _ = callbackChannel.BeginRequest(
                        callbackRequest,
                        callbackResult =>
                        {
                            callbackBeforeEnd = RuntimeContext.GetValue(suppressionSlotName);
                            using var reply = callbackChannel.EndRequest(callbackResult);
                            callbackAfterEnd = RuntimeContext.GetValue(suppressionSlotName);
                        },
                        state: null);
                    Assert.NotNull(callbackContext);
                    Assert.NotNull(wrappedCallback);
                    Assert.NotNull(innerResult);

                    void Dispatch(IAsyncResult asyncResult)
                    {
                        ExecutionContext.Run(
                            callbackContext,
                            _ =>
                            {
                                using var suppression = SuppressInstrumentationScope.Begin();
                                dispatcherSlot = RuntimeContext.GetValue(suppressionSlotName);
                                wrappedCallback(asyncResult);
                                Assert.Same(dispatcherSlot, RuntimeContext.GetValue(suppressionSlotName));
                            },
                            state: null);
                    }

                    if (foreign)
                    {
                        InvokeCallbackOnWorker(Dispatch, innerResult);
                    }
                    else
                    {
                        Dispatch(innerResult);
                    }

                    dispatches.Add((foreign, dispatcherSlot, callbackBeforeEnd, innerEndSlot, callbackAfterEnd));
                }

                Assert.All(dispatches, dispatch =>
                {
                    Assert.True(ReferenceEquals(dispatch.Dispatcher, dispatch.CallbackBefore), $"Callback changed the dispatcher slot (foreign: {dispatch.Foreign}).");
                    Assert.Same(dispatch.Dispatcher, dispatch.InnerEnd);
                    Assert.Same(dispatch.Dispatcher, dispatch.CallbackAfter);
                });
                Assert.Equal(2, exported.Count);
            }
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    private static bool ConfigureRuntimeContextSlot()
    {
        var slotType = Environment.GetEnvironmentVariable(RuntimeContextSlotTypeVariable);
        if (slotType == null)
        {
            return false;
        }

        RuntimeContext.ContextSlotType = slotType switch
        {
            "AsyncLocal" => typeof(AsyncLocalRuntimeContextSlot<>),
            "ThreadLocal" => typeof(ThreadLocalRuntimeContextSlot<>),
            _ => throw new InvalidOperationException($"Unexpected runtime context slot type: {slotType}"),
        };
        return true;
    }

    private static async Task RunInRuntimeContextProbesAsync(string methodName)
    {
        // A runtime context slot uses the carrier selected before its first access.
        var assemblyPath = typeof(InstrumentedChannelAsyncCallbackTests).Assembly.Location;
        var testMethod = $"{typeof(InstrumentedChannelAsyncCallbackTests).FullName}.{methodName}";
#if NETFRAMEWORK
        var executable = assemblyPath;
        var arguments = $"-method {testMethod} -noLogo -noColor";
#else
        var dotnetHostPath = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        var executable = string.IsNullOrEmpty(dotnetHostPath) ? "dotnet" : dotnetHostPath;
        var arguments = $"\"{assemblyPath}\" -method {testMethod} -noLogo -noColor";
#endif
        foreach (var requestedSlotType in new[] { "AsyncLocal", "ThreadLocal" })
        {
            var startInfo = new ProcessStartInfo(executable)
            {
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            startInfo.EnvironmentVariables[RuntimeContextSlotTypeVariable] = requestedSlotType;
            using var process = Process.Start(startInfo)!;
            try
            {
#if NETFRAMEWORK
                var standardOutput = process.StandardOutput.ReadToEndAsync();
                var standardError = process.StandardError.ReadToEndAsync();
#else
                var cancellationToken = TestContext.Current.CancellationToken;
                var standardOutput = process.StandardOutput.ReadToEndAsync(cancellationToken);
                var standardError = process.StandardError.ReadToEndAsync(cancellationToken);
#endif
                Assert.True(process.WaitForExit(30000), $"{requestedSlotType} probe for {methodName} timed out.");
                var output = string.Concat(await standardOutput, await standardError);
                Assert.True(process.ExitCode == 0, $"{requestedSlotType} probe for {methodName} failed: {output}");
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill();
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (ExecutionContext Context, WeakReference<RequestTelemetryState> StateReference) CaptureCompletedRequestContext()
    {
        var state = new RequestTelemetryState(suppressDownstreamInstrumentation: true);
        state.EnterContext();
        try
        {
            return (ExecutionContext.Capture()!, new WeakReference<RequestTelemetryState>(state));
        }
        finally
        {
            ClientChannelInstrumentation.AfterRequestCompleted(reply: null, state);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (ExecutionContext Context, WeakReference<Activity> ActivityReference) CaptureCompletedCallbackContext()
    {
        ExecutionContext? callbackContext = null;
        WeakReference<Activity>? activityReference = null;
        ClientChannelExecutionContext.RunIsolated(() =>
        {
            Activity.Current = null;
            var callerContext = ClientChannelExecutionContext.Capture();
            using var innerActivity = new Activity("Inner").Start();
            activityReference = new WeakReference<Activity>(innerActivity);
            var telemetryState = new RequestTelemetryState { Activity = innerActivity };
            telemetryState.EnterContext();

            var callback = AsyncResultWithTelemetryState.GetAsyncCallback(
                _ => callbackContext = ExecutionContext.Capture(),
                telemetryState,
                callerContext,
                new ClientChannelExecutionContext.BeginInvocation());
            callback!(new FakeAsyncResult(null));
            telemetryState.LeaveContext();
        });

        return (callbackContext!, activityReference!);
    }

    private static ActivityListener ListenToRecordedWcfStops(List<Activity> stoppedActivities)
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == WcfInstrumentationActivitySource.ActivitySource.Name,
            ActivityStopped = activity =>
            {
                if (activity.Recorded)
                {
                    stoppedActivities.Add(activity);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    // WCF's RequestReplyCorrelator assigns a MessageId to outgoing request messages before they
    // reach the channel, which is what allows the reply to be correlated with the request.
    private static Message CreateTwoWayRequest()
    {
        var message = Message.CreateMessage(MessageVersion.Soap11WSAddressing10, "urn:test");
        message.Headers.MessageId = new UniqueId(Guid.NewGuid());
        message.Properties.Add(
            TelemetryContextMessageProperty.Name,
            new TelemetryContextMessageProperty(new Dictionary<string, ActionMetadata>
            {
                ["urn:test"] = new ActionMetadata(contractName: null, operationName: "Test", isOneWay: false),
            }));
        return message;
    }

    private static Message CreateOneWayRequest()
    {
        var message = Message.CreateMessage(MessageVersion.Soap11, "urn:test");
        message.Properties.Add(
            TelemetryContextMessageProperty.Name,
            new TelemetryContextMessageProperty(new Dictionary<string, ActionMetadata>
            {
                ["urn:test"] = new ActionMetadata(contractName: null, operationName: "Test", isOneWay: true),
            }));
        return message;
    }

    private static void InvokeCallbackOnWorker(AsyncCallback? callback, IAsyncResult result)
        => InvokeCallbackOnWorker(callback, result, afterCallback: null);

    private static void InvokeCallbackOnWorker(AsyncCallback? callback, IAsyncResult result, Action? afterCallback)
        => InvokeCallbackOnWorker(callback, result, beforeCallback: null, afterCallback);

    private static void InvokeCallbackOnWorker(
        AsyncCallback? callback,
        IAsyncResult result,
        Action? beforeCallback,
        Action? afterCallback)
    {
        using var callbackStarted = new ManualResetEventSlim();
        var initiatingThreadId = Environment.CurrentManagedThreadId;
        var callbackTask = Task.Run(
            () =>
            {
                callbackStarted.Set();
                Assert.NotEqual(initiatingThreadId, Environment.CurrentManagedThreadId);
                beforeCallback?.Invoke();
                try
                {
                    callback?.Invoke(result);
                }
                finally
                {
                    afterCallback?.Invoke();
                }
            },
            TestContext.Current.CancellationToken);

        Assert.True(callbackStarted.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        callbackTask.GetAwaiter().GetResult();
    }

    private static Message CreateReply(UniqueId relatesTo)
    {
        var reply = Message.CreateMessage(MessageVersion.Soap11WSAddressing10, "urn:reply");
        reply.Headers.RelatesTo = relatesTo;
        return reply;
    }

    private sealed class ThrowingInjectPropagator(Exception exception) : TextMapPropagator
    {
        public override ISet<string>? Fields => null;

        public override PropagationContext Extract<T>(PropagationContext context, T carrier, Func<T, string, IEnumerable<string>?> getter)
            => context;

        public override void Inject<T>(PropagationContext context, T carrier, Action<T, string, string> setter)
            => throw exception;
    }

    private sealed class FakeAsyncResult : IAsyncResult
    {
        public FakeAsyncResult(object? asyncState, bool completedSynchronously = true)
        {
            this.AsyncState = asyncState;
            this.CompletedSynchronously = completedSynchronously;
        }

        public object? AsyncState { get; }

        public WaitHandle AsyncWaitHandle { get; } = new ManualResetEvent(initialState: true);

        public bool CompletedSynchronously { get; }

        public bool IsCompleted => true;
    }

    private sealed class TestSynchronizationContext : SynchronizationContext
    {
    }

    private abstract class RecordingChannel : IChannel
    {
        private EventHandler? closed;
        private EventHandler? faulted;

        event EventHandler ICommunicationObject.Closed
        {
            add => this.closed += value;
            remove => this.closed -= value;
        }

        event EventHandler ICommunicationObject.Closing
        {
            add
            {
            }

            remove
            {
            }
        }

        event EventHandler ICommunicationObject.Faulted
        {
            add => this.faulted += value;
            remove => this.faulted -= value;
        }

        event EventHandler ICommunicationObject.Opened
        {
            add
            {
            }

            remove
            {
            }
        }

        event EventHandler ICommunicationObject.Opening
        {
            add
            {
            }

            remove
            {
            }
        }

        public CommunicationState State => CommunicationState.Opened;

        public virtual T? GetProperty<T>()
            where T : class
            => default;

        public void RaiseClosed() => this.closed?.Invoke(this, EventArgs.Empty);

        public void RaiseFaulted() => this.faulted?.Invoke(this, EventArgs.Empty);

        public void Abort()
        {
        }

        public IAsyncResult BeginClose(AsyncCallback callback, object state)
            => new FakeAsyncResult(state);

        public IAsyncResult BeginClose(TimeSpan timeout, AsyncCallback callback, object state)
            => new FakeAsyncResult(state);

        public IAsyncResult BeginOpen(AsyncCallback callback, object state)
            => new FakeAsyncResult(state);

        public IAsyncResult BeginOpen(TimeSpan timeout, AsyncCallback callback, object state)
            => new FakeAsyncResult(state);

        public void Close()
        {
        }

        public void Close(TimeSpan timeout)
        {
        }

        public void EndClose(IAsyncResult result)
        {
        }

        public void EndOpen(IAsyncResult result)
        {
        }

        public void Open()
        {
        }

        public void Open(TimeSpan timeout)
        {
        }
    }

    private sealed class RecordingRequestChannel : RecordingChannel, IRequestChannel
    {
        public bool CompleteSynchronously { get; init; } = true;

        public Exception? BeginRequestException { get; init; }

        public Exception? EndRequestException { get; init; }

        public Exception? RequestException { get; init; }

        public Action<AsyncCallback?, IAsyncResult>? OnBeginRequest { get; init; }

        public Action? OnRequest { get; init; }

        public Action<IAsyncResult>? OnEndRequest { get; init; }

        public object?[]? LastBeginRequestArgs { get; private set; }

        public EndpointAddress RemoteAddress { get; } = new("net.tcp://localhost/Service");

        public Uri Via { get; } = new("net.tcp://localhost/Service");

        public Message Request(Message message)
        {
            this.OnRequest?.Invoke();
            if (this.RequestException != null)
            {
                throw this.RequestException;
            }

            return Message.CreateMessage(MessageVersion.Soap11, "urn:reply");
        }

        public Message Request(Message message, TimeSpan timeout)
            => this.Request(message);

        public IAsyncResult BeginRequest(Message message, AsyncCallback callback, object state)
        {
            if (this.BeginRequestException != null)
            {
                throw this.BeginRequestException;
            }

            this.LastBeginRequestArgs = [message, callback, state];
            var result = new FakeAsyncResult(state, this.CompleteSynchronously);
            this.OnBeginRequest?.Invoke(callback, result);
            return result;
        }

        public IAsyncResult BeginRequest(Message message, TimeSpan timeout, AsyncCallback callback, object state)
        {
            if (this.BeginRequestException != null)
            {
                throw this.BeginRequestException;
            }

            this.LastBeginRequestArgs = [message, timeout, callback, state];
            var result = new FakeAsyncResult(state, this.CompleteSynchronously);
            this.OnBeginRequest?.Invoke(callback, result);
            return result;
        }

        public Message EndRequest(IAsyncResult result)
        {
            this.OnEndRequest?.Invoke(result);
            if (this.EndRequestException != null)
            {
                throw this.EndRequestException;
            }

            return Message.CreateMessage(MessageVersion.Soap11, "urn:reply");
        }
    }

    private sealed class RecordingDuplexChannel : RecordingChannel, IDuplexChannel
    {
        public bool CompleteSynchronously { get; init; } = true;

        public object?[]? LastBeginReceiveArgs { get; private set; }

        public object?[]? LastBeginSendArgs { get; private set; }

        public Exception? EndSendException { get; init; }

        public Exception? SendException { get; init; }

        public Action? OnSend { get; set; }

        public Action<AsyncCallback?, IAsyncResult>? OnBeginSend { get; init; }

        public Action<IAsyncResult>? OnEndSend { get; init; }

        public Message? ReceiveMessage { get; set; }

        public bool ReturnNullRemoteAddress { get; init; }

        public bool SendCalled { get; private set; }

        public EndpointAddress LocalAddress { get; } = new("net.tcp://localhost/Local");

        public EndpointAddress RemoteAddress => this.ReturnNullRemoteAddress ? null! : new("net.tcp://localhost/Service");

        public Uri Via { get; } = new("net.tcp://localhost/Service");

        public void Send(Message message)
        {
            this.SendCalled = true;
            this.OnSend?.Invoke();
            if (this.SendException != null)
            {
                throw this.SendException;
            }
        }

        public void Send(Message message, TimeSpan timeout)
        {
            this.SendCalled = true;
            this.OnSend?.Invoke();
            if (this.SendException != null)
            {
                throw this.SendException;
            }
        }

        public IAsyncResult BeginSend(Message message, AsyncCallback callback, object state)
        {
            this.LastBeginSendArgs = [message, callback, state];
            var result = new FakeAsyncResult(state, this.CompleteSynchronously);
            this.OnBeginSend?.Invoke(callback, result);
            return result;
        }

        public IAsyncResult BeginSend(Message message, TimeSpan timeout, AsyncCallback callback, object state)
        {
            this.LastBeginSendArgs = [message, timeout, callback, state];
            var result = new FakeAsyncResult(state, this.CompleteSynchronously);
            this.OnBeginSend?.Invoke(callback, result);
            return result;
        }

        public void EndSend(IAsyncResult result)
        {
            this.OnEndSend?.Invoke(result);
            if (this.EndSendException != null)
            {
                throw this.EndSendException;
            }
        }

        public Message Receive()
            => this.ReceiveMessage ?? Message.CreateMessage(MessageVersion.Soap11, "urn:reply");

        public Message Receive(TimeSpan timeout)
            => this.ReceiveMessage ?? Message.CreateMessage(MessageVersion.Soap11, "urn:reply");

        public IAsyncResult BeginReceive(AsyncCallback callback, object state)
        {
            this.LastBeginReceiveArgs = [callback, state];
            return new FakeAsyncResult(state);
        }

        public IAsyncResult BeginReceive(TimeSpan timeout, AsyncCallback callback, object state)
        {
            this.LastBeginReceiveArgs = [timeout, callback, state];
            return new FakeAsyncResult(state);
        }

        public Message EndReceive(IAsyncResult result)
            => Message.CreateMessage(MessageVersion.Soap11, "urn:reply");

        public bool TryReceive(TimeSpan timeout, out Message message)
        {
            message = Message.CreateMessage(MessageVersion.Soap11, "urn:reply");
            return true;
        }

        public IAsyncResult BeginTryReceive(TimeSpan timeout, AsyncCallback callback, object state)
            => new FakeAsyncResult(state);

        public bool EndTryReceive(IAsyncResult result, out Message message)
        {
            message = Message.CreateMessage(MessageVersion.Soap11, "urn:reply");
            return true;
        }

        public bool WaitForMessage(TimeSpan timeout)
            => true;

        public IAsyncResult BeginWaitForMessage(TimeSpan timeout, AsyncCallback callback, object state)
            => new FakeAsyncResult(state);

        public bool EndWaitForMessage(IAsyncResult result)
            => true;
    }
}

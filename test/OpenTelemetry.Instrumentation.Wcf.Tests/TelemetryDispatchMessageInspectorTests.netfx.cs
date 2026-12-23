// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

#if NETFRAMEWORK
using System.Collections.Concurrent;
using System.Diagnostics;
using System.ServiceModel;
using System.ServiceModel.Channels;
using System.ServiceModel.Dispatcher;
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Instrumentation.Wcf.Implementation;
using OpenTelemetry.Tests;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.Wcf.Tests;

[Collection("WCF")]
public class TelemetryDispatchMessageInspectorTests : IClassFixture<WeaverFixture>, IDisposable
{
    private readonly ITestOutputHelper output;
    private readonly Uri serviceBaseUri;
    private readonly ServiceHost serviceHost;
    private readonly WeaverFixture weaver;

    public TelemetryDispatchMessageInspectorTests(
        WeaverFixture weaver,
        ITestOutputHelper outputHelper)
    {
        this.output = outputHelper;
        this.weaver = weaver;

        var retryCount = 5;
        ServiceHost? createdHost = null;
        while (retryCount > 0)
        {
            try
            {
                this.serviceBaseUri = new Uri($"net.tcp://localhost:{TcpPortProvider.GetOpenPort()}/");
                createdHost = new ServiceHost(new Service(), this.serviceBaseUri);
                var endpoint = createdHost.AddServiceEndpoint(
                    typeof(IServiceContract),
                    new NetTcpBinding(),
                    "/Service");
                endpoint.Behaviors.Add(new TelemetryEndpointBehavior());
                createdHost.Open();
                break;
            }
            catch (Exception ex)
            {
                this.output.WriteLine(ex.ToString());
                if (createdHost?.State == CommunicationState.Faulted)
                {
                    createdHost.Abort();
                }
                else
                {
                    createdHost?.Close();
                }

                createdHost = null;
                retryCount--;
            }
        }

        if (createdHost == null || this.serviceBaseUri == null)
        {
            throw new InvalidOperationException("ServiceHost could not be started.");
        }

        this.serviceHost = createdHost;
    }

    public void Dispose() => this.serviceHost?.Close();

    [Theory]
    [MemberData(nameof(TelemetryBindingElementForHttpTests.IncomingRequestTestData), MemberType = typeof(TelemetryBindingElementForHttpTests))]
    public async Task IncomingRequestInstrumentationTest(
        bool emitOldAttributes,
        bool emitNewAttributes,
        bool instrument,
        bool filter,
        bool unused,
        bool includeVersion,
        bool enrich,
        bool enrichmentException,
        bool emptyOrNullAction)
    {
        _ = Assert.IsType<bool>(unused);

        using var scope = SemanticConventionScope.Get(emitOldAttributes, emitNewAttributes);

        List<Activity> stoppedActivities = [];

        using var activityListener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            ActivityStopped = stoppedActivities.Add,
        };

        ActivitySource.AddActivityListener(activityListener);

        var sampler = new WcfTestSampler();

        TracerProvider? tracerProvider = null;
        if (instrument)
        {
            tracerProvider = Sdk.CreateTracerProviderBuilder()
                .SetSampler(sampler)
                .AddWcfInstrumentation(options =>
                {
                    if (enrich)
                    {
                        options.Enrich = enrichmentException
                            ? (_, _, _) => throw new Exception("Failure whilst enriching activity")
                            : (activity, eventName, _) =>
                            {
                                switch (eventName)
                                {
                                    case WcfEnrichEventNames.AfterReceiveRequest:
                                        activity.SetTag("server.afterreceiverequest", WcfEnrichEventNames.AfterReceiveRequest);
                                        break;
                                    case WcfEnrichEventNames.BeforeSendReply:
                                        activity.SetTag("server.beforesendreply", WcfEnrichEventNames.BeforeSendReply);
                                        break;
                                    default:
                                        break;
                                }
                            };
                    }

                    options.IncomingRequestFilter = _ => !filter;
                    options.SetSoapMessageVersion = includeVersion;
                })
                .Build();
        }

        var client = new ServiceClient(
            new NetTcpBinding(),
            new EndpointAddress(new Uri(this.serviceBaseUri, "/Service")));
        try
        {
            if (emptyOrNullAction)
            {
                await client.ExecuteWithEmptyActionNameAsync(
                    new ServiceRequest(
                        payload: "Hello Open Telemetry!"));
            }
            else
            {
                await client.ExecuteAsync(
                    new ServiceRequest(
                        payload: "Hello Open Telemetry!"));
            }
        }
        finally
        {
            client.AbortOrClose();
            tracerProvider?.Shutdown();
            tracerProvider?.Dispose();

            WcfInstrumentationActivitySource.Options = null;
        }

        if (instrument && !filter)
        {
            Assert.NotEmpty(stoppedActivities);
            var activity = Assert.Single(stoppedActivities);

            if (emptyOrNullAction)
            {
                Assert.Equal(WcfInstrumentationActivitySource.IncomingRequestActivityName, activity.DisplayName);
                var expectedRpcMethod = emitNewAttributes ? "http://opentelemetry.io/Service/ExecuteWithEmptyActionName" : "ExecuteWithEmptyActionName";
                Assert.Equal(expectedRpcMethod, activity.TagObjects.FirstOrDefault(t => t.Key == SemanticConventions.AttributeRpcMethod).Value);
                Assert.Equal("http://opentelemetry.io/Service/ExecuteWithEmptyActionNameResponse", activity.TagObjects.FirstOrDefault(t => t.Key == WcfInstrumentationConstants.AttributeSoapReplyAction).Value);
            }
            else
            {
                Assert.Equal("http://opentelemetry.io/Service/Execute", activity.DisplayName);
                var expectedRpcMethod = emitNewAttributes ? "http://opentelemetry.io/Service/Execute" : "Execute";
                Assert.Equal(expectedRpcMethod, activity.TagObjects.FirstOrDefault(t => t.Key == SemanticConventions.AttributeRpcMethod).Value);
                Assert.Equal("http://opentelemetry.io/Service/ExecuteResponse", activity.TagObjects.FirstOrDefault(t => t.Key == WcfInstrumentationConstants.AttributeSoapReplyAction).Value);
            }

            if (includeVersion)
            {
                Assert.Equal("Soap12 (http://www.w3.org/2003/05/soap-envelope) Addressing10 (http://www.w3.org/2005/08/addressing)", activity.TagObjects.FirstOrDefault(t => t.Key == WcfInstrumentationConstants.AttributeSoapMessageVersion).Value);
            }

            if (enrich && !enrichmentException)
            {
                Assert.Equal(WcfEnrichEventNames.AfterReceiveRequest, activity.TagObjects.Single(t => t.Key == "server.afterreceiverequest").Value);
                Assert.Equal(WcfEnrichEventNames.BeforeSendReply, activity.TagObjects.Single(t => t.Key == "server.beforesendreply").Value);
            }

            WcfTestHelpers.AssertIncomingRequestActivityCommon(
                activity,
                this.serviceBaseUri,
                emitOldAttributes,
                emitNewAttributes);

            var incomingRequestTags = Assert.IsType<KeyValuePair<string, object?>[]>(sampler.IncomingRequestTags);
            WcfSamplerTestHelpers.AssertIncomingRequestSamplingTags(
                emitOldAttributes,
                emitNewAttributes,
                incomingRequestTags,
                this.serviceBaseUri,
                emptyOrNullAction);

            if (emitNewAttributes && !emitOldAttributes && !enrich && DockerHelper.IsAvailable(DockerPlatform.Linux))
            {
                await WeaverTelemetryVerifier.VerifyAsync(
                    (stoppedActivities, []),
                    WcfInstrumentationActivitySource.SemanticConventionsVersionNew,
                    this.weaver,
                    this.output,
                    WcfTestHelpers.WeaverSuppressions,
                    cancellationToken: TestContext.Current.CancellationToken);
            }
        }
        else
        {
            Assert.Empty(stoppedActivities);
            Assert.Null(sampler.IncomingRequestTags);
        }
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public async Task RecordExceptionTest(
        bool recordException,
        bool triggerException,
        bool runAsync)
    {
        List<Activity> stoppedActivities = [];
        List<Activity> startedActivities = [];

        List<Exception> recordedExceptions = [];
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            ActivityStarted = startedActivities.Add,
            ActivityStopped = stoppedActivities.Add,
        };

        activityListener.ExceptionRecorder += (activity, ex, ref tags) =>
        {
            recordedExceptions.Add(ex);
        };

        ActivitySource.AddActivityListener(activityListener);

        var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddWcfInstrumentation(options =>
            {
                options.RecordException = recordException;
            })
            .Build();

        var client = new ServiceClient(
            new NetTcpBinding(),
            new EndpointAddress(new Uri(this.serviceBaseUri, "/Service")));
        try
        {
            if (triggerException)
            {
                if (runAsync)
                {
                    await client.ErrorAsync();
                }
                else
                {
                    client.ErrorSynchronous();
                }
            }
            else
            {
                if (runAsync)
                {
                    await client.ExecuteAsync(
                        new ServiceRequest(
                            payload: "Hello Open Telemetry!"));
                }
                else
                {
                    client.ExecuteSynchronous(
                        new ServiceRequest(
                            payload: "Hello Open Telemetry!"));
                }
            }
        }
        catch (Exception)
        {
        }
        finally
        {
            startedActivities[0].AddTag(nameof(recordException), recordException);
            startedActivities[0].AddTag(nameof(triggerException), triggerException);
            startedActivities[0].AddTag(nameof(runAsync), runAsync);

            client.AbortOrClose();
            tracerProvider?.Shutdown();
            tracerProvider?.Dispose();

            WcfInstrumentationActivitySource.Options = null;
        }

        Assert.NotEmpty(stoppedActivities);
        var activity = Assert.Single(stoppedActivities);

        if (recordException && triggerException)
        {
            Assert.All(recordedExceptions, e => Assert.IsType<Exception>(e));
        }
        else
        {
            Assert.Empty(recordedExceptions);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RecordExceptionWithNewRpcAttributesStopsFaultedActivity(bool runAsync)
    {
        using var scope = SemanticConventionScope.Get(emitOldAttributes: false, emitNewAttributes: true);

        List<Activity> stoppedActivities = [];
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            ActivityStopped = stoppedActivities.Add,
        };

        ActivitySource.AddActivityListener(activityListener);

        var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddWcfInstrumentation(options =>
            {
                options.RecordException = true;
            })
            .Build();

        var client = new ServiceClient(
            new NetTcpBinding(),
            new EndpointAddress(new Uri(this.serviceBaseUri, "/Service")));
        try
        {
            if (runAsync)
            {
                await client.ErrorAsync();
            }
            else
            {
                client.ErrorSynchronous();
            }
        }
        catch (Exception)
        {
        }
        finally
        {
            client.AbortOrClose();
            tracerProvider?.Shutdown();
            tracerProvider?.Dispose();

            WcfInstrumentationActivitySource.Options = null;
        }

        Assert.NotEmpty(stoppedActivities);
        var activity = Assert.Single(stoppedActivities);

        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        Assert.Equal(WcfInstrumentationConstants.ErrorTypeOther, activity.TagObjects.FirstOrDefault(t => t.Key == SemanticConventions.AttributeErrorType).Value);
        Assert.DoesNotContain(activity.TagObjects, t => t.Key == SemanticConventions.AttributeRpcResponseStatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FilteredIncomingRequestDoesNotRecordException(bool throwFromFilter)
    {
        List<Activity> startedActivities = [];
        List<Activity> stoppedActivities = [];
        List<Exception> recordedExceptions = [];

        using var activityListener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            ActivityStarted = startedActivities.Add,
            ActivityStopped = stoppedActivities.Add,
        };

        activityListener.ExceptionRecorder += (activity, ex, ref tags) =>
        {
            recordedExceptions.Add(ex);
        };

        ActivitySource.AddActivityListener(activityListener);

        var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddWcfInstrumentation(options =>
            {
                options.RecordException = true;
                options.IncomingRequestFilter = throwFromFilter
                    ? _ => throw new InvalidOperationException("Failure whilst filtering activity")
                    : _ => false;
            })
            .Build();

        var client = new ServiceClient(
            new NetTcpBinding(),
            new EndpointAddress(new Uri(this.serviceBaseUri, "/Service")));
        try
        {
            await client.ErrorAsync();
        }
        catch (Exception)
        {
            // Ignore
        }
        finally
        {
            client.AbortOrClose();
            tracerProvider?.Shutdown();
            tracerProvider?.Dispose();

            WcfInstrumentationActivitySource.Options = null;
        }

        Assert.Empty(startedActivities);
        Assert.Empty(stoppedActivities);
        Assert.Empty(recordedExceptions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IncomingRequestWithoutTraceContextStartsNewTrace(bool stopCurrentActivity)
    {
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
        };

        ActivitySource.AddActivityListener(activityListener);

        var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddWcfInstrumentation()
            .Build();

        var client = new ServiceClient(
            new NetTcpBinding(),
            new EndpointAddress(new Uri(this.serviceBaseUri, "/Service")));

        using var currentActivity = new Activity("test").Start();
        if (stopCurrentActivity)
        {
            // Stopping in another execution context leaves the stopped activity current here,
            // as when a WCF operation completes on another thread.
            await Task.Run(currentActivity.Stop, TestContext.Current.CancellationToken);
        }

        Activity? activity;
        try
        {
            var request = Message.CreateMessage(MessageVersion.Soap11, "urn:test");
            using var requestToClose = request;
            var inspector = new TelemetryDispatchMessageInspector(new Dictionary<string, ActionMetadata>());
            var context = Assert.IsType<WcfOperationContext>(
                inspector.AfterReceiveRequest(ref request, client.InnerChannel, instanceContext: null!));
            activity = context.Activity;
            Message reply = null!;
            inspector.BeforeSendReply(ref reply, context);
        }
        finally
        {
            client.AbortOrClose();
            tracerProvider.Shutdown();
            tracerProvider.Dispose();

            WcfInstrumentationActivitySource.Options = null;
        }

        Assert.NotNull(activity);
        Assert.Null(activity.ParentId);
        Assert.NotEqual(currentActivity.TraceId, activity.TraceId);
    }

    [Fact]
    public void IncomingRequestWithTraceContextDoesNotClearCurrentActivity()
    {
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
        };

        ActivitySource.AddActivityListener(activityListener);

        var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddWcfInstrumentation()
            .Build();

        var client = new ServiceClient(
            new NetTcpBinding(),
            new EndpointAddress(new Uri(this.serviceBaseUri, "/Service")));

        using var currentActivity = new Activity("test").Start();
        var parentContext = new ActivityContext(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(), ActivityTraceFlags.Recorded);

        Activity? activity;
        try
        {
            var request = Message.CreateMessage(MessageVersion.Soap11, "urn:test");
            using var requestToClose = request;
            Propagators.DefaultTextMapPropagator.Inject(
                new PropagationContext(parentContext, default),
                request,
                WcfInstrumentationActivitySource.MessageHeaderValueSetter);

            var inspector = new TelemetryDispatchMessageInspector(new Dictionary<string, ActionMetadata>());
            var context = Assert.IsType<WcfOperationContext>(
                inspector.AfterReceiveRequest(ref request, client.InnerChannel, instanceContext: null!));
            activity = context.Activity;
            Message reply = null!;
            inspector.BeforeSendReply(ref reply, context);
        }
        finally
        {
            client.AbortOrClose();
            tracerProvider.Shutdown();
            tracerProvider.Dispose();

            WcfInstrumentationActivitySource.Options = null;
        }

        Assert.NotNull(activity);
        Assert.Equal(parentContext.SpanId, activity.ParentSpanId);
        Assert.Equal(parentContext.TraceId, activity.TraceId);
        Assert.Same(currentActivity, Activity.Current);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void IncomingRequestRestoresDispatcherContext(bool hasParent, bool propagateBaggage)
    {
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddWcfInstrumentation()
            .Build();

        var client = new ServiceClient(
            new NetTcpBinding(),
            new EndpointAddress(new Uri(this.serviceBaseUri, "/Service")));

        using var dispatcherActivity = new Activity("dispatcher").Start();
        var previousPropagator = Propagators.DefaultTextMapPropagator;
        var previousBaggage = Baggage.Current;
        var dispatcherBaggage = default(Baggage).SetBaggage("dispatcher", "test");
        var requestBaggage = default(Baggage).SetBaggage("request", "test");
        var expectedBaggage = propagateBaggage ? requestBaggage : dispatcherBaggage;
        var operationBaggage = expectedBaggage.SetBaggage("operation", "test");
        TextMapPropagator propagator = propagateBaggage
            ? new CompositeTextMapPropagator([new TraceContextPropagator(), new BaggagePropagator()])
            : new TraceContextPropagator();

        var request = Message.CreateMessage(MessageVersion.Soap11, "urn:test");
        var reply = Message.CreateMessage(MessageVersion.Soap11, "urn:reply");
        var inspector = new TelemetryDispatchMessageInspector(new Dictionary<string, ActionMetadata>());
        object? correlationState = null;

        try
        {
            Sdk.SetDefaultTextMapPropagator(propagator);
            Baggage.Current = dispatcherBaggage;
            using var operationScope = new OperationContextScope(client.InnerChannel);
            propagator.Inject(
                new PropagationContext(hasParent ? dispatcherActivity.Context : default, requestBaggage),
                request,
                WcfInstrumentationActivitySource.MessageHeaderValueSetter);

            correlationState = inspector.AfterReceiveRequest(ref request, client.InnerChannel, instanceContext: null!);

            Assert.NotNull(correlationState);
            Assert.Same(dispatcherActivity, Activity.Current);
            Assert.Equal(dispatcherBaggage, Baggage.Current);

            var context = Assert.IsType<WcfOperationContext>(correlationState);
            var initializer = (ICallContextInitializer)inspector;
            var invocationState = initializer.BeforeInvoke(null!, client.InnerChannel, request);
            ExecutionContext? continuationContext;
            try
            {
                Assert.NotNull(context.Activity);
                Assert.Same(context.Activity, Activity.Current);
                Assert.Equal(expectedBaggage, Baggage.Current);
                Baggage.Current = operationBaggage;
                continuationContext = ExecutionContext.Capture();
            }
            finally
            {
                initializer.AfterInvoke(invocationState);
            }

            Assert.Same(dispatcherActivity, Activity.Current);
            Assert.Equal(dispatcherBaggage, Baggage.Current);

            Assert.NotNull(continuationContext);
            ExecutionContext.Run(
                continuationContext,
                _ =>
                {
                    Assert.Same(context.Activity, Activity.Current);
                    Assert.Equal(operationBaggage, Baggage.Current);
                    inspector.BeforeSendReply(ref reply, context);
                    correlationState = null;
                    Assert.Null(Activity.Current);
                    Assert.Equal(0, Baggage.Current.Count);
                },
                null);

            Assert.True(context.Activity.IsStopped);
            Assert.Same(dispatcherActivity, Activity.Current);
            Assert.Equal(dispatcherBaggage, Baggage.Current);
        }
        finally
        {
            inspector.BeforeSendReply(ref reply, correlationState);
            request.Close();
            reply.Close();
            Sdk.SetDefaultTextMapPropagator(previousPropagator);
            Baggage.Current = previousBaggage;
            client.AbortOrClose();
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Fact]
    public void ServerExtractionFailureContinuesWithoutReplacingCallerContext()
    {
        using var tracerProvider = Sdk.CreateTracerProviderBuilder().AddWcfInstrumentation().Build();
        var client = new ServiceClient(new NetTcpBinding(), new EndpointAddress(new Uri(this.serviceBaseUri, "/Service")));
        using var dispatcherActivity = new Activity("dispatcher").Start();
        var previousPropagator = Propagators.DefaultTextMapPropagator;
        var previousBaggage = Baggage.Current;
        var dispatcherBaggage = default(Baggage).SetBaggage("dispatcher", "test");
        var requestBaggage = default(Baggage).SetBaggage("request", "must-not-leak");
        var request = Message.CreateMessage(MessageVersion.Soap11, "urn:test");
        var reply = Message.CreateMessage(MessageVersion.Soap11, "urn:reply");
        var inspector = new TelemetryDispatchMessageInspector(new Dictionary<string, ActionMetadata>());
        object? correlationState = null;

        try
        {
            Sdk.SetDefaultTextMapPropagator(new ThrowingExtractPropagator(requestBaggage));
            Baggage.Current = dispatcherBaggage;
            using var operationScope = new OperationContextScope(client.InnerChannel);
            correlationState = inspector.AfterReceiveRequest(ref request, client.InnerChannel, instanceContext: null!);

            Assert.NotNull(correlationState);
            Assert.Same(dispatcherActivity, Activity.Current);
            Assert.Equal(dispatcherBaggage, Baggage.Current);
            var context = Assert.IsType<WcfOperationContext>(correlationState);
            var invocationState = ((ICallContextInitializer)inspector).BeforeInvoke(null!, client.InnerChannel, request);
            try
            {
                Assert.NotNull(context.Activity);
                Assert.NotEqual(dispatcherActivity.TraceId, context.Activity.TraceId);
                Assert.Equal(0, Baggage.Current.Count);
            }
            finally
            {
                ((ICallContextInitializer)inspector).AfterInvoke(invocationState);
            }
        }
        finally
        {
            inspector.BeforeSendReply(ref reply, correlationState);
            request.Close();
            reply.Close();
            Sdk.SetDefaultTextMapPropagator(previousPropagator);
            Baggage.Current = previousBaggage;
            client.AbortOrClose();
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IncomingRequestWithoutActivityPreservesDispatcherContext(bool recordException)
    {
        var previousOptions = WcfInstrumentationActivitySource.Options;
        var previousBaggage = Baggage.Current;
        var dispatcherBaggage = default(Baggage).SetBaggage("dispatcher", "test");
        using var dispatcherActivity = new Activity("dispatcher").Start();

        var client = new ServiceClient(
            new NetTcpBinding(),
            new EndpointAddress(new Uri(this.serviceBaseUri, "/Service")));

        var request = Message.CreateMessage(MessageVersion.Soap11, "urn:test");
        using var requestToClose = request;
        var inspector = new TelemetryDispatchMessageInspector(new Dictionary<string, ActionMetadata>());
        var initializer = (ICallContextInitializer)inspector;

        try
        {
            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { RecordException = recordException };
            Baggage.Current = dispatcherBaggage;
            var channel = client.InnerChannel;
            using var operationScope = new OperationContextScope(channel);

            var correlationState = inspector.AfterReceiveRequest(ref request, channel, instanceContext: null!);
            var requestContext = OperationContext.Current.Extensions.Find<WcfOperationContext>();
            Assert.Same(requestContext, correlationState);
            if (recordException)
            {
                Assert.NotNull(requestContext);
                Assert.Null(requestContext.Activity);
            }
            else
            {
                Assert.Null(requestContext);
            }

            Assert.Same(dispatcherActivity, Activity.Current);
            Assert.Equal(dispatcherBaggage, Baggage.Current);

            var invocationState = initializer.BeforeInvoke(null!, channel, request);
            Assert.Null(invocationState);
            initializer.AfterInvoke(invocationState);
            Message reply = null!;
            inspector.BeforeSendReply(ref reply, correlationState);

            Assert.Same(dispatcherActivity, Activity.Current);
            Assert.Equal(dispatcherBaggage, Baggage.Current);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = previousOptions;
            Baggage.Current = previousBaggage;
            client.AbortOrClose();
        }
    }

    [Fact]
    public async Task IncomingRequestContextFlowsThroughHostedOperation()
    {
        var observed = new TaskCompletionSource<(Activity? Activity, Baggage Baggage)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new Service
        {
            OnExecuteAsync = async () =>
            {
                await Task.Yield();
                observed.SetResult((Activity.Current, Baggage.Current));
            },
        };

        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddWcfInstrumentation()
            .Build();

        var address = WcfTestHelpers.GetRandomBaseUri("net.tcp");
        var binding = new NetTcpBinding(SecurityMode.None) { SendTimeout = TimeSpan.FromSeconds(10) };
        var host = new ServiceHost(service, address);
        var client = new ServiceClient(binding, new EndpointAddress(address));
        var baggage = default(Baggage).SetBaggage("request", "test");

        try
        {
            host.AddServiceEndpoint(typeof(IServiceContract), binding, string.Empty)
                .Behaviors.Add(new TelemetryEndpointBehavior());
            host.Open();

            Task<ServiceResponse> call;
            using (new OperationContextScope(client.InnerChannel))
            {
                new BaggagePropagator().Inject(
                    new PropagationContext(default, baggage),
                    OperationContext.Current.OutgoingMessageHeaders,
                    static (headers, name, value) => headers.Add(TelemetryMessageHeader.CreateHeader(name, value)));
                call = client.ExecuteAsync(new ServiceRequest(payload: "test"));
            }

            await call;

            Assert.True(observed.Task.IsCompleted);
            var context = await observed.Task;
            Assert.NotNull(context.Activity);
            Assert.Equal(ActivityKind.Server, context.Activity.Kind);
            Assert.Equal(WcfInstrumentationActivitySource.IncomingRequestActivityName, context.Activity.OperationName);
            Assert.Equal(baggage, context.Baggage);
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
            client.Abort();
            host.Abort();
        }
    }

    [Fact]
    public async Task ConcurrentHostedOperationsKeepTheirOwnActivityAndBaggage()
    {
        var bothStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseOperations = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var observations = new ConcurrentBag<(
            Activity? Started,
            Activity? Resumed,
            Baggage InitialBaggage,
            Baggage OperationBaggage,
            Baggage ResumedBaggage)>();
        var started = 0;
        var service = Assert.IsType<Service>(this.serviceHost.SingletonInstance);
        service.OnExecuteAsync = async () =>
        {
            var activity = Activity.Current;
            var initialBaggage = Baggage.Current;
            var baggage = initialBaggage.SetBaggage("operation", Guid.NewGuid().ToString("N"));
            Baggage.Current = baggage;

            if (Interlocked.Increment(ref started) == 2)
            {
                bothStarted.SetResult(true);
            }

            await releaseOperations.Task.ConfigureAwait(false);
            await Task.Yield();
            observations.Add((activity, Activity.Current, initialBaggage, baggage, Baggage.Current));
        };

        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddWcfInstrumentation()
            .Build();

        var address = new EndpointAddress(new Uri(this.serviceBaseUri, "/Service"));
        var binding = new NetTcpBinding { SendTimeout = TimeSpan.FromSeconds(10) };
        var firstClient = new ServiceClient(binding, address);
        var secondClient = new ServiceClient(binding, address);
        try
        {
            var calls = Task.WhenAll(
                firstClient.ExecuteAsync(new ServiceRequest(payload: "first")),
                secondClient.ExecuteAsync(new ServiceRequest(payload: "second")));

            var timeout = Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Same(bothStarted.Task, await Task.WhenAny(bothStarted.Task, calls, timeout));
            releaseOperations.SetResult(true);
            await calls;

            Assert.Equal(2, observations.Count);
            var traceIds = new HashSet<ActivityTraceId>();
            foreach (var observation in observations)
            {
                Assert.NotNull(observation.Started);
                Assert.Equal(ActivityKind.Server, observation.Started.Kind);
                Assert.Same(observation.Started, observation.Resumed);
                Assert.Equal(0, observation.InitialBaggage.Count);
                Assert.Equal(observation.OperationBaggage, observation.ResumedBaggage);
                Assert.True(traceIds.Add(observation.Started.TraceId));
            }
        }
        finally
        {
            releaseOperations.TrySetResult(true);
            firstClient.Abort();
            secondClient.Abort();
            service.OnExecuteAsync = null;
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    private sealed class ThrowingExtractPropagator(Baggage requestBaggage) : TextMapPropagator
    {
        public override ISet<string>? Fields => null;

        public override PropagationContext Extract<T>(PropagationContext context, T carrier, Func<T, string, IEnumerable<string>?> getter)
        {
            Baggage.Current = requestBaggage;
            throw new InvalidOperationException("Extraction failed.");
        }

        public override void Inject<T>(PropagationContext context, T carrier, Action<T, string, string> setter)
        {
        }
    }
}

#endif

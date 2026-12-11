// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.ServiceModel;
using System.ServiceModel.Channels;
using OpenTelemetry.Context;
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Instrumentation.Wcf.Implementation;
using OpenTelemetry.Instrumentation.Wcf.Tests.Tools;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.Wcf.Tests;

[Collection("WCF")]
public class ClientChannelInstrumentationTests
{
    [Fact]
    public void AfterRequestCompleted_DisposesSuppressionScopeWhenActivityIsNull()
    {
        var state = new RequestTelemetryState(suppressDownstreamInstrumentation: true);
        state.EnterContext();
        Assert.True(Sdk.SuppressInstrumentation);

        ClientChannelInstrumentation.AfterRequestCompleted(reply: null, state);

        Assert.False(Sdk.SuppressInstrumentation);
    }

    [Fact]
    public void AfterRequestCompleted_StopsActivityWithoutRequestingData()
    {
        using var activity = new Activity("test").Start();

        ClientChannelInstrumentation.AfterRequestCompleted(
            reply: null,
            new RequestTelemetryState { Activity = activity });

        Assert.True(activity.IsStopped);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AfterRequestCompleted_ClearsStoppedParentInCopiedContext(bool alreadyStopped)
    {
        var callerActivity = Activity.Current;
        using var parent = new Activity("Parent").Start();
        using var activity = new Activity("Request").Start();
        var requestContext = ExecutionContext.Capture();
        Assert.NotNull(requestContext);
        Activity.Current = callerActivity;
        parent.Stop();
        if (alreadyStopped)
        {
            activity.Stop();
        }

        ExecutionContext.Run(
            requestContext,
            _ =>
            {
                Assert.Same(activity, Activity.Current);
                ClientChannelInstrumentation.AfterRequestCompleted(reply: null, new RequestTelemetryState { Activity = activity });
                Assert.True(activity.IsStopped);
                Assert.Null(Activity.Current);
            },
            state: null);
    }

    [Fact]
    public void AfterRequestCompleted_ClearsCurrentStoppedParentInOwningContext()
    {
        using var parent = new Activity("Parent").Start();
        using var activity = new Activity("Request");
        RequestTelemetryState? state = null;
        ExecutionContext? requestContext = null;
        ClientChannelExecutionContext.RunIsolated(() =>
        {
            state = new RequestTelemetryState(suppressDownstreamInstrumentation: true)
            {
                Activity = activity.Start(),
            };
            state.EnterContext();
            requestContext = ExecutionContext.Capture();
        });
        Assert.NotNull(state);
        Assert.NotNull(requestContext);
        parent.Stop();

        ExecutionContext.Run(
            requestContext,
            _ =>
            {
                activity.Stop();
                Assert.Same(parent, Activity.Current);
                Assert.True(Sdk.SuppressInstrumentation);

                ClientChannelInstrumentation.AfterRequestCompleted(reply: null, state);

                Assert.Null(Activity.Current);
                Assert.False(Sdk.SuppressInstrumentation);
            },
            state: null);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CompletedRequest_ClearsStoppedParentWhileRestoringCopiedContext(bool releasingCallback)
    {
        var callerActivity = Activity.Current;
        using var parent = new Activity("Parent").Start();
        using var activity = new Activity("Request").Start();
        var requestContext = ExecutionContext.Capture();
        Assert.NotNull(requestContext);
        Activity.Current = callerActivity;
        activity.Stop();
        parent.Stop();

        var state = new RequestTelemetryState { Activity = activity };
        Assert.True(state.TryMarkCompleted());
        ExecutionContext.Run(
            requestContext,
            _ =>
            {
                Assert.Same(activity, Activity.Current);
                if (releasingCallback)
                {
                    Assert.True(state.ReserveCallbackContext());
                    state.ReleaseCallbackContext();
                }
                else
                {
                    state.RestoreOwningContextIfCompleted();
                }

                Assert.Null(Activity.Current);
            },
            state: null);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AfterRequestCompleted_DuplicateRestoresOwningContext(bool stopParent, bool firstCompletionOwnsScope)
    {
        const string slotName = "otel.suppress_instrumentation";
        using var restoreCallerSlot = SuppressInstrumentationScope.Begin(false);
        if (firstCompletionOwnsScope)
        {
            _ = SuppressInstrumentationScope.Enter();
        }

        var callerSlot = RuntimeContext.GetValue(slotName);
        using var parent = new Activity("Parent").Start();
        using var activity = new Activity("Request") { IsAllDataRequested = true };
        RequestTelemetryState? state = null;
        ExecutionContext? owningContext = null;
        ExecutionContext? firstCompletionContext = null;
        ClientChannelExecutionContext.RunIsolated(() =>
        {
            state = new RequestTelemetryState(suppressDownstreamInstrumentation: true)
            {
                Activity = activity.Start(),
                IsOneWay = true,
            };
            state.EnterContext();
            owningContext = ExecutionContext.Capture();
            firstCompletionContext = ExecutionContext.Capture();
        });
        Assert.NotNull(state);
        Assert.NotNull(owningContext);
        if (stopParent)
        {
            parent.Stop();
        }

        if (firstCompletionOwnsScope)
        {
            Assert.NotNull(firstCompletionContext);
            ExecutionContext.Run(
                firstCompletionContext,
                _ =>
                {
                    ClientChannelInstrumentation.AfterRequestCompleted(reply: null, state);
                    Assert.Same(callerSlot, RuntimeContext.GetValue(slotName));
                },
                state: null);
        }
        else
        {
            ClientChannelInstrumentation.AfterRequestCompleted(reply: null, state);
        }

        Assert.True(activity.IsStopped);

        ExecutionContext.Run(
            owningContext,
            _ =>
            {
                Assert.Same(activity, Activity.Current);
                Assert.True(Sdk.SuppressInstrumentation);

                ClientChannelInstrumentation.AfterRequestCompleted(reply: null, state, new TimeoutException());

                Assert.Equal(ActivityStatusCode.Unset, activity.Status);
                Assert.Same(stopParent ? null : parent, Activity.Current);
                Assert.Same(callerSlot, RuntimeContext.GetValue(slotName));
            },
            state: null);
    }

    [Fact]
    public void AfterRequestCompleted_DuplicatePreservesForeignStoppedParent()
    {
        using var parent = new Activity("Parent").Start();
        var callerContext = ExecutionContext.Capture();
        Assert.NotNull(callerContext);
        using var activity = new Activity("Request").Start();
        var state = new RequestTelemetryState { Activity = activity };
        state.EnterContext();

        ClientChannelInstrumentation.AfterRequestCompleted(reply: null, state);
        parent.Stop();

        ExecutionContext.Run(
            callerContext,
            _ =>
            {
                Assert.Same(parent, Activity.Current);

                ClientChannelInstrumentation.AfterRequestCompleted(reply: null, state);

                Assert.Same(parent, Activity.Current);
            },
            state: null);
    }

    [Fact]
    public void AfterRequestCompleted_DoesNotMarkOneWayOperationWithoutReplyAsError()
    {
        using var activityScope = new ActivityScope();
        var activity = activityScope.Activity;
        var state = new RequestTelemetryState { Activity = activity, IsOneWay = true };

        ClientChannelInstrumentation.AfterRequestCompleted(reply: null, state);

        Assert.Equal(ActivityStatusCode.Unset, activity.Status);
        Assert.True(activity.IsStopped);
    }

    [Fact]
    public void AfterRequestCompleted_MarksTwoWayOperationWithoutReplyAsError()
    {
        using var activityScope = new ActivityScope();
        var activity = activityScope.Activity;
        var state = new RequestTelemetryState { Activity = activity };

        ClientChannelInstrumentation.AfterRequestCompleted(reply: null, state);

        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        Assert.Equal(WcfInstrumentationConstants.ErrorTypeOther, activity.GetTagItem(SemanticConventions.AttributeErrorType));
    }

    [Fact]
    public void AfterRequestCompleted_MarksExceptionAsErrorAndRecordsIt()
    {
        using var activityScope = new ActivityScope();
        var activity = activityScope.Activity;
        var state = new RequestTelemetryState { Activity = activity };
        var exception = new InvalidOperationException("Request failed.");

        ClientChannelInstrumentation.AfterRequestCompleted(reply: null, state, exception);

        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        Assert.Equal(typeof(InvalidOperationException).FullName, activity.GetTagItem(SemanticConventions.AttributeErrorType));
        Assert.Single(activity.Events);
    }

    [Fact]
    public void AfterRequestCompleted_UsesFaultCodeForFaultException()
    {
        using var activityScope = new ActivityScope();
        var activity = activityScope.Activity;
        var state = new RequestTelemetryState { Activity = activity };
        var exception = new FaultException(new FaultReason("Request failed."), new FaultCode("TestFault"), "urn:fault");

        ClientChannelInstrumentation.AfterRequestCompleted(reply: null, state, exception);

        Assert.Equal("TestFault", activity.GetTagItem(SemanticConventions.AttributeRpcResponseStatusCode));
        Assert.Equal("TestFault", activity.GetTagItem(SemanticConventions.AttributeErrorType));
    }

    [Fact]
    public void AfterRequestCompleted_RespectsDisabledRpcAttributesAndExceptionRecording()
    {
        using var activityScope = new ActivityScope(emitNewRpcAttributes: false, recordException: false);
        var activity = activityScope.Activity;
        var state = new RequestTelemetryState { Activity = activity };
        var exception = new FaultException(new FaultReason("Request failed."), new FaultCode("TestFault"), "urn:fault");

        ClientChannelInstrumentation.AfterRequestCompleted(reply: null, state, exception);

        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        Assert.Null(activity.GetTagItem(SemanticConventions.AttributeRpcResponseStatusCode));
        Assert.Null(activity.GetTagItem(SemanticConventions.AttributeErrorType));
        Assert.Empty(activity.Events);
    }

    [Fact]
    public void AfterRequestCompleted_DoesNotMarkSuccessfulReplyAsError()
    {
        using var activityScope = new ActivityScope();
        var activity = activityScope.Activity;
        using var reply = Message.CreateMessage(MessageVersion.Soap11, "urn:reply");

        ClientChannelInstrumentation.AfterRequestCompleted(reply, new RequestTelemetryState { Activity = activity });

        Assert.Equal(ActivityStatusCode.Unset, activity.Status);
        Assert.Equal("urn:reply", activity.GetTagItem(WcfInstrumentationConstants.AttributeSoapReplyAction));
    }

    [Fact]
    public void AfterRequestCompleted_EnrichesReplyWhenConfigured()
    {
        using var activityScope = new ActivityScope(enrich: static (activity, eventName, _) => activity.SetTag("enriched.event", eventName));
        var activity = activityScope.Activity;
        using var reply = Message.CreateMessage(MessageVersion.Soap11, "urn:reply");

        ClientChannelInstrumentation.AfterRequestCompleted(reply, new RequestTelemetryState { Activity = activity });

        Assert.Equal(WcfEnrichEventNames.AfterReceiveReply, activity.GetTagItem("enriched.event"));
    }

    [Fact]
    public void AfterRequestCompleted_IsolatesForeignReplyEnrichmentBaggage()
    {
        const string BaggageSlot = "otel.baggage";
        const string BaggageKey = "wcf-receiver";
        _ = Baggage.Current;
        var originalSlot = RuntimeContext.GetValue(BaggageSlot);
        var originalActivity = Activity.Current;
        using var scope = new ActivityScope(enrich: static (activity, eventName, _) =>
        {
            if (eventName == WcfEnrichEventNames.AfterReceiveReply)
            {
                activity.SetTag(BaggageKey, Baggage.GetBaggage(BaggageKey));
                _ = Baggage.SetBaggage(BaggageKey, "enrichment");
            }
        });
        using var request = Message.CreateMessage(MessageVersion.Soap11, "urn:request");
        using var reply = Message.CreateMessage(MessageVersion.Soap11, "urn:reply");
        RequestTelemetryState? state = null;

        try
        {
            RuntimeContext.SetValue(BaggageSlot, null);
            Baggage.Current = default(Baggage).SetBaggage(BaggageKey, "sender");
            state = ClientChannelInstrumentation.BeforeSendRequest(request, null);
            Assert.NotNull(state.Activity);
            _ = Baggage.SetBaggage(BaggageKey, "updated sender");

            Activity.Current = originalActivity;
            using var receiver = new Activity("Receiver").Start();
            RuntimeContext.SetValue(BaggageSlot, null);
            Baggage.Current = default(Baggage).SetBaggage(BaggageKey, "receiver");
            var receiverSlot = RuntimeContext.GetValue(BaggageSlot);

            ClientChannelInstrumentation.AfterRequestCompleted(reply, state);

            Assert.True(state.Activity.IsStopped);
            Assert.Equal("sender", state.Activity.GetTagItem(BaggageKey));
            Assert.Equal("receiver", Baggage.GetBaggage(BaggageKey));
            Assert.Same(receiverSlot, RuntimeContext.GetValue(BaggageSlot));
            Assert.Same(receiver, Activity.Current);
        }
        finally
        {
            state?.Activity?.Stop();
            RuntimeContext.SetValue(BaggageSlot, originalSlot);
            Activity.Current = originalActivity;
        }
    }

    [Fact]
    public void Request_RestoresCallerBaggageAfterEnrichment()
    {
        const string BaggageSlot = "otel.baggage";
        const string BaggageKey = "wcf-caller";
        _ = Baggage.Current;
        var originalSlot = RuntimeContext.GetValue(BaggageSlot);
        using var scope = new ActivityScope(enrich: static (_, eventName, _) =>
        {
            if (eventName == WcfEnrichEventNames.BeforeSendRequest)
            {
                _ = Baggage.SetBaggage(BaggageKey, "enrichment");
            }
        });

        try
        {
            RuntimeContext.SetValue(BaggageSlot, null);
            Baggage.Current = default(Baggage).SetBaggage(BaggageKey, "caller");
            var callerSlot = RuntimeContext.GetValue(BaggageSlot);
            var callerActivity = Activity.Current;
            string? transportBaggage = null;

            using var request = Message.CreateMessage(MessageVersion.Soap11, "urn:request");
            var transport = RequestChannelProbe.Create(() =>
            {
                transportBaggage = Baggage.GetBaggage(BaggageKey);
                return Message.CreateMessage(MessageVersion.Soap11, "urn:reply");
            });
            IRequestChannel channel = new InstrumentedRequestChannel(transport);

            using var reply = channel.Request(request);

            Assert.Equal("enrichment", transportBaggage);
            Assert.Equal("caller", Baggage.GetBaggage(BaggageKey));
            Assert.Same(callerSlot, RuntimeContext.GetValue(BaggageSlot));
            Assert.Same(callerActivity, Activity.Current);
        }
        finally
        {
            RuntimeContext.SetValue(BaggageSlot, originalSlot);
        }
    }

    [Fact]
    public void AfterRequestCompleted_MarksFaultReplyAsError()
    {
        using var activityScope = new ActivityScope();
        var activity = activityScope.Activity;
        using var reply = Message.CreateMessage(
            MessageVersion.Soap11,
            new FaultCode("TestFault"),
            "Request failed.",
            "urn:fault");

        ClientChannelInstrumentation.AfterRequestCompleted(reply, new RequestTelemetryState { Activity = activity });

        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        Assert.Equal(WcfInstrumentationConstants.ErrorTypeOther, activity.GetTagItem(SemanticConventions.AttributeErrorType));
    }

    [Fact]
    public void BeforeSendRequestSetsNetworkPeerTagsForIpLiteralRemoteAddress()
    {
        var stoppedActivities = new List<Activity>();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = stoppedActivities.Add,
        };
        ActivitySource.AddActivityListener(activityListener);

        WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions { EmitNewRpcAttributes = true };

        try
        {
            using var message = Message.CreateMessage(MessageVersion.Default, "http://opentelemetry.io/Service/Execute");

            var state = ClientChannelInstrumentation.BeforeSendRequest(message, new Uri("http://127.0.0.1:8080/Service"));
            state.Activity?.Stop();
            state.SuppressionScope?.Dispose();

            var activity = Assert.Single(stoppedActivities);
            Assert.Equal("127.0.0.1", activity.GetTagItem(SemanticConventions.AttributeNetworkPeerAddress));
            Assert.Equal(8080, activity.GetTagItem(SemanticConventions.AttributeNetworkPeerPort));
        }
        finally
        {
            WcfInstrumentationActivitySource.Options = null;
        }
    }

    [Theory]
    [InlineData(ActivitySamplingResult.AllDataAndRecorded, false)]
    [InlineData(ActivitySamplingResult.PropagationData, false)]
    [InlineData(ActivitySamplingResult.None, false)]
    [InlineData(ActivitySamplingResult.AllDataAndRecorded, true)]
    public void BeforeSendRequestDoesNotLeakHeadersIntoSharedHttpRequestMessageProperty(
        ActivitySamplingResult secondSamplingResult,
        bool filterSecondRequest)
    {
        var samplingResult = ActivitySamplingResult.AllDataAndRecorded;
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref _) => samplingResult,
        };
        ActivitySource.AddActivityListener(activityListener);

        // Accessing Sdk initializes its defaults; this getter only reads the suppression state.
        _ = Sdk.SuppressInstrumentation;

        var originalOptions = WcfInstrumentationActivitySource.Options;
        var originalActivity = Activity.Current;
        var originalBaggage = Baggage.Current;
        var originalPropagator = Propagators.DefaultTextMapPropagator;
        var options = new WcfInstrumentationOptions { SuppressDownstreamInstrumentation = true };

        try
        {
            WcfInstrumentationActivitySource.Options = options;
            Activity.Current = null;
            Baggage.Current = default;
            Sdk.SetDefaultTextMapPropagator(new CompositeTextMapPropagator([new TraceContextPropagator(), new BaggagePropagator()]));

            var shared = new HttpRequestMessageProperty { Method = "PUT", QueryString = "a=b", SuppressEntityBody = true };
            shared.Headers["X-Api-Key"] = "secret";

            using (var first = Message.CreateMessage(MessageVersion.Soap11, "urn:first"))
            {
                first.Properties[HttpRequestMessageProperty.Name] = shared;
                using var parent = new Activity("incoming").SetIdFormat(ActivityIdFormat.W3C).Start();
                parent.TraceStateString = "vendor=mallory";
                Baggage.Current = Baggage.SetBaggage("tenant", "mallory");

                var state = ClientChannelInstrumentation.BeforeSendRequest(first, null);
                ClientChannelInstrumentation.AfterRequestCompleted(null, state);

                Assert.NotNull(state.Activity);
                var sent = Assert.IsType<HttpRequestMessageProperty>(first.Properties[HttpRequestMessageProperty.Name]);
                Assert.NotSame(shared, sent);
                Assert.Equal("tenant=mallory", sent.Headers["baggage"]);
                Assert.Equal("vendor=mallory", sent.Headers["tracestate"]);
                Assert.Equal(state.Activity.Id, sent.Headers["traceparent"]);
                Assert.Equal("secret", sent.Headers["X-Api-Key"]);
                Assert.Equal("PUT", sent.Method);
                Assert.Equal("a=b", sent.QueryString);
                Assert.True(sent.SuppressEntityBody);
            }

            Assert.Equal(["X-Api-Key"], shared.Headers.AllKeys);
            Baggage.Current = default;
            samplingResult = secondSamplingResult;
            options.OutgoingRequestFilter = _ => !filterSecondRequest;

            using var second = Message.CreateMessage(MessageVersion.Soap11, "urn:second");
            second.Properties[HttpRequestMessageProperty.Name] = shared;
            var secondState = ClientChannelInstrumentation.BeforeSendRequest(second, null);
            ClientChannelInstrumentation.AfterRequestCompleted(null, secondState);

            var expectActivity = secondSamplingResult != ActivitySamplingResult.None && !filterSecondRequest;
            var secondSent = Assert.IsType<HttpRequestMessageProperty>(second.Properties[HttpRequestMessageProperty.Name]);
            Assert.Equal(expectActivity, secondState.Activity is not null);
            Assert.Equal(secondState.Activity?.Id, secondSent.Headers["traceparent"]);
            Assert.Equal(!expectActivity, ReferenceEquals(shared, secondSent));
            Assert.Null(secondSent.Headers["baggage"]);
            Assert.Null(secondSent.Headers["tracestate"]);
            Assert.Equal("secret", secondSent.Headers["X-Api-Key"]);
            Assert.Equal(["X-Api-Key"], shared.Headers.AllKeys);
            Assert.False(Sdk.SuppressInstrumentation);
        }
        finally
        {
            Sdk.SetDefaultTextMapPropagator(originalPropagator);
            WcfInstrumentationActivitySource.Options = originalOptions;
            Baggage.Current = originalBaggage;
            Activity.Current = originalActivity;
        }
    }

    [Fact]
    public void CreateCopyPreservesRawHeaderValues()
    {
        const string digest = "Digest username=\"a\\\", b\", realm=\"r\", nonce=\"n\"";

        var original = new HttpRequestMessageProperty();
        original.Headers["Authorization"] = digest;
        original.Headers.Add("Accept", "text/xml");
        original.Headers.Add("Accept", "application/json");
        original.Headers["X-Quoted"] = "\"a, b\", c";

        var copy = Assert.IsType<HttpRequestMessageProperty>(HttpRequestMessagePropertyWrapper.CreateCopy(original));

        Assert.NotSame(original, copy);
        Assert.NotSame(original.Headers, copy.Headers);
        Assert.Equal(original.Headers.AllKeys, copy.Headers.AllKeys);
        foreach (var key in original.Headers.AllKeys)
        {
            Assert.Equal(original.Headers[key], copy.Headers[key]);
        }

        Assert.Equal(digest, copy.Headers["Authorization"]);
    }

    private sealed class ActivityScope : IDisposable
    {
        private readonly ActivityListener listener;

        public ActivityScope(
            bool emitNewRpcAttributes = true,
            bool recordException = true,
            Action<Activity, string, object>? enrich = null)
        {
            WcfInstrumentationActivitySource.Options = new WcfInstrumentationOptions
            {
                EmitNewRpcAttributes = emitNewRpcAttributes,
                RecordException = recordException,
                Enrich = enrich,
            };

            this.listener = new ActivityListener
            {
                ShouldListenTo = _ => true,
                Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
            };
            ActivitySource.AddActivityListener(this.listener);

            this.Activity = WcfInstrumentationActivitySource.Get(WcfInstrumentationActivitySource.Options)
                .StartActivity("test", ActivityKind.Client)!;
        }

        public Activity Activity { get; }

        public void Dispose()
        {
            if (!this.Activity.IsStopped)
            {
                this.Activity.Stop();
            }

            this.listener.Dispose();
            WcfInstrumentationActivitySource.Options = null;
        }
    }
}

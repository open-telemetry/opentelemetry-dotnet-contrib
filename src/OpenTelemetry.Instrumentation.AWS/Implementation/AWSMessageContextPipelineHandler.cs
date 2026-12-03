// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using Amazon.Runtime;
using Amazon.Runtime.Internal;
using OpenTelemetry.Context.Propagation;
using SNS = Amazon.SimpleNotificationService.Model;
using SQS = Amazon.SQS.Model;

namespace OpenTelemetry.Instrumentation.AWS.Implementation;

/// <summary>
/// Makes the message creation context of a message that is being sent available before the AWS SDK creates its send span.
/// </summary>
internal sealed class AWSMessageContextPipelineHandler : PipelineHandler
{
    private const string TraceParentKey = "traceparent";
    private const string TraceStateKey = "tracestate";

    // The context of the span is not available until the span is created, so valid identifiers are used
    // to find the attributes that the propagator would inject into the message.
    private static readonly ActivityTraceId RepresentativeTraceId = ActivityTraceId.CreateFromString("00000000000000000000000000000001".AsSpan());
    private static readonly ActivitySpanId RepresentativeSpanId = ActivitySpanId.CreateFromString("0000000000000001".AsSpan());

    private static readonly AsyncLocal<MessageSendContext> SendContextSlot = new();

    /// <summary>
    /// Gets the context for the message that is being sent by the current request.
    /// </summary>
    internal static MessageSendContext SendContext => SendContextSlot.Value;

    public override void InvokeSync(IExecutionContext executionContext)
    {
        if (!TryGetSendContext(executionContext.RequestContext.OriginalRequest, out var sendContext))
        {
            // Requests that do not send a message have nothing to make available.
            base.InvokeSync(executionContext);
            return;
        }

        var previousContext = SendContextSlot.Value;

        try
        {
            SendContextSlot.Value = sendContext;
            base.InvokeSync(executionContext);
        }
        finally
        {
            SendContextSlot.Value = previousContext;
        }
    }

    public override Task<T> InvokeAsync<T>(IExecutionContext executionContext)
        => TryGetSendContext(executionContext.RequestContext.OriginalRequest, out var sendContext)
            ? this.InvokeWithSendContextAsync<T>(executionContext, sendContext)
            : base.InvokeAsync<T>(executionContext); // Requests that do not send a message have nothing to make available.

    /// <summary>
    /// Gets the context for the messages that are sent by a request.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="sendContext">When this method returns, the context if the request sends messages.</param>
    /// <returns>
    /// <see langword="true"/> if the request sends one or more messages; otherwise <see langword="false"/>.
    /// </returns>
    internal static bool TryGetSendContext(AmazonWebServiceRequest request, out MessageSendContext sendContext)
    {
        if (request is not (SQS.SendMessageRequest or SQS.SendMessageBatchRequest
            or SNS.PublishRequest or SNS.PublishBatchRequest))
        {
            sendContext = default;
            return false;
        }

        try
        {
            sendContext = GetSendContext(request);
        }
        catch (Exception)
        {
            // Instrumentation must not fail the request: without a context to link to
            // or one that is known to be injected, the span remains a client span.
            sendContext = default;
        }

        return true;
    }

    internal static ActivityContext ExtractCreationContext(Dictionary<string, SQS.MessageAttributeValue>? attributes)
        => attributes is null
            ? default
            : Propagators.DefaultTextMapPropagator.Extract(
                default,
                attributes,
                static (carrier, key) => carrier.TryGetValue(key, out var value) && value?.StringValue is { } stringValue && !SqsRequestContextHelper.IsInjectedByInstrumentation(value) ? [stringValue] : []).ActivityContext;

    internal static ActivityContext ExtractCreationContext(Dictionary<string, SNS.MessageAttributeValue>? attributes)
        => attributes is null
            ? default
            : Propagators.DefaultTextMapPropagator.Extract(
                default,
                attributes,
                static (carrier, key) => carrier.TryGetValue(key, out var value) && value?.StringValue is { } stringValue && !SnsRequestContextHelper.IsInjectedByInstrumentation(value) ? [stringValue] : []).ActivityContext;

    private static MessageSendContext GetSendContext(AmazonWebServiceRequest request)
    {
        // Messages keep a creation context supplied by the application; only the others can take the span's context.
        List<ActivityContext>? creationContexts = null;
        var canInjectContext = false;
        Dictionary<string, string>? attributesToInject = null;

        switch (request)
        {
            case SQS.SendMessageRequest sendRequest:
                AddSqsMessage(sendRequest.MessageAttributes);
                break;
            case SQS.SendMessageBatchRequest { Entries: { } entries }:
                foreach (var entry in entries)
                {
                    if (entry != null)
                    {
                        AddSqsMessage(entry.MessageAttributes);
                    }
                }

                break;
            case SNS.PublishRequest publishRequest:
                AddSnsMessage(publishRequest.MessageAttributes);
                break;
            case SNS.PublishBatchRequest { PublishBatchRequestEntries: { } entries }:
                foreach (var entry in entries)
                {
                    if (entry != null)
                    {
                        AddSnsMessage(entry.MessageAttributes);
                    }
                }

                break;
        }

        return new(creationContexts, canInjectContext);

        void AddSqsMessage(Dictionary<string, SQS.MessageAttributeValue>? attributes)
        {
            var creationContext = ExtractCreationContext(attributes);
            if (creationContext != default)
            {
                AddCreationContext(creationContext);
            }
            else
            {
                attributesToInject ??= GetAttributesToInject();
                canInjectContext |= SqsRequestContextHelper.CanInjectContext(attributes, attributesToInject);
            }
        }

        void AddSnsMessage(Dictionary<string, SNS.MessageAttributeValue>? attributes)
        {
            var creationContext = ExtractCreationContext(attributes);
            if (creationContext != default)
            {
                AddCreationContext(creationContext);
            }
            else
            {
                attributesToInject ??= GetAttributesToInject();
                canInjectContext |= SnsRequestContextHelper.CanInjectContext(attributes, attributesToInject);
            }
        }

        void AddCreationContext(ActivityContext creationContext)
        {
            creationContexts ??= [];
            if (!creationContexts.Contains(creationContext))
            {
                creationContexts.Add(creationContext);
            }
        }
    }

    private static Dictionary<string, string> GetAttributesToInject()
    {
        // Gets the attributes that would be injected into the message for the span that is about to be created.
        // The span inherits the trace state of the current activity, which the propagator injects as a further
        // attribute, so it is included. This is a best effort: the trace state of a span can only differ
        // from that if a sampler changes it, or if the span is created with an explicit parent.
        var context = new ActivityContext(
            RepresentativeTraceId,
            RepresentativeSpanId,
            ActivityTraceFlags.Recorded,
            Activity.Current?.TraceStateString);

        var attributes = AWSMessagingUtils.InjectIntoDictionary(new PropagationContext(context, Baggage.Current));

        // A span is only the creation context of a message if the propagator injects the context of the span,
        // as opposed to only injecting other information, such as baggage, which is the case if the context
        // of the span can be extracted from what was injected.
        var injected = Propagators.DefaultTextMapPropagator.Extract(
            default,
            attributes,
            static (carrier, key) => carrier.TryGetValue(key, out var value) ? [value] : []).ActivityContext;

        if (injected.SpanId != RepresentativeSpanId)
        {
            attributes.Clear();
            return attributes;
        }

        // With W3C trace context, a sampler can add to the trace state of the span after this prediction, which would
        // then need to be injected too, so room is kept for it. Without it, a message that is nearly full could not
        // take the injected context after all, which would be wrong for a producer span.
        if (attributes.ContainsKey(TraceParentKey) && !attributes.ContainsKey(TraceStateKey))
        {
            attributes[TraceStateKey] = string.Empty;
        }

        return attributes;
    }

    private async Task<T> InvokeWithSendContextAsync<T>(IExecutionContext executionContext, MessageSendContext sendContext)
        where T : AmazonWebServiceResponse, new()
    {
        var previousContext = SendContextSlot.Value;

        try
        {
            SendContextSlot.Value = sendContext;
            return await base.InvokeAsync<T>(executionContext).ConfigureAwait(false);
        }
        finally
        {
            SendContextSlot.Value = previousContext;
        }
    }

    /// <summary>
    /// The context of the messages that are being sent, which determines how the span for sending them is created.
    /// </summary>
    internal readonly struct MessageSendContext
    {
        private readonly IReadOnlyList<ActivityContext>? creationContexts;

        /// <summary>
        /// Initializes a new instance of the <see cref="MessageSendContext"/> struct.
        /// </summary>
        /// <param name="creationContexts">
        /// The distinct creation contexts supplied by the application, or <see langword="null"/> if none.
        /// </param>
        /// <param name="canInjectContext">Whether at least one message will take the span's context.</param>
        public MessageSendContext(IReadOnlyList<ActivityContext>? creationContexts, bool canInjectContext)
        {
            this.creationContexts = creationContexts;
            this.CanInjectContext = canInjectContext;
        }

        /// <summary>
        /// Gets the distinct creation contexts supplied by the application, which the span links to.
        /// </summary>
        public IReadOnlyList<ActivityContext> CreationContexts => this.creationContexts ?? [];

        /// <summary>
        /// Gets a value indicating whether the span's context will be injected into at least one message
        /// as its creation context.
        /// </summary>
        public bool CanInjectContext { get; }
    }
}

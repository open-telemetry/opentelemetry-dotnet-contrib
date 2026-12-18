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
/// Decides, before the AWS SDK creates its send span, which messages take the span's context and which
/// creation contexts the span links to.
/// </summary>
internal sealed class AWSMessageContextPipelineHandler : PipelineHandler
{
    internal const string TraceStateKey = "tracestate";

    private const string TraceParentKey = "traceparent";

    // The context of the span is not available until the span is created, so valid identifiers are used
    // to find the attributes that the propagator would inject into the message.
    private static readonly ActivityTraceId RepresentativeTraceId = ActivityTraceId.CreateFromString("00000000000000000000000000000001".AsSpan());
    private static readonly ActivitySpanId RepresentativeSpanId = ActivitySpanId.CreateFromString("0000000000000001".AsSpan());

    private static readonly AsyncLocal<MessageSendContext> SendContextSlot = new();

    /// <summary>
    /// Gets the context for the messages that are being sent by the current request.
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
    /// <see langword="true"/> if the request is a message send request; otherwise <see langword="false"/>.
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
            // or one that is known to be injected, the span remains a client span,
            // so no message takes its context.
            sendContext = new(null, [], injectsSpanContext: false, injectedSize: 0, baggage: default);
        }

        return true;
    }

    // Gets whether the marked messages and the batch stay within their size limits when injectedSize bytes
    // are added to each marked message.
    internal static bool FitsWithinSizeLimits(
        AmazonWebServiceRequest request,
        IReadOnlyList<bool> canInjectMessages,
        long injectedSize)
    {
        var sizes = GetMessageSizes(request);

        var injected = 0;
        for (var i = 0; i < sizes.Length && i < canInjectMessages.Count; i++)
        {
            if (canInjectMessages[i])
            {
                if (!AWSMessagingUtils.FitsWithinSizeLimit(sizes[i], injectedSize))
                {
                    return false;
                }

                injected++;
            }
        }

        return AWSMessagingUtils.FitsWithinSizeLimit(sizes.Sum(), injected * injectedSize);
    }

    internal static ActivityContext ExtractCreationContext(Dictionary<string, SQS.MessageAttributeValue>? attributes)
        => attributes is null
            ? default
            : Propagators.DefaultTextMapPropagator.Extract(
                default,
                attributes,
                static (carrier, key) => carrier.TryGetValue(key, out var value)
                    && value?.StringValue is { } stringValue
                    && !SqsRequestContextHelper.IsInjectedByInstrumentation(value)
                        ? [stringValue]
                        : []).ActivityContext;

    internal static ActivityContext ExtractCreationContext(Dictionary<string, SNS.MessageAttributeValue>? attributes)
        => attributes is null
            ? default
            : Propagators.DefaultTextMapPropagator.Extract(
                default,
                attributes,
                static (carrier, key) => carrier.TryGetValue(key, out var value)
                    && value?.StringValue is { } stringValue
                    && !SnsRequestContextHelper.IsInjectedByInstrumentation(value)
                        ? [stringValue]
                        : []).ActivityContext;

    private static MessageSendContext GetSendContext(AmazonWebServiceRequest request)
    {
        // Messages keep a creation context supplied by the application; only the others can take the span's context.
        List<ActivityContext>? creationContexts = null;
        bool[]? canInjectMessages = null;
        Dictionary<string, string>? attributesToInject = null;
        var injectsSpanContext = false;

        // Injection reuses this baggage, so a processor changing it when the span starts cannot invalidate
        // the checks below.
        var baggage = Baggage.Current;

        switch (request)
        {
            case SQS.SendMessageRequest sendRequest:
                canInjectMessages = [AddSqsMessage(sendRequest.MessageAttributes)];
                break;
            case SQS.SendMessageBatchRequest { Entries: { } entries }:
                canInjectMessages = new bool[entries.Count];
                for (var i = 0; i < entries.Count; i++)
                {
                    canInjectMessages[i] = entries[i] is { } entry && AddSqsMessage(entry.MessageAttributes);
                }

                KeepWithinSizeLimits(canInjectMessages);
                break;
            case SNS.PublishRequest publishRequest:
                canInjectMessages =
                [
                    AddSnsMessage(publishRequest.MessageAttributes) && !IsJson(publishRequest.MessageStructure),
                ];
                break;
            case SNS.PublishBatchRequest { PublishBatchRequestEntries: { } entries }:
                canInjectMessages = new bool[entries.Count];
                for (var i = 0; i < entries.Count; i++)
                {
                    canInjectMessages[i] = entries[i] is { } entry
                        && AddSnsMessage(entry.MessageAttributes)
                        && !IsJson(entry.MessageStructure);
                }

                KeepWithinSizeLimits(canInjectMessages);
                break;
        }

        return new(
            creationContexts,
            canInjectMessages,
            injectsSpanContext,
            attributesToInject is null ? 0 : AWSMessagingUtils.GetSize(attributesToInject),
            baggage);

        // Adds the creation context supplied by the application, if any, and returns whether the message
        // can take the injected attributes.
        bool AddSqsMessage(Dictionary<string, SQS.MessageAttributeValue>? attributes)
        {
            var creationContext = ExtractCreationContext(attributes);
            if (creationContext != default)
            {
                AddCreationContext(creationContext);
                return false;
            }

            attributesToInject ??= GetAttributesToInject(baggage, out injectsSpanContext);
            return SqsRequestContextHelper.CanInjectContext(attributes, attributesToInject);
        }

        bool AddSnsMessage(Dictionary<string, SNS.MessageAttributeValue>? attributes)
        {
            var creationContext = ExtractCreationContext(attributes);
            if (creationContext != default)
            {
                AddCreationContext(creationContext);
                return false;
            }

            attributesToInject ??= GetAttributesToInject(baggage, out injectsSpanContext);
            return SnsRequestContextHelper.CanInjectContext(attributes, attributesToInject);
        }

        // Unmarks the messages that would exceed their own or the batch's size limit with the injected
        // attributes. Earlier entries use the batch budget first.
        void KeepWithinSizeLimits(bool[] canInject)
        {
            if (Array.IndexOf(canInject, true) < 0)
            {
                return;
            }

            var sizes = GetMessageSizes(request);
            var batchSize = sizes.Sum();
            var added = AWSMessagingUtils.GetSize(attributesToInject!);
            for (var i = 0; i < canInject.Length; i++)
            {
                if (canInject[i])
                {
                    canInject[i] = AWSMessagingUtils.FitsWithinSizeLimit(sizes[i], added)
                        && AWSMessagingUtils.FitsWithinSizeLimit(batchSize, added);
                    if (canInject[i])
                    {
                        batchSize += added;
                    }
                }
            }
        }

        void AddCreationContext(ActivityContext creationContext)
        {
            // One link per span, even if its messages carry different trace states.
            creationContexts ??= [];
            if (!creationContexts.Exists(
                c => c.TraceId == creationContext.TraceId && c.SpanId == creationContext.SpanId))
            {
                creationContexts.Add(creationContext);
            }
        }
    }

    // SNS only delivers the message attributes of messages with a string structure, so JSON messages
    // cannot take the injected attributes.
    // See https://docs.aws.amazon.com/sns/latest/dg/sns-message-attributes.html.
    private static bool IsJson(string? messageStructure)
        => string.Equals(messageStructure, "json", StringComparison.OrdinalIgnoreCase);

    // Gets the size of each message of a batch, by index, as SQS or SNS counts it.
    private static long[] GetMessageSizes(AmazonWebServiceRequest request) => request switch
    {
        SQS.SendMessageBatchRequest { Entries: { } entries } => entries
            .Select(e => e is null ? 0 : SqsRequestContextHelper.GetSize(e.MessageBody, e.MessageAttributes))
            .ToArray(),
        SNS.PublishBatchRequest { PublishBatchRequestEntries: { } entries } => entries
            .Select(e => e is null ? 0 : SnsRequestContextHelper.GetSize(e.Message, e.MessageAttributes))
            .ToArray(),
        _ => [],
    };

    private static Dictionary<string, string> GetAttributesToInject(Baggage baggage, out bool injectsSpanContext)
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

        var attributes = AWSMessagingUtils.InjectIntoDictionary(new PropagationContext(context, baggage));

        // A span is only the creation context of a message if the propagator injects the context of the span,
        // as opposed to only injecting other information, such as baggage, which is the case if the context
        // of the span can be extracted from what was injected.
        var injected = Propagators.DefaultTextMapPropagator.Extract(
            default,
            attributes,
            static (carrier, key) => carrier.TryGetValue(key, out var value) ? [value] : []).ActivityContext;

        injectsSpanContext = injected.SpanId == RepresentativeSpanId;
        if (!injectsSpanContext)
        {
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
        /// <param name="canInjectMessages">
        /// Whether each message of the request, by index, will take the injected attributes.
        /// </param>
        /// <param name="injectsSpanContext">Whether the propagator injects the span's context.</param>
        /// <param name="injectedSize">
        /// The size of the attributes that the size limits of the messages were checked with.
        /// </param>
        /// <param name="baggage">The baggage that the messages were checked with.</param>
        public MessageSendContext(
            IReadOnlyList<ActivityContext>? creationContexts,
            IReadOnlyList<bool>? canInjectMessages,
            bool injectsSpanContext,
            long injectedSize,
            Baggage baggage)
        {
            this.creationContexts = creationContexts;
            this.CanInjectMessages = canInjectMessages;
            this.CanInjectContext = injectsSpanContext && (canInjectMessages?.Contains(true) ?? false);
            this.InjectedSize = injectedSize;
            this.Baggage = baggage;
        }

        /// <summary>
        /// Gets the distinct creation contexts supplied by the application, which the span links to.
        /// </summary>
        public IReadOnlyList<ActivityContext> CreationContexts => this.creationContexts ?? [];

        /// <summary>
        /// Gets whether each message of the request, by index, will take the injected attributes,
        /// or <see langword="null"/> if no messages were inspected.
        /// </summary>
        public IReadOnlyList<bool>? CanInjectMessages { get; }

        /// <summary>
        /// Gets the size of the attributes that the size limits of the messages were checked with.
        /// </summary>
        public long InjectedSize { get; }

        /// <summary>
        /// Gets the baggage that the messages were checked with, which is the baggage to inject.
        /// </summary>
        public Baggage Baggage { get; }

        /// <summary>
        /// Gets a value indicating whether the span's context will be injected into at least one message
        /// as its creation context.
        /// </summary>
        public bool CanInjectContext { get; }
    }
}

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
/// Makes the creation contexts of the messages that are being sent available before the AWS SDK creates its send span.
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
            // or one that is known to be injected, the span remains a client span,
            // so no message takes its context.
            sendContext = new(null, [], injectsSpanContext: false, injectedSize: 0);
        }

        return true;
    }

    // Gets whether the messages of a batch that take the injected attributes, and the batch, stay within
    // their size limits with attributes of the specified size.
    internal static bool FitsWithinSizeLimits(
        AmazonWebServiceRequest request,
        IReadOnlyList<bool> canInjectMessages,
        long injectedSize)
    {
        var sizes = request switch
        {
            SQS.SendMessageBatchRequest { Entries: { } entries } => entries
                .Select(e => e is null ? 0 : SqsRequestContextHelper.GetSize(e.MessageBody, e.MessageAttributes))
                .ToList(),
            SNS.PublishBatchRequest { PublishBatchRequestEntries: { } entries } => entries
                .Select(e => e is null ? 0 : SnsRequestContextHelper.GetSize(e.Message, e.MessageAttributes))
                .ToList(),
            _ => [],
        };

        var injected = 0;
        for (var i = 0; i < sizes.Count && i < canInjectMessages.Count; i++)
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

        switch (request)
        {
            case SQS.SendMessageRequest sendRequest:
                canInjectMessages = [AddSqsMessage(sendRequest.MessageAttributes)];
                break;
            case SQS.SendMessageBatchRequest { Entries: { } entries }:
                canInjectMessages = new bool[entries.Count];
                var sqsSizes = new long[entries.Count];
                var sqsBatchSize = 0L;
                for (var i = 0; i < entries.Count; i++)
                {
                    sqsSizes[i] = entries[i] is { } entry
                        ? SqsRequestContextHelper.GetSize(entry.MessageBody, entry.MessageAttributes)
                        : 0;
                    sqsBatchSize += sqsSizes[i];
                }

                for (var i = 0; i < entries.Count; i++)
                {
                    if (entries[i] is { } entry && AddSqsMessage(entry.MessageAttributes))
                    {
                        canInjectMessages[i] = FitsInBatch(sqsSizes[i], ref sqsBatchSize);
                    }
                }

                break;
            case SNS.PublishRequest publishRequest:
                canInjectMessages = [AddSnsMessage(publishRequest.MessageAttributes)];
                break;
            case SNS.PublishBatchRequest { PublishBatchRequestEntries: { } entries }:
                canInjectMessages = new bool[entries.Count];
                var snsSizes = new long[entries.Count];
                var snsBatchSize = 0L;
                for (var i = 0; i < entries.Count; i++)
                {
                    snsSizes[i] = entries[i] is { } entry
                        ? SnsRequestContextHelper.GetSize(entry.Message, entry.MessageAttributes)
                        : 0;
                    snsBatchSize += snsSizes[i];
                }

                for (var i = 0; i < entries.Count; i++)
                {
                    // SNS only delivers the message attributes of messages with a string structure, so JSON
                    // messages cannot take the injected attributes.
                    // See https://docs.aws.amazon.com/sns/latest/dg/sns-message-attributes.html.
                    if (entries[i] is { } entry
                        && AddSnsMessage(entry.MessageAttributes)
                        && !string.Equals(entry.MessageStructure, "json", StringComparison.OrdinalIgnoreCase))
                    {
                        canInjectMessages[i] = FitsInBatch(snsSizes[i], ref snsBatchSize);
                    }
                }

                break;
        }

        return new(
            creationContexts,
            canInjectMessages,
            injectsSpanContext,
            attributesToInject is null ? 0 : AWSMessagingUtils.GetSize(attributesToInject));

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

            attributesToInject ??= GetAttributesToInject(out injectsSpanContext);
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

            attributesToInject ??= GetAttributesToInject(out injectsSpanContext);
            return SnsRequestContextHelper.CanInjectContext(attributes, attributesToInject);
        }

        // Gets whether the message and the batch stay within their size limits with the attributes to inject,
        // and if so adds their size to the batch. Entries take the context in order while the budget lasts.
        bool FitsInBatch(long messageSize, ref long batchSize)
        {
            var added = AWSMessagingUtils.GetSize(attributesToInject!);
            if (!AWSMessagingUtils.FitsWithinSizeLimit(messageSize, added)
                || !AWSMessagingUtils.FitsWithinSizeLimit(batchSize, added))
            {
                return false;
            }

            batchSize += added;
            return true;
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

    private static Dictionary<string, string> GetAttributesToInject(out bool injectsSpanContext)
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
        public MessageSendContext(
            IReadOnlyList<ActivityContext>? creationContexts,
            IReadOnlyList<bool>? canInjectMessages,
            bool injectsSpanContext,
            long injectedSize)
        {
            this.creationContexts = creationContexts;
            this.CanInjectMessages = canInjectMessages;
            this.CanInjectContext = injectsSpanContext && (canInjectMessages?.Contains(true) ?? false);
            this.InjectedSize = injectedSize;
        }

        /// <summary>
        /// Gets the distinct creation contexts supplied by the application, which the span links to.
        /// </summary>
        public IReadOnlyList<ActivityContext> CreationContexts => this.creationContexts ?? [];

        /// <summary>
        /// Gets whether each message of the request, by index, will take the injected attributes,
        /// or <see langword="null"/> if the request does not send messages.
        /// </summary>
        public IReadOnlyList<bool>? CanInjectMessages { get; }

        /// <summary>
        /// Gets the size of the attributes that the size limits of the messages were checked with.
        /// </summary>
        public long InjectedSize { get; }

        /// <summary>
        /// Gets a value indicating whether the span's context will be injected into at least one message
        /// as its creation context.
        /// </summary>
        public bool CanInjectContext { get; }
    }
}

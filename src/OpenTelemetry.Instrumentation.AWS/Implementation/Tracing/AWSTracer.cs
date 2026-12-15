// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using Amazon.Runtime.Telemetry;
using Amazon.Runtime.Telemetry.Tracing;

namespace OpenTelemetry.Instrumentation.AWS.Implementation.Tracing;

internal sealed class AWSTracer : Tracer
{
    private readonly ActivitySource activitySource;
    private readonly bool recordException;
    private readonly bool useProducerKindForMessageSend;
    private int disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="AWSTracer"/> class.
    /// </summary>
    /// <param name="activitySource">The ActivitySource used for creating and tracking the activities.</param>
    /// <param name="recordException">Whether the exception of a failed call is recorded on the span.</param>
    /// <param name="useProducerKindForMessageSend">
    /// Whether spans for sending messages to AWS SNS or AWS SQS are created with <see cref="ActivityKind.Producer"/>
    /// when their context is injected into a message as its creation context, as described by the semantic conventions
    /// for AWS SNS and AWS SQS since v1.44.0.
    /// </param>
    public AWSTracer(ActivitySource activitySource, bool recordException, bool useProducerKindForMessageSend = false)
    {
        this.activitySource = activitySource ?? throw new ArgumentNullException(nameof(activitySource));
        this.recordException = recordException;
        this.useProducerKindForMessageSend = useProducerKindForMessageSend;
    }

    public override TraceSpan CreateSpan(
        string name,
        Attributes? initialAttributes = null,
        SpanKind spanKind = SpanKind.INTERNAL,
        SpanContext? parentContext = null)
    {
        if (this.IsDisposed())
        {
            return AWSTraceSpan.Noop;
        }

        var tags = initialAttributes != null ? new ActivityTagsCollection(initialAttributes.AllAttributes) : null;
        var activityKind = ConvertToActivityKind(spanKind);
        ActivityLink[]? links = null;

        if (this.useProducerKindForMessageSend && activityKind == ActivityKind.Client && IsMessageSend(name))
        {
            var sendContext = AWSMessageContextPipelineHandler.SendContext;
            if (sendContext.CreationContexts.Count > 0)
            {
                // Messages keep the creation contexts supplied by the application;
                // the span only transports them, so links to them.
                links = [.. sendContext.CreationContexts.Select(static context => new ActivityLink(context))];
            }

            if (sendContext.CanInjectContext)
            {
                // A producer span is the creation context of at least one message. If every message already has an
                // application context or the maximum number of attributes, the span stays a client span.
                activityKind = ActivityKind.Producer;
            }
        }

        var parentActivityContext = ConvertToActivityContext(parentContext);
        var activity = this.activitySource.StartActivity(name, activityKind, parentActivityContext, tags, links);

        return new AWSTraceSpan(activity, this.recordException);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Interlocked.Exchange(ref this.disposed, 1);
        }

        base.Dispose(disposing);
    }

    // The "Send span (producer)" of the semantic conventions covers sending one message or a batch.
    // See https://github.com/open-telemetry/semantic-conventions/blob/v1.45.0/docs/messaging/sqs.md#send-span-producer
    // and https://github.com/open-telemetry/semantic-conventions/blob/v1.45.0/docs/messaging/sns.md#send-span-producer.
    private static bool IsMessageSend(string name)
        => string.Equals(name, "SQS.SendMessage", StringComparison.Ordinal) ||
           string.Equals(name, "SQS.SendMessageBatch", StringComparison.Ordinal) ||
           string.Equals(name, "SNS.Publish", StringComparison.Ordinal) ||
           string.Equals(name, "SNS.PublishBatch", StringComparison.Ordinal);

    private static ActivityContext ConvertToActivityContext(SpanContext? parentContext)
    {
        if (parentContext == null)
        {
            return default;
        }

        var traceId = ActivityTraceId.CreateFromString(parentContext.TraceId.AsSpan());
        var spanId = ActivitySpanId.CreateFromString(parentContext.SpanId.AsSpan());

        return new ActivityContext(traceId, spanId, default, null, parentContext.IsRemote);
    }

    private static ActivityKind ConvertToActivityKind(SpanKind spanKind) => spanKind switch
    {
        SpanKind.CLIENT => ActivityKind.Client,
        SpanKind.SERVER => ActivityKind.Server,
        SpanKind.PRODUCER => ActivityKind.Producer,
        SpanKind.CONSUMER => ActivityKind.Consumer,
        SpanKind.INTERNAL => ActivityKind.Internal,
        _ => ActivityKind.Internal,
    };

    private bool IsDisposed()
        => Volatile.Read(ref this.disposed) != 0;
}

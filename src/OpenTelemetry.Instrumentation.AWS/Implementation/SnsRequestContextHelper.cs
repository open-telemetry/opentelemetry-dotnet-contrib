// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using Amazon.Runtime;
using Amazon.SimpleNotificationService.Model;

namespace OpenTelemetry.Instrumentation.AWS.Implementation;

internal class SnsRequestContextHelper
{
    // SQS/SNS message attributes collection size limit according to
    // https://docs.aws.amazon.com/AWSSimpleQueueService/latest/SQSDeveloperGuide/sqs-message-metadata.html and
    // https://docs.aws.amazon.com/sns/latest/dg/sns-message-attributes.html
    private const int MaxMessageAttributes = 10;

    private static readonly Dictionary<string, string> NoAttributes = [];

    internal static bool IsInjectedByInstrumentation(MessageAttributeValue value)
        => value is InjectedMessageAttributeValue { IsUnchanged: true };

    internal static bool CanInjectContext(Dictionary<string, MessageAttributeValue>? existing, IReadOnlyDictionary<string, string> attributes)
    {
        // Gets whether AddAttributes would inject the specified propagation attributes into a request with the
        // existing message attributes. This is the case when there are attributes to inject, none of them has
        // the same name as an attribute supplied by the application, and the limit of message attributes is not exceeded.
        // Values injected by an earlier send of the same request are not counted, as they are replaced.
        if (attributes.Count == 0)
        {
            return false;
        }

        var retained = 0;

        if (existing != null)
        {
            foreach (var attribute in existing.Values)
            {
                if (!IsInjectedByInstrumentation(attribute))
                {
                    retained++;
                }
            }

            foreach (var key in attributes.Keys)
            {
                if (existing.TryGetValue(key, out var value) && !IsInjectedByInstrumentation(value))
                {
                    return false;
                }
            }
        }

        return retained + attributes.Count <= MaxMessageAttributes;
    }

    // Adds the specified propagation attributes to each message of the request, replacing any added by an earlier send
    // of the same request. An empty set of attributes only removes attributes added by an earlier send.
    // If canInjectMessages is specified, only the messages at the indexes it marks take the attributes.
    internal static void AddAttributes(
        IRequestContext context,
        IReadOnlyDictionary<string, string> attributes,
        IReadOnlyList<bool>? canInjectMessages = null)
    {
        switch (context.OriginalRequest)
        {
            case PublishRequest request:
                // Read once: assigning unchanged attributes back could overwrite those of a concurrent send.
                var existingAttributes = request.MessageAttributes;
                var sentAttributes = AddAttributes(existingAttributes, AttributesFor(0));
                if (!ReferenceEquals(sentAttributes, existingAttributes))
                {
                    request.MessageAttributes = sentAttributes;
                }

                break;
            case PublishBatchRequest { PublishBatchRequestEntries: { } entries } batchRequest:
                // The application can share the entries or refill the list before resending the request, so the
                // call gets its own list with a copy of each entry that changes.
                List<PublishBatchRequestEntry>? requestEntries = null;
                for (var i = 0; i < entries.Count; i++)
                {
                    var entry = entries[i];
                    if (entry == null)
                    {
                        continue;
                    }

                    var messageAttributes = AddAttributes(entry.MessageAttributes, AttributesFor(i));
                    if (!ReferenceEquals(messageAttributes, entry.MessageAttributes))
                    {
                        requestEntries ??= [.. entries];
                        var copy = AWSMessagingUtils.ShallowCopy(entry);
                        copy.MessageAttributes = messageAttributes;
                        requestEntries[i] = copy;
                    }
                }

                if (requestEntries != null)
                {
                    // The SDK marshals this copy and validates the response against it, so an overlapping resend
                    // of the application's request cannot change what this call sent.
                    var sentRequest = AWSMessagingUtils.ShallowCopy(batchRequest);
                    sentRequest.PublishBatchRequestEntries = requestEntries;
                    context.OriginalRequest = sentRequest;
                }

                break;
        }

        IReadOnlyDictionary<string, string> AttributesFor(int index)
            => canInjectMessages is null || (index < canInjectMessages.Count && canInjectMessages[index])
                ? attributes
                : NoAttributes;
    }

    // Gets the size of a message as SNS counts it: the body, and the name, data type and value of each
    // message attribute.
    // Values injected by an earlier send of the same request are not counted, as they are replaced.
    internal static long GetSize(string? body, Dictionary<string, MessageAttributeValue>? attributes)
    {
        var size = AWSMessagingUtils.GetByteCount(body);
        if (attributes != null)
        {
            foreach (var attribute in attributes)
            {
                if (attribute.Value is { } value && !IsInjectedByInstrumentation(value))
                {
                    size += AWSMessagingUtils.GetByteCount(attribute.Key)
                        + AWSMessagingUtils.GetByteCount(value.DataType)
                        + AWSMessagingUtils.GetByteCount(value.StringValue)
                        + (value.BinaryValue?.Length ?? 0);
                }
            }
        }

        return size;
    }

    // Returns the existing attributes if nothing changes, otherwise a copy with the propagation attributes added.
    private static Dictionary<string, MessageAttributeValue>? AddAttributes(
        Dictionary<string, MessageAttributeValue>? existing,
        IReadOnlyDictionary<string, string> attributes)
    {
        if (attributes.Count == 0 && (existing == null || !existing.Values.Any(IsInjectedByInstrumentation)))
        {
            // Nothing to inject or remove. Copying calls the application's comparer, which may be what
            // failed when the message was inspected.
            return existing;
        }

        // Never write into the dictionary assigned by the application: it may be shared between
        // requests (or threads), and anything left in it would be sent again with later messages.
        var messageAttributes = new Dictionary<string, MessageAttributeValue>((existing?.Count ?? 0) + attributes.Count, existing?.Comparer);
        if (existing != null)
        {
            foreach (var attribute in existing)
            {
                // Values injected by an earlier send of the same request object are replaced with the current context,
                // unless the application has changed them since, in which case they are treated as the application's own.
                if (!IsInjectedByInstrumentation(attribute.Value))
                {
                    messageAttributes.Add(attribute.Key, attribute.Value);
                }
            }
        }

        if (attributes.Count > 0 && CanInject(messageAttributes, attributes))
        {
            foreach (var param in attributes)
            {
                messageAttributes[param.Key] = new InjectedMessageAttributeValue(param.Value);
            }
        }
        else if (messageAttributes.Count == (existing?.Count ?? 0))
        {
            // Nothing to inject and nothing stale to remove.
            return existing;
        }

        return messageAttributes;
    }

    private static bool CanInject(Dictionary<string, MessageAttributeValue> messageAttributes, IReadOnlyDictionary<string, string> attributes)
    {
        foreach (var key in attributes.Keys)
        {
            if (messageAttributes.ContainsKey(key))
            {
                // If at least one attribute is already present in the request then we skip the injection.
                return false;
            }
        }

        // TODO: add logging (event source) when the limit is exceeded.
        return attributes.Count + messageAttributes.Count <= MaxMessageAttributes;
    }

    // Marks values added by the instrumentation so they can be told apart from application-supplied attributes.
    private sealed class InjectedMessageAttributeValue : MessageAttributeValue
    {
        private readonly string injectedValue;

        public InjectedMessageAttributeValue(string value)
        {
            this.DataType = "String";
            this.StringValue = value;
            this.injectedValue = value;
        }

        public bool IsUnchanged =>
            string.Equals(this.DataType, "String", StringComparison.Ordinal) &&
            string.Equals(this.StringValue, this.injectedValue, StringComparison.Ordinal);
    }
}

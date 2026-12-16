// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text;
using OpenTelemetry.Context.Propagation;

namespace OpenTelemetry.Instrumentation.AWS.Implementation;

internal static class AWSMessagingUtils
{
    // Queues and topics reject a message, or a batch of messages, larger than their maximum message size, which
    // the instrumentation does not know. It is 256 KiB by default for SNS topics, and at most 1 MiB for SNS topics
    // and SQS queues. A queue or topic configured with a smaller limit, or one between 256 KiB and 1 MiB, can still
    // reject a message that is within these limits.
    // See https://docs.aws.amazon.com/sns/latest/api/API_PublishBatch.html
    // and https://docs.aws.amazon.com/AWSSimpleQueueService/latest/APIReference/API_SendMessageBatch.html.
    private const long DefaultMaximumMessageSize = 262_144;
    private const long MaximumMessageSize = 1_048_576;

    internal static Dictionary<string, string> InjectIntoDictionary(PropagationContext propagationContext)
    {
        var carrier = new Dictionary<string, string>();
        Propagators.DefaultTextMapPropagator.Inject(propagationContext, carrier, (c, k, v) => c[k] = v);
        return carrier;
    }

    // Gets whether adding to a message, or a batch, keeps it within the size limit it is already within: 256 KiB,
    // or 1 MiB for a larger one, which the destination must then accept.
    internal static bool FitsWithinSizeLimit(long size, long added)
        => size + added <= (size <= DefaultMaximumMessageSize ? DefaultMaximumMessageSize : MaximumMessageSize);

    // Gets the size that the specified propagation attributes add to a message as string attributes,
    // counting the name, data type and value of each, as SQS and SNS do. A trace state that a sampler adds
    // after the attributes are predicted is not counted.
    internal static long GetSize(IReadOnlyDictionary<string, string> attributes)
    {
        var size = 0L;
        foreach (var attribute in attributes)
        {
            size += GetByteCount(attribute.Key) + GetByteCount("String") + GetByteCount(attribute.Value);
        }

        return size;
    }

    internal static long GetByteCount(string? value)
        => value is null ? 0 : Encoding.UTF8.GetByteCount(value);

    // A memberwise copy keeps every property of an AWS SDK model, including those added by later SDK versions.
    internal static T ShallowCopy<T>(T value)
        where T : class
        => (T)MemberwiseCopier.Copy(value);

    private static class MemberwiseCopier
    {
        internal static readonly Func<object, object> Copy = (Func<object, object>)Delegate.CreateDelegate(
            typeof(Func<object, object>),
            typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!);
    }
}

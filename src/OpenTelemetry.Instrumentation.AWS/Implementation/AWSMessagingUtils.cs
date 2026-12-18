// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text;
using OpenTelemetry.Context.Propagation;

namespace OpenTelemetry.Instrumentation.AWS.Implementation;

internal static class AWSMessagingUtils
{
    // A destination rejects a message or batch above its maximum message size, which the instrumentation cannot
    // see: 256 KiB by default for SNS topics, and at most 1 MiB for topics and queues. A destination configured
    // below these limits can still reject a message within them.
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

    // Gets whether adding bytes keeps a message or batch within its current limit: 256 KiB, or 1 MiB if it is
    // already larger, as its destination must then accept more.
    internal static bool FitsWithinSizeLimit(long size, long added)
        => size + added <= (size <= DefaultMaximumMessageSize ? DefaultMaximumMessageSize : MaximumMessageSize);

    // Gets the size that the specified propagation attributes add to a message as string attributes,
    // counting the name, data type and value of each, as SQS and SNS do.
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

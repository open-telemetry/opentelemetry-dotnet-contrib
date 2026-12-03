// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using ActivitySourceFactory = OpenTelemetry.Trace.ActivitySourceFactory;

namespace OpenTelemetry.Instrumentation.ConfluentKafka;

/// <summary>
/// Contains common constants and static members used by the Confluent Kafka instrumentation.
/// </summary>
/// <remarks>
/// Follows the v1.45.0 messaging semantic conventions:
/// https://github.com/open-telemetry/semantic-conventions/tree/v1.45.0/docs/messaging.
/// </remarks>
internal static class ConfluentKafkaCommon
{
    internal const string KafkaMessagingSystem = "kafka";

    /// <summary>
    /// The maximum number of characters of a string message key recorded in the
    /// <c>messaging.kafka.message.key</c> attribute. Longer keys are truncated.
    /// </summary>
    internal const int MaxMessageKeyLength = 256;

    /// <summary>
    /// The maximum number of characters of a Kafka topic name. Longer names are not recorded
    /// in the <c>messaging.destination.name</c> attribute or in the span name.
    /// </summary>
    internal const int MaxTopicNameLength = 249;

    /// <summary>
    /// The maximum number of characters of a cluster id recorded in the
    /// <c>messaging.kafka.cluster.id</c> attribute. Longer cluster ids are ignored.
    /// </summary>
    internal const int MaxClusterIdLength = 256;

    // messaging.operation.name values (system-specific operation names).
    internal const string SendOperationName = "send";
    internal const string PollOperationName = "poll";
    internal const string ProcessOperationName = "process";

    // messaging.operation.type values.
    internal const string SendOperationType = "send";
    internal const string ReceiveOperationType = "receive";
    internal const string ProcessOperationType = "process";

    internal static readonly Version SemanticConventionsVersion = new(1, 45, 0);

    internal static readonly ActivitySource ActivitySource = ActivitySourceFactory.Create(typeof(ConfluentKafkaCommon), SemanticConventionsVersion);
    internal static readonly Meter Meter = MeterFactory.Create(typeof(ConfluentKafkaCommon), SemanticConventionsVersion);

    internal static readonly Histogram<double> OperationDurationHistogram = Meter.CreateHistogram(
        SemanticConventions.MetricMessagingClientOperationDuration,
        unit: "s",
        description: "Duration of messaging operation initiated by a producer or consumer client.",
        advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = [0.005, 0.01, 0.025, 0.05, 0.075, 0.1, 0.25, 0.5, 0.75, 1, 2.5, 5, 7.5, 10] });

    internal static readonly Counter<long> SentMessagesCounter = Meter.CreateCounter<long>(
        SemanticConventions.MetricMessagingClientSentMessages,
        unit: "{message}",
        description: "Number of messages producer attempted to send to the broker.");

    internal static readonly Counter<long> ConsumedMessagesCounter = Meter.CreateCounter<long>(
        SemanticConventions.MetricMessagingClientConsumedMessages,
        unit: "{message}",
        description: "Number of messages that were delivered to the application.");

    private static readonly ConcurrentDictionary<string, Task<string?>> ClusterIdCache = new();

    internal static async Task<string?> GetOrFetchClusterIdAsync(Handle handle, string? bootstrapServers)
    {
        if (bootstrapServers is not { Length: > 0 } key)
        {
            return await FetchClusterIdAsync(handle).ConfigureAwait(false);
        }

#if NET
        var task = ClusterIdCache.GetOrAdd(key, static (_, handle) => FetchClusterIdAsync(handle), handle);
#else
        var task = ClusterIdCache.GetOrAdd(key, _ => FetchClusterIdAsync(handle));
#endif

        var result = await task.ConfigureAwait(false);

        if (result == null)
        {
            ClusterIdCache.TryRemove(key, out _);
        }

        return result;
    }

    /// <summary>
    /// Normalizes a Kafka message key to the string representation required by the
    /// <see href="https://github.com/open-telemetry/semantic-conventions/blob/89aae438b3b3b0a8dd33003c9d70592baf7dbd0d/docs/messaging/kafka.md#L119"><c>messaging.kafka.message.key</c> semantic convention</see>.
    /// </summary>
    /// <param name="key">The message key, which may be <see langword="null"/>.</param>
    /// <remarks>
    /// String keys longer than <see cref="MaxMessageKeyLength"/> are truncated. The key is
    /// chosen by the producer, so it is untrusted input: without a bound, every span would
    /// pin the full-size string in memory until it has been exported.
    /// </remarks>
    /// <returns>
    /// The canonical string representation of <paramref name="key"/>, or <see langword="null"/>
    /// when the key is absent or has no unambiguous, canonical string form (e.g. a
    /// <see cref="byte"/> array), in which case the attribute must be omitted.
    /// </returns>
    internal static string? FormatMessageKey(object? key) => key switch
    {
        string value => TruncateMessageKey(value),
        char value => value.ToString(),
        bool value => value.ToString(),
        byte value => value.ToString(CultureInfo.InvariantCulture),
        sbyte value => value.ToString(CultureInfo.InvariantCulture),
        short value => value.ToString(CultureInfo.InvariantCulture),
        ushort value => value.ToString(CultureInfo.InvariantCulture),
        int value => value.ToString(CultureInfo.InvariantCulture),
        uint value => value.ToString(CultureInfo.InvariantCulture),
        long value => value.ToString(CultureInfo.InvariantCulture),
        ulong value => value.ToString(CultureInfo.InvariantCulture),
        float value when !float.IsNaN(value) => value.ToString("R", CultureInfo.InvariantCulture),
        double value when !double.IsNaN(value) => value.ToString("R", CultureInfo.InvariantCulture),
        decimal value => value.ToString(CultureInfo.InvariantCulture),
        Guid value => value.ToString("D"),
        DateTime value => value.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset value => value.ToString("O", CultureInfo.InvariantCulture),
        TimeSpan value => value.ToString("c", CultureInfo.InvariantCulture),
        _ => null,
    };

    /// <summary>
    /// Determines whether a topic name passed to a producer is too long to be the name of a Kafka topic.
    /// </summary>
    /// <param name="topic">The topic name, which may be <see langword="null"/>.</param>
    /// <remarks>
    /// The topic is chosen by the caller and is seen by the instrumentation before the Kafka
    /// client has validated it, so it is untrusted input: without a bound, every metric point
    /// and span would pin the full-size string in memory, even though Kafka rejects the name.
    /// Such a name is omitted rather than truncated, so that each rejected name does not
    /// create a new metric point.
    /// </remarks>
    /// <returns>
    /// <see langword="true"/> when <paramref name="topic"/> is longer than
    /// <see cref="MaxTopicNameLength"/> and must not be recorded; otherwise, <see langword="false"/>.
    /// </returns>
    internal static bool IsTopicNameTooLong(string? topic) => topic?.Length > MaxTopicNameLength;

    /// <summary>
    /// Validates a cluster id reported by a broker before it is cached and recorded on spans.
    /// </summary>
    /// <param name="clusterId">The cluster id reported by the broker, which may be <see langword="null"/>.</param>
    /// <remarks>
    /// The cluster id is cached for the lifetime of the process and recorded on every span, so a
    /// very long value would make every batch of spans too large to export. Kafka generates
    /// 22-character cluster ids. Unlike a message key, an identifier is not meaningful when
    /// truncated, so a longer value is ignored instead.
    /// </remarks>
    /// <returns>
    /// <paramref name="clusterId"/>, or <see langword="null"/> when it is absent or longer than
    /// <see cref="MaxClusterIdLength"/>, in which case the attribute must be omitted.
    /// </returns>
    internal static string? ValidateClusterId(string? clusterId) =>
        clusterId is { Length: <= MaxClusterIdLength } ? clusterId : null;

    private static string TruncateMessageKey(string value)
    {
        if (value.Length <= MaxMessageKeyLength)
        {
            return value;
        }

        var length = MaxMessageKeyLength;

        // Do not split a surrogate pair at the cut.
        if (char.IsHighSurrogate(value[length - 1]))
        {
            length--;
        }

        // Substring copies, so the span does not retain the original (potentially huge) string.
        return value.Substring(0, length);
    }

    private static async Task<string?> FetchClusterIdAsync(Handle handle)
    {
        try
        {
            using var admin = new DependentAdminClientBuilder(handle).Build();
            var result = await admin.DescribeClusterAsync(new DescribeClusterOptions { RequestTimeout = TimeSpan.FromSeconds(5) }).ConfigureAwait(false);
            return ValidateClusterId(result.ClusterId);
        }
        catch (Exception ex)
        {
            ConfluentKafkaInstrumentationEventSource.Log.FailedToFetchClusterId(ex);
            return null;
        }
    }
}

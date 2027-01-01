// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Text;
using Confluent.Kafka;
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.ConfluentKafka;

internal sealed class InstrumentedProducer<TKey, TValue> : IProducer<TKey, TValue>
{
    private readonly TextMapPropagator propagator = Propagators.DefaultTextMapPropagator;
    private readonly IProducer<TKey, TValue> producer;
    private readonly ConfluentKafkaProducerInstrumentationOptions<TKey, TValue> options;
    private readonly Task<string?>? clusterIdTask;
    private readonly KafkaProducerMetricsRegistration? clientMetricsRegistration;

    public InstrumentedProducer(
        IProducer<TKey, TValue> producer,
        ConfluentKafkaProducerInstrumentationOptions<TKey, TValue> options,
        string? bootstrapServers = null,
        KafkaProducerMetricsRegistration? clientMetricsRegistration = null)
    {
        this.producer = producer;
        this.options = options;
        this.clientMetricsRegistration = clientMetricsRegistration;

        this.clusterIdTask = ConfluentKafkaCommon.GetOrFetchClusterIdAsync(producer.Handle, bootstrapServers);
    }

    public Handle Handle => this.producer.Handle;

    public string Name => this.producer.Name;

    public int AddBrokers(string brokers)
        => this.producer.AddBrokers(brokers);

    public void SetSaslCredentials(string username, string password)
        => this.producer.SetSaslCredentials(username, password);

    public async Task<DeliveryResult<TKey, TValue>> ProduceAsync(
        string topic,
        Message<TKey, TValue> message,
        CancellationToken cancellationToken = default)
    {
        var start = DateTimeOffset.UtcNow;
        using var activity = this.StartPublishActivity(start, topic, message);
        if (activity != null)
        {
            message = this.CreateMessageWithTraceContext(activity, message);
        }

        DeliveryResult<TKey, TValue> result;
        string? errorType = null;
        try
        {
            result = await this.producer.ProduceAsync(topic, message, cancellationToken).ConfigureAwait(false);
        }
        catch (ProduceException<TKey, TValue> produceException)
        {
            errorType = FormatProduceException(produceException);
            activity?.SetStatus(ActivityStatusCode.Error);
            activity?.SetTag(SemanticConventions.AttributeErrorType, errorType);

            throw;
        }
        catch (ArgumentException argumentException)
        {
            errorType = FormatArgumentException(argumentException);
            activity?.SetStatus(ActivityStatusCode.Error);
            activity?.SetTag(SemanticConventions.AttributeErrorType, errorType);

            throw;
        }
        finally
        {
            var end = DateTimeOffset.UtcNow;
            activity?.SetEndTime(end.UtcDateTime);
            var duration = end - start;

            if (this.options.Metrics)
            {
                RecordPublish(topic, duration, errorType);
            }
        }

        return result;
    }

    public async Task<DeliveryResult<TKey, TValue>> ProduceAsync(
        TopicPartition topicPartition,
        Message<TKey, TValue> message,
        CancellationToken cancellationToken = default)
    {
        var start = DateTimeOffset.UtcNow;
        using var activity = this.StartPublishActivity(start, topicPartition.Topic, message, topicPartition.Partition);
        if (activity != null)
        {
            message = this.CreateMessageWithTraceContext(activity, message);
        }

        DeliveryResult<TKey, TValue> result;
        string? errorType = null;
        try
        {
            result = await this.producer.ProduceAsync(topicPartition, message, cancellationToken).ConfigureAwait(false);
        }
        catch (ProduceException<TKey, TValue> produceException)
        {
            errorType = FormatProduceException(produceException);
            activity?.SetStatus(ActivityStatusCode.Error);
            activity?.SetTag(SemanticConventions.AttributeErrorType, errorType);

            throw;
        }
        catch (ArgumentException argumentException)
        {
            errorType = FormatArgumentException(argumentException);
            activity?.SetStatus(ActivityStatusCode.Error);
            activity?.SetTag(SemanticConventions.AttributeErrorType, errorType);

            throw;
        }
        finally
        {
            var end = DateTimeOffset.UtcNow;
            activity?.SetEndTime(end.UtcDateTime);
            var duration = end - start;

            if (this.options.Metrics)
            {
                RecordPublish(topicPartition, duration, errorType);
            }
        }

        return result;
    }

    public void Produce(string topic, Message<TKey, TValue> message, Action<DeliveryReport<TKey, TValue>>? deliveryHandler = null)
    {
        var start = DateTimeOffset.UtcNow;
        using var activity = this.StartPublishActivity(start, topic, message);
        if (activity != null)
        {
            message = this.CreateMessageWithTraceContext(activity, message);
        }

        string? errorType = null;
        try
        {
            this.producer.Produce(topic, message, deliveryHandler);
        }
        catch (ProduceException<TKey, TValue> produceException)
        {
            errorType = FormatProduceException(produceException);
            activity?.SetStatus(ActivityStatusCode.Error);
            activity?.SetTag(SemanticConventions.AttributeErrorType, errorType);

            throw;
        }
        catch (ArgumentException argumentException)
        {
            errorType = FormatArgumentException(argumentException);
            activity?.SetStatus(ActivityStatusCode.Error);
            activity?.SetTag(SemanticConventions.AttributeErrorType, errorType);

            throw;
        }
        finally
        {
            var end = DateTimeOffset.UtcNow;
            activity?.SetEndTime(end.UtcDateTime);
            var duration = end - start;

            if (this.options.Metrics)
            {
                RecordPublish(topic, duration, errorType);
            }
        }
    }

    public void Produce(TopicPartition topicPartition, Message<TKey, TValue> message, Action<DeliveryReport<TKey, TValue>>? deliveryHandler = null)
    {
        var start = DateTimeOffset.UtcNow;
        using var activity = this.StartPublishActivity(start, topicPartition.Topic, message, topicPartition.Partition);
        if (activity != null)
        {
            message = this.CreateMessageWithTraceContext(activity, message);
        }

        string? errorType = null;
        try
        {
            this.producer.Produce(topicPartition, message, deliveryHandler);
        }
        catch (ProduceException<TKey, TValue> produceException)
        {
            errorType = FormatProduceException(produceException);
            activity?.SetStatus(ActivityStatusCode.Error);
            activity?.SetTag(SemanticConventions.AttributeErrorType, errorType);

            throw;
        }
        catch (ArgumentException argumentException)
        {
            errorType = FormatArgumentException(argumentException);
            activity?.SetStatus(ActivityStatusCode.Error);
            activity?.SetTag(SemanticConventions.AttributeErrorType, errorType);

            throw;
        }
        finally
        {
            var end = DateTimeOffset.UtcNow;
            activity?.SetEndTime(end.UtcDateTime);
            var duration = end - start;

            if (this.options.Metrics)
            {
                RecordPublish(topicPartition, duration, errorType);
            }
        }
    }

    public int Poll(TimeSpan timeout)
         => this.producer.Poll(timeout);

    public int Flush(TimeSpan timeout)
         => this.producer.Flush(timeout);

    public void Flush(CancellationToken cancellationToken = default) =>
        this.producer.Flush(cancellationToken);

    public void InitTransactions(TimeSpan timeout) =>
        this.producer.InitTransactions(timeout);

    public void BeginTransaction() =>
        this.producer.BeginTransaction();

    public void CommitTransaction(TimeSpan timeout) =>
        this.producer.CommitTransaction(timeout);

    public void CommitTransaction() =>
        this.producer.CommitTransaction();

    public void AbortTransaction(TimeSpan timeout) =>
        this.producer.AbortTransaction(timeout);

    public void AbortTransaction() =>
        this.producer.AbortTransaction();

    public void SendOffsetsToTransaction(IEnumerable<TopicPartitionOffset> offsets, IConsumerGroupMetadata groupMetadata, TimeSpan timeout) =>
        this.producer.SendOffsetsToTransaction(offsets, groupMetadata, timeout);

    public void Dispose()
    {
        try
        {
            this.producer.Dispose();
        }
        finally
        {
            this.clientMetricsRegistration?.Dispose();
        }
    }

    private static string FormatProduceException(ProduceException<TKey, TValue> produceException) =>
        produceException.Error.Code.ToString();

    private static string FormatArgumentException(ArgumentException argumentException) =>
#if NET
        argumentException.GetType().FullName!;
#else
        argumentException.GetType().FullName;
#endif

    private static void GetTags(string topic, out TagList tags, int? partition = null, string? errorType = null)
    {
        tags = new TagList()
        {
            new KeyValuePair<string, object?>(
                SemanticConventions.AttributeMessagingOperationName,
                ConfluentKafkaCommon.SendOperationName),
            new KeyValuePair<string, object?>(
                SemanticConventions.AttributeMessagingOperationType,
                ConfluentKafkaCommon.SendOperationType),
            new KeyValuePair<string, object?>(
                SemanticConventions.AttributeMessagingSystemName,
                ConfluentKafkaCommon.KafkaMessagingSystem),
        };

        if (!ConfluentKafkaCommon.IsTopicNameTooLong(topic))
        {
            tags.Add(
                new KeyValuePair<string, object?>(
                    SemanticConventions.AttributeMessagingDestinationName,
                    topic));
        }

        if (partition is not null)
        {
            tags.Add(
                new KeyValuePair<string, object?>(
                    SemanticConventions.AttributeMessagingDestinationPartitionId,
                    partition.Value.ToString(CultureInfo.InvariantCulture)));
        }

        if (errorType is not null)
        {
            tags.Add(
                new KeyValuePair<string, object?>(
                    SemanticConventions.AttributeErrorType,
                    errorType));
        }
    }

    private static void RecordPublish(string topic, TimeSpan duration, string? errorType = null)
    {
        GetTags(topic, out var tags, partition: null, errorType);

        ConfluentKafkaCommon.SentMessagesCounter.Add(1, in tags);
        ConfluentKafkaCommon.OperationDurationHistogram.Record(duration.TotalSeconds, in tags);
    }

    private static void RecordPublish(TopicPartition topicPartition, TimeSpan duration, string? errorType = null)
    {
        GetTags(topicPartition.Topic, out var tags, partition: topicPartition.Partition, errorType);

        ConfluentKafkaCommon.SentMessagesCounter.Add(1, in tags);
        ConfluentKafkaCommon.OperationDurationHistogram.Record(duration.TotalSeconds, in tags);
    }

    private static void InjectTraceContext(Headers headers, string key, string value)
    {
        RemoveHeader(headers, key);
        headers.Add(key, Encoding.UTF8.GetBytes(value));
    }

    private static void RemoveHeader(Headers headers, string key)
    {
        // Headers.Remove allocates on every call, so it only runs when the key is present.
        if (headers.TryGetLastBytes(key, out _))
        {
            headers.Remove(key);
        }
    }

    private static Headers CreateHeaders(int capacity)
    {
        // Headers has no capacity constructor, so its backing list is sized to avoid regrowing it while copying.
        var headers = new Headers();
        if (headers.BackingList is List<IHeader> list)
        {
            list.Capacity = capacity;
        }

        return headers;
    }

    // Confluent.Kafka 2.4.0 has Headers.Add(Header) but no Headers.Add(IHeader).
    private static void AddHeader(Headers headers, IHeader header)
        => headers.Add(header as Header ?? new Header(header.Key, header.GetValueBytes()));

    private Activity? StartPublishActivity(DateTimeOffset start, string topic, Message<TKey, TValue> message, int? partition = null)
    {
        if (!this.options.Traces)
        {
            return null;
        }

        // A name which is too long to be a topic is not recorded in the span name or in messaging.destination.name.
        var isTopicNameTooLong = ConfluentKafkaCommon.IsTopicNameTooLong(topic);

        var spanName = isTopicNameTooLong
            ? ConfluentKafkaCommon.SendOperationName
            : string.Concat(ConfluentKafkaCommon.SendOperationName, " ", topic);

        // Provide the attributes that can influence sampling decisions at span creation time
        var initialTags = new TagList
        {
            { SemanticConventions.AttributeMessagingOperationName, ConfluentKafkaCommon.SendOperationName },
            { SemanticConventions.AttributeMessagingOperationType, ConfluentKafkaCommon.SendOperationType },
            { SemanticConventions.AttributeMessagingSystemName, ConfluentKafkaCommon.KafkaMessagingSystem },
        };

        if (!isTopicNameTooLong)
        {
            initialTags.Add(SemanticConventions.AttributeMessagingDestinationName, topic);
        }

        if (partition is { } partitionValue)
        {
            initialTags.Add(SemanticConventions.AttributeMessagingDestinationPartitionId, partitionValue.ToString(CultureInfo.InvariantCulture));
        }

        var activity = ConfluentKafkaCommon.ActivitySource.StartActivity(
            spanName,
            kind: ActivityKind.Producer,
            parentContext: default,
            tags: initialTags,
            links: null,
            startTime: start);

        if (activity == null)
        {
            return null;
        }

        if (activity.IsAllDataRequested)
        {
            activity.SetTag(SemanticConventions.AttributeMessagingClientId, this.Name);

            if (ConfluentKafkaCommon.FormatMessageKey(message.Key) is { } messageKey)
            {
                activity.SetTag(SemanticConventions.AttributeKafkaMessageKey, messageKey);
            }

            if (message.Value is null)
            {
                activity.SetTag(SemanticConventions.AttributeKafkaMessageTombstone, true);
            }

            if (this.clusterIdTask?.Status == TaskStatus.RanToCompletion
                && this.clusterIdTask.Result is { Length: > 0 } clusterId)
            {
                activity.SetTag(SemanticConventions.AttributeKafkaClusterId, clusterId);
            }
        }

        return activity;
    }

    /// <summary>
    /// Returns a copy of <paramref name="message"/> carrying the trace context of
    /// <paramref name="activity"/> for the wrapped producer. When the copy has headers,
    /// a copy of them is assigned to <paramref name="message"/>.
    /// </summary>
    private Message<TKey, TValue> CreateMessageWithTraceContext(Activity activity, Message<TKey, TValue> message)
    {
        // The application's Headers instance may be shared with other messages or
        // threads, so it is never modified and this send gets a new collection. A
        // propagator's Fields lists only the keys it may write, and its getter can throw, so the
        // headers it wrote are collected first and replace existing headers with the
        // same keys.
        var headers = new Headers();
        this.propagator.Inject(new PropagationContext(activity.Context, Baggage.Current), headers, InjectTraceContext);

        // Another send of the same message can assign message.Headers at any time.
        var existing = message.Headers;
        if (existing != null)
        {
            var injected = headers;
            headers = CreateHeaders(existing.Count + injected.Count);

            // A tracestate belongs to the traceparent it was sent with, and the propagator
            // writes one only when the new context has one.
            var injectsTraceParent = injected.TryGetLastBytes("traceparent", out _);

            // Indexing avoids the enumerator that foreach allocates on every send.
            for (var i = 0; i < existing.Count; i++)
            {
                var header = existing[i];
                if (injected.TryGetLastBytes(header.Key, out _)
                    || (injectsTraceParent && string.Equals(header.Key, "tracestate", StringComparison.Ordinal)))
                {
                    continue;
                }

                AddHeader(headers, header);
            }

            for (var i = 0; i < injected.Count; i++)
            {
                AddHeader(headers, injected[i]);
            }
        }

        if (existing == null && headers.Count == 0)
        {
            return new Message<TKey, TValue>
            {
                Key = message.Key,
                Value = message.Value,
                Timestamp = message.Timestamp,
            };
        }

        // A concurrent send can replace message.Headers and a serializer can add headers,
        // so the caller and the inner producer each get their own collection.
        var callerHeaders = CreateHeaders(headers.Count);
        for (var i = 0; i < headers.Count; i++)
        {
            AddHeader(callerHeaders, headers[i]);
        }

        message.Headers = callerHeaders;
        return new Message<TKey, TValue>
        {
            Key = message.Key,
            Value = message.Value,
            Timestamp = message.Timestamp,
            Headers = headers,
        };
    }
}

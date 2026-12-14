// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text;
using Confluent.Kafka;
using OpenTelemetry.Tests;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.ConfluentKafka.Tests;

[Collection(KafkaCollection.Name)]
[Trait("CategoryName", "KafkaIntegrationTests")]
public class TracingTests(KafkaFixture fixture)
{
    private readonly string connectionString = fixture.TypedContainer.GetConnectionString();

    [EnabledOnDockerPlatformFact(DockerPlatform.Linux)]
    public async Task BasicProduceAsyncToTopicTest()
    {
        var producerConfig = new ProducerConfig
        {
            BootstrapServers = this.connectionString,
        };
        InstrumentedProducerBuilder<string, string> producerBuilder = new(producerConfig);
        var sampler = new TestSampler();
        var activities = new List<Activity>();
        var topic = $"otel-topic-{Guid.NewGuid()}";
        using (Sdk.CreateTracerProviderBuilder()
                   .AddInMemoryExporter(activities)
                   .SetSampler(sampler)
                   .AddKafkaProducerInstrumentation(producerBuilder)
                   .Build())
        {
            using var producer = producerBuilder.Build();
            await producer.ProduceAsync(topic, new Message<string, string>
            {
                Value = "any_value",
            });
        }

        Assert.Contains(activities, activity => activity.DisplayName == "send " + topic);
        var activity = Assert.Single(activities);
        Assert.Equal(ActivityKind.Producer, activity.Kind);
        Assert.Equal("kafka", activity.GetTagValue(SemanticConventions.AttributeMessagingSystemName));
        Assert.Equal("send", activity.GetTagValue(SemanticConventions.AttributeMessagingOperationName));
        Assert.Equal("send", activity.GetTagValue(SemanticConventions.AttributeMessagingOperationType));
        Assert.Equal(topic, activity.GetTagValue("messaging.destination.name"));

        // The cluster ID is fetched in the background and is not awaited on the produce path,
        // so it may not have completed by the time this (first) span is created.
        var clusterId = activity.GetTagValue(SemanticConventions.AttributeKafkaClusterId) as string;
        Assert.True(clusterId is null || clusterId.Length > 0, $"Expected the cluster ID tag to be absent or non-empty, but got '{clusterId}'.");
    }

    [EnabledOnDockerPlatformFact(DockerPlatform.Linux)]
    public async Task ProduceAsyncWithForwardedTraceContextTest()
    {
        var producerConfig = new ProducerConfig
        {
            BootstrapServers = this.connectionString,
        };
        InstrumentedProducerBuilder<string, string> producerBuilder = new(producerConfig);
        var activities = new List<Activity>();
        var topic = $"otel-topic-{Guid.NewGuid()}";

        // For example, a message that forwards the headers of a consumed record.
        var message = new Message<string, string>
        {
            Value = "any_value",
            Headers = new Headers
            {
                { "traceparent", Encoding.UTF8.GetBytes("00-11111111111111111111111111111111-2222222222222222-01") },
                { "tracestate", Encoding.UTF8.GetBytes("vendor=old") },
                { "app-header", Encoding.UTF8.GetBytes("app-value") },
            },
        };

        using (Sdk.CreateTracerProviderBuilder()
                   .AddInMemoryExporter(activities)
                   .AddKafkaProducerInstrumentation(producerBuilder)
                   .Build())
        {
            using var producer = producerBuilder.Build();
            await producer.ProduceAsync(topic, message);
            await producer.ProduceAsync(topic, message);
        }

        var consumerConfig = new ConsumerConfig
        {
            BootstrapServers = this.connectionString,
            GroupId = $"test-consumer-group-{Guid.NewGuid()}",
            AutoOffsetReset = AutoOffsetReset.Earliest,
        };
        using var consumer = new ConsumerBuilder<string, string>(consumerConfig).Build();
        consumer.Subscribe(topic);

        for (var i = 0; i < 2; i++)
        {
            var consumeResult = consumer.Consume(TimeSpan.FromSeconds(30));
            Assert.NotNull(consumeResult);

            var headers = consumeResult.Message.Headers;
            var traceparent = Assert.Single(headers, h => h.Key == "traceparent");
            Assert.StartsWith(
                $"00-{activities[i].TraceId}-{activities[i].SpanId}-",
                Encoding.UTF8.GetString(traceparent.GetValueBytes()),
                StringComparison.Ordinal);
            Assert.DoesNotContain(headers, h => h.Key == "tracestate");
            var appHeader = Assert.Single(headers, h => h.Key == "app-header");
            Assert.Equal("app-value", Encoding.UTF8.GetString(appHeader.GetValueBytes()));
        }

        consumer.Close();
    }

    [EnabledOnDockerPlatformFact(DockerPlatform.Linux)]
    public async Task BasicProduceAsyncToTopicPartitionTest()
    {
        var producerConfig = new ProducerConfig
        {
            BootstrapServers = this.connectionString,
        };
        InstrumentedProducerBuilder<string, string> producerBuilder = new(producerConfig);
        var sampler = new TestSampler();
        var activities = new List<Activity>();
        var topic = $"otel-topic-{Guid.NewGuid()}";
        using (Sdk.CreateTracerProviderBuilder()
                   .AddInMemoryExporter(activities)
                   .SetSampler(sampler)
                   .AddKafkaProducerInstrumentation(producerBuilder)
                   .Build())
        {
            using var producer = producerBuilder.Build();
            await producer.ProduceAsync(new TopicPartition(topic, new Partition(0)), new Message<string, string>
            {
                Value = "any_value",
            });
        }

        Assert.Contains(activities, activity => activity.DisplayName == "send " + topic);
        var activity = Assert.Single(activities);
        Assert.Equal("kafka", activity.GetTagValue(SemanticConventions.AttributeMessagingSystemName));
        Assert.Equal("send", activity.GetTagValue(SemanticConventions.AttributeMessagingOperationName));
        Assert.Equal("send", activity.GetTagValue(SemanticConventions.AttributeMessagingOperationType));
        Assert.Equal(topic, activity.GetTagValue("messaging.destination.name"));
        Assert.Equal("0", activity.GetTagValue("messaging.destination.partition.id"));
    }

    [EnabledOnDockerPlatformFact(DockerPlatform.Linux)]
    public void BasicProduceSyncToTopicTest()
    {
        var producerConfig = new ProducerConfig
        {
            BootstrapServers = this.connectionString,
        };
        InstrumentedProducerBuilder<string, string> producerBuilder = new(producerConfig);
        var sampler = new TestSampler();
        var activities = new List<Activity>();
        var topic = $"otel-topic-{Guid.NewGuid()}";
        using (Sdk.CreateTracerProviderBuilder()
                   .AddInMemoryExporter(activities)
                   .SetSampler(sampler)
                   .AddKafkaProducerInstrumentation(producerBuilder)
                   .Build())
        {
            using var producer = producerBuilder.Build();
            producer.Produce(topic, new Message<string, string>
            {
                Value = "any_value",
            });
        }

        Assert.Contains(activities, activity => activity.DisplayName == "send " + topic);
        var activity = Assert.Single(activities);
        Assert.Equal("kafka", activity.GetTagValue(SemanticConventions.AttributeMessagingSystemName));
        Assert.Equal("send", activity.GetTagValue(SemanticConventions.AttributeMessagingOperationName));
        Assert.Equal("send", activity.GetTagValue(SemanticConventions.AttributeMessagingOperationType));
        Assert.Equal(topic, activity.GetTagValue("messaging.destination.name"));
    }

    [EnabledOnDockerPlatformFact(DockerPlatform.Linux)]
    public void BasicProduceSyncToTopicPartitionTest()
    {
        var producerConfig = new ProducerConfig
        {
            BootstrapServers = this.connectionString,
        };
        InstrumentedProducerBuilder<string, string> producerBuilder = new(producerConfig);
        var sampler = new TestSampler();
        var activities = new List<Activity>();
        var topic = $"otel-topic-{Guid.NewGuid()}";
        using (Sdk.CreateTracerProviderBuilder()
                   .AddInMemoryExporter(activities)
                   .SetSampler(sampler)
                   .AddKafkaProducerInstrumentation(producerBuilder)
                   .Build())
        {
            using var producer = producerBuilder.Build();
            producer.Produce(new TopicPartition(topic, new Partition(0)), new Message<string, string>
            {
                Value = "any_value",
            });
        }

        Assert.Contains(activities, activity => activity.DisplayName == "send " + topic);
        var activity = Assert.Single(activities);
        Assert.Equal("kafka", activity.GetTagValue(SemanticConventions.AttributeMessagingSystemName));
        Assert.Equal("send", activity.GetTagValue(SemanticConventions.AttributeMessagingOperationName));
        Assert.Equal("send", activity.GetTagValue(SemanticConventions.AttributeMessagingOperationType));
        Assert.Equal(topic, activity.GetTagValue("messaging.destination.name"));
        Assert.Equal("0", activity.GetTagValue("messaging.destination.partition.id"));
    }

    [EnabledOnDockerPlatformFact(DockerPlatform.Linux)]
    public async Task BasicConsumeWithCancellationTokenTest()
    {
        var topic = await KafkaHelpers.ProduceTestMessageAsync(this.connectionString);

        var consumerConfig = new ConsumerConfig
        {
            BootstrapServers = this.connectionString,
            GroupId = "test-consumer-group",
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnablePartitionEof = true,
        };
        InstrumentedConsumerBuilder<string, string> consumerBuilder = new(consumerConfig);
        var sampler = new TestSampler();
        var activities = new List<Activity>();
        using (Sdk.CreateTracerProviderBuilder()
                .AddInMemoryExporter(activities)
                .SetSampler(sampler)
                .AddKafkaConsumerInstrumentation(consumerBuilder)
                .Build())
        {
            using var consumer = consumerBuilder.Build();
            consumer.Subscribe(topic);
            while (true)
            {
                var consumeResult = consumer.Consume();
                if (consumeResult == null)
                {
                    continue;
                }

                if (consumeResult.IsPartitionEOF)
                {
                    break;
                }
            }

            consumer.Close();
        }

        Assert.Contains(activities, activity => activity.DisplayName == "poll " + topic);
        var activity = Assert.Single(activities);
        Assert.Equal(ActivityKind.Client, activity.Kind);
        Assert.Equal("kafka", activity.GetTagValue(SemanticConventions.AttributeMessagingSystemName));
        Assert.Equal("poll", activity.GetTagValue(SemanticConventions.AttributeMessagingOperationName));
        Assert.Equal("receive", activity.GetTagValue(SemanticConventions.AttributeMessagingOperationType));
        Assert.Equal(topic, activity.GetTagValue("messaging.destination.name"));
        Assert.Equal("0", activity.GetTagValue("messaging.destination.partition.id"));
        Assert.Equal(0L, activity.GetTagValue("kafka.offset"));
        Assert.Equal("test-consumer-group", activity.GetTagValue("messaging.consumer.group.name"));

        // The cluster ID is fetched in the background and is not awaited on the consume path,
        // so it may not have completed by the time this (first) span is created.
        var clusterId = activity.GetTagValue(SemanticConventions.AttributeKafkaClusterId) as string;
        Assert.True(clusterId is null || clusterId.Length > 0, $"Expected the cluster ID tag to be absent or non-empty, but got '{clusterId}'.");
    }

    [EnabledOnDockerPlatformFact(DockerPlatform.Linux)]
    public async Task BasicConsumeWithTimeoutMsTest()
    {
        var topic = await KafkaHelpers.ProduceTestMessageAsync(this.connectionString);

        var consumerConfig = new ConsumerConfig
        {
            BootstrapServers = this.connectionString,
            GroupId = "test-consumer-group",
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnablePartitionEof = true,
        };
        InstrumentedConsumerBuilder<string, string> consumerBuilder = new(consumerConfig);
        var sampler = new TestSampler();
        var activities = new List<Activity>();
        using (Sdk.CreateTracerProviderBuilder()
                .AddInMemoryExporter(activities)
                .SetSampler(sampler)
                .AddKafkaConsumerInstrumentation(consumerBuilder)
                .Build())
        {
            using var consumer = consumerBuilder.Build();
            consumer.Subscribe(topic);
            while (true)
            {
                var consumeResult = consumer.Consume(100);
                if (consumeResult == null)
                {
                    continue;
                }

                if (consumeResult.IsPartitionEOF)
                {
                    break;
                }
            }

            consumer.Close();
        }

        Assert.Contains(activities, activity => activity.DisplayName == "poll " + topic);
        var activity = Assert.Single(activities);
        Assert.Equal("kafka", activity.GetTagValue(SemanticConventions.AttributeMessagingSystemName));
        Assert.Equal("poll", activity.GetTagValue(SemanticConventions.AttributeMessagingOperationName));
        Assert.Equal("receive", activity.GetTagValue(SemanticConventions.AttributeMessagingOperationType));
        Assert.Equal(topic, activity.GetTagValue("messaging.destination.name"));
        Assert.Equal("0", activity.GetTagValue("messaging.destination.partition.id"));
        Assert.Equal(0L, activity.GetTagValue("kafka.offset"));
        Assert.Equal("test-consumer-group", activity.GetTagValue("messaging.consumer.group.name"));
    }

    [EnabledOnDockerPlatformFact(DockerPlatform.Linux)]
    public async Task BasicConsumeWithTimeoutTimespanTest()
    {
        var topic = await KafkaHelpers.ProduceTestMessageAsync(this.connectionString);

        var consumerConfig = new ConsumerConfig
        {
            BootstrapServers = this.connectionString,
            GroupId = "test-consumer-group",
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnablePartitionEof = true,
        };
        InstrumentedConsumerBuilder<string, string> consumerBuilder = new(consumerConfig);
        var sampler = new TestSampler();
        var activities = new List<Activity>();
        using (Sdk.CreateTracerProviderBuilder()
                .AddInMemoryExporter(activities)
                .SetSampler(sampler)
                .AddKafkaConsumerInstrumentation(consumerBuilder)
                .Build())
        {
            using var consumer = consumerBuilder.Build();
            consumer.Subscribe(topic);
            while (true)
            {
                var consumeResult = consumer.Consume(TimeSpan.FromMilliseconds(100));
                if (consumeResult == null)
                {
                    continue;
                }

                if (consumeResult.IsPartitionEOF)
                {
                    break;
                }
            }

            consumer.Close();
        }

        Assert.Contains(activities, activity => activity.DisplayName == "poll " + topic);
        var activity = Assert.Single(activities);
        Assert.Equal("kafka", activity.GetTagValue(SemanticConventions.AttributeMessagingSystemName));
        Assert.Equal("poll", activity.GetTagValue(SemanticConventions.AttributeMessagingOperationName));
        Assert.Equal("receive", activity.GetTagValue(SemanticConventions.AttributeMessagingOperationType));
        Assert.Equal(topic, activity.GetTagValue("messaging.destination.name"));
        Assert.Equal("0", activity.GetTagValue("messaging.destination.partition.id"));
        Assert.Equal(0L, activity.GetTagValue("kafka.offset"));
        Assert.Equal("test-consumer-group", activity.GetTagValue("messaging.consumer.group.name"));
    }

    [EnabledOnDockerPlatformFact(DockerPlatform.Linux)]
    public async Task ConsumeAndProcessMessageTest()
    {
        var topic = await KafkaHelpers.ProduceTestMessageAsync(this.connectionString);

        var consumerConfig = new ConsumerConfig
        {
            BootstrapServers = this.connectionString,
            GroupId = "test-consumer-group",
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnablePartitionEof = true,
        };
        InstrumentedConsumerBuilder<string, string> consumerBuilder = new(consumerConfig);
        var sampler = new TestSampler();
        var activities = new List<Activity>();
        using (Sdk.CreateTracerProviderBuilder()
                .AddInMemoryExporter(activities)
                .SetSampler(sampler)
                .AddKafkaConsumerInstrumentation(consumerBuilder)
                .Build())
        {
            using var consumer = consumerBuilder.Build();
            consumer.Subscribe(topic);
            while (true)
            {
                var consumeResult = await consumer.ConsumeAndProcessMessageAsync(NoOpAsync);
                if (consumeResult == null)
                {
                    continue;
                }

                if (consumeResult.IsPartitionEOF)
                {
                    break;
                }
            }

            consumer.Close();
        }

        var processActivity = Assert.Single(activities, activity => activity.DisplayName == "process " + topic);

        Assert.Equal(ActivityKind.Consumer, processActivity.Kind);
        Assert.Equal("kafka", processActivity.GetTagValue(SemanticConventions.AttributeMessagingSystemName));
        Assert.Equal("process", processActivity.GetTagValue(SemanticConventions.AttributeMessagingOperationName));
        Assert.Equal("process", processActivity.GetTagValue(SemanticConventions.AttributeMessagingOperationType));
        Assert.Equal(topic, processActivity.GetTagValue("messaging.destination.name"));
        Assert.Equal("0", processActivity.GetTagValue("messaging.destination.partition.id"));
        Assert.Equal(0L, processActivity.GetTagValue("kafka.offset"));
        Assert.Equal("test-consumer-group", processActivity.GetTagValue("messaging.consumer.group.name"));

        // The cluster ID is fetched in the background and is not awaited on the consume path,
        // so it may not have completed by the time this (first) span is created.
        var clusterId = processActivity.GetTagValue(SemanticConventions.AttributeKafkaClusterId) as string;
        Assert.True(clusterId is null || clusterId.Length > 0, $"Expected the cluster ID tag to be absent or non-empty, but got '{clusterId}'.");

        static ValueTask NoOpAsync(
            ConsumeResult<string, string> consumeResult,
            Activity? activity,
            CancellationToken cancellationToken = default)
        {
            return default;
        }
    }

    [EnabledOnDockerPlatformFact(DockerPlatform.Linux)]
    public async Task ConsumeAndProcessMessageShouldPropagateException()
    {
        var topic = await KafkaHelpers.ProduceTestMessageAsync(this.connectionString);

        var consumerConfig = new ConsumerConfig
        {
            BootstrapServers = this.connectionString,
            GroupId = "test-consumer-group",
            AutoOffsetReset = AutoOffsetReset.Earliest,
        };
        InstrumentedConsumerBuilder<string, string> consumerBuilder = new(consumerConfig);

        using var consumer = consumerBuilder.Build();
        consumer.Subscribe(topic);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await consumer.ConsumeAndProcessMessageAsync(ExceptionOpAsync));

        static ValueTask ExceptionOpAsync(
            ConsumeResult<string, string> consumeResult,
            Activity? activity,
            CancellationToken cancellationToken = default)
        {
            throw new InvalidOperationException();
        }
    }
}

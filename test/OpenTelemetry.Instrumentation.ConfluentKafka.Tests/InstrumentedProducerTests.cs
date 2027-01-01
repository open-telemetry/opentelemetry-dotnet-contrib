// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text;
using Confluent.Kafka;
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.ConfluentKafka.Tests;

[Collection(KafkaProducerStatisticsTestGroup.Name)]
public class InstrumentedProducerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisposeRemovesClientMetricsEvenWhenNativeDisposeThrows(bool throws)
    {
        using var registration = new KafkaProducerMetricsRegistration();
        var nativeProducer = new FakeProducer<string, string> { ThrowOnDispose = throws };
        using var producer = new InstrumentedProducer<string, string>(
            nativeProducer,
            new ConfluentKafkaProducerInstrumentationOptions<string, string>(),
            clientMetricsRegistration: registration);
        registration.Update(KafkaProducerStatisticsTests.ReadFixture("active"));

        if (throws)
        {
            Assert.Throws<InvalidOperationException>(producer.Dispose);
            nativeProducer.ThrowOnDispose = false;
        }
        else
        {
            producer.Dispose();
        }

        Assert.Null(registration.Snapshot);
    }

    [Fact]
    public async Task ProduceAsync_Topic_CreatesActivityWithCorrectTags()
    {
        var activities = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(ConfluentKafkaCommon.ActivitySource.Name)
            .AddInMemoryExporter(activities)
            .Build())
        {
            var fakeProducer = new FakeProducer<string, string>();
            var options = new ConfluentKafkaProducerInstrumentationOptions<string, string>
            {
                Traces = true,
                Metrics = false,
            };
            var instrumentedProducer = new InstrumentedProducer<string, string>(fakeProducer, options);

            await instrumentedProducer.ProduceAsync(
                "unit-test-topic",
                new Message<string, string> { Value = "hello" },
                TestContext.Current.CancellationToken);

            tracerProvider.ForceFlush();
        }

        var activity = activities.Single(a => a.DisplayName == "send unit-test-topic");

        Assert.Equal(ActivityKind.Producer, activity.Kind);
        Assert.StartsWith("https://opentelemetry.io/schemas/", activity.Source.TelemetrySchemaUrl, StringComparison.Ordinal);
        Assert.Equal("kafka", activity.GetTagValue(SemanticConventions.AttributeMessagingSystemName));
        Assert.Equal("send", activity.GetTagValue(SemanticConventions.AttributeMessagingOperationName));
        Assert.Equal("send", activity.GetTagValue(SemanticConventions.AttributeMessagingOperationType));
        Assert.Equal("unit-test-topic", activity.GetTagValue(SemanticConventions.AttributeMessagingDestinationName));
    }

    [Fact]
    public async Task ProduceAsync_TopicPartition_SetsPartitionTag()
    {
        var activities = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(ConfluentKafkaCommon.ActivitySource.Name)
            .AddInMemoryExporter(activities)
            .Build())
        {
            var fakeProducer = new FakeProducer<string, string>();
            var options = new ConfluentKafkaProducerInstrumentationOptions<string, string>
            {
                Traces = true,
                Metrics = false,
            };
            var instrumentedProducer = new InstrumentedProducer<string, string>(fakeProducer, options);

            await instrumentedProducer.ProduceAsync(
                new TopicPartition("partition-topic", new Partition(3)),
                new Message<string, string> { Key = "msg-key", Value = "hello" },
                TestContext.Current.CancellationToken);

            tracerProvider.ForceFlush();
        }

        var activity = activities.Single(a => a.DisplayName == "send partition-topic");
        Assert.Equal("3", activity.GetTagValue(SemanticConventions.AttributeMessagingDestinationPartitionId));
        Assert.Equal("msg-key", activity.GetTagValue(SemanticConventions.AttributeKafkaMessageKey));
        Assert.Null(activity.GetTagValue(SemanticConventions.AttributeKafkaMessageTombstone));
    }

    [Fact]
    public async Task ProduceAsync_EmptyKey_SetsKeyTag()
    {
        var activities = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(ConfluentKafkaCommon.ActivitySource.Name)
            .AddInMemoryExporter(activities)
            .Build())
        {
            var fakeProducer = new FakeProducer<string, string>();
            var options = new ConfluentKafkaProducerInstrumentationOptions<string, string>
            {
                Traces = true,
                Metrics = false,
            };
            var instrumentedProducer = new InstrumentedProducer<string, string>(fakeProducer, options);

            await instrumentedProducer.ProduceAsync(
                "empty-key-topic",
                new Message<string, string> { Key = string.Empty, Value = "hello" },
                TestContext.Current.CancellationToken);

            tracerProvider.ForceFlush();
        }

        var activity = activities.Single(a => a.DisplayName == "send empty-key-topic");
        Assert.Equal(string.Empty, activity.GetTagValue(SemanticConventions.AttributeKafkaMessageKey));
    }

    [Fact]
    public async Task ProduceAsync_TombstoneMessage_SetsTombstoneTag()
    {
        var activities = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(ConfluentKafkaCommon.ActivitySource.Name)
            .AddInMemoryExporter(activities)
            .Build())
        {
            var fakeProducer = new FakeProducer<string, string>();
            var options = new ConfluentKafkaProducerInstrumentationOptions<string, string>
            {
                Traces = true,
                Metrics = false,
            };
            var instrumentedProducer = new InstrumentedProducer<string, string>(fakeProducer, options);

            await instrumentedProducer.ProduceAsync(
                "tombstone-topic",
                new Message<string, string> { Key = "msg-key", Value = null! },
                TestContext.Current.CancellationToken);

            tracerProvider.ForceFlush();
        }

        var activity = activities.Single(a => a.DisplayName == "send tombstone-topic");
        Assert.Equal(true, activity.GetTagValue(SemanticConventions.AttributeKafkaMessageTombstone));
    }

    [Fact]
    public async Task ProduceAsync_TracesDisabled_NoActivityCreated()
    {
        var activities = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(ConfluentKafkaCommon.ActivitySource.Name)
            .AddInMemoryExporter(activities)
            .Build())
        {
            var fakeProducer = new FakeProducer<string, string>();
            var options = new ConfluentKafkaProducerInstrumentationOptions<string, string>
            {
                Traces = false,
                Metrics = false,
            };
            var instrumentedProducer = new InstrumentedProducer<string, string>(fakeProducer, options);

            await instrumentedProducer.ProduceAsync(
                "disabled-traces-topic",
                new Message<string, string> { Value = "hello" },
                TestContext.Current.CancellationToken);

            tracerProvider.ForceFlush();
        }

        Assert.DoesNotContain(activities, a => a.DisplayName == "send disabled-traces-topic");
    }

    [Fact]
    public async Task ProduceAsync_WhenProducerThrows_SetsErrorStatusAndRethrows()
    {
        var activities = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(ConfluentKafkaCommon.ActivitySource.Name)
            .AddInMemoryExporter(activities)
            .Build())
        {
            var fakeProducer = new FakeProducer<string, string>
            {
                ThrowArgumentException = new ArgumentException("bad topic", "topic"),
            };
            var options = new ConfluentKafkaProducerInstrumentationOptions<string, string>
            {
                Traces = true,
                Metrics = false,
            };
            var instrumentedProducer = new InstrumentedProducer<string, string>(fakeProducer, options);

            await Assert.ThrowsAsync<ArgumentException>(
                () => instrumentedProducer.ProduceAsync(
                        "error-topic",
                        new Message<string, string> { Value = "hello" },
                        TestContext.Current.CancellationToken));

            tracerProvider.ForceFlush();
        }

        var activity = activities.Single(a => a.DisplayName == "send error-topic");

        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        Assert.Null(activity.StatusDescription);

        var errorType = activity.GetTagValue(SemanticConventions.AttributeErrorType)?.ToString();
        Assert.NotNull(errorType);
        Assert.Contains("ArgumentException", errorType);
    }

    [Fact]
    public async Task ProduceAsync_InjectsTraceContextIntoMessageHeaders()
    {
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(ConfluentKafkaCommon.ActivitySource.Name)
            .Build();

        var fakeProducer = new FakeProducer<string, string>();
        var options = new ConfluentKafkaProducerInstrumentationOptions<string, string>
        {
            Traces = true,
            Metrics = false,
        };
        var instrumentedProducer = new InstrumentedProducer<string, string>(fakeProducer, options);

        var message = new Message<string, string> { Value = "hello" };
        await instrumentedProducer.ProduceAsync("header-inject-topic", message, TestContext.Current.CancellationToken);

        // Trace context should have been injected into headers
        Assert.NotNull(message.Headers);
        Assert.True(message.Headers.Count > 0, "Expected trace context headers to be injected.");
        Assert.Contains(message.Headers, h => h.Key == "traceparent");
    }

    [Fact]
    public async Task ProduceAsync_SameMessageTwice_ReplacesTraceContextHeader()
    {
        var activities = new List<Activity>();
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(ConfluentKafkaCommon.ActivitySource.Name)
            .AddInMemoryExporter(activities)
            .Build();

        var fakeProducer = new FakeProducer<string, string>();
        var options = new ConfluentKafkaProducerInstrumentationOptions<string, string>
        {
            Traces = true,
            Metrics = false,
        };
        var instrumentedProducer = new InstrumentedProducer<string, string>(fakeProducer, options);

        var message = new Message<string, string> { Value = "hello" };
        await instrumentedProducer.ProduceAsync("retry-topic", message, TestContext.Current.CancellationToken);
        await instrumentedProducer.ProduceAsync("retry-topic", message, TestContext.Current.CancellationToken);

        var traceparent = Assert.Single(message.Headers, h => h.Key == "traceparent");
        Assert.Contains(
            $"-{activities[1].SpanId}-",
            Encoding.UTF8.GetString(traceparent.GetValueBytes()),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task ProduceAsync_MessageWithTraceContextHeader_ReplacesIt()
    {
        var activities = new List<Activity>();
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(ConfluentKafkaCommon.ActivitySource.Name)
            .AddInMemoryExporter(activities)
            .Build();

        var fakeProducer = new FakeProducer<string, string>();
        var options = new ConfluentKafkaProducerInstrumentationOptions<string, string>
        {
            Traces = true,
            Metrics = false,
        };
        var instrumentedProducer = new InstrumentedProducer<string, string>(fakeProducer, options);

        // For example, a message that forwards the headers of a consumed record.
        var message = new Message<string, string>
        {
            Value = "hello",
            Headers = new Headers
            {
                { "traceparent", Encoding.UTF8.GetBytes("00-11111111111111111111111111111111-2222222222222222-01") },
                { "app-header", Encoding.UTF8.GetBytes("app-value") },
            },
        };
        await instrumentedProducer.ProduceAsync("forward-topic", message, TestContext.Current.CancellationToken);

        var traceparent = Assert.Single(message.Headers, h => h.Key == "traceparent");
        Assert.Contains(
            $"-{Assert.Single(activities).SpanId}-",
            Encoding.UTF8.GetString(traceparent.GetValueBytes()),
            StringComparison.Ordinal);
        Assert.Single(message.Headers, h => h.Key == "app-header");
    }

    [Fact]
    public async Task ProduceAsync_MessageWithTraceState_RemovesItWithTraceParent()
    {
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(ConfluentKafkaCommon.ActivitySource.Name)
            .Build();

        var fakeProducer = new FakeProducer<string, string>();
        var options = new ConfluentKafkaProducerInstrumentationOptions<string, string>
        {
            Traces = true,
            Metrics = false,
        };
        var instrumentedProducer = new InstrumentedProducer<string, string>(fakeProducer, options);

        // The forwarded tracestate belongs to the forwarded traceparent, and the producer's span has no tracestate.
        var message = new Message<string, string>
        {
            Value = "hello",
            Headers = new Headers
            {
                { "traceparent", Encoding.UTF8.GetBytes("00-11111111111111111111111111111111-2222222222222222-01") },
                { "tracestate", Encoding.UTF8.GetBytes("vendor=old") },
            },
        };
        await instrumentedProducer.ProduceAsync("forward-topic", message, TestContext.Current.CancellationToken);

        Assert.DoesNotContain(message.Headers, h => h.Key == "tracestate");
    }

    [Fact]
    public async Task ProduceAsync_MessageWithTraceStateAndSpanWithTraceState_KeepsOnlyTheNewOne()
    {
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(ConfluentKafkaCommon.ActivitySource.Name)
            .Build();

        var fakeProducer = new FakeProducer<string, string>();
        var options = new ConfluentKafkaProducerInstrumentationOptions<string, string>
        {
            Traces = true,
            Metrics = false,
        };
        var instrumentedProducer = new InstrumentedProducer<string, string>(fakeProducer, options);

        var message = new Message<string, string>
        {
            Value = "hello",
            Headers = new Headers
            {
                { "traceparent", Encoding.UTF8.GetBytes("00-11111111111111111111111111111111-2222222222222222-01") },
                { "tracestate", Encoding.UTF8.GetBytes("vendor=old") },
            },
        };

        // The producer's span inherits its parent's tracestate.
        var parent = new Activity("parent")
        {
            ActivityTraceFlags = ActivityTraceFlags.Recorded,
            TraceStateString = "vendor=new",
        };
        using (parent.Start())
        {
            await instrumentedProducer.ProduceAsync("forward-topic", message, TestContext.Current.CancellationToken);
        }

        var tracestate = Assert.Single(message.Headers, h => h.Key == "tracestate");
        Assert.Equal("vendor=new", Encoding.UTF8.GetString(tracestate.GetValueBytes()));
    }

    [Fact]
    public async Task ProduceAsync_PropagatorWritingTraceStateFirst_KeepsTheNewTraceState()
    {
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(ConfluentKafkaCommon.ActivitySource.Name)
            .Build();

        var message = new Message<string, string>
        {
            Value = "hello",
            Headers = new Headers
            {
                { "traceparent", Encoding.UTF8.GetBytes("00-11111111111111111111111111111111-2222222222222222-01") },
                { "tracestate", Encoding.UTF8.GetBytes("vendor=old") },
            },
        };

        await ProduceWithPropagatorAsync(
            new FixedHeadersPropagator(
                ("tracestate", "vendor=new"),
                ("traceparent", "00-33333333333333333333333333333333-4444444444444444-01")),
            message);

        var tracestate = Assert.Single(message.Headers, h => h.Key == "tracestate");
        Assert.Equal("vendor=new", Encoding.UTF8.GetString(tracestate.GetValueBytes()));
        Assert.Single(message.Headers, h => h.Key == "traceparent");
    }

    [Fact]
    public async Task ProduceAsync_PropagatorWithoutFields_KeepsExistingTraceContext()
    {
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(ConfluentKafkaCommon.ActivitySource.Name)
            .Build();

        var message = new Message<string, string>
        {
            Value = "hello",
            Headers = new Headers
            {
                { "traceparent", Encoding.UTF8.GetBytes("00-11111111111111111111111111111111-2222222222222222-01") },
                { "tracestate", Encoding.UTF8.GetBytes("vendor=old") },
            },
        };

        // Like the no-op propagator, this one reports no fields and injects nothing.
        await ProduceWithPropagatorAsync(new FixedHeadersPropagator { GetFields = () => null }, message);

        var traceparent = Assert.Single(message.Headers, h => h.Key == "traceparent");
        Assert.Equal(
            "00-11111111111111111111111111111111-2222222222222222-01",
            Encoding.UTF8.GetString(traceparent.GetValueBytes()));
        var tracestate = Assert.Single(message.Headers, h => h.Key == "tracestate");
        Assert.Equal("vendor=old", Encoding.UTF8.GetString(tracestate.GetValueBytes()));
    }

    [Fact]
    public async Task ProduceAsync_PropagatorWhoseFieldsThrows_ReplacesTraceContext()
    {
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(ConfluentKafkaCommon.ActivitySource.Name)
            .Build();

        var message = new Message<string, string>
        {
            Value = "hello",
            Headers = new Headers
            {
                { "traceparent", Encoding.UTF8.GetBytes("00-11111111111111111111111111111111-2222222222222222-01") },
                { "tracestate", Encoding.UTF8.GetBytes("vendor=old") },
            },
        };

        await ProduceWithPropagatorAsync(
            new FixedHeadersPropagator(("traceparent", "00-33333333333333333333333333333333-4444444444444444-01"))
            {
                GetFields = () => throw new NotImplementedException(),
            },
            message);

        var traceparent = Assert.Single(message.Headers, h => h.Key == "traceparent");
        Assert.Equal(
            "00-33333333333333333333333333333333-4444444444444444-01",
            Encoding.UTF8.GetString(traceparent.GetValueBytes()));
        Assert.DoesNotContain(message.Headers, h => h.Key == "tracestate");
    }

    [Fact]
    public async Task ProduceAsync_PropagatorReportingTraceParentButNotInjectingIt_KeepsTheTraceState()
    {
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(ConfluentKafkaCommon.ActivitySource.Name)
            .Build();

        var message = new Message<string, string>
        {
            Value = "hello",
            Headers = new Headers
            {
                { "traceparent", Encoding.UTF8.GetBytes("00-11111111111111111111111111111111-2222222222222222-01") },
                { "tracestate", Encoding.UTF8.GetBytes("vendor=old") },
            },
        };

        await ProduceWithPropagatorAsync(
            new FixedHeadersPropagator { GetFields = () => new HashSet<string> { "traceparent", "tracestate" } },
            message);

        var tracestate = Assert.Single(message.Headers, h => h.Key == "tracestate");
        Assert.Equal("vendor=old", Encoding.UTF8.GetString(tracestate.GetValueBytes()));
    }

    [Fact]
    public async Task ProduceAsync_PropagatorWritingAKeyTwice_SendsTheLastValue()
    {
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(ConfluentKafkaCommon.ActivitySource.Name)
            .Build();

        var message = new Message<string, string> { Value = "hello" };
        await ProduceWithPropagatorAsync(
            new FixedHeadersPropagator(("baggage", "key=1"), ("baggage", "key=2")),
            message);

        var baggage = Assert.Single(message.Headers, h => h.Key == "baggage");
        Assert.Equal("key=2", Encoding.UTF8.GetString(baggage.GetValueBytes()));
    }

    [Fact]
    public async Task ProduceAsync_NoHeadersAndNothingInjected_LeavesHeadersNull()
    {
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(ConfluentKafkaCommon.ActivitySource.Name)
            .Build();

        var message = new Message<string, string> { Value = "hello" };
        await ProduceWithPropagatorAsync(new FixedHeadersPropagator(), message);

        Assert.Null(message.Headers);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProduceAsync_SendsACopyWithTheMessageFields(bool injectsHeaders)
    {
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(ConfluentKafkaCommon.ActivitySource.Name)
            .Build();

        var timestamp = new Timestamp(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        var message = new Message<string, string> { Key = "key", Value = "value", Timestamp = timestamp };
        var propagator = injectsHeaders
            ? new FixedHeadersPropagator(("traceparent", "00-11111111111111111111111111111111-2222222222222222-01"))
            : new FixedHeadersPropagator();

        var sent = await ProduceWithPropagatorAsync(propagator, message);

        Assert.NotNull(sent);
        Assert.NotSame(message, sent);
        Assert.Equal("key", sent.Key);
        Assert.Equal("value", sent.Value);
        Assert.Equal(timestamp, sent.Timestamp);
        Assert.Equal(injectsHeaders, sent.Headers != null);
    }

    [Fact]
    public async Task ProduceAsync_MessageWithBaggageAndNoCurrentBaggage_KeepsIt()
    {
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(ConfluentKafkaCommon.ActivitySource.Name)
            .Build();

        var fakeProducer = new FakeProducer<string, string>();
        var options = new ConfluentKafkaProducerInstrumentationOptions<string, string>
        {
            Traces = true,
            Metrics = false,
        };
        var instrumentedProducer = new InstrumentedProducer<string, string>(fakeProducer, options);

        // The consumer instrumentation does not set Baggage.Current, so a forwarded
        // baggage header is the only copy of the upstream baggage.
        var message = new Message<string, string>
        {
            Value = "hello",
            Headers = new Headers
            {
                { "traceparent", Encoding.UTF8.GetBytes("00-11111111111111111111111111111111-2222222222222222-01") },
                { "baggage", Encoding.UTF8.GetBytes("key=value") },
            },
        };
        await instrumentedProducer.ProduceAsync("forward-topic", message, TestContext.Current.CancellationToken);

        var baggage = Assert.Single(message.Headers, h => h.Key == "baggage");
        Assert.Equal("key=value", Encoding.UTF8.GetString(baggage.GetValueBytes()));
    }

    [Fact]
    public async Task ProduceAsync_MessageWithCustomHeader_CopiesIt()
    {
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(ConfluentKafkaCommon.ActivitySource.Name)
            .Build();

        var fakeProducer = new FakeProducer<string, string>();
        var options = new ConfluentKafkaProducerInstrumentationOptions<string, string>
        {
            Traces = true,
            Metrics = false,
        };
        var instrumentedProducer = new InstrumentedProducer<string, string>(fakeProducer, options);

        // Confluent.Kafka 2.14.2 added Headers.Add(IHeader). The minimum supported
        // version lacks it, so the header is added through the backing list.
        var headers = new Headers();
        ((List<IHeader>)headers.BackingList).Add(new CustomHeader("app-header", Encoding.UTF8.GetBytes("app-value")));
        var message = new Message<string, string> { Value = "hello", Headers = headers };
        await instrumentedProducer.ProduceAsync("custom-header-topic", message, TestContext.Current.CancellationToken);

        var header = Assert.Single(message.Headers, h => h.Key == "app-header");
        Assert.Equal("app-value", Encoding.UTF8.GetString(header.GetValueBytes()));
    }

    [Fact]
    public async Task ProduceAsync_MessagesSharingHeaders_LeavesSharedHeadersUnchanged()
    {
        var activities = new List<Activity>();
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(ConfluentKafkaCommon.ActivitySource.Name)
            .AddInMemoryExporter(activities)
            .Build();

        var fakeProducer = new FakeProducer<string, string>();
        var options = new ConfluentKafkaProducerInstrumentationOptions<string, string>
        {
            Traces = true,
            Metrics = false,
        };
        var instrumentedProducer = new InstrumentedProducer<string, string>(fakeProducer, options);

        // A Headers instance shared between messages can also be shared between threads,
        // which is only safe while the producer does not write to it.
        var shared = new Headers { { "app-header", Encoding.UTF8.GetBytes("app-value") } };
        var first = new Message<string, string> { Value = "first", Headers = shared };
        var second = new Message<string, string> { Value = "second", Headers = shared };
        await instrumentedProducer.ProduceAsync("shared-headers-topic", first, TestContext.Current.CancellationToken);
        await instrumentedProducer.ProduceAsync("shared-headers-topic", second, TestContext.Current.CancellationToken);

        var header = Assert.Single(shared);
        Assert.Equal("app-header", header.Key);

        var firstTraceparent = Assert.Single(first.Headers, h => h.Key == "traceparent");
        var secondTraceparent = Assert.Single(second.Headers, h => h.Key == "traceparent");
        Assert.Contains(
            $"-{activities[0].SpanId}-",
            Encoding.UTF8.GetString(firstTraceparent.GetValueBytes()),
            StringComparison.Ordinal);
        Assert.Contains(
            $"-{activities[1].SpanId}-",
            Encoding.UTF8.GetString(secondTraceparent.GetValueBytes()),
            StringComparison.Ordinal);
        Assert.Single(first.Headers, h => h.Key == "app-header");
    }

    [Fact]
    public void ProduceSync_Topic_CreatesActivity()
    {
        var activities = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(ConfluentKafkaCommon.ActivitySource.Name)
            .AddInMemoryExporter(activities)
            .Build())
        {
            var fakeProducer = new FakeProducer<string, string>();
            var options = new ConfluentKafkaProducerInstrumentationOptions<string, string>
            {
                Traces = true,
                Metrics = false,
            };
            var instrumentedProducer = new InstrumentedProducer<string, string>(fakeProducer, options);

            instrumentedProducer.Produce("sync-topic", new Message<string, string> { Value = "hello" });

            tracerProvider.ForceFlush();
        }

        Assert.Contains(activities, a => a.DisplayName == "send sync-topic");
    }

    [Fact]
    public async Task ProduceAsync_TopicNameAtMaximumLength_RecordsTopic()
    {
        var topic = new string('a', ConfluentKafkaCommon.MaxTopicNameLength);
        var activities = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(ConfluentKafkaCommon.ActivitySource.Name)
            .AddInMemoryExporter(activities)
            .Build())
        {
            var fakeProducer = new FakeProducer<string, string>();
            var options = new ConfluentKafkaProducerInstrumentationOptions<string, string>
            {
                Traces = true,
                Metrics = false,
            };
            var instrumentedProducer = new InstrumentedProducer<string, string>(fakeProducer, options);

            await instrumentedProducer.ProduceAsync(
                topic,
                new Message<string, string> { Value = "hello" },
                TestContext.Current.CancellationToken);

            tracerProvider.ForceFlush();
        }

        var activity = activities.Single(a => a.DisplayName == "send " + topic);
        Assert.Equal(topic, activity.GetTagValue(SemanticConventions.AttributeMessagingDestinationName));
    }

    [Fact]
    public async Task Produce_TopicNameTooLong_OmitsTopicFromActivity()
    {
        const string messageKey = "too-long-topic-activity";
        var topic = new string('a', ConfluentKafkaCommon.MaxTopicNameLength + 1);
        var topicPartition = new TopicPartition(topic, new Partition(3));
        var activities = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(ConfluentKafkaCommon.ActivitySource.Name)
            .AddInMemoryExporter(activities)
            .Build())
        {
            var fakeProducer = new FakeProducer<string, string>();
            var options = new ConfluentKafkaProducerInstrumentationOptions<string, string>
            {
                Traces = true,
                Metrics = false,
            };
            var instrumentedProducer = new InstrumentedProducer<string, string>(fakeProducer, options);

            await instrumentedProducer.ProduceAsync(topic, new Message<string, string> { Key = messageKey, Value = "hello" }, TestContext.Current.CancellationToken);
            await instrumentedProducer.ProduceAsync(topicPartition, new Message<string, string> { Key = messageKey, Value = "hello" }, TestContext.Current.CancellationToken);
            instrumentedProducer.Produce(topic, new Message<string, string> { Key = messageKey, Value = "hello" });
            instrumentedProducer.Produce(topicPartition, new Message<string, string> { Key = messageKey, Value = "hello" });

            tracerProvider.ForceFlush();
        }

        var produced = activities.Where(a => messageKey.Equals(a.GetTagValue(SemanticConventions.AttributeKafkaMessageKey))).ToList();

        Assert.Equal(4, produced.Count);
        Assert.All(produced, activity =>
        {
            Assert.Equal("send", activity.DisplayName);
            Assert.Equal("send", activity.GetTagValue(SemanticConventions.AttributeMessagingOperationName));
            Assert.DoesNotContain(activity.TagObjects, tag => tag.Key == SemanticConventions.AttributeMessagingDestinationName);
        });
    }

    [Fact]
    public async Task Produce_TopicNameTooLong_OmitsTopicFromMetrics()
    {
        const string partitionId = "424242";
        var topic = new string('a', ConfluentKafkaCommon.MaxTopicNameLength + 1);
        var topicPartition = new TopicPartition(topic, new Partition(424242));
        var metrics = new List<Metric>();

        using (var meterProvider = Sdk.CreateMeterProviderBuilder()
            .AddMeter(ConfluentKafkaCommon.Meter.Name)
            .AddInMemoryExporter(metrics)
            .Build())
        {
            var fakeProducer = new FakeProducer<string, string>();
            var options = new ConfluentKafkaProducerInstrumentationOptions<string, string>
            {
                Traces = false,
                Metrics = true,
            };
            var instrumentedProducer = new InstrumentedProducer<string, string>(fakeProducer, options);

            await instrumentedProducer.ProduceAsync(topic, new Message<string, string> { Value = "hello" }, TestContext.Current.CancellationToken);
            await instrumentedProducer.ProduceAsync(topicPartition, new Message<string, string> { Value = "hello" }, TestContext.Current.CancellationToken);
            instrumentedProducer.Produce(topic, new Message<string, string> { Value = "hello" });
            instrumentedProducer.Produce(topicPartition, new Message<string, string> { Value = "hello" });

            meterProvider.EnsureMetricsAreFlushed();
        }

        var partitionPoints = 0;

        foreach (var metric in metrics)
        {
            foreach (ref readonly var metricPoint in metric.GetMetricPoints())
            {
                string? destinationName = null;
                var hasDestinationName = false;
                var isPartitionPoint = false;

                foreach (var tag in metricPoint.Tags)
                {
                    if (tag.Key == SemanticConventions.AttributeMessagingDestinationName)
                    {
                        hasDestinationName = true;
                        destinationName = tag.Value?.ToString();
                    }
                    else if (tag.Key == SemanticConventions.AttributeMessagingDestinationPartitionId)
                    {
                        isPartitionPoint = partitionId.Equals(tag.Value);
                    }
                }

                Assert.NotEqual(topic, destinationName);

                if (isPartitionPoint)
                {
                    Assert.False(hasDestinationName);
                    partitionPoints++;
                }
            }
        }

        // One point for each of the sent messages counter and the operation duration histogram.
        Assert.True(partitionPoints >= 2, "Expected the metrics of the rejected topic to be recorded without the topic name.");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Produce_SameMessageSentDuringAnotherSend_EachSendGetsItsOwnTraceContext(
        bool useAsync,
        bool useTopicPartition)
    {
        var activities = new List<Activity>();
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(ConfluentKafkaCommon.ActivitySource.Name)
            .AddInMemoryExporter(activities)
            .Build();

        var fakeProducer = new FakeProducer<string, string>();
        var options = new ConfluentKafkaProducerInstrumentationOptions<string, string>
        {
            Traces = true,
            Metrics = false,
        };
        var instrumentedProducer = new InstrumentedProducer<string, string>(fakeProducer, options);
        var message = new Message<string, string> { Value = "hello" };

        // When the first send reaches the inner producer, a second send of the same message
        // runs to completion before the first one reads the message, as two threads could.
        var sentTraceParents = new List<string>();
        var secondSendStarted = false;
        fakeProducer.OnProduce = sent =>
        {
            if (!secondSendStarted)
            {
                secondSendStarted = true;
                instrumentedProducer.Produce("concurrent-topic", message);
            }

            sentTraceParents.Add(GetTraceParent(sent));
        };

        await ProduceWithOverloadAsync(instrumentedProducer, message, useAsync, useTopicPartition);

        // The second send stops, and is exported, first.
        Assert.Equal(2, activities.Count);
        Assert.Equal(2, sentTraceParents.Count);
        Assert.Contains($"-{activities[0].SpanId}-", sentTraceParents[0], StringComparison.Ordinal);
        Assert.Contains($"-{activities[1].SpanId}-", sentTraceParents[1], StringComparison.Ordinal);

        static string GetTraceParent(Message<string, string> sent)
        {
            var traceparent = Assert.Single(sent.Headers, h => h.Key == "traceparent");
            return Encoding.UTF8.GetString(traceparent.GetValueBytes());
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Produce_SameMessageSentWithAndWithoutBaggage_EachSendCarriesItsOwnBaggage(
        bool useAsync,
        bool useTopicPartition)
    {
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(ConfluentKafkaCommon.ActivitySource.Name)
            .Build();

        // The producer reads the default propagator when it is created, and the tests in
        // this assembly run one at a time.
        var previous = Propagators.DefaultTextMapPropagator;
        Sdk.SetDefaultTextMapPropagator(new BaggagePropagator());
        try
        {
            var fakeProducer = new FakeProducer<string, string>();
            var options = new ConfluentKafkaProducerInstrumentationOptions<string, string>
            {
                Traces = true,
                Metrics = false,
            };
            var instrumentedProducer = new InstrumentedProducer<string, string>(fakeProducer, options);
            var message = new Message<string, string> { Value = "hello" };

            // The first send has no baggage, so nothing is injected. A second send of the same
            // message with baggage runs before the first one reads the message.
            var sentBaggage = new List<string?>();
            var secondSendStarted = false;
            fakeProducer.OnProduce = sent =>
            {
                if (!secondSendStarted)
                {
                    secondSendStarted = true;
                    var previousBaggage = Baggage.Current;
                    Baggage.Current = Baggage.Create(new Dictionary<string, string> { ["key"] = "value" });
                    try
                    {
                        instrumentedProducer.Produce("concurrent-topic", message);
                    }
                    finally
                    {
                        Baggage.Current = previousBaggage;
                    }
                }

                sentBaggage.Add(
                    sent.Headers is { } headers && headers.TryGetLastBytes("baggage", out var value)
                        ? Encoding.UTF8.GetString(value)
                        : null);
            };

            await ProduceWithOverloadAsync(instrumentedProducer, message, useAsync, useTopicPartition);

            // The second send reaches the inner producer first.
            Assert.Equal(2, sentBaggage.Count);
            Assert.Equal("key=value", sentBaggage[0]);
            Assert.Null(sentBaggage[1]);
        }
        finally
        {
            Sdk.SetDefaultTextMapPropagator(previous);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Produce_SerializerAddingHeaders_HeadersStayWithTheirSend(bool useAsync, bool useTopicPartition)
    {
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(ConfluentKafkaCommon.ActivitySource.Name)
            .Build();

        var fakeProducer = new FakeProducer<string, string>();
        var options = new ConfluentKafkaProducerInstrumentationOptions<string, string>
        {
            Traces = true,
            Metrics = false,
        };
        var instrumentedProducer = new InstrumentedProducer<string, string>(fakeProducer, options);
        var message = new Message<string, string> { Value = "hello" };

        // Like a serializer that writes a schema ID header, the inner producer adds a header to
        // the collection it receives. A second send of the same message runs during the first.
        var sentSchemaIdCounts = new List<int>();
        var secondSendStarted = false;
        fakeProducer.OnProduce = sent =>
        {
            sent.Headers.Add("schema-id", [1]);
            if (!secondSendStarted)
            {
                secondSendStarted = true;
                instrumentedProducer.Produce("concurrent-topic", message);
            }

            sentSchemaIdCounts.Add(sent.Headers.Count(h => h.Key == "schema-id"));
        };

        await ProduceWithOverloadAsync(instrumentedProducer, message, useAsync, useTopicPartition);

        Assert.Equal(2, sentSchemaIdCounts.Count);
        Assert.All(sentSchemaIdCounts, count => Assert.Equal(1, count));
        Assert.DoesNotContain(message.Headers, h => h.Key == "schema-id");
    }

    private static async Task ProduceWithOverloadAsync(
        InstrumentedProducer<string, string> producer,
        Message<string, string> message,
        bool useAsync,
        bool useTopicPartition)
    {
        var topicPartition = new TopicPartition("concurrent-topic", new Partition(0));
        var cancellationToken = TestContext.Current.CancellationToken;
        if (useAsync)
        {
            _ = useTopicPartition
                ? await producer.ProduceAsync(topicPartition, message, cancellationToken)
                : await producer.ProduceAsync("concurrent-topic", message, cancellationToken);
        }
        else if (useTopicPartition)
        {
            producer.Produce(topicPartition, message);
        }
        else
        {
            producer.Produce("concurrent-topic", message);
        }
    }

    private static async Task<Message<string, string>?> ProduceWithPropagatorAsync(
        TextMapPropagator propagator,
        Message<string, string> message)
    {
        // The producer reads the default propagator when it is created, and the tests in
        // this assembly run one at a time.
        var previous = Propagators.DefaultTextMapPropagator;
        Sdk.SetDefaultTextMapPropagator(propagator);
        try
        {
            var options = new ConfluentKafkaProducerInstrumentationOptions<string, string>
            {
                Traces = true,
                Metrics = false,
            };
            Message<string, string>? sent = null;
            var instrumentedProducer = new InstrumentedProducer<string, string>(
                new FakeProducer<string, string> { OnProduce = m => sent = m },
                options);
            await instrumentedProducer.ProduceAsync("propagator-topic", message, TestContext.Current.CancellationToken);
            return sent;
        }
        finally
        {
            Sdk.SetDefaultTextMapPropagator(previous);
        }
    }

    private sealed class FixedHeadersPropagator(params (string Key, string Value)[] headers) : TextMapPropagator
    {
        // Fields only describes what a propagator may write, so a test can make it disagree with Inject.
        public Func<ISet<string>?>? GetFields { get; init; }

        public override ISet<string>? Fields =>
            this.GetFields is { } getFields ? getFields() : new HashSet<string>(headers.Select(h => h.Key));

        public override PropagationContext Extract<T>(
            PropagationContext context,
            T carrier,
            Func<T, string, IEnumerable<string>?> getter) => context;

        public override void Inject<T>(PropagationContext context, T carrier, Action<T, string, string> setter)
        {
            foreach (var (key, value) in headers)
            {
                setter(carrier, key, value);
            }
        }
    }

    private sealed class CustomHeader(string key, byte[] value) : IHeader
    {
        public string Key => key;

        public byte[] GetValueBytes() => value;
    }

    private sealed class FakeProducer<TKey, TValue> : IProducer<TKey, TValue>
    {
        public bool ThrowOnDispose { get; set; }

        public ArgumentException? ThrowArgumentException { get; set; }

        public Action<Message<TKey, TValue>>? OnProduce { get; set; }

        public Handle Handle => null!;

        public string Name => "fake-producer-1";

        public int AddBrokers(string brokers) => 0;

        public void SetSaslCredentials(string username, string password)
        {
            // No-op
        }

        public Task<DeliveryResult<TKey, TValue>> ProduceAsync(
            string topic,
            Message<TKey, TValue> message,
            CancellationToken cancellationToken = default)
        {
            this.OnProduce?.Invoke(message);

            return this.ThrowArgumentException != null
                ? throw this.ThrowArgumentException
                : Task.FromResult(new DeliveryResult<TKey, TValue>
                {
                    Topic = topic,
                    Status = PersistenceStatus.Persisted,
                });
        }

        public Task<DeliveryResult<TKey, TValue>> ProduceAsync(
            TopicPartition topicPartition,
            Message<TKey, TValue> message,
            CancellationToken cancellationToken = default)
        {
            this.OnProduce?.Invoke(message);

            return this.ThrowArgumentException != null
                ? throw this.ThrowArgumentException
                : Task.FromResult(new DeliveryResult<TKey, TValue>
                {
                    Topic = topicPartition.Topic,
                    Status = PersistenceStatus.Persisted,
                });
        }

        public void Produce(string topic, Message<TKey, TValue> message, Action<DeliveryReport<TKey, TValue>>? deliveryHandler = null)
        {
            this.OnProduce?.Invoke(message);

            if (this.ThrowArgumentException != null)
            {
                throw this.ThrowArgumentException;
            }
        }

        public void Produce(TopicPartition topicPartition, Message<TKey, TValue> message, Action<DeliveryReport<TKey, TValue>>? deliveryHandler = null)
        {
            this.OnProduce?.Invoke(message);

            if (this.ThrowArgumentException != null)
            {
                throw this.ThrowArgumentException;
            }
        }

        public int Poll(TimeSpan timeout) => 0;

        public int Flush(TimeSpan timeout) => 0;

        public void Flush(CancellationToken cancellationToken = default)
        {
            // No-op
        }

        public void InitTransactions(TimeSpan timeout)
        {
            // No-op
        }

        public void BeginTransaction()
        {
            // No-op
        }

        public void CommitTransaction(TimeSpan timeout)
        {
            // No-op
        }

        public void CommitTransaction()
        {
            // No-op
        }

        public void AbortTransaction(TimeSpan timeout)
        {
            // No-op
        }

        public void AbortTransaction()
        {
            // No-op
        }

        public void SendOffsetsToTransaction(IEnumerable<TopicPartitionOffset> offsets, IConsumerGroupMetadata groupMetadata, TimeSpan timeout)
        {
            // No-op
        }

        public void Dispose()
        {
            if (this.ThrowOnDispose)
            {
                throw new InvalidOperationException("Native disposal failed.");
            }
        }
    }
}

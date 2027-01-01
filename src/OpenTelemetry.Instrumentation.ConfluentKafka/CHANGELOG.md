# Changelog

## Unreleased

* Added opt-in, process-aggregated native producer gauge metrics from
  `librdkafka` statistics, covering buffer capacity, in-flight requests,
  internal queue latency, and broker throttling.
  ([#5508](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5508))

* Fixed `InstrumentedProducerBuilder<TKey, TValue>.Build()` throwing
  `InvalidCastException` when constructed with a non-`ClientConfig`
  key-value collection.
  ([#5508](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5508))

## 0.7.0-alpha.1

Released 2026-Dec-18

* Updated OpenTelemetry core component version(s) to `1.22.0`.
  ([#6228](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6228))

* Fixed duplicate `traceparent`, `tracestate` and `baggage` headers when a
  message is produced again, shares its `Headers`, or already carries them.
  Injected headers replace existing ones with the same key, and a new
  `traceparent` drops the existing `tracestate`. A traced send assigns a new
  `Headers` to `Message.Headers`, so later edits through a reference to the
  original collection are not sent. The wrapped producer receives a copy of
  the message, which a `DeliveryResult` or `ProduceException` may hold.
  ([#6221](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6221))

## 0.6.0-alpha.2

Released 2026-Dec-04

* Allow `ConsumeAndProcessMessageAsync` to be used with any
  `IConsumer<TKey, TValue>` implementation (such as test doubles in unit tests)
  instead of throwing `ArgumentException` when the consumer is not an internal
  `InstrumentedConsumer<TKey, TValue>`.
  ([#5918](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5918))

* Fixed unbounded memory growth when a producer is called with topic names
  which are too long to be valid. A topic name longer than 249 characters,
  the maximum length Kafka allows, is now omitted from the producer metrics
  and spans.
  ([#6151](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6151))

* A cluster id reported by the broker that is longer than 256 characters is now
  omitted from the `kafka.cluster.id` span attribute.
  ([#6171](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6171))

## 0.6.0-alpha.1

Released 2026-Nov-11

* **Breaking Change** Dropped support for `net8.0` and `net9.0`.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

* Add support for .NET 11.0.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

* Updated OpenTelemetry core component version(s) to `1.21.0`.
  ([#5969](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5969))

## 0.5.0-alpha.1

Released 2026-Nov-05

* **Breaking change**: Updated the traces and metrics emitted by the Kafka
  producer and consumer to follow the
  [v1.45.0 messaging semantic conventions](https://github.com/open-telemetry/semantic-conventions/tree/v1.45.0/docs/messaging).
  The following attributes were renamed:

  * `messaging.system.name` (replacing `messaging.system`), on both spans and
    metrics
  * `kafka.offset` (replacing `messaging.kafka.offset`)
  * `kafka.message.key` (replacing `messaging.kafka.message.key`)
  * `kafka.message.tombstone` (replacing `messaging.kafka.message.tombstone`)
  * `kafka.cluster.id` (replacing `messaging.kafka.cluster.id`)

  ([#5831](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5831))

## 0.4.0-alpha.1

Released 2026-Nov-04

* Fixed unbounded memory use caused by long string message keys being recorded
  in full in the `messaging.kafka.message.key` span attribute. Keys longer than
  256 characters are now truncated.
  ([#5859](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5859))

* Added the `UseCreationContextAsParent` option to
  `ConfluentKafkaInstrumentedConsumerBuilderOptions`. When enabled, the
  `process` span created by `ConsumeAndProcessMessageAsync` uses the message
  creation context (extracted from the message headers) as its parent instead
  of only linking to it, as allowed by the messaging semantic conventions.
  ([#5510](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5510))

## 0.3.0-alpha.4

Released 2026-Oct-21

* Updated OpenTelemetry core component version(s) to `1.20.1`.
  ([#5651](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5651))

## 0.3.0-alpha.3

Released 2026-Oct-15

* Updated OpenTelemetry core component version(s) to `1.20.0`.
  ([#5541](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5541))

## 0.3.0-alpha.2

Released 2026-Sep-18

* Fixed Kafka spans exporting unsanitized exception messages as status descriptions.
  ([#5214](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5214))

* Updated OpenTelemetry core component version(s) to `1.19.0`.
  ([#5240](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5240))

## 0.3.0-alpha.1

Released 2026-Aug-21

* Updated Semantic Conventions to [v1.44.0](https://github.com/open-telemetry/semantic-conventions/releases/tag/v1.44.0).
  ([#4976](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4976))

* Added `messaging.kafka.cluster.id` span attribute.
  ([#4739](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4739))

* Updated OpenTelemetry core component version(s) to `1.18.0`.
  ([#5022](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5022))

## 0.2.0-alpha.2

Released 2026-Jul-17

* Updated OpenTelemetry core component version(s) to `1.17.0`.
  ([#4773](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4773))

## 0.2.0-alpha.1

Released 2026-Jul-08

* Updated OpenTelemetry core component version(s) to `1.16.0`.
  ([#4487](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4487))

* Supported manual configuration of traces and metrics for Kafka consumers
  and producers created outside a DI container.
  ([#4545](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4545))

* Assemblies are now digitally signed using cosign.
  ([#4637](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4637))

* **Breaking change**: Updated the traces and metrics emitted by the Kafka
  producer and consumer to follow the
  [v1.43.0 messaging semantic conventions](https://github.com/open-telemetry/semantic-conventions/tree/v1.43.0/docs/messaging).
  The producer `send` span (previously `publish`) and the consumer `poll`
  span (previously `receive`, and now emitted with `ActivityKind.Client`) now
  set:

  * `messaging.operation.name` and `messaging.operation.type`
    (replacing `messaging.operation`)
  * `messaging.client.id` (replacing `messaging.client_id`)
  * `messaging.consumer.group.name` (replacing
    `messaging.kafka.consumer.group`)
  * `messaging.destination.partition.id` (a string) (replacing
    `messaging.kafka.destination.partition`)
  * `messaging.kafka.offset` (replacing `messaging.kafka.message.offset`)

  `messaging.kafka.message.key` is now emitted as a string when the key has an
  unambiguous canonical representation; otherwise, the attribute is omitted.

  The metrics were renamed to:

  * `messaging.client.operation.duration`
    (replacing `messaging.publish.duration` and `messaging.receive.duration`)
  * `messaging.client.sent.messages` (replacing `messaging.publish.messages`)
  * `messaging.client.consumed.messages`
    (replacing `messaging.receive.messages`).

  `error.type` is now reported as the language-agnostic Kafka error code for
  Kafka errors (`ProduceException`/`ConsumeException`), or the exception type
  name for other failures (such as an `ArgumentException` from the producer or
  an exception thrown by a message handler).
  ([#4636](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4636))

* Metrics and traces now include a telemetry schema URL.
  ([#4636](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4636))

## 0.1.0-alpha.7

Released 2026-May-29

* Fixed an issue in `InstrumentedConsumer` where `messaging.receive.duration`
  and `messaging.receive.messages` metrics were not emitted when `ConsumeException`
  is thrown by the `Consume` method.
  ([#4433](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4433))

## 0.1.0-alpha.6

Released 2026-Apr-21

* Updated OpenTelemetry core component version(s) to `1.15.3`.
  ([#4166](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4166))

## 0.1.0-alpha.5

Released 2026-Jan-21

* Updated OpenTelemetry core component version(s) to `1.15.0`.
  ([#3721](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3721))

## 0.1.0-alpha.4

Released 2025-Nov-13

* Add support for .NET 10.0.
  ([#2822](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2822))

* Update .NET 10.0 NuGet package versions from `10.0.0-rc.2.25502.107` to `10.0.0`.
  ([#3403](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3403))

* Updated OpenTelemetry core component version(s) to `1.14.0`.
  ([#3403](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3403))

## 0.1.0-alpha.3

Released 2025-Oct-23

* Drop support for .NET 6 as this target is no longer supported
  and add .NET Standard 2.0 target.
  ([#2142](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2142))

* Trace instrumentation will now call the [Activity.SetStatus](https://learn.microsoft.com/dotnet/api/system.diagnostics.activity.setstatus)
  API instead of the deprecated OpenTelemetry API package extension when setting
  span status. For details see: [Setting Status](https://github.com/open-telemetry/opentelemetry-dotnet/blob/main/src/OpenTelemetry.Api/README.md#setting-status).
  ([#2358](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2358))

* The `messaging.receive.duration` and `messaging.publish.duration` histograms
  (measured in seconds) produced by the metrics instrumentation in this package
  now uses the [Advice API](https://github.com/open-telemetry/opentelemetry-dotnet/blob/core-1.10.0/docs/metrics/customizing-the-sdk/README.md#explicit-bucket-histogram-aggregation)
  to set default explicit buckets following the [OpenTelemetry Specification](https://github.com/open-telemetry/semantic-conventions/blob/v1.24.0/docs/messaging/messaging-metrics.md).
  ([#2430](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2430))

* Rethrow exception on consume and process.
  ([#2847](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2847))

* Updated OpenTelemetry core component version(s) to `1.13.1`.
  ([#3218](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3218))

## 0.1.0-alpha.2

Released 2024-Sep-18

* Add named instrumentation support
  ([#2074](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2074))

## 0.1.0-alpha.1

Released 2024-Sep-16

* Initial release

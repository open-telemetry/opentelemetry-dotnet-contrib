# Changelog

## Unreleased

* Fixed the log record processor added by `AddBaggageProcessor()` adding
  baggage entries with the same keys as the scope values of a log record, and
  adding more baggage entries than fit within the log record attribute count
  limit (`OTEL_LOGRECORD_ATTRIBUTE_COUNT_LIMIT`, then
  `OTEL_ATTRIBUTE_COUNT_LIMIT`, 128 by default) together with the attributes,
  scope values and exception of the log record. Baggage entries whose keys are
  already present in a scope are now skipped, and baggage entries are only
  added while there is room left below the limit. Log records whose scopes
  cannot be inspected safely are passed on without baggage entries.
  ([#6184](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6184))

## 1.21.0-beta.2

Released 2026-Dec-03

* Fixed unbounded memory growth when `AttachLogsToActivityEvent` is used. Each
  loaded copy of the assembly now adds at most 128 log and exception events
  combined to an `Activity`.
  ([#6145](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6145))

* Fixed `AttachLogsToActivityEvent` attaching log messages when an `Activity`
  has already stopped or stops during log conversion.
  ([#6145](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6145))

## 1.21.0-beta.1

Released 2026-Nov-11

* **Breaking Change** Dropped support for `net8.0` and `net9.0`.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

* Add support for .NET 11.0.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

* Updated OpenTelemetry core component version(s) to `1.21.0`.
  ([#5969](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5969))

## 1.20.1-beta.2

Released 2026-Nov-06

* **Breaking Change** `BaggageActivityProcessor` now adds baggage as tags when
  the activity ends instead of when it starts, and no longer replaces tags
  which are already present on the activity. Baggage tags are therefore not
  present while the activity is running. To have them exported, call
  `AddBaggageActivityProcessor` before adding the exporter.
  ([#5857](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5857))

## 1.20.1-beta.1

Released 2026-Oct-21

* Updated OpenTelemetry core component version(s) to `1.20.1`.
  ([#5651](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5651))

## 1.20.0-beta.1

Released 2026-Oct-15

* `AutoFlushActivityProcessor` now logs a warning when
  `TracerProvider.ForceFlush` does not complete within
  its configured timeout.
  ([#2721](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/issues/2721))

* Fixed the log record processor added by `AddBaggageProcessor()` adding
  baggage entries ahead of, and with the same keys as, the attributes of the
  log record. Baggage can be set by callers, so an entry with the same key as
  an attribute of the log record could shadow the application's value. The
  log record's own attributes now come first and baggage entries whose keys
  are already present are skipped.
  ([#5431](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5431))

* Added `W3CTraceState`, an immutable parsed view of a W3C `tracestate` header
  exposing the get, add, update and delete operations the OpenTelemetry
  [tracing API](https://github.com/open-telemetry/opentelemetry-specification/blob/v1.60.0/specification/trace/api.md#tracestate)
  specification defines, and preserving the valid members it did not generate.
  ([#5115](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5115))

* Updated OpenTelemetry core component version(s) to `1.20.0`.
  ([#5541](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5541))

## 1.19.1-beta.1

Released 2026-Sep-21

* Updated OpenTelemetry core component version(s) to `1.19.1`.
  ([#5329](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5329))

## 1.19.0-beta.1

Released 2026-Sep-18

* Updated OpenTelemetry core component version(s) to `1.19.0`.
  ([#5240](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5240))

## 1.18.0-beta.1

Released 2026-Aug-21

* Updated OpenTelemetry core component version(s) to `1.18.0`.
  ([#5022](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5022))

## 1.17.0-beta.2

Released 2026-Aug-13

* Added `ConsistentProbabilitySampler`, a consistent probability based sampler
  implementing the OpenTelemetry
  [probability sampling](https://opentelemetry.io/docs/specs/otel/trace/tracestate-probability-sampling/)
  specification.
  ([#4629](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4629))

## 1.17.0-beta.1

Released 2026-Jul-17

* Updated OpenTelemetry core component version(s) to `1.17.0`.
  ([#4773](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4773))

## 1.16.0-beta.1

Released 2026-Jul-09

* Updated OpenTelemetry core component version(s) to `1.16.0`.
  ([#4487](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4487))

* Assemblies are now digitally signed using cosign.
  ([#4637](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4637))

## 1.15.0-beta.1

Released 2026-Apr-21

* Fixed `RateLimitingSampler` to reject non-positive `maxTracesPerSecond` values.
  ([#4127](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4127))

* Updated OpenTelemetry core component version(s) to `1.15.3`.
  ([#4166](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4166))

## 1.14.0-beta.1

Released 2025-Nov-13

* Add support for .NET 10.0.
  ([#2822](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2822))

* Update .NET 10.0 NuGet package versions from `10.0.0-rc.2.25502.107` to `10.0.0`.
  ([#3403](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3403))

* Updated OpenTelemetry core component version(s) to `1.14.0`.
  ([#3403](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3403))

## 1.13.0-beta.1

Released 2025-Oct-23

* Updated OpenTelemetry core component version(s) to `1.13.1`.
  ([#3218](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3218))

## 1.11.0-beta.1

Released 2025-Mar-05

* Updated OpenTelemetry core component version(s) to `1.11.2`.
  ([#2582](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2582))

## 1.10.0-beta.1

Released 2024-Dec-30

* Dropped support for the `net7.0` target because .NET 7 is no longer supported.
  ([#2038](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/issues/2038))

* Update BaggageActivityProcessor to require baggage key predicate.
  ([#1816](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1816))

* Added rate limiting sampler which limits the number of traces to the specified
rate per second. For details see
  [RateLimitingSampler](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/tree/main/src/OpenTelemetry.Extensions#ratelimitingsampler).
  ([#1996](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1996))

* Drop support for .NET 6 as this target is no longer supported and add .NET 8 target.
  ([#2124](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2124))

* Updated OpenTelemetry core component version(s) to `1.10.0`.
  ([#2317](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2317))

* Adds Baggage LogRecord Processor.
  ([#2354](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2354))

## 1.0.0-beta.5

Released 2024-May-08

* Add LogToActivityEventConversionOptions.Filter callback
  ([#1059](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1059))

* Update OpenTelemetry SDK version to `1.8.1`.
  ([#1668](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1668))

* Add Baggage Activity Processor.
  ([#1659](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1659))

## 1.0.0-beta.4

Released 2023-Feb-27

* Update OpenTelemetry to 1.4.0
  ([#1038](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1038))

## 1.0.0-beta.3

Released 2022-Nov-09

* Update OpenTelemetry to 1.4.0-beta.2
  ([#680](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/680))

* Implemented auto flush activity processor
  ([#297](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/297))

* Removes .NET Framework 4.6.1. The minimum .NET Framework version
  supported is .NET 4.6.2.

* Removes net5.0 target as .NET 5.0 is going out
  of support. The package keeps netstandard2.0 target, so it
  can still be used with .NET5.0 apps.
  ([#617](https://github.com/open-telemetry/opentelemetry-dotnet/pull/617))

* Going forward the NuGet package will be
  [`OpenTelemetry.Extensions`](https://www.nuget.org/packages/OpenTelemetry.Extensions).
  Older versions will remain at
  [`OpenTelemetry.Contrib.Preview`](https://www.nuget.org/packages/OpenTelemetry.Contrib.Preview)
  [(#266)](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/266)

## 1.0.0-beta2

* This is the first release of `OpenTelemetry.Contrib.Preview` package.

For more details, please refer to the [README](README.md).

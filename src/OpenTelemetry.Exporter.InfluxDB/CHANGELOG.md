# Changelog

## Unreleased

## 1.0.0-alpha.19

Released 2026-Dec-18

* Data points whose line protocol record is longer than 65,535 bytes are now
  dropped and reported through the `OpenTelemetry-Exporter-InfluxDB` event
  source instead of causing the write request containing them to fail.
  ([#6153](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6153))

* Raised the minimum `System.Text.Json` version to `10.0.16` to address
  [CVE-2026-128145](https://github.com/advisories/GHSA-jhxf-6qff-p2jg).
  ([#6220](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6220))

* Updated OpenTelemetry core component version(s) to `1.22.0`.
  ([#6228](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6228))

## 1.0.0-alpha.18

Released 2026-Nov-11

* **Breaking Change** Dropped support for `net8.0` and `net9.0`.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

* Add support for .NET 11.0.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

* Updated OpenTelemetry core component version(s) to `1.21.0`.
  ([#5969](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5969))

## 1.0.0-alpha.17

Released 2026-Nov-04

* Fixed invalid line protocol produced by certain metric tag keys and values.
  ([#5842](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5842))

* Limited HTTP write responses buffered by the InfluxDB exporter to 1 MiB.
  Larger responses cause the export to fail.
  ([#5861](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5861))

## 1.0.0-alpha.16

Released 2026-Oct-21

* Updated OpenTelemetry core component version(s) to `1.20.1`.
  ([#5651](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5651))

## 1.0.0-alpha.15

Released 2026-Oct-15

* Fixed attribute keys and values containing backslashes producing invalid
  line protocol, which caused InfluxDB to reject the entire batch of metrics
  being written.
  ([#5430](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5430))

* Data points that cannot be written because none of their values can be
  represented in line protocol (NaN or infinite values) are now reported
  through the `OpenTelemetry-Exporter-InfluxDB` event source instead of being
  dropped silently.
  ([#5430](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5430))

* Updated OpenTelemetry core component version(s) to `1.20.0`.
  ([#5541](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5541))

## 1.0.0-alpha.14

Released 2026-Sep-21

* Updated OpenTelemetry core component version(s) to `1.19.1`.
  ([#5329](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5329))

## 1.0.0-alpha.13

Released 2026-Sep-18

* Updated OpenTelemetry core component version(s) to `1.19.0`.
  ([#5240](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5240))

## 1.0.0-alpha.12

Released 2026-Aug-21

* Updated OpenTelemetry core component version(s) to `1.18.0`.
  ([#5022](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5022))

## 1.0.0-alpha.11

Released 2026-Jul-24

* Write metrics synchronously and report `ExportResult.Failure` when a write to
  InfluxDB fails, so the SDK applies backpressure instead of growing an unbounded
  in-memory buffer while InfluxDB is unavailable. The `FlushInterval` option is
  deprecated as it no longer applies.
  ([#4861](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4861))

## 1.0.0-alpha.10

Released 2026-Jul-17

* Updated OpenTelemetry core component version(s) to `1.17.0`.
  ([#4773](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4773))

## 1.0.0-alpha.9

Released 2026-Jul-09

* Updated OpenTelemetry core component version(s) to `1.16.0`.
  ([#4487](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4487))

* Assemblies are now digitally signed using cosign.
  ([#4637](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4637))

## 1.0.0-alpha.8

Released 2026-Apr-21

* Custom metric tags are now exported.
  ([#4014](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4014))

* Export histogram bucket counts as cumulative values instead of delta values
  in `TelegrafPrometheusWriterV2` to fix the "histogram records counts are not
  monotonic" error in InfluxDB.
  ([#3920](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3920))

* Updated OpenTelemetry core component version(s) to `1.15.3`.
  ([#4166](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4166))

## 1.0.0-alpha.7

Released 2026-Jan-21

* Updated OpenTelemetry core component version(s) to `1.15.0`.
  ([#3721](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3721))

## 1.0.0-alpha.6

Released 2025-Nov-13

* Add support for .NET 10.0.
  ([#2822](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2822))

* Update .NET 10.0 NuGet package versions from `10.0.0-rc.2.25502.107` to `10.0.0`.
  ([#3403](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3403))

* Updated OpenTelemetry core component version(s) to `1.14.0`.
  ([#3403](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3403))

## 1.0.0-alpha.5

Released 2025-Oct-23

* Added a direct reference to `System.Text.Json` at `8.0.5` for the
  `netstandard2.0` target in response to
  [CVE-2024-43485](https://github.com/advisories/GHSA-8g4q-xg66-9fp4).
  ([#2202](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2202))

* Updated OpenTelemetry core component version(s) to `1.13.1`.
  ([#3218](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3218))

## 1.0.0-alpha.4

Released 2024-Oct-02

* Updated OpenTelemetry core component version(s) to `1.9.0`.
  ([#1888](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1888))

* Updated `InfluxDB.Client` to `4.18.0` to mitigate [CVE-2024-45302](https://github.com/advisories/GHSA-4rr6-2v9v-wcpc)
  and [CVE-2024-30105](https://github.com/advisories/GHSA-hh2w-p6rv-4g7w)
  in transitive dependencies.
  ([#2073](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2073))

* Drop support for .NET 6 as this target is no longer supported and add .NET 8 target.
  ([#2116](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2116))

## 1.0.0-alpha.3

Released 2023-Oct-13

* Updates to 1.6.0 of OpenTelemetry SDK.
  ([#1344](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1344))

* Support for a configurable export interval in OpenTelemetry.Exporter.InfluxDB.
  ([#1394](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1394))

## 1.0.0-alpha.2

Released 2023-Jun-20

* Support for Resource attributes in OpenTelemetry.Exporter.InfluxDB, allowing
  resource attributes to be passed as InfluxDB tags.
  ([#1241](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1241))

* Updates to 1.5.0 of OpenTelemetry SDK.
  ([#1220](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1220))

## 1.0.0-alpha.1

Released 2023-May-18

* This is the first release of `OpenTelemetry.Exporter.InfluxDB` package.

For more details, please refer to the [README](README.md).

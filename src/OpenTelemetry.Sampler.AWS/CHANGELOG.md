# Changelog - OpenTelemetry.Sampler.AWS

## Unreleased

## 0.1.0-alpha.21

Released 2026-Dec-18

* Raised the minimum `System.Text.Json` version to `10.0.16` to address
  [CVE-2026-128145](https://github.com/advisories/GHSA-jhxf-6qff-p2jg).
  ([#6220](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6220))

* Updated OpenTelemetry core component version(s) to `1.22.0`.
  ([#6228](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6228))

## 0.1.0-alpha.20

Released 2026-Dec-08

* Sampling rules with a `Host`, `HTTPMethod`, `ResourceARN`, `ServiceName`,
  `ServiceType`, `URLPath` or `Attributes` that exceed the limits of the
  X-Ray API are now ignored, and at most 100 sampling rules (those of the
  highest priority) are applied in addition to the `Default` rule.
  ([#6178](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6178))

* Improve the performance of matching sampling rule patterns that contain
  a wildcard followed by a literal suffix.
  ([#6178](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6178))

## 0.1.0-alpha.19

Released 2026-Nov-11

* **Breaking Change** Dropped support for `net8.0` and `net9.0`.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

* Add support for .NET 11.0.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

* Updated OpenTelemetry core component version(s) to `1.21.0`.
  ([#5969](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5969))

## 0.1.0-alpha.18

Released 2026-Nov-05

* Fixed the attributes of a sampling rule being matched incorrectly when a span
  has more than one tag with the same key.
  ([#5824](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5824))

* The sampling endpoint client no longer follows HTTP redirects or retains
  cookies. A redirect response is now treated as a failed poll, so deployments
  that rely on a redirect in front of the sampling endpoint must configure the
  final URL via `SetEndpoint`.
  ([#5856](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5856))

## 0.1.0-alpha.17

Released 2026-Oct-21

* Updated OpenTelemetry core component version(s) to `1.20.1`.
  ([#5651](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5651))

## 0.1.0-alpha.16

Released 2026-Oct-15

* Fixed a bug where a transient failure fetching sampling rules from the
  X-Ray daemon/collector (e.g. a network error or an unparsable response)
  would wipe out the previously cached rules instead of being ignored. This
  could cause the sampler to temporarily fall back to a low-fidelity default
  sampling strategy, discard any sampling targets already applied, and
  recreate rule appliers from scratch on the next successful poll.
  ([#5424](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5424))

* Fixed a bug where the remote sampler's target poller could busy-loop
  when a rule applier had never received a sampling target and the clock's
  "now" landed exactly on that applier's initial snapshot time.
  ([#5424](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5424))

* The globs of sampling rules (such as a `URLPath` of `/health*`) must now match
  the whole attribute value instead of matching wherever they occur in the value.
  ([#5455](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5455))

* Fixed the rule and target pollers stopping indefinitely after a response they
  could not apply. Invalid rules and targets are now skipped and logged, only the
  first of several rules with the same `RuleName` is used, the `Interval` of a target
  is limited to 5 minutes, and the next poll is scheduled even if a poll fails.
  ([#5455](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5455))

* Requests to the sampling endpoint now time out after 10 seconds.
  ([#5455](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5455))

* Updated OpenTelemetry core component version(s) to `1.20.0`.
  ([#5541](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5541))

## 0.1.0-alpha.15

Released 2026-Sep-21

* Updated OpenTelemetry core component version(s) to `1.19.1`.
  ([#5329](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5329))

## 0.1.0-alpha.14

Released 2026-Sep-18

* Updated OpenTelemetry core component version(s) to `1.19.0`.
  ([#5240](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5240))

## 0.1.0-alpha.13

Released 2026-Aug-21

* Applied a timeout to the wildcard rule matching regular expressions.
  ([#4858](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4858))

* Updated OpenTelemetry core component version(s) to `1.18.0`.
  ([#5022](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5022))

## 0.1.0-alpha.12

Released 2026-Jul-17

* Updated OpenTelemetry core component version(s) to `1.17.0`.
  ([#4773](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4773))

## 0.1.0-alpha.11

Released 2026-Jul-08

* Fixed a race condition where a concurrent rule poll could discard the sampling
  targets applied by a target poll (and vice versa), causing the sampler to
  briefly revert to stale sampling decisions.
  ([#4638](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4638))

* Assemblies are now digitally signed using cosign.
  ([#4637](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4637))

## 0.1.0-alpha.10

Released 2026-Jun-24

* Update `System.Text.Json` for `netstandard2.0` to `8.0.5`.
  ([#4154](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4154))

* Fix AWS X-Ray remote sampler rule matching to handle sampling rules with
  missing or null `Attributes`.
  ([#4316](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4316))

* Updated OpenTelemetry core component version(s) to `1.16.0`.
  ([#4487](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4487))

## 0.1.0-alpha.9

Released 2026-Apr-21

* Updated OpenTelemetry core component version(s) to `1.15.3`.
  ([#4166](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4166))

## 0.1.0-alpha.8

Released 2026-Apr-14

* Updated OpenTelemetry core component version(s) to `1.15.2`.
  ([#4080](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4080))

* Limit the max size read for response body getting the sampling rules to 1MB to
  resolve [GHSA-28xm-prxc-5866](https://github.com/advisories/GHSA-28xm-prxc-5866).
  ([#4100](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4100))

## 0.1.0-alpha.7

Released 2026-Jan-21

* Updated OpenTelemetry core component version(s) to `1.15.0`.
  ([#3721](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3721))

## 0.1.0-alpha.6

Released 2025-Nov-13

* Add support for .NET 10.0.
  ([#2822](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2822))

* Update .NET 10.0 NuGet package versions from `10.0.0-rc.2.25502.107` to `10.0.0`.
  ([#3403](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3403))

* Updated OpenTelemetry core component version(s) to `1.14.0`.
  ([#3403](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3403))

## 0.1.0-alpha.5

Released 2025-Oct-28

* Updated OpenTelemetry core component version(s) to `1.13.1`.
  ([#3218](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3218))

## 0.1.0-alpha.4

Released 2025-Mar-05

* Updated OpenTelemetry core component version(s) to `1.11.2`.
  ([#2582](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2582))

## 0.1.0-alpha.3

Released 2024-Dec-12

* Drop support for .NET 6 as this target is no longer supported and add .NET 8 target.
  ([#2172](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2172))

* Bumped the `System.Text.Json` reference to `6.0.10` for runtimes older than
  `net8.0` and added a direct reference for `System.Text.Json` at `8.0.5` on
  `net8.0` in response to
  [CVE-2024-43485](https://msrc.microsoft.com/update-guide/vulnerability/CVE-2024-43485).
  ([#2197](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2197))

* Removed the `System.Net.Http` package reference from all targets.
  ([#2197](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2197))

* Updated OpenTelemetry core component version(s) to `1.10.0`.
  ([#2317](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2317))

* `AWSXRayRemoteSamplerBuilder.Build()` now returns `ParentBasedSampler` which
  which is of type `Sampler` instead of `AWSXRayRemoteSampler`.
  ([#2188](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2188))

## 0.1.0-alpha.2

Released 2024-Sep-09

* Performance problem fix for calling event source when required.
  ([#2046](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2046))

## 0.1.0-alpha.1

Released 2024-Jun-20

Initial release of `OpenTelemetry.Sampler.AWS`.

* Feature - AWSXRayRemoteSampler - Add support for AWS X-Ray remote sampling
  ([#1091](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1091),
   [#1124](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1124))

* Make OpenTelemetry.Sampler.AWS native AoT compatible.
  ([#1541](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1541))

* Updated OpenTelemetry core component version(s) to `1.9.0`.
  ([#1888](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1888))

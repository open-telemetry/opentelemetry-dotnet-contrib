# Changelog

## Unreleased

* Fix Google Cloud Run service and job detection to prefer `instance.region`
  metadata (falling back to the zone-derived region) for `cloud.region` and
  `cloud.resource_id`, and populate `faas.instance.id` from `instance.id`
  metadata on Cloud Run jobs.
  ([#6253](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6253))

* Add detection for Google Cloud Run worker pools, Google Cloud Run instances,
  and Google Cloud Functions (1st gen) with `faas.*`, `cloud.region`, and
  `cloud.resource_id` resource attributes.
  ([#6372](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6372))

## 1.0.0-alpha.11

Released 2026-Dec-18

* Add the `cloud.resource_id` resource attribute when running on Google Cloud
  Run services and jobs.
  ([#6103](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6103))

* Raised the minimum `System.Text.Json` version to `10.0.16` to address
  [CVE-2026-128145](https://github.com/advisories/GHSA-jhxf-6qff-p2jg).
  ([#6220](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6220))

* Updated OpenTelemetry core component version(s) to `1.22.0`.
  ([#6228](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6228))

* Fix Google Kubernetes Engine (GKE) location detection to use
  `cluster-location` metadata instead of the full node zone path: regional
  clusters emit `cloud.region` only, and zonal clusters emit the short
  `cloud.availability_zone` and derived `cloud.region`.
  ([#6235](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6235))

* Fix the `faas.instance.id` resource attribute (named `faas.instance` before
  Semantic Conventions `1.46.0`) never being emitted when running on Google
  Cloud Run services. The instance ID is now read from the Cloud Run metadata.
  ([#6251](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6251))

* Updated Semantic Conventions version to `1.46.0`.
  ([#6251](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6251))

* Add the `cloud.resource_id` resource attribute when running on Google App
  Engine (the service version) and Google Compute Engine (the instance).
  ([#6251](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6251))

## 1.0.0-alpha.10

Released 2026-Nov-11

* Updated Semantic Conventions version to `1.45.0`.
  ([#5833](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5833))

* Add the `gcp.gce.instance.name` resource attribute when running on Google
  Compute Engine.
  ([#5838](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5838))

* **Breaking Change** Dropped support for `net8.0` and `net9.0`.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

* Add support for .NET 11.0.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

* Updated OpenTelemetry core component version(s) to `1.21.0`.
  ([#5969](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5969))

## 1.0.0-alpha.9

Released 2026-Oct-21

* Updated OpenTelemetry core component version(s) to `1.20.1`.
  ([#5651](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5651))

## 1.0.0-alpha.8

Released 2026-Oct-15

* Updated OpenTelemetry core component version(s) to `1.20.0`.
  ([#5541](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5541))

## 1.0.0-alpha.7

Released 2026-Sep-24

* The minimum supported version of `Google.Api.Gax` is now `4.14.0`.
  ([#5212](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5212))

* Fixed a `NullReferenceException` thrown by the resource detector, which
  caused provider construction to fail when running as a Google Cloud Run job
  with `Google.Api.Gax` 4.14.0 or later. Cloud Run jobs are now detected
  (`cloud.platform` is `gcp_cloud_run`) with the `faas.name`,
  `gcp.cloud_run.job.execution` and `gcp.cloud_run.job.task_index` attributes.
  ([#5212](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5212))

* The detector now catches and logs an exception and returns an empty resource.
  ([#5212](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5212))

## 1.0.0-alpha.6

Released 2026-Sep-21

* Updated OpenTelemetry core component version(s) to `1.19.1`.
  ([#5329](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5329))

## 1.0.0-alpha.5

Released 2026-Sep-18

* Add `host.type` and `host.image.name` attributes to the Google Compute Engine
  resource detector.
  ([#5194](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5194))

* Updated semantic conventions to
  [v1.44.0](https://github.com/open-telemetry/semantic-conventions/blob/v1.44.0/docs/resource/host.md).
  ([#5194](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5194))

* Updated OpenTelemetry core component version(s) to `1.19.0`.
  ([#5240](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5240))

## 1.0.0-alpha.4

Released 2026-Aug-21

* Updated OpenTelemetry core component version(s) to `1.18.0`.
  ([#5022](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5022))

## 1.0.0-alpha.3

Released 2026-Jul-22

* Updated OpenTelemetry core component version(s) to `1.17.0`.
  ([#4773](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4773))

* Add schema URL to resource detector.
  ([#4775](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4775))

* Fix `cloud.zone` being emitted instead of `cloud.availability_zone`.
  ([#4775](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4775))

## 1.0.0-alpha.2

Released 2026-Jul-09

* Update `System.Text.Json` for `netstandard2.0` to `8.0.5`.
  ([#4154](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4154))

* Updated OpenTelemetry core component version(s) to `1.16.0`.
  ([#4487](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4487))

* Assemblies are now digitally signed using cosign.
  ([#4637](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4637))

## 1.0.0-alpha.1

Released 2026-Apr-21

* Add Google Cloud Platform resource detector for GKE, GAE, GCR, and GCE. Detector
  is accessible via `AddGcpDetector` extension method on `ResourceBuilder`.
  ([#1691](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1691))

* Drop support for .NET 6 as this target is no longer supported and add .NET 8 target.
  ([#2167](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2167))

* Added direct reference to `System.Text.Json` for the `net8.0` target with
  minimum version of `8.0.5` in response to
  [CVE-2024-43485](https://msrc.microsoft.com/update-guide/vulnerability/CVE-2024-43485).
  ([#2198](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2198))

* Add support for FaaS resource attributes for Google Cloud Run.
  ([#2789](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2789))

* Add support for .NET 10.0.
  ([#2822](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2822))

* Update .NET 10.0 NuGet package versions from `10.0.0-rc.2.25502.107` to `10.0.0`.
  ([#3403](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3403))

* Updated OpenTelemetry core component version(s) to `1.15.3`.
  ([#4166](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4166))

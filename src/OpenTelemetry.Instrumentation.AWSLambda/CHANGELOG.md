# Changelog - OpenTelemetry.Instrumentation.AWSLambda

## Unreleased

## 1.22.0

Released 2026-Dec-18

* **Breaking Change** Exception messages are no longer exported as the span
  status description, and `exception` events are no longer recorded by default,
  as they can contain data from the function input. Set the new
  `AWSLambdaInstrumentationOptions.RecordException` option to `true` to record
  `exception` events. The exception type is now recorded in the `error.type`
  attribute.
  ([#5877](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5877))

* Fixed baggage from one invocation being visible to other invocations that
  the execution environment processes at the same time (Lambda Managed
  Instances), and to later invocations. Baggage remains isolated while stopping
  the span and flushing traces.
  ([#6183](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6183))

* Baggage from the last record of an `SQSEvent` batch is no longer applied to
  the whole invocation when `SetParentFromBatch` is enabled and the records of
  the batch carry different baggage. Baggage from an `SNSEvent` is only applied
  when it holds a single record.
  ([#6182](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6182))

* Raised the minimum `System.Text.Json` version to `10.0.16` to address
  [CVE-2026-128145](https://github.com/advisories/GHSA-jhxf-6qff-p2jg).
  ([#6220](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6220))

* Add the `aws.log.group.names` resource attribute, populated from the
  `AWS_LAMBDA_LOG_GROUP_NAME` environment variable.
  ([#6088](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6088))

* **Breaking Change**: Update latest AWS Semantic Conventions to 1.46.0
  (`SemanticConventionVersion.V1_46_0`). Spans now use
  `faas.invocation.cold_start` instead of `faas.coldstart`, and both spans and
  the resource now use `faas.instance.id` instead of `faas.instance`.
  ([#6250](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6250))

## 1.21.0

Released 2026-Nov-11

* **Breaking Change**: Update latest AWS Semantic Conventions to 1.45.0
  (`SemanticConventionVersion.V1_45_0`). Spans now use `faas.invocation.id`
  instead of `faas.invocation_id`.
  ([#5832](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5832))

* **Breaking Change** Dropped support for `net8.0` and `net9.0`.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

* Add support for .NET 11.0.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

## 1.20.3

Released 2026-Nov-03

## 1.20.2

Released 2026-Oct-28

* Fix `server.address` and `server.port` not being recorded correctly for HTTP
  requests with an IPv6 address in the `Host` header (e.g. `[::1]:8080`).
  ([#5788](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5788))

## 1.20.1

Released 2026-Oct-20

## 1.20.0

Released 2026-Oct-15

* Fixed multiple invocations that start concurrently in a new execution
  environment being recorded as `faas.coldstart` as `true`.
  ([#5433](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5433))

* Fix baggage extracted from the incoming event not being applied to
  `Baggage.Current`.
  ([#5479](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5479))

## 1.19.1

Released 2026-Sep-21

## 1.19.0

Released 2026-Sep-18

* The `faas.trigger` span attribute is now set to `pubsub` for functions
  triggered by SQS or SNS events, instead of `other`.
  ([#5146](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5146))

* Added `AWSLambdaInstrumentationOptions.EnrichWithInput`, an action invoked with
  the invocation `Activity`, the function input and the `ILambdaContext`. This
  allows a function to describe a trigger the instrumentation does not classify
  itself, such as setting `faas.trigger` and the `faas.document.*` attributes for
  an Amazon S3 or Amazon DynamoDB event.
  ([#5180](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5180))

## 1.18.0

Released 2026-Aug-21

* Query string values in the `url.query` and `http.target` span attributes are
  now redacted by default for HTTP triggered functions, consistent with the other
  OpenTelemetry HTTP instrumentations. Redaction can be disabled by setting the
  `OTEL_DOTNET_EXPERIMENTAL_AWS_LAMBDA_DISABLE_URL_QUERY_REDACTION` environment
  variable to `true`.
  ([#4859](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4859))

## 1.17.0

Released 2026-Jul-22

* Assemblies are now digitally signed using cosign.
  ([#4637](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4637))

* Add schema URL to resource detector.
  ([#4775](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4775))

## 1.16.0

Released 2026-Jun-18

* Update `System.Text.Json` for `netstandard2.0` to `8.0.5`.
  ([#4154](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4154))

* Add instrumentation scope version and schema URL to traces.
  ([#4063](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4063))

## 1.15.1

Released 2026-Apr-21

* Fix `faas.max_memory` overflow for Lambda memory settings at or above 2048 MB.
  ([#4125](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4125))

## 1.15.0

Released 2026-Jan-21

## 1.14.2

Released 2026-Jan-14

## 1.14.1

Released 2025-Dec-19

* Fix issue when using ADOT auto-instrumentation which includes a version of
  OpenTelemetry.Instrumentation.AWSLambda in the Lambda layer. In this scenario
  nothing is forcing the NuGet resolution to include the updated version of
  Amazon.Lambda.Core that has the [reworked logic](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3410)
  for determining the trace id.
  ([#3629](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3629))

## 1.14.0

Released 2025-Nov-13

* Add support for .NET 10.0.
  ([#2822](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2822))

* Update Amazon.Lambda.Core dependency from 2.2.0 to 2.8.0 which reworks the internal
  logic for determining the trace id created by AWS Lambda.
  ([#3410](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3410))

* Update .NET 10.0 NuGet package versions from `10.0.0-rc.2.25502.107` to `10.0.0`.
  ([#3403](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3403))

* Updated OpenTelemetry core component version(s) to `1.14.0`.
  ([#3403](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3403))

## 1.13.0

Released 2025-Oct-29

## 1.12.1

Released 2025-Sep-03

* Add `faas.instance` and `faas.max_memory` resource/span attributes.
  ([#2928](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2928))

## 1.12.0

Released 2025-May-06

## 1.11.3

Released 2025-May-01

## 1.11.2

Released 2025-Mar-18

* Set initial capacity for AWS Semantic Convention Attribute Builder.
  ([#2653](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2653))

## 1.11.1

Released 2025-Mar-05

## 1.11.0

Released 2025-Jan-29

## 1.10.0-rc.2

Released 2025-Jan-15

* Trace instrumentation will not fail with an exception
  if empty `LambdaContext` instance is passed.
  ([#2457](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2457))

## 1.10.0-rc.1

Released 2025-Jan-06

* BREAKING: Change default Semantic Convention to 1.28
* BREAKING: Remove option to use Legacy semantic conventions (the old default)

## 1.10.0-beta.3

Released 2024-Dec-20

* Introduce `AWSClientInstrumentationOptions.SemanticConventionVersion` which
  provides a mechanism for developers to opt-in to newer versions of the
  of the Open Telemetry Semantic Conventions.
  ([#2367](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2367))

## 1.10.0-beta.2

Released 2024-Dec-12

* Trace instrumentation will now call the [Activity.SetStatus](https://learn.microsoft.com/dotnet/api/system.diagnostics.activity.setstatus)
  API instead of the deprecated OpenTelemetry API package extension when setting
  span status. For details see: [Setting Status](https://github.com/open-telemetry/opentelemetry-dotnet/blob/main/src/OpenTelemetry.Api/README.md#setting-status).
  ([#2358](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2358))

## 1.10.0-beta.1

Released 2024-Nov-23

* Add detection of Lambda cold start and set `faas.coldstart` Activity tag.
  ([#2037](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2037))
* Add HTTP server span attributes for Application Loadbalancer triggers
  ([#2033](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2033))
* Drop support for .NET 6 as this target is no longer supported
  and add .NET 8/.NET Standard 2.0 targets.
  ([#2140](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2140))
* Add a direct reference to `System.Text.Json` at `6.0.10` for the
  `netstandard2.0` target and at `8.0.5` for the `net8.0` target.
  ([#2203](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2203))

## 1.3.0-beta.1

Released 2024-Jan-26

* BREAKING: `ILambdaContext context` argument of all tracing methods of
  `OpenTelemetry.Instrumentation.AWSLambda.AWSLambdaWrapper` was annotated as non-nullable.
* Enabled null state analysis for `OpenTelemetry.Instrumentation.AWSLambda`.
  The interface will now contain attributes for null-state static analysis.
  If null state analysis is enabled in your depending project, you may encounter
  new warnings.
  ([#1295](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1295))
* BREAKING: Target `net6.0` instead of `netstandard2.0`
  ([#1545](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1545))
* Add support for native AoT.
  `Amazon.Lambda.*` NuGet package dependencies have been upgraded, see package
  dependencies for details.
  ([#1544](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1544))

## 1.2.0-beta.1

Released 2023-Aug-07

* BREAKING: `AddAWSLambdaConfigurations` no longer removes all existing
  resource attributes
* BREAKING: Change dependency from `OpenTelemetry.Contrib.Extensions.AWSXRay`
  to `OpenTelemetry.Extensions.AWS`
  ([#1289](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1289)).
  This now requires at least OpenTelemetry 1.5.1.
* Add explicit dependency on Newtonsoft.Json, upgrading the minimum version.

  This resolves a warning that some dependency analyzers may produce where this
  package would transitively depend on a vulnerable version of Newtonsoft.Json
  through [Amazon.Lambda.APIGatewayEvents][].

  This also avoids a potential issue where the instrumentation would try to call
  a Newtonsoft.Json function when no other package nor the app itself depends on
  Newtonsoft.Json, since the transitive dependency would be ignored unless using
  application were compiled against a TargetFramework older than Core 3.1.

[Amazon.Lambda.APIGatewayEvents]: https://www.nuget.org/packages/Amazon.Lambda.APIGatewayEvents/2.4.1#dependencies-body-tab

## 1.1.0-beta.3

Released 2023-Jun-13

* Add HTTP server span attributes for API Gateway triggers
  ([#626](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/626))
* Removes `AddAWSLambdaConfigurations` method with default configure parameter.
  ([#943](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/943))
* BREAKING (behavior): `AddAWSLambdaConfigurations` no longer calls `AddService`
  ([#1080](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1080))
* Added tracing of AWS Lambda handlers receiving SQS and SNS messages.
  ([#1051](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1051))

## 1.1.0-beta.2

Released 2022-Sep-14

Release PR: [#590](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/590)
& [#639](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/639).

This is the first release with the new package name `OpenTelemetry.Instrumentation.AWSLambda`.

* BREAKING (API, behavior): Rename package to `OpenTelemetry.Instrumentation.AWSLambda`
  (remove `.Contrib`) ([#593](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/593)).
  This also affects the `ActivitySource` name (superseding [#534](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/534)).
* Pre-release version numbering scheme changed from `.betaN` to `beta.N` ([#639](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/639))
* BREAKING (API): Move public class `AWSLambdaWrapper` out of `Implementation` subnamespace
  ([#593](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/593))
* BREAKING (API): Rename overloads of `AWSLambdaWrapper.Trace` that take an async
  handler to `TraceAsync`, to emphasize that they (usually) need to be awaited.
  ([#608](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/608))
* Rewrite of parent context handling and related changes
  ([#408](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/408)):
  * BREAKING (API): Remove `AWSLambdaWrapper.Trace`/`TraceAsync` overloads
    without `ILambdaContext` parameter.
  * BREAKING (behavior): Add automatic parent extraction from HTTP triggers
    (API Gateway Proxy events), using the configured global textmap propagator.
  * BREAKING (behavior): An activity is now also created if no parent context
    could be extracted (previously this package would only create activities if
    a valid parent span context could be extracted with X-Ray).
  * Add optional parent context (`ActivityContext`) to `AWSLambdaWrapper.Trace`/`TraceAsync`.
  * Add `AWSLambdaInstrumentationOptions.DisableAwsXRayContextExtraction`
    initialization option.
* Add version to `ActivitySource` ([#593](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/593))

## 1.1.0-beta1

Released 2021-May-26

This is the first release for the `OpenTelemetry.Contrib.Instrumentation.AWSLambda`
project. The project targets v1.1.0-beta1 of the [OpenTelemetry
SDK](https://www.nuget.org/packages/OpenTelemetry/).

The AWSLambda library includes extension and tracing APIs to configure resource
detector and generate incoming AWS Lambda OTel span. For more details, please
refer to the [README](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/blob/Instrumentation.AWSLambda-1.1.0-beta1/src/OpenTelemetry.Contrib.Instrumentation.AWSLambda/README.md)

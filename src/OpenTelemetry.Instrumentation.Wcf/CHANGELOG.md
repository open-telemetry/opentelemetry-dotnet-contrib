# Changelog

## Unreleased

* Fixed an issue where WCF propagation injection failure could interrupt
  requests. Failed injection now rolls back partially injected headers while
  preserving application headers and restores the HTTP request.
  ([#6349](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6349))

## 1.22.0-beta.1

Released 2026-Dec-18

* Extracted shared client and server span attribute generation and reused RPC
  method metadata.
  ([#6172](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6172))

* Updated OpenTelemetry core component version(s) to `1.22.0`.
  ([#6228](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6228))

* Isolated outgoing WCF request completion and callbacks from unrelated
  activity and baggage contexts.
  ([#6232](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6232))

## 1.21.0-beta.2

Released 2026-Dec-02

* Isolated WCF server activities and baggage to their request execution contexts.
  ([#6142](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6142))

## 1.21.0-beta.1

Released 2026-Nov-11

* **Breaking Change** Dropped support for `net8.0` and `net9.0`.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

* Add support for .NET 11.0.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

* Updated OpenTelemetry core component version(s) to `1.21.0`.
  ([#5969](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5969))

## 1.20.1-beta.2

Released 2026-Nov-04

* Fixed an issue where a late reply or the telemetry timeout for a failed
  outgoing duplex request could stop the client activity a second time and
  record reply data on it.
  ([#5791](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5791))

* Fixed an `ArgumentOutOfRangeException` from the telemetry timeout timer,
  which could terminate the process, for outgoing duplex requests with a send
  timeout longer than about 49 days, such as `TimeSpan.MaxValue`.
  ([#5841](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5841))

* Fixed exceptions thrown while completing timed out outgoing duplex requests
  escaping the timeout timer's thread, where they could terminate the process.
  They are now reported through the `OpenTelemetry-Instrumentation-Wcf` event
  source.
  ([#5841](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5841))

* Fixed outgoing duplex requests that never received a reply, and their
  activities, being tracked indefinitely when their channel was closed,
  aborted or faulted. They are now completed when the channel goes away.
  ([#5841](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5841))

* Fixed an issue where outgoing requests that share an
  `HttpRequestMessageProperty` instance leaked `traceparent`, `tracestate` and
  `baggage` HTTP headers from one call to later calls.
  ([#5860](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5860))

## 1.20.1-beta.1

Released 2026-Oct-21

* Updated OpenTelemetry core component version(s) to `1.20.1`.
  ([#5651](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5651))

* Fixed server spans for incoming requests without trace context so that they
  start a new trace instead of using `Activity.Current` as their parent.
  ([#5646](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5646))

## 1.20.0-beta.1

Released 2026-Oct-15

* Fixed an issue where synchronous exceptions from async WCF client requests
  could leave activities running and downstream instrumentation suppressed.
  ([#5402](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5402))

* Fixed outgoing one-way duplex calls being reported as timed-out errors
  instead of completing telemetry when the send succeeds.
  ([#5505](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5505))

* Prevented multiple server message inspectors from being added to the
  same WCF endpoint.
  ([#5506](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5506))

* Updated OpenTelemetry core component version(s) to `1.20.0`.
  ([#5541](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5541))

## 1.19.1-beta.1

Released 2026-Sep-21

* Fixed `AddWcfInstrumentation` so it no longer throws `NotSupportedException`
  when called again after any previously created `TracerProvider` has been
  disposed of.
  ([#5109](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5109))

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

## 1.17.0-beta.1

Released 2026-Jul-17

* Assemblies are now digitally signed using cosign.
  ([#4637](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4637))

* Updated OpenTelemetry core component version(s) to `1.17.0`.
  ([#4773](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4773))

## 1.16.0-beta.1

Released 2026-Jun-24

* Fixed an issue where server-side exception recording could bypass
  `IncomingRequestFilter` for filtered faulting requests.
  ([#4306](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4306))

* Fixed `ArgumentNullException` thrown by `TelemetryEndpointBehavior` when an endpoint
  operation has a `null` Action (e.g., when WCF service help pages are enabled).
  ([#4026](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4026))

* Fixed an issue where non-session WCF client channels could be wrapped in
  instrumented channel types that incorrectly advertised session support.
  ([#4368](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4368))

* Fixed an issue where async WCF client operations could throw when
  `ExecutionContext` flow was suppressed.
  ([#4378](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4378))

* Updated OpenTelemetry core component version(s) to `1.16.0`.
  ([#4487](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4487))

* Add support for version [1.42.0](https://github.com/open-telemetry/semantic-conventions/blob/v1.42.0/docs/rpc/README.md)
  of the Semantic Conventions for RPC when the `OTEL_SEMCONV_STABILITY_OPT_IN`
  environment variable is set to `rpc` or `rpc/dup`.
  ([#4377](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4377))

* Add instrumentation scope version and schema URL to metrics and traces.
  ([#4377](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4377))

## 1.15.1-beta.2

Released 2026-Apr-22

* Revert `System.Security.Cryptography.Xml` dependency version update for
  .NET 8, 9, and 10 to `4.7.1` released in 1.15.1-beta.1 introduced in [#4103](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4103).
  ([#4266](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4266))

## 1.15.1-beta.1

Released 2026-Apr-21

* Update `System.Security.Cryptography.Xml` dependency versions for .NET 8, 9 and
  10 to pick up fixes for [GHSA-w3x6-4m5h-cxqf](https://github.com/dotnet/runtime/security/advisories/GHSA-w3x6-4m5h-cxqf)
  and [GHSA-37gx-xxp4-5rgx](https://github.com/dotnet/runtime/security/advisories/GHSA-37gx-xxp4-5rgx).
  ([#4103](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4103))

* Fixed an issue where instrumented WCF channel `Begin*` methods threw an
  `ArgumentNullException` when `AsyncCallback` was `null`.
  ([#4164](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4164))

* Updated OpenTelemetry core component version(s) to `1.15.3`.
  ([#4166](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4166))

## 1.15.0-beta.1

Released 2026-Jan-21

* Updated OpenTelemetry core component version(s) to `1.15.0`.
  ([#3721](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3721))

## 1.14.0-beta.1

Released 2025-Nov-13

* Add support for .NET 10.0.
  ([#2822](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2822))

* Update .NET 10.0 NuGet package versions from `10.0.0-rc.2.25502.107` to `10.0.0`.
  ([#3403](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3403))

* Updated OpenTelemetry core component version(s) to `1.14.0`.
  ([#3403](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3403))

## 1.13.0-beta.2

Released 2025-Oct-20

* Fixes possible infinite recursion when WCF is hosted in ASP.NET.
  ([#3248](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3248))

## 1.13.0-beta.1

Released 2025-Oct-15

* Added server instrumentation support for `RecordException` option.
  ([#2880](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2880))

* **Breaking changes** Adjust to breaking changes from
  `OpenTelemetry.Instrumentation.AspNet` version `1.13.0-beta.1`.
  Fixing span hierarchy when hosted in ASP.NET.
  ([#3151](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3151))

* Updated OpenTelemetry core component version(s) to `1.13.1`.
  ([#3218](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3218))

## 1.12.0-beta.1

Released 2025-May-06

* Updated OpenTelemetry core component version(s) to `1.12.0`.
  ([#2725](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2725))

* Preservers `IsReadOnly` state of instrumented HTTP Headers.
  ([#2716](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2716))

## 1.11.0-beta.2

Released 2025-Mar-05

* Updated OpenTelemetry core component version(s) to `1.11.2`.
  ([#2582](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2582))

## 1.11.0-beta.1

Released 2025-Jan-27

* Updated OpenTelemetry core component version(s) to `1.11.1`.
  ([#2477](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2477))

## 1.10.0-beta.1

Released 2024-Dec-09

* Drop support for .NET 6 as this target is no longer supported and add .NET 8 target.
  ([#2263](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2263))

* Updated OpenTelemetry core component version(s) to `1.10.0`.
  ([#2317](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2317))

* Added a `RecordException` property to specify if exceptions should be
  recorded (defaults to `false`). This is only supported by client instrumentation.
  ([#2271](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2271))

* Trace instrumentation will now call the [Activity.SetStatus](https://learn.microsoft.com/dotnet/api/system.diagnostics.activity.setstatus)
  API instead of the deprecated OpenTelemetry API package extension when setting
  span status. For details see: [Setting Status](https://github.com/open-telemetry/opentelemetry-dotnet/blob/main/src/OpenTelemetry.Api/README.md#setting-status).
  ([#2358](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2358))

## 1.0.0-rc.18

Released 2024-Oct-28

* Add target for `net6.0` to ensure that non-vulnerable transient
  dependencies are referenced by default for .NET6+.
  ([#2243](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2243))

## 1.0.0-rc.17

Released 2024-Jun-18

* Updated OpenTelemetry core component version(s) to `1.9.0`.
  ([#1888](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1888))

## 1.0.0-rc.16

Released 2024-Apr-05

* `ActivitySource.Version` is set to NuGet package version.
  ([#1624](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1624))

* Update OpenTelemetry SDK version to `1.8.0`.
  ([#1635](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1635))

## 1.0.0-rc.15

Released 2024-Feb-07

* Fixed [GHSA-vh55-786g-wjwj](https://github.com/advisories/GHSA-vh55-786g-wjwj)
  by bumping the
  [System.Security.Cryptography.Xml](https://www.nuget.org/packages/System.Security.Cryptography.Xml)
  package version to `4.7.1` (dependency chain:
  `OpenTelemetry.Instrumentation.Wcf` -> `System.ServiceModel.Primitives` ->
  `System.Private.ServiceModel` -> `System.Security.Cryptography.Xml`).
  ([#1566](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1566))

## 1.0.0-rc.14

Released 2024-Jan-03

* Update OpenTelemetry SDK version to `1.7.0`.
  ([#1486](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1486))

## 1.0.0-rc.13

Released 2023-Oct-30

* Update OpenTelemetry SDK version to `1.6.0`.
  ([#1344](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1344))

* Fixed span hierarchy when hosted in ASP.NET
  ([#1342](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1342))

* **Breaking Change** `TelemetryClientMessageInspector` and `TelemetryDispatchMessageInspector`
  changed from public to internal
  ([#1376](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1376))

* Added support for `IRequestSessionChannel` and `IDuplexChannel` channel shapes
  ([#1374](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1374))

## 1.0.0-rc.12

Released 2023-Aug-30

* Added support for non-SOAP requests.
  ([#1251](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1251))

## 1.0.0-rc.11

Released 2023-Aug-14

* Update OpenTelemetry SDK version to `1.5.1`.
  ([#1255](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1255))

* Client instrumentation implementation moved to lower-level `BindingElement`.
  ([#1247](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1247))

## 1.0.0-rc.10

Released 2023-Jun-09

* Update OpenTelemetry SDK version to `1.5.0`.
  ([#1220](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1220))

## 1.0.0-rc.9

Released 2023-Feb-27

* Update OpenTelemetry SDK version to `1.4.0`.
  ([#1038](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1038))

* Removes `AddWcfInstrumentation` method with default configure parameter.
  ([#928](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/928))

## 1.0.0-rc.8

Released 2022-Dec-28

* Update OpenTelemetry SDK version to `1.3.1`.
  ([#631](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/631))

* Change value `rpc.system` from `wcf` to `dotnet_wcf`.
  ([#837](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/837))

## 1.0.0-rc.7

Released 2022-Aug-23

* Updated OpenTelemetry SDK package version to 1.3.0
  ([#569](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/569))

* Changed activity source name from `OpenTelemetry.WCF`
  to `OpenTelemetry.Instrumentation.Wcf`
  ([#570](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/570))

## 1.0.0-rc.6

Released 2022-Mar-17

* Going forward the NuGet package will be
  [`OpenTelemetry.Instrumentation.Wcf`](https://www.nuget.org/packages/OpenTelemetry.Instrumentation.Wcf).
  Older versions will remain at
  [`OpenTelemetry.Contrib.Instrumentation.Wcf`](https://www.nuget.org/packages/OpenTelemetry.Contrib.Instrumentation.Wcf)
  [(#247)](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/247)

  Migration:

  * In config files update fully qualified references to not use "Contrib" (eg
    `type="OpenTelemetry.Contrib.Instrumentation.Wcf.TelemetryEndpointBehaviorExtensionElement,
    OpenTelemetry.Contrib.Instrumentation.Wcf"` ->
    `type="OpenTelemetry.Instrumentation.Wcf.TelemetryEndpointBehaviorExtensionElement,
    OpenTelemetry.Instrumentation.Wcf"`)

  * In code update namespaces (eg `using
    OpenTelemetry.Contrib.Instrumentation.Wcf` -> `using
    OpenTelemetry.Instrumentation.Wcf`)

* The minimum supported .NET Framework version is now .NET Framework 4.6.2.
  Previous versions will be going out of support in [April
  2022](https://docs.microsoft.com/en-us/lifecycle/products/microsoft-net-framework)
  [(#247)](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/247)

* Fixed a `NullReferenceException` in
  `TelemetryDispatchMessageInspector.BeforeSendReply` when operation is OneWay
  ([#237](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/237))

## 1.0.0-rc5

Released 2022-Feb-05

* Fixed an `ArgumentNullException` setting `Activity`.`DisplayName` when
  processing service requests with empty actions
  ([#170](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/170))

## 1.0.0-rc4

Released 2021-Oct-22

* Removed `Propagator` property on `WcfInstrumentationOptions`
  ([#163](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/163))

## 1.0.0-rc3

Released 2021-Sep-13

* Added `TelemetryServiceBehavior`. **Breaking change** (config update
  required): Renamed `TelemetryBehaviourExtensionElement` ->
  `TelemetryEndpointBehaviorExtensionElement`
  ([#152](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/152))

* Added `TelemetryContractBehaviorAttribute` which can be used for programmatic
  configuration of WCF services & clients
  ([#153](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/153))

## 1.0.0-rc2

Released 2021-Jun-16

* Updated OpenTelemetry SDK package version to 1.1.0-beta1
  ([#100](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/100))

* Added enricher for WCF activity
  ([#126](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/126))

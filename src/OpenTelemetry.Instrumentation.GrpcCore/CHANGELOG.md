# Changelog

## Unreleased

* Fixed async client calls leaving their span as the current `Activity` when the
  caller's current `Activity` has stopped. Preserve the caller's activity during
  disposal and finish RPC spans if setup or telemetry recording fails.
  ([#TODO](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/TODO))

## 1.0.0-beta.21

Released 2026-Dec-18

* **Breaking Change**: Update to version
  [1.45.0](https://github.com/open-telemetry/semantic-conventions/blob/v1.45.0/docs/rpc/grpc.md)
  of the Semantic Conventions for gRPC. The `rpc.response.status_code`
  attribute is renamed to `rpc.status_code`.
  ([#6071](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6071))

* Fixed `rpc.system.name`, `rpc.method`, `server.address` and `server.port`
  missing from the sampling decision. The interceptors now set them when they
  create the span.
  ([#6102](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6102))

* Fixed `server.port` missing when the host has the port 80.
  ([#6102](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6102))

* Fixed `server.address` having square brackets for an IPv6 address. For
  example, `[2001:db8::1]` is now `2001:db8::1`.
  ([#6102](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6102))

* Added `ClientTracingInterceptorOptions.ChannelTarget`. When a call has no
  host, client spans get `server.address` and `server.port` from it.
  ([#6102](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6102))

* Fixed `message.type` on the message events of server spans. Requests are now
  `RECEIVED` and responses are now `SENT`.
  ([#6102](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6102))

* **Breaking Change**: Message events no longer have `message.compressed_size`.
  ([#6102](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6102))

* Fixed `rpc.method` and the span name for a call with no method, or with a
  method path that is not in the `/service/method` form. They are now `_OTHER`
  and `grpc`, and `rpc.method_original` has the method name.
  ([#6109](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6109))

* Fixed disposing a client call changing the current `Activity` of the
  operation that disposes it.
  ([#6179](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6179))

* Updated OpenTelemetry core component version(s) to `1.22.0`.
  ([#6228](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6228))

* Isolated baggage set by a server handler even when the request contains no
  baggage.

* Fixed ambient tracing context and baggage hiding the remote context sent with
  a server request.

* Preserved outbound trace context and baggage when an active parent exists and
  the OpenTelemetry SDK drops the client span.

* Recorded the status assigned by server handlers that return normally.

* Disposed started async client calls when wrapping the call or restoring the
  caller's activity throws before the call can be returned.

* Isolated new server RPCs from startup activity and baggage when the request
  has no valid incoming trace context.

* Fixed gRPC context propagation across repeated metadata fields and reused
  client headers.

* Fixed client spans reporting a premature status when an asynchronous call
  is disposed or a streaming write fails before the final status is available.

* Forwarded cancellable writes through client and server stream proxies on
  runtimes that support the gRPC cancellation-token overload.

* Kept message recording from failing an RPC when a protobuf message cannot
  report its size.

* Preserved the canceled task state of client responses while recording the
  terminal gRPC status.

* Isolated incoming request baggage across awaits when using the SDK's
  ThreadLocal runtime context carrier.

* Preserved RPC outcomes when an activity completion observer throws.

* Propagated trace context and baggage without a GrpcCore activity listener.

## 1.0.0-beta.20

Released 2026-Nov-11

* **Breaking Change** Dropped support for `net8.0` and `net9.0`.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

* Add support for .NET 11.0.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

* Updated OpenTelemetry core component version(s) to `1.21.0`.
  ([#5969](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5969))

## 1.0.0-beta.19

Released 2026-Nov-05

* Fixed unbounded memory growth on streaming calls when `RecordMessageEvents`
  is enabled. At most 128 message events are now recorded per call.
  ([#5879](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5879))

* Fixed `ServerTracingInterceptor` applying the baggage received with one RPC
  to other RPCs.
  ([#5874](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5874))

## 1.0.0-beta.18

Released 2026-Oct-21

* Updated OpenTelemetry core component version(s) to `1.20.1`.
  ([#5651](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5651))

## 1.0.0-beta.17

Released 2026-Oct-15

* Fixed failed calls exporting the exception message as the span status
  description. The message is now only recorded when `RecordException` is enabled.
  ([#5448](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5448))

* Updated OpenTelemetry core component version(s) to `1.20.0`.
  ([#5541](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5541))

## 1.0.0-beta.16

Released 2026-Sep-18

* Updated OpenTelemetry core component version(s) to `1.19.0`.
  ([#5240](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5240))

## 1.0.0-beta.15

Released 2026-Aug-21

* Updated OpenTelemetry core component version(s) to `1.18.0`.
  ([#5022](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5022))

## 1.0.0-beta.14

Released 2026-Jul-17

* Updated OpenTelemetry core component version(s) to `1.17.0`.
  ([#4773](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4773))

## 1.0.0-beta.13

Released 2026-Jul-13

* Assemblies are now digitally signed using cosign.
  ([#4637](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4637))

## 1.0.0-beta.12

Released 2026-Jun-24

* **BREAKING**: Update to version 1.42.0 of the Semantic Conventions.
  ([#4338](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4338),
  [#4508](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4508))

* Add instrumentation scope version and schema URL to traces.
  ([#4338](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4338))

* Updated OpenTelemetry core component version(s) to `1.16.0`.
  ([#4487](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4487))

## 1.0.0-beta.11

Released 2026-Apr-21

* Fixed `RecordMessageEvents` to skip message-event emission for custom-marshalled
  payloads that do not implement `Google.Protobuf.IMessage`.
  ([#4141](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4141))

* Updated OpenTelemetry core component version(s) to `1.15.3`.
  ([#4166](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4166))

## 1.0.0-beta.10

Released 2026-Feb-16

* Update minimum supported version of `Google.Protobuf` to `3.33.2`
  for native AoT compatibility.
  ([#3845](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3845))

## 1.0.0-beta.9

Released 2026-Jan-21

* Updated OpenTelemetry core component version(s) to `1.15.0`.
  ([#3721](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3721))

## 1.0.0-beta.8

Released 2025-Nov-13

* Updated OpenTelemetry core component version(s) to `1.14.0`.
  ([#3403](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3403))

## 1.0.0-beta.7

Released 2025-Oct-23

* Updated minimal supported version of `Grpc.Core.Api` to `2.46.6`.
  ([#1936](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1936),
   [#1940](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1940))

* Updated OpenTelemetry core component version(s) to `1.13.1`.
  ([#3218](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3218))

## 1.0.0-beta.6

Released 2024-May-21

* Make the context propagation extraction case insensitive.
  ([#483](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/483))

* Update minimal supported  version of `Google.Protobuf` to `3.15.0`.
  ([#1456](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1456))

* `ActivitySource.Version` is set to NuGet package version.
  ([#1624](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1624))

* Update `OpenTelemetry.Api` to `1.8.1`.
  ([#1668](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1668))

* `RecordException` option for both client and server interceptors.
  ([#1648](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1648))

* Use `Activity.Status` and `Activity.StatusDescription`
  instead of `otel.status_code` and `otel.status_description` tags.
  ([#1799](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1799))

## 1.0.0-beta.5

Released 2022-Mar-25

* Switched Grpc.Core package dependency to Grpc.Core.Api in the same range.
  No functional change, just less exposure to unnecessary packages.

## 1.0.0-beta.4

Released 2022-Mar-18

* Going forward the NuGet package will be
  [`OpenTelemetry.Instrumentation.GrpcCore`](https://www.nuget.org/packages/OpenTelemetry.Instrumentation.GrpcCore).
  Older versions will remain at
  [`OpenTelemetry.Contrib.Instrumentation.GrpcCore`](https://www.nuget.org/packages/OpenTelemetry.Contrib.Instrumentation.GrpcCore)
  [(#255)](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/255)

  Migration:

  * In code update namespaces (eg `using
    OpenTelemetry.Contrib.Instrumentation.GrpcCore` -> `using
    OpenTelemetry.Instrumentation.GrpcCore`)

## 1.0.0-beta3

Released 2021-Jun-11

* Updated OpenTelemetry SDK package version to 1.1.0-beta1
  ([#100](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/100))

* Do NOT mutate incoming call headers, copy them before propagation
  ([#143](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/143))

## 1.0.0-beta2

Released 2021-Mar-17

* This is the first release of `OpenTelemetry.Contrib.Instrumentation.GrpcCore`
  package.

For more details, please refer to the [README](README.md).

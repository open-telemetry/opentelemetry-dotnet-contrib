# Changelog

## Unreleased

* Retry failed OpAMP HTTP sends with exponential backoff instead of dropping the
  frame, merging newly accumulated state into the retried frame and honoring
  `Retry-After` on throttling responses. Retries stop cleanly on shutdown.
  ([#6249](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6249))

## 0.11.0-alpha.1

Released 2026-Nov-11

* **Breaking Change** Dropped support for `net8.0` and `net9.0`.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

* Add support for .NET 11.0.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

## 0.10.0-alpha.1

Released 2026-Nov-05

* Fixed `OpAmpClient.FlushAsync()` potentially waiting indefinitely when new
  messages kept being queued. Messages queued after a flush starts no longer
  delay its completion.
  ([#5882](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5882))

* Fixed the pending message byte limit not counting state reports queued together
  with custom messages, which allowed pending frames to retain more memory than
  the configured limit.
  ([#5881](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5881))

* **Breaking change:** Renamed `OpAmpClientSettings.MaxPendingCustomMessageBytes`
  to `MaxPendingMessageBytes` to reflect that the limit also counts state reports
  queued with custom messages.
  ([#5881](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5881))

* Fix WebSocket transport startup blocking when the server sends messages
  immediately after the handshake.
  ([#5883](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5883))

* **Breaking Change**: The default HTTP client and the default WebSocket
  client no longer follow HTTP redirects. A redirect response now fails the
  request or connection instead of being followed. To restore redirects, set
  the new `OpAmpClientSettings.AllowRedirects` to `true`; it does not apply to
  clients returned by `HttpClientFactory` or `ClientWebSocketFactory`.
  WebSocket redirects cannot be disabled on .NET Framework and
  .NET Standard 2.0 targets.
  ([#5885](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5885))

## 0.9.0-alpha.3

Released 2026-Nov-02

* Fixed the flags and the capabilities sent by the server being truncated to
  32 bits.
  ([#5823](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5823))

## 0.9.0-alpha.2

Released 2026-Oct-29

* Include the configured agent capabilities in every message sent to the server.
  ([#5812](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5812))

## 0.9.0-alpha.1

Released 2026-Oct-26

* Preserve HTTP server response callback order by waiting for response dispatch
  to finish before sending the next queued request.
  ([#5775](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5775))

## 0.8.0-alpha.2

Released 2026-Oct-21

## 0.8.0-alpha.1

Released 2026-Oct-15

* **Breaking Change**: Send `InstanceUid` in RFC 9562 (big-endian) byte
  order. Previously the first three fields were sent little-endian, so the
  bytes on the wire did not match the GUID's string form. A server that
  stored the old bytes will see a new instance UID after upgrading.
  ([#5420](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5420))

* Adopt the instance UID assigned by the server in `AgentIdentification`.
  ([#5420](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5420))

## 0.7.0-alpha.2

Released 2026-Sep-17

* Dispatch server capabilities before flags received in the same frame.
  ([#5231](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5231))

## 0.7.0-alpha.1

Released 2026-Sep-07

* **Breaking Change**: Changed communication behavior to accumulate messages when
  the channel is blocked. This removes the need for explicit asynchronous message
  sending, as the accumultor message is now automatically dispatched in the
  background once communication is restored.
  ([#4930](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4930))

* Preserve custom messages queued while the communication channel is blocked
  and reject new messages when the queue's message-count or payload-byte limit
  is reached.
  ([#5161](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5161))

* Make the custom message queue count and aggregate payload-byte limits
  configurable through `OpAmpClientSettings`.
  ([#5171](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5171))

## 0.6.0-alpha.1

Released 2026-Jul-07

* Assemblies are now digitally signed using cosign.
  ([#4637](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4637))

* Add support for reporting full state.
  ([#4633](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4633))

* Add heartbeat support to full state report.
  ([#4653](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4653))

## 0.5.0-alpha.1

Released 2026-Jul-01

* Add support for reporting remote configuration status.
  ([#4509](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4509))

* Expose public `ServerCapabilitiesMessage`.
  ([#4485](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4485))

* Serialize WebSocket writes so an outbound message no longer races the
  receiver's oversized-message close to avoid faulting the receive loop.
  ([#4532](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4532))

* Expose public `FlagsMessage`.
  ([#4478](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4478))

## 0.4.0-alpha.1

Released 2026-May-22

* Bumped OpAMP spec to v0.18.0.
  ([#4421](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4421))

* Fixed System.Net.Http package version resolution issues for .NET 4.6.2.
  ([#4402](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4402))

* Add support for multivalue identification attributes.
  ([#4350](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4350))

* Change default OpAMP port from `4318` to `4320`.
  ([#4374](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4374))

## 0.3.0-alpha.1

Released 2026-Apr-28

* Enhance EffectiveConfigFile:
  * Remove `CreateFromFilePath` factory method.
  * Add `CreateFromSteam` and `CreateFromStreamAsync` methods which enforce max
    size limits.
  * Content property is now `ReadOnlyMemory`.
  ([#4285](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4285))

## 0.2.0-alpha.1

Released 2026-Apr-21

* Add agent effective config reporting.
  ([#3716](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3716))

* Add ability to send custom messages.
  ([#3809](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3809))

* Add support for sticky HTTP connections via the `OpAMP-Instance-UID` header.
  ([#3830](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3830))

* Apply response size limits for oversized OpAMP responses to resolve
  [GHSA-w2jh-77fq-7gp8](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/security/advisories/GHSA-w2jh-77fq-7gp8).
  ([#4116](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4116))

* Harden WebSocket transport:
  * Enforce maximum server message size.
  * Use a cancellable receive loop with deterministic disposal.
  * Add `OpAmpClientSettings.ClientWebSocketFactory`, and remove the insecure
  default of accepting any server TLS certificate when connecting on .NET.
  ([#4133](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4133))

* Ensure heartbeat interval is bounded.
  ([#4136](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4136))

* Add missing null check for remote config.
  ([#4138](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4138))

## 0.1.0-alpha.4

Released 2026-Jan-14

* Add setting to configure the factory used to create `HttpClient` instances
  used for the OpAMP Plain HTTP transport.
  ([#3589](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3589))

* Add support for subscribing and unsubscribing to messages from the OpAMP server.
  ([#3593](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3593))

* Clean up directories and namespaces for public API.
  ([#3612](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3612))

* Expose public `RemoteConfigMessage`.
  ([#3614](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3614))

* Add settings for remote configuration and update advertised capabilities.
  ([#3618](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3618))

* Expose public `CustomCapabilitiesMessage` and `CustomMessageMessage`.
  ([#3681](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3681))

## 0.1.0-alpha.3

Released 2025-Nov-13

* Update .NET 10.0 NuGet package versions from `10.0.0-rc.2.25502.107` to `10.0.0`.
  ([#3403](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3403))

* Updated OpenTelemetry core component version(s) to `1.14.0`.
  ([#3403](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3403))

## 0.1.0-alpha.2

Released 2025-Nov-03

* Drop reference to `System.Collections.Immutable`.
  ([#3154](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3154))

* Add support for .NET 10.0.
  ([#2822](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2822))

## 0.1.0-alpha.1

Released 2025-Sep-23

* Initial release of `OpenTelemetry.OpAmp.Client` project.
  ([#2917](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2917))
* Added support for OpAMP Plain HTTP transport.
  ([#2926](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2926))
* Added support for OpAMP WebSocket transport.
  ([#3064](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3064),
  [#3092](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3092),
  [#3121](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3121))
* Added support for heartbeat messages.
  ([#3095](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3095))
* Added EventSource `OpenTelemetry-OpAmp-Client` for diagnostics.
  ([#3102](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3102))
* Added support for agent identification messages.
  ([#3112](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3112))

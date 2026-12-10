# Changelog

## Unreleased

* Added internal `ITelemetryPolicy` interface and `TraceSamplingRatePolicy`
  model and validation.
  ([#4950](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4950))

* Added internal `PolicyKey`, `ProviderRegistrationId`, `PolicyProviderKind`,
  and `PolicyProviderMetadata` identity types for keying policies and
  configured providers.
  ([#5011](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5011))

* Added an internal copy-on-write `PolicyStore` with immutable per-provider
  and store snapshots, sequence-based stale rejection, version-based suppression
  (`PolicyProviderVersion`), metadata pinning, and deterministic
  policy/provider ordering via `PolicyKeyComparer`.
  ([#5017](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5017))

* Added internal `PolicyType` and `PolicyId` identity value types and policy
  readers, which turn a value carried in a policy payload into a validated
  policy model, so that how a policy type is decoded is defined once by that
  policy type rather than by each provider that carries it.
  ([#5122](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5122))

* Added ordered, store-change subscriptions to the internal `PolicyStore` via a
  new `PolicyChangeNotifier`/`PolicyChangeSubscription` pair.
  ([#5135](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5135))

* Added an internal `JsonKeyValuePolicyParser` that decodes a complete JSON
  policy payload into validated policy models.
  ([#5213](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5213))

* Added internal policy aggregation, which resolves the effective policy for
  each policy key by provider priority with a deterministic tie-break between
  equal priorities, and retains outranked policies with a superseded or
  conflicting outcome.
  ([#5235](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5235))

* Added an internal `PolicyCoordinator` that periodically pulls the latest
  policies from each configured provider, parses and validates them, and
  applies the result to the policy store.
  ([#5330](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5330))

* Dropped support for `net8.0` and `net9.0`.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

* Add support for .NET 11.0.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

* Raised the minimum `System.Text.Json` version to `10.0.16` to address
  [CVE-2026-128145](https://github.com/advisories/GHSA-jhxf-6qff-p2jg).
  ([#6220](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6220))

For more details, please refer to the [README](README.md).

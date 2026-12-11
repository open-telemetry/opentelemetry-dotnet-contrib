# OpenTelemetry .NET SDK preview features and extensions

| Status | |
| ------ | --- |
| Stability | [Beta](../../README.md#beta) |
| Code Owners | [@mikegoldsmith](https://github.com/mikegoldsmith) |

[![NuGet version badge](https://img.shields.io/nuget/v/OpenTelemetry.Extensions)](https://www.nuget.org/packages/OpenTelemetry.Extensions)
[![NuGet download count badge](https://img.shields.io/nuget/dt/OpenTelemetry.Extensions)](https://www.nuget.org/packages/OpenTelemetry.Extensions)
[![codecov.io](https://codecov.io/gh/open-telemetry/opentelemetry-dotnet-contrib/branch/main/graphs/badge.svg?flag=unittests-Extensions)](https://app.codecov.io/gh/open-telemetry/opentelemetry-dotnet-contrib?flags[0]=unittests-Extensions)

Contains useful features and extensions to the OpenTelemetry .NET SDK that are
not part of the official OpenTelemetry specification but might be added in the
future.

## Logging

### AttachLogsToActivityEvent

Adds a log processor which will convert log messages into events and attach them
to the currently running `Activity`.

The processor adds up to 128 log and exception events combined to each
`Activity`. Any further log messages still go through the rest of the logging
pipeline. Events from other sources do not use this budget. The OTLP exporter
applies `OTEL_SPAN_EVENT_COUNT_LIMIT` separately at export. If the application
loads multiple copies of `OpenTelemetry.Extensions`, each copy has its own cap.

Log messages written after the `Activity` has stopped, for example from a
long-lived flow that captured the activity while it was running, are not
attached to it. The processor also checks for a stop after conversion. If a
stop overlaps the event append, a log already being processed may still add
an event.

### AddBaggageProcessor

Adds a log processor which will copy baggage entries to log records.
The optional predicate selects which baggage keys are eligible for copying.
Without a predicate, all keys are eligible.

Baggage can be set by callers, so baggage entries are added after the log
record's own attributes, and entries whose keys are already present on the log
record, as an attribute or as a value of one of its scopes (when
`IncludeScopes` is enabled), are not added.

The processor reserves space using OTLP's attribute rules. This budget applies
to all exporters and accounts for the record attributes, structured scope
values, exception attributes, and the numeric event ID when
`OTEL_DOTNET_EXPERIMENTAL_OTLP_EMIT_EVENT_LOG_ATTRIBUTES` is enabled. Scalar
scopes and scope message templates do not take a slot. If a structured scope
can only be read as an enumerable, or cannot be read, the processor passes
the log record on without baggage. When baggage exceeds the remaining budget,
the first eligible entries in enumeration order are kept. Use a predicate to
select the keys you want to retain.

The processor reads `OTEL_LOGRECORD_ATTRIBUTE_COUNT_LIMIT`, then
`OTEL_ATTRIBUTE_COUNT_LIMIT`, from the logger provider's configuration. The
default is 128. Register OTLP with `AddOtlpExporter` to share that
configuration. If you construct an OTLP exporter yourself, make sure the
attribute limit and numeric event ID setting it reads from the environment
match the provider's configuration.

Processors run in the order they are added, so add this processor after any
processors which add attributes to the log record and before any exporting
processor.

Example of AddBaggageProcessor usage with a predicate:

```csharp
var regex = new Regex("^allow", RegexOptions.Compiled);
using var loggerFactory = LoggerFactory.Create(builder => builder
.AddOpenTelemetry(options =>
{
    options.AddBaggageProcessor(regex.IsMatch);
    // other set up (exporters, processors)
})
```

The predicate runs synchronously during logging. Keep it inexpensive.

## Traces

### AutoFlushActivityProcessor

Processor that flushes its containing `TracerProvider` if an ended `Activity`
matches a predicate. Note that this processor must be added *after* exporter
related `Activity` processors.

Example of AutoFlushActivityProcessor usage:

```cs
public static TracerProviderBuilder AddMyExporter(this TracerProviderBuilder builder, MyExporterOptions options)
{
    return builder
        .AddProcessor(new BatchActivityExportProcessor(
                    new MyExporter(options),
                    options.BatchExportProcessorOptions.MaxQueueSize,
                    options.BatchExportProcessorOptions.ScheduledDelayMilliseconds,
                    options.BatchExportProcessorOptions.ExporterTimeoutMilliseconds,
                    options.BatchExportProcessorOptions.MaxExportBatchSize))
        .AddAutoFlushActivityProcessor(a => a.Parent == null && (a.Kind == ActivityKind.Server || a.Kind == ActivityKind.Consumer), 5000);
}
```

### BaggageActivityProcessor

The BaggageActivityProcessor reads entries stored in Baggage from the `Baggage`
which is current when an `Activity` starts and adds the baggage keys and values
to the `Activity` as tags (attributes) when it ends, after its other tags.
Baggage can be set by callers, so entries whose keys are already present on the
`Activity` are not added, and the tags set while the `Activity` is running
(by the application and by instrumentation) are never replaced or pushed out
by baggage.

Processors run in the order they are added, so the order matters. Add this
activity processor to a tracer provider:

1. *After* any processors which add tags to the `Activity` when it ends.
   Tags added by a processor which runs after this one are placed behind the
   baggage tags, and can be dropped by an exporter which limits the number of
   tags (for example the OTLP exporter, which keeps the first 128 by default).
2. *Before* any exporting processor (for example `BatchActivityExportProcessor`),
   otherwise the baggage tags will not be present when the `Activity` is
   exported.

That is: enriching processors, then `BaggageActivityProcessor`, then exporters.
Baggage tags are not present on the `Activity` while it is running.

For example, to add all baggage entries to new activities:

```cs
var tracerProvider = Sdk.CreateTracerProviderBuilder()
    .AddBaggageActivityProcessor(BaggageActivityProcessor.AllowAllBaggageKeys)
    .Build();
```

Alternatively, you can select which baggage keys you want to copy using a
custom predicate function.

For example, to only copy baggage entries where the key start with `my-key`
using a custom function:

```cs
var tracerProvider = Sdk.CreateTracerProviderBuilder()
  .AddBaggageActivityProcessor((baggageKey) => baggageKey.StartWith("my-key", System.StringComparison.Ordinal))
  .Build();
```

For example, to only copy baggage entries where the key matches the regular
expression `^my-key`:

```cs
var baggageKeyRegex = new Regex("^mykey", RegexOptions.Compiled);
var tracerProvider = Sdk.CreateTracerProviderBuilder()
  .AddBaggageActivityProcessor((baggageKey) => baggageKeyRegex.IsMatch(baggageKey))
  .Build();
```

Warning: The baggage key predicate is executed for every baggage entry for each
activity.
Do not use slow or intensive operations.

### RateLimitingSampler

The rate limiting sampler is a sampler that will limit the number of samples to
the specified rate per second. It is typically used in conjunction with the ParentBasedSampler
to ensure that the rate limiting sampler is only applied to the root spans. When
using the ParentBasedSampler, when an Activity creation request comes in without
a sampling decision, it will delegate to the rate limiting sampler which will
make a decision based on the rate limit, that way all spans in the trace will use
the same sampling decision, and the rate will effectively become the number of
traces per second, irrespective of the number of spans within each trace.

Example of RateLimitingSampler usage:

```cs
builder.Services.AddOpenTelemetry()
    .WithTracing(tracing =>
    {
        tracing.AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation()
            // Add the rate limiting sampler with a limit of 3 traces per second
            .SetSampler(new ParentBasedSampler(new RateLimitingSampler(3)))
    });
```

### ConsistentProbabilitySampler

The `ConsistentProbabilitySampler` samples a configured proportion of spans and
records the sampling probability in the `tracestate`, following the OpenTelemetry
[probability sampling](https://opentelemetry.io/docs/specs/otel/trace/tracestate-probability-sampling/)
specification. Because all participants in a trace share the same source of
randomness, their sampling decisions are consistent with one another.

Like the built-in `TraceIdRatioBased` sampler, it makes an independent decision,
so combine it with a `ParentBasedSampler` to follow the parent's decision for
non-root spans.

The shared randomness comes from the explicit randomness value (the `rv` sub-key
of the `ot` `tracestate` entry) when one is present, and otherwise from the
least-significant 56 bits of the `TraceId`. The sampler never creates or modifies
an explicit randomness value, so every participant that observes the same context
resolves the same randomness.

An example of `ConsistentProbabilitySampler` usage is shown below:

```cs
builder.Services.AddOpenTelemetry()
    .WithTracing(tracing =>
    {
        tracing.AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation()
            // Sample approximately 10% of traces consistently
            .SetSampler(new ParentBasedSampler(new ConsistentProbabilitySampler(0.1)));
    });
```

### W3CTraceState

`W3CTraceState` is an immutable, parsed view of a W3C
[`tracestate`](https://www.w3.org/TR/2024/CRD-trace-context-2-20240328/#tracestate-header)
header. It exposes the get, add, update and delete operations the OpenTelemetry
[tracing API](https://github.com/open-telemetry/opentelemetry-specification/blob/v1.60.0/specification/trace/api.md#tracestate)
specification defines for `TraceState`, which .NET otherwise surfaces only as the
raw `ActivityContext.TraceState` string. Custom samplers and propagators that
edit that string by hand have to re-implement the W3C mutation rules, and the
obvious hand-rolled version gets several of them wrong.

Parsing always succeeds, a mutating operation that changes something returns a
new instance, and neither throws: an operation that changes nothing, such as one
naming an invalid key or value, hands back the receiver itself. A member that
is malformed, or is a repeated key, is dropped as the header is parsed,
so the state is always a valid `tracestate`. Valid members this instance
did not generate are kept in place.

Use `TryParse` where a caller wants to know whether the header was valid; the
`out` parameter holds the valid members either way.

Example of `W3CTraceState` usage in a custom sampler:

```cs
public override SamplingResult ShouldSample(in SamplingParameters samplingParameters)
{
    var traceState = W3CTraceState.Parse(samplingParameters.ParentContext.TraceState)
                                  .Set("mykey", "myvalue")
                                  .ToString();

    return new SamplingResult(SamplingDecision.RecordAndSample, traceState);
}
```

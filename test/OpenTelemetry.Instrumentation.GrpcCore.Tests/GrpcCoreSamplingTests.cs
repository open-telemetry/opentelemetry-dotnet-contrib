// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using Grpc.Core;
using Grpc.Core.Interceptors;
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.GrpcCore.Tests;

// Other test listeners can override the sampler's decision by returning a higher value.
[Collection(nameof(GrpcCoreSamplingTests))]
[CollectionDefinition(nameof(GrpcCoreSamplingTests), DisableParallelization = true)]
public class GrpcCoreSamplingTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void DroppedClientSpanPropagatesTheParent(
        bool explicitContext,
        bool mixedCaseFields)
    {
        using var provider = Sdk.CreateTracerProviderBuilder()
            .SetSampler(new ParentBasedSampler(new AlwaysOnSampler()))
            .AddGrpcCoreInstrumentation()
            .Build();
        using var parent = new Activity("parent").SetIdFormat(ActivityIdFormat.W3C).Start();
        parent.TraceStateString = "server=one";
        Assert.False(parent.Recorded);

        TextMapPropagator propagator = mixedCaseFields
            ? new MixedCasePropagator()
            : new CompositeTextMapPropagator([new TraceContextPropagator(), new BaggagePropagator()]);
        var interceptor = new ClientTracingInterceptor(new ClientTracingInterceptorOptions { Propagator = propagator });
        const string ExplicitTraceParent = "00-0123456789abcdef0123456789abcdef-0123456789abcdef-01";
        var headers = new Metadata { { "custom", "original" } };
        if (explicitContext)
        {
            headers.Add("traceparent", ExplicitTraceParent);
            headers.Add("tracestate", "caller=explicit");
        }

        var context = new ClientInterceptorContext<NonProtobufPayload, NonProtobufPayload>(
            NonProtobufGrpcTestHelpers.UnaryMethod,
            "localhost",
            new CallOptions(headers));

        var previousBaggage = Baggage.Current;
        Baggage.SetBaggage("flow", "caller");
        try
        {
            interceptor.BlockingUnaryCall(
                new NonProtobufPayload(),
                context,
                (message, callContext) =>
                {
                    Assert.Same(parent, Activity.Current);
                    var outgoing = callContext.Options.Headers;
                    Assert.NotNull(outgoing);

                    if (explicitContext)
                    {
                        Assert.Same(headers, outgoing);
                        Assert.Equal(ExplicitTraceParent, Assert.Single(outgoing.GetAll("traceparent")).Value);
                        Assert.Equal("caller=explicit", Assert.Single(outgoing.GetAll("tracestate")).Value);
                    }
                    else
                    {
                        Assert.NotSame(headers, outgoing);
                        Assert.Equal("original", outgoing.GetValue("custom"));
                        var propagation = propagator.Extract(
                            default,
                            outgoing,
                            static (metadata, key) => metadata.GetValue(key) is { } value ? [value] : []);

                        Assert.Equal(parent.TraceId, propagation.ActivityContext.TraceId);
                        Assert.Equal(parent.SpanId, propagation.ActivityContext.SpanId);
                        Assert.Equal(parent.ActivityTraceFlags, propagation.ActivityContext.TraceFlags);
                        Assert.Equal(parent.TraceStateString, propagation.ActivityContext.TraceState);
                        Assert.Equal("caller", propagation.Baggage.GetBaggage("flow"));
                    }

                    return message;
                });

            Assert.Equal(explicitContext ? 3 : 1, headers.Count);
            Assert.Same(parent, Activity.Current);
        }
        finally
        {
            Baggage.Current = previousBaggage;
        }
    }

    [Theory]
    [InlineData("caller")]
    [InlineData("ambient")]
    public void DroppedClientSpanSupportsACustomPropagatorThatCachesTheSetter(string explicitHop)
    {
        using var provider = Sdk.CreateTracerProviderBuilder()
            .SetSampler(new ParentBasedSampler(new AlwaysOnSampler()))
            .AddGrpcCoreInstrumentation()
            .Build();
        using var parent = new Activity("parent").SetIdFormat(ActivityIdFormat.W3C).Start();
        var interceptor = new ClientTracingInterceptor(new ClientTracingInterceptorOptions
        {
            Propagator = new MixedCasePropagator(),
        });

        MakeCall(new Metadata { { "x-propagation-format", "custom" } }, explicitValue: false);
        MakeCall(new Metadata { { "x-propagation-format", "custom" }, { "x-hop", explicitHop } }, explicitValue: true);

        void MakeCall(Metadata headers, bool explicitValue)
        {
            interceptor.BlockingUnaryCall(
                new NonProtobufPayload(),
                new ClientInterceptorContext<NonProtobufPayload, NonProtobufPayload>(
                    NonProtobufGrpcTestHelpers.UnaryMethod,
                    "localhost",
                    new CallOptions(headers)),
                (message, context) =>
                {
                    var outgoing = context.Options.Headers;
                    Assert.NotNull(outgoing);
                    if (explicitValue)
                    {
                        Assert.Same(headers, outgoing);
                        Assert.Equal(explicitHop, Assert.Single(outgoing.GetAll("x-hop")).Value);
                        Assert.Null(outgoing.Get("traceparent"));
                    }
                    else
                    {
                        Assert.NotSame(headers, outgoing);
                        Assert.Equal("ambient", Assert.Single(outgoing.GetAll("x-hop")).Value);
                        Assert.Single(outgoing.GetAll("traceparent"));
                    }

                    Assert.Null(headers.Get("traceparent"));
                    return message;
                });
        }
    }

    private sealed class MixedCasePropagator : TextMapPropagator
    {
        private readonly TraceContextPropagator inner = new();
        private Action<Metadata, string, string>? cachedSetter;

        public override ISet<string> Fields { get; } = new HashSet<string>(StringComparer.Ordinal) { "Traceparent" };

        public override PropagationContext Extract<T>(PropagationContext context, T carrier, Func<T, string, IEnumerable<string>?> getter)
            => this.inner.Extract(context, carrier, getter);

        public override void Inject<T>(PropagationContext context, T carrier, Action<T, string, string> setter)
        {
            this.inner.Inject(context, carrier, setter);
            if (carrier is Metadata metadata && metadata.GetValue("x-propagation-format") == "custom")
            {
                this.cachedSetter ??= (values, key, value) => setter((T)(object)values, key, value);
                this.cachedSetter(metadata, "X-Hop", "ambient");
            }
        }
    }
}

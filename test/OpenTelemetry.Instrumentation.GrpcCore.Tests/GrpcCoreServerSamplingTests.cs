// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using Grpc.Core;
using OpenTelemetry.Context.Propagation;

namespace OpenTelemetry.Instrumentation.GrpcCore.Tests;

[Collection(nameof(GrpcCoreServerSamplingTests))]
[CollectionDefinition(nameof(GrpcCoreServerSamplingTests), DisableParallelization = true)]
public class GrpcCoreServerSamplingTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task NewServerCallsDoNotInheritTheAmbientContext(bool listen, bool invalidTraceHeader)
    {
        using var bootstrap = new Activity("bootstrap").SetIdFormat(ActivityIdFormat.W3C).Start();
        var previousBaggage = Baggage.Current;
        Baggage.SetBaggage("scope", "bootstrap");
        try
        {
            var source = GrpcCoreInstrumentation.ActivitySource;
            Assert.False(source.HasListeners());
            using var observer = listen
                ? new ActivityListener
                {
                    ShouldListenTo = candidate => ReferenceEquals(candidate, source),
                    Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
                }
                : null;
            if (observer != null)
            {
                ActivitySource.AddActivityListener(observer);
            }

            var interceptor = new ServerTracingInterceptor(new ServerTracingInterceptorOptions
            {
                Propagator = new TraceContextPropagator(),
            });

            Task<string> InvokeAsync()
            {
                var headers = new Metadata();
                if (invalidTraceHeader)
                {
                    headers.Add("traceparent", "invalid");
                }

                return interceptor.UnaryServerHandler(
                    new NonProtobufPayload(),
                    new TestServerCallContext(headers),
                    (message, _) =>
                    {
                        var activity = Activity.Current;
                        if (listen)
                        {
                            Assert.NotNull(activity);
                            Assert.Null(activity.ParentId);
                            Assert.NotEqual(bootstrap.RootId, activity.RootId);
                        }
                        else
                        {
                            Assert.Null(activity);
                        }

                        Assert.Null(Baggage.GetBaggage("scope"));
                        return Task.FromResult(activity?.RootId ?? string.Empty);
                    });
            }

            var first = await InvokeAsync();
            var second = await InvokeAsync();
            if (listen)
            {
                Assert.NotEqual(first, second);
            }

            Assert.Same(bootstrap, Activity.Current);
            Assert.Equal("bootstrap", Baggage.GetBaggage("scope"));
        }
        finally
        {
            Baggage.Current = previousBaggage;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ServerReadsAllPropagationMetadataValues(bool duplicateTraceParent)
    {
        var testTags = new TestActivityTags();
        using var listener = new InterceptorActivityListener(testTags);
        var interceptor = new ServerTracingInterceptor(new ServerTracingInterceptorOptions
        {
            AdditionalTags = testTags.Tags,
            Propagator = new CompositeTextMapPropagator([new TraceContextPropagator(), new BaggagePropagator()]),
        });
        var headers = new Metadata
        {
            { "traceparent", "00-0123456789abcdef0123456789abcdef-0123456789abcdef-01" },
            { "tracestate", "first=one" },
            { "tracestate", "second=two" },
            { "baggage", "first=one" },
            { "baggage", "second=two" },
        };
        if (duplicateTraceParent)
        {
            headers.Add("traceparent", "00-fedcba9876543210fedcba9876543210-fedcba9876543210-01");
        }

        await interceptor.UnaryServerHandler(
            new NonProtobufPayload(),
            new TestServerCallContext(headers),
            static (message, _) =>
            {
                Assert.Equal("one", Baggage.GetBaggage("first"));
                Assert.Equal("two", Baggage.GetBaggage("second"));
                return Task.FromResult(message);
            });

        var activity = listener.Activity;
        Assert.NotNull(activity);
        if (duplicateTraceParent)
        {
            Assert.Null(activity.ParentId);
            Assert.Null(activity.TraceStateString);
        }
        else
        {
            Assert.Equal(ActivitySpanId.CreateFromString("0123456789abcdef".AsSpan()), activity.ParentSpanId);
            Assert.Equal("first=one,second=two", activity.TraceStateString);
        }
    }

    [Fact]
    public async Task NestedServerInterceptorKeepsAnInterveningLocalParentWhenTheOuterSpanWasDropped()
    {
        using var ambient = new Activity("ambient").SetIdFormat(ActivityIdFormat.W3C).Start();
        var outerTags = new TestActivityTags();
        var source = GrpcCoreInstrumentation.ActivitySource;
        using var listener = new ActivityListener
        {
            ShouldListenTo = candidate => ReferenceEquals(candidate, source),
            Sample = (ref ActivityCreationOptions<ActivityContext> creation) =>
                creation.Tags?.Any(tag => ReferenceEquals(tag.Value, outerTags.Tags[TestActivityTags.ActivityIdentifierTag])) == true
                    ? ActivitySamplingResult.None
                    : ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);

        var propagator = new TraceContextPropagator();
        var outer = new ServerTracingInterceptor(new ServerTracingInterceptorOptions
        {
            Propagator = propagator,
            AdditionalTags = outerTags.Tags,
        });
        var inner = new ServerTracingInterceptor(new ServerTracingInterceptorOptions { Propagator = propagator });
        var headers = new Metadata { { "traceparent", "00-0123456789abcdef0123456789abcdef-0123456789abcdef-01" } };
        var context = new TestServerCallContext(headers);

        await outer.UnaryServerHandler(
            new NonProtobufPayload(),
            context,
            (message, _) =>
            {
                Assert.Null(Activity.Current);
                return inner.UnaryServerHandler(
                    message,
                    context,
                    (nested, _) =>
                    {
                        var local = Activity.Current;
                        Assert.NotNull(local);
                        Assert.Equal(ActivitySpanId.CreateFromString("0123456789abcdef".AsSpan()), local.ParentSpanId);

                        return inner.UnaryServerHandler(
                            nested,
                            context,
                            (last, _) =>
                            {
                                Assert.Equal(local.SpanId, Activity.Current?.ParentSpanId);
                                return Task.FromResult(last);
                            });
                    });
            });

        Assert.Same(ambient, Activity.Current);
    }

    [Fact]
    public async Task SameServerCallKeepsItsContextWhenAListenerStartsDuringTheCall()
    {
        var source = GrpcCoreInstrumentation.ActivitySource;
        Assert.False(source.HasListeners());
        var interceptor = new ServerTracingInterceptor(new ServerTracingInterceptorOptions
        {
            Propagator = new CompositeTextMapPropagator([new TraceContextPropagator(), new BaggagePropagator()]),
        });
        var context = new TestServerCallContext(
        [
            new Metadata.Entry("traceparent", "00-0123456789abcdef0123456789abcdef-0123456789abcdef-01"),
            new Metadata.Entry("baggage", "scope=remote"),
        ]);

        await interceptor.UnaryServerHandler(
            new NonProtobufPayload(),
            context,
            async (message, _) =>
            {
                Baggage.SetBaggage("scope", "outer");
                using var local = new Activity("local").SetIdFormat(ActivityIdFormat.W3C).Start();
                using var listener = new ActivityListener
                {
                    ShouldListenTo = candidate => ReferenceEquals(candidate, source),
                    Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
                };
                ActivitySource.AddActivityListener(listener);

                return await interceptor.UnaryServerHandler(
                    message,
                    context,
                    (nested, _) =>
                    {
                        Assert.Equal("outer", Baggage.GetBaggage("scope"));
                        Assert.Equal(local.SpanId, Activity.Current?.ParentSpanId);
                        return Task.FromResult(nested);
                    });
            });
    }

    [Fact]
    public async Task SameServerCallKeepsItsBaggageWhenNoSourceListenerIsRegistered()
    {
        Assert.False(GrpcCoreInstrumentation.ActivitySource.HasListeners());

        var previous = Baggage.Current;
        Baggage.Current = default;
        try
        {
            // Allow the SDK to define whether a separately awaited child's write flows back.
            await SetBaggageAsync();
            var expectedInOuterHandler = Baggage.GetBaggage("scope");
            Baggage.ClearBaggage();

            var interceptor = new ServerTracingInterceptor(new ServerTracingInterceptorOptions());
            var context = new TestServerCallContext([]);
            await interceptor.UnaryServerHandler(
                new NonProtobufPayload(),
                context,
                async (message, _) =>
                {
                    var result = await interceptor.UnaryServerHandler(
                        message,
                        context,
                        static async (nested, _) =>
                        {
                            await SetBaggageAsync();
                            return nested;
                        });
                    Assert.Equal(expectedInOuterHandler, Baggage.GetBaggage("scope"));
                    return result;
                });

            Assert.Null(Baggage.GetBaggage("scope"));
        }
        finally
        {
            Baggage.Current = previous;
        }

        static async Task SetBaggageAsync()
        {
            await Task.Yield();
            Baggage.SetBaggage("scope", "same-call");
        }
    }
}

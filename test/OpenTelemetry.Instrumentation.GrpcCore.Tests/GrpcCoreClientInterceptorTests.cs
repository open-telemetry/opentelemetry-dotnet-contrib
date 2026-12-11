// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using Grpc.Core;
using Grpc.Core.Interceptors;
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Tests;
using OpenTelemetry.Trace;
using StatusCode = Grpc.Core.StatusCode;

namespace OpenTelemetry.Instrumentation.GrpcCore.Tests;

/// <summary>
/// Grpc Core client interceptor tests.
/// </summary>
public class GrpcCoreClientInterceptorTests(WeaverFixture weaver, ITestOutputHelper outputHelper) : IClassFixture<WeaverFixture>
{
    /// <summary>
    /// A bogus server uri.
    /// </summary>
    private const string BogusServerUri = "dns:i.do.not.exist:77923";

    /// <summary>
    /// The default metadata func.
    /// </summary>
    private static readonly Func<Metadata> DefaultMetadataFunc = () => [new Metadata.Entry("foo", "bar")];

    /// <summary>
    /// Validates a successful AsyncUnary call.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task AsyncUnarySuccess() =>
        await this.TestHandlerSuccess(
            FoobarService.MakeUnaryAsyncRequest,
            FoobarService.UnaryMethod,
            DefaultMetadataFunc());

    /// <summary>
    /// Validates a failed AsyncUnary call because the endpoint isn't there.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task AsyncUnaryUnavailable() =>
        await TestHandlerFailure(
            FoobarService.MakeUnaryAsyncRequest,
            FoobarService.UnaryMethod,
            StatusCode.Unavailable,
            validateErrorDescription: false,
            BogusServerUri);

    /// <summary>
    /// Validates a failed AsyncUnary call because the service returned an error.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task AsyncUnaryFail() =>
        await TestHandlerFailure(FoobarService.MakeUnaryAsyncRequest, FoobarService.UnaryMethod);

    /// <summary>
    /// Validates a failed AsyncUnary call because the client is disposed before completing the RPC.
    /// </summary>
    [Fact]
    public void AsyncUnaryDisposed()
    {
        static void MakeRequest(Foobar.FoobarClient client)
        {
            // Ask the server to keep the call in-flight until it is cancelled so that
            // disposing the handler below reliably cancels an in-flight RPC instead of
            // racing with the call completing successfully.
            var headers = new Metadata { { FoobarService.RequestHeaderWaitForCancellation, bool.TrueString } };
            using var call = client.UnaryAsync(FoobarService.DefaultRequestMessage, headers: headers);
        }

        this.TestActivityIsCancelledWhenHandlerDisposed(MakeRequest, FoobarService.UnaryMethod);
    }

    /// <summary>
    /// Validates a successful ClientStreaming call.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task ClientStreamingSuccess() =>
        await this.TestHandlerSuccess(FoobarService.MakeClientStreamingRequest, FoobarService.ClientStreamingMethod, DefaultMetadataFunc());

    /// <summary>
    /// Validates a failed ClientStreaming call when the service is unavailable.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task ClientStreamingUnavailable() =>
        await TestHandlerFailure(
            FoobarService.MakeClientStreamingRequest,
            FoobarService.ClientStreamingMethod,
            StatusCode.Unavailable,
            validateErrorDescription: false,
            BogusServerUri);

    /// <summary>
    /// Validates a failed ClientStreaming call.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task ClientStreamingFail() =>
        await TestHandlerFailure(FoobarService.MakeClientStreamingRequest, FoobarService.ClientStreamingMethod);

    /// <summary>
    /// Validates a failed ClientStreaming call because the client is disposed before completing the RPC.
    /// </summary>
    [Fact]
    public void ClientStreamingDisposed()
    {
        static void MakeRequest(Foobar.FoobarClient client)
        {
            using var call = client.ClientStreaming();
        }

        this.TestActivityIsCancelledWhenHandlerDisposed(MakeRequest, FoobarService.ClientStreamingMethod);
    }

    /// <summary>
    /// Validates a successful ServerStreaming call.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task ServerStreamingSuccess() =>
        await this.TestHandlerSuccess(FoobarService.MakeServerStreamingRequest, FoobarService.ServerStreamingMethod, DefaultMetadataFunc());

    /// <summary>
    /// Validates a failed ServerStreaming call.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task ServerStreamingFail() =>
        await TestHandlerFailure(FoobarService.MakeServerStreamingRequest, FoobarService.ServerStreamingMethod);

    /// <summary>
    /// Validates a failed ServerStreaming call because the client is disposed before completing the RPC.
    /// </summary>
    [Fact]
    public void ServerStreamingDisposed()
    {
        static void MakeRequest(Foobar.FoobarClient client)
        {
            using var call = client.ServerStreaming(FoobarService.DefaultRequestMessage);
        }

        this.TestActivityIsCancelledWhenHandlerDisposed(MakeRequest, FoobarService.ServerStreamingMethod);
    }

    /// <summary>
    /// Validates a successful DuplexStreaming call.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task DuplexStreamingSuccess() =>
        await this.TestHandlerSuccess(FoobarService.MakeDuplexStreamingRequest, FoobarService.DuplexStreamingMethod, DefaultMetadataFunc());

    /// <summary>
    /// Validates a failed DuplexStreaming call when the service is unavailable.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task DuplexStreamingUnavailable() =>
        await TestHandlerFailure(
            FoobarService.MakeDuplexStreamingRequest,
            FoobarService.DuplexStreamingMethod,
            StatusCode.Unavailable,
            validateErrorDescription: false,
            BogusServerUri);

    /// <summary>
    /// Validates a failed DuplexStreaming call.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task DuplexStreamingFail() =>
        await TestHandlerFailure(FoobarService.MakeDuplexStreamingRequest, FoobarService.DuplexStreamingMethod);

    /// <summary>
    /// Validates a failed DuplexStreaming call because the client is disposed before completing the RPC.
    /// </summary>
    [Fact]
    public void DuplexStreamingDisposed()
    {
        static void MakeRequest(Foobar.FoobarClient client)
        {
            using var call = client.DuplexStreaming();
        }

        this.TestActivityIsCancelledWhenHandlerDisposed(MakeRequest, FoobarService.DuplexStreamingMethod);
    }

    /// <summary>
    /// Validates that a downstream interceptor has access to the created Activity
    /// and that the caller always sees the correct activity, not our created Activity.
    /// </summary>
    /// <returns>A Task.</returns>
    [Fact]
    public async Task DownstreamInterceptorActivityAccess()
    {
        using var server = FoobarService.Start();
        var channel = new Channel(server.Target, ChannelCredentials.Insecure);
        var callInvoker = channel.CreateCallInvoker();

        // Activity has a parent
        using var parentActivity = new Activity("foo");
        parentActivity.SetIdFormat(ActivityIdFormat.W3C);
        parentActivity.Start();

        // Order of interceptor invocation will be ClientTracingInterceptor -> MetadataInjector
        callInvoker = callInvoker.Intercept(metadata =>
        {
            // This Func is called as part of an internal MetadataInjector interceptor created by gRPC Core.
            var activity = Activity.Current;

            Assert.NotNull(activity);
            Assert.Equal(activity.Source, GrpcCoreInstrumentation.ActivitySource);
            Assert.Equal(parentActivity.Id, activity.ParentId);

            // Set a tag on the Activity and make sure we can see it afterwards
            activity.SetTag("foo", "bar");
            return metadata;
        });

        var testTags = new TestActivityTags();
        var interceptorOptions = new ClientTracingInterceptorOptions { AdditionalTags = testTags.Tags };
        callInvoker = callInvoker.Intercept(new ClientTracingInterceptor(interceptorOptions));
        var client = new Foobar.FoobarClient(callInvoker);

        static void ValidateNewTagOnActivity(InterceptorActivityListener listener)
        {
            var createdActivity = listener.Activity;
            Assert.NotNull(createdActivity);
            Assert.Contains(createdActivity.TagObjects, t => t.Key == "foo" && (string?)t.Value == "bar");
        }

        // Check the blocking async call
        using (var activityListener = new InterceptorActivityListener(testTags))
        {
            Assert.Equal(parentActivity, Activity.Current);
            var response = client.Unary(FoobarService.DefaultRequestMessage, cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(parentActivity, Activity.Current);

            ValidateNewTagOnActivity(activityListener);
        }

        // Check unary async
        using (var activityListener = new InterceptorActivityListener(testTags))
        {
            Assert.Equal(parentActivity, Activity.Current);
            using var call = client.UnaryAsync(FoobarService.DefaultRequestMessage, cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(parentActivity, Activity.Current);

            _ = await call.ResponseAsync;

            Assert.Equal(parentActivity, Activity.Current);

            ValidateNewTagOnActivity(activityListener);
        }

        // Check a streaming async call
        using (var activityListener = new InterceptorActivityListener(testTags))
        {
            Assert.Equal(parentActivity, Activity.Current);
            using var call = client.DuplexStreaming(cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(parentActivity, Activity.Current);

#if NET
            await call.RequestStream.WriteAsync(FoobarService.DefaultRequestMessage, CancellationToken.None);
#else
            await call.RequestStream.WriteAsync(FoobarService.DefaultRequestMessage);
#endif

            Assert.Equal(parentActivity, Activity.Current);

            await call.RequestStream.CompleteAsync();

            Assert.Equal(parentActivity, Activity.Current);

            while (await call.ResponseStream.MoveNext())
            {
                Assert.Equal(parentActivity, Activity.Current);
            }

            Assert.Equal(parentActivity, Activity.Current);

            ValidateNewTagOnActivity(activityListener);
        }
    }

    /// <summary>
    /// Validates that disposing a call which was started by another operation
    /// does not replace the current Activity with the one of that operation.
    /// </summary>
    /// <param name="currentActivityIsStopped">Whether the current Activity has been stopped when the call is disposed.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisposingCallStartedByAnotherOperationDoesNotChangeCurrentActivity(bool currentActivityIsStopped)
    {
        using var server = FoobarService.Start();
        var testTags = new TestActivityTags();
        using var activityListener = new InterceptorActivityListener(testTags);
        var interceptorOptions = new ClientTracingInterceptorOptions { AdditionalTags = testTags.Tags };
        var client = FoobarService.ConstructRpcClient(server.Target, new ClientTracingInterceptor(interceptorOptions));

        AsyncServerStreamingCall<FoobarResponse> call;

        // One operation starts the call and leaves it in-flight.
        using (var startingActivity = new Activity("starting"))
        {
            startingActivity.SetIdFormat(ActivityIdFormat.W3C);
            startingActivity.Start();

            call = client.ServerStreaming(FoobarService.DefaultRequestMessage, cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(startingActivity, Activity.Current);
        }

        // Another operation disposes it.
        using var disposingActivity = new Activity("disposing");
        disposingActivity.SetIdFormat(ActivityIdFormat.W3C);
        disposingActivity.Start();

        if (currentActivityIsStopped)
        {
            // An execution context which outlives its Activity, such as background work, keeps it as the current one.
            var executionContext = ExecutionContext.Capture();
            Assert.NotNull(executionContext);

            disposingActivity.Stop();

            ExecutionContext.Run(
                executionContext,
                _ =>
                {
                    Assert.Equal(disposingActivity, Activity.Current);

                    call.Dispose();

                    // A stopped Activity cannot be made current again.
                    Assert.Null(Activity.Current);
                },
                null);
        }
        else
        {
            call.Dispose();

            Assert.Equal(disposingActivity, Activity.Current);
        }

        Assert.NotNull(activityListener.Activity);
        Assert.True(activityListener.Activity.IsStopped);
    }

    /// <summary>
    /// Validates that an async call does not leave its Activity as the current Activity of a caller
    /// whose own current Activity has already stopped, and so cannot be restored.
    /// </summary>
    [Fact]
    public void AsyncCallsDoNotLeaveActivityCurrentWhenParentActivityIsStopped()
    {
        using var server = FoobarService.Start();
        var testTags = new TestActivityTags();
        var interceptorOptions = new ClientTracingInterceptorOptions { AdditionalTags = testTags.Tags };
        var client = FoobarService.ConstructRpcClient(server.Target, new ClientTracingInterceptor(interceptorOptions));
        var cancellationToken = TestContext.Current.CancellationToken;

        Func<IDisposable>[] asyncCalls =
        [
            () => client.UnaryAsync(FoobarService.DefaultRequestMessage, cancellationToken: cancellationToken),
            () => client.ClientStreaming(cancellationToken: cancellationToken),
            () => client.ServerStreaming(FoobarService.DefaultRequestMessage, cancellationToken: cancellationToken),
            () => client.DuplexStreaming(cancellationToken: cancellationToken),
        ];

        foreach (var asyncCall in asyncCalls)
        {
            Activity.Current = null;

            using var parentActivity = new Activity("foo");
            parentActivity.SetIdFormat(ActivityIdFormat.W3C);
            parentActivity.Start();

            // Stop the Activity on a copy of the execution context so that it stays current here,
            // like in a long-running flow which outlives the operation that started it.
            ExecutionContext.Run(ExecutionContext.Capture()!, _ => parentActivity.Stop(), null);

            Assert.True(parentActivity.IsStopped);
            Assert.Equal(parentActivity, Activity.Current);

            using var activityListener = new InterceptorActivityListener(testTags);
            using var call = asyncCall();

            var activity = activityListener.Activity;

            Assert.NotNull(activity);
            Assert.Equal(parentActivity.SpanId, activity.ParentSpanId);

            // A stopped Activity cannot be made current again, but the Activity of the call must not stay
            // current, otherwise each later call of the caller becomes a child of the one before it.
            Assert.Null(Activity.Current);
        }
    }

    [Fact]
    public void StartedClientSpanReplacesExistingPropagationFieldsOnACopy()
    {
        using var parent = new Activity("parent").SetIdFormat(ActivityIdFormat.W3C).Start();
        var previousBaggage = Baggage.Current;
        Baggage.Current = default;
        Baggage.SetBaggage("scope", "outgoing");
        try
        {
            var propagator = new CompositeTextMapPropagator([new TraceContextPropagator(), new BaggagePropagator()]);
            var testTags = new TestActivityTags();
            using var listener = new InterceptorActivityListener(testTags);
            var interceptor = new ClientTracingInterceptor(new ClientTracingInterceptorOptions
            {
                AdditionalTags = testTags.Tags,
                Propagator = propagator,
            });
            const string PreviousTraceParent = "00-0123456789abcdef0123456789abcdef-0123456789abcdef-01";
            var headers = new Metadata
            {
                { "custom", "first" },
                { "traceparent", PreviousTraceParent },
                { "tracestate", "stale=state" },
                { "baggage", "scope=original" },
                { "custom", "second" },
                { "custom-bin", new byte[] { 1, 2 } },
            };
            var context = new ClientInterceptorContext<NonProtobufPayload, NonProtobufPayload>(
                NonProtobufGrpcTestHelpers.UnaryMethod,
                "localhost",
                new CallOptions(headers));

            for (var attempt = 0; attempt < 2; attempt++)
            {
                interceptor.BlockingUnaryCall(
                    new NonProtobufPayload(),
                    context,
                    (message, call) =>
                    {
                        var outgoing = call.Options.Headers;
                        Assert.NotNull(outgoing);
                        Assert.NotSame(headers, outgoing);
                        Assert.Single(outgoing.GetAll("traceparent"));
                        Assert.Null(outgoing.Get("tracestate"));
                        Assert.Single(outgoing.GetAll("baggage"));
                        Assert.Equal(["first", "second"], outgoing.GetAll("custom").Select(entry => entry.Value));
                        Assert.Equal(new byte[] { 1, 2 }, outgoing.Get("custom-bin")?.ValueBytes);

                        var extracted = propagator.Extract(
                            default,
                            outgoing,
                            static (metadata, key) => metadata.GetAll(key).Select(entry => entry.Value));
                        Assert.NotNull(listener.Activity);
                        Assert.Equal(listener.Activity.TraceId, extracted.ActivityContext.TraceId);
                        Assert.Equal(listener.Activity.SpanId, extracted.ActivityContext.SpanId);
                        Assert.Equal("outgoing", extracted.Baggage.GetBaggage("scope"));
                        return message;
                    });
            }

            Assert.Equal(PreviousTraceParent, Assert.Single(headers.GetAll("traceparent")).Value);
            Assert.Equal("stale=state", headers.GetValue("tracestate"));
            Assert.Equal("scope=original", headers.GetValue("baggage"));
        }
        finally
        {
            Baggage.Current = previousBaggage;
        }
    }

    [Fact]
    public void ClientSetterReplacesAllValuesOfAKeyEmittedByACustomPropagator()
    {
        var testTags = new TestActivityTags();
        using var listener = new InterceptorActivityListener(testTags);
        var interceptor = new ClientTracingInterceptor(new ClientTracingInterceptorOptions
        {
            AdditionalTags = testTags.Tags,
            Propagator = new MetadataTestPropagator
            {
                OnInject = (_, carrier, setter) =>
                {
                    setter(carrier, "X-Hop", "first");
                    setter(carrier, "x-hop", "last");
                },
            },
        });
        var headers = new Metadata { { "x-hop", "old" }, { "x-hop", "older" }, { "bar", "stale" } };

        interceptor.BlockingUnaryCall(
            new NonProtobufPayload(),
            new ClientInterceptorContext<NonProtobufPayload, NonProtobufPayload>(
                NonProtobufGrpcTestHelpers.UnaryMethod,
                "localhost",
                new CallOptions(headers)),
            static (message, context) =>
            {
                var outgoing = context.Options.Headers;
                Assert.NotNull(outgoing);
                Assert.Equal("last", Assert.Single(outgoing.GetAll("x-hop")).Value);
                Assert.Null(outgoing.Get("bar"));
                return message;
            });

        Assert.Equal(2, headers.GetAll("x-hop").Count());
        Assert.Equal("stale", headers.GetValue("bar"));
    }

    [Fact]
    public void AsyncUnaryCallStopsActivityWhenPropagationFails()
    {
        using var parent = new Activity("parent").SetIdFormat(ActivityIdFormat.W3C).Start();
        var failure = new InvalidOperationException("Could not inject trace context.");
        var testTags = new TestActivityTags();
        var interceptor = new ClientTracingInterceptor(new ClientTracingInterceptorOptions
        {
            AdditionalTags = testTags.Tags,
            Propagator = new TestTextMapPropagator { OnInject = (_, _, _) => throw failure },
        });
        var context = new ClientInterceptorContext<NonProtobufPayload, NonProtobufPayload>(
            NonProtobufGrpcTestHelpers.UnaryMethod,
            "localhost",
            default);

        using var listener = new InterceptorActivityListener(testTags);
        var exception = Assert.Throws<InvalidOperationException>(() => interceptor.AsyncUnaryCall(
            new NonProtobufPayload(),
            context,
            static (_, _) => throw new InvalidOperationException("The call continuation was invoked.")));

        Assert.Same(failure, exception);
        var activity = listener.Activity;
        Assert.NotNull(activity);
        Assert.True(activity.IsStopped);
        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        Assert.Same(parent, Activity.Current);
    }

    /// <summary>
    /// Validates that non protobuf payloads do not cause interceptor failures
    /// when message event recording is enabled.
    /// </summary>
    [Fact]
    public void BlockingUnaryCallWithNonProtobufPayloadDoesNotThrowWhenRecordingMessageEvents()
    {
        var testTags = new TestActivityTags();
        var interceptorOptions = new ClientTracingInterceptorOptions
        {
            Propagator = new TraceContextPropagator(),
            RecordMessageEvents = true,
            AdditionalTags = testTags.Tags,
        };
        var interceptor = new ClientTracingInterceptor(interceptorOptions);
        var context = new ClientInterceptorContext<NonProtobufPayload, NonProtobufPayload>(
            NonProtobufGrpcTestHelpers.UnaryMethod,
            "localhost",
            default);

        using var activityListener = new InterceptorActivityListener(testTags);

        var response = interceptor.BlockingUnaryCall(
            new NonProtobufPayload(),
            context,
            static (request, _) => request);

        Assert.NotNull(response);

        var activity = activityListener.Activity;
        ValidateCommonActivityTags(activity, FoobarService.UnaryMethod);
        Assert.Empty(activity!.Events);
    }

    /// <summary>
    /// Validates that a call without a method creates an activity named
    /// after the RPC system.
    /// </summary>
    [Fact]
    public void BlockingUnaryCallWithoutMethodCreatesActivityNamedGrpc()
    {
        var testTags = new TestActivityTags();
        var interceptor = new ClientTracingInterceptor(new ClientTracingInterceptorOptions { AdditionalTags = testTags.Tags });

        using var activityListener = new InterceptorActivityListener(testTags);

        interceptor.BlockingUnaryCall(
            new NonProtobufPayload(),
            default(ClientInterceptorContext<NonProtobufPayload, NonProtobufPayload>),
            static (request, _) => request);

        var activity = activityListener.Activity;
        Assert.NotNull(activity);
        Assert.Equal(GrpcTagHelper.RpcSystemGrpc, activity.OperationName);
    }

    /// <summary>
    /// Validates the name of the activity that a call creates for its method.
    /// </summary>
    /// <param name="serviceName">The service name of the method.</param>
    /// <param name="methodName">The name of the method.</param>
    /// <param name="expectedOperationName">The expected activity name.</param>
    [Theory]
    [InlineData("/Service", "other", GrpcTagHelper.RpcSystemGrpc)]
    [InlineData("Service", "other/", GrpcTagHelper.RpcSystemGrpc)]
    [InlineData("Service", "other", "Service/other")]
    public void BlockingUnaryCallCreatesActivityNamedForMethod(string serviceName, string methodName, string expectedOperationName)
    {
        var testTags = new TestActivityTags();
        var interceptor = new ClientTracingInterceptor(new ClientTracingInterceptorOptions { AdditionalTags = testTags.Tags });
        var method = new Method<NonProtobufPayload, NonProtobufPayload>(
            MethodType.Unary,
            serviceName,
            methodName,
            NonProtobufGrpcTestHelpers.PayloadMarshaller,
            NonProtobufGrpcTestHelpers.PayloadMarshaller);

        using var activityListener = new InterceptorActivityListener(testTags);

        interceptor.BlockingUnaryCall(
            new NonProtobufPayload(),
            new ClientInterceptorContext<NonProtobufPayload, NonProtobufPayload>(method, "localhost", default),
            static (request, _) => request);

        var activity = activityListener.Activity;
        Assert.NotNull(activity);
        Assert.Equal(expectedOperationName, activity.OperationName);
    }

    /// <summary>
    /// Validates that the RPC and server attributes of a unary call are available to the sampler.
    /// </summary>
    [Fact]
    public void BlockingUnaryCallProvidesSamplingTagsAtCreation()
    {
        var testTags = new TestActivityTags();
        var interceptor = new ClientTracingInterceptor(new ClientTracingInterceptorOptions { AdditionalTags = testTags.Tags });
        var context = new ClientInterceptorContext<NonProtobufPayload, NonProtobufPayload>(
            NonProtobufGrpcTestHelpers.UnaryMethod,
            "example.com:50051",
            default);

        List<SamplingParameters> samplingParameters = [];
        using var tracerProvider = CreateTracerProvider(testTags, samplingParameters);
        using var activityListener = new InterceptorActivityListener(testTags);

        interceptor.BlockingUnaryCall(new NonProtobufPayload(), context, static (request, _) => request);

        ValidateSamplingTags(Assert.Single(samplingParameters), activityListener.Activity, FoobarService.UnaryMethod, "example.com", 50051);
    }

    /// <summary>
    /// Validates the server attributes set from the host of the call.
    /// </summary>
    /// <param name="host">The host of the call.</param>
    /// <param name="expectedServerAddress">The expected server address.</param>
    /// <param name="expectedServerPort">The expected server port, if any.</param>
    [Theory]
    [InlineData("example.com:80", "example.com", 80)]
    [InlineData("example.com:443", "example.com", 443)]
    [InlineData("example.com:8080", "example.com", 8080)]
    [InlineData("example.com", "example.com", null)]
    [InlineData("[2001:db8::1]:50051", "2001:db8::1", 50051)]
    public void BlockingUnaryCallSetsServerAttributesFromHost(string host, string expectedServerAddress, int? expectedServerPort)
    {
        var activity = MakeBlockingUnaryCall(host, new ClientTracingInterceptorOptions());

        ValidateServerAttributes(activity, expectedServerAddress, expectedServerPort);
    }

    /// <summary>
    /// Validates the server attributes set from the channel target when the call has no host.
    /// </summary>
    /// <param name="channelTarget">The channel target.</param>
    /// <param name="expectedServerAddress">The expected server address.</param>
    /// <param name="expectedServerPort">The expected server port, if any.</param>
    [Theory]
    [InlineData("grpc.io:50051", "grpc.io", 50051)]
    [InlineData("dns://1.2.3.4/grpc.io:50051", "grpc.io", 50051)]
    [InlineData("unix:///run/containerd/containerd.sock", "/run/containerd/containerd.sock", null)]
    [InlineData("zk://zookeeper:2181/my-server", "zk://zookeeper:2181/my-server", null)]
    [InlineData("ipv4:198.51.100.123:50051,198.51.100.124:50051", "ipv4:198.51.100.123:50051,198.51.100.124:50051", null)]
    [InlineData("dns:///grpc.io:50051", "grpc.io", 50051)]
    [InlineData("dns:example.com:50051", "example.com", 50051)]
    [InlineData("example.com:80", "example.com", 80)]
    [InlineData("example.com", "example.com", null)]
    [InlineData("ipv4:198.51.100.123:50051", "198.51.100.123", 50051)]
    [InlineData("ipv6:[2001:db8::1]:50051", "2001:db8::1", 50051)]
    [InlineData("ipv6:2001:db8::1", "2001:db8::1", null)]
    [InlineData("dns:///[2001:db8::1]:50051", "2001:db8::1", 50051)]
    [InlineData("[2001:db8::1]:50051", "2001:db8::1", 50051)]
    [InlineData("unix-abstract:50051", "unix-abstract:50051", null)]
    public void BlockingUnaryCallSetsServerAttributesFromChannelTarget(string channelTarget, string expectedServerAddress, int? expectedServerPort)
    {
        var activity = MakeBlockingUnaryCall(null, new ClientTracingInterceptorOptions { ChannelTarget = channelTarget });

        ValidateServerAttributes(activity, expectedServerAddress, expectedServerPort);
    }

    /// <summary>
    /// Validates that the host of the call takes precedence over the channel target.
    /// </summary>
    [Fact]
    public void BlockingUnaryCallPrefersHostOverChannelTarget()
    {
        var activity = MakeBlockingUnaryCall("example.com:50051", new ClientTracingInterceptorOptions { ChannelTarget = "dns:///example.org:8080" });

        ValidateServerAttributes(activity, "example.com", 50051);
    }

    /// <summary>
    /// Validates that the server attributes from the channel target are available to the sampler.
    /// </summary>
    [Fact]
    public void BlockingUnaryCallProvidesChannelTargetSamplingTagsAtCreation()
    {
        var testTags = new TestActivityTags();
        var interceptor = new ClientTracingInterceptor(new ClientTracingInterceptorOptions
        {
            AdditionalTags = testTags.Tags,
            ChannelTarget = "dns:///example.com:50051",
        });
        var context = new ClientInterceptorContext<NonProtobufPayload, NonProtobufPayload>(
            NonProtobufGrpcTestHelpers.UnaryMethod,
            null,
            default);

        List<SamplingParameters> samplingParameters = [];
        using var tracerProvider = CreateTracerProvider(testTags, samplingParameters);
        using var activityListener = new InterceptorActivityListener(testTags);

        interceptor.BlockingUnaryCall(new NonProtobufPayload(), context, static (request, _) => request);

        ValidateSamplingTags(Assert.Single(samplingParameters), activityListener.Activity, FoobarService.UnaryMethod, "example.com", 50051);
    }

    /// <summary>
    /// Validates the common activity tags.
    /// </summary>
    /// <param name="activity">The activity.</param>
    /// <param name="expectedMethodName">The expected gRPC method name.</param>
    /// <param name="expectedStatusCode">The expected status code.</param>
    /// <param name="recordedMessages">if set to <c>true</c> [recorded messages].</param>
    /// <param name="recordedExceptions">if set to <c>true</c> [recorded exceptions].</param>
    internal static void ValidateCommonActivityTags(
        Activity? activity,
        string expectedMethodName,
        StatusCode expectedStatusCode = StatusCode.OK,
        bool recordedMessages = false,
        bool recordedExceptions = false)
    {
        Assert.NotNull(activity);
        Assert.NotNull(activity.Tags);

        Assert.True(activity.IsStopped, "The activity has not been stopped.");

        var expectedRpcMethod = $"OpenTelemetry.Instrumentation.GrpcCore.Tests.Foobar/{expectedMethodName}";
        var expectedResponseStatusCode = GrpcTagHelper.GetGrpcStatusCodeName((int)expectedStatusCode);

        Assert.Equal(expectedRpcMethod, activity.DisplayName);

        // TagObjects contain non string values
        // Tags contains only string values
        Assert.Contains(activity.TagObjects, t => t.Key == SemanticConventions.AttributeRpcSystemName && (string?)t.Value == "grpc");
        Assert.DoesNotContain(activity.TagObjects, t => t.Key == SemanticConventions.AttributeRpcService);
        Assert.Contains(activity.TagObjects, t => t.Key == SemanticConventions.AttributeRpcMethod && (string?)t.Value == expectedRpcMethod);
        Assert.Contains(activity.TagObjects, t => t.Key == SemanticConventions.AttributeRpcStatusCode && (string?)t.Value == expectedResponseStatusCode);

        // Client spans treat every non-OK status as an error, whereas server spans only treat a
        // subset of status codes as errors.
        // See https://github.com/open-telemetry/semantic-conventions/blob/v1.45.0/docs/rpc/grpc.md
        var expectedStatus = activity.Kind == ActivityKind.Client
            ? GrpcTagHelper.ResolveSpanStatusForGrpcStatusCodeOnClient((int)expectedStatusCode)
            : GrpcTagHelper.ResolveSpanStatusForGrpcStatusCodeOnServer((int)expectedStatusCode);

        if (expectedStatus == ActivityStatusCode.Error)
        {
            // A failed span has error.type set to the status code name.
            Assert.Equal(ActivityStatusCode.Error, activity.Status);
            Assert.Contains(activity.TagObjects, t => t.Key == SemanticConventions.AttributeErrorType && (string?)t.Value == expectedResponseStatusCode);
        }
        else
        {
            Assert.NotEqual(ActivityStatusCode.Error, activity.Status);
            Assert.DoesNotContain(activity.TagObjects, t => t.Key == SemanticConventions.AttributeErrorType);
        }

        if (recordedMessages)
        {
            // all methods accept a request and return a single response
            Assert.NotNull(activity.Events);
            var requestMessage = activity.Events.FirstOrDefault(ae => ae.Name == nameof(FoobarRequest));
            var responseMessage = activity.Events.FirstOrDefault(ae => ae.Name == nameof(FoobarResponse));

            static void ValidateCommonEventAttributes(ActivityEvent activityEvent)
            {
                Assert.NotNull(activityEvent.Tags);
                Assert.Contains(activityEvent.Tags, t => t.Key == "name" && (string?)t.Value == "message");
                Assert.Contains(activityEvent.Tags, t => t.Key == SemanticConventions.AttributeMessageId && (int?)t.Value == 1);

                Assert.DoesNotContain(activityEvent.Tags, t => t.Key == SemanticConventions.AttributeMessageCompressedSize);
            }

            Assert.NotEqual(default, requestMessage);
            Assert.NotEqual(default, responseMessage);

            var isServer = activity.Kind == ActivityKind.Server;

            ValidateCommonEventAttributes(requestMessage);
            Assert.Contains(requestMessage.Tags, t => t.Key == SemanticConventions.AttributeMessageType && (string?)t.Value == (isServer ? "RECEIVED" : "SENT"));
            Assert.Contains(requestMessage.Tags, t => t.Key == SemanticConventions.AttributeMessageUncompressedSize && (int?)t.Value == FoobarService.DefaultRequestMessageSize);

            ValidateCommonEventAttributes(responseMessage);
            Assert.Contains(responseMessage.Tags, t => t.Key == SemanticConventions.AttributeMessageType && (string?)t.Value == (isServer ? "SENT" : "RECEIVED"));
            Assert.Contains(responseMessage.Tags, t => t.Key == SemanticConventions.AttributeMessageUncompressedSize && (int?)t.Value == FoobarService.DefaultResponseMessageSize);
        }

        if (recordedExceptions)
        {
            Assert.NotNull(activity.Events);
            Assert.Single(activity.Events, e => e.Name == SemanticConventions.AttributeExceptionEventName);

            var exceptionEvent = activity.Events.First(e => e.Name == SemanticConventions.AttributeExceptionEventName);
            Assert.NotNull(exceptionEvent.Tags);
            Assert.Contains(exceptionEvent.Tags, t => t.Key == SemanticConventions.AttributeExceptionType && (string?)t.Value == typeof(RpcException).FullName);
            Assert.Contains(exceptionEvent.Tags, t => t.Key == SemanticConventions.AttributeExceptionMessage);
            Assert.Contains(exceptionEvent.Tags, t => t.Key == SemanticConventions.AttributeExceptionStacktrace);
        }
    }

    /// <summary>
    /// Validates the server attributes of an activity.
    /// </summary>
    /// <param name="activity">The activity.</param>
    /// <param name="expectedServerAddress">The expected server address.</param>
    /// <param name="expectedServerPort">The expected server port, if any.</param>
    internal static void ValidateServerAttributes(Activity? activity, string expectedServerAddress, int? expectedServerPort)
    {
        Assert.NotNull(activity);
        Assert.Equal(expectedServerAddress, activity.GetTagItem(SemanticConventions.AttributeServerAddress));
        Assert.Equal(expectedServerPort, (int?)activity.GetTagItem(SemanticConventions.AttributeServerPort));
    }

    /// <summary>
    /// Validates that the sampler saw the RPC and server attributes, with the values of the activity.
    /// </summary>
    /// <param name="samplingParameters">The sampling parameters.</param>
    /// <param name="activity">The activity.</param>
    /// <param name="expectedMethodName">The expected gRPC method name.</param>
    /// <param name="expectedServerAddress">The expected server address.</param>
    /// <param name="expectedServerPort">The expected server port.</param>
    internal static void ValidateSamplingTags(
        SamplingParameters samplingParameters,
        Activity? activity,
        string expectedMethodName,
        string expectedServerAddress,
        int expectedServerPort)
    {
        Assert.NotNull(activity);
        Assert.NotNull(samplingParameters.Tags);

        var samplingTags = samplingParameters.Tags.ToDictionary(t => t.Key, t => t.Value);

        Assert.Equal("grpc", Assert.Contains(SemanticConventions.AttributeRpcSystemName, samplingTags));
        Assert.Equal($"OpenTelemetry.Instrumentation.GrpcCore.Tests.Foobar/{expectedMethodName}", Assert.Contains(SemanticConventions.AttributeRpcMethod, samplingTags));
        Assert.Equal(expectedServerAddress, Assert.Contains(SemanticConventions.AttributeServerAddress, samplingTags));
        Assert.Equal(expectedServerPort, (int?)Assert.Contains(SemanticConventions.AttributeServerPort, samplingTags));

        string[] keys =
        [
            SemanticConventions.AttributeRpcMethod,
            SemanticConventions.AttributeRpcSystemName,
            SemanticConventions.AttributeServerAddress,
            SemanticConventions.AttributeServerPort,
        ];

        foreach (var key in keys)
        {
            Assert.Equal(activity.GetTagItem(key), samplingTags[key]);
        }
    }

    /// <summary>
    /// Creates a tracer provider whose sampler captures the sampling parameters of the activities with the test tags.
    /// </summary>
    /// <param name="testTags">The test activity tags.</param>
    /// <param name="samplingParameters">The list to add the captured sampling parameters to.</param>
    /// <returns>The tracer provider.</returns>
    internal static TracerProvider CreateTracerProvider(TestActivityTags testTags, List<SamplingParameters> samplingParameters)
    {
        var testTagValue = testTags.Tags[TestActivityTags.ActivityIdentifierTag];
        var sampler = new TestSampler
        {
            SamplingAction = parameters =>
            {
                if (parameters.Tags?.Any(t => t.Key == TestActivityTags.ActivityIdentifierTag && Equals(t.Value, testTagValue)) == true)
                {
                    samplingParameters.Add(parameters);
                }

                return new SamplingResult(SamplingDecision.RecordAndSample);
            },
        };

        return Sdk.CreateTracerProviderBuilder()
            .SetSampler(sampler)
            .AddGrpcCoreInstrumentation()
            .Build();
    }

    /// <summary>
    /// Makes a blocking unary call through the client interceptor, without a server.
    /// </summary>
    /// <param name="host">The host of the call.</param>
    /// <param name="interceptorOptions">The interceptor options.</param>
    /// <returns>The activity of the call.</returns>
    private static Activity? MakeBlockingUnaryCall(string? host, ClientTracingInterceptorOptions interceptorOptions)
    {
        var testTags = new TestActivityTags();
        interceptorOptions.AdditionalTags = testTags.Tags;

        var interceptor = new ClientTracingInterceptor(interceptorOptions);
        var context = new ClientInterceptorContext<NonProtobufPayload, NonProtobufPayload>(
            NonProtobufGrpcTestHelpers.UnaryMethod,
            host,
            default);

        using var activityListener = new InterceptorActivityListener(testTags);

        interceptor.BlockingUnaryCall(new NonProtobufPayload(), context, static (request, _) => request);

        return activityListener.Activity;
    }

    /// <summary>
    /// Tests basic handler failure. Instructs the server to fail with resources exhausted and validates the created Activity.
    /// </summary>
    /// <param name="clientRequestFunc">The client request function.</param>
    /// <param name="expectedMethodName">The expected gRPC method name.</param>
    /// <param name="statusCode">The status code to use for the failure. Defaults to ResourceExhausted.</param>
    /// <param name="validateErrorDescription">if set to <c>true</c> [validate error description].</param>
    /// <param name="serverUriString">An alternate server URI string.</param>
    /// <returns>
    /// A Task.
    /// </returns>
    private static async Task TestHandlerFailure(
        Func<Foobar.FoobarClient, Metadata?, Task> clientRequestFunc,
        string expectedMethodName,
        StatusCode statusCode = StatusCode.ResourceExhausted,
        bool validateErrorDescription = true,
        string? serverUriString = null)
    {
        var testTags = new TestActivityTags();
        var interceptorOptions = new ClientTracingInterceptorOptions
        {
            Propagator = new TraceContextPropagator(),
            AdditionalTags = testTags.Tags,
            RecordException = true,
        };

        using var activityListener = new InterceptorActivityListener(testTags);

        using (var server = FoobarService.Start())
        {
            var client = FoobarService.ConstructRpcClient(
                serverUriString ?? server.Target,
                new ClientTracingInterceptor(interceptorOptions),
                [
                    new(FoobarService.RequestHeaderFailWithStatusCode, statusCode.ToString()),
                    new(FoobarService.RequestHeaderErrorDescription, "fubar"),
                ]);

            await Assert.ThrowsAsync<RpcException>(() => clientRequestFunc(client, null));
        }

        // Native gRPC can run the request stream continuation inline before completing
        // the response task. Yield while waiting so it can notify the response observer.
        using var timeout = new CancellationTokenSource();
        var stopped = activityListener.Stopped;
        Assert.Same(stopped, await Task.WhenAny(stopped, Task.Delay(TimeSpan.FromSeconds(5), timeout.Token)).ConfigureAwait(false));
        timeout.Cancel();
        var activity = await stopped.ConfigureAwait(false);
        ValidateCommonActivityTags(
            activity,
            expectedMethodName,
            statusCode,
            interceptorOptions.RecordMessageEvents,
            interceptorOptions.RecordException);

        if (validateErrorDescription)
        {
            Assert.NotNull(activity);
            Assert.Null(activity.StatusDescription);

            var exceptionEvent = Assert.Single(activity.Events, e => e.Name == SemanticConventions.AttributeExceptionEventName);
            var exceptionMessage = Assert.Single(exceptionEvent.Tags, t => t.Key == SemanticConventions.AttributeExceptionMessage);
            Assert.Contains("fubar", (string?)exceptionMessage.Value, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Tests for Activity cancellation when the handler is disposed before completing the RPC.
    /// </summary>
    /// <param name="clientRequestAction">The client request action.</param>
    /// <param name="expectedMethodName">The expected gRPC method name.</param>
    private void TestActivityIsCancelledWhenHandlerDisposed(
        Action<Foobar.FoobarClient> clientRequestAction,
        string expectedMethodName)
    {
        var testTags = new TestActivityTags();
        using var activityListener = new InterceptorActivityListener(testTags);

        using (var server = FoobarService.Start())
        {
            var clientInterceptorOptions = new ClientTracingInterceptorOptions
            {
                Propagator = new TraceContextPropagator(),
                AdditionalTags = testTags.Tags,
            };

            var client = FoobarService.ConstructRpcClient(server.Target, new ClientTracingInterceptor(clientInterceptorOptions));
            clientRequestAction(client);
        }

        // The activity is stopped asynchronously once the call is cancelled, so wait
        // for it to be stopped before validating to avoid reading it prematurely.
        Assert.True(
            SpinWait.SpinUntil(
                () => activityListener.Activity?.IsStopped == true,
                TimeSpan.FromSeconds(5)),
            "The activity was not stopped within the timeout.");

        ValidateCommonActivityTags(
            activityListener.Activity,
            expectedMethodName,
            StatusCode.Cancelled,
            false);
    }

    /// <summary>
    /// Tests basic handler success.
    /// </summary>
    /// <param name="clientRequestFunc">The client request function.</param>
    /// <param name="expectedMethodName">The expected gRPC method name.</param>
    /// <param name="additionalMetadata">The additional metadata, if any.</param>
    /// <returns>A Task.</returns>
    private async Task TestHandlerSuccess(
        Func<Foobar.FoobarClient, Metadata, Task> clientRequestFunc,
        string expectedMethodName,
        Metadata additionalMetadata)
    {
        var propagator = new MetadataTestPropagator();
        PropagationContext capturedPropagationContext = default;
        Metadata? capturedCarrier = null;
        var propagatorCalled = 0;
        var originalMetadataCount = additionalMetadata.Count;

        propagator.OnInject = (propagation, carrier, setter) =>
        {
            propagatorCalled++;
            capturedPropagationContext = propagation;
            capturedCarrier = (Metadata)carrier;

            // Make sure the original metadata make it through
            if (additionalMetadata != null)
            {
                Assert.Equal(capturedCarrier, additionalMetadata);
            }

            // Call the actual setter to ensure it updates the carrier.
            // It doesn't matter what we put in
            setter(capturedCarrier, "bar", "baz");
        };

        using var server = FoobarService.Start();
        var testTags = new TestActivityTags();
        var interceptorOptions = new ClientTracingInterceptorOptions
        {
            Propagator = propagator,
            RecordMessageEvents = true,
            AdditionalTags = testTags.Tags,
        };

        // No Activity parent
        using (var activityListener = new InterceptorActivityListener(testTags))
        {
            var client = FoobarService
                .ConstructRpcClient(server.Target, new ClientTracingInterceptor(interceptorOptions))
                .WithHost(server.Host);

            await clientRequestFunc(client, additionalMetadata).ConfigureAwait(false);

            Assert.Equal(default, Activity.Current);

            var activity = activityListener.Activity;

            // Propagator was called exactly once
            Assert.Equal(1, propagatorCalled);

            // The client tracing interceptor should create a copy of the original call headers before passing to the propagator.
            // Retries that sit above this interceptor rely on the original call metadata.
            // The propagator should not have mutated the original CallOption headers.
            Assert.Equal(originalMetadataCount, additionalMetadata.Count);

            // There was no parent activity, so these will be default
            Assert.NotEqual(default, capturedPropagationContext.ActivityContext.TraceId);
            Assert.NotEqual(default, capturedPropagationContext.ActivityContext.SpanId);
            Assert.NotNull(activity);
            Assert.Null(activity.Parent);
            Assert.Equal(activity.TraceId, capturedPropagationContext.ActivityContext.TraceId);
            Assert.Equal(activity.SpanId, capturedPropagationContext.ActivityContext.SpanId);

            // Sanity check a valid metadata injection setter.
            Assert.NotNull(capturedCarrier);
            Assert.NotEmpty(capturedCarrier);

            ValidateCommonActivityTags(
                activity,
                expectedMethodName,
                StatusCode.OK,
                interceptorOptions.RecordMessageEvents);

            Assert.Equal(default, activity.ParentSpanId);

            Assert.Contains(activity.TagObjects, t => t.Key == SemanticConventions.AttributeServerAddress && (string?)t.Value == server.HostName);
            Assert.Contains(activity.TagObjects, t => t.Key == SemanticConventions.AttributeServerPort && (int?)t.Value == server.Port);
        }

        propagatorCalled = 0;
        capturedPropagationContext = default;

        // Activity has a parent
        using (var activityListener = new InterceptorActivityListener(testTags))
        {
            using var parentActivity = new Activity("foo");
            parentActivity.SetIdFormat(ActivityIdFormat.W3C);
            parentActivity.Start();

            var client = FoobarService
                .ConstructRpcClient(server.Target, new ClientTracingInterceptor(interceptorOptions))
                .WithHost(server.Host);

            await clientRequestFunc(client, additionalMetadata).ConfigureAwait(false);

            Assert.Equal(parentActivity, Activity.Current);

            // Propagator was called exactly once
            Assert.Equal(1, propagatorCalled);

            // There was a parent activity, so these will have something in them.
            Assert.NotEqual(default, capturedPropagationContext.ActivityContext.TraceId);
            Assert.NotEqual(default, capturedPropagationContext.ActivityContext.SpanId);

            var activity = activityListener.Activity;

            ValidateCommonActivityTags(
                activity,
                expectedMethodName,
                StatusCode.OK,
                interceptorOptions.RecordMessageEvents);

            Assert.NotNull(activity);
            Assert.Equal(parentActivity.Id, activity.ParentId);
            Assert.Contains(activity.TagObjects, t => t.Key == SemanticConventions.AttributeServerAddress && (string?)t.Value == server.HostName);
            Assert.Contains(activity.TagObjects, t => t.Key == SemanticConventions.AttributeServerPort && (int?)t.Value == server.Port);

            if (DockerHelper.IsAvailable(DockerPlatform.Linux))
            {
                await WeaverTelemetryVerifier.VerifyAsync(
                    ([activity], []),
                    GrpcCoreInstrumentation.SemanticConventionsVersion,
                    weaver,
                    outputHelper,
                    [new("missing_attribute", "Attribute 'activityidentifier' does not exist in the registry.")]);
            }
        }
    }

    private sealed class MetadataTestPropagator : TestTextMapPropagator
    {
        public override ISet<string> Fields { get; } = new HashSet<string>(StringComparer.Ordinal) { "bar" };
    }
}

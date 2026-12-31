// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Diagnostics.Tracing;
using Grpc.Core;
using Grpc.Core.Interceptors;
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Tests;
using OpenTelemetry.Trace;
using StatusCode = Grpc.Core.StatusCode;

namespace OpenTelemetry.Instrumentation.GrpcCore.Tests;

/// <summary>
/// Grpc Core server interceptor tests.
/// </summary>
public class GrpcCoreServerInterceptorTests(WeaverFixture weaver, ITestOutputHelper outputHelper)
    : IClassFixture<WeaverFixture>
{
    /// <summary>
    /// Validates a successful UnaryServerHandler call.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task UnaryServerHandlerSuccess() =>
        await this.TestHandlerSuccess(FoobarService.MakeUnaryAsyncRequest, FoobarService.UnaryMethod);

    /// <summary>
    /// Validates a failed UnaryServerHandler call.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task UnaryServerHandlerFail() =>
        await TestHandlerFailure(FoobarService.MakeUnaryAsyncRequest, FoobarService.UnaryMethod);

    /// <summary>
    /// Validates a successful ClientStreamingServerHandler call.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task ClientStreamingServerHandlerSuccess() =>
        await this.TestHandlerSuccess(FoobarService.MakeClientStreamingRequest, FoobarService.ClientStreamingMethod);

    /// <summary>
    /// Validates a failed ClientStreamingServerHandler call.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task ClientStreamingServerHandlerFail() =>
        await TestHandlerFailure(FoobarService.MakeClientStreamingRequest, FoobarService.ClientStreamingMethod);

    /// <summary>
    /// Validates a successful ServerStreamingServerHandler call.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task ServerStreamingServerHandlerSuccess() =>
        await this.TestHandlerSuccess(FoobarService.MakeServerStreamingRequest, FoobarService.ServerStreamingMethod);

    /// <summary>
    /// Validates a failed ServerStreamingServerHandler call.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task ServerStreamingServerHandlerFail() =>
        await TestHandlerFailure(FoobarService.MakeServerStreamingRequest, FoobarService.ServerStreamingMethod);

    /// <summary>
    /// Validates a successful DuplexStreamingServerHandler call.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task DuplexStreamingServerHandlerSuccess() =>
        await this.TestHandlerSuccess(FoobarService.MakeDuplexStreamingRequest, FoobarService.DuplexStreamingMethod);

    /// <summary>
    /// Validates a failed DuplexStreamingServerHandler call.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task DuplexStreamingServerHandlerFail() =>
        await TestHandlerFailure(FoobarService.MakeDuplexStreamingRequest, FoobarService.DuplexStreamingMethod);

    /// <summary>
    /// Validates that non protobuf payloads do not abort server RPCs when
    /// message event recording is enabled.
    /// </summary>
    [Fact]
    public async Task UnaryServerHandlerWithNonProtobufPayloadDoesNotThrowWhenRecordingMessageEvents()
    {
        var testTags = new TestActivityTags();
        var interceptorOptions = new ServerTracingInterceptorOptions
        {
            Propagator = new TraceContextPropagator(),
            RecordMessageEvents = true,
            AdditionalTags = testTags.Tags,
        };

        static Task<NonProtobufPayload> HandleUnaryCall(NonProtobufPayload request, ServerCallContext context)
        {
            return Task.FromResult(new NonProtobufPayload());
        }

        var serviceDefinition = ServerServiceDefinition.CreateBuilder()
            .AddMethod(
                NonProtobufGrpcTestHelpers.UnaryMethod,
                HandleUnaryCall)
            .Build()
            .Intercept(new ServerTracingInterceptor(interceptorOptions));

        var server = new Server
        {
            Ports = { { "localhost", ServerPort.PickUnused, ServerCredentials.Insecure } },
            Services = { serviceDefinition },
        };

        server.Start();
        var serverUriString = $"dns:localhost:{server.Ports.Single().BoundPort}";

        try
        {
            using var activityListener = new InterceptorActivityListener(testTags);
            var channel = new Channel(serverUriString, ChannelCredentials.Insecure);

            try
            {
                var response = channel.CreateCallInvoker().BlockingUnaryCall(
                    NonProtobufGrpcTestHelpers.UnaryMethod,
                    null,
                    default,
                    new NonProtobufPayload());

                Assert.NotNull(response);

                var activity = activityListener.Activity;

                GrpcCoreClientInterceptorTests.ValidateCommonActivityTags(activity, FoobarService.UnaryMethod);

                Assert.Empty(activity!.Events);
            }
            finally
            {
                await channel.ShutdownAsync();
            }
        }
        finally
        {
            await server.ShutdownAsync();
        }
    }

    [Theory]
    [InlineData(FoobarService.UnaryMethod, StatusCode.Internal)]
    [InlineData(FoobarService.UnaryMethod, StatusCode.InvalidArgument)]
    [InlineData(FoobarService.ClientStreamingMethod, StatusCode.Internal)]
    [InlineData(FoobarService.ClientStreamingMethod, StatusCode.InvalidArgument)]
    [InlineData(FoobarService.ServerStreamingMethod, StatusCode.Internal)]
    [InlineData(FoobarService.ServerStreamingMethod, StatusCode.InvalidArgument)]
    [InlineData(FoobarService.DuplexStreamingMethod, StatusCode.Internal)]
    [InlineData(FoobarService.DuplexStreamingMethod, StatusCode.InvalidArgument)]
    public async Task ServerHandlerRecordsAssignedStatusOnNormalReturn(string method, StatusCode status)
    {
        Func<Foobar.FoobarClient, Metadata?, Task> invoke = method switch
        {
            FoobarService.UnaryMethod => FoobarService.MakeUnaryAsyncRequest,
            FoobarService.ClientStreamingMethod => FoobarService.MakeClientStreamingRequest,
            FoobarService.ServerStreamingMethod => FoobarService.MakeServerStreamingRequest,
            FoobarService.DuplexStreamingMethod => FoobarService.MakeDuplexStreamingRequest,
            _ => throw new ArgumentOutOfRangeException(nameof(method)),
        };

        await TestHandlerFailure(invoke, method, statusCode: status, returnWithStatus: true);
    }

    /// <summary>
    /// Validates that baggage extracted from the request headers is only
    /// visible to the RPC it was sent with and does not overwrite the baggage
    /// of the execution context the RPC was started in, which is shared by
    /// every RPC when a baggage holder exists there.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task UnaryServerHandlerDoesNotWriteExtractedBaggageIntoInheritedBaggageHolder()
    {
        // Start-up code which sets and clears baggage leaves an empty baggage
        // holder behind in the execution context the RPCs are started in.
        Baggage.SetBaggage("warm-up", "true");
        Baggage.ClearBaggage();

        var testTags = new TestActivityTags();
        var interceptorOptions = new ServerTracingInterceptorOptions
        {
            Propagator = new BaggagePropagator(),
            AdditionalTags = testTags.Tags,
        };

        var interceptor = new ServerTracingInterceptor(interceptorOptions);
        using var activityListener = new InterceptorActivityListener(testTags);

        string? tenantSeenByHandler = null;
        var response = await interceptor.UnaryServerHandler(
            FoobarService.DefaultRequestMessage,
            new TestServerCallContext([new Metadata.Entry("baggage", "tenant=from-the-caller")]),
            (request, context) =>
            {
                tenantSeenByHandler = Baggage.GetBaggage("tenant");
                return Task.FromResult(FoobarService.DefaultResponseMessage);
            });

        Assert.Same(FoobarService.DefaultResponseMessage, response);
        Assert.NotNull(activityListener.Activity);
        Assert.Equal("from-the-caller", tenantSeenByHandler);
        Assert.Null(Baggage.GetBaggage("tenant"));
    }

    [Fact]
    public async Task UnaryServerHandlerKeepsItsBaggageWhenTheRequestHasNoBaggage()
    {
        const string Key = "handler-value";
        var previous = Baggage.Current;
        Baggage.Current = default;
        try
        {
            // The newer SDK's isolated baggage flow deliberately hides a child's writes.
            await SetHandlerBaggageAsync();
            var expectedInHandler = Baggage.GetBaggage(Key);
            Baggage.ClearBaggage();

            var testTags = new TestActivityTags();
            var interceptor = new ServerTracingInterceptor(new ServerTracingInterceptorOptions
            {
                Propagator = new BaggagePropagator(),
                AdditionalTags = testTags.Tags,
            });
            using var listener = new InterceptorActivityListener(testTags);

            var request = new NonProtobufPayload();
            await interceptor.UnaryServerHandler(
                request,
                new TestServerCallContext([]),
                async (message, _) =>
                {
                    await SetHandlerBaggageAsync();
                    Assert.Equal(expectedInHandler, Baggage.GetBaggage(Key));
                    return message;
                });

            Assert.Null(Baggage.GetBaggage(Key));
            await interceptor.UnaryServerHandler(
                request,
                new TestServerCallContext([]),
                static (message, _) =>
                {
                    Assert.Null(Baggage.GetBaggage(Key));
                    return Task.FromResult(message);
                });
        }
        finally
        {
            Baggage.Current = previous;
        }

        static async Task SetHandlerBaggageAsync()
        {
            await Task.Yield();
            Baggage.SetBaggage(Key, "local");
        }
    }

    [Fact]
    public async Task UnaryServerHandlerUsesIncomingContextWithAnAmbientActivityAndBaggage()
    {
        using var ambient = new Activity("ambient").SetIdFormat(ActivityIdFormat.W3C).Start();
        var previousBaggage = Baggage.Current;
        Baggage.SetBaggage("origin", "ambient");
        try
        {
            var remote = new ActivityContext(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(), ActivityTraceFlags.Recorded);
            var headers = new Metadata { { "baggage", "origin=remote" } };
            new TraceContextPropagator().Inject(
                new PropagationContext(remote, default),
                headers,
                static (metadata, key, value) => metadata.Add(key, value));

            var testTags = new TestActivityTags();
            var interceptor = new ServerTracingInterceptor(new ServerTracingInterceptorOptions
            {
                Propagator = new CompositeTextMapPropagator([new TraceContextPropagator(), new BaggagePropagator()]),
                AdditionalTags = testTags.Tags,
            });
            using var listener = new InterceptorActivityListener(testTags);

            await interceptor.UnaryServerHandler(
                new NonProtobufPayload(),
                new TestServerCallContext(headers),
                (message, _) =>
                {
                    Assert.Equal("remote", Baggage.GetBaggage("origin"));
                    return Task.FromResult(message);
                });

            Assert.NotNull(listener.Activity);
            Assert.Equal(remote.TraceId, listener.Activity.TraceId);
            Assert.Equal(remote.SpanId, listener.Activity.ParentSpanId);
            Assert.Same(ambient, Activity.Current);
            Assert.Equal("ambient", Baggage.GetBaggage("origin"));
        }
        finally
        {
            Baggage.Current = previousBaggage;
        }
    }

    [Fact]
    public async Task UnaryServerHandlersForTheSameCallKeepTheirLocalParentAndBaggage()
    {
        var testTags = new TestActivityTags();
        var interceptor = new ServerTracingInterceptor(new ServerTracingInterceptorOptions
        {
            Propagator = new CompositeTextMapPropagator([new TraceContextPropagator(), new BaggagePropagator()]),
            AdditionalTags = testTags.Tags,
        });
        using var listener = new InterceptorActivityListener(testTags);
        var headers = new Metadata
        {
            { "traceparent", "00-0123456789abcdef0123456789abcdef-0123456789abcdef-01" },
            { "baggage", "origin=remote" },
        };

        await interceptor.UnaryServerHandler(
            new NonProtobufPayload(),
            new TestServerCallContext(headers),
            async (message, context) =>
            {
                var parent = Activity.Current;
                Assert.NotNull(parent);
                Baggage.SetBaggage("origin", "outer");
                var result = await interceptor.UnaryServerHandler(
                    message,
                    context,
                    static (nested, _) =>
                    {
                        Assert.Equal("outer", Baggage.GetBaggage("origin"));
                        return Task.FromResult(nested);
                    });

                Assert.NotNull(listener.Activity);
                Assert.Equal(parent.SpanId, listener.Activity.ParentSpanId);
                return result;
            });
    }

    /// <summary>
    /// Validates the name of the activity that a call starts for its method.
    /// </summary>
    /// <param name="method">The method name.</param>
    /// <param name="expectedOperationName">The expected activity name.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData(null, GrpcTagHelper.RpcSystemGrpc)]
    [InlineData("//Service/other", GrpcTagHelper.RpcSystemGrpc)]
    [InlineData("/Service/other/", GrpcTagHelper.RpcSystemGrpc)]
    [InlineData("/Service/other", "Service/other")]
    public async Task UnaryServerHandlerStartsActivityNamedForMethod(string? method, string expectedOperationName)
    {
        var testTags = new TestActivityTags();
        var interceptor = new ServerTracingInterceptor(new ServerTracingInterceptorOptions { AdditionalTags = testTags.Tags });

        using var activityListener = new InterceptorActivityListener(testTags);

        await interceptor.UnaryServerHandler(
            FoobarService.DefaultRequestMessage,
            new TestServerCallContext([], method),
            (request, context) => Task.FromResult(FoobarService.DefaultResponseMessage));

        var activity = activityListener.Activity;
        Assert.NotNull(activity);
        Assert.Equal(expectedOperationName, activity.OperationName);
    }

    /// <summary>
    /// Validates that baggage sent with one RPC is not visible to an RPC that
    /// is already in flight, or to RPCs that start afterwards, when a baggage
    /// holder exists in the execution context the RPCs are started in.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task UnaryServerHandlerDoesNotShareBaggageBetweenRpcs()
    {
        Baggage.SetBaggage("warm-up", "true");
        Baggage.ClearBaggage();

        var testTags = new TestActivityTags();
        var interceptor = new ServerTracingInterceptor(new ServerTracingInterceptorOptions
        {
            Propagator = new BaggagePropagator(),
            AdditionalTags = testTags.Tags,
        });

        using var activityListener = new InterceptorActivityListener(testTags);

        string? tenantSeenByLaterRpc = null;
        string? tenantSeenByInFlightRpcBefore = null;
        string? tenantSeenByInFlightRpcAfter = null;
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        // An RPC without baggage that is still running while the others are handled.
        var inFlight = interceptor.UnaryServerHandler(
            FoobarService.DefaultRequestMessage,
            new TestServerCallContext([]),
            async (request, context) =>
            {
                tenantSeenByInFlightRpcBefore = Baggage.GetBaggage("tenant");
                await release.Task;
                tenantSeenByInFlightRpcAfter = Baggage.GetBaggage("tenant");
                return FoobarService.DefaultResponseMessage;
            });

        await interceptor.UnaryServerHandler(
            FoobarService.DefaultRequestMessage,
            new TestServerCallContext([new Metadata.Entry("baggage", "tenant=attacker")]),
            (request, context) => Task.FromResult(FoobarService.DefaultResponseMessage));

        await interceptor.UnaryServerHandler(
            FoobarService.DefaultRequestMessage,
            new TestServerCallContext([new Metadata.Entry("baggage", "tenant=customer")]),
            (request, context) =>
            {
                tenantSeenByLaterRpc = Baggage.GetBaggage("tenant");
                return Task.FromResult(FoobarService.DefaultResponseMessage);
            });

        release.SetResult(true);
        await inFlight;

        Assert.Null(tenantSeenByInFlightRpcBefore);
        Assert.Null(tenantSeenByInFlightRpcAfter);
        Assert.Equal("customer", tenantSeenByLaterRpc);
    }

    /// <summary>
    /// Validates that the number of message events recorded for a streaming call
    /// is bounded, regardless of how many messages the client sends.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task ClientStreamingServerHandlerLimitsRecordedMessageEvents()
    {
        var testTags = new TestActivityTags();
        var interceptorOptions = new ServerTracingInterceptorOptions
        {
            Propagator = new TraceContextPropagator(),
            RecordMessageEvents = true,
            AdditionalTags = testTags.Tags,
        };

        using var server = FoobarService.Start(new ServerTracingInterceptor(interceptorOptions));
        using var activityListener = new InterceptorActivityListener(testTags);

        using var eventListener = new InMemoryEventListener(GrpcCoreInstrumentationEventSource.Log, EventLevel.Warning);

        var client = FoobarService.ConstructRpcClient(server.Target);
        var messageCount = RpcScope<FoobarRequest, FoobarResponse>.MaxMessageEvents * 2;

        using (var call = client.ClientStreaming(cancellationToken: TestContext.Current.CancellationToken))
        {
            for (var i = 0; i < messageCount; i++)
            {
#if NET
                await call.RequestStream.WriteAsync(FoobarService.DefaultRequestMessage, CancellationToken.None);
#else
                await call.RequestStream.WriteAsync(FoobarService.DefaultRequestMessage);
#endif
            }

            await call.RequestStream.CompleteAsync();
            _ = await call.ResponseAsync;
        }

        var activity = activityListener.Activity;

        GrpcCoreClientInterceptorTests.ValidateCommonActivityTags(activity, FoobarService.ClientStreamingMethod);

        // Only the first MaxMessageEvents messages are recorded, the rest are dropped.
        Assert.NotNull(activity);
        Assert.Equal(RpcScope<FoobarRequest, FoobarResponse>.MaxMessageEvents, activity.Events.Count());
        Assert.All(activity.Events, e => Assert.Equal(nameof(FoobarRequest), e.Name));

        // A single warning is logged however many messages are dropped. The event source is
        // shared, so ignore warnings logged for other calls by tests running in parallel.
        var logged = Assert.Single(
            eventListener.Events,
            e => e.EventId == 1 && ((string?)e.Payload?[0])?.EndsWith(FoobarService.ClientStreamingMethod, StringComparison.Ordinal) == true);
        Assert.Equal(EventLevel.Warning, logged.Level);
        Assert.Equal(RpcScope<FoobarRequest, FoobarResponse>.MaxMessageEvents, (int)logged.Payload![1]!);
    }

    /// <summary>
    /// Validates that the RPC and server attributes of a unary call are available to the sampler.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task UnaryServerHandlerProvidesSamplingTagsAtCreation()
    {
        var testTags = new TestActivityTags();
        var interceptor = new ServerTracingInterceptor(new ServerTracingInterceptorOptions { AdditionalTags = testTags.Tags });

        List<SamplingParameters> samplingParameters = [];
        using var tracerProvider = GrpcCoreClientInterceptorTests.CreateTracerProvider(testTags, samplingParameters);
        using var activityListener = new InterceptorActivityListener(testTags);

        await interceptor.UnaryServerHandler(
            FoobarService.DefaultRequestMessage,
            new TestServerCallContext([], host: "example.com:50051"),
            (request, context) => Task.FromResult(FoobarService.DefaultResponseMessage));

        GrpcCoreClientInterceptorTests.ValidateSamplingTags(Assert.Single(samplingParameters), activityListener.Activity, FoobarService.UnaryMethod, "example.com", 50051);
    }

    /// <summary>
    /// Validates the server attributes set from the host the client used to reach the server.
    /// </summary>
    /// <param name="host">The host the client used to reach the server.</param>
    /// <param name="expectedServerAddress">The expected server address.</param>
    /// <param name="expectedServerPort">The expected server port, if any.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData("example.com:80", "example.com", 80)]
    [InlineData("example.com", "example.com", null)]
    [InlineData("[2001:db8::1]:50051", "2001:db8::1", 50051)]
    public async Task UnaryServerHandlerSetsServerAttributesFromHost(string host, string expectedServerAddress, int? expectedServerPort)
    {
        var testTags = new TestActivityTags();
        var interceptor = new ServerTracingInterceptor(new ServerTracingInterceptorOptions { AdditionalTags = testTags.Tags });
        using var activityListener = new InterceptorActivityListener(testTags);

        await interceptor.UnaryServerHandler(
            FoobarService.DefaultRequestMessage,
            new TestServerCallContext([], host: host),
            (request, context) => Task.FromResult(FoobarService.DefaultResponseMessage));

        GrpcCoreClientInterceptorTests.ValidateServerAttributes(activityListener.Activity, expectedServerAddress, expectedServerPort);
    }

    /// <summary>
    /// Validates the network peer attributes set from the address of the client.
    /// </summary>
    /// <param name="peer">The address of the client.</param>
    /// <param name="expectedAddress">The expected network peer address, if any.</param>
    /// <param name="expectedPort">The expected network peer port, if any.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData("ipv4:10.1.2.80:65123", "10.1.2.80", 65123)]
    [InlineData("ipv6:[::1]:65123", "::1", 65123)]
    [InlineData("ipv6:[2001:db8::1]:65123", "2001:db8::1", 65123)]
    [InlineData("ipv6:[fe80::1%2514]:65123", "fe80::1%14", 65123)]
    [InlineData("ipv6:[fe80::1%2525]:65123", "fe80::1%25", 65123)]
    [InlineData("ipv4:203.0.113.7:0", "203.0.113.7", null)]
    [InlineData("unix:/tmp/my.sock", null, null)]
    [InlineData("unknown", null, null)]
    [InlineData(null, null, null)]
    public async Task UnaryServerHandlerSetsNetworkPeerAttributesFromPeer(string? peer, string? expectedAddress, int? expectedPort)
    {
        var testTags = new TestActivityTags();
        var interceptor = new ServerTracingInterceptor(new ServerTracingInterceptorOptions { AdditionalTags = testTags.Tags });
        using var activityListener = new InterceptorActivityListener(testTags);

        await interceptor.UnaryServerHandler(
            FoobarService.DefaultRequestMessage,
            new TestServerCallContext([], peer: peer),
            (request, context) => Task.FromResult(FoobarService.DefaultResponseMessage));

        var activity = activityListener.Activity;
        Assert.NotNull(activity);
        Assert.Equal(expectedAddress, activity.GetTagItem(SemanticConventions.AttributeNetworkPeerAddress));
        Assert.Equal(expectedPort, (int?)activity.GetTagItem(SemanticConventions.AttributeNetworkPeerPort));
    }

    /// <summary>
    /// A common method to test server interceptor handler failure.
    /// </summary>
    /// <param name="clientRequestFunc">The specific client request function.</param>
    /// <param name="expectedMethodName">The expected gRPC method name.</param>
    /// <param name="additionalMetadata">The additional metadata, if any.</param>
    /// <param name="statusCode">The failure status code sent by the server.</param>
    /// <param name="returnWithStatus">Whether the handler returns normally with the failure status.</param>
    /// <returns>A Task.</returns>
    private static async Task TestHandlerFailure(
        Func<Foobar.FoobarClient, Metadata?, Task> clientRequestFunc,
        string expectedMethodName,
        Metadata? additionalMetadata = null,
        StatusCode statusCode = StatusCode.ResourceExhausted,
        bool returnWithStatus = false)
    {
        // starts the server with the server interceptor
        var testTags = new TestActivityTags();
        var interceptorOptions = new ServerTracingInterceptorOptions { Propagator = new TraceContextPropagator(), AdditionalTags = testTags.Tags, RecordException = true };
        using var server = FoobarService.Start(new ServerTracingInterceptor(interceptorOptions));

        using var activityListener = new InterceptorActivityListener(testTags);
        var metadata = new Metadata
        {
            { "traceparent", FoobarService.DefaultTraceparentWithSampling },
            { FoobarService.RequestHeaderFailWithStatusCode, statusCode.ToString() },
            { FoobarService.RequestHeaderErrorDescription, "fubar" },
        };
        if (returnWithStatus)
        {
            metadata.Add(FoobarService.RequestHeaderReturnWithStatusCode, "true");
        }

        var client = FoobarService.ConstructRpcClient(server.Target, additionalMetadata: metadata);
        var exception = await Assert.ThrowsAsync<RpcException>(
            async () => await clientRequestFunc(client, additionalMetadata).ConfigureAwait(false));
        Assert.Equal(statusCode, exception.StatusCode);

        var activity = activityListener.Activity;

        GrpcCoreClientInterceptorTests.ValidateCommonActivityTags(
            activity,
            expectedMethodName,
            statusCode,
            interceptorOptions.RecordMessageEvents,
            recordedExceptions: !returnWithStatus);

        Assert.NotNull(activity);
        if (returnWithStatus)
        {
            Assert.Empty(activity.Events);
        }

        Assert.Equal(FoobarService.DefaultParentFromTraceparentHeader.SpanId, activity.ParentSpanId);
    }

    /// <summary>
    /// A common method to test server interceptor handler success.
    /// </summary>
    /// <param name="clientRequestFunc">The specific client request function.</param>
    /// <param name="expectedMethodName">The expected gRPC method name.</param>
    /// <param name="additionalMetadata">The additional metadata, if any.</param>
    /// <returns>A Task.</returns>
    private async Task TestHandlerSuccess(
        Func<Foobar.FoobarClient, Metadata?, Task> clientRequestFunc,
        string expectedMethodName,
        Metadata? additionalMetadata = null)
    {
        // starts the server with the server interceptor
        var testTags = new TestActivityTags();
        var interceptorOptions = new ServerTracingInterceptorOptions
        {
            Propagator = new TraceContextPropagator(),
            RecordMessageEvents = true,
            AdditionalTags = testTags.Tags,
        };

        using var server = FoobarService.Start(new ServerTracingInterceptor(interceptorOptions));

        // No parent Activity, no context from header
        using (var activityListener = new InterceptorActivityListener(testTags))
        {
            var client = FoobarService.ConstructRpcClient(server.Target);
            await clientRequestFunc(client, additionalMetadata);

            var activity = activityListener.Activity;

            GrpcCoreClientInterceptorTests.ValidateCommonActivityTags(
                activity,
                expectedMethodName,
                StatusCode.OK,
                interceptorOptions.RecordMessageEvents);

            Assert.NotNull(activity);
            Assert.Equal(default, activity.ParentSpanId);
        }

        // No parent Activity, context from header
        using (var activityListener = new InterceptorActivityListener(testTags))
        {
            var client = FoobarService.ConstructRpcClient(
                server.Target,
                additionalMetadata: [new Metadata.Entry("traceparent", FoobarService.DefaultTraceparentWithSampling)]);

            await clientRequestFunc(client, additionalMetadata).ConfigureAwait(false);

            var activity = activityListener.Activity;

            GrpcCoreClientInterceptorTests.ValidateCommonActivityTags(
                activity,
                expectedMethodName,
                StatusCode.OK,
                interceptorOptions.RecordMessageEvents);

            Assert.NotNull(activity);
            Assert.Equal(FoobarService.DefaultParentFromTraceparentHeader.SpanId, activity.ParentSpanId);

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
}

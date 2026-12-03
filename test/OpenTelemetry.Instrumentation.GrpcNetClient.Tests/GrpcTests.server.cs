// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

#if NET
using System.Diagnostics;
using System.Net;
using Greet;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Instrumentation.Grpc.Services.Tests;
using OpenTelemetry.Instrumentation.Grpc.Tests.GrpcTestHelpers;
using OpenTelemetry.Instrumentation.GrpcNetClient.Implementation;
using OpenTelemetry.Tests;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.Grpc.Tests;

public partial class GrpcTests : IAsyncLifetime
{
    private const string OperationNameHttpRequestIn = "Microsoft.AspNetCore.Hosting.HttpRequestIn";
    private const string OperationNameGrpcOut = "Grpc.Net.Client.GrpcOut";
    private const string OperationNameHttpOut = "System.Net.Http.HttpRequestOut";

    private readonly GrpcServer<GreeterService> server = new();

    public async ValueTask InitializeAsync() => await this.server.StartAsync();

    public async ValueTask DisposeAsync()
    {
        if (this.server != null)
        {
            await this.server.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("True")]
    [InlineData("False")]
    public async Task GrpcAspNetCoreInstrumentationAddsCorrectAttributes(string? enableGrpcAspNetCoreSupport)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OTEL_DOTNET_EXPERIMENTAL_ASPNETCORE_ENABLE_GRPC_INSTRUMENTATION"] = enableGrpcAspNetCoreSupport,
            })
            .Build();

        var exportedItems = new List<Activity>();
        using var tracerProviderBuilder = Sdk.CreateTracerProviderBuilder()
            .ConfigureServices(services => services.AddSingleton<IConfiguration>(configuration))
            .AddAspNetCoreInstrumentation()
            .AddInMemoryExporter(exportedItems)
            .Build();

        var clientLoopbackAddresses = new[]
        {
            IPAddress.Loopback.ToString(),
            IPAddress.IPv6Loopback.ToString(),
        };

        using var channel = GrpcChannel.ForAddress(this.server.Address);
        var client = new Greeter.GreeterClient(channel);
        var returnMsg = client.SayHello(new HelloRequest(), cancellationToken: TestContext.Current.CancellationToken).Message;

        Assert.NotNull(returnMsg);
        Assert.NotEmpty(returnMsg);

        WaitForExporterToReceiveItems(exportedItems, 1);

        var activity = Assert.Single(exportedItems);

        Assert.Equal(ActivityKind.Server, activity.Kind);

        var aspNetCoreSupportEnabled =
            enableGrpcAspNetCoreSupport != null &&
            string.Equals(enableGrpcAspNetCoreSupport, "true", StringComparison.OrdinalIgnoreCase);

        if (aspNetCoreSupportEnabled)
        {
            Assert.Equal("grpc", activity.GetTagValue(SemanticConventions.AttributeRpcSystemName));
            Assert.Equal("greet.Greeter/SayHello", activity.GetTagValue(SemanticConventions.AttributeRpcMethod));
            Assert.Equal("greet.Greeter/SayHello", activity.DisplayName);
            Assert.Contains(activity.GetTagValue(SemanticConventions.AttributeNetworkPeerAddress), clientLoopbackAddresses);
            Assert.NotEqual(0, Assert.IsType<int>(activity.GetTagValue(SemanticConventions.AttributeNetworkPeerPort)));
            Assert.Null(activity.GetTagValue(GrpcTagHelper.GrpcMethodTagName));
            Assert.Null(activity.GetTagValue(GrpcTagHelper.GrpcStatusCodeTagName));
            Assert.Equal("OK", activity.GetTagValue(SemanticConventions.AttributeRpcStatusCode));
        }
        else
        {
            Assert.Equal("POST /greet.Greeter/SayHello", activity.DisplayName);
            Assert.NotNull(activity.GetTagValue(GrpcTagHelper.GrpcMethodTagName));
            Assert.NotNull(activity.GetTagValue(GrpcTagHelper.GrpcStatusCodeTagName));
        }

        Assert.Equal(ActivityStatusCode.Unset, activity.Status);

        // The following are http.* attributes that are also included on the span for the gRPC invocation.
        Assert.Equal("localhost", activity.GetTagValue(SemanticConventions.AttributeServerAddress));
        Assert.Equal(this.server.Address.Port, activity.GetTagValue(SemanticConventions.AttributeServerPort));
        Assert.Equal("POST", activity.GetTagValue(SemanticConventions.AttributeHttpRequestMethod));
        Assert.Equal("http", activity.GetTagValue(SemanticConventions.AttributeUrlScheme));
        Assert.Equal("/greet.Greeter/SayHello", activity.GetTagValue(SemanticConventions.AttributeUrlPath));
        Assert.Equal("2", activity.GetTagValue(SemanticConventions.AttributeNetworkProtocolVersion));
        Assert.StartsWith("grpc-dotnet", activity.GetTagValue(SemanticConventions.AttributeUserAgentOriginal) as string);

        if (aspNetCoreSupportEnabled && DockerHelper.IsAvailable(DockerPlatform.Linux))
        {
            await WeaverTelemetryVerifier.VerifyAsync(
                (exportedItems, []),
                GrpcClientDiagnosticListener.SemanticConventionsVersion,
                weaver,
                outputHelper,
                cancellationToken: TestContext.Current.CancellationToken);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("True")]
    [InlineData("False")]
    public void GrpcAspNetCoreInstrumentationAddsCorrectAttributesWhenItCreatesNewActivity(string? enableGrpcAspNetCoreSupport)
    {
        try
        {
            // B3Propagator along with the headers passed to the client.SayHello ensure that the instrumentation creates a sibling activity
            Sdk.SetDefaultTextMapPropagator(new Extensions.Propagators.B3Propagator());
            var exportedItems = new List<Activity>();
            var configuration = new ConfigurationBuilder()
               .AddInMemoryCollection(new Dictionary<string, string?>
               {
                   ["OTEL_DOTNET_EXPERIMENTAL_ASPNETCORE_ENABLE_GRPC_INSTRUMENTATION"] = enableGrpcAspNetCoreSupport,
               })
               .Build();

            using var tracerProviderBuilder = Sdk.CreateTracerProviderBuilder()
                .ConfigureServices(services => services.AddSingleton<IConfiguration>(configuration))
                .AddAspNetCoreInstrumentation()
                .AddInMemoryExporter(exportedItems)
                .Build();

            var clientLoopbackAddresses = new[]
            {
                IPAddress.Loopback.ToString(),
                IPAddress.IPv6Loopback.ToString(),
            };

            using var channel = GrpcChannel.ForAddress(this.server.Address);
            var client = new Greeter.GreeterClient(channel);
            var headers = new Metadata
            {
                { "traceparent", "00-120dc44db5b736468afb112197b0dbd3-5dfbdf27ec544544-01" },
                { "x-b3-traceid", "120dc44db5b736468afb112197b0dbd3" },
                { "x-b3-spanid", "b0966f651b9e0126" },
                { "x-b3-sampled", "1" },
            };
            client.SayHello(new HelloRequest(), headers, cancellationToken: TestContext.Current.CancellationToken);

            WaitForExporterToReceiveItems(exportedItems, 1);

            var activity = Assert.Single(exportedItems);

            Assert.Equal(ActivityKind.Server, activity.Kind);

            if (enableGrpcAspNetCoreSupport != null && string.Equals(enableGrpcAspNetCoreSupport, "true", StringComparison.OrdinalIgnoreCase))
            {
                Assert.Equal("grpc", activity.GetTagValue(SemanticConventions.AttributeRpcSystemName));
                Assert.Equal("greet.Greeter/SayHello", activity.GetTagValue(SemanticConventions.AttributeRpcMethod));
                Assert.Equal("greet.Greeter/SayHello", activity.DisplayName);
                Assert.Contains(activity.GetTagValue(SemanticConventions.AttributeNetworkPeerAddress), clientLoopbackAddresses);
                Assert.NotEqual(0, Assert.IsType<int>(activity.GetTagValue(SemanticConventions.AttributeNetworkPeerPort)));
                Assert.Null(activity.GetTagValue(GrpcTagHelper.GrpcMethodTagName));
                Assert.Null(activity.GetTagValue(GrpcTagHelper.GrpcStatusCodeTagName));
                Assert.Equal("OK", activity.GetTagValue(SemanticConventions.AttributeRpcStatusCode));
            }
            else
            {
                Assert.Equal("POST /greet.Greeter/SayHello", activity.DisplayName);
                Assert.NotNull(activity.GetTagValue(GrpcTagHelper.GrpcMethodTagName));
                Assert.NotNull(activity.GetTagValue(GrpcTagHelper.GrpcStatusCodeTagName));
            }

            Assert.Equal(ActivityStatusCode.Unset, activity.Status);

            // The following are http.* attributes that are also included on the span for the gRPC invocation.
            Assert.Equal("localhost", activity.GetTagValue(SemanticConventions.AttributeServerAddress));
            Assert.Equal(this.server.Address.Port, activity.GetTagValue(SemanticConventions.AttributeServerPort));
            Assert.Equal("POST", activity.GetTagValue(SemanticConventions.AttributeHttpRequestMethod));
            Assert.Equal("http", activity.GetTagValue(SemanticConventions.AttributeUrlScheme));
            Assert.Equal("/greet.Greeter/SayHello", activity.GetTagValue(SemanticConventions.AttributeUrlPath));
            Assert.Equal("2", activity.GetTagValue(SemanticConventions.AttributeNetworkProtocolVersion));
            Assert.StartsWith("grpc-dotnet", activity.GetTagValue(SemanticConventions.AttributeUserAgentOriginal) as string);
        }
        finally
        {
            // Set the SDK to use the default propagator for other unit tests
            Sdk.SetDefaultTextMapPropagator(new CompositeTextMapPropagator([
                new TraceContextPropagator(),
                new BaggagePropagator(),
            ]));
        }
    }

    [Fact]
    public void GrpcAspNetCoreInstrumentationAddsRpcMethodForImplementedMethodWithTrailingSlash()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OTEL_DOTNET_EXPERIMENTAL_ASPNETCORE_ENABLE_GRPC_INSTRUMENTATION"] = "true",
            })
            .Build();

        var exportedItems = new List<Activity>();
        using var tracerProviderBuilder = Sdk.CreateTracerProviderBuilder()
            .ConfigureServices(services => services.AddSingleton<IConfiguration>(configuration))
            .AddAspNetCoreInstrumentation()
            .AddInMemoryExporter(exportedItems)
            .Build();

        // Routing ignores the trailing slash, but grpc-dotnet copies the request path into grpc.method.
        using var invoker = new HttpMessageInvoker(new SocketsHttpHandler());
        var handler = TestHttpMessageHandler.Create((request, cancellationToken) =>
        {
            request.RequestUri = new Uri(this.server.Address, request.RequestUri!.AbsolutePath + "/");
            return invoker.SendAsync(request, cancellationToken);
        });

        using var channel = GrpcChannel.ForAddress(this.server.Address, new GrpcChannelOptions { HttpHandler = handler });
        var client = new Greeter.GreeterClient(channel);
        client.SayHello(new HelloRequest(), cancellationToken: TestContext.Current.CancellationToken);

        WaitForExporterToReceiveItems(exportedItems, 1);

        var activity = Assert.Single(exportedItems);

        Assert.Equal(ActivityKind.Server, activity.Kind);
        Assert.Equal("greet.Greeter/SayHello", activity.DisplayName);
        Assert.Equal(ActivityStatusCode.Unset, activity.Status);
        Assert.Equal("greet.Greeter/SayHello", activity.GetTagValue(SemanticConventions.AttributeRpcMethod));
        Assert.Null(activity.GetTagValue(SemanticConventions.AttributeRpcMethodOriginal));
        Assert.Equal("OK", activity.GetTagValue(SemanticConventions.AttributeRpcStatusCode));
        Assert.Equal("/greet.Greeter/SayHello/", activity.GetTagValue(SemanticConventions.AttributeUrlPath));
    }

    [Theory]
    [InlineData("/grpc", "/grpc")]
    [InlineData("/{tenant}", "/t1")]
    public async Task GrpcAspNetCoreInstrumentationAddsRpcMethodForImplementedMethodInRouteGroup(string routeGroup, string pathPrefix)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OTEL_DOTNET_EXPERIMENTAL_ASPNETCORE_ENABLE_GRPC_INSTRUMENTATION"] = "true",
            })
            .Build();

        var exportedItems = new List<Activity>();
        using var tracerProviderBuilder = Sdk.CreateTracerProviderBuilder()
            .ConfigureServices(services => services.AddSingleton<IConfiguration>(configuration))
            .AddAspNetCoreInstrumentation()
            .AddInMemoryExporter(exportedItems)
            .Build();

        await using var routeGroupServer = new GrpcServer<GreeterService>(routeGroup: routeGroup);
        await routeGroupServer.StartAsync();

        using var invoker = new HttpMessageInvoker(new SocketsHttpHandler());
        var handler = TestHttpMessageHandler.Create((request, cancellationToken) =>
        {
            request.RequestUri = new Uri(routeGroupServer.Address, pathPrefix + request.RequestUri!.AbsolutePath);
            return invoker.SendAsync(request, cancellationToken);
        });

        using var channel = GrpcChannel.ForAddress(routeGroupServer.Address, new GrpcChannelOptions { HttpHandler = handler });
        var client = new Greeter.GreeterClient(channel);
        client.SayHello(new HelloRequest(), cancellationToken: TestContext.Current.CancellationToken);

        WaitForExporterToReceiveItems(exportedItems, 1);

        var activity = Assert.Single(exportedItems);

        Assert.Equal(ActivityKind.Server, activity.Kind);
        Assert.Equal("greet.Greeter/SayHello", activity.DisplayName);
        Assert.Equal(ActivityStatusCode.Unset, activity.Status);
        Assert.Equal("greet.Greeter/SayHello", activity.GetTagValue(SemanticConventions.AttributeRpcMethod));
        Assert.Null(activity.GetTagValue(SemanticConventions.AttributeRpcMethodOriginal));
        Assert.Equal("OK", activity.GetTagValue(SemanticConventions.AttributeRpcStatusCode));
        Assert.Equal(pathPrefix + "/greet.Greeter/SayHello", activity.GetTagValue(SemanticConventions.AttributeUrlPath));
    }

    [Fact]
    public void GrpcAspNetCoreInstrumentationAddsOtherRpcMethodForUnimplementedService()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OTEL_DOTNET_EXPERIMENTAL_ASPNETCORE_ENABLE_GRPC_INSTRUMENTATION"] = "true",
            })
            .Build();

        var exportedItems = new List<Activity>();
        using var tracerProviderBuilder = Sdk.CreateTracerProviderBuilder()
            .ConfigureServices(services => services.AddSingleton<IConfiguration>(configuration))
            .AddAspNetCoreInstrumentation()
            .AddInMemoryExporter(exportedItems)
            .Build();

        using var channel = GrpcChannel.ForAddress(this.server.Address);
        var client = new SecondGreeter.SecondGreeterClient(channel);
        var exception = Assert.Throws<RpcException>(() => client.SayHello(new HelloRequest(), cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(global::Grpc.Core.StatusCode.Unimplemented, exception.StatusCode);

        WaitForExporterToReceiveItems(exportedItems, 1);

        var activity = Assert.Single(exportedItems);

        Assert.Equal(ActivityKind.Server, activity.Kind);
        Assert.Equal("grpc", activity.DisplayName);
        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        Assert.Equal("grpc", activity.GetTagValue(SemanticConventions.AttributeRpcSystemName));
        Assert.Equal("_OTHER", activity.GetTagValue(SemanticConventions.AttributeRpcMethod));
        Assert.Equal("greet.SecondGreeter/SayHello", activity.GetTagValue(SemanticConventions.AttributeRpcMethodOriginal));
        Assert.Equal("UNIMPLEMENTED", activity.GetTagValue(SemanticConventions.AttributeRpcStatusCode));
        Assert.Contains("{unimplementedMethod", activity.GetTagValue(SemanticConventions.AttributeHttpRoute) as string);
    }

    [Fact]
    public async Task GrpcAspNetCoreInstrumentationAddsOtherRpcMethodForUnimplementedServiceWithPathBase()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OTEL_DOTNET_EXPERIMENTAL_ASPNETCORE_ENABLE_GRPC_INSTRUMENTATION"] = "true",
            })
            .Build();

        var exportedItems = new List<Activity>();
        using var tracerProviderBuilder = Sdk.CreateTracerProviderBuilder()
            .ConfigureServices(services => services.AddSingleton<IConfiguration>(configuration))
            .AddAspNetCoreInstrumentation()
            .AddInMemoryExporter(exportedItems)
            .Build();

        await using var pathBaseServer = new GrpcServer<GreeterService>("/grpc");
        await pathBaseServer.StartAsync();

        // UsePathBase restores Request.Path before the server span stops.
        using var invoker = new HttpMessageInvoker(new SocketsHttpHandler());
        var handler = TestHttpMessageHandler.Create((request, cancellationToken) =>
        {
            request.RequestUri = new Uri(pathBaseServer.Address, "/grpc" + request.RequestUri!.AbsolutePath);
            return invoker.SendAsync(request, cancellationToken);
        });

        using var channel = GrpcChannel.ForAddress(pathBaseServer.Address, new GrpcChannelOptions { HttpHandler = handler });
        var client = new SecondGreeter.SecondGreeterClient(channel);
        var exception = Assert.Throws<RpcException>(() => client.SayHello(new HelloRequest(), cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(global::Grpc.Core.StatusCode.Unimplemented, exception.StatusCode);

        WaitForExporterToReceiveItems(exportedItems, 1);

        var activity = Assert.Single(exportedItems);

        Assert.Equal(ActivityKind.Server, activity.Kind);
        Assert.Equal("grpc", activity.DisplayName);
        Assert.Equal("_OTHER", activity.GetTagValue(SemanticConventions.AttributeRpcMethod));
        Assert.Equal("greet.SecondGreeter/SayHello", activity.GetTagValue(SemanticConventions.AttributeRpcMethodOriginal));
    }

    private static void WaitForExporterToReceiveItems(List<Activity> itemsReceived, int itemCount)
    {
        // We need to let End callback execute as it is executed AFTER response was returned.
        // In unit tests environment there may be a lot of parallel unit tests executed, so
        // giving some breathing room for the End callback to complete.
        var timeout = TimeSpan.FromSeconds(5);
        var satisfied = SpinWait.SpinUntil(
            () =>
            {
                Thread.Sleep(25);
                return itemsReceived.Count >= itemCount;
            },
            timeout);

        Assert.True(satisfied, $"{itemCount} item(s) not received within {timeout}.");
    }
}
#endif

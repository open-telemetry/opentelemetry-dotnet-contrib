// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using OpenTelemetry.Instrumentation.AspNetCore.Implementation;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.AspNetCore.Tests;

[Collection("AspNetCore")]
public class GrpcTests
{
    [Fact]
    public void OnStopActivityAddsGrpcAttributesForParsedMethodAndValidStatusCode()
    {
        // Arrange
        var listener = CreateListener();
        using var activity = CreateActivity("/package.Service/Method", "13");
        var context = CreateContext(IPAddress.Loopback, remotePort: 4317);

        // Act
        listener.OnStopActivity(activity, context);

        // Assert
        Assert.Equal("package.Service/Method", activity.DisplayName);
        Assert.Equal(ActivityStatusCode.Error, activity.Status);

        AssertTag(activity, GrpcTagHelper.GrpcMethodTagName, null);
        AssertTag(activity, GrpcTagHelper.GrpcStatusCodeTagName, null);
        AssertTag(activity, SemanticConventions.AttributeHttpResponseStatusCode, 200);

        AssertTag(activity, SemanticConventions.AttributeRpcSystemName, "grpc");
        AssertTag(activity, SemanticConventions.AttributeNetworkPeerAddress, null);
        AssertTag(activity, SemanticConventions.AttributeNetworkPeerPort, null);
        AssertTag(activity, SemanticConventions.AttributeRpcMethod, "package.Service/Method");
        AssertTag(activity, SemanticConventions.AttributeRpcMethodOriginal, null);
        AssertTag(activity, SemanticConventions.AttributeRpcStatusCode, "INTERNAL");
        AssertTag(activity, SemanticConventions.AttributeErrorType, "INTERNAL");
    }

    [Fact]
    public void OnStopActivityIgnoresEmptyGrpcMethodTag()
    {
        // Arrange
        var listener = CreateListener();
        using var activity = CreateActivity(string.Empty, "13");
        var context = CreateContext(IPAddress.Loopback, remotePort: 4317);

        // Act
        listener.OnStopActivity(activity, context);

        // Assert
        Assert.Equal("operation", activity.DisplayName);
        Assert.Equal(ActivityStatusCode.Unset, activity.Status);

        AssertTag(activity, GrpcTagHelper.GrpcMethodTagName, string.Empty);
        AssertTag(activity, GrpcTagHelper.GrpcStatusCodeTagName, "13");
        AssertTag(activity, SemanticConventions.AttributeRpcGrpcStatusCode, null);
        AssertTag(activity, SemanticConventions.AttributeRpcSystem, null);
    }

    [Fact]
    public void OnStopActivityDoesNotAddErrorTypeForSuccessfulGrpcStatusCode()
    {
        // Arrange
        var listener = CreateListener();
        using var activity = CreateActivity("/package.Service/Method", "0");
        var context = CreateContext(IPAddress.Loopback, remotePort: 4317);

        // Act
        listener.OnStopActivity(activity, context);

        // Assert
        Assert.Equal(ActivityStatusCode.Unset, activity.Status);

        AssertTag(activity, SemanticConventions.AttributeRpcStatusCode, "OK");
        AssertTag(activity, SemanticConventions.AttributeErrorType, null);
    }

    [Theory]
    [InlineData("/package.Service/Method/", "/package.Service/Method", null)]
    [InlineData("/grpc/package.Service/Method", "/grpc/package.Service/Method", null)]
    [InlineData("/t1/package.Service/Method", "/{tenant}/package.Service/Method", null)]
    [InlineData("/package.Service/method", "/package.Service/Method", "package.Service/method")]
    [InlineData("/t1/package.service/method/", "/{tenant}/package.Service/Method", "package.service/method")]
    public void OnStopActivityUsesRoutePatternOfImplementedMethod(
        string grpcMethod,
        string routePattern,
        string? expectedRpcMethodOriginal)
    {
        // Arrange
        var listener = CreateListener();
        using var activity = CreateActivity(grpcMethod, "0");
        var context = CreateContext(IPAddress.Loopback, remotePort: 4317);
        context.SetEndpoint(CreateEndpoint(routePattern));

        // Act
        listener.OnStopActivity(activity, context);

        // Assert
        Assert.Equal("package.Service/Method", activity.DisplayName);

        AssertTag(activity, GrpcTagHelper.GrpcMethodTagName, null);
        AssertTag(activity, SemanticConventions.AttributeRpcMethod, "package.Service/Method");
        AssertTag(activity, SemanticConventions.AttributeRpcMethodOriginal, expectedRpcMethodOriginal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{**catchAll}")]
    [InlineData("/package.Service/{method}")]
    public void OnStopActivityUsesGrpcMethodTagWhenRoutePatternIsNotGrpcMethod(string? routePattern)
    {
        // Arrange
        var listener = CreateListener();
        using var activity = CreateActivity("/package.Service/Method/", "0");
        var context = CreateContext(IPAddress.Loopback, remotePort: 4317);

        if (routePattern != null)
        {
            context.SetEndpoint(CreateEndpoint(routePattern));
        }

        // Act
        listener.OnStopActivity(activity, context);

        // Assert
        Assert.Equal("grpc", activity.DisplayName);

        AssertTag(activity, SemanticConventions.AttributeRpcMethod, "_OTHER");
        AssertTag(activity, SemanticConventions.AttributeRpcMethodOriginal, "package.Service/Method/");
    }

    [Theory]
    [InlineData("/com.myservice.EchoService/unknownMethod", "unknownMethod", "com.myservice.EchoService/unknownMethod")]
    [InlineData("/missing.Service/Method", "Method", "missing.Service/Method")]
    [InlineData("/com.myservice.EchoService/unknownMethod/", "unknownMethod", "com.myservice.EchoService/unknownMethod/")]
    [InlineData("/grpc/package.Service/Missing", "Missing", "package.Service/Missing")]
    [InlineData("/a/b/package.Service/Missing/", "Missing", "package.Service/Missing/")]
    public void OnStopActivityAddsGrpcAttributesForUnimplementedMethod(string path, string unimplementedMethod, string expectedRpcMethodOriginal)
    {
        // Arrange
        var listener = CreateListener();
        using var activity = new Activity("operation") { IsAllDataRequested = true };
        var context = CreateContext(IPAddress.Loopback, remotePort: 4317);
        context.Request.Path = path;
        context.Request.RouteValues["unimplementedMethod"] = unimplementedMethod;
        context.SetEndpoint(CreateEndpoint("{unimplementedService}/{unimplementedMethod:grpcunimplemented}"));
        context.Response.ContentType = "application/grpc";
        context.Response.Headers["grpc-status"] = "12";

        // Act
        listener.OnStopActivity(activity, context);

        // Assert
        Assert.Equal("grpc", activity.DisplayName);
        Assert.Equal(ActivityStatusCode.Error, activity.Status);

        AssertTag(activity, SemanticConventions.AttributeHttpResponseStatusCode, 200);

        AssertTag(activity, SemanticConventions.AttributeRpcSystemName, "grpc");
        AssertTag(activity, SemanticConventions.AttributeNetworkPeerAddress, null);
        AssertTag(activity, SemanticConventions.AttributeNetworkPeerPort, null);
        AssertTag(activity, SemanticConventions.AttributeRpcMethod, "_OTHER");
        AssertTag(activity, SemanticConventions.AttributeRpcMethodOriginal, expectedRpcMethodOriginal);
        AssertTag(activity, SemanticConventions.AttributeRpcStatusCode, "UNIMPLEMENTED");
        AssertTag(activity, SemanticConventions.AttributeErrorType, "UNIMPLEMENTED");
    }

    [Fact]
    public void OnStopActivityResolvesServerSpanStatusForUnimplementedMethod()
    {
        // Arrange
        var listener = CreateListener();
        using var activity = new Activity("operation") { IsAllDataRequested = true };
        var context = CreateContext(IPAddress.Loopback, remotePort: 4317);
        context.Request.Path = "/package.Service/Missing";
        context.Request.RouteValues["unimplementedMethod"] = "Missing";
        context.SetEndpoint(CreateEndpoint("{unimplementedService}/{unimplementedMethod:grpcunimplemented}"));
        context.Response.ContentType = "application/grpc";
        context.Response.Headers["grpc-status"] = "5";

        // Act
        listener.OnStopActivity(activity, context);

        // Assert
        Assert.Equal(ActivityStatusCode.Unset, activity.Status);

        AssertTag(activity, SemanticConventions.AttributeRpcMethod, "_OTHER");
        AssertTag(activity, SemanticConventions.AttributeRpcStatusCode, "NOT_FOUND");
        AssertTag(activity, SemanticConventions.AttributeErrorType, null);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("a")]
    public void OnStopActivityIgnoresUnimplementedMethodWithoutGrpcStatus(string? grpcStatus)
    {
        // Arrange
        var listener = CreateListener();
        using var activity = new Activity("operation") { IsAllDataRequested = true };
        var context = CreateContext(IPAddress.Loopback, remotePort: 4317);
        context.Request.Path = "/package.Service/Missing";
        context.Request.RouteValues["unimplementedMethod"] = "Missing";
        context.SetEndpoint(CreateEndpoint("{unimplementedService}/{unimplementedMethod:grpcunimplemented}"));
        context.Response.ContentType = "application/grpc";

        if (grpcStatus != null)
        {
            context.Response.Headers["grpc-status"] = grpcStatus;
        }

        // Act
        listener.OnStopActivity(activity, context);

        // Assert
        Assert.Equal("operation", activity.DisplayName);
        Assert.Equal(ActivityStatusCode.Unset, activity.Status);

        AssertTag(activity, SemanticConventions.AttributeRpcSystemName, null);
        AssertTag(activity, SemanticConventions.AttributeRpcMethod, null);
        AssertTag(activity, SemanticConventions.AttributeRpcMethodOriginal, null);
    }

    [Fact]
    public void OnStopActivityIgnoresGrpcStatusWithoutUnimplementedMethodRouteValue()
    {
        // Arrange
        var listener = CreateListener();
        using var activity = new Activity("operation") { IsAllDataRequested = true };
        var context = CreateContext(IPAddress.Loopback, remotePort: 4317);
        context.Request.Path = "/package.Service/Method";
        context.Response.ContentType = "application/grpc";
        context.Response.Headers["grpc-status"] = "12";

        // Act
        listener.OnStopActivity(activity, context);

        // Assert
        Assert.Equal("operation", activity.DisplayName);
        Assert.Equal(ActivityStatusCode.Unset, activity.Status);

        AssertTag(activity, SemanticConventions.AttributeRpcSystemName, null);
        AssertTag(activity, SemanticConventions.AttributeRpcMethod, null);
        AssertTag(activity, SemanticConventions.AttributeRpcMethodOriginal, null);
    }

    [Theory]
    [InlineData("{unimplementedMethod}")]
    [InlineData("{unimplementedMethod:alpha}")]
    public void OnStopActivityIgnoresUnimplementedMethodRouteValueWithoutGrpcUnimplementedConstraint(string routePattern)
    {
        // Arrange
        var listener = CreateListener();
        using var activity = new Activity("operation") { IsAllDataRequested = true };
        var context = CreateContext(IPAddress.Loopback, remotePort: 4317);
        context.Request.Path = "/Missing";
        context.Request.RouteValues["unimplementedMethod"] = "Missing";
        context.SetEndpoint(CreateEndpoint(routePattern));
        context.Response.ContentType = "application/grpc";
        context.Response.Headers["grpc-status"] = "12";

        // Act
        listener.OnStopActivity(activity, context);

        // Assert
        Assert.Equal("operation", activity.DisplayName);
        Assert.Equal(ActivityStatusCode.Unset, activity.Status);

        AssertTag(activity, SemanticConventions.AttributeRpcSystemName, null);
        AssertTag(activity, SemanticConventions.AttributeRpcMethod, null);
        AssertTag(activity, SemanticConventions.AttributeRpcMethodOriginal, null);
    }

    [Fact]
    public void OnStopActivityIgnoresUnimplementedMethodWhenGrpcSupportIsDisabled()
    {
        // Arrange
        var listener = new HttpInListener(new AspNetCoreTraceInstrumentationOptions());
        using var activity = new Activity("operation") { IsAllDataRequested = true };
        var context = CreateContext(IPAddress.Loopback, remotePort: 4317);
        context.Request.Path = "/package.Service/Missing";
        context.Request.RouteValues["unimplementedMethod"] = "Missing";
        context.SetEndpoint(CreateEndpoint("{unimplementedService}/{unimplementedMethod:grpcunimplemented}"));
        context.Response.ContentType = "application/grpc";
        context.Response.Headers["grpc-status"] = "12";

        // Act
        listener.OnStopActivity(activity, context);

        // Assert
        Assert.Equal("operation", activity.DisplayName);
        Assert.Equal(ActivityStatusCode.Unset, activity.Status);

        AssertTag(activity, SemanticConventions.AttributeRpcSystemName, null);
        AssertTag(activity, SemanticConventions.AttributeRpcMethod, null);
        AssertTag(activity, SemanticConventions.AttributeRpcMethodOriginal, null);
    }

    [Theory]
    [InlineData("application/grpc")]
    [InlineData("application/grpc+proto")]
    [InlineData("application/grpc-web")]
    [InlineData("application/grpc-web-text")]
    [InlineData("APPLICATION/GRPC")]
    public void OnStartActivitySetsNetworkPeerForGrpcRequest(string contentType)
    {
        Assert.SkipWhen(HttpInListener.Net11OrGreater, "ASP.NET Core 11+ sets network.peer.address and network.peer.port natively.");

        // Arrange
        var listener = CreateListener();
        using var activity = new Activity(HttpInListener.ActivityOperationName).Start();
        var context = CreateContext(IPAddress.Parse("10.1.2.80"), remotePort: 65123);
        context.Request.ContentType = contentType;

        // Act
        listener.OnStartActivity(activity, context);

        // Assert
        AssertTag(activity, SemanticConventions.AttributeNetworkPeerAddress, "10.1.2.80");
        AssertTag(activity, SemanticConventions.AttributeNetworkPeerPort, 65123);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("application/json")]
    public void OnStartActivityDoesNotSetNetworkPeerForNonGrpcRequest(string? contentType)
    {
        Assert.SkipWhen(HttpInListener.Net11OrGreater, "ASP.NET Core 11+ sets network.peer.address and network.peer.port natively.");

        // Arrange
        var listener = CreateListener();
        using var activity = new Activity(HttpInListener.ActivityOperationName).Start();
        var context = CreateContext(IPAddress.Parse("10.1.2.80"), remotePort: 65123);
        context.Request.ContentType = contentType;

        // Act
        listener.OnStartActivity(activity, context);

        // Assert
        AssertTag(activity, SemanticConventions.AttributeNetworkPeerAddress, null);
        AssertTag(activity, SemanticConventions.AttributeNetworkPeerPort, null);
    }

    [Fact]
    public void OnStartActivityDoesNotSetNetworkPeerWhenGrpcSupportIsDisabled()
    {
        Assert.SkipWhen(HttpInListener.Net11OrGreater, "ASP.NET Core 11+ sets network.peer.address and network.peer.port natively.");

        // Arrange
        var listener = new HttpInListener(new AspNetCoreTraceInstrumentationOptions());
        using var activity = new Activity(HttpInListener.ActivityOperationName).Start();
        var context = CreateContext(IPAddress.Parse("10.1.2.80"), remotePort: 65123);
        context.Request.ContentType = "application/grpc";

        // Act
        listener.OnStartActivity(activity, context);

        // Assert
        AssertTag(activity, SemanticConventions.AttributeNetworkPeerAddress, null);
        AssertTag(activity, SemanticConventions.AttributeNetworkPeerPort, null);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnStopActivityKeepsNetworkPeerFromStartWhenConnectionIsRewritten(bool unimplementedMethod)
    {
        Assert.SkipWhen(HttpInListener.Net11OrGreater, "ASP.NET Core 11+ sets network.peer.address and network.peer.port natively.");

        // Arrange
        var listener = CreateListener();
        using var activity = new Activity(HttpInListener.ActivityOperationName).Start();
        var context = CreateContext(IPAddress.Parse("10.1.2.80"), remotePort: 65123);
        context.Request.ContentType = "application/grpc";

        // Act
        listener.OnStartActivity(activity, context);

        // As ForwardedHeadersMiddleware does for "X-Forwarded-For: 203.0.113.7"
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
        context.Connection.RemotePort = 0;
        SetGrpcResponse(activity, context, unimplementedMethod);

        listener.OnStopActivity(activity, context);

        // Assert
        AssertTag(activity, SemanticConventions.AttributeRpcSystemName, "grpc");
        AssertTag(activity, SemanticConventions.AttributeNetworkPeerAddress, "10.1.2.80");
        AssertTag(activity, SemanticConventions.AttributeNetworkPeerPort, 65123);
    }

    [Theory]
    [InlineData(null, 65123, null, null)]
    [InlineData("10.1.2.80", 0, "10.1.2.80", null)]
    [InlineData("::ffff:10.1.2.80", 65123, "::ffff:10.1.2.80", 65123)]
    [InlineData("fe80::1%14", 65123, "fe80::1%14", 65123)]
    public void OnStartActivitySetsNetworkPeerPortOnlyWithAddress(string? remoteIpAddress, int remotePort, string? expectedAddress, int? expectedPort)
    {
        Assert.SkipWhen(HttpInListener.Net11OrGreater, "ASP.NET Core 11+ sets network.peer.address and network.peer.port natively.");

        // Arrange
        var listener = CreateListener();
        using var activity = new Activity(HttpInListener.ActivityOperationName).Start();
        var context = CreateContext(remoteIpAddress is null ? null : IPAddress.Parse(remoteIpAddress), remotePort);
        context.Request.ContentType = "application/grpc";

        // Act
        listener.OnStartActivity(activity, context);
        SetGrpcResponse(activity, context, unimplementedMethod: false);
        listener.OnStopActivity(activity, context);

        // Assert
        AssertTag(activity, SemanticConventions.AttributeNetworkPeerAddress, expectedAddress);
        AssertTag(activity, SemanticConventions.AttributeNetworkPeerPort, expectedPort);
    }

    [Fact]
    public void OnStartActivitySetsNetworkPeerWhenAspNetCoreEmitsNativeTags()
    {
        Assert.SkipWhen(HttpInListener.Net11OrGreater, "ASP.NET Core 11+ sets network.peer.address and network.peer.port natively.");

        const string SwitchName = "Microsoft.AspNetCore.Hosting.SuppressActivityOpenTelemetryData";

        var wasConfigured = AppContext.TryGetSwitch(SwitchName, out var originalValue);
        AppContext.SetSwitch(SwitchName, false);

        try
        {
            // Arrange
            var listener = CreateListener();
            using var activity = new Activity(HttpInListener.ActivityOperationName).Start();
            var context = CreateContext(IPAddress.Parse("10.1.2.80"), remotePort: 65123);
            context.Request.ContentType = "application/grpc";

            // Act
            listener.OnStartActivity(activity, context);

            // Assert
            AssertTag(activity, SemanticConventions.AttributeNetworkPeerAddress, "10.1.2.80");
            AssertTag(activity, SemanticConventions.AttributeNetworkPeerPort, 65123);
        }
        finally
        {
            var resetValue = wasConfigured ? originalValue : Environment.Version.Major < 11;
            AppContext.SetSwitch(SwitchName, resetValue);
        }
    }

    [Fact]
    public void OnStartActivitySetsNetworkPeerWhenAspNetCoreNativeTagsAreSuppressed()
    {
        Assert.SkipUnless(HttpInListener.Net11OrGreater, "ASP.NET Core 10 and earlier never set network.peer.address and network.peer.port natively.");

        const string SwitchName = "Microsoft.AspNetCore.Hosting.SuppressActivityOpenTelemetryData";

        var wasConfigured = AppContext.TryGetSwitch(SwitchName, out var originalValue);
        AppContext.SetSwitch(SwitchName, true);

        try
        {
            // Arrange
            var listener = CreateListener();
            using var activity = new Activity(HttpInListener.ActivityOperationName).Start();
            var context = CreateContext(IPAddress.Parse("10.1.2.80"), remotePort: 65123);
            context.Request.ContentType = "application/grpc";

            // Act
            listener.OnStartActivity(activity, context);

            // Assert
            AssertTag(activity, SemanticConventions.AttributeNetworkPeerAddress, "10.1.2.80");
            AssertTag(activity, SemanticConventions.AttributeNetworkPeerPort, 65123);
        }
        finally
        {
            var resetValue = wasConfigured ? originalValue : Environment.Version.Major < 11;
            AppContext.SetSwitch(SwitchName, resetValue);
        }
    }

    [Fact]
    public void OnStopActivityDoesNotOverwriteNativeNetworkPeer()
    {
        Assert.SkipUnless(HttpInListener.Net11OrGreater, "ASP.NET Core 10 and earlier never set network.peer.address and network.peer.port natively.");

        // Arrange
        var listener = CreateListener();
        using var activity = new Activity(HttpInListener.ActivityOperationName).Start();
        var context = CreateContext(IPAddress.Parse("10.1.2.80"), remotePort: 65123);
        context.Request.ContentType = "application/grpc";

        // The values ASP.NET Core 11 sets when it creates the activity
        activity.SetTag(SemanticConventions.AttributeNetworkPeerAddress, "10.1.2.80");
        activity.SetTag(SemanticConventions.AttributeNetworkPeerPort, 65123);

        // Act
        listener.OnStartActivity(activity, context);

        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
        context.Connection.RemotePort = 0;
        SetGrpcResponse(activity, context, unimplementedMethod: false);

        listener.OnStopActivity(activity, context);

        // Assert
        AssertTag(activity, SemanticConventions.AttributeRpcSystemName, "grpc");
        AssertTag(activity, SemanticConventions.AttributeNetworkPeerAddress, "10.1.2.80");
        AssertTag(activity, SemanticConventions.AttributeNetworkPeerPort, 65123);
    }

    [Fact]
    public void OnStartActivitySetsNetworkPeerOnNewRootSpan()
    {
        // Arrange
        var activitySourceName = typeof(GrpcTests).FullName!;
        var exportedItems = new List<Activity>();
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource(activitySourceName)
            .AddInMemoryExporter(exportedItems)
            .Build();
        using var source = new ActivitySource(activitySourceName);

        var traceId = ActivityTraceId.CreateRandom();
        var spanId = ActivitySpanId.CreateRandom();
        var context = CreateContext(IPAddress.Parse("10.1.2.80"), remotePort: 65123);
        context.Request.ContentType = "application/grpc";
        context.Request.Headers.TraceParent = $"00-{traceId}-{spanId}-01";

        var listener = new HttpInListener(new AspNetCoreTraceInstrumentationOptions
        {
            EnableGrpcAspNetCoreSupport = true,
            EnableNewRootSpan = true,
        });

        using var frameworkActivity = source.CreateActivity(
            HttpInListener.ActivityOperationName,
            ActivityKind.Server,
            new ActivityContext(traceId, spanId, ActivityTraceFlags.Recorded, isRemote: true))!;
        frameworkActivity.Start();

        // Act
        listener.OnStartActivity(frameworkActivity, context);
        listener.OnStopActivity(Activity.Current!, context);
        frameworkActivity.Stop();

        // Assert
        var activity = Assert.Single(exportedItems);

        Assert.Null(activity.ParentId);
        AssertTag(activity, SemanticConventions.AttributeNetworkPeerAddress, "10.1.2.80");
        AssertTag(activity, SemanticConventions.AttributeNetworkPeerPort, 65123);
    }

    private static void AssertTag(Activity activity, string name, object? expected) =>
        Assert.Equal(expected, activity.GetTagValue(name));

    private static HttpInListener CreateListener() =>
        new(new AspNetCoreTraceInstrumentationOptions
        {
            EnableGrpcAspNetCoreSupport = true,
        });

    private static Activity CreateActivity(string grpcMethod, string grpcStatusCode)
    {
        var activity = new Activity("operation")
        {
            IsAllDataRequested = true,
        };

        activity.SetTag(GrpcTagHelper.GrpcMethodTagName, grpcMethod);
        activity.SetTag(GrpcTagHelper.GrpcStatusCodeTagName, grpcStatusCode);

        return activity;
    }

    private static void SetGrpcResponse(Activity activity, DefaultHttpContext context, bool unimplementedMethod)
    {
        context.Response.ContentType = "application/grpc";

        if (unimplementedMethod)
        {
            context.Request.Path = "/package.Service/Missing";
            context.Request.RouteValues["unimplementedMethod"] = "Missing";
            context.SetEndpoint(CreateEndpoint("{unimplementedService}/{unimplementedMethod:grpcunimplemented}"));
            context.Response.Headers["grpc-status"] = "12";
        }
        else
        {
            activity.SetTag(GrpcTagHelper.GrpcMethodTagName, "/package.Service/Method");
            activity.SetTag(GrpcTagHelper.GrpcStatusCodeTagName, "0");
        }
    }

    private static RouteEndpoint CreateEndpoint(string routePattern) =>
        new(_ => Task.CompletedTask, RoutePatternFactory.Parse(routePattern), order: 0, metadata: null, displayName: null);

    private static DefaultHttpContext CreateContext(IPAddress? remoteIpAddress, int remotePort)
    {
        var context = new DefaultHttpContext();

        context.Connection.RemoteIpAddress = remoteIpAddress;
        context.Connection.RemotePort = remotePort;
        context.Request.Protocol = "HTTP/2";
        context.Response.StatusCode = StatusCodes.Status200OK;

        return context;
    }
}

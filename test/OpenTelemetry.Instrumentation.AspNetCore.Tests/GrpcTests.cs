// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Instrumentation.AspNetCore.Implementation;
using OpenTelemetry.Internal;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.AspNetCore.Tests;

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
        AssertTag(activity, SemanticConventions.AttributeNetworkPeerAddress, "127.0.0.1");
        AssertTag(activity, SemanticConventions.AttributeNetworkPeerPort, 4317);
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
        AssertTag(activity, SemanticConventions.AttributeNetworkPeerAddress, "127.0.0.1");
        AssertTag(activity, SemanticConventions.AttributeNetworkPeerPort, 4317);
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
    [InlineData("0", "OK", null)]
    [InlineData("13", "INTERNAL", "INTERNAL")]
    [InlineData("16", "UNAUTHENTICATED", null)]
    [InlineData("17", "17", "17")]
    public void OnStopEventRecordsRpcServerCallDurationForGrpcStatusCode(string grpcStatusCode, string expectedStatusCode, string? expectedErrorType)
    {
        // Arrange
        using var activity = CreateActivity("/package.Service/Method", grpcStatusCode);

        // Act
        var metricPoint = Assert.Single(RecordStopEvents(activity));

        // Assert
        var expectedTags = new Dictionary<string, object?>
        {
            [SemanticConventions.AttributeRpcSystemName] = "grpc",
            [SemanticConventions.AttributeRpcMethod] = "package.Service/Method",
            [SemanticConventions.AttributeRpcStatusCode] = expectedStatusCode,
        };

        if (expectedErrorType != null)
        {
            expectedTags[SemanticConventions.AttributeErrorType] = expectedErrorType;
        }

        Assert.Equal(expectedTags, GetTags(metricPoint));
        Assert.Equal(1, metricPoint.GetHistogramCount());
    }

    [Theory]
    [InlineData("/com.example.ExampleService/exampleMethod", "com.example.ExampleService/exampleMethod")]
    [InlineData("/EchoService/Echo", "EchoService/Echo")]
    [InlineData("/other", "_OTHER")]
    public void OnStopEventRecordsRpcMethodFromGrpcMethod(string grpcMethod, string expectedRpcMethod)
    {
        // Arrange
        using var activity = CreateActivity(grpcMethod, "0");

        // Act
        var metricPoint = Assert.Single(RecordStopEvents(activity));

        // Assert
        Assert.Equal(expectedRpcMethod, GetTags(metricPoint)[SemanticConventions.AttributeRpcMethod]);
    }

    [Theory]
    [InlineData("0", "OK", null)]
    [InlineData("13", "INTERNAL", "INTERNAL")]
    [InlineData("16", "UNAUTHENTICATED", null)]
    [InlineData("17", "17", "17")]
    public void OnStopEventRecordsRpcServerCallDurationAfterHttpInListenerMappedTags(
        string grpcStatusCode,
        string expectedStatusCode,
        string? expectedErrorType)
    {
        // Arrange
        using var activity = CreateActivity("/package.Service/Method", grpcStatusCode);

        var listener = new HttpInListener(new AspNetCoreTraceInstrumentationOptions
        {
            EnableGrpcAspNetCoreSupport = true,
            EnrichWithHttpResponse = (activity, response) =>
                activity.SetTag(SemanticConventions.AttributeErrorType, "System.TimeoutException"),
        });

        // The trace listener runs first when it subscribed last.
        listener.OnStopActivity(activity, CreateContext(IPAddress.Loopback, remotePort: 4317));
        Assert.Null(activity.GetTagValue(GrpcTagHelper.GrpcMethodTagName));
        Assert.Null(activity.GetTagValue(GrpcTagHelper.GrpcStatusCodeTagName));
        Assert.Equal("System.TimeoutException", activity.GetTagValue(SemanticConventions.AttributeErrorType));

        // Act
        var metricPoint = Assert.Single(RecordStopEvents(activity));

        // Assert
        var expectedTags = new Dictionary<string, object?>
        {
            [SemanticConventions.AttributeRpcSystemName] = "grpc",
            [SemanticConventions.AttributeRpcMethod] = "package.Service/Method",
            [SemanticConventions.AttributeRpcStatusCode] = expectedStatusCode,
        };

        if (expectedErrorType != null)
        {
            expectedTags[SemanticConventions.AttributeErrorType] = expectedErrorType;
        }

        Assert.Equal(expectedTags, GetTags(metricPoint));
    }

    [Fact]
    public void OnStopEventRecordsRpcServerCallDurationFromHttpActivityFeature()
    {
        // Arrange
        using var activity = CreateActivity("/package.Service/Method", "0");

        using var current = CreateActivity("/package.Service/Other", "0");
        current.Start();

        // Act
        var metricPoint = Assert.Single(RecordStopEvents(activity));

        // Assert
        Assert.Equal("package.Service/Method", GetTags(metricPoint)[SemanticConventions.AttributeRpcMethod]);
    }

    [Fact]
    public void OnStopEventRecordsActivityDuration()
    {
        // Arrange
        using var activity = CreateActivity("/package.Service/Method", "0");

        var startTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        activity.SetStartTime(startTime);
        activity.SetEndTime(startTime.AddMilliseconds(250));

        // Act
        var metricPoint = Assert.Single(RecordStopEvents(activity));

        // Assert
        Assert.Equal(1, metricPoint.GetHistogramCount());
        Assert.Equal(0.25, metricPoint.GetHistogramSum());
    }

    [Fact]
    public void OnStopEventRecordsRpcServerCallDurationWhenActivityIsNotSampled()
    {
        // Arrange
        using var activity = CreateActivity("/package.Service/Method", "0");
        activity.IsAllDataRequested = false;

        // Act
        var metricPoint = Assert.Single(RecordStopEvents(activity));

        // Assert
        Assert.Equal(1, metricPoint.GetHistogramCount());
    }

    [Theory]
    [InlineData(null, "0")]
    [InlineData("/package.Service/Method", null)]
    [InlineData("/package.Service/Method", "-1")]
    [InlineData("/package.Service/Method", "abc")]
    public void OnStopEventDoesNotRecordRpcServerCallDurationWithoutGrpcMethodAndStatusCode(string? grpcMethod, string? grpcStatusCode)
    {
        // Arrange
        using var activity = CreateActivity(grpcMethod, grpcStatusCode);
        using var recorded = CreateActivity("/package.Service/Method", "0");

        // Act
        var metricPoints = RecordStopEvents(activity, recorded);

        // Assert
        var metricPoint = Assert.Single(metricPoints);
        Assert.Equal(1, metricPoint.GetHistogramCount());
        Assert.Equal("OK", GetTags(metricPoint)[SemanticConventions.AttributeRpcStatusCode]);
    }

    [Fact]
    public void OnStopEventDoesNotRecordRpcServerCallDurationWithoutRpcStatusCode()
    {
        // Arrange
        using var activity = CreateActivity("/package.Service/Method", "abc");

        CreateListener().OnStopActivity(activity, CreateContext(IPAddress.Loopback, remotePort: 4317));
        Assert.Equal("package.Service/Method", activity.GetTagValue(SemanticConventions.AttributeRpcMethod));
        Assert.Null(activity.GetTagValue(SemanticConventions.AttributeRpcStatusCode));

        using var recorded = CreateActivity("/package.Service/Method", "0");

        // Act
        var metricPoints = RecordStopEvents(activity, recorded);

        // Assert
        var metricPoint = Assert.Single(metricPoints);
        Assert.Equal(1, metricPoint.GetHistogramCount());
        Assert.Equal("OK", GetTags(metricPoint)[SemanticConventions.AttributeRpcStatusCode]);
    }

    [Fact]
    public void OnStopEventDoesNotRecordRpcServerCallDurationWithoutGrpcRpcSystemName()
    {
        // Arrange
        using var activity = CreateActivity(null, null);
        activity.SetTag(SemanticConventions.AttributeRpcSystemName, "jsonrpc");
        activity.SetTag(SemanticConventions.AttributeRpcMethod, "package.Service/Method");
        activity.SetTag(SemanticConventions.AttributeRpcStatusCode, "OK");

        using var recorded = CreateActivity("/package.Service/Method", "0");

        // Act
        var metricPoints = RecordStopEvents(activity, recorded);

        // Assert
        var metricPoint = Assert.Single(metricPoints);
        Assert.Equal(1, metricPoint.GetHistogramCount());
        Assert.Equal("OK", GetTags(metricPoint)[SemanticConventions.AttributeRpcStatusCode]);
    }

    [Fact]
    public void OnStopEventDoesNotRecordRpcServerCallDurationWithoutActiveInstrumentation()
    {
        // Arrange
        using var activity = CreateActivity("/package.Service/Method", "0");
        Assert.Single(RecordStopEvents(activity));

        var context = CreateContext(activity);
        var exportedItems = new List<Metric>();

        // Act
        using (Sdk.CreateMeterProviderBuilder()
            .AddMeter("OpenTelemetry.Instrumentation.AspNetCore")
            .AddInMemoryExporter(exportedItems)
            .Build())
        {
            new GrpcServerMetricsListener("Microsoft.AspNetCore").OnEventWritten(HttpInListener.OnStopEvent, context);
        }

        // Assert
        var metricPoints = new List<MetricPoint>();
        foreach (var metric in exportedItems.Where(metric => metric.Name == "rpc.server.call.duration"))
        {
            foreach (var metricPoint in metric.GetMetricPoints())
            {
                metricPoints.Add(metricPoint);
            }
        }

        Assert.Empty(metricPoints);
    }

    [Fact]
    public void RpcServerCallDurationMetricIsDefinedAsPerSpec()
    {
        // Arrange
        using var activity = CreateActivity("/package.Service/Method", "0");

        // Act
        var metric = Assert.Single(RecordStopEventsForMetrics(CreateContext(activity)));

        // Assert
        Assert.Equal("rpc.server.call.duration", metric.Name);
        Assert.Equal("s", metric.Unit);
        Assert.Equal("Measures the duration of an incoming gRPC call.", metric.Description);
        Assert.Equal(MetricType.Histogram, metric.MetricType);
        Assert.Equal("OpenTelemetry.Instrumentation.AspNetCore", metric.MeterName);
        Assert.Equal(typeof(AspNetCoreInstrumentation).Assembly.GetPackageVersion(), metric.MeterVersion);
        Assert.StartsWith("https://opentelemetry.io/schemas/", metric.MeterSchemaUrl, StringComparison.Ordinal);

        double[] expectedBounds =
        [
            0, 0.00001, 0.00005, 0.0001, 0.0003, 0.0006, 0.0008, 0.001, 0.002, 0.003, 0.004, 0.005, 0.006, 0.008, 0.01, 0.013, 0.016, 0.02, 0.025, 0.03, 0.04,
            0.05, 0.065, 0.08, 0.1, 0.13, 0.16, 0.2, 0.25, 0.3, 0.4, 0.5, 0.65, 0.8, 1, 2, 5, 10, 20, 50, 100, double.PositiveInfinity,
        ];

        var bounds = new List<double>();
        foreach (var metricPoint in metric.GetMetricPoints())
        {
            foreach (var bucket in metricPoint.GetHistogramBuckets())
            {
                bounds.Add(bucket.ExplicitBound);
            }
        }

        Assert.Equal(expectedBounds, bounds);
    }

    [Fact]
    public void OnStopEventRecordsOtherRpcMethodForUnimplementedMethod()
    {
        // Arrange
        using var activity = CreateActivity(null, null);
        var context = CreateUnimplementedMethodContext(activity, "/package.Service/Missing", "Missing", "{unimplementedService}/{unimplementedMethod:grpcunimplemented}", "12");

        // Act
        var metricPoint = Assert.Single(RecordStopEvents(context));

        // Assert
        var expectedTags = new Dictionary<string, object?>
        {
            [SemanticConventions.AttributeRpcSystemName] = "grpc",
            [SemanticConventions.AttributeRpcMethod] = "_OTHER",
            [SemanticConventions.AttributeRpcStatusCode] = "UNIMPLEMENTED",
            [SemanticConventions.AttributeErrorType] = "UNIMPLEMENTED",
        };

        Assert.Equal(expectedTags, GetTags(metricPoint));
        Assert.Equal(1, metricPoint.GetHistogramCount());
    }

    [Theory]
    [InlineData("/t1/package.service/method/", "/{tenant}/package.Service/Method", false)]
    [InlineData("/t1/package.service/method/", "/{tenant}/package.Service/Method", true)]
    [InlineData("/package.Service/Method/", "/package.Service/{method}", false)]
    public void OnStopEventRecordsRpcMethodOfSpan(string grpcMethod, string? routePattern, bool traceListenerRunsFirst)
    {
        // Arrange
        using var span = CreateActivity(grpcMethod, "13");
        CreateListener().OnStopActivity(span, CreateContext(span, routePattern));

        using var activity = CreateActivity(grpcMethod, "13");
        var context = CreateContext(activity, routePattern);

        if (traceListenerRunsFirst)
        {
            CreateListener().OnStopActivity(activity, context);
        }

        // Act
        var metricPoint = Assert.Single(RecordStopEvents(context));

        // Assert
        Assert.Equal(GetRpcTags(span), GetTags(metricPoint));
    }

    [Theory]
    [InlineData("/com.myservice.EchoService/unknownMethod", "unknownMethod", "12", true)]
    [InlineData("/package.Service/Missing", "Missing", "5", false)]
    public void OnStopEventRecordsRpcMethodOfSpanForUnimplementedMethod(
        string path,
        string unimplementedMethod,
        string grpcStatus,
        bool traceListenerRunsFirst)
    {
        // Arrange
        using var span = CreateActivity(null, null);
        CreateListener().OnStopActivity(span, CreateUnimplementedMethodContext(span, path, unimplementedMethod, "{unimplementedService}/{unimplementedMethod:grpcunimplemented}", grpcStatus));

        using var activity = CreateActivity(null, null);
        var context = CreateUnimplementedMethodContext(activity, path, unimplementedMethod, "{unimplementedService}/{unimplementedMethod:grpcunimplemented}", grpcStatus);

        if (traceListenerRunsFirst)
        {
            CreateListener().OnStopActivity(activity, context);
        }

        // Act
        var metricPoint = Assert.Single(RecordStopEvents(context));

        // Assert
        Assert.Equal(GetRpcTags(span), GetTags(metricPoint));
    }

    [Theory]
    [InlineData(null, "{unimplementedService}/{unimplementedMethod:grpcunimplemented}", "12", true)]
    [InlineData("Missing", "{unimplementedMethod:alpha}", "12", false)]
    public void OnStopEventDoesNotRecordRpcServerCallDurationWhenSpanHasNoRpcMethod(
        string? unimplementedMethod,
        string routePattern,
        string? grpcStatus,
        bool traceListenerRunsFirst)
    {
        // Arrange
        using var span = CreateActivity(null, null);
        CreateListener().OnStopActivity(span, CreateUnimplementedMethodContext(span, "/package.Service/Missing", unimplementedMethod, routePattern, grpcStatus));
        Assert.Null(span.GetTagValue(SemanticConventions.AttributeRpcMethod));

        using var activity = CreateActivity(null, null);
        var context = CreateUnimplementedMethodContext(activity, "/package.Service/Missing", unimplementedMethod, routePattern, grpcStatus);

        if (traceListenerRunsFirst)
        {
            CreateListener().OnStopActivity(activity, context);
        }

        using var recorded = CreateActivity("/package.Service/Method", "0");

        // Act
        var metricPoints = RecordStopEvents(context, CreateContext(recorded));

        // Assert
        var metricPoint = Assert.Single(metricPoints);
        Assert.Equal(1, metricPoint.GetHistogramCount());
        Assert.Equal("OK", GetTags(metricPoint)[SemanticConventions.AttributeRpcStatusCode]);
    }

    private static void AssertTag(Activity activity, string name, object? expected) =>
        Assert.Equal(expected, activity.GetTagValue(name));

    private static HttpInListener CreateListener() =>
        new(new AspNetCoreTraceInstrumentationOptions
        {
            EnableGrpcAspNetCoreSupport = true,
        });

    private static Activity CreateActivity(string? grpcMethod, string? grpcStatusCode)
    {
        var activity = new Activity("operation")
        {
            IsAllDataRequested = true,
        };

        activity.SetTag(GrpcTagHelper.GrpcMethodTagName, grpcMethod);
        activity.SetTag(GrpcTagHelper.GrpcStatusCodeTagName, grpcStatusCode);

        return activity;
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

    private static DefaultHttpContext CreateContext(Activity activity, string? routePattern = null)
    {
        var context = CreateContext(IPAddress.Loopback, remotePort: 4317);
        context.Features.Set<IHttpActivityFeature>(new HttpActivityFeature(activity));

        if (routePattern != null)
        {
            context.SetEndpoint(CreateEndpoint(routePattern));
        }

        return context;
    }

    private static DefaultHttpContext CreateUnimplementedMethodContext(
        Activity activity,
        string path,
        string? unimplementedMethod,
        string routePattern,
        string? grpcStatus)
    {
        var context = CreateContext(activity, routePattern);
        context.Request.Path = path;
        context.Response.ContentType = "application/grpc";

        if (unimplementedMethod != null)
        {
            context.Request.RouteValues["unimplementedMethod"] = unimplementedMethod;
        }

        if (grpcStatus != null)
        {
            context.Response.Headers["grpc-status"] = grpcStatus;
        }

        return context;
    }

    private static List<MetricPoint> RecordStopEvents(params Activity[] activities) =>
        RecordStopEvents([.. activities.Select(activity => CreateContext(activity))]);

    private static List<MetricPoint> RecordStopEvents(params HttpContext[] contexts)
    {
        var metricPoints = new List<MetricPoint>();

        foreach (var metric in RecordStopEventsForMetrics(contexts))
        {
            foreach (var metricPoint in metric.GetMetricPoints())
            {
                metricPoints.Add(metricPoint);
            }
        }

        return metricPoints;
    }

    private static List<Metric> RecordStopEventsForMetrics(params HttpContext[] contexts)
    {
        var exportedItems = new List<Metric>();

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OTEL_DOTNET_EXPERIMENTAL_ASPNETCORE_ENABLE_GRPC_INSTRUMENTATION"] = "true",
            })
            .Build();

        using (Sdk.CreateMeterProviderBuilder()
            .ConfigureServices(services => services.AddSingleton<IConfiguration>(configuration))
            .AddAspNetCoreInstrumentation()
            .AddInMemoryExporter(exportedItems)
            .Build())
        {
            var listener = new GrpcServerMetricsListener("Microsoft.AspNetCore");

            foreach (var context in contexts)
            {
                listener.OnEventWritten(HttpInListener.OnStopEvent, context);
            }
        }

        return [.. exportedItems.Where(metric => metric.Name == "rpc.server.call.duration")];
    }

    private static Dictionary<string, object?> GetTags(MetricPoint metricPoint)
    {
        var tags = new Dictionary<string, object?>();
        foreach (var tag in metricPoint.Tags)
        {
            tags.Add(tag.Key, tag.Value);
        }

        return tags;
    }

    private static Dictionary<string, object?> GetRpcTags(Activity span)
    {
        var tags = new Dictionary<string, object?>();
        foreach (var name in new[]
        {
            SemanticConventions.AttributeRpcSystemName,
            SemanticConventions.AttributeRpcMethod,
            SemanticConventions.AttributeRpcStatusCode,
            SemanticConventions.AttributeErrorType,
        })
        {
            if (span.GetTagItem(name) is { } value)
            {
                tags.Add(name, value);
            }
        }

        return tags;
    }

    private class HttpActivityFeature(Activity activity) : IHttpActivityFeature
    {
        public Activity Activity { get; set; } = activity;
    }
}

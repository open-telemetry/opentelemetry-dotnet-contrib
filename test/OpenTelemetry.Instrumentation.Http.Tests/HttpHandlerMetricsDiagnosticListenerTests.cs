// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
#if NETFRAMEWORK
using System.Net.Http;
#endif
using OpenTelemetry.Instrumentation.Http.Implementation;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.Http.Tests;

public class HttpHandlerMetricsDiagnosticListenerTests
{
    [Theory]
    [InlineData("http://example.com:8080/", 8080)]
    [InlineData("http://example.com/", 80)]
    [InlineData("https://example.com/", 443)]
    public void OnStopEventWrittenSetsServerPortTag(string url, int expectedPort)
    {
        var metricItems = new List<Metric>();

        using var meterProvider = Sdk.CreateMeterProviderBuilder()
            .AddMeter(HttpHandlerMetricsDiagnosticListener.Meter.Name)
            .AddInMemoryExporter(metricItems)
            .Build();

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(url));
        using var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Version = new Version(1, 1) };

        using var activity = new Activity("test").Start();

        var listener = new HttpHandlerMetricsDiagnosticListener("HttpHandlerDiagnosticListener");
        listener.OnEventWritten(HttpHandlerMetricsDiagnosticListener.OnStopEvent, new { Request = request, Response = response });

        meterProvider.Dispose();

        var metric = Assert.Single(metricItems, m => m.Name == "http.client.request.duration");

        var metricPoints = new List<MetricPoint>();
        foreach (var point in metric.GetMetricPoints())
        {
            metricPoints.Add(point);
        }

        var metricPoint = Assert.Single(metricPoints);

        var attributes = new Dictionary<string, object?>();
        foreach (var tag in metricPoint.Tags)
        {
            attributes[tag.Key] = tag.Value;
        }

        Assert.Equal(expectedPort, attributes[SemanticConventions.AttributeServerPort]);
    }

    [Fact]
    public void OnStopEventWrittenUsesHostAuthority()
    {
        var metricItems = new List<Metric>();
        using var meterProvider = Sdk.CreateMeterProviderBuilder()
            .AddMeter(HttpHandlerMetricsDiagnosticListener.Meter.Name)
            .AddInMemoryExporter(metricItems)
            .Build();

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("http://example.com/"));
        request.Headers.Host = "virtual.example:8080";
        using var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Version = new Version(1, 1) };
        using var activity = new Activity("test").Start();

        var listener = new HttpHandlerMetricsDiagnosticListener("HttpHandlerDiagnosticListener");
        listener.OnEventWritten(HttpHandlerMetricsDiagnosticListener.OnStopEvent, new { Request = request, Response = response });

        meterProvider.ForceFlush();

        var metric = Assert.Single(metricItems, item => item.Name == "http.client.request.duration");
        var points = new List<MetricPoint>();
        foreach (var metricPoint in metric.GetMetricPoints())
        {
            points.Add(metricPoint);
        }

        var point = Assert.Single(points);
        var attributes = new Dictionary<string, object?>();
        foreach (var tag in point.Tags)
        {
            attributes[tag.Key] = tag.Value;
        }

        Assert.Equal("virtual.example", attributes[SemanticConventions.AttributeServerAddress]);
        Assert.Equal(8080, attributes[SemanticConventions.AttributeServerPort]);
    }

#if NETFRAMEWORK
    [Fact]
    public void OnStartActivityUsesHostAuthority()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("http://example.com/"));
        request.Headers.Host = "virtual.example:8080";
        using var activity = new Activity("test").Start();
        activity.IsAllDataRequested = true;

        var listener = new HttpHandlerDiagnosticListener(new HttpClientTraceInstrumentationOptions());
        listener.OnStartActivity(activity, new { Request = request });

        Assert.Equal("virtual.example", activity.GetTagValue(SemanticConventions.AttributeServerAddress));
        Assert.Equal(8080, activity.GetTagValue(SemanticConventions.AttributeServerPort));
    }
#endif
}

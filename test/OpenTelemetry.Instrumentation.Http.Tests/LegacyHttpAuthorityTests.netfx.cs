// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

#if NETFRAMEWORK

using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net.Http;
using System.Reflection;
using System.Runtime.Versioning;
using OpenTelemetry.Instrumentation.Http.Implementation;
using OpenTelemetry.Trace;
using Xunit.Sdk;

namespace OpenTelemetry.Instrumentation.Http.Tests;

public class LegacyHttpAuthorityTests
{
    [Fact]
    public void DiagnosticListenersUseRequestUriAuthority()
    {
        // Both HTTP assemblies publish the same EventSource GUID and meter name.
        var testDomain = AppDomain.CreateDomain(nameof(LegacyHttpAuthorityTests), null, AppDomain.CurrentDomain.SetupInformation);
        try
        {
            testDomain.DoCallBack(VerifyInTestDomain);
            if (testDomain.GetData(nameof(VerifyInTestDomain)) is string failure)
            {
                Assert.Fail(failure);
            }
        }
        finally
        {
            AppDomain.Unload(testDomain);
        }
    }

    private static void VerifyInTestDomain()
    {
        try
        {
            VerifyLegacyAuthority();
        }
        catch (XunitException exception)
        {
            // xUnit assertion exceptions cannot cross application domains.
            AppDomain.CurrentDomain.SetData(nameof(VerifyInTestDomain), exception.ToString());
        }
    }

    private static void VerifyLegacyAuthority()
    {
        var frameworkAssembly = typeof(HttpClientTraceInstrumentationOptions).Assembly;
        var legacyPath = Path.Combine(AppContext.BaseDirectory, "netstandard2.0", "OpenTelemetry.Instrumentation.Http.dll");
        var legacyAssembly = Assembly.LoadFile(legacyPath);
        Assert.NotSame(frameworkAssembly, legacyAssembly);
        Assert.Equal(legacyPath, legacyAssembly.Location);
        Assert.Equal(".NETStandard,Version=v2.0", legacyAssembly.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName);

        var traceListenerType = legacyAssembly.GetType(typeof(HttpHandlerDiagnosticListener).FullName!, throwOnError: true)!;
        var traceOptionsType = legacyAssembly.GetType(typeof(HttpClientTraceInstrumentationOptions).FullName!, throwOnError: true)!;
        var traceListener = Activator.CreateInstance(traceListenerType, Activator.CreateInstance(traceOptionsType)!);
        var metricsListenerType = legacyAssembly.GetType(typeof(HttpHandlerMetricsDiagnosticListener).FullName!, throwOnError: true)!;
        using var meter = (Meter)metricsListenerType
            .GetField(nameof(HttpHandlerMetricsDiagnosticListener.Meter), BindingFlags.Static | BindingFlags.NonPublic)!
            .GetValue(null)!;

        var measurements = new List<KeyValuePair<string, object?>[]>();
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (ReferenceEquals(instrument.Meter, meter) && instrument.Name == "http.client.request.duration")
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meterListener.SetMeasurementEventCallback<double>((_, _, tags, _) => measurements.Add(tags.ToArray()));
        meterListener.Start();

        var requestAuthorities = new[]
        {
            ("http://origin.example:8081/resource", 8081),
            ("http://origin.example/resource", 80),
        };

        foreach (var (requestUrl, expectedPort) in requestAuthorities)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(requestUrl));
            request.Headers.Host = "virtual.example:8080";
            using var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Version = new Version(1, 1) };
            using var activity = new Activity("test").Start();
            activity.IsAllDataRequested = true;

            traceListenerType.GetMethod(nameof(HttpHandlerDiagnosticListener.OnStartActivity))!
                .Invoke(traceListener, [activity, new { Request = request }]);
            Assert.Equal("origin.example", activity.GetTagValue(SemanticConventions.AttributeServerAddress));
            Assert.Equal(expectedPort, activity.GetTagValue(SemanticConventions.AttributeServerPort));

            activity.Stop();
            metricsListenerType.GetMethod(nameof(HttpHandlerMetricsDiagnosticListener.OnStopEventWritten))!
                .Invoke(null, [activity, new { Request = request, Response = response }]);
            var tags = Assert.Single(measurements).ToDictionary(tag => tag.Key, tag => tag.Value);
            Assert.Equal("origin.example", tags[SemanticConventions.AttributeServerAddress]);
            Assert.Equal(expectedPort, tags[SemanticConventions.AttributeServerPort]);
            measurements.Clear();
        }
    }
}

#endif

// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Net.Http;
using System.Web.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Owin;
using Microsoft.Owin.Hosting;
using OpenTelemetry.Instrumentation.Owin.Implementation;
using OpenTelemetry.Metrics;
using OpenTelemetry.Tests;
using OpenTelemetry.Trace;
using Owin;

namespace OpenTelemetry.Instrumentation.Owin.Tests;

public class DiagnosticsMiddlewareTests : IDisposable
{
    private readonly Uri serviceBaseUri;
    private readonly IDisposable? listener;
    private readonly EventWaitHandle requestCompleteHandle = new(false, EventResetMode.AutoReset);

    public DiagnosticsMiddlewareTests()
    {
        var retryCount = 5;
        do
        {
            this.serviceBaseUri = new Uri($"http://localhost:{TcpPortProvider.GetOpenPort()}/");
            try
            {
                this.listener = WebApp.Start(
                    this.serviceBaseUri.ToString(),
                    appBuilder =>
                    {
                        appBuilder.Use(async (context, next) =>
                        {
                            try
                            {
                                await next();
                            }
                            finally
                            {
                                this.requestCompleteHandle?.Set();
                            }
                        });

                        appBuilder.UseOpenTelemetry();

                        appBuilder.Use((context, next) =>
                        {
                            if (context.Request.Path == new PathString("/exception"))
                            {
                                context.Response.StatusCode = 500;
                                throw new InvalidOperationException("Unhandled exception requested by caller.");
                            }

                            return next();
                        });

                        var config = new HttpConfiguration();
                        config.Routes.MapHttpRoute(
                            name: "DefaultApi",
                            routeTemplate: "api/{controller}/{id}",
                            defaults: new { id = RouteParameter.Optional });

                        appBuilder.UseWebApi(config);
                    });
                break;
            }
            catch
            {
                this.listener?.Dispose();
                this.listener = null;
                retryCount--;
            }
        }
        while (retryCount > 0);

        if (this.listener == null)
        {
            throw new InvalidOperationException("HttpListener could not be started.");
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"Listening on {this.serviceBaseUri}");
    }

    public void Dispose()
    {
        this.listener?.Dispose();
        this.requestCompleteHandle?.Dispose();
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, false, false, true)]
    [InlineData(true, false, false, true, true)]
    [InlineData(true, false, false, false, false, true)]
    [InlineData(true, false, false, false, false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, false, true, true)]
    [InlineData(true, true, false, false, false, true)]
    [InlineData(true, true, false, false, false, true, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(false, true, false, true)]
    [InlineData(false, true, false, true, true)]
    [InlineData(false, true, false, false, false, true)]
    [InlineData(false, true, false, false, false, true, true)]
    [InlineData(false, false)]
    public async Task OutgoingRequestInstrumentationTest(
        bool instrumentTraces,
        bool instrumentMetrics,
        bool filter = false,
        bool enrich = false,
        bool enrichmentException = false,
        bool generateRemoteException = false,
        bool recordException = false)
    {
        List<Activity> stoppedActivities = [];
        List<Metric> exportedMetrics = [];

        var builder = Sdk.CreateTracerProviderBuilder()
            .AddInMemoryExporter(stoppedActivities);
        var meterBuilder = Sdk.CreateMeterProviderBuilder()
            .AddInMemoryExporter(exportedMetrics);

        if (instrumentTraces)
        {
            builder
                .AddOwinInstrumentation(options =>
                {
                    if (enrich)
                    {
                        options.Enrich = enrichmentException
                            ? (_, _, _, _) => throw new Exception("Error while enriching activity")
                            : (activity, eventName, _, _) =>
                            {
                                switch (eventName)
                                {
                                    case OwinEnrichEventType.BeginRequest:
                                        activity.SetTag("client.beginrequest", nameof(OwinEnrichEventType.BeginRequest));
                                        break;
                                    case OwinEnrichEventType.EndRequest:
                                        activity.SetTag("client.endrequest", nameof(OwinEnrichEventType.EndRequest));
                                        break;
                                    default:
                                        break;
                                }
                            };
                    }

                    options.Filter = _ => !filter;
                    options.RecordException = recordException;
                });
        }

        if (instrumentMetrics)
        {
            meterBuilder.AddOwinInstrumentation();
        }

        using var tracerProvider = builder.Build();
        using var meterProvider = meterBuilder.Build();

        using var client = new HttpClient();
        client.DefaultRequestHeaders.UserAgent.Add(new("company.client", "1.2.3"));

        var requestUri = generateRemoteException
            ? new Uri($"{this.serviceBaseUri}exception")
            : new Uri($"{this.serviceBaseUri}api/test");

        this.requestCompleteHandle.Reset();

        using var response = await client.GetAsync(requestUri, TestContext.Current.CancellationToken);

        /* Note: This code will continue executing as soon as the response
        is available but Owin could still be working. We need to wait until
        Owin has finished to inspect the activity status. */

        Assert.True(this.requestCompleteHandle.WaitOne(3000));

        if (instrumentTraces)
        {
            if (!filter)
            {
                Assert.NotEmpty(stoppedActivities);
                var activity = Assert.Single(stoppedActivities);

                Assert.Equal("OpenTelemetry.Instrumentation.Owin.IncomingRequest", activity.OperationName);

                Assert.Equal("OpenTelemetry.Instrumentation.Owin", activity.Source.Name);
                Assert.NotNull(activity.Source.Version);
                Assert.NotEmpty(activity.Source.Version);
                Assert.StartsWith("https://opentelemetry.io/schemas/", activity.Source.TelemetrySchemaUrl);

                Assert.Equal(requestUri.Host, activity.TagObjects.FirstOrDefault(t => t.Key == SemanticConventions.AttributeServerAddress).Value);
                Assert.Equal(requestUri.Port, activity.TagObjects.FirstOrDefault(t => t.Key == SemanticConventions.AttributeServerPort).Value);
                Assert.Equal("GET", activity.TagObjects.FirstOrDefault(t => t.Key == SemanticConventions.AttributeHttpRequestMethod).Value);
                Assert.Equal("1.1", activity.TagObjects.FirstOrDefault(t => t.Key == SemanticConventions.AttributeNetworkProtocolVersion).Value);
                Assert.Equal(requestUri.AbsolutePath, activity.TagObjects.FirstOrDefault(t => t.Key == SemanticConventions.AttributeUrlPath).Value);
                Assert.Equal(generateRemoteException ? 500 : 200, activity.TagObjects.FirstOrDefault(t => t.Key == SemanticConventions.AttributeHttpResponseStatusCode).Value);
                Assert.Equal("company.client/1.2.3", activity.TagObjects.FirstOrDefault(t => t.Key == SemanticConventions.AttributeUserAgentOriginal).Value);

                if (generateRemoteException)
                {
                    Assert.Equal(ActivityStatusCode.Error, activity.Status);

                    if (recordException)
                    {
                        Assert.Contains(activity.Events, ae => ae.Name == SemanticConventions.AttributeExceptionEventName);
                    }
                }
                else
                {
                    Assert.Equal(ActivityStatusCode.Unset, activity.Status);
                }

                if (enrich && !enrichmentException)
                {
                    Assert.Equal(nameof(OwinEnrichEventType.BeginRequest), activity.TagObjects.Single(t => t.Key == "client.beginrequest").Value);
                    Assert.Equal(nameof(OwinEnrichEventType.EndRequest), activity.TagObjects.Single(t => t.Key == "client.endrequest").Value);
                }
            }
            else
            {
                Assert.Empty(stoppedActivities);
            }
        }
        else
        {
            Assert.Empty(stoppedActivities);
        }

        if (instrumentMetrics)
        {
            meterProvider.Dispose();
            var metric = exportedMetrics[0];
            var metricPoints = this.GetMetricPoints(metric);
            var metricPoint = Assert.Single(metricPoints);

            Assert.NotNull(metric.MeterVersion);
            Assert.NotEmpty(metric.MeterVersion);
            Assert.StartsWith("https://opentelemetry.io/schemas/", metric.MeterSchemaUrl);

            Assert.Equal(OwinInstrumentationMetrics.Meter.Name, metric.MeterName);
            Assert.Equal("http.server.request.duration", metric.Name);
            Assert.Equal(MetricType.Histogram, metric.MetricType);
            Assert.Equal(1, metricPoint.GetHistogramCount());
            Assert.Equal(generateRemoteException ? 4 : 3, metricPoint.Tags.Count);

            foreach (var tag in metricPoint.Tags)
            {
                switch (tag.Key)
                {
                    case SemanticConventions.AttributeErrorType:
                        Assert.Equal("System.InvalidOperationException", tag.Value);
                        break;
                    case SemanticConventions.AttributeHttpRequestMethod:
                        Assert.Equal("GET", tag.Value);
                        break;
                    case SemanticConventions.AttributeHttpScheme:
                        Assert.Equal(requestUri.Scheme, tag.Value);
                        break;
                    case SemanticConventions.AttributeHttpResponseStatusCode:
                        Assert.Equal(generateRemoteException ? 500 : 200, tag.Value);
                        break;
                    default:
                        break;
                }
            }
        }
        else
        {
            Assert.Empty(exportedMetrics);
        }

        if (instrumentMetrics && instrumentTraces && !filter)
        {
            var metric = Assert.Single(exportedMetrics);
            var activity = Assert.Single(stoppedActivities);
            var metricPoints = this.GetMetricPoints(metric);
            var metricPoint = Assert.Single(metricPoints);

            // metric value and span duration should match
            // https://github.com/open-telemetry/semantic-conventions/blob/v1.41.0/docs/http/http-metrics.md#metric-httpserverrequestduration
            Assert.Equal(activity.Duration.TotalSeconds, metricPoint.GetHistogramSum());
        }
    }

    [Fact]
    public async Task BeginRequestThrowsAfterActivityStarted_ActivityIsStopped()
    {
        var startedCount = 0;
        var stoppedCount = 0;

        // Force OwinInstrumentationActivitySource's static ctor to run before AddActivityListener,
        // so ShouldListenTo below doesn't reenter it mid-construction (which would see a not-yet-assigned
        // ActivitySource field and NRE) if this is the first test in the process to touch this type.
        var activitySourceName = OwinInstrumentationActivitySource.ActivitySource.Name;

        using ActivityListener listener = new()
        {
            ShouldListenTo = source => source.Name == activitySourceName,
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStarted = _ => Interlocked.Increment(ref startedCount),
            ActivityStopped = _ => Interlocked.Increment(ref stoppedCount),
        };
        ActivitySource.AddActivityListener(listener);

        OwinInstrumentationActivitySource.Options = null;

        try
        {
            OwinContext owinContext = new();
            owinContext.Request.Method = "GET";
            owinContext.Request.Scheme = "http";
            owinContext.Request.Path = new("/test");
            owinContext.Request.QueryString = QueryString.Empty;
            owinContext.Request.Headers["Host"] = "example.com:not-a-port";

            DiagnosticsMiddleware middleware = new(new DelegateMiddleware(_ => Task.CompletedTask));

            await Assert.ThrowsAsync<UriFormatException>(() => middleware.Invoke(owinContext));

            Assert.True(startedCount > 0);
            Assert.Equal(startedCount, stoppedCount);
        }
        finally
        {
            OwinInstrumentationActivitySource.Options = null;
        }
    }

    [Fact]
    public async Task BaggageIsNotSharedBetweenConcurrentRequests()
    {
        // Start-up code which uses baggage leaves a baggage holder behind in the
        // execution context the host is started in, which every request inherits.
        Baggage.SetBaggage("deployment.slot", "blue");

        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddOwinInstrumentation()
            .Build();

        string? userSeenByInFlightRequestBefore = null;
        string? userSeenByInFlightRequestAfter = null;
        string? userSeenByLaterRequest = null;
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        // A request that is still running while another one is handled.
        DiagnosticsMiddleware inFlightMiddleware = new(new DelegateMiddleware(async _ =>
        {
            userSeenByInFlightRequestBefore = Baggage.GetBaggage("enduser.id");
            await release.Task;
            userSeenByInFlightRequestAfter = Baggage.GetBaggage("enduser.id");
        }));

        var inFlight = inFlightMiddleware.Invoke(CreateOwinContextWithBaggage("enduser.id=alice"));

        DiagnosticsMiddleware laterMiddleware = new(new DelegateMiddleware(_ =>
        {
            userSeenByLaterRequest = Baggage.GetBaggage("enduser.id");
            return Task.CompletedTask;
        }));

        await laterMiddleware.Invoke(CreateOwinContextWithBaggage("enduser.id=bob"));

        release.SetResult(true);
        await inFlight;

        Assert.Equal("alice", userSeenByInFlightRequestBefore);
        Assert.Equal("alice", userSeenByInFlightRequestAfter);
        Assert.Equal("bob", userSeenByLaterRequest);

        // The baggage of the execution context the requests were started in is left alone.
        Assert.Equal("blue", Baggage.GetBaggage("deployment.slot"));
        Assert.Null(Baggage.GetBaggage("enduser.id"));
    }

    [Fact]
    public async Task BeginRequestThrowsAfterActivityStarted_InheritedBaggageIsNotCleared()
    {
        Baggage.SetBaggage("deployment.slot", "blue");

        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddOwinInstrumentation()
            .Build();

        var owinContext = CreateOwinContextWithBaggage("enduser.id=bob");
        owinContext.Request.Headers["Host"] = "example.com:not-a-port";

        DiagnosticsMiddleware middleware = new(new DelegateMiddleware(_ => Task.CompletedTask));

        await Assert.ThrowsAsync<UriFormatException>(() => middleware.Invoke(owinContext));

        Assert.Equal("blue", Baggage.GetBaggage("deployment.slot"));
        Assert.Null(Baggage.GetBaggage("enduser.id"));
    }

    [Fact]
    public async Task NoListeners_FilterNotInvoked_MetricsRecorded()
    {
        var filterInvocationCount = 0;
        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddOwinInstrumentation(options => options.Filter = _ =>
            {
                filterInvocationCount++;
                return true;
            })
            .Build())
        {
        }

        List<Metric> exportedMetrics = [];
        using var meterProvider = Sdk.CreateMeterProviderBuilder()
            .AddInMemoryExporter(exportedMetrics)
            .AddOwinInstrumentation()
            .Build();

        using var client = new HttpClient();
        this.requestCompleteHandle.Reset();
        using var response = await client.GetAsync(new Uri($"{this.serviceBaseUri}api/test"), TestContext.Current.CancellationToken);

        Assert.True(this.requestCompleteHandle.WaitOne(3000));
        Assert.Equal(0, filterInvocationCount);

        meterProvider.Dispose();
        var metric = Assert.Single(exportedMetrics);
        Assert.Equal("http.server.request.duration", metric.Name);
        Assert.Equal(1, Assert.Single(this.GetMetricPoints(metric)).GetHistogramCount());
    }

    [Theory]
    [InlineData("GET", "GET", false)]
    [InlineData("GET", "GET", true)]
    [InlineData("CUSTOM", "_OTHER", false)]
    [InlineData("CUSTOM", "_OTHER", true)]
    public async Task MetricsRecordedWithNormalizedMethodOnly(string requestMethod, string expectedMethod, bool instrumentTraces)
    {
        List<Activity> stoppedActivities = [];
        using var tracerProvider = instrumentTraces
            ? Sdk.CreateTracerProviderBuilder()
                .AddInMemoryExporter(stoppedActivities)
                .AddOwinInstrumentation()
                .Build()
            : null;

        List<Metric> exportedMetrics = [];
        using var meterProvider = Sdk.CreateMeterProviderBuilder()
            .AddInMemoryExporter(exportedMetrics)
            .AddOwinInstrumentation()
            .Build();

        using var client = new HttpClient();
        using var request = new HttpRequestMessage(new HttpMethod(requestMethod), new Uri($"{this.serviceBaseUri}api/test"));
        this.requestCompleteHandle.Reset();
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.True(this.requestCompleteHandle.WaitOne(3000));

        tracerProvider?.Dispose();
        meterProvider.Dispose();

        var metric = Assert.Single(exportedMetrics);
        Assert.Equal("http.server.request.duration", metric.Name);
        var metricPoint = Assert.Single(this.GetMetricPoints(metric));
        Assert.Equal(1, metricPoint.GetHistogramCount());

        // The original method must not become a metric dimension: its value is
        // chosen by the client and would allow an unbounded number of series.
        var tags = new Dictionary<string, object?>();
        foreach (var tag in metricPoint.Tags)
        {
            tags[tag.Key] = tag.Value;
        }

        Assert.Equal(expectedMethod, tags[SemanticConventions.AttributeHttpRequestMethod]);
        Assert.DoesNotContain(SemanticConventions.AttributeHttpRequestMethodOriginal, tags.Keys);

        if (instrumentTraces)
        {
            // The original method is still recorded on the span.
            var activity = Assert.Single(stoppedActivities);
            Assert.Equal(expectedMethod, activity.GetTagItem(SemanticConventions.AttributeHttpRequestMethod));
            Assert.Equal(
                expectedMethod == "_OTHER" ? requestMethod : null,
                activity.GetTagItem(SemanticConventions.AttributeHttpRequestMethodOriginal));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MetricsForDistinctNonStandardMethodsShareOneSeries(bool instrumentTraces)
    {
        string[] methods = ["CUSTOM1", "CUSTOM2", "Custom1", "X-OTHER"];

        using var tracerProvider = instrumentTraces
            ? Sdk.CreateTracerProviderBuilder()
                .AddOwinInstrumentation()
                .Build()
            : null;

        List<Metric> exportedMetrics = [];
        using var meterProvider = Sdk.CreateMeterProviderBuilder()
            .AddInMemoryExporter(exportedMetrics)
            .AddOwinInstrumentation()
            .Build();

        using var client = new HttpClient();

        foreach (var method in methods)
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), new Uri($"{this.serviceBaseUri}api/test"));
            this.requestCompleteHandle.Reset();
            using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.True(this.requestCompleteHandle.WaitOne(3000));
        }

        tracerProvider?.Dispose();
        meterProvider.Dispose();

        // Client-chosen methods must collapse into a single series
        // rather than creating one series per distinct value.
        var metric = Assert.Single(exportedMetrics);
        var metricPoint = Assert.Single(this.GetMetricPoints(metric));
        Assert.Equal(methods.Length, metricPoint.GetHistogramCount());

        var tags = new Dictionary<string, object?>();
        foreach (var tag in metricPoint.Tags)
        {
            tags[tag.Key] = tag.Value;
        }

        Assert.Equal("_OTHER", tags[SemanticConventions.AttributeHttpRequestMethod]);
        Assert.DoesNotContain(SemanticConventions.AttributeHttpRequestMethodOriginal, tags.Keys);
    }

    [Theory]
    [InlineData("path?a=b&c=d", "path?a=Redacted&c=Redacted", false, false)]
    [InlineData("path?a=b&c=d", "path?a=b&c=d", true, false)]
    [InlineData("path?a=b&c=d", "path?a=b&c=d", false, true)]
    public async Task QueryParametersAreRedacted(
        string actualPath,
        string expectedPath,
        bool disableQueryRedactionUsingEnvVar,
        bool disableQueryRedactionUsingConfiguration)
    {
        using (EnvironmentVariableScope.Create("OTEL_DOTNET_EXPERIMENTAL_OWIN_DISABLE_URL_QUERY_REDACTION", disableQueryRedactionUsingEnvVar ? "true" : null))
        {
            List<Activity> stoppedActivities = [];

            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .ConfigureServices(services =>
                {
                    if (disableQueryRedactionUsingConfiguration)
                    {
                        var config = new ConfigurationBuilder()
                            .AddInMemoryCollection(new Dictionary<string, string?>()
                            {
                                ["OTEL_DOTNET_EXPERIMENTAL_OWIN_DISABLE_URL_QUERY_REDACTION"] = "true",
                            })
                            .Build();

                        services.AddSingleton<IConfiguration>(config);
                    }
                })
                .AddInMemoryExporter(stoppedActivities)
                .AddOwinInstrumentation()
                .Build();

            using var client = new HttpClient();

            var requestUri = new Uri($"{this.serviceBaseUri}{actualPath}");
            var expectedRequestUri = new Uri($"{this.serviceBaseUri}{expectedPath}");

            this.requestCompleteHandle.Reset();

            try
            {
                using var response = await client.GetAsync(requestUri, TestContext.Current.CancellationToken);
            }
            catch
            {
            }

            /* Note: This code will continue executing as soon as the response
            is available but Owin could still be working. We need to wait until
            Owin has finished to inspect the activity status. */

            Assert.True(this.requestCompleteHandle.WaitOne(3000));

            Assert.NotEmpty(stoppedActivities);
            var activity = Assert.Single(stoppedActivities);

            Assert.Equal("OpenTelemetry.Instrumentation.Owin.IncomingRequest", activity.OperationName);

            Assert.Equal(requestUri.Host, activity.TagObjects.FirstOrDefault(t => t.Key == SemanticConventions.AttributeServerAddress).Value);
            Assert.Equal(requestUri.Port, activity.TagObjects.FirstOrDefault(t => t.Key == SemanticConventions.AttributeServerPort).Value);
            Assert.Equal("GET", activity.TagObjects.FirstOrDefault(t => t.Key == SemanticConventions.AttributeHttpRequestMethod).Value);
            Assert.Equal(expectedRequestUri.AbsolutePath, activity.TagObjects.FirstOrDefault(t => t.Key == SemanticConventions.AttributeUrlPath).Value);
            Assert.Equal(expectedRequestUri.Query.TrimStart('?'), activity.TagObjects.FirstOrDefault(t => t.Key == SemanticConventions.AttributeUrlQuery).Value);
        }
    }

    [Fact]
    public void AddOwinInstrumentation_DoesNotRequireIConfigurationRegistration()
    {
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddOwinInstrumentation()
            .Build();

        Assert.NotNull(tracerProvider);
    }

    private static OwinContext CreateOwinContextWithBaggage(string baggage)
    {
        OwinContext owinContext = new();
        owinContext.Request.Method = "GET";
        owinContext.Request.Scheme = "http";
        owinContext.Request.Protocol = "HTTP/1.1";
        owinContext.Request.Path = new("/test");
        owinContext.Request.QueryString = QueryString.Empty;
        owinContext.Request.Headers["Host"] = "example.com";
        owinContext.Request.Headers["baggage"] = baggage;
        return owinContext;
    }

    private List<MetricPoint> GetMetricPoints(Metric metric)
    {
        List<MetricPoint> metricPoints = [];

        foreach (var metricPoint in metric.GetMetricPoints())
        {
            metricPoints.Add(metricPoint);
        }

        return metricPoints;
    }

    /// <summary>
    /// A stand-in "next" middleware for tests that drive <see cref="DiagnosticsMiddleware"/>
    /// directly and need to run arbitrary code at that point in the pipeline.
    /// </summary>
    private sealed class DelegateMiddleware(Func<IOwinContext, Task> invoke)
        : OwinMiddleware(null)
    {
        public override Task Invoke(IOwinContext context) => invoke(context);
    }
}

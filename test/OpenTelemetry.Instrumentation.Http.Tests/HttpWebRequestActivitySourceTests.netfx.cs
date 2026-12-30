// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

#if NETFRAMEWORK
using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using OpenTelemetry.Instrumentation.Http.Implementation;
using OpenTelemetry.Metrics;
using OpenTelemetry.Tests;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.Http.Tests;

[Collection("Http")]
public class HttpWebRequestActivitySourceTests : IDisposable
{
    private static bool validateBaggage;
    private readonly ConcurrentQueue<string[]?> traceparentHeaders = new();
    private readonly ConcurrentQueue<string?> baggageHeaders = new();
    private readonly ManualResetEventSlim releaseHeldResponses = new();
    private readonly IDisposable testServer;
    private readonly Uri uri;

    static HttpWebRequestActivitySourceTests()
    {
        HttpClientTraceInstrumentationOptions options = new()
        {
            EnrichWithHttpWebRequest = (_, httpWebRequest) =>
            {
                VerifyHeaders(httpWebRequest);

                if (validateBaggage)
                {
                    ValidateBaggage(httpWebRequest);
                }
            },

            DisableUrlQueryRedaction = true,
        };

        HttpWebRequestActivitySource.TracingOptions = options;

        _ = Sdk.SuppressInstrumentation;
    }

    public HttpWebRequestActivitySourceTests()
    {
        Assert.Null(Activity.Current);
        Activity.DefaultIdFormat = ActivityIdFormat.W3C;
        Activity.ForceDefaultIdFormat = false;

        this.testServer = TestHttpServer.RunServer(
            ProcessServerRequest,
            out this.uri);

        void ProcessServerRequest(HttpListenerContext context)
        {
            this.traceparentHeaders.Enqueue(context.Request.Headers.GetValues("traceparent"));
            this.baggageHeaders.Enqueue(context.Request.Headers["baggage"]);

            if (context.Request.QueryString["hold"] != null)
            {
                // Keep the connection busy until the test lets the response go.
                this.releaseHeldResponses.Wait();
            }

            var redirects = context.Request.QueryString["redirects"];
            if (!string.IsNullOrWhiteSpace(redirects) && int.TryParse(redirects, out var parsedRedirects) && parsedRedirects > 0)
            {
                context.Response.Redirect(this.BuildRequestUrl(queryString: $"redirects={--parsedRedirects}"));
                context.Response.OutputStream.Close();
                return;
            }

            string responseContent;
            if (context.Request.QueryString["skipRequestContent"] == null)
            {
                using var readStream = new StreamReader(context.Request.InputStream);

                responseContent = readStream.ReadToEnd();
            }
            else
            {
                responseContent = $"{{\"Id\":\"{Guid.NewGuid()}\"}}";
            }

            var responseCode = context.Request.QueryString["responseCode"];
            context.Response.StatusCode = !string.IsNullOrWhiteSpace(responseCode) ? int.Parse(responseCode) : 200;

            if (context.Response.StatusCode != 204)
            {
                using var writeStream = new StreamWriter(context.Response.OutputStream);

                writeStream.Write(responseContent);
            }
            else
            {
                context.Response.OutputStream.Close();
            }
        }
    }

    public void Dispose()
    {
        this.releaseHeldResponses.Set();
        this.testServer.Dispose();
        this.releaseHeldResponses.Dispose();
    }

    /// <summary>
    /// A simple test to make sure the Http Diagnostic Source is added into the list of DiagnosticListeners.
    /// </summary>
    [Fact]
    public void TestHttpDiagnosticListenerIsRegistered()
    {
        var listenerFound = false;
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = activitySource =>
            {
                if (activitySource.Name == HttpWebRequestActivitySource.ActivitySourceName)
                {
                    listenerFound = true;
                    return true;
                }

                return false;
            },
        };
        ActivitySource.AddActivityListener(activityListener);
        Assert.True(listenerFound, "The Http Diagnostic Listener didn't get added to the AllListeners list.");
    }

    /// <summary>
    /// A simple test to make sure the Http Diagnostic Source is initialized properly after we subscribed to it, using
    /// the subscribe overload with just the observer argument.
    /// </summary>
    [Fact]
    public async Task TestReflectInitializationViaSubscription()
    {
        using var eventRecords = new ActivitySourceRecorder();

        // Send a random Http request to generate some events
        using (var client = new HttpClient())
        {
            (await client.GetAsync(new Uri(this.BuildRequestUrl()), TestContext.Current.CancellationToken)).Dispose();
        }

        // Just make sure some events are written, to confirm we successfully subscribed to it.
        // We should have exactly one Start and one Stop event
        Assert.Equal(2, eventRecords.Records.Count);
    }

    /// <summary>
    /// Test to make sure we get both request and response events.
    /// </summary>
    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    [InlineData("POST", "skipRequestContent=1")]
    public async Task TestBasicReceiveAndResponseEvents(string method, string? queryString = null)
    {
        var url = this.BuildRequestUrl(queryString: queryString);

        using var eventRecords = new ActivitySourceRecorder();

        // Send a random Http request to generate some events
        using (var client = new HttpClient())
        {
            (method == "GET"
                ? await client.GetAsync(new Uri(url), TestContext.Current.CancellationToken)
                : await client.PostAsync(new Uri(url), new StringContent("hello world"), TestContext.Current.CancellationToken)).Dispose();
        }

        // We should have exactly one Start and one Stop event
        Assert.Equal(2, eventRecords.Records.Count);
        Assert.Equal(1, eventRecords.Records.Count(rec => rec.Key == "Start"));
        Assert.Equal(1, eventRecords.Records.Count(rec => rec.Key == "Stop"));

        // Check to make sure: The first record must be a request, the next record must be a response.
        var activity = AssertFirstEventWasStart(eventRecords);

        VerifyActivityStartTags(this.uri.Host, this.uri.Port, method, url, activity);

        Assert.True(eventRecords.Records.TryDequeue(out var stopEvent));
        Assert.Equal("Stop", stopEvent.Key);

        VerifyActivityStopTags(200, activity);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    public async Task TestBasicReceiveAndResponseEventsWithoutSampling(string method)
    {
        using var eventRecords = new ActivitySourceRecorder(activitySamplingResult: ActivitySamplingResult.None);

        // Send a random Http request to generate some events
        using (var client = new HttpClient())
        {
            (method == "GET"
                ? await client.GetAsync(new Uri(this.BuildRequestUrl()), TestContext.Current.CancellationToken)
                : await client.PostAsync(new Uri(this.BuildRequestUrl()), new StringContent("hello world"), TestContext.Current.CancellationToken)).Dispose();
        }

        // There should be no events because we turned off sampling.
        Assert.Empty(eventRecords.Records);
    }

    [Theory]
    [InlineData("GET", 0)]
    [InlineData("GET", 1)]
    [InlineData("GET", 2)]
    [InlineData("GET", 3)]
    [InlineData("POST", 0)]
    [InlineData("POST", 1)]
    [InlineData("POST", 2)]
    [InlineData("POST", 3)]
    public async Task TestBasicReceiveAndResponseWebRequestEvents(string method, int mode)
    {
        var url = this.BuildRequestUrl();

        using var eventRecords = new ActivitySourceRecorder();

        // Send a random Http request to generate some events
        var webRequest = (HttpWebRequest)WebRequest.Create(new Uri(url));

        if (method == "POST")
        {
            webRequest.Method = method;

            Stream? stream = null;
            switch (mode)
            {
                case 0:
                    stream = webRequest.GetRequestStream();
                    break;
                case 1:
                    stream = await webRequest.GetRequestStreamAsync();
                    break;
                case 2:
                    {
                        var state = new object();
                        using var handle = new EventWaitHandle(false, EventResetMode.ManualReset);
                        var asyncResult = webRequest.BeginGetRequestStream(
                            ar =>
                            {
                                Assert.Equal(state, ar.AsyncState);
                                handle.Set();
                            },
                            state);
                        stream = webRequest.EndGetRequestStream(asyncResult);
                        if (!handle.WaitOne(TimeSpan.FromSeconds(30)))
                        {
                            throw new InvalidOperationException();
                        }

                        handle.Dispose();
                    }

                    break;
                case 3:
                    {
                        using var handle = new EventWaitHandle(false, EventResetMode.ManualReset);
                        var state = new object();
                        webRequest.BeginGetRequestStream(
                            ar =>
                            {
                                stream = webRequest.EndGetRequestStream(ar);
                                Assert.Equal(state, ar.AsyncState);
                                handle.Set();
                            },
                            state);
                        if (!handle.WaitOne(TimeSpan.FromSeconds(30)))
                        {
                            throw new InvalidOperationException();
                        }

                        handle.Dispose();
                    }

                    break;
                default:
                    throw new NotSupportedException();
            }

            Assert.NotNull(stream);

            using var writer = new StreamWriter(stream);

            writer.WriteLine("hello world");
        }

        WebResponse? webResponse = null;
        switch (mode)
        {
            case 0:
                webResponse = webRequest.GetResponse();
                break;
            case 1:
                webResponse = await webRequest.GetResponseAsync();
                break;
            case 2:
                {
                    var state = new object();
                    using var handle = new EventWaitHandle(false, EventResetMode.ManualReset);
                    var asyncResult = webRequest.BeginGetResponse(
                        ar =>
                        {
                            Assert.Equal(state, ar.AsyncState);
                            handle.Set();
                        },
                        state);
                    webResponse = webRequest.EndGetResponse(asyncResult);
                    if (!handle.WaitOne(TimeSpan.FromSeconds(30)))
                    {
                        throw new InvalidOperationException();
                    }

                    handle.Dispose();
                }

                break;
            case 3:
                {
                    using var handle = new EventWaitHandle(false, EventResetMode.ManualReset);
                    var state = new object();
                    webRequest.BeginGetResponse(
                        ar =>
                        {
                            webResponse = webRequest.EndGetResponse(ar);
                            Assert.Equal(state, ar.AsyncState);
                            handle.Set();
                        },
                        state);
                    if (!handle.WaitOne(TimeSpan.FromSeconds(30)))
                    {
                        throw new InvalidOperationException();
                    }

                    handle.Dispose();
                }

                break;
            default:
                throw new NotSupportedException();
        }

        Assert.NotNull(webResponse);

        using var reader = new StreamReader(webResponse.GetResponseStream());

        reader.ReadToEnd(); // Make sure response is not disposed.

        // We should have exactly one Start and one Stop event
        Assert.Equal(2, eventRecords.Records.Count);
        Assert.Equal(1, eventRecords.Records.Count(rec => rec.Key == "Start"));
        Assert.Equal(1, eventRecords.Records.Count(rec => rec.Key == "Stop"));

        // Check to make sure: The first record must be a request, the next record must be a response.
        var activity = AssertFirstEventWasStart(eventRecords);

        VerifyActivityStartTags(this.uri.Host, this.uri.Port, method, url, activity);

        Assert.True(eventRecords.Records.TryDequeue(out var stopEvent));
        Assert.Equal("Stop", stopEvent.Key);

        VerifyActivityStopTags(200, activity);
    }

    [Fact]
    public async Task TestAsyncWebRequestDurationIncludesTimeBetweenRequestAndResponse()
    {
        var metrics = new List<Metric>();
        using var meterProvider = Sdk.CreateMeterProviderBuilder()
            .AddHttpClientInstrumentation()
            .AddInMemoryExporter(metrics)
            .Build();

        var webRequest = (HttpWebRequest)WebRequest.Create(new Uri(this.BuildRequestUrl()));
        webRequest.Method = "POST";

        using (var stream = await webRequest.GetRequestStreamAsync())
        using (var writer = new StreamWriter(stream))
        {
            await writer.WriteAsync("hello world");
        }

        await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);

        using (var webResponse = (HttpWebResponse)await webRequest.GetResponseAsync())
        using (var reader = new StreamReader(webResponse.GetResponseStream()))
        {
            await reader.ReadToEndAsync();
        }

        meterProvider.ForceFlush();

        var metric = Assert.Single(metrics, metric => metric.Name == "http.client.request.duration");
        var metricPoints = new List<MetricPoint>();
        foreach (var point in metric.GetMetricPoints())
        {
            metricPoints.Add(point);
        }

        var metricPoint = Assert.Single(metricPoints);

        Assert.True(metricPoint.GetHistogramSum() >= 0.05, $"Expected duration to include the delay, but was {metricPoint.GetHistogramSum()} seconds.");
    }

    [Fact]
    public async Task TestTraceStateAndBaggage()
    {
        try
        {
            using var eventRecords = new ActivitySourceRecorder();

            using var parent = new Activity("w3c activity");
            parent.SetParentId(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom());
            parent.TraceStateString = "some=state";
            parent.Start();

            Baggage.SetBaggage("k", "v");

            // Send a random Http request to generate some events
            using (var client = new HttpClient())
            {
                (await client.GetAsync(new Uri(this.BuildRequestUrl()), TestContext.Current.CancellationToken)).Dispose();
            }

            parent.Stop();

            Assert.Equal(2, eventRecords.Records.Count);

            // Check to make sure: The first record must be a request, the next record must be a response.
            _ = AssertFirstEventWasStart(eventRecords);
        }
        finally
        {
            this.CleanUpActivity();
        }
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    public async Task DoNotInjectTraceParentWhenPresent(string method)
    {
        try
        {
            using var eventRecords = new ActivitySourceRecorder();

            // Send a random Http request to generate some events
            using (var client = new HttpClient())
            using (var request = new HttpRequestMessage(HttpMethod.Get, this.BuildRequestUrl()))
            {
                request.Headers.Add("traceparent", "00-abcdef0123456789abcdef0123456789-abcdef0123456789-01");

                if (method == "GET")
                {
                    request.Method = HttpMethod.Get;
                }
                else
                {
                    request.Method = HttpMethod.Post;
                    request.Content = new StringContent("hello world");
                }

                (await client.SendAsync(request, TestContext.Current.CancellationToken)).Dispose();
            }

            // No events are sent.
            Assert.Empty(eventRecords.Records);
        }
        finally
        {
            this.CleanUpActivity();
        }
    }

    /// <summary>
    /// Test to make sure we get both request and response events.
    /// </summary>
    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    public async Task TestResponseWithoutContentEvents(string method)
    {
        var url = this.BuildRequestUrl(queryString: "responseCode=204");

        using var eventRecords = new ActivitySourceRecorder();

        // Send a random Http request to generate some events
        using (var client = new HttpClient())
        {
            using var response = method == "GET"
                ? await client.GetAsync(new Uri(url), TestContext.Current.CancellationToken)
                : await client.PostAsync(new Uri(url), new StringContent("hello world"), TestContext.Current.CancellationToken);
        }

        // We should have exactly one Start and one Stop event
        Assert.Equal(2, eventRecords.Records.Count);
        Assert.Equal(1, eventRecords.Records.Count(rec => rec.Key == "Start"));
        Assert.Equal(1, eventRecords.Records.Count(rec => rec.Key == "Stop"));

        // Check to make sure: The first record must be a request, the next record must be a response.
        var activity = AssertFirstEventWasStart(eventRecords);

        VerifyActivityStartTags(this.uri.Host, this.uri.Port, method, url, activity);

        Assert.True(eventRecords.Records.TryDequeue(out var stopEvent));
        Assert.Equal("Stop", stopEvent.Key);

        VerifyActivityStopTags(204, activity);
    }

    /// <summary>
    /// Test that if request is redirected, it gets only one Start and one Stop event.
    /// </summary>
    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    public async Task TestRedirectedRequest(string method)
    {
        using var eventRecords = new ActivitySourceRecorder();

        using (var client = new HttpClient())
        {
            using var response = method == "GET"
                ? await client.GetAsync(new Uri(this.BuildRequestUrl(queryString: "redirects=10")), TestContext.Current.CancellationToken)
                : await client.PostAsync(new Uri(this.BuildRequestUrl(queryString: "redirects=10")), new StringContent("hello world"), TestContext.Current.CancellationToken);
        }

        // We should have exactly one Start and one Stop event
        Assert.Equal(2, eventRecords.Records.Count);
        Assert.Equal(1, eventRecords.Records.Count(rec => rec.Key == "Start"));
        Assert.Equal(1, eventRecords.Records.Count(rec => rec.Key == "Stop"));
    }

    [Fact]
    public async Task TestFilteredRedirectedRequestInjectsSingleTraceParent()
    {
        var originalOptions = HttpWebRequestActivitySource.TracingOptions;
        try
        {
            HttpWebRequestActivitySource.TracingOptions = new HttpClientTraceInstrumentationOptions
            {
                FilterHttpWebRequest = _ => false,
            };

            using var parent = new Activity("parent")
                .SetIdFormat(ActivityIdFormat.W3C)
                .Start();

            using (var client = new HttpClient())
            using (var response = await client.GetAsync(new Uri(this.BuildRequestUrl(queryString: "redirects=1")), TestContext.Current.CancellationToken))
            {
            }

            var expectedTraceParent = $"00-{parent.TraceId}-{parent.SpanId}-02";
            var requests = this.traceparentHeaders.ToArray();
            Assert.Equal(2, requests.Length);
            Assert.All(requests, values =>
            {
                Assert.NotNull(values);
                var value = Assert.Single(values);
                Assert.Equal(expectedTraceParent, value);
            });
        }
        finally
        {
            HttpWebRequestActivitySource.TracingOptions = originalOptions;
            this.CleanUpActivity();
        }
    }

    /// <summary>
    /// Test exception in request processing: exception should have expected type/status and now be swallowed by reflection hook.
    /// </summary>
    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    public async Task TestRequestWithException(string method)
    {
        var host = Guid.NewGuid().ToString() + ".com";
        var url = method == "GET"
            ? $"http://{host}"
            : $"http://{host}";

        using var eventRecords = new ActivitySourceRecorder();

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
        {
            return method == "GET"
                ? new HttpClient().GetAsync(new Uri(url), TestContext.Current.CancellationToken)
                : new HttpClient().PostAsync(new Uri(url), new StringContent("hello world"), TestContext.Current.CancellationToken);
        });

        // check that request failed because of the wrong domain name and not because of reflection
        var webException = (WebException)ex.InnerException;
        Assert.NotNull(webException);
        Assert.Equal(WebExceptionStatus.NameResolutionFailure, webException.Status);

        // We should have one Start event and one Stop event with an exception.
        Assert.Equal(2, eventRecords.Records.Count);
        Assert.Equal(1, eventRecords.Records.Count(rec => rec.Key == "Start"));
        Assert.Equal(1, eventRecords.Records.Count(rec => rec.Key == "Stop"));

        // Check to make sure: The first record must be a request, the next record must be an exception.
        var activity = AssertFirstEventWasStart(eventRecords);
        VerifyActivityStartTags(host, null, method, url, activity);

        Assert.True(eventRecords.Records.TryDequeue(out var exceptionEvent));
        Assert.Equal("Stop", exceptionEvent.Key);

        Assert.NotEqual(ActivityStatusCode.Unset, activity.Status);
        Assert.Null(activity.StatusDescription);
    }

    /// <summary>
    /// Test request cancellation: reflection hook does not throw.
    /// </summary>
    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    public async Task TestCanceledRequest(string method)
    {
        var url = this.BuildRequestUrl();

        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var eventRecords = new ActivitySourceRecorder(_ => { cts.Cancel(); });

        using (var client = new HttpClient())
        {
            var ex = await Assert.ThrowsAnyAsync<Exception>(() =>
            {
                return method == "GET"
                    ? client.GetAsync(new Uri(url), cts.Token)
                    : client.PostAsync(new Uri(url), new StringContent("hello world"), cts.Token);
            });
            Assert.True(ex is TaskCanceledException or WebException);
        }

        // We should have one Start event and one Stop event with an exception.
        Assert.Equal(2, eventRecords.Records.Count);
        Assert.Equal(1, eventRecords.Records.Count(rec => rec.Key == "Start"));
        Assert.Equal(1, eventRecords.Records.Count(rec => rec.Key == "Stop"));

        var activity = AssertFirstEventWasStart(eventRecords);
        VerifyActivityStartTags(this.uri.Host, this.uri.Port, method, url, activity);

        Assert.True(eventRecords.Records.TryDequeue(out var exceptionEvent));
        Assert.Equal("Stop", exceptionEvent.Key);

        Assert.Equal(ActivityStatusCode.Error, exceptionEvent.Value.Status);
        Assert.Null(exceptionEvent.Value.StatusDescription);
        Assert.Equal("request_cancelled", exceptionEvent.Value.GetTagValue(SemanticConventions.AttributeErrorType));
    }

    [Fact]
    public async Task TestTimedOutRequestRemainsAnError()
    {
        using var eventRecords = new ActivitySourceRecorder();
        var request = (HttpWebRequest)WebRequest.Create(new Uri(this.BuildRequestUrl(queryString: "hold=1")));
        request.Timeout = 500;
        request.Proxy = null;

        try
        {
            var exception = await Task.Run(
                () => Assert.Throws<WebException>(() => request.GetResponse()),
                TestContext.Current.CancellationToken);

            Assert.Equal(WebExceptionStatus.Timeout, exception.Status);
            Assert.True(await WaitForAsync(() => eventRecords.Records.Any(record => record.Key == "Stop")));

            var activity = Assert.Single(eventRecords.Records, record => record.Key == "Stop").Value;
            Assert.Equal(ActivityStatusCode.Error, activity.Status);
            Assert.Equal("timeout", activity.GetTagValue(SemanticConventions.AttributeErrorType));
        }
        finally
        {
            this.releaseHeldResponses.Set();
        }
    }

    [Fact]
    public async Task TestHttpClientTimeoutRemainsAnError()
    {
        using var eventRecords = new ActivitySourceRecorder();
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(1) };

        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => client.GetAsync(new Uri(this.BuildRequestUrl(queryString: "hold=1")), TestContext.Current.CancellationToken));

            Assert.True(await WaitForAsync(() => eventRecords.Records.Any(record => record.Key == "Stop")));
            var activity = Assert.Single(eventRecords.Records, record => record.Key == "Stop").Value;
            Assert.Equal(ActivityStatusCode.Error, activity.Status);
            Assert.NotNull(activity.GetTagValue(SemanticConventions.AttributeErrorType));
        }
        finally
        {
            this.releaseHeldResponses.Set();
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(10000)]
    [InlineData(Timeout.Infinite)]
    public async Task TestAbortedUploadDoesNotLeaveCurrentActivityOpen(int? requestTimeout)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/abort";

        var metrics = new List<Metric>();
        using var meterProvider = Sdk.CreateMeterProviderBuilder()
            .AddHttpClientInstrumentation()
            .AddInMemoryExporter(metrics)
            .Build();

        using var eventRecords = new ActivitySourceRecorder();
        var originalOptions = HttpWebRequestActivitySource.TracingOptions;
        var enrichedExceptions = 0;
        HttpWebRequestActivitySource.TracingOptions = new HttpClientTraceInstrumentationOptions
        {
            RecordException = true,
            EnrichWithException = (_, _) => Interlocked.Increment(ref enrichedExceptions),
        };

        try
        {
            var currentActivity = await Task.Run(
                () =>
                {
                    var request = (HttpWebRequest)WebRequest.Create(new Uri(url));
                    request.Method = "POST";
                    request.ContentLength = 1;
                    request.AllowWriteStreamBuffering = false;
                    request.ServicePoint.Expect100Continue = false;
                    if (requestTimeout.HasValue)
                    {
                        request.Timeout = requestTimeout.Value;
                    }

                    request.Proxy = null;

                    _ = request.GetRequestStream();
                    request.Abort();

                    return Activity.Current;
                },
                TestContext.Current.CancellationToken);

            Assert.Null(currentActivity);
            Assert.True(await WaitForAsync(() => eventRecords.Records.Any(rec => rec.Key == "Stop")));
            Assert.Equal(1, eventRecords.Records.Count(rec => rec.Key == "Start"));
            Assert.Equal(1, eventRecords.Records.Count(rec => rec.Key == "Stop"));

            var stoppedActivity = Assert.Single(eventRecords.Records, rec => rec.Key == "Stop").Value;
            Assert.Equal(ActivityStatusCode.Error, stoppedActivity.Status);
            Assert.Equal("request_cancelled", stoppedActivity.GetTagValue(SemanticConventions.AttributeErrorType));
            Assert.Single(stoppedActivity.Events);
            Assert.Equal(1, enrichedExceptions);

            Assert.True(await WaitForAsync(() =>
            {
                meterProvider.ForceFlush();
                return metrics.Count > 0;
            }));
            var metric = Assert.Single(metrics, metric => metric.Name == "http.client.request.duration");
            var points = new List<MetricPoint>();
            foreach (var point in metric.GetMetricPoints())
            {
                points.Add(point);
            }

            var metricPoint = Assert.Single(points);
            Assert.Equal(1, metricPoint.GetHistogramCount());
            var attributes = new Dictionary<string, object?>();
            foreach (var tag in metricPoint.Tags)
            {
                attributes[tag.Key] = tag.Value;
            }

            Assert.Equal("request_cancelled", attributes[SemanticConventions.AttributeErrorType]);
        }
        finally
        {
            HttpWebRequestActivitySource.TracingOptions = originalOptions;
            listener.Stop();
        }
    }

    [Fact]
    public async Task TestUploadAbortedOnAnotherThreadDoesNotLeaveStoppedActivityCurrent()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/abort";

        using var eventRecords = new ActivitySourceRecorder();
        using var releaseCaller = new ManualResetEventSlim();
        var requestReady = new TaskCompletionSource<HttpWebRequest>(TaskCreationOptions.RunContinuationsAsynchronously);

        var callerTask = Task.Run(
            () =>
            {
                var request = (HttpWebRequest)WebRequest.Create(new Uri(url));
                request.Method = "POST";
                request.ContentLength = 1;
                request.AllowWriteStreamBuffering = false;
                request.ServicePoint.Expect100Continue = false;
                request.Timeout = 10000;
                request.Proxy = null;

                _ = request.GetRequestStream();
                Assert.Null(Activity.Current);
                requestReady.SetResult(request);
                Assert.True(releaseCaller.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
                return Activity.Current;
            },
            TestContext.Current.CancellationToken);

        try
        {
            if (await Task.WhenAny(requestReady.Task, callerTask) == callerTask)
            {
                await callerTask;
            }

            var request = await requestReady.Task;
            request.Abort();
            Assert.True(await WaitForAsync(() => eventRecords.Records.Any(rec => rec.Key == "Stop")));
        }
        finally
        {
            releaseCaller.Set();
            listener.Stop();
        }

        Assert.Null(await callerTask);
        Assert.Equal(1, eventRecords.Records.Count(rec => rec.Key == "Start"));
        Assert.Equal(1, eventRecords.Records.Count(rec => rec.Key == "Stop"));
    }

    [Fact]
    public void TestDeferredExceptionEventUsesTerminalTimestamp()
    {
        using var activity = new Activity("terminal upload").SetStartTime(DateTime.UtcNow.AddSeconds(-10)).Start();
        activity.IsAllDataRequested = true;

        var originalOptions = HttpWebRequestActivitySource.TracingOptions;
        HttpWebRequestActivitySource.TracingOptions = new HttpClientTraceInstrumentationOptions { RecordException = true };

        try
        {
            var request = (HttpWebRequest)WebRequest.Create(new Uri(this.BuildRequestUrl()));
            var reflection = typeof(HttpWebRequestActivitySource).GetField("Reflection", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null);
            var processResult = typeof(HttpWebRequestActivitySource).GetMethod("ProcessResult", BindingFlags.NonPublic | BindingFlags.Static)!;
            var endTime = DateTime.UtcNow.AddSeconds(-5);
            var endTimestamp = Stopwatch.GetTimestamp();
            Exception exception = new WebException("upload failed", WebExceptionStatus.SendFailure);
            processResult.Invoke(null, [
                reflection,
                Task.CompletedTask,
                null,
                activity,
                exception,
                false,
                request,
                endTimestamp,
                (request.RequestUri.Host, request.RequestUri.Port),
                (endTime, endTimestamp, exception),
            ]);

            var exceptionEvent = Assert.Single(activity.Events);
            Assert.Equal(endTime, exceptionEvent.Timestamp.UtcDateTime);
            Assert.Equal(TimeSpan.Zero, exceptionEvent.Timestamp.Offset);
            Assert.Equal(endTime, activity.StartTimeUtc + activity.Duration);
        }
        finally
        {
            HttpWebRequestActivitySource.TracingOptions = originalOptions;
        }
    }

    [Fact]
    public async Task TestTerminalWriteCompletionPreservesPendingCallback()
    {
        var duration = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
        var measurements = 0;
        using var meterListener = ListenForDuration((_, value, _, _) =>
        {
            Interlocked.Increment(ref measurements);
            duration.TrySetResult(value);
        });
        using var eventRecords = new ActivitySourceRecorder();

        var originalOptions = HttpWebRequestActivitySource.TracingOptions;
        HttpWebRequestActivitySource.TracingOptions = new HttpClientTraceInstrumentationOptions();

        try
        {
            const BindingFlags NonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;
            var request = (HttpWebRequest)WebRequest.Create(new Uri(this.BuildRequestUrl()));
            request.Method = "POST";

            var callbackCount = 0;
            var (result, originalCallback) = InstallWriteCallback(request, () => callbackCount++);

            HttpWebRequestActivitySource.ProcessRequestInCallerContext(request);

            // LazyAsyncResult publishes the stream before calling m_AsyncCallback. Complete the
            // terminal request while its original callback is still pending.
            using var stream = new MemoryStream();
            var lazyResultType = typeof(ServicePoint).Assembly.GetType("System.Net.LazyAsyncResult", throwOnError: true)!;
            lazyResultType.GetField("m_Result", NonPublicInstance)!.SetValue(result, stream);

            var hook = typeof(HttpWebRequestActivitySource).GetMethod("HookOrProcessResult", BindingFlags.NonPublic | BindingFlags.Static)!;
            var monitor = new object();
            lock (monitor)
            {
                hook.Invoke(null, [request, monitor, null]);
                hook.Invoke(null, [request, monitor, null]);
                Assert.False(duration.Task.IsCompleted);
            }

            Assert.Same(duration.Task, await Task.WhenAny(duration.Task, Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)));
            Assert.Equal(0, callbackCount);

            var callback = Assert.IsType<AsyncCallback>(lazyResultType.GetField("m_AsyncCallback", NonPublicInstance)!.GetValue(result));
            callback(result);
            Assert.Equal(1, callbackCount);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            Assert.False(originalCallback.TryGetTarget(out _));
            callback(result);
            Assert.Equal(1, callbackCount);

            Assert.Equal(1, eventRecords.Records.Count(record => record.Key == "Start"));
            Assert.Equal(1, eventRecords.Records.Count(record => record.Key == "Stop"));
            Assert.Equal(1, measurements);
        }
        finally
        {
            HttpWebRequestActivitySource.TracingOptions = originalOptions;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static (IAsyncResult Result, WeakReference<AsyncCallback> Callback) InstallWriteCallback(HttpWebRequest request, Action onCallback)
        {
            AsyncCallback callback = _ => onCallback();
            var result = (IAsyncResult)CreateWriteResult(request, callback);
            return (result, new WeakReference<AsyncCallback>(callback));
        }
    }

    [Fact]
    public async Task TestUploadResetAfterBodyStartsWithoutRequestingResponse()
    {
        const byte FirstBodyByte = (byte)'x';
        const int TimeoutMilliseconds = 10000;
        var cancellationToken = TestContext.Current.CancellationToken;
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var request = (HttpWebRequest)WebRequest.Create(new Uri($"http://127.0.0.1:{port}/upload"));
        request.Proxy = null;
        request.Method = "POST";
        request.ContentLength = 1 << 20;
        request.AllowWriteStreamBuffering = false;
        request.ServicePoint.Expect100Continue = false;
        request.Timeout = TimeoutMilliseconds;
        request.ReadWriteTimeout = TimeoutMilliseconds;

        using var eventRecords = new ActivitySourceRecorder();
        var measurements = new ConcurrentQueue<Dictionary<string, object?>>();
        var duration = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var meterListener = ListenForDuration((_, _, tags, _) =>
        {
            measurements.Enqueue(tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value));
            duration.TrySetResult(true);
        });

        var peerClosed = Task.Run(
            () =>
            {
                using var peer = listener.AcceptSocket();
                peer.ReceiveTimeout = TimeoutMilliseconds;
                using var stream = new NetworkStream(peer, ownsSocket: false);
                using var reader = new StreamReader(stream, Encoding.ASCII);
                Assert.Equal("POST /upload HTTP/1.1", reader.ReadLine());

                string? header;
                do
                {
                    header = reader.ReadLine();
                    Assert.NotNull(header);
                }
                while (header.Length > 0);

                Assert.Equal((int)FirstBodyByte, reader.Read());
                peer.Close(0);
            },
            cancellationToken);

        Stream? upload = null;
        try
        {
            upload = request.GetRequestStream();
            upload.WriteByte(FirstBodyByte);
            Assert.Same(peerClosed, await Task.WhenAny(peerClosed, Task.Delay(TimeoutMilliseconds, cancellationToken)));
            await peerClosed;

            // The socket close can take effect after a write has already been accepted locally.
            // Keep the declared body incomplete even if every write is accepted.
            var buffer = new byte[64 * 1024];
            Assert.Throws<IOException>(() =>
            {
                for (var i = 0; i < 8; i++)
                {
                    upload.Write(buffer, 0, buffer.Length);
                }
            });

            // Wait for telemetry before disposing or aborting the request. The caller never asks for a response.
            Assert.Same(duration.Task, await Task.WhenAny(duration.Task, Task.Delay(TimeoutMilliseconds, cancellationToken)));
            var started = Assert.Single(eventRecords.Records, record => record.Key == "Start").Value;
            var stopped = Assert.Single(eventRecords.Records, record => record.Key == "Stop").Value;
            Assert.Same(started, stopped);
            Assert.Equal(ActivityStatusCode.Error, stopped.Status);
            Assert.Equal("send_failure", stopped.GetTagValue(SemanticConventions.AttributeErrorType));

            var measurement = Assert.Single(measurements);
            Assert.Equal("POST", measurement[SemanticConventions.AttributeHttpRequestMethod]);
            Assert.Equal("send_failure", measurement[SemanticConventions.AttributeErrorType]);
        }
        finally
        {
            listener.Stop();
            request.Abort();
            upload?.Dispose();

            // Observe a peer-side failure even if the client failed before awaiting it.
            await Task.WhenAny(peerClosed, Task.Delay(TimeoutMilliseconds, cancellationToken));
            _ = peerClosed.Exception;
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task TestTerminalWebExceptionClearingBufferedUploadCompletesTelemetryAfterTeardown(bool enableTracing, bool recoverableAfterPreviousFailure)
    {
        const BindingFlags NonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;
        var connectionType = typeof(ServicePoint).Assembly.GetType("System.Net.Connection", throwOnError: true)!;
        var connection = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(connectionType);
        var ambientContext = new AsyncLocal<string?> { Value = "teardown" };
        var completion = new TaskCompletionSource<(double Duration, Dictionary<string, object?> Tags)>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? measurementContext = null;
        var measurementRanAfterTeardown = false;
        using var meterListener = ListenForDuration((_, duration, tags, _) =>
        {
            measurementContext = ambientContext.Value;
            measurementRanAfterTeardown = CanEnterConnectionMonitor();
            completion.TrySetResult((duration, tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value)));
        });

        var listenerRanAfterTeardown = false;
        using var eventRecords = enableTracing
            ? new ActivitySourceRecorder(record =>
            {
                if (record.Key == "Stop")
                {
                    listenerRanAfterTeardown = CanEnterConnectionMonitor();
                    throw new InvalidOperationException("Test activity listener failure");
                }
            })
            : null;

        var request = (HttpWebRequest)WebRequest.Create(new Uri(this.BuildRequestUrl()));
        request.Method = "POST";
        var result = CreateWriteResult(request);

        var beforeStart = Stopwatch.GetTimestamp();
        HttpWebRequestActivitySource.ProcessRequestInCallerContext(request);
        var afterStart = Stopwatch.GetTimestamp();

        typeof(HttpWebRequest).GetField("_Uri", NonPublicInstance)!.SetValue(request, new Uri("http://different-host/"));

        using var stream = new MemoryStream();
        typeof(ServicePoint).Assembly.GetType("System.Net.LazyAsyncResult", throwOnError: true)!
            .GetField("m_Result", NonPublicInstance)!.SetValue(result, stream);
        typeof(HttpWebRequest).GetField("m_BodyStarted", NonPublicInstance)!.SetValue(request, true);

        var exception = new WebException("buffered upload failed", WebExceptionStatus.SendFailure);
        var internalStatusField = typeof(WebException).GetField("m_InternalStatus", NonPublicInstance)!;
        if (recoverableAfterPreviousFailure)
        {
            internalStatusField.SetValue(exception, Enum.Parse(internalStatusField.FieldType, "Recoverable"));
            typeof(HttpWebRequest).GetField("m_OnceFailed", NonPublicInstance)!.SetValue(request, true);
        }

        Assert.Equal(recoverableAfterPreviousFailure ? "Recoverable" : "RequestFatal", internalStatusField.GetValue(exception)!.ToString());
        connectionType.GetField("m_InnerException", NonPublicInstance)!.SetValue(connection, exception);

        var writeList = CreateWriteList(new ArrayList { request }, connection);

        var beforeClear = DateTime.UtcNow;
        var beforeClearTimestamp = Stopwatch.GetTimestamp();
        DateTime afterClear;
        long afterClearTimestamp;
        lock (connection)
        {
            writeList.Clear();
            Assert.False(completion.Task.IsCompleted);
            afterClear = DateTime.UtcNow;
            afterClearTimestamp = Stopwatch.GetTimestamp();
        }

        Assert.Same(completion.Task, await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)));
        var (duration, tags) = await completion.Task;
        Assert.True(measurementRanAfterTeardown);
        Assert.Null(measurementContext);
        Assert.Equal("teardown", ambientContext.Value);
        Assert.Equal(request.RequestUri.Host, tags[SemanticConventions.AttributeServerAddress]);
        Assert.Equal(request.RequestUri.Port, tags[SemanticConventions.AttributeServerPort]);
        if (eventRecords != null)
        {
            Assert.Equal(1, eventRecords.Records.Count(record => record.Key == "Start"));
            var activity = Assert.Single(eventRecords.Records, record => record.Key == "Stop").Value;
            Assert.True(listenerRanAfterTeardown);
            Assert.Equal(ActivityStatusCode.Error, activity.Status);
            Assert.InRange(activity.StartTimeUtc + activity.Duration, beforeClear.AddMilliseconds(-5), afterClear.AddMilliseconds(5));
            Assert.Equal(activity.Duration.TotalSeconds, duration);
        }
        else
        {
            Assert.InRange(
                duration,
                (beforeClearTimestamp - afterStart) / (double)Stopwatch.Frequency,
                (afterClearTimestamp - beforeStart) / (double)Stopwatch.Frequency);
        }

        bool CanEnterConnectionMonitor()
        {
            if (Monitor.IsEntered(connection) || !Monitor.TryEnter(connection))
            {
                return false;
            }

            Monitor.Exit(connection);
            return true;
        }
    }

    [Fact]
    public void TestFirstRecoverableUploadCompletesTelemetryWithSuccessfulResponse()
    {
        const BindingFlags NonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;
        using var eventRecords = new ActivitySourceRecorder();
        var measurements = new ConcurrentQueue<Dictionary<string, object?>>();
        using var meterListener = ListenForDuration((_, _, tags, _) =>
            measurements.Enqueue(tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value)));

        var request = (HttpWebRequest)WebRequest.Create(new Uri(this.BuildRequestUrl(queryString: "hold=1")));
        request.Method = "POST";
        request.Proxy = null;
        request.Timeout = 10000;
        request.ReadWriteTimeout = 10000;
        request.ContentLength = 1;
        request.AllowWriteStreamBuffering = true;
        request.ServicePoint.Expect100Continue = false;

        using (var stream = request.GetRequestStream())
        {
            // Drive the instrumentation's write-list hook with Framework's first-attempt
            // Recoverable state before the application asks for the response. A peer closing
            // after the body starts does not reliably produce this classification.
            Assert.False((bool)typeof(HttpWebRequest).GetField("m_OnceFailed", NonPublicInstance)!.GetValue(request)!);
            Assert.Null(typeof(HttpWebRequest).GetField("_ReadAResult", NonPublicInstance)!.GetValue(request));
            var bodyStarted = typeof(HttpWebRequest).GetField("m_BodyStarted", NonPublicInstance)!;

            var exception = new WebException("retryable upload failure", WebExceptionStatus.SendFailure);
            var internalStatus = typeof(WebException).GetField("m_InternalStatus", NonPublicInstance)!;
            internalStatus.SetValue(exception, Enum.Parse(internalStatus.FieldType, "Recoverable"));

            var connectionType = typeof(ServicePoint).Assembly.GetType("System.Net.Connection", throwOnError: true)!;
            var connection = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(connectionType);
            connectionType.GetField("m_InnerException", NonPublicInstance)!.SetValue(connection, exception);
            var writeList = CreateWriteList(new ArrayList { request }, connection);

            lock (connection)
            {
                var wasBodyStarted = bodyStarted.GetValue(request);
                try
                {
                    bodyStarted.SetValue(request, true);
                    writeList.Clear();
                }
                finally
                {
                    bodyStarted.SetValue(request, wasBodyStarted);
                }
            }

            Assert.DoesNotContain(eventRecords.Records, record => record.Key == "Stop");
            Assert.Empty(measurements);
            stream.WriteByte((byte)'x');
        }

        // Let the same HttpWebRequest finish within its response and read timeouts.
        this.releaseHeldResponses.Set();
        using (var response = (HttpWebResponse)request.GetResponse())
        using (var reader = new StreamReader(response.GetResponseStream()))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("x", reader.ReadToEnd());
        }

        var started = Assert.Single(eventRecords.Records, record => record.Key == "Start").Value;
        var stopped = Assert.Single(eventRecords.Records, record => record.Key == "Stop").Value;
        Assert.Same(started, stopped);
        Assert.Equal(ActivityStatusCode.Unset, stopped.Status);
        Assert.Equal(200, stopped.GetTagValue(SemanticConventions.AttributeHttpResponseStatusCode));
        var measurement = Assert.Single(measurements);
        Assert.Equal(200, measurement[SemanticConventions.AttributeHttpResponseStatusCode]);
        Assert.DoesNotContain(SemanticConventions.AttributeErrorType, measurement.Keys);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TestConnectionClearUsesFinalStatusAndEnrichesWithRawException(bool hasRawException)
    {
        const BindingFlags NonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;
        var connectionType = typeof(ServicePoint).Assembly.GetType("System.Net.Connection", throwOnError: true)!;
        var connection = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(connectionType);
        var transportException = hasRawException ? new IOException("send failed") : null;
        connectionType.GetField("m_Error", NonPublicInstance)!.SetValue(connection, WebExceptionStatus.SendFailure);
        connectionType.GetField("m_InnerException", NonPublicInstance)!.SetValue(connection, transportException);

        var completion = new TaskCompletionSource<Dictionary<string, object?>>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var meterListener = ListenForDuration((_, _, tags, _) =>
            completion.TrySetResult(tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value)));
        using var eventRecords = new ActivitySourceRecorder();

        Exception? enrichedException = null;
        var enrichmentRanAfterTeardown = false;
        var originalOptions = HttpWebRequestActivitySource.TracingOptions;
        HttpWebRequestActivitySource.TracingOptions = new HttpClientTraceInstrumentationOptions
        {
            RecordException = true,
            EnrichWithException = (_, ex) =>
            {
                enrichedException = ex;
                enrichmentRanAfterTeardown = CanEnterConnectionMonitor();
            },
        };

        try
        {
            var request = (HttpWebRequest)WebRequest.Create(new Uri(this.BuildRequestUrl()));
            request.Method = "POST";
            var result = CreateWriteResult(request);
            HttpWebRequestActivitySource.ProcessRequestInCallerContext(request);

            using var stream = new MemoryStream();
            typeof(ServicePoint).Assembly.GetType("System.Net.LazyAsyncResult", throwOnError: true)!
                .GetField("m_Result", NonPublicInstance)!.SetValue(result, stream);
            typeof(HttpWebRequest).GetField("m_BodyStarted", NonPublicInstance)!.SetValue(request, true);

            var writeList = CreateWriteList(new ArrayList { request }, connection);
            lock (connection)
            {
                writeList.Clear();
                Assert.False(completion.Task.IsCompleted);
            }

            Assert.Same(completion.Task, await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)));
            var metricTags = await completion.Task;
            var activity = Assert.Single(eventRecords.Records, record => record.Key == "Stop").Value;
            Assert.Equal(ActivityStatusCode.Error, activity.Status);
            Assert.Equal("send_failure", activity.GetTagValue(SemanticConventions.AttributeErrorType));
            Assert.Equal("send_failure", metricTags[SemanticConventions.AttributeErrorType]);
            if (hasRawException)
            {
                Assert.True(enrichmentRanAfterTeardown);
                Assert.Same(transportException, enrichedException);
                var exceptionEvent = Assert.Single(activity.Events);
                Assert.Contains(exceptionEvent.Tags, pair => pair.Key == "exception.type" && pair.Value is "System.IO.IOException");
            }
            else
            {
                Assert.Null(enrichedException);
                Assert.Empty(activity.Events);
            }
        }
        finally
        {
            HttpWebRequestActivitySource.TracingOptions = originalOptions;
        }

        bool CanEnterConnectionMonitor()
        {
            if (Monitor.IsEntered(connection) || !Monitor.TryEnter(connection))
            {
                return false;
            }

            Monitor.Exit(connection);
            return true;
        }
    }

    [Theory]
    [InlineData(false, WebExceptionStatus.Timeout)]
    [InlineData(true, WebExceptionStatus.RequestCanceled)]
    public async Task TestConnectionClearCompletesAbortedUpload(bool pipelined, WebExceptionStatus connectionStatus)
    {
        const BindingFlags NonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;
        var connectionType = typeof(ServicePoint).Assembly.GetType("System.Net.Connection", throwOnError: true)!;
        var connection = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(connectionType);
        connectionType.GetField("m_Error", NonPublicInstance)!.SetValue(connection, connectionStatus);
        var exception = new WebException("request canceled", WebExceptionStatus.RequestCanceled);
        connectionType.GetField("m_InnerException", NonPublicInstance)!.SetValue(connection, exception);

        var completion = new TaskCompletionSource<(double Duration, Dictionary<string, object?> Tags)>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var meterListener = ListenForDuration((_, duration, tags, _) =>
            completion.TrySetResult((duration, tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value))));
        using var eventRecords = new ActivitySourceRecorder();
        Exception? enrichedException = null;
        var originalOptions = HttpWebRequestActivitySource.TracingOptions;
        HttpWebRequestActivitySource.TracingOptions = new HttpClientTraceInstrumentationOptions
        {
            RecordException = true,
            EnrichWithException = (_, ex) => enrichedException = ex,
        };

        try
        {
            using var stream = new MemoryStream();
            var requests = new ArrayList();
            Activity? otherActivity = null;
            if (pipelined)
            {
                requests.Add(CreateRequest("/other", aborted: false));
                otherActivity = Assert.Single(eventRecords.Records, record => record.Key == "Start").Value;
            }

            requests.Add(CreateRequest("/abort", aborted: true));
            var writeList = CreateWriteList(requests, connection);
            lock (connection)
            {
                writeList.Clear();
                Assert.False(completion.Task.IsCompleted);
            }

            Assert.Same(completion.Task, await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)));
            var activity = Assert.Single(eventRecords.Records, record => record.Key == "Stop").Value;
            Assert.Equal(ActivityStatusCode.Error, activity.Status);
            Assert.Equal("request_cancelled", activity.GetTagValue(SemanticConventions.AttributeErrorType));
            var measurement = await completion.Task;
            Assert.True(measurement.Duration >= 0);
            Assert.Equal("request_cancelled", measurement.Tags[SemanticConventions.AttributeErrorType]);
            Assert.EndsWith("/abort", Assert.IsType<string>(activity.GetTagValue(SemanticConventions.AttributeUrlFull)), StringComparison.Ordinal);

            if (pipelined)
            {
                Assert.Empty(activity.Events);
                Assert.Null(enrichedException);
                Assert.False(otherActivity!.IsStopped);
            }
            else
            {
                Assert.Single(activity.Events);
                Assert.Same(exception, enrichedException);
            }

            HttpWebRequest CreateRequest(string path, bool aborted)
            {
                var request = (HttpWebRequest)WebRequest.Create(new Uri(new Uri(this.BuildRequestUrl()), path));
                request.Method = "POST";
                request.Timeout = 10000;
                typeof(HttpWebRequest).GetField("m_Aborted", NonPublicInstance)!.SetValue(request, aborted ? 1 : 0);
                var result = CreateWriteResult(request);
                HttpWebRequestActivitySource.ProcessRequestInCallerContext(request);
                typeof(ServicePoint).Assembly.GetType("System.Net.LazyAsyncResult", throwOnError: true)!
                    .GetField("m_Result", NonPublicInstance)!.SetValue(result, stream);
                return request;
            }
        }
        finally
        {
            HttpWebRequestActivitySource.TracingOptions = originalOptions;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TestResponseCancellationRecordsFailure(bool hasTransportFailure)
    {
        using var eventRecords = new ActivitySourceRecorder();
        var measurements = new List<Dictionary<string, object?>>();
        using var meterListener = ListenForDuration((_, _, tags, _) =>
            measurements.Add(tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value)));
        var originalOptions = HttpWebRequestActivitySource.TracingOptions;
        Exception? enrichedException = null;
        HttpWebRequestActivitySource.TracingOptions = new HttpClientTraceInstrumentationOptions
        {
            RecordException = true,
            EnrichWithException = (_, ex) => enrichedException = ex,
        };

        try
        {
            const BindingFlags NonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;
            var request = (HttpWebRequest)WebRequest.Create(new Uri(this.BuildRequestUrl()));
            request.Timeout = 10000;
            var resultType = typeof(ServicePoint).Assembly.GetType("System.Net.ContextAwareResult", throwOnError: true)!;
            var callbackResults = new List<IAsyncResult>();
            AsyncCallback originalCallback = callbackResults.Add;
            var result = Activator.CreateInstance(resultType, NonPublicInstance, null, [false, true, request, null, originalCallback], null)!;
            typeof(HttpWebRequest).GetField("_ReadAResult", NonPublicInstance)!.SetValue(request, result);

            HttpWebRequestActivitySource.ProcessRequestInCallerContext(request);

            var innerException = hasTransportFailure ? new IOException("send failed") : null;
            var exception = new WebException("request canceled", innerException, WebExceptionStatus.RequestCanceled, null);
            typeof(HttpWebRequest).GetField("m_Aborted", NonPublicInstance)!.SetValue(request, 1);
            var lazyResultType = typeof(ServicePoint).Assembly.GetType("System.Net.LazyAsyncResult", throwOnError: true)!;
            lazyResultType.GetField("m_Result", NonPublicInstance)!.SetValue(result, exception);
            var callback = Assert.IsType<AsyncCallback>(lazyResultType.GetField("m_AsyncCallback", NonPublicInstance)!.GetValue(result));
            callback((IAsyncResult)result);

            var activity = Assert.Single(eventRecords.Records, record => record.Key == "Stop").Value;
            Assert.Equal(ActivityStatusCode.Error, activity.Status);
            Assert.Equal("request_cancelled", activity.GetTagValue(SemanticConventions.AttributeErrorType));
            Assert.Single(activity.Events);
            Assert.Same(exception, enrichedException);
            Assert.Equal("request_cancelled", Assert.Single(measurements)[SemanticConventions.AttributeErrorType]);
            Assert.Same(result, Assert.Single(callbackResults));
        }
        finally
        {
            HttpWebRequestActivitySource.TracingOptions = originalOptions;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TestSynchronousRequestPreservesInheritedStoppedActivity(bool suppressFlow)
    {
        var requestCompleted = new TaskCompletionSource<Activity>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var eventRecords = new ActivitySourceRecorder(record =>
        {
            if (record.Key == "Stop")
            {
                requestCompleted.TrySetResult(record.Value);
            }
        });

        using var parent = new Activity("parent").SetIdFormat(ActivityIdFormat.W3C).Start();
        var startRequest = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellationToken = TestContext.Current.CancellationToken;
        var requestTask = Task.Run(
            async () =>
            {
                await startRequest.Task.ConfigureAwait(false);
                Assert.True(parent.IsStopped);
                Assert.Same(parent, Activity.Current);

                using var flowControl = suppressFlow ? (AsyncFlowControl?)ExecutionContext.SuppressFlow() : null;
                var request = (HttpWebRequest)WebRequest.Create(new Uri(this.BuildRequestUrl(queryString: "responseCode=204")));
                request.Timeout = 10000;
                request.Proxy = null;
                using var response = (HttpWebResponse)request.GetResponse();

                Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
                Assert.Same(parent, Activity.Current);
                Assert.Equal(suppressFlow, ExecutionContext.IsFlowSuppressed());
                using var child = new Activity("after-request").SetIdFormat(ActivityIdFormat.W3C).Start();
                Assert.Equal(parent.SpanId, child.ParentSpanId);
                Assert.Equal(parent.TraceId, child.TraceId);
            },
            cancellationToken);

        // Only this context stops the parent. The task has already captured it.
        parent.Stop();
        startRequest.SetResult(true);
        await requestTask;

        Assert.Same(requestCompleted.Task, await Task.WhenAny(requestCompleted.Task, Task.Delay(TimeSpan.FromSeconds(10), cancellationToken)));
        var clientActivity = Assert.Single(eventRecords.Records, record => record.Key == "Start").Value;
        Assert.Same(clientActivity, await requestCompleted.Task);
        Assert.Equal(parent.SpanId, clientActivity.ParentSpanId);
        Assert.Equal(parent.TraceId, clientActivity.TraceId);
        Assert.Equal(204, clientActivity.GetTagValue(SemanticConventions.AttributeHttpResponseStatusCode));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    public async Task TestParentedRequestCompletionPreservesUnrelatedActivity(bool stopActivity, bool suppressFlow, bool stopDuringCompletion)
    {
        using var eventRecords = new ActivitySourceRecorder();
        var originalOptions = HttpWebRequestActivitySource.TracingOptions;
        HttpWebRequestActivitySource.TracingOptions = new HttpClientTraceInstrumentationOptions();

        try
        {
            const BindingFlags NonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;
            var request = (HttpWebRequest)WebRequest.Create(new Uri(this.BuildRequestUrl()));
            Activity? activityObservedByCallback = null;
            bool? flowSuppressedInCallback = null;
            var result = CreateWriteResult(request, _ =>
            {
                activityObservedByCallback = Activity.Current;
                flowSuppressedInCallback = ExecutionContext.IsFlowSuppressed();
            });

            using var parent = new Activity("parent").SetIdFormat(ActivityIdFormat.W3C).Start();
            HttpWebRequestActivitySource.ProcessRequestInCallerContext(request);
            Assert.Same(parent, Activity.Current);

            var clientActivity = Assert.Single(eventRecords.Records, record => record.Key == "Start").Value;
            Assert.Equal(parent.SpanId, clientActivity.ParentSpanId);
            Assert.True(ActivityContext.TryParse(request.Headers["traceparent"], traceState: null, out var propagatedContext));
            Assert.Equal(clientActivity.SpanId, propagatedContext.SpanId);

            var lazyAsyncResultType = typeof(ServicePoint).Assembly.GetType("System.Net.LazyAsyncResult", throwOnError: true)!;
            lazyAsyncResultType.GetField("m_Result", NonPublicInstance)!.SetValue(result, new WebException("failed"));
            var wrapper = (AsyncCallback)lazyAsyncResultType.GetField("m_AsyncCallback", NonPublicInstance)!.GetValue(result)!;

            using var unrelated = new Activity("unrelated").SetIdFormat(ActivityIdFormat.W3C).Start();
            if (stopDuringCompletion)
            {
                var unrelatedContext = ExecutionContext.Capture()!;
                HttpWebRequestActivitySource.TracingOptions.EnrichWithException = (_, _) =>
                    ExecutionContext.Run(unrelatedContext, static state => ((Activity)state!).Stop(), unrelated);
            }

            var startCompletion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var completion = Task.Run(
                async () =>
                {
                    await startCompletion.Task.ConfigureAwait(false);
                    Assert.Equal(stopActivity, unrelated.IsStopped);
                    Assert.Same(unrelated, Activity.Current);

                    using var flowControl = suppressFlow ? (AsyncFlowControl?)ExecutionContext.SuppressFlow() : null;
                    wrapper((IAsyncResult)result);
                    Assert.Same(unrelated, Activity.Current);
                    Assert.Equal(suppressFlow, ExecutionContext.IsFlowSuppressed());
                },
                TestContext.Current.CancellationToken);

            if (stopActivity)
            {
                unrelated.Stop();
            }

            startCompletion.SetResult(true);
            await completion;

            Assert.Same(unrelated, activityObservedByCallback);
            Assert.Equal(stopActivity || stopDuringCompletion, unrelated.IsStopped);
            Assert.Equal(suppressFlow, flowSuppressedInCallback);
            Assert.Single(eventRecords.Records, record => record.Key == "Stop");
        }
        finally
        {
            HttpWebRequestActivitySource.TracingOptions = originalOptions;
        }
    }

    [Fact]
    public void TestDefaultPortIsRecordedOnClientDuration()
    {
        var metrics = new List<Metric>();
        using var meterProvider = Sdk.CreateMeterProviderBuilder()
            .AddHttpClientInstrumentation()
            .AddInMemoryExporter(metrics)
            .Build();

        const BindingFlags NonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;
        var request = (HttpWebRequest)WebRequest.Create(new Uri("http://127.0.0.1/"));
        Assert.True(request.RequestUri.IsDefaultPort);
        var result = CreateWriteResult(request);

        HttpWebRequestActivitySource.ProcessRequestInCallerContext(request);

        var lazyAsyncResultType = typeof(ServicePoint).Assembly.GetType("System.Net.LazyAsyncResult", throwOnError: true)!;
        lazyAsyncResultType.GetField("m_Result", NonPublicInstance)!.SetValue(result, new WebException("failed"));
        var wrapper = (AsyncCallback)lazyAsyncResultType.GetField("m_AsyncCallback", NonPublicInstance)!.GetValue(result)!;
        wrapper((IAsyncResult)result);

        meterProvider.ForceFlush();
        var metric = Assert.Single(metrics, metric => metric.Name == "http.client.request.duration");
        var points = new List<MetricPoint>();
        foreach (var point in metric.GetMetricPoints())
        {
            points.Add(point);
        }

        var metricPoint = Assert.Single(points);
        var attributes = new Dictionary<string, object?>();
        foreach (var tag in metricPoint.Tags)
        {
            attributes[tag.Key] = tag.Value;
        }

        Assert.Equal(80, attributes[SemanticConventions.AttributeServerPort]);
    }

    [Theory]
    [InlineData(false, "virtual.example", 8080)]
    [InlineData(true, "origin.example", 80)]
    public void TestHostOverrideRespectsRequestTargetForm(bool useProxy, string expectedAddress, int expectedPort)
    {
        var metrics = new List<Metric>();
        using var meterProvider = Sdk.CreateMeterProviderBuilder()
            .AddHttpClientInstrumentation()
            .AddInMemoryExporter(metrics)
            .Build();
        using var eventRecords = new ActivitySourceRecorder();

        const BindingFlags NonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;
        var request = (HttpWebRequest)WebRequest.Create(new Uri(useProxy ? "http://origin.example/" : "http://127.0.0.1/"));
        request.Proxy = useProxy ? new WebProxy("http://127.0.0.1:8888", false) : null;
        request.Host = "virtual.example:8080";
        Assert.True(request.RequestUri.IsDefaultPort);
        var result = CreateWriteResult(request);

        HttpWebRequestActivitySource.ProcessRequestInCallerContext(request);

        var startActivity = Assert.Single(eventRecords.Records, record => record.Key == "Start").Value;
        Assert.Equal(expectedAddress, startActivity.GetTagValue(SemanticConventions.AttributeServerAddress));
        Assert.Equal(expectedPort, startActivity.GetTagValue(SemanticConventions.AttributeServerPort));

        var lazyAsyncResultType = typeof(ServicePoint).Assembly.GetType("System.Net.LazyAsyncResult", throwOnError: true)!;
        lazyAsyncResultType.GetField("m_Result", NonPublicInstance)!.SetValue(result, new WebException("failed"));
        var wrapper = (AsyncCallback)lazyAsyncResultType.GetField("m_AsyncCallback", NonPublicInstance)!.GetValue(result)!;
        wrapper((IAsyncResult)result);

        Assert.Single(eventRecords.Records, record => record.Key == "Stop");
        meterProvider.ForceFlush();
        var metric = Assert.Single(metrics, item => item.Name == "http.client.request.duration");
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

        Assert.Equal(expectedAddress, attributes[SemanticConventions.AttributeServerAddress]);
        Assert.Equal(expectedPort, attributes[SemanticConventions.AttributeServerPort]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TestCrossHostRedirectPreservesOriginalMetricAuthority(bool enableTracing)
    {
        var metrics = new List<Metric>();
        using var meterProvider = Sdk.CreateMeterProviderBuilder()
            .AddHttpClientInstrumentation()
            .AddInMemoryExporter(metrics)
            .Build();
        using var eventRecords = enableTracing ? new ActivitySourceRecorder() : null;

        const BindingFlags NonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;
        var request = (HttpWebRequest)WebRequest.Create(new Uri("http://127.0.0.1/"));
        request.Proxy = null;
        var result = CreateWriteResult(request);

        HttpWebRequestActivitySource.ProcessRequestInCallerContext(request);

        // A redirect updates the destination URI while RequestUri remains the original URI.
        typeof(HttpWebRequest).GetField("_Uri", NonPublicInstance)!.SetValue(request, new Uri("http://localhost/"));
        Assert.Equal("127.0.0.1", request.RequestUri.Host);
        Assert.Equal("localhost", request.Host);

        var lazyAsyncResultType = typeof(ServicePoint).Assembly.GetType("System.Net.LazyAsyncResult", throwOnError: true)!;
        lazyAsyncResultType.GetField("m_Result", NonPublicInstance)!.SetValue(result, new WebException("failed"));
        var wrapper = (AsyncCallback)lazyAsyncResultType.GetField("m_AsyncCallback", NonPublicInstance)!.GetValue(result)!;
        wrapper((IAsyncResult)result);

        if (enableTracing)
        {
            var activity = Assert.Single(eventRecords!.Records, record => record.Key == "Stop").Value;
            Assert.Equal("127.0.0.1", activity.GetTagValue(SemanticConventions.AttributeServerAddress));
            Assert.Equal(80, activity.GetTagValue(SemanticConventions.AttributeServerPort));
        }

        meterProvider.ForceFlush();
        var metric = Assert.Single(metrics, item => item.Name == "http.client.request.duration");
        var points = new List<MetricPoint>();
        foreach (var point in metric.GetMetricPoints())
        {
            points.Add(point);
        }

        var attributes = new Dictionary<string, object?>();
        foreach (var tag in Assert.Single(points).Tags)
        {
            attributes[tag.Key] = tag.Value;
        }

        Assert.Equal("127.0.0.1", attributes[SemanticConventions.AttributeServerAddress]);
        Assert.Equal(80, attributes[SemanticConventions.AttributeServerPort]);
    }

    [Fact]
    public async Task TestMetricsOnlyRedirectRecordsOneDuration()
    {
        var metrics = new List<Metric>();
        using var meterProvider = Sdk.CreateMeterProviderBuilder()
            .AddHttpClientInstrumentation()
            .AddInMemoryExporter(metrics)
            .Build();

        var request = (HttpWebRequest)WebRequest.Create(new Uri(this.BuildRequestUrl(queryString: "redirects=1")));
        using var response = (HttpWebResponse)await request.GetResponseAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        meterProvider.ForceFlush();
        var metric = Assert.Single(metrics, item => item.Name == "http.client.request.duration");
        var points = new List<MetricPoint>();
        foreach (var point in metric.GetMetricPoints())
        {
            points.Add(point);
        }

        Assert.Equal(1, Assert.Single(points).GetHistogramCount());
    }

    /// <summary>
    /// Test request connection exception: reflection hook does not throw.
    /// </summary>
    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    public async Task TestSecureTransportFailureRequest(string method)
    {
        // Use a local TLS server with an untrusted self-signed certificate so that
        // certificate validation fails without depending on an external host.
        using var certificate = CreateUntrustedCertificate();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var url = $"https://localhost:{port}/";

        using var serverCts = new CancellationTokenSource();
        var serverTask = Task.Run(AcceptConnectionsAsync, TestContext.Current.CancellationToken);

        async Task AcceptConnectionsAsync()
        {
            while (!serverCts.IsCancellationRequested)
            {
                try
                {
                    using var tcpClient = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    using var sslStream = new SslStream(tcpClient.GetStream(), leaveInnerStreamOpen: false);
                    await sslStream.AuthenticateAsServerAsync(certificate).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // The client is expected to abort the handshake, or the listener to be stopped.
                }
            }
        }

        using var eventRecords = new ActivitySourceRecorder();

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));

            using (var client = new HttpClient())
            {
                var ex = await Assert.ThrowsAnyAsync<Exception>(() =>
                {
                    return method == "GET"
                        ? client.GetAsync(new Uri(url), timeout.Token)
                        : client.PostAsync(new Uri(url), new StringContent("hello world"), timeout.Token);
                });
                Assert.IsType<HttpRequestException>(ex);
            }
        }
        finally
        {
            serverCts.Cancel();
            listener.Stop();
            await serverTask;
        }

        // We should have one Start event and one Stop event with an exception.
        Assert.Equal(2, eventRecords.Records.Count);
        Assert.Equal(1, eventRecords.Records.Count(rec => rec.Key == "Start"));
        Assert.Equal(1, eventRecords.Records.Count(rec => rec.Key == "Stop"));

        var activity = AssertFirstEventWasStart(eventRecords);
        VerifyActivityStartTags("localhost", port, method, url, activity);

        Assert.True(eventRecords.Records.TryDequeue(out var exceptionEvent));
        Assert.Equal("Stop", exceptionEvent.Key);

        Assert.NotEqual(ActivityStatusCode.Unset, exceptionEvent.Value.Status);
        Assert.Null(exceptionEvent.Value.StatusDescription);
    }

    /// <summary>
    /// Test request connection retry: reflection hook does not throw.
    /// </summary>
    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    public async Task TestSecureTransportRetryFailureRequest(string method)
    {
        // This test sends an https request to an endpoint only set up for http.
        // It should retry. What we want to test for is 1 start, 1 exception event even
        // though multiple are actually sent.

        var url = this.BuildRequestUrl(useHttps: true);

        using var eventRecords = new ActivitySourceRecorder();

        using (var client = new HttpClient())
        {
            var ex = await Assert.ThrowsAnyAsync<Exception>(() =>
            {
                return method == "GET"
                    ? client.GetAsync(new Uri(url), TestContext.Current.CancellationToken)
                    : client.PostAsync(new Uri(url), new StringContent("hello world"), TestContext.Current.CancellationToken);
            });
            Assert.True(ex is HttpRequestException);
        }

        // We should have one Start event and one Stop event with an exception.
        Assert.Equal(2, eventRecords.Records.Count);
        Assert.Equal(1, eventRecords.Records.Count(rec => rec.Key == "Start"));
        Assert.Equal(1, eventRecords.Records.Count(rec => rec.Key == "Stop"));

        var activity = AssertFirstEventWasStart(eventRecords);
        VerifyActivityStartTags(this.uri.Host, this.uri.Port, method, url, activity);

        Assert.True(eventRecords.Records.TryDequeue(out var exceptionEvent));
        Assert.Equal("Stop", exceptionEvent.Key);

        Assert.NotEqual(ActivityStatusCode.Unset, exceptionEvent.Value.Status);
        Assert.Null(exceptionEvent.Value.StatusDescription);
    }

    [Fact]
    public async Task TestHttpsProxyConnectUsesTunnelDestinationAuthority()
    {
        const string TargetHost = "origin.example";
        const int TargetPort = 7443;

        var proxy = new TcpListener(IPAddress.Loopback, 0);
        proxy.Start();

        try
        {
            var proxyPort = ((IPEndPoint)proxy.LocalEndpoint).Port;
            using var eventRecords = new ActivitySourceRecorder();
            var connectMetrics = new ConcurrentQueue<(object? Address, object? Port)>();
            using var meterListener = ListenForDuration((_, _, tags, _) =>
            {
                var values = tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value);
                if (values[SemanticConventions.AttributeHttpRequestMethod] is "CONNECT")
                {
                    connectMetrics.Enqueue((values[SemanticConventions.AttributeServerAddress], values[SemanticConventions.AttributeServerPort]));
                }
            });

            var serverTask = Task.Run(ReadConnectRequest, TestContext.Current.CancellationToken);

            var request = (HttpWebRequest)WebRequest.Create(new Uri($"https://{TargetHost}:{TargetPort}/"));
            request.Proxy = new WebProxy($"http://127.0.0.1:{proxyPort}", false);
            request.Timeout = 5000;
            var failure = await Assert.ThrowsAsync<WebException>(() => Task.Run(SendRequest, TestContext.Current.CancellationToken));

            void SendRequest()
            {
                using var response = request.GetResponse();
            }

            Assert.Equal(WebExceptionStatus.ProtocolError, failure.Status);
            Assert.Same(serverTask, await Task.WhenAny(serverTask, Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken)));
            var (requestLine, host) = await serverTask;
            Assert.Equal($"CONNECT {TargetHost}:{TargetPort} HTTP/1.1", requestLine);
            Assert.Equal($"Host: {TargetHost}:{TargetPort}", host);

            var connect = Assert.Single(eventRecords.Records, record => record.Key == "Stop" && record.Value.DisplayName == "CONNECT").Value;
            Assert.Equal(TargetHost, connect.GetTagValue(SemanticConventions.AttributeServerAddress));
            Assert.Equal(TargetPort, connect.GetTagValue(SemanticConventions.AttributeServerPort));

            var duration = Assert.Single(connectMetrics);
            Assert.Equal(TargetHost, duration.Address);
            Assert.Equal(TargetPort, duration.Port);
        }
        finally
        {
            proxy.Stop();
        }

        (string? RequestLine, string? Host) ReadConnectRequest()
        {
            using var client = proxy.AcceptTcpClient();
            client.ReceiveTimeout = 5000;
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII);
            var requestLine = reader.ReadLine();
            string? host = null;
            while (reader.ReadLine() is { Length: > 0 } header)
            {
                if (header.StartsWith("Host:", StringComparison.OrdinalIgnoreCase))
                {
                    host = header;
                }
            }

            // Reject the tunnel so all traffic stays on loopback and no TLS server is needed.
            var response = Encoding.ASCII.GetBytes("HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\nContent-Length: 0\r\n\r\n");
            stream.Write(response, 0, response.Length);
            return (requestLine, host);
        }
    }

    [Fact]
    public async Task TestTransientConnectionFailureRetrySucceedsOnce()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var url = $"http://127.0.0.1:{port}/retry";

        var serverTask = Task.Run(
            async () =>
            {
                using var firstConnection = await listener.AcceptTcpClientAsync();
                using var firstStream = firstConnection.GetStream();
                await ReadRequestHeaders(firstStream);
                firstConnection.Client.Shutdown(SocketShutdown.Send);

                using var secondConnection = await listener.AcceptTcpClientAsync();
                using var secondStream = secondConnection.GetStream();
                await ReadRequestHeaders(secondStream);
                var response = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok");
                await secondStream.WriteAsync(response, 0, response.Length, TestContext.Current.CancellationToken);
            },
            TestContext.Current.CancellationToken);

        try
        {
            using var eventRecords = new ActivitySourceRecorder();
            var request = (HttpWebRequest)WebRequest.Create(new Uri(url));
            request.Timeout = 10000;
            request.Proxy = null;

            using var response = (HttpWebResponse)await Task.Run(() => request.GetResponse(), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using (var reader = new StreamReader(response.GetResponseStream()))
            {
                Assert.Equal("ok", reader.ReadToEnd());
            }

            await serverTask;

            Assert.Equal(1, eventRecords.Records.Count(rec => rec.Key == "Start"));
            var stoppedActivity = Assert.Single(eventRecords.Records, rec => rec.Key == "Stop").Value;
            Assert.Equal(ActivityStatusCode.Unset, stoppedActivity.Status);
        }
        finally
        {
            listener.Stop();
        }

        static async Task ReadRequestHeaders(NetworkStream stream)
        {
            var lastFour = 0;
            var bytes = new byte[1];
            for (var i = 0; i < 8192 && lastFour != 0x0D0A0D0A; i++)
            {
                if (await stream.ReadAsync(bytes, 0, 1, TestContext.Current.CancellationToken) == 0)
                {
                    throw new EndOfStreamException();
                }

                lastFour = (lastFour << 8) | bytes[0];
            }

            Assert.Equal(0x0D0A0D0A, lastFour);
        }
    }

    [Fact]
    public async Task TestInvalidBaggage()
    {
        validateBaggage = true;
        Baggage
            .SetBaggage("key", "value")
            .SetBaggage("bad/key", "value")
            .SetBaggage("goodkey", "bad/value");

        using var eventRecords = new ActivitySourceRecorder();

        using (var client = new HttpClient())
        {
            (await client.GetAsync(new Uri(this.BuildRequestUrl()), TestContext.Current.CancellationToken)).Dispose();
        }

        Assert.Equal(2, eventRecords.Records.Count);
        Assert.Equal(1, eventRecords.Records.Count(rec => rec.Key == "Start"));
        Assert.Equal(1, eventRecords.Records.Count(rec => rec.Key == "Stop"));

        validateBaggage = false;
    }

    /// <summary>
    /// Test to make sure every event record has the right dynamic properties.
    /// </summary>
    [Fact]
    public async Task TestMultipleConcurrentRequests()
    {
        ServicePointManager.DefaultConnectionLimit = int.MaxValue;
        using var parentActivity = new Activity("parent").Start();
        using var eventRecords = new ActivitySourceRecorder();

        Dictionary<Uri, Tuple<WebRequest, WebResponse>?> requestData = [];
        for (var i = 0; i < 10; i++)
        {
            var uriWithRedirect = new Uri(this.BuildRequestUrl(queryString: $"q={i}&redirects=3"));

            requestData[uriWithRedirect] = null;
        }

        // Issue all requests simultaneously
        using var httpClient = new HttpClient();
        Dictionary<Uri, Task<HttpResponseMessage>> tasks = [];

        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        foreach (var url in requestData.Keys)
        {
            tasks.Add(url, httpClient.GetAsync(url, cts.Token));
        }

        // wait up to 10 sec for all requests and suppress exceptions
        await Task.WhenAll(tasks.Select(t => t.Value).ToArray()).ContinueWith(async _ =>
        {
            foreach (var task in tasks)
            {
                (await task.Value)?.Dispose();
            }
        });

        // Examine the result. Make sure we got all successful requests.

        // Just make sure some events are written, to confirm we successfully subscribed to it. We should have
        // exactly 1 Start event per request and exactly 1 Stop event per response (if request succeeded)
        var successfulTasks = tasks.Where(t => t.Value.Status == TaskStatus.RanToCompletion);

        Assert.Equal(tasks.Count, eventRecords.Records.Count(rec => rec.Key == "Start"));
        Assert.Equal(successfulTasks.Count(), eventRecords.Records.Count(rec => rec.Key == "Stop"));

        // Check to make sure: We have a WebRequest and a WebResponse for each successful request
        foreach (var pair in eventRecords.Records)
        {
            var activity = pair.Value;

            Assert.True(
                pair.Key is "Start" or "Stop",
                "An unexpected event of name " + pair.Key + "was received");
        }
    }

    [Fact]
    public async Task TestQueuedRequestUsesContextOfItsOwnCaller()
    {
        var originalOptions = HttpWebRequestActivitySource.TracingOptions;
        try
        {
            // The options used by the other tests verify the headers of every request against a single caller.
            HttpWebRequestActivitySource.TracingOptions = new HttpClientTraceInstrumentationOptions
            {
                DisableUrlQueryRedaction = true,
            };

            using var eventRecords = new ActivitySourceRecorder();

            // A single connection: the second request has to wait until the first response has been read.
            ServicePointManager.FindServicePoint(new Uri(this.BuildRequestUrl())).ConnectionLimit = 1;

            // The helpers are called directly (not via Task.Run) so that the call that submits each request
            // has returned before the next step: the changes they make to the ambient context do not leak
            // into this method as they are undone when the first await in the helper yields.
            var firstRequest = this.SendRequestWithOwnContextAsync("first", this.BuildRequestUrl(queryString: "q=first&hold=1"));
            var secondRequest = this.SendRequestWithOwnContextAsync("second", this.BuildRequestUrl(queryString: "q=second"));

            // The first request holds the only connection until the server answers, so the second request
            // cannot complete GetRequestStreamAsync(), and so cannot complete at all, until it is released.
            Assert.False(secondRequest.IsCompleted);
            Assert.True(await WaitForAsync(() => !this.traceparentHeaders.IsEmpty), "The server did not receive the first request.");
            Assert.False(secondRequest.IsCompleted);
            Assert.Single(this.traceparentHeaders);

            this.releaseHeldResponses.Set();

            var parents = await Task.WhenAll(firstRequest, secondRequest);
            var firstParent = parents[0];
            var secondParent = parents[1];
            Assert.NotEqual(firstParent.TraceId, secondParent.TraceId);

            Assert.Equal(2, eventRecords.Records.Count(rec => rec.Key == "Start"));
            Assert.Equal(2, eventRecords.Records.Count(rec => rec.Key == "Stop"));

            var secondActivity = Assert.Single(
                eventRecords.Records,
                rec => rec.Key == "Start" && ((string?)rec.Value.GetTagValue(SemanticConventions.AttributeUrlFull))?.Contains("q=second") == true).Value;
            Assert.Equal(secondParent.TraceId, secondActivity.TraceId);
            Assert.Equal(secondParent.SpanId, secondActivity.ParentSpanId);

            // The server received the held request first, then the queued one.
            Assert.True(this.traceparentHeaders.TryDequeue(out var firstTraceparent));
            Assert.True(this.traceparentHeaders.TryDequeue(out var secondTraceparent));
            Assert.Contains(firstParent.TraceId.ToHexString(), Assert.Single(firstTraceparent!));
            Assert.Contains(secondParent.TraceId.ToHexString(), Assert.Single(secondTraceparent!));

            Assert.True(this.baggageHeaders.TryDequeue(out var firstBaggage));
            Assert.True(this.baggageHeaders.TryDequeue(out var secondBaggage));
            Assert.Equal("k=first", firstBaggage);
            Assert.Equal("k=second", secondBaggage);
        }
        finally
        {
            HttpWebRequestActivitySource.TracingOptions = originalOptions;
        }
    }

    /// <summary>
    /// A queued request can be started by another thread before the caller's Begin* has returned and so
    /// before its context has been captured. The context of that other thread must not be used for the
    /// request, the thread must not wait for the caller (it holds the connection lock the caller may be
    /// waiting for), and the ambient context of the thread must be left as it was found. When the request
    /// completes in the context of its caller, the original callback must still see the caller's activity.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TestRequestWithoutCapturedContextDoesNotUseContextOfCurrentThread(bool stopActivity)
    {
        var originalOptions = HttpWebRequestActivitySource.TracingOptions;
        try
        {
            HttpWebRequestActivitySource.TracingOptions = new HttpClientTraceInstrumentationOptions
            {
                DisableUrlQueryRedaction = true,
            };

            using var eventRecords = new ActivitySourceRecorder();

            // Make the request look like it is still being posted by Begin* on another thread:
            // it has a ContextAwareResult that has not captured a context and whose posting lock is held.
            const BindingFlags NonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;
            var request = (HttpWebRequest)WebRequest.Create(new Uri(this.BuildRequestUrl()));
            var resultType = typeof(ServicePoint).Assembly.GetType("System.Net.ContextAwareResult", throwOnError: true)!;
            Activity? activityObservedByCallback = null;
            AsyncCallback originalCallback = _ => activityObservedByCallback = Activity.Current;
            var result = Activator.CreateInstance(resultType, NonPublicInstance, null, [false, true, request, null, originalCallback], null)!;
            typeof(HttpWebRequest).GetField("_WriteAResult", NonPublicInstance)!.SetValue(request, result);
            var postingLock = resultType.GetMethod("StartPostingAsyncOp", NonPublicInstance, null, Type.EmptyTypes, null)!.Invoke(result, null)!;

            using var lockHeld = new ManualResetEventSlim();
            using var releaseLock = new ManualResetEventSlim();
            var lockHolder = Task.Factory.StartNew(
                () =>
                {
                    lock (postingLock)
                    {
                        lockHeld.Set();
                        releaseLock.Wait();
                    }
                },
                TaskCreationOptions.LongRunning);

            try
            {
                Assert.True(lockHeld.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));

                using var unrelatedActivity = new Activity("unrelated").SetIdFormat(ActivityIdFormat.W3C).Start();
                var startRequest = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var scenario = Task.Run(async () =>
                {
                    await startRequest.Task.ConfigureAwait(false);
                    Assert.Equal(stopActivity, unrelatedActivity.IsStopped);
                    Assert.Same(unrelatedActivity, Activity.Current);
                    Baggage.SetBaggage("k", "unrelated");

                    HttpWebRequestActivitySource.ProcessRequestInCallerContext(request);

                    return (Current: Activity.Current, Baggage: Baggage.Current.GetBaggage("k"));
                });

                if (stopActivity)
                {
                    unrelatedActivity.Stop();
                }

                startRequest.SetResult(true);

                // If the thread waited for the posting lock, the request would not be processed until it is released.
                var completed = await Task.WhenAny(scenario, Task.Delay(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
                Assert.Same(scenario, completed);

                var (currentActivity, currentBaggage) = await scenario;
                unrelatedActivity.Stop();

                // The ambient context of the thread is as it was found.
                Assert.Same(unrelatedActivity, currentActivity);
                Assert.Equal("unrelated", currentBaggage);

                // The request is traced as if it had no parent, and nothing of the unrelated context was propagated.
                var clientActivity = Assert.Single(eventRecords.Records, rec => rec.Key == "Start").Value;
                Assert.Null(clientActivity.ParentId);
                Assert.NotEqual(unrelatedActivity.TraceId, clientActivity.TraceId);

                var traceparent = request.Headers["traceparent"];
                Assert.NotNull(traceparent);
                Assert.Contains(clientActivity.TraceId.ToHexString(), traceparent);
                Assert.DoesNotContain(unrelatedActivity.TraceId.ToHexString(), traceparent);
                Assert.Null(request.Headers["baggage"]);

                // The framework completes the request in the context captured for its caller. The span of the
                // request has no parent, but the original callback must still see the activity of the caller.
                var lazyAsyncResultType = typeof(ServicePoint).Assembly.GetType("System.Net.LazyAsyncResult", throwOnError: true)!;
                var completion = Task.Run(() =>
                {
                    using var caller = new Activity("caller")
                        .SetIdFormat(ActivityIdFormat.W3C)
                        .Start();

                    lazyAsyncResultType.GetField("m_Result", NonPublicInstance)!.SetValue(result, new WebException("failed"));
                    var wrapper = (AsyncCallback)lazyAsyncResultType.GetField("m_AsyncCallback", NonPublicInstance)!.GetValue(result)!;
                    wrapper((IAsyncResult)result);

                    return (Caller: caller, Current: Activity.Current);
                });

                var (callerActivity, currentAfterCompletion) = await completion;

                Assert.Single(eventRecords.Records, rec => rec.Key == "Stop");
                Assert.Same(callerActivity, activityObservedByCallback);
                Assert.Same(callerActivity, currentAfterCompletion);
            }
            finally
            {
                releaseLock.Set();
                await lockHolder;
            }
        }
        finally
        {
            HttpWebRequestActivitySource.TracingOptions = originalOptions;
        }
    }

    private static Activity AssertFirstEventWasStart(ActivitySourceRecorder eventRecords)
    {
        Assert.True(eventRecords.Records.TryDequeue(out var startEvent));
        Assert.Equal("Start", startEvent.Key);
        return startEvent.Value;
    }

    private static void VerifyHeaders(HttpWebRequest startRequest)
    {
        var tracestate = startRequest.Headers["tracestate"];
        Assert.Equal("some=state", tracestate);

        var baggage = startRequest.Headers["baggage"];
        Assert.Equal("k=v", baggage);

        var traceparent = startRequest.Headers["traceparent"];
        Assert.NotNull(traceparent);
        Assert.Matches("^[0-9a-f]{2}-[0-9a-f]{32}-[0-9a-f]{16}-[0-9a-f]{2}$", traceparent);
    }

    private static X509Certificate2 CreateUntrustedCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var ephemeral = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

        // SChannel cannot use ephemeral keys for server authentication, so round-trip via PFX.
        return new X509Certificate2(ephemeral.Export(X509ContentType.Pfx), string.Empty, X509KeyStorageFlags.UserKeySet);
    }

    private static void VerifyActivityStartTags(string netPeerName, int? netPeerPort, string method, string url, Activity activity)
    {
        Assert.NotNull(activity.TagObjects);
        Assert.Equal(method, activity.GetTagValue(SemanticConventions.AttributeHttpRequestMethod));
        if (netPeerPort != null)
        {
            Assert.Equal(netPeerPort, activity.GetTagValue(SemanticConventions.AttributeServerPort));
        }

        Assert.Equal(netPeerName, activity.GetTagValue(SemanticConventions.AttributeServerAddress));

        Assert.Equal(url, activity.GetTagValue(SemanticConventions.AttributeUrlFull));
    }

    private static void VerifyActivityStopTags(int statusCode, Activity activity)
        => Assert.Equal(statusCode, activity.GetTagValue(SemanticConventions.AttributeHttpResponseStatusCode));

    private static void ValidateBaggage(HttpWebRequest request)
    {
        var baggage = request.Headers["baggage"].Split(',');

        Assert.Equal(3, baggage.Length);
        Assert.Contains("key=value", baggage);
        Assert.Contains("bad%2Fkey=value", baggage);
        Assert.Contains("goodkey=bad%2Fvalue", baggage);
    }

    private static object CreateWriteResult(HttpWebRequest request, AsyncCallback? callback = null)
    {
        const BindingFlags NonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;
        var resultType = typeof(ServicePoint).Assembly.GetType("System.Net.ContextAwareResult", throwOnError: true)!;
        var result = Activator.CreateInstance(resultType, NonPublicInstance, null, [false, true, request, null, callback], null)!;
        typeof(HttpWebRequest).GetField("_WriteAResult", NonPublicInstance)!.SetValue(request, result);
        return result;
    }

    private static IList CreateWriteList(ArrayList requests, object connection)
    {
        var writeListType = typeof(HttpWebRequestActivitySource).GetNestedType("HttpWebRequestArrayList", BindingFlags.NonPublic)!;
        return (IList)Activator.CreateInstance(
            writeListType,
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
            null,
            [requests, connection],
            null)!;
    }

    private static MeterListener ListenForDuration(MeasurementCallback<double> callback)
    {
        var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter == HttpWebRequestActivitySource.WebRequestMeter &&
                instrument.Name == "http.client.request.duration")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback(callback);
        listener.Start();
        return listener;
    }

    private static async Task<bool> WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                return false;
            }

            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        return true;
    }

    private string BuildRequestUrl(bool useHttps = false, string path = "echo", string? queryString = null)
        => $"{(useHttps ? "https" : "http")}://{this.uri.Host}:{this.uri.Port}/{path}{(string.IsNullOrWhiteSpace(queryString) ? string.Empty : $"?{queryString}")}";

    /// <summary>
    /// Sends a POST under a parent activity and baggage of its own and returns the parent.
    /// </summary>
    private async Task<Activity> SendRequestWithOwnContextAsync(string name, string url)
    {
        var parent = new Activity(name)
            .SetIdFormat(ActivityIdFormat.W3C)
            .Start();

        Baggage.SetBaggage("k", name);

        // A request with a body is never pipelined, so it waits when the connection is busy.
        var body = Encoding.UTF8.GetBytes("hello world");
        var webRequest = (HttpWebRequest)WebRequest.Create(new Uri(url));
        webRequest.Method = "POST";
        webRequest.ContentLength = body.Length;

        using (var stream = await webRequest.GetRequestStreamAsync())
        {
            await stream.WriteAsync(body, 0, body.Length);
        }

        using (var webResponse = (HttpWebResponse)await webRequest.GetResponseAsync())
        using (var reader = new StreamReader(webResponse.GetResponseStream()))
        {
            await reader.ReadToEndAsync();
        }

        parent.Stop();

        return parent;
    }

    private void CleanUpActivity()
    {
        while (Activity.Current != null)
        {
            Activity.Current.Stop();
        }
    }

    /// <summary>
    /// <see cref="ActivitySourceRecorder"/> is a helper class for recording <see cref="HttpWebRequestActivitySource.ActivitySourceName"/> events.
    /// </summary>
    private class ActivitySourceRecorder : IDisposable
    {
        private readonly Action<KeyValuePair<string, Activity>>? onEvent;
        private readonly ActivityListener activityListener;

        public ActivitySourceRecorder(Action<KeyValuePair<string, Activity>>? onEvent = null, ActivitySamplingResult activitySamplingResult = ActivitySamplingResult.AllDataAndRecorded)
        {
            this.activityListener = new ActivityListener
            {
                ShouldListenTo = activitySource => activitySource.Name == HttpWebRequestActivitySource.ActivitySourceName,
                ActivityStarted = this.ActivityStarted,
                ActivityStopped = this.ActivityStopped,
                Sample = (ref _) => activitySamplingResult,
            };

            ActivitySource.AddActivityListener(this.activityListener);

            this.onEvent = onEvent;
        }

        public ConcurrentQueue<KeyValuePair<string, Activity>> Records { get; } = new ConcurrentQueue<KeyValuePair<string, Activity>>();

        public void Dispose()
            => this.activityListener.Dispose();

        public void ActivityStarted(Activity activity) => this.Record("Start", activity);

        public void ActivityStopped(Activity activity) => this.Record("Stop", activity);

        private void Record(string eventName, Activity activity)
        {
            var record = new KeyValuePair<string, Activity>(eventName, activity);

            this.Records.Enqueue(record);
            this.onEvent?.Invoke(record);
        }
    }
}
#endif

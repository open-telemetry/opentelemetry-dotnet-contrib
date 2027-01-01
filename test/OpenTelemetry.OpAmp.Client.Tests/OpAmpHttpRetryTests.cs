// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

#if NETFRAMEWORK
using System.Net.Http;
#endif

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using OpAmp.Proto.V1;
using OpenTelemetry.OpAmp.Client.Internal;
using OpenTelemetry.OpAmp.Client.Internal.Transport.Http;
using OpenTelemetry.OpAmp.Client.Messages;
using OpenTelemetry.OpAmp.Client.Settings;
using OpenTelemetry.OpAmp.Client.Tests.Tools;

namespace OpenTelemetry.OpAmp.Client.Tests;

public class OpAmpHttpRetryTests
{
    [Fact]
    public async Task RetriesFailedHttpRequest_AndKeepsDataFromFailedFrame()
    {
        // The first request (identification) fails before the server responds, then requests succeed.
        var handler = new StubHttpMessageHandler((index, _) =>
            index == 0
                ? throw new HttpRequestException("Connection refused")
                : CreateResponse(HttpStatusCode.OK));

        using var client = CreateClient(handler, enableEffectiveConfig: true);
        var config = new EffectiveConfigFile("service: test"u8.ToArray(), "text/yaml", "config.yaml");

        await client.StartAsync(TestContext.Current.CancellationToken);

        // Data queued while the failed frame waits for its retry must not race ahead of it.
        client.SendEffectiveConfig([config]);

        await WaitForRequestsAsync(handler, 2, TimeSpan.FromSeconds(10));

        var requests = handler.GetRequests();
        var retried = requests[1].Message;

        Assert.NotNull(retried.AgentDescription);
        Assert.NotNull(retried.EffectiveConfig);
        Assert.Equal("service: test", retried.EffectiveConfig.ConfigMap.ConfigMap["config.yaml"].Body.ToStringUtf8());

        await StopClientAsync(client);
    }

    [Fact]
    public async Task RetriesFailedHttpRequest_MultipleAttemptsUntilSuccess()
    {
        var handler = new StubHttpMessageHandler((index, _) =>
            index < 2
                ? throw new HttpRequestException("Connection refused")
                : CreateResponse(HttpStatusCode.OK));

        using var client = CreateClient(handler);

        await client.StartAsync(TestContext.Current.CancellationToken);

        await WaitForRequestsAsync(handler, 3, TimeSpan.FromSeconds(10));

        var requests = handler.GetRequests();

        Assert.NotNull(requests[2].Message.AgentDescription);

        // Backoff grows between attempts.
        Assert.True(
            requests[1].Elapsed - requests[0].Elapsed >= TimeSpan.FromMilliseconds(300),
            $"Expected first retry after a backoff delay, retried after {(requests[1].Elapsed - requests[0].Elapsed).TotalMilliseconds} ms.");
        Assert.True(
            requests[2].Elapsed - requests[1].Elapsed >= TimeSpan.FromMilliseconds(700),
            $"Expected second retry after a longer backoff delay, retried after {(requests[2].Elapsed - requests[1].Elapsed).TotalMilliseconds} ms.");

        await StopClientAsync(client);
    }

    [Fact]
    public async Task RetriesServerUnavailableResponse_HonoringRetryAfter_AndMergesNewerData()
    {
        var handler = new StubHttpMessageHandler((index, _) =>
            index == 0
                ? CreateResponse(HttpStatusCode.ServiceUnavailable, TimeSpan.FromSeconds(2))
                : CreateResponse(HttpStatusCode.OK));

        using var client = CreateClient(handler, enableEffectiveConfig: true);
        var olderConfig = new EffectiveConfigFile("service: v1"u8.ToArray(), "text/yaml", "config.yaml");
        var newerConfig = new EffectiveConfigFile("service: v2"u8.ToArray(), "text/yaml", "config.yaml");

        await client.StartAsync(TestContext.Current.CancellationToken);

        // Both reports are queued while the failed frame waits: the retry must carry the latest state.
        client.SendEffectiveConfig([olderConfig]);
        client.SendEffectiveConfig([newerConfig]);

        await WaitForRequestsAsync(handler, 2, TimeSpan.FromSeconds(10));

        var requests = handler.GetRequests();
        var retried = requests[1].Message;

        Assert.NotNull(retried.AgentDescription);
        Assert.NotNull(retried.EffectiveConfig);
        Assert.Equal("service: v2", retried.EffectiveConfig.ConfigMap.ConfigMap["config.yaml"].Body.ToStringUtf8());

        var retryDelay = requests[1].Elapsed - requests[0].Elapsed;
        Assert.True(
            retryDelay >= TimeSpan.FromMilliseconds(1500),
            $"Expected Retry-After delay to be honored, retried after {retryDelay.TotalMilliseconds} ms.");

        await StopClientAsync(client);
    }

    [Fact]
    public async Task RetriesTooManyRequestsResponse_HonoringRetryAfter()
    {
        var handler = new StubHttpMessageHandler((index, _) =>
            index == 0
                ? CreateResponse((HttpStatusCode)429, TimeSpan.FromSeconds(1))
                : CreateResponse(HttpStatusCode.OK));

        using var client = CreateClient(handler);

        await client.StartAsync(TestContext.Current.CancellationToken);

        await WaitForRequestsAsync(handler, 2, TimeSpan.FromSeconds(5));

        var requests = handler.GetRequests();

        Assert.NotNull(requests[1].Message.AgentDescription);

        var retryDelay = requests[1].Elapsed - requests[0].Elapsed;
        Assert.True(
            retryDelay >= TimeSpan.FromMilliseconds(800),
            $"Expected Retry-After delay to be honored, retried after {retryDelay.TotalMilliseconds} ms.");

        await StopClientAsync(client);
    }

    [Fact]
    public async Task DoesNotRetryClientErrors()
    {
        var handler = new StubHttpMessageHandler((_, _) => CreateResponse(HttpStatusCode.BadRequest));

        using var client = CreateClient(handler, enableEffectiveConfig: true);
        var config = new EffectiveConfigFile("service: test"u8.ToArray(), "text/yaml", "config.yaml");

        await client.StartAsync(TestContext.Current.CancellationToken);
        client.SendEffectiveConfig([config]);

        await StopClientAsync(client);

        // Wait past the initial retry backoff and confirm that nothing was retried.
        await Task.Delay(TimeSpan.FromMilliseconds(800), TestContext.Current.CancellationToken);

        var requests = handler.GetRequests();

        Assert.Equal(3, requests.Length);
        Assert.NotNull(requests[0].Message.AgentDescription);
        Assert.Null(requests[0].Message.EffectiveConfig);
        Assert.NotNull(requests[1].Message.EffectiveConfig);
        Assert.Null(requests[1].Message.AgentDescription);
        Assert.NotNull(requests[2].Message.AgentDisconnect);
    }

    [Fact]
    public async Task StopAsync_AttemptsRetainedFrameOnceAndStopsRetries()
    {
        var handler = new StubHttpMessageHandler((index, _) =>
            index == 0
                ? CreateResponse(HttpStatusCode.ServiceUnavailable, TimeSpan.FromSeconds(30))
                : CreateResponse(HttpStatusCode.OK));

        using var client = CreateClient(handler);

        await client.StartAsync(TestContext.Current.CancellationToken);

        var stopwatch = Stopwatch.StartNew();
        await StopClientAsync(client);
        stopwatch.Stop();

        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(3),
            $"StopAsync should not wait for the retry delay, took {stopwatch.Elapsed.TotalMilliseconds} ms.");

        var requests = handler.GetRequests();

        Assert.Equal(3, requests.Length);
        Assert.NotNull(requests[0].Message.AgentDescription);
        Assert.NotNull(requests[1].Message.AgentDescription);
        Assert.NotNull(requests[2].Message.AgentDisconnect);

        // No retries are scheduled after the client stopped.
        await Task.Delay(TimeSpan.FromMilliseconds(700), TestContext.Current.CancellationToken);

        Assert.Equal(3, handler.RequestCount);
    }

    [Fact]
    public async Task Dispose_StopsPendingRetries()
    {
        var handler = new StubHttpMessageHandler((_, _) => CreateResponse(HttpStatusCode.ServiceUnavailable));

        var client = CreateClient(handler);

        await client.StartAsync(TestContext.Current.CancellationToken);

        client.Dispose();

        // Wait past the initial retry backoff and confirm that nothing was retried.
        await Task.Delay(TimeSpan.FromMilliseconds(1000), TestContext.Current.CancellationToken);

        Assert.Equal(1, handler.RequestCount);
    }

    [Theory]
    [InlineData(429, 5)]
    [InlineData(503, 7)]
    public async Task PlainHttpTransport_RetryableStatus_ReportsRetryAfterDelta(int statusCode, int retryAfterSeconds)
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            CreateResponse((HttpStatusCode)statusCode, TimeSpan.FromSeconds(retryAfterSeconds)));
        using var transport = CreateTransport(handler);
        var mockFrame = FrameGenerator.GenerateMockAgentFrame(false);

        var exception = await Assert.ThrowsAsync<OpAmpHttpRequestException>(
            () => transport.SendAsync(mockFrame.Frame, TestContext.Current.CancellationToken));

        Assert.Equal(TimeSpan.FromSeconds(retryAfterSeconds), exception.RetryAfter);
    }

    [Fact]
    public async Task PlainHttpTransport_TooManyRequests_ReportsRetryAfterDate()
    {
        var retryAt = DateTimeOffset.UtcNow.AddSeconds(20);
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            var response = CreateResponse((HttpStatusCode)429);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(retryAt);
            return response;
        });
        using var transport = CreateTransport(handler);
        var mockFrame = FrameGenerator.GenerateMockAgentFrame(false);

        var exception = await Assert.ThrowsAsync<OpAmpHttpRequestException>(
            () => transport.SendAsync(mockFrame.Frame, TestContext.Current.CancellationToken));

        Assert.NotNull(exception.RetryAfter);
        Assert.InRange(exception.RetryAfter.Value, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task PlainHttpTransport_ServerErrorWithoutRetryAfter_ThrowsRetryableException()
    {
        // Retry-After is only defined for throttling responses; it is ignored on other server errors.
        var handler = new StubHttpMessageHandler((_, _) =>
            CreateResponse(HttpStatusCode.InternalServerError, TimeSpan.FromSeconds(5)));
        using var transport = CreateTransport(handler);
        var mockFrame = FrameGenerator.GenerateMockAgentFrame(false);

        var exception = await Assert.ThrowsAsync<OpAmpHttpRequestException>(
            () => transport.SendAsync(mockFrame.Frame, TestContext.Current.CancellationToken));

        Assert.Null(exception.RetryAfter);
    }

    [Fact]
    public async Task PlainHttpTransport_ClientError_ThrowsNonRetryableException()
    {
        var handler = new StubHttpMessageHandler((_, _) => CreateResponse(HttpStatusCode.BadRequest));
        using var transport = CreateTransport(handler);
        var mockFrame = FrameGenerator.GenerateMockAgentFrame(false);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => transport.SendAsync(mockFrame.Frame, TestContext.Current.CancellationToken));

        Assert.IsType<HttpRequestException>(exception);
    }

    private static OpAmpClient CreateClient(StubHttpMessageHandler handler, bool enableEffectiveConfig = false)
    {
        return new OpAmpClient(o =>
        {
            o.ServerUrl = new Uri("http://localhost:4320/v1/opamp");
            o.HttpClientFactory = () => new HttpClient(handler);
            o.Heartbeat.IsEnabled = false;
            o.Identification.AddIdentifyingAttribute("service.name", "opamp-retry-test");

            if (enableEffectiveConfig)
            {
                o.EffectiveConfigurationReporting.EnableReporting = true;
            }
        });
    }

    private static PlainHttpTransport CreateTransport(StubHttpMessageHandler handler)
    {
        var settings = new OpAmpClientSettings
        {
            ServerUrl = new Uri("http://localhost:4320/v1/opamp"),
            HttpClientFactory = () => new HttpClient(handler),
        };

        return new PlainHttpTransport(settings, new FrameProcessor());
    }

    private static HttpResponseMessage CreateResponse(HttpStatusCode statusCode, TimeSpan? retryAfter = null)
    {
        var response = new HttpResponseMessage(statusCode)
        {
            Content = new ByteArrayContent([]),
        };

        if (retryAfter is { } delay)
        {
            response.Headers.RetryAfter = new RetryConditionHeaderValue(delay);
        }

        return response;
    }

    private static async Task WaitForRequestsAsync(StubHttpMessageHandler handler, int count, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();

        while (handler.RequestCount < count)
        {
            if (stopwatch.Elapsed > timeout)
            {
                throw new TimeoutException($"Expected at least {count} HTTP requests but observed {handler.RequestCount}.");
            }

            await Task.Delay(10, TestContext.Current.CancellationToken).ConfigureAwait(true);
        }
    }

    private static async Task StopClientAsync(OpAmpClient client)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, TestContext.Current.CancellationToken);

        await client.StopAsync(linked.Token);
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<int, AgentToServer, HttpResponseMessage> responder;
        private readonly ConcurrentQueue<RequestRecord> requests = new();
        private readonly Stopwatch stopwatch = Stopwatch.StartNew();

        public StubHttpMessageHandler(Func<int, AgentToServer, HttpResponseMessage> responder)
        {
            this.responder = responder;
        }

        public int RequestCount => this.requests.Count;

        public RequestRecord[] GetRequests() => this.requests.ToArray();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
#if NET
            var body = await request.Content!.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
#else
            var body = await request.Content!.ReadAsByteArrayAsync().ConfigureAwait(false);
#endif
            var message = AgentToServer.Parser.ParseFrom(body);
            var index = this.requests.Count;

            this.requests.Enqueue(new RequestRecord(message, this.stopwatch.Elapsed));

            return this.responder(index, message);
        }
    }

    private sealed class RequestRecord(AgentToServer message, TimeSpan elapsed)
    {
        public AgentToServer Message { get; } = message;

        public TimeSpan Elapsed { get; } = elapsed;
    }
}

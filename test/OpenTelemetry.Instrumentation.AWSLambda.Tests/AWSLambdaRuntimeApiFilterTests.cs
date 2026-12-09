// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using OpenTelemetry.Instrumentation.AWSLambda.Implementation;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.AWSLambda.Tests;

[Collection("TracerProviderDependent")]
public class AWSLambdaRuntimeApiFilterTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExcludesRuntimeApiRequestsByDefaultInEitherRegistrationOrder(bool addHttpClientFirst)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var server = new LoopbackHttpServer();
        var runtimeApi = $"127.0.0.1:{server.Port}";
        using var env = EnvironmentVariableScope.Create(
            (AWSLambdaWrapper.RuntimeApiEnvVarName, runtimeApi),
            (AWSLambdaWrapper.DisableRuntimeApiFilterEnvVarName, null));

        var exportedItems = new List<Activity>();
        var builder = Sdk.CreateTracerProviderBuilder();

        if (addHttpClientFirst)
        {
            builder
                .AddHttpClientInstrumentation()
                .AddInMemoryExporter(exportedItems)
                .AddAWSLambdaConfigurations(opt => opt.DisableAwsXRayContextExtraction = true);
        }
        else
        {
            builder
                .AddAWSLambdaConfigurations(opt => opt.DisableAwsXRayContextExtraction = true)
                .AddHttpClientInstrumentation()
                .AddInMemoryExporter(exportedItems);
        }

        using (var tracerProvider = builder.Build())
        {
            using var httpClient = new HttpClient();

            _ = await httpClient.GetStringAsync(
                new Uri($"http://{runtimeApi}/2018-06-01/runtime/invocation/next"),
                cancellationToken);

            var context = new SampleLambdaContext();
            await AWSLambdaWrapper.TraceAsync(
                tracerProvider,
                async (_, _) =>
                {
                    _ = await httpClient.GetStringAsync(
                        new Uri($"http://localhost:{server.Port}/api/downstream"),
                        cancellationToken);
                    return "ok";
                },
                "input",
                context);

            using var responseContent = new StringContent("{}", Encoding.UTF8, "application/json");
            using var postResponse = await httpClient.PostAsync(
                new Uri($"http://{runtimeApi}/2018-06-01/runtime/invocation/{context.AwsRequestId}/response"),
                responseContent,
                cancellationToken);
            postResponse.EnsureSuccessStatusCode();
        }

        Assert.Equal(2, exportedItems.Count);
        var httpSpan = Assert.Single(exportedItems, a => a.Kind == ActivityKind.Client);
        var lambdaSpan = Assert.Single(exportedItems, a => a.Kind == ActivityKind.Server);
        Assert.Equal($"http://localhost:{server.Port}/api/downstream", httpSpan.GetTagValue("url.full"));
        Assert.Equal(lambdaSpan.SpanId, httpSpan.ParentSpanId);
    }

    [Fact]
    public async Task ExcludesIpv6RuntimeApiRequests()
    {
        if (!Socket.OSSupportsIPv6)
        {
            return;
        }

        var cancellationToken = TestContext.Current.CancellationToken;
        using var server = new LoopbackHttpServer(IPAddress.IPv6Loopback);
        var runtimeApi = $"[::1]:{server.Port}";
        using var env = EnvironmentVariableScope.Create(
            (AWSLambdaWrapper.RuntimeApiEnvVarName, runtimeApi),
            (AWSLambdaWrapper.DisableRuntimeApiFilterEnvVarName, null));

        var exportedItems = new List<Activity>();

        using (Sdk.CreateTracerProviderBuilder()
            .AddHttpClientInstrumentation()
            .AddInMemoryExporter(exportedItems)
            .AddAWSLambdaConfigurations()
            .Build())
        {
            using var httpClient = new HttpClient();
            _ = await httpClient.GetStringAsync(
                new Uri($"http://{runtimeApi}/2018-06-01/runtime/invocation/next"),
                cancellationToken);
        }

        Assert.Empty(exportedItems);
    }

    [Fact]
    public async Task PreservesUserConfiguredHttpClientFilter()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var server = new LoopbackHttpServer();
        var runtimeApi = $"127.0.0.1:{server.Port}";
        using var env = EnvironmentVariableScope.Create(
            (AWSLambdaWrapper.RuntimeApiEnvVarName, runtimeApi),
            (AWSLambdaWrapper.DisableRuntimeApiFilterEnvVarName, null));

        var exportedItems = new List<Activity>();

        using (Sdk.CreateTracerProviderBuilder()
            .AddHttpClientInstrumentation(options =>
            {
                options.FilterHttpRequestMessage = request =>
                    request.RequestUri is not { } uri ||
                    !uri.AbsolutePath.StartsWith("/health", StringComparison.Ordinal);
            })
            .AddAWSLambdaConfigurations()
            .AddInMemoryExporter(exportedItems)
            .Build())
        {
            using var httpClient = new HttpClient();
            _ = await httpClient.GetStringAsync(
                new Uri($"http://{runtimeApi}/2018-06-01/runtime/invocation/next"),
                cancellationToken);
            _ = await httpClient.GetStringAsync(
                new Uri($"http://localhost:{server.Port}/health"),
                cancellationToken);
            _ = await httpClient.GetStringAsync(
                new Uri($"http://localhost:{server.Port}/orders"),
                cancellationToken);
        }

        var activity = Assert.Single(exportedItems);
        Assert.Equal($"http://localhost:{server.Port}/orders", activity.GetTagValue("url.full"));
    }

    [Fact]
    public async Task RecordsRuntimeApiRequestsWhenDisabledViaOption()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var server = new LoopbackHttpServer();
        var runtimeApi = $"127.0.0.1:{server.Port}";
        using var env = EnvironmentVariableScope.Create(
            (AWSLambdaWrapper.RuntimeApiEnvVarName, runtimeApi),
            (AWSLambdaWrapper.DisableRuntimeApiFilterEnvVarName, null));

        var exportedItems = new List<Activity>();

        using (Sdk.CreateTracerProviderBuilder()
            .AddAWSLambdaConfigurations(options => options.DisableRuntimeApiFilter = true)
            .AddHttpClientInstrumentation()
            .AddInMemoryExporter(exportedItems)
            .Build())
        {
            using var httpClient = new HttpClient();
            _ = await httpClient.GetStringAsync(
                new Uri($"http://{runtimeApi}/2018-06-01/runtime/invocation/next"),
                cancellationToken);
        }

        var activity = Assert.Single(exportedItems);
        Assert.Equal($"http://{runtimeApi}/2018-06-01/runtime/invocation/next", activity.GetTagValue("url.full"));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData("false", false)]
    [InlineData("invalid", false)]
    [InlineData(null, false)]
    public async Task RespectsDisableRuntimeApiFilterEnvironmentVariable(string? envValue, bool expectRecorded)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var server = new LoopbackHttpServer();
        var runtimeApi = $"127.0.0.1:{server.Port}";
        using var env = EnvironmentVariableScope.Create(
            (AWSLambdaWrapper.RuntimeApiEnvVarName, runtimeApi),
            (AWSLambdaWrapper.DisableRuntimeApiFilterEnvVarName, envValue));

        var exportedItems = new List<Activity>();

        using (Sdk.CreateTracerProviderBuilder()
            .AddAWSLambdaConfigurations()
            .AddHttpClientInstrumentation()
            .AddInMemoryExporter(exportedItems)
            .Build())
        {
            using var httpClient = new HttpClient();
            _ = await httpClient.GetStringAsync(
                new Uri($"http://{runtimeApi}/2018-06-01/runtime/invocation/next"),
                cancellationToken);
        }

        if (expectRecorded)
        {
            var activity = Assert.Single(exportedItems);
            Assert.Equal($"http://{runtimeApi}/2018-06-01/runtime/invocation/next", activity.GetTagValue("url.full"));
        }
        else
        {
            Assert.Empty(exportedItems);
        }
    }

    [Fact]
    public async Task ExplicitOptionOverridesEnvironmentVariable()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var server = new LoopbackHttpServer();
        var runtimeApi = $"127.0.0.1:{server.Port}";
        using var env = EnvironmentVariableScope.Create(
            (AWSLambdaWrapper.RuntimeApiEnvVarName, runtimeApi),
            (AWSLambdaWrapper.DisableRuntimeApiFilterEnvVarName, "true"));

        var exportedItems = new List<Activity>();

        using (Sdk.CreateTracerProviderBuilder()
            .AddAWSLambdaConfigurations(options => options.DisableRuntimeApiFilter = false)
            .AddHttpClientInstrumentation()
            .AddInMemoryExporter(exportedItems)
            .Build())
        {
            using var httpClient = new HttpClient();
            _ = await httpClient.GetStringAsync(
                new Uri($"http://{runtimeApi}/2018-06-01/runtime/invocation/next"),
                cancellationToken);
        }

        Assert.Empty(exportedItems);
    }

    [Fact]
    public async Task DoesNotInjectTraceHeadersWhenHttpClientInstrumentationIsNotEnabled()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var server = new LoopbackHttpServer();
        var runtimeApi = $"127.0.0.1:{server.Port}";
        using var env = EnvironmentVariableScope.Create(
            (AWSLambdaWrapper.RuntimeApiEnvVarName, runtimeApi),
            (AWSLambdaWrapper.DisableRuntimeApiFilterEnvVarName, null));

        var exportedItems = new List<Activity>();

        using (Sdk.CreateTracerProviderBuilder()
            .AddAWSLambdaConfigurations()
            .AddInMemoryExporter(exportedItems)
            .Build())
        {
            using var httpClient = new HttpClient();
            _ = await httpClient.GetStringAsync(
                new Uri($"http://localhost:{server.Port}/application"),
                cancellationToken);
        }

        Assert.Empty(exportedItems);
        Assert.DoesNotContain("traceparent:", server.LastRequestRaw ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("127.0.0.1:9001", true, "127.0.0.1", 9001)]
    [InlineData(" 127.0.0.1:9001 ", true, "127.0.0.1", 9001)]
    [InlineData("sandbox.localdomain:9001", true, "sandbox.localdomain", 9001)]
    [InlineData("[::1]:9001", true, "[::1]", 9001)]
    [InlineData("127.0.0.1", true, "127.0.0.1", 80)]
    [InlineData("127.0.0.1:80", true, "127.0.0.1", 80)]
    [InlineData(null, false, null, 0)]
    [InlineData("", false, null, 0)]
    [InlineData("   ", false, null, 0)]
    [InlineData("127.0.0.1:9001/extra", false, null, 0)]
    [InlineData("http://127.0.0.1:9001", false, null, 0)]
    public void TryParseRuntimeApiEndpointHandlesExpectedFormats(
        string? value,
        bool expectedResult,
        string? expectedHost,
        int expectedPort)
    {
        var parsed = AWSLambdaRuntimeApiDiagnosticListener.TryParseRuntimeApiEndpoint(value, out var host, out var port);

        Assert.Equal(expectedResult, parsed);
        Assert.Equal(expectedHost, host);
        Assert.Equal(expectedPort, port);
    }

    private sealed class LoopbackHttpServer : IDisposable
    {
        private readonly TcpListener listener;
        private readonly CancellationTokenSource cts = new();
        private readonly Task acceptLoop;

        public LoopbackHttpServer(IPAddress? address = null)
        {
            this.listener = new TcpListener(address ?? IPAddress.Loopback, 0);
            this.listener.Start();
            this.Port = ((IPEndPoint)this.listener.LocalEndpoint).Port;
            this.acceptLoop = Task.Run(this.AcceptLoopAsync);
        }

        public int Port { get; }

        public string? LastRequestRaw { get; private set; }

        public void Dispose()
        {
            this.cts.Cancel();
            this.listener.Stop();
            try
            {
                this.acceptLoop.GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
            }

            this.cts.Dispose();
        }

        private async Task AcceptLoopAsync()
        {
            var responseBytes = Encoding.ASCII.GetBytes(
                "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}");

            while (!this.cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await this.listener.AcceptTcpClientAsync(this.cts.Token).ConfigureAwait(false);
                }
                catch (Exception) when (this.cts.IsCancellationRequested)
                {
                    break;
                }
                catch (SocketException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                using (client)
                {
                    var stream = client.GetStream();
                    var buffer = new byte[4096];
                    var read = await stream.ReadAsync(buffer, this.cts.Token).ConfigureAwait(false);
                    if (read > 0)
                    {
                        this.LastRequestRaw = Encoding.ASCII.GetString(buffer, 0, read);
                    }

                    await stream.WriteAsync(responseBytes, this.cts.Token).ConfigureAwait(false);
                }
            }
        }
    }
}

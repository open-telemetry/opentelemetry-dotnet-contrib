// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Runtime.CompilerServices;
using Grpc.Core;
using Grpc.Core.Interceptors;
using OpenTelemetry.Context;
using OpenTelemetry.Context.Propagation;

namespace OpenTelemetry.Instrumentation.GrpcCore.Tests;

public class ServerBaggageContextTests
{
    private const string CarrierVariable = "OTEL_GRPC_TEST_BAGGAGE_CARRIER";

    [Fact]
    public Task CarrierProbeRestoresCallerBaggage()
        => RunWithBothCarriersAsync(nameof(this.CarrierProbeRestoresCallerBaggage), VerifyCarrierProbe);

    [Fact]
    public Task OverlappingRequestsKeepTheirBaggageOnTheSameWorker()
        => RunWithBothCarriersAsync(nameof(this.OverlappingRequestsKeepTheirBaggageOnTheSameWorker), static _ => VerifyOverlappingRequestsAsync());

    private static async Task RunWithBothCarriersAsync(string methodName, Func<bool, Task> verify)
    {
        if (Environment.GetEnvironmentVariable(CarrierVariable) is { } carrier)
        {
            // The slot's carrier is fixed at registration. Select it before any Baggage access.
            var threadLocal = carrier switch
            {
                "AsyncLocal" => false,
                "ThreadLocal" => true,
                _ => throw new InvalidOperationException($"Unexpected baggage carrier: {carrier}"),
            };

            RuntimeContext.ContextSlotType = threadLocal
                ? typeof(ThreadLocalRuntimeContextSlot<>)
                : typeof(AsyncLocalRuntimeContextSlot<>);
            await verify(threadLocal);
            return;
        }

        // Other tests may already have registered the baggage slot in this process.
        var assemblyPath = typeof(ServerBaggageContextTests).Assembly.Location;
        var testMethod = $"{typeof(ServerBaggageContextTests).FullName}.{methodName}";
#if NETFRAMEWORK
        var executable = assemblyPath;
        var arguments = $"-method {testMethod} -noLogo -noColor";
#else
        var dotnetHostPath = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        var executable = string.IsNullOrEmpty(dotnetHostPath) ? "dotnet" : dotnetHostPath;
        var arguments = $"\"{assemblyPath}\" -method {testMethod} -noLogo -noColor";
#endif
        foreach (var requestedCarrier in new[] { "AsyncLocal", "ThreadLocal" })
        {
            var startInfo = new ProcessStartInfo(executable)
            {
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            startInfo.EnvironmentVariables[CarrierVariable] = requestedCarrier;
            using var process = Process.Start(startInfo)!;
            try
            {
#if NETFRAMEWORK
                var standardOutput = process.StandardOutput.ReadToEndAsync();
                var standardError = process.StandardError.ReadToEndAsync();
#else
                var cancellationToken = TestContext.Current.CancellationToken;
                var standardOutput = process.StandardOutput.ReadToEndAsync(cancellationToken);
                var standardError = process.StandardError.ReadToEndAsync(cancellationToken);
#endif
                Assert.True(process.WaitForExit(30000), $"{requestedCarrier} test timed out.");
                var output = string.Concat(await standardOutput, await standardError);
                Assert.True(process.ExitCode == 0, $"{requestedCarrier} test failed: {output}");
                Assert.Contains("Total: 1,", output, StringComparison.Ordinal);
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill();
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task VerifyCarrierProbe(bool threadLocal)
    {
        const string CallerKey = "caller";
        const string CallerValue = "original";

        Baggage.Current = default;
        Baggage.SetBaggage(CallerKey, CallerValue);
        var originalHolder = RuntimeContext.GetValue(ServerBaggageContext.SlotName);
        Assert.NotNull(originalHolder);

        // Detection must inspect the registered slot even if the default for new slots changes.
        RuntimeContext.ContextSlotType = threadLocal
            ? typeof(AsyncLocalRuntimeContextSlot<>)
            : typeof(ThreadLocalRuntimeContextSlot<>);

        using (ServerBaggageContext.Enter())
        {
            Assert.Equal(threadLocal ? null : CallerValue, Baggage.GetBaggage(CallerKey));
            Assert.Null(Baggage.GetBaggage("otel.grpc.probe"));
        }

        Assert.Same(originalHolder, RuntimeContext.GetValue(ServerBaggageContext.SlotName));
        Assert.Equal(CallerValue, Baggage.GetBaggage(CallerKey));
        return Task.CompletedTask;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task VerifyOverlappingRequestsAsync()
    {
        var propagator = new BaggagePropagator();
        var server = new ServerTracingInterceptor(new ServerTracingInterceptorOptions { Propagator = propagator });
        var client = new ClientTracingInterceptor(new ClientTracingInterceptorOptions { Propagator = propagator });
        var call = new ClientInterceptorContext<NonProtobufPayload, NonProtobufPayload>(
            NonProtobufGrpcTestHelpers.UnaryMethod,
            "localhost",
            default);
        var payload = new NonProtobufPayload();
        var worker = Environment.CurrentManagedThreadId;
        Baggage.Current = default;
        Baggage.SetBaggage("worker", "outside");

        var firstGate = new ResumeGate();
        var first = StartRequest("first", firstGate);
        Assert.False(first.IsCompleted, first.Exception?.ToString());
        VerifyWorkerBaggage();

        var secondGate = new ResumeGate();
        var second = StartRequest("second", secondGate);
        Assert.False(second.IsCompleted, second.Exception?.ToString());
        VerifyWorkerBaggage();

        firstGate.Resume();
        VerifyWorkerBaggage();
        secondGate.Resume();
        VerifyWorkerBaggage();

        Assert.Same(payload, await first);
        Assert.Same(payload, await second);

        Task<NonProtobufPayload> StartRequest(string name, ResumeGate gate)
            => server.UnaryServerHandler(
                payload,
                new TestServerCallContext(new Metadata { { "baggage", $"request={name}" } }),
                async (message, _) =>
                {
                    Assert.Equal(name, Baggage.GetBaggage("request"));
                    Assert.Null(Baggage.GetBaggage("worker"));
                    Baggage.SetBaggage("handler", name);
                    await gate;

                    Assert.Equal(worker, Environment.CurrentManagedThreadId);
                    Assert.Equal(name, Baggage.GetBaggage("request"));
                    Assert.Equal(name, Baggage.GetBaggage("handler"));
                    Assert.Null(Baggage.GetBaggage("worker"));

                    return client.BlockingUnaryCall(message, call, (request, context) =>
                    {
                        Assert.NotNull(context.Options.Headers);
                        var outbound = propagator.Extract(
                            default,
                            context.Options.Headers,
                            static (headers, key) => headers.GetAll(key).Select(entry => entry.Value));
                        Assert.Equal(name, outbound.Baggage.GetBaggage("request"));
                        Assert.Equal(name, outbound.Baggage.GetBaggage("handler"));
                        Assert.Null(outbound.Baggage.GetBaggage("worker"));
                        return request;
                    });
                });

        static void VerifyWorkerBaggage()
        {
            Assert.Equal("outside", Baggage.GetBaggage("worker"));
            Assert.Null(Baggage.GetBaggage("request"));
            Assert.Null(Baggage.GetBaggage("handler"));
        }
    }

    // The async method builder captures the request's ExecutionContext at the await.
    // Invoke its continuation on the calling worker so interleaving is deterministic.
    private sealed class ResumeGate : INotifyCompletion
    {
        private Action? continuation;

        public bool IsCompleted => false;

        public ResumeGate GetAwaiter() => this;

        public void GetResult()
        {
        }

        public void OnCompleted(Action continuation) => this.continuation = continuation;

        public void Resume()
        {
            var callback = this.continuation;
            Assert.NotNull(callback);
            this.continuation = null;
            callback();
        }
    }
}

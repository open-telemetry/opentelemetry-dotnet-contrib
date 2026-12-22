// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
#if NETFRAMEWORK
using System.Diagnostics.Tracing;
#endif
using Grpc.Core;
using Grpc.Core.Interceptors;

namespace OpenTelemetry.Instrumentation.GrpcCore.Tests;

public class GrpcCoreClientHandoffTests
{
    [Theory]
    [InlineData(MethodType.Unary, false)]
    [InlineData(MethodType.Unary, true)]
    [InlineData(MethodType.ClientStreaming, false)]
    [InlineData(MethodType.ClientStreaming, true)]
    [InlineData(MethodType.ServerStreaming, false)]
    [InlineData(MethodType.ServerStreaming, true)]
    [InlineData(MethodType.DuplexStreaming, false)]
    [InlineData(MethodType.DuplexStreaming, true)]
    public void FailedHandoffStopsTheSpanAndDisposesTheStartedCall(MethodType methodType, bool failOnRestore)
    {
        using var caller = new Activity("caller").SetIdFormat(ActivityIdFormat.W3C).Start();
        var failure = new InvalidOperationException("The call handoff failed.");
        var state = new CallState(failure, failOnRestore);
#if NETFRAMEWORK
        using var diagnostics = new ThrowingCleanupEventListener();
#endif
        var testTags = new TestActivityTags();
        using var listener = new InterceptorActivityListener(testTags);
        var interceptor = new ClientTracingInterceptor(new ClientTracingInterceptorOptions { AdditionalTags = testTags.Tags });
        var context = new ClientInterceptorContext<NonProtobufPayload, NonProtobufPayload>(
            new Method<NonProtobufPayload, NonProtobufPayload>(
                methodType,
                "test",
                "handoff",
                NonProtobufGrpcTestHelpers.PayloadMarshaller,
                NonProtobufGrpcTestHelpers.PayloadMarshaller),
            "localhost",
            default);

        void OnCurrentChanged(object? sender, ActivityChangedEventArgs args)
        {
            if (failOnRestore &&
                args.Current == caller &&
                args.Previous is { } previous &&
                testTags.HasTestTags(previous))
            {
                throw failure;
            }
        }

        Activity.CurrentChanged += OnCurrentChanged;
        try
        {
            var exception = Assert.Throws<InvalidOperationException>(() =>
            {
                using var result = StartCall(interceptor, context, state, methodType);
            });

            Assert.Same(failure, exception);
            Assert.Equal(1, state.DisposeCount);
#if NETFRAMEWORK
            Assert.True(diagnostics.DidThrow);
#endif
            Assert.NotNull(listener.Activity);
            Assert.True(listener.Activity.IsStopped);
            Assert.Equal(ActivityStatusCode.Error, listener.Activity.Status);
            Assert.Same(caller, Activity.Current);
        }
        finally
        {
            Activity.CurrentChanged -= OnCurrentChanged;
        }
    }

#if NETFRAMEWORK
    [Fact]
    public async Task CleanupEventListenerIgnoresEventsFromOtherThreads()
    {
        using var listener = new ThrowingCleanupEventListener();
        var registeringThread = Environment.CurrentManagedThreadId;

        await Task.Factory.StartNew(
            () =>
            {
                Assert.NotEqual(registeringThread, Environment.CurrentManagedThreadId);
                GrpcCoreInstrumentationEventSource.Log.CallHandoffCleanupFailed("test", "test");
            },
            TestContext.Current.CancellationToken,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
    }

#endif

    [Fact]
    public async Task UnaryResponseStopsInTheRpcExecutionContextAfterAHealthyHandoff()
    {
        using var caller = new Activity("caller").SetIdFormat(ActivityIdFormat.W3C).Start();
        var testTags = new TestActivityTags();
        using var listener = new InterceptorActivityListener(testTags);
        var source = GrpcCoreInstrumentation.ActivitySource;
        Activity? activityAtStop = null;
        using var observer = new ActivityListener
        {
            ShouldListenTo = candidate => ReferenceEquals(source, candidate),
            ActivityStopped = activity =>
            {
                if (testTags.HasTestTags(activity))
                {
                    activityAtStop = Activity.Current;
                }
            },
        };
        ActivitySource.AddActivityListener(observer);

        var interceptor = new ClientTracingInterceptor(new ClientTracingInterceptorOptions { AdditionalTags = testTags.Tags });
        var context = new ClientInterceptorContext<NonProtobufPayload, NonProtobufPayload>(
            NonProtobufGrpcTestHelpers.UnaryMethod,
            "localhost",
            default);
        var response = new TaskCompletionSource<NonProtobufPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var call = interceptor.AsyncUnaryCall(
            new NonProtobufPayload(),
            context,
            (_, _) => new AsyncUnaryCall<NonProtobufPayload>(
                response.Task,
                Task.FromResult(new Metadata()),
                static () => Status.DefaultSuccess,
                static () => [],
                static () => { }));

        Assert.Same(caller, Activity.Current);
        response.SetResult(new NonProtobufPayload());
        await call.ResponseAsync;

        Assert.NotNull(listener.Activity);
        Assert.True(listener.Activity.IsStopped);
        Assert.Same(listener.Activity, activityAtStop);
        Assert.Same(caller, Activity.Current);
    }

    private static IDisposable StartCall(
        ClientTracingInterceptor interceptor,
        ClientInterceptorContext<NonProtobufPayload, NonProtobufPayload> context,
        CallState state,
        MethodType methodType)
    {
        Func<object, Task<Metadata>> headers = static value => ((CallState)value).GetHeaders();
        Func<object, Status> status = static _ => Status.DefaultSuccess;
        Func<object, Metadata> trailers = static _ => [];
        Action<object> dispose = static value => ((CallState)value).Dispose();
        return methodType switch
        {
            MethodType.Unary => interceptor.AsyncUnaryCall(
                new NonProtobufPayload(),
                context,
                (_, _) => new AsyncUnaryCall<NonProtobufPayload>(state.Response, headers, status, trailers, dispose, state)),
            MethodType.ClientStreaming => interceptor.AsyncClientStreamingCall(
                context,
                _ => new AsyncClientStreamingCall<NonProtobufPayload, NonProtobufPayload>(
                    state,
                    state.Response,
                    headers,
                    status,
                    trailers,
                    dispose,
                    state)),
            MethodType.ServerStreaming => interceptor.AsyncServerStreamingCall(
                new NonProtobufPayload(),
                context,
                (_, _) => new AsyncServerStreamingCall<NonProtobufPayload>(state, headers, status, trailers, dispose, state)),
            MethodType.DuplexStreaming => interceptor.AsyncDuplexStreamingCall(
                context,
                _ => new AsyncDuplexStreamingCall<NonProtobufPayload, NonProtobufPayload>(
                    state,
                    state,
                    headers,
                    status,
                    trailers,
                    dispose,
                    state)),
            _ => throw new ArgumentOutOfRangeException(nameof(methodType)),
        };
    }

#if NETFRAMEWORK
    private sealed class ThrowingCleanupEventListener : EventListener
    {
        private readonly int registeringThread = Environment.CurrentManagedThreadId;

        public bool DidThrow { get; private set; }

        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            if (eventSource.Name == "OpenTelemetry-Instrumentation-GrpcCore")
            {
                this.EnableEvents(eventSource, EventLevel.Warning);
            }
        }

        protected override void OnEventWritten(EventWrittenEventArgs eventData)
        {
            // Handoff cleanup writes synchronously on the registering thread.
            if (eventData.EventId == 2 && Environment.CurrentManagedThreadId == this.registeringThread)
            {
                this.DidThrow = true;
                throw new InvalidOperationException("The cleanup diagnostic listener failed.");
            }
        }
    }

#endif

    private sealed class CallState(InvalidOperationException failure, bool failOnRestore)
        : IClientStreamWriter<NonProtobufPayload>, IAsyncStreamReader<NonProtobufPayload>
    {
        public Task<NonProtobufPayload> Response { get; } = Task.FromResult(new NonProtobufPayload());

        public NonProtobufPayload Current => throw new NotSupportedException();

        public WriteOptions? WriteOptions { get; set; }

        public int DisposeCount { get; private set; }

        public Task<Metadata> GetHeaders() => failOnRestore ? Task.FromResult(new Metadata()) : throw failure;

        public Task<bool> MoveNext(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task WriteAsync(NonProtobufPayload message) => throw new NotSupportedException();

        public Task CompleteAsync() => throw new NotSupportedException();

        public void Dispose()
        {
            this.DisposeCount++;
            throw new InvalidOperationException("Disposal also failed.");
        }
    }
}

// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Grpc.Core;
using Grpc.Core.Interceptors;

namespace OpenTelemetry.Instrumentation.GrpcCore.Tests;

public class GrpcCoreActivityLifetimeTests
{
#if NET
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterceptedStreamsForwardTheSelectedWriteOverload(bool serverWrites)
    {
        var testTags = new TestActivityTags();
        using var listener = new InterceptorActivityListener(testTags);
        var writer = new CancellableStreamWriter();
        var payload = new ThrowingPayload(null);

        if (serverWrites)
        {
            var interceptor = new ServerTracingInterceptor(new ServerTracingInterceptorOptions
            {
                AdditionalTags = testTags.Tags,
                RecordMessageEvents = true,
            });
            await interceptor.ServerStreamingServerHandler(
                payload,
                writer,
                new TestServerCallContext([]),
                (_, stream, _) => CheckWrites(stream));
        }
        else
        {
            var interceptor = new ClientTracingInterceptor(new ClientTracingInterceptorOptions
            {
                AdditionalTags = testTags.Tags,
                RecordMessageEvents = true,
            });
            var response = new TaskCompletionSource<ThrowingPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var call = interceptor.AsyncClientStreamingCall(
                CreateContext(MethodType.ClientStreaming),
                _ => new AsyncClientStreamingCall<ThrowingPayload, ThrowingPayload>(
                    writer,
                    response.Task,
                    Task.FromResult(new Metadata()),
                    static () => Status.DefaultSuccess,
                    static () => [],
                    () => response.TrySetResult(payload)));

            await CheckWrites(call.RequestStream);
            response.SetResult(payload);
            Assert.Same(payload, await call.ResponseAsync);
        }

        AssertTerminalStatus(listener, "OK");

        async Task CheckWrites(IAsyncStreamWriter<ThrowingPayload> stream)
        {
            await stream.WriteAsync(payload);
            Assert.Equal(1, writer.DefaultWrites);

            await stream.WriteAsync(payload, CancellationToken.None);
            Assert.Equal(1, writer.TokenWrites);
            Assert.Equal(CancellationToken.None, writer.LastToken);

            using var cancellation = new CancellationTokenSource();
            var write = stream.WriteAsync(payload, cancellation.Token);
            Assert.Equal(2, writer.TokenWrites);
            Assert.Equal(cancellation.Token, writer.LastToken);
            Assert.Same(payload, writer.LastMessage);
            Assert.False(write.IsCompleted);

            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => write);
            Assert.Equal(1, writer.DefaultWrites);
        }
    }

#endif

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResponseCallSucceedsWhenMessageSizeCannotBeMeasured(bool clientStreaming)
    {
        var payload = new ThrowingPayload(new InvalidOperationException("Could not measure the response."));
        var response = Task.FromResult(payload);
        var testTags = new TestActivityTags();
        var interceptor = new ClientTracingInterceptor(new ClientTracingInterceptorOptions
        {
            AdditionalTags = testTags.Tags,
            RecordMessageEvents = true,
        });

        using var listener = new InterceptorActivityListener(testTags);
        if (clientStreaming)
        {
            using var call = interceptor.AsyncClientStreamingCall(
                CreateContext(MethodType.ClientStreaming),
                _ => new AsyncClientStreamingCall<ThrowingPayload, ThrowingPayload>(
                    new TestClientStreamWriter(),
                    response,
                    Task.FromResult(new Metadata()),
                    static () => Status.DefaultSuccess,
                    static () => [],
                    static () => { }));

            Assert.Same(payload, await call.ResponseAsync);
        }
        else
        {
            using var call = interceptor.AsyncUnaryCall(
                new ThrowingPayload(null),
                CreateContext(MethodType.Unary),
                (_, _) => new AsyncUnaryCall<ThrowingPayload>(
                    response,
                    Task.FromResult(new Metadata()),
                    static () => Status.DefaultSuccess,
                    static () => [],
                    static () => { }));

            Assert.Same(payload, await call.ResponseAsync);
        }

        AssertTerminalStatus(listener, "OK");
        AssertUnmeasuredMessageEvent(listener, "RECEIVED");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClientStreamingWritesWhenMessageSizeCannotBeMeasured(bool transportFails)
    {
        var payload = new ThrowingPayload(new InvalidOperationException("Could not measure the request."));
        var nativeFailure = new RpcException(new Status(StatusCode.Aborted, string.Empty));
        var response = new TaskCompletionSource<ThrowingPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        var testTags = new TestActivityTags();
        var interceptor = new ClientTracingInterceptor(new ClientTracingInterceptorOptions
        {
            AdditionalTags = testTags.Tags,
            RecordMessageEvents = true,
        });

        var writes = 0;
        var writer = new TestClientStreamWriter(() =>
        {
            writes++;
            return transportFails ? Task.FromException(nativeFailure) : Task.CompletedTask;
        });
        using var listener = new InterceptorActivityListener(testTags);
        using var call = interceptor.AsyncClientStreamingCall(
            CreateContext(MethodType.ClientStreaming),
            _ => new AsyncClientStreamingCall<ThrowingPayload, ThrowingPayload>(
                writer,
                response.Task,
                Task.FromResult(new Metadata()),
                static () => Status.DefaultSuccess,
                static () => [],
                () => response.TrySetResult(new ThrowingPayload(null))));

        if (transportFails)
        {
            Assert.Same(nativeFailure, await Assert.ThrowsAsync<RpcException>(WriteRequest));
            response.SetException(nativeFailure);
            Assert.Same(nativeFailure, await Assert.ThrowsAsync<RpcException>(() => call.ResponseAsync));
        }
        else
        {
            await WriteRequest();
            var expectedResponse = new ThrowingPayload(null);
            response.SetResult(expectedResponse);
            Assert.Same(expectedResponse, await call.ResponseAsync);
        }

        Assert.Equal(1, writes);
        AssertTerminalStatus(listener, transportFails ? "ABORTED" : "OK");
        AssertUnmeasuredMessageEvent(listener, "SENT");

        Task WriteRequest()
#if NET
            => call.RequestStream.WriteAsync(payload, CancellationToken.None);
#else
            => call.RequestStream.WriteAsync(payload);
#endif
    }

    [Fact]
    public async Task UnaryDisposalLetsTheResponseDetermineTheFinalStatus()
    {
        var response = new TaskCompletionSource<ThrowingPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        var testTags = new TestActivityTags();
        using var listener = new InterceptorActivityListener(testTags);
        var interceptor = new ClientTracingInterceptor(new ClientTracingInterceptorOptions { AdditionalTags = testTags.Tags });
        var disposeCount = 0;
        var call = interceptor.AsyncUnaryCall(
            new ThrowingPayload(null),
            CreateContext(MethodType.Unary),
            (_, _) => new AsyncUnaryCall<ThrowingPayload>(
                response.Task,
                Task.FromResult(new Metadata()),
                static () => throw new InvalidOperationException(),
                static () => [],
                () => disposeCount++));

        try
        {
            call.Dispose();
            Assert.Equal(1, disposeCount);
            Assert.NotNull(listener.Activity);
            Assert.False(listener.Activity.IsStopped);
        }
        finally
        {
            response.SetException(new RpcException(new Status(StatusCode.DeadlineExceeded, string.Empty)));
            await Assert.ThrowsAsync<RpcException>(() => call.ResponseAsync);
        }

        AssertTerminalStatus(listener, "DEADLINE_EXCEEDED");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task EarlyRequestStreamCancellationLetsTheResponseDetermineTheFinalStatus(bool duplex, bool completeRequestStream)
    {
        var testTags = new TestActivityTags();
        using var listener = new InterceptorActivityListener(testTags);
        var interceptor = new ClientTracingInterceptor(new ClientTracingInterceptorOptions { AdditionalTags = testTags.Tags });
        var terminal = new RpcException(new Status(StatusCode.DeadlineExceeded, string.Empty));
        var requestStream = new TestClientStreamWriter(() => Task.FromCanceled(new CancellationToken(true)));

        if (duplex)
        {
            using var call = interceptor.AsyncDuplexStreamingCall(
                CreateContext(MethodType.DuplexStreaming),
                _ => new AsyncDuplexStreamingCall<ThrowingPayload, ThrowingPayload>(
                    requestStream,
                    new TestResponseStreamReader(() => Task.FromException<bool>(terminal)),
                    Task.FromResult(new Metadata()),
                    static () => throw new InvalidOperationException(),
                    static () => [],
                    static () => { }));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WriteOrComplete(call.RequestStream));
            Assert.NotNull(listener.Activity);
            Assert.False(listener.Activity.IsStopped);
            Assert.Same(terminal, await Assert.ThrowsAsync<RpcException>(() => call.ResponseStream.MoveNext(CancellationToken.None)));
        }
        else
        {
            var response = new TaskCompletionSource<ThrowingPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var call = interceptor.AsyncClientStreamingCall(
                CreateContext(MethodType.ClientStreaming),
                _ => new AsyncClientStreamingCall<ThrowingPayload, ThrowingPayload>(
                    requestStream,
                    response.Task,
                    Task.FromResult(new Metadata()),
                    static () => throw new InvalidOperationException(),
                    static () => [],
                    static () => { }));

            try
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WriteOrComplete(call.RequestStream));
                Assert.NotNull(listener.Activity);
                Assert.False(listener.Activity.IsStopped);
            }
            finally
            {
                response.SetException(terminal);
                Assert.Same(terminal, await Assert.ThrowsAsync<RpcException>(() => call.ResponseAsync));
            }
        }

        AssertTerminalStatus(listener, "DEADLINE_EXCEEDED");

        Task WriteOrComplete(IClientStreamWriter<ThrowingPayload> stream)
            => completeRequestStream ? stream.CompleteAsync() : stream.WriteAsync(new ThrowingPayload(null));
    }

    [Theory]
    [InlineData(StatusCode.OK, "OK")]
    [InlineData(StatusCode.Internal, "INTERNAL")]
    public async Task DuplexWriterUsesConfirmedTransportStatusAndKeepsSuccessfulResponsesReadable(StatusCode finalStatus, string tag)
    {
        var testTags = new TestActivityTags();
        using var listener = new InterceptorActivityListener(testTags);
        var interceptor = new ClientTracingInterceptor(new ClientTracingInterceptorOptions { AdditionalTags = testTags.Tags });
        var failure = finalStatus == StatusCode.OK ? new RpcException(Status.DefaultSuccess) : null;
        var requestStream = new TestClientStreamWriter(() => failure is null
            ? Task.FromCanceled(new CancellationToken(true))
            : Task.FromException(failure));
        using var call = interceptor.AsyncDuplexStreamingCall(
            CreateContext(MethodType.DuplexStreaming),
            _ => new AsyncDuplexStreamingCall<ThrowingPayload, ThrowingPayload>(
                requestStream,
                new TestResponseStreamReader(static () => Task.FromResult(false)),
                Task.FromResult(new Metadata()),
                () => new Status(finalStatus, string.Empty),
                static () => [],
                static () => { }));

        if (finalStatus == StatusCode.OK)
        {
            Assert.Same(failure, await Assert.ThrowsAsync<RpcException>(() => call.RequestStream.CompleteAsync()));
            Assert.NotNull(listener.Activity);
            Assert.False(listener.Activity.IsStopped);
            Assert.False(await call.ResponseStream.MoveNext(CancellationToken.None));
        }
        else
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.RequestStream.CompleteAsync());
        }

        AssertTerminalStatus(listener, tag);
    }

    [Theory]
    [InlineData(false, StatusCode.Unknown, false, "UNKNOWN")]
    [InlineData(true, StatusCode.OK, false, "OK")]
    [InlineData(false, StatusCode.Internal, true, "INTERNAL")]
    [InlineData(true, StatusCode.Internal, true, "INTERNAL")]
    [InlineData(false, null, false, "CANCELLED")]
    [InlineData(true, null, false, "CANCELLED")]
    public void ResponseStreamDisposalUsesTheAvailableFinalStatus(
        bool duplex,
        StatusCode? finalStatus,
        bool statusAppearsDuringDispose,
        string tag)
    {
        var testTags = new TestActivityTags();
        using var listener = new InterceptorActivityListener(testTags);
        var interceptor = new ClientTracingInterceptor(new ClientTracingInterceptorOptions { AdditionalTags = testTags.Tags });
        var headers = Task.FromResult(new Metadata());
        var reader = new TestResponseStreamReader(static () => throw new InvalidOperationException("The response stream was read on disposal."));
        var disposeCount = 0;
        void Dispose() => disposeCount++;
        Status GetStatus() => finalStatus is { } code && (statusAppearsDuringDispose == (disposeCount != 0))
            ? new Status(code, string.Empty)
            : throw new InvalidOperationException("No final status is available.");

        IDisposable call = duplex
            ? interceptor.AsyncDuplexStreamingCall(
                CreateContext(MethodType.DuplexStreaming),
                _ => new AsyncDuplexStreamingCall<ThrowingPayload, ThrowingPayload>(
                    new TestClientStreamWriter(), reader, headers, GetStatus, static () => [], Dispose))
            : interceptor.AsyncServerStreamingCall(
                new ThrowingPayload(null),
                CreateContext(MethodType.ServerStreaming),
                (_, _) => new AsyncServerStreamingCall<ThrowingPayload>(reader, headers, GetStatus, static () => [], Dispose));

        call.Dispose();

        Assert.Equal(1, disposeCount);
        AssertTerminalStatus(listener, tag);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DisposingAResponseStreamLetsAnActiveReadReportTheFinalStatus(bool duplex, bool bufferedResponse)
    {
        var testTags = new TestActivityTags();
        using var listener = new InterceptorActivityListener(testTags);
        var interceptor = new ClientTracingInterceptor(new ClientTracingInterceptorOptions { AdditionalTags = testTags.Tags });
        var read = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var failure = new RpcException(new Status(StatusCode.DeadlineExceeded, string.Empty));
        var transportReader = new TestResponseStreamReader(() => read.Task);
        var headers = Task.FromResult(new Metadata());
        var disposeCount = 0;
        var finished = false;
        void Dispose() => disposeCount++;
        Status GetStatus() => finished ? failure.Status : throw new InvalidOperationException();

        IDisposable call;
        IAsyncStreamReader<ThrowingPayload> responseStream;
        if (duplex)
        {
            var duplexCall = interceptor.AsyncDuplexStreamingCall(
                CreateContext(MethodType.DuplexStreaming),
                _ => new AsyncDuplexStreamingCall<ThrowingPayload, ThrowingPayload>(
                    new TestClientStreamWriter(), transportReader, headers, GetStatus, static () => [], Dispose));
            call = duplexCall;
            responseStream = duplexCall.ResponseStream;
        }
        else
        {
            var serverStreamingCall = interceptor.AsyncServerStreamingCall(
                new ThrowingPayload(null),
                CreateContext(MethodType.ServerStreaming),
                (_, _) => new AsyncServerStreamingCall<ThrowingPayload>(
                    transportReader, headers, GetStatus, static () => [], Dispose));
            call = serverStreamingCall;
            responseStream = serverStreamingCall.ResponseStream;
        }

        var pendingRead = responseStream.MoveNext(CancellationToken.None);
        call.Dispose();

        Assert.Equal(1, disposeCount);
        Assert.NotNull(listener.Activity);
        Assert.False(listener.Activity.IsStopped);
        finished = true;
        if (bufferedResponse)
        {
            read.SetResult(true);
            Assert.True(await pendingRead);
        }
        else
        {
            read.SetException(failure);
            Assert.Same(failure, await Assert.ThrowsAsync<RpcException>(() => pendingRead));
        }

        AssertTerminalStatus(listener, "DEADLINE_EXCEEDED");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task DisposedClientResponseKeepsItsTaskStateAndTheExplicitTransportStatus(bool clientStreaming, bool faultedTask)
    {
        var testTags = new TestActivityTags();
        using var listener = new InterceptorActivityListener(testTags);
        var interceptor = new ClientTracingInterceptor(new ClientTracingInterceptorOptions { AdditionalTags = testTags.Tags });
        var response = new TaskCompletionSource<ThrowingPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        var headers = Task.FromResult(new Metadata());

        Task<ThrowingPayload> tracked;
        if (clientStreaming)
        {
            using var call = interceptor.AsyncClientStreamingCall(
                CreateContext(MethodType.ClientStreaming),
                _ => new AsyncClientStreamingCall<ThrowingPayload, ThrowingPayload>(
                    new TestClientStreamWriter(),
                    response.Task,
                    headers,
                    GetTransportStatus,
                    static () => [],
                    static () => { }));
            tracked = call.ResponseAsync;
        }
        else
        {
            using var call = interceptor.AsyncUnaryCall(
                new ThrowingPayload(null),
                CreateContext(MethodType.Unary),
                (_, _) => new AsyncUnaryCall<ThrowingPayload>(
                    response.Task,
                    headers,
                    GetTransportStatus,
                    static () => [],
                    static () => { }));
            tracked = call.ResponseAsync;
        }

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var exception = new OperationCanceledException(cancellation.Token);
        if (faultedTask)
        {
            response.SetException(exception);
        }
        else
        {
            response.TrySetCanceled(cancellation.Token);
        }

        var observed = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tracked);
        Assert.Equal(cancellation.Token, observed.CancellationToken);
        Assert.Equal(faultedTask ? TaskStatus.Faulted : TaskStatus.Canceled, tracked.Status);
        if (faultedTask)
        {
            Assert.Same(exception, observed);
        }

        AssertTerminalStatus(listener, "DEADLINE_EXCEEDED");

        static Status GetTransportStatus() => new(StatusCode.DeadlineExceeded, string.Empty);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DisposingAClientCallWithAnUnsettledResponseEventuallyStopsItsSpan(bool clientStreaming, bool lateResponseFails)
    {
        using var caller = new Activity("dispose caller").Start();
        var testTags = new TestActivityTags();
        using var listener = new InterceptorActivityListener(testTags);
        var interceptor = new ClientTracingInterceptor(new ClientTracingInterceptorOptions { AdditionalTags = testTags.Tags, RecordMessageEvents = true });
        var response = new TaskCompletionSource<ThrowingPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        var headers = Task.FromResult(new Metadata());
        var payload = new ThrowingPayload(null);
        var statusCalls = 0;

        Task<ThrowingPayload> tracked;
        if (clientStreaming)
        {
            using var call = interceptor.AsyncClientStreamingCall(
                CreateContext(MethodType.ClientStreaming),
                _ => new AsyncClientStreamingCall<ThrowingPayload, ThrowingPayload>(
                    new TestClientStreamWriter(),
                    response.Task,
                    headers,
                    GetStatus,
                    static () => [],
                    static () => { }));
            tracked = call.ResponseAsync;
        }
        else
        {
            using var call = interceptor.AsyncUnaryCall(
                payload,
                CreateContext(MethodType.Unary),
                (_, _) => new AsyncUnaryCall<ThrowingPayload>(
                    response.Task,
                    headers,
                    GetStatus,
                    static () => [],
                    static () => { }));
            tracked = call.ResponseAsync;
        }

        var lateFailure = new RpcException(new Status(StatusCode.DeadlineExceeded, string.Empty));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        try
        {
            Assert.Same(listener.Stopped, await Task.WhenAny(listener.Stopped, Task.Delay(TimeSpan.FromSeconds(5), timeout.Token)));
            Assert.Same(caller, Activity.Current);
            Assert.False(response.Task.IsCompleted);
            Assert.False(tracked.IsCompleted);
            Assert.Equal(0, Volatile.Read(ref statusCalls));
            AssertTerminalStatus(listener, "CANCELLED");
        }
        finally
        {
            timeout.Cancel();
            if (lateResponseFails)
            {
                response.SetException(lateFailure);
                Assert.Same(lateFailure, await Assert.ThrowsAsync<RpcException>(() => tracked));
            }
            else
            {
                response.SetResult(payload);
                Assert.Same(payload, await tracked);
            }
        }

        AssertTerminalStatus(listener, "CANCELLED");

        Assert.NotNull(listener.Activity);
        Assert.DoesNotContain(listener.Activity.Events, candidate =>
            candidate.Tags.Any(tag => tag.Key == "message.type" && (string?)tag.Value == "RECEIVED"));

        Status GetStatus()
        {
            Interlocked.Increment(ref statusCalls);
            throw new InvalidOperationException();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisposedClientStreamingDoesNotRecordLateRequestEvents(bool sizingOverlapsDisposal)
    {
        var testTags = new TestActivityTags();
        using var listener = new InterceptorActivityListener(testTags);
        var interceptor = new ClientTracingInterceptor(new ClientTracingInterceptorOptions
        {
            AdditionalTags = testTags.Tags,
            RecordMessageEvents = true,
        });

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var releaseSizing = new ManualResetEventSlim(!sizingOverlapsDisposal);
        var sizingStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sizingCalls = 0;
        var payload = new ThrowingPayload(null, () =>
        {
            Interlocked.Increment(ref sizingCalls);
            sizingStarted.TrySetResult(true);
            releaseSizing.Wait(timeout.Token);
        });
        var response = new TaskCompletionSource<ThrowingPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        var transportFailure = new RpcException(new Status(StatusCode.Cancelled, string.Empty));
        var transportWriter = new TestClientStreamWriter(() => Task.FromException(transportFailure));

        using var call = interceptor.AsyncClientStreamingCall(
            CreateContext(MethodType.ClientStreaming),
            _ => new AsyncClientStreamingCall<ThrowingPayload, ThrowingPayload>(
                transportWriter,
                response.Task,
                Task.FromResult(new Metadata()),
                static () => throw new InvalidOperationException(),
                static () => [],
                static () => { }));

        Task? write = null;
        try
        {
            if (sizingOverlapsDisposal)
            {
                write = Task.Run(WriteLateRequestAsync, timeout.Token);
                var outcome = await Task.WhenAny(sizingStarted.Task, Task.Delay(Timeout.Infinite, timeout.Token));
                Assert.Same(sizingStarted.Task, outcome);
            }

            call.Dispose();
            Assert.Same(listener.Stopped, await Task.WhenAny(listener.Stopped, Task.Delay(Timeout.Infinite, timeout.Token)));
            AssertTerminalStatus(listener, "CANCELLED");

            releaseSizing.Set();
            write ??= WriteLateRequestAsync();
            Assert.Same(transportFailure, await Assert.ThrowsAsync<RpcException>(() => write));

            var activity = await listener.Stopped;
            Assert.DoesNotContain(activity.Events, candidate =>
                candidate.Tags.Any(tag => tag.Key == "message.type" && (string?)tag.Value == "SENT"));
            Assert.Equal(sizingOverlapsDisposal ? 1 : 0, Volatile.Read(ref sizingCalls));
        }
        finally
        {
            releaseSizing.Set();
            response.TrySetResult(payload);
            await call.ResponseAsync;
        }

        Task WriteLateRequestAsync()
#if NET
            => call.RequestStream.WriteAsync(payload, CancellationToken.None);
#else
            => call.RequestStream.WriteAsync(payload);
#endif
    }

    [Fact]
    public async Task UnaryResponseObserverCanFinishAfterTheCallerSchedulerCloses()
    {
        var testTags = new TestActivityTags();
        using var listener = new InterceptorActivityListener(testTags);
        var interceptor = new ClientTracingInterceptor(new ClientTracingInterceptorOptions { AdditionalTags = testTags.Tags });
        var response = new TaskCompletionSource<ThrowingPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        var payload = new ThrowingPayload(null);
        var schedulers = new ConcurrentExclusiveSchedulerPair();
        using var call = await Task.Factory.StartNew(
            () => interceptor.AsyncUnaryCall(
                payload,
                CreateContext(MethodType.Unary),
                (_, _) => new AsyncUnaryCall<ThrowingPayload>(
                    response.Task,
                    Task.FromResult(new Metadata()),
                    static () => Status.DefaultSuccess,
                    static () => [],
                    static () => { })),
            CancellationToken.None,
            TaskCreationOptions.None,
            schedulers.ExclusiveScheduler);

        schedulers.Complete();
        await schedulers.Completion;
        response.SetResult(payload);

        Assert.Same(payload, await call.ResponseAsync);
        AssertTerminalStatus(listener, "OK");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void BlockingUnaryPreservesTheOutcomeWhenACompletionObserverThrows(bool transportFails, bool exceptionRecorderThrows)
    {
        using var caller = new Activity("caller").Start();
        var testTags = new TestActivityTags();
        using var recorder = new InterceptorActivityListener(testTags);
        using var observer = new ActivityListener
        {
            ShouldListenTo = static source => ReferenceEquals(source, GrpcCoreInstrumentation.ActivitySource),
            Sample = static (ref _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (!exceptionRecorderThrows && testTags.HasTestTags(activity))
                {
                    throw new InvalidOperationException("The stop observer failed.");
                }
            },
            ExceptionRecorder = (Activity activity, Exception _, ref TagList _) =>
            {
                if (exceptionRecorderThrows && testTags.HasTestTags(activity))
                {
                    throw new InvalidOperationException("The exception recorder failed.");
                }
            },
        };
        ActivitySource.AddActivityListener(observer);

        var transportError = new RpcException(new Status(StatusCode.Unavailable, "transport failure"));
        var payload = new ThrowingPayload(null);
        var interceptor = new ClientTracingInterceptor(new ClientTracingInterceptorOptions
        {
            AdditionalTags = testTags.Tags,
            RecordException = true,
        });

        if (transportFails)
        {
            Assert.Same(transportError, Assert.Throws<RpcException>(Invoke));
        }
        else
        {
            Assert.Same(payload, Invoke());
        }

        AssertTerminalStatus(recorder, transportFails ? "UNAVAILABLE" : "OK");
        Assert.Same(caller, Activity.Current);

        ThrowingPayload Invoke() => interceptor.BlockingUnaryCall(
            payload,
            CreateContext(MethodType.Unary),
            (_, _) => transportFails ? throw transportError : payload);
    }

    [Fact]
    public async Task ServerHandlerStopsActivityWhenStartObserverThrows()
    {
        using var caller = new Activity("caller").Start();
        var failure = new InvalidOperationException("The start observer failed.");
        var testTags = new TestActivityTags();
        var activitySource = GrpcCoreInstrumentation.ActivitySource;
        Activity? serverActivity = null;
        using var observer = new ActivityListener
        {
            ShouldListenTo = source => ReferenceEquals(source, activitySource),
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStarted = activity =>
            {
                if (testTags.HasTestTags(activity))
                {
                    serverActivity = activity;
                    throw failure;
                }
            },
        };

        ActivitySource.AddActivityListener(observer);

        var interceptor = new ServerTracingInterceptor(new ServerTracingInterceptorOptions
        {
            AdditionalTags = testTags.Tags,
        });

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => interceptor.UnaryServerHandler(
            new NonProtobufPayload(),
            new TestServerCallContext([]),
            static (message, _) => Task.FromResult(message)));

        Assert.Same(failure, exception);
        Assert.NotNull(serverActivity);
        Assert.True(serverActivity.IsStopped);
        Assert.Equal(ActivityStatusCode.Error, serverActivity.Status);
        Assert.Same(caller, Activity.Current);
    }

    private static ClientInterceptorContext<ThrowingPayload, ThrowingPayload> CreateContext(MethodType methodType)
    {
        var marshaller = new Marshaller<ThrowingPayload>(
            static _ => throw new NotSupportedException(),
            static _ => throw new NotSupportedException());
        var method = new Method<ThrowingPayload, ThrowingPayload>(
            methodType,
            "test",
            "measure",
            marshaller,
            marshaller);
        return new ClientInterceptorContext<ThrowingPayload, ThrowingPayload>(method, "localhost", default);
    }

    private static void AssertUnmeasuredMessageEvent(InterceptorActivityListener listener, string direction)
    {
        Assert.NotNull(listener.Activity);
        var message = Assert.Single(listener.Activity.Events, candidate =>
            candidate.Tags.Any(tag => tag.Key == "message.type" && (string?)tag.Value == direction));
        Assert.Contains(message.Tags, tag => tag.Key == "message.id" && (int?)tag.Value == 1);
        Assert.DoesNotContain(message.Tags, tag => tag.Key == "message.uncompressed_size");
    }

    private static void AssertTerminalStatus(InterceptorActivityListener listener, string expected)
    {
        Assert.NotNull(listener.Activity);
        Assert.True(listener.Activity.IsStopped);
        Assert.Equal(expected, listener.Activity.GetTagItem("rpc.status_code"));
    }

#if NET
    private sealed class CancellableStreamWriter : IClientStreamWriter<ThrowingPayload>, IServerStreamWriter<ThrowingPayload>
    {
        public WriteOptions? WriteOptions { get; set; }

        public ThrowingPayload? LastMessage { get; private set; }

        public CancellationToken LastToken { get; private set; }

        public int DefaultWrites { get; private set; }

        public int TokenWrites { get; private set; }

        public Task WriteAsync(ThrowingPayload message)
        {
            this.DefaultWrites++;
            return Task.CompletedTask;
        }

        public Task CompleteAsync() => Task.CompletedTask;

        Task IAsyncStreamWriter<ThrowingPayload>.WriteAsync(ThrowingPayload message, CancellationToken cancellationToken)
        {
            this.LastMessage = message;
            this.LastToken = cancellationToken;
            this.TokenWrites++;
            return cancellationToken.CanBeCanceled
                ? Task.Delay(Timeout.Infinite, cancellationToken)
                : Task.CompletedTask;
        }
    }

#endif

    private sealed class TestResponseStreamReader(Func<Task<bool>> moveNext) : IAsyncStreamReader<ThrowingPayload>
    {
        public ThrowingPayload Current { get; } = new(null);

        public Task<bool> MoveNext(CancellationToken cancellationToken) => moveNext();
    }

    private sealed class TestClientStreamWriter(Func<Task>? onOperation = null) : IClientStreamWriter<ThrowingPayload>
    {
        public WriteOptions? WriteOptions { get; set; }

        public Task WriteAsync(ThrowingPayload message)
            => onOperation?.Invoke() ?? throw new InvalidOperationException("The underlying writer was invoked.");

        public Task CompleteAsync() => onOperation?.Invoke() ?? Task.CompletedTask;
    }

    private sealed class ThrowingPayload(InvalidOperationException? failure, Action? onCalculateSize = null) : IMessage
    {
        public MessageDescriptor Descriptor => throw new NotSupportedException();

        public int CalculateSize()
        {
            onCalculateSize?.Invoke();
            return failure is null ? 0 : throw failure;
        }

        public void MergeFrom(CodedInputStream input) => throw new NotSupportedException();

        public void WriteTo(CodedOutputStream output) => throw new NotSupportedException();
    }
}

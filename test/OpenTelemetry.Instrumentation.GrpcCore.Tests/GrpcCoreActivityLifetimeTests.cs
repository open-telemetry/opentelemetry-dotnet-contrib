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
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResponseCallStopsActivityWhenMessageRecordingFails(bool clientStreaming)
    {
        var failure = new InvalidOperationException("Could not measure the response.");
        var response = Task.FromResult(new ThrowingPayload(failure));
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

            await AssertResponseFailedAndActivityStopped(call.ResponseAsync, listener, failure);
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

            await AssertResponseFailedAndActivityStopped(call.ResponseAsync, listener, failure);
        }
    }

    [Fact]
    public async Task ClientStreamingStopsActivityWhenRequestRecordingFails()
    {
        var failure = new InvalidOperationException("Could not measure the request.");
        var response = new TaskCompletionSource<ThrowingPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        var testTags = new TestActivityTags();
        var interceptor = new ClientTracingInterceptor(new ClientTracingInterceptorOptions
        {
            AdditionalTags = testTags.Tags,
            RecordMessageEvents = true,
        });

        using var listener = new InterceptorActivityListener(testTags);
        using var call = interceptor.AsyncClientStreamingCall(
            CreateContext(MethodType.ClientStreaming),
            _ => new AsyncClientStreamingCall<ThrowingPayload, ThrowingPayload>(
                new TestClientStreamWriter(),
                response.Task,
                Task.FromResult(new Metadata()),
                static () => Status.DefaultSuccess,
                static () => [],
                () => response.TrySetResult(new ThrowingPayload(null))));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
#if NET
            () => call.RequestStream.WriteAsync(new ThrowingPayload(failure), CancellationToken.None));
#else
            () => call.RequestStream.WriteAsync(new ThrowingPayload(failure)));
#endif

        Assert.Same(failure, exception);
        Assert.NotNull(listener.Activity);
        Assert.True(listener.Activity.IsStopped);
        Assert.Equal(ActivityStatusCode.Error, listener.Activity.Status);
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

    private static async Task AssertResponseFailedAndActivityStopped(
        Task<ThrowingPayload> response,
        InterceptorActivityListener listener,
        InvalidOperationException failure)
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => response);

        Assert.Same(failure, exception);
        Assert.NotNull(listener.Activity);
        Assert.True(listener.Activity.IsStopped);
        Assert.Equal(ActivityStatusCode.Error, listener.Activity.Status);
    }

    private sealed class TestClientStreamWriter : IClientStreamWriter<ThrowingPayload>
    {
        public WriteOptions? WriteOptions { get; set; }

        public Task WriteAsync(ThrowingPayload message)
            => throw new InvalidOperationException("The underlying writer was invoked.");

        public Task CompleteAsync() => Task.CompletedTask;
    }

    private sealed class ThrowingPayload(InvalidOperationException? failure) : IMessage
    {
        public MessageDescriptor Descriptor => throw new NotSupportedException();

        public int CalculateSize() => failure is null ? 0 : throw failure;

        public void MergeFrom(CodedInputStream input) => throw new NotSupportedException();

        public void WriteTo(CodedOutputStream output) => throw new NotSupportedException();
    }
}

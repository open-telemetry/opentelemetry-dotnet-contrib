// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using Google.Protobuf;
using OpAmp.Proto.V1;
using OpenTelemetry.OpAmp.Client.Internal;
using OpenTelemetry.OpAmp.Client.Internal.Transport;
using OpenTelemetry.OpAmp.Client.Settings;
using OpenTelemetry.OpAmp.Client.Tests.Mocks;

namespace OpenTelemetry.OpAmp.Client.Tests;

public class OpAmpWsPipeTests : OpAmpPipeTests
{
    [Fact]
    public async Task OpAmpPipe_DoesNotRecursivelyDrainSynchronouslyCompletedSends()
    {
        const int customMessageCount = 64;

        var transport = new InlineCompletionTransport();
        var settings = new OpAmpClientSettings();
        var processor = new FrameProcessor();
        using var pipe = new OpAmpPipe(settings, processor, transport);

        AppendIdentification(pipe);
        Assert.True(
            transport.WaitForFirstSend(TimeSpan.FromSeconds(5)),
            "The first send did not start within 5 seconds.");

        for (var i = 0; i < customMessageCount; i++)
        {
            AppendCustomMessage(pipe, i);
        }

        transport.CompleteFirstSend();

        using var flushCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await pipe.FlushAsync(flushCancellation.Token);

        Assert.True(
            transport.StackDepthGrowth < 16,
            $"The send call stack grew by {transport.StackDepthGrowth} frames while draining the queue.");
        Assert.Equal(customMessageCount + 1, transport.SendCount);
    }

    [Fact]
    public async Task OpAmpPipe_DrainsSynchronouslyCompletedBurstOnSingleThreadInFifoOrder()
    {
        const int customMessageCount = OpAmpPipe.MaxSendsPerDrainBatch - 2;

        using var transport = new InlineCompletionTransport();
        var settings = new OpAmpClientSettings();
        var processor = new FrameProcessor();
        using var pipe = new OpAmpPipe(settings, processor, transport);

        AppendIdentification(pipe);
        Assert.True(
            transport.WaitForFirstSend(TimeSpan.FromSeconds(5)),
            "The first send did not start within 5 seconds.");

        for (var i = 0; i < customMessageCount; i++)
        {
            AppendCustomMessage(pipe, i);
        }

        AppendHeartbeat(pipe);

        var initialDrainTask = pipe.DrainTask;
        transport.CompleteFirstSend();

        using var flushCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await pipe.FlushAsync(flushCancellation.Token);

        Assert.Same(initialDrainTask, pipe.DrainTask);
        Assert.Equal(customMessageCount + 2, transport.SendCount);
        Assert.Single(transport.InlineSendThreadIds);
        Assert.Equal(
            Enumerable.Range(1, customMessageCount + 2).Select(i => (ulong)i),
            transport.SequenceNumbers);
    }

    [Fact]
    public async Task OpAmpPipe_ReschedulesAndPreservesFifoOrder_WhenSynchronousBurstExceedsBatchLimit()
    {
        const int customMessageCount = (OpAmpPipe.MaxSendsPerDrainBatch * 2) + 5;

        using var transport = new InlineCompletionTransport();
        var settings = new OpAmpClientSettings
        {
            MaxPendingCustomMessages = customMessageCount + 10,
        };
        var processor = new FrameProcessor();
        using var pipe = new OpAmpPipe(settings, processor, transport);

        AppendIdentification(pipe);
        Assert.True(
            transport.WaitForFirstSend(TimeSpan.FromSeconds(5)),
            "The first send did not start within 5 seconds.");

        for (var i = 0; i < customMessageCount; i++)
        {
            AppendCustomMessage(pipe, i);
        }

        AppendHeartbeat(pipe);

        var initialDrainTask = pipe.DrainTask;
        transport.CompleteFirstSend();

        using var flushCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await pipe.FlushAsync(flushCancellation.Token);

        Assert.NotSame(initialDrainTask, pipe.DrainTask);
        Assert.Equal(customMessageCount + 2, transport.SendCount);
        Assert.Equal(
            Enumerable.Range(1, customMessageCount + 2).Select(i => (ulong)i),
            transport.SequenceNumbers);
    }

    [Fact]
    public async Task OpAmpPipe_ContinuesDrainingBurst_WhenSynchronousSendFails()
    {
        const int customMessageCount = 8;

        using var transport = new InlineCompletionTransport(
            syncThrowOnSendNumber: 3,
            faultedTaskOnSendNumber: 6);
        var settings = new OpAmpClientSettings();
        var processor = new FrameProcessor();
        using var pipe = new OpAmpPipe(settings, processor, transport);

        AppendIdentification(pipe);
        Assert.True(
            transport.WaitForFirstSend(TimeSpan.FromSeconds(5)),
            "The first send did not start within 5 seconds.");

        for (var i = 0; i < customMessageCount; i++)
        {
            AppendCustomMessage(pipe, i);
        }

        transport.CompleteFirstSend();

        using var flushCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await pipe.FlushAsync(flushCancellation.Token);

        Assert.Equal(customMessageCount + 1, transport.SendCount);
        Assert.Equal(
            Enumerable.Range(1, customMessageCount + 1).Select(i => (ulong)i),
            transport.SequenceNumbers);
    }

    [Fact]
    public async Task OpAmpPipe_ContinuesDrainingBurst_WhenSendExceptionToStringThrows()
    {
        const int customMessageCount = 4;

        using var eventListener = new OpAmpErrorEventListener();
        using var transport = new InlineCompletionTransport(
            throwingToStringExceptionOnSendNumber: 2);
        var settings = new OpAmpClientSettings();
        var processor = new FrameProcessor();
        using var pipe = new OpAmpPipe(settings, processor, transport);

        AppendIdentification(pipe);
        Assert.True(
            transport.WaitForFirstSend(TimeSpan.FromSeconds(5)),
            "The first send did not start within 5 seconds.");

        for (var i = 0; i < customMessageCount; i++)
        {
            AppendCustomMessage(pipe, i);
        }

        transport.CompleteFirstSend();

        using var flushCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await pipe.FlushAsync(flushCancellation.Token);

        Assert.Equal(customMessageCount + 1, transport.SendCount);
        Assert.Equal(
            Enumerable.Range(1, customMessageCount + 1).Select(i => (ulong)i),
            transport.SequenceNumbers);
    }

    [Fact]
    public async Task OpAmpPipe_StopsDrainingBurst_WhenDisposedDuringInFlightSend()
    {
        using var transport = new InlineCompletionTransport();
        var settings = new OpAmpClientSettings();
        var processor = new FrameProcessor();
        var pipe = new OpAmpPipe(settings, processor, transport);

        AppendIdentification(pipe);
        Assert.True(
            transport.WaitForFirstSend(TimeSpan.FromSeconds(5)),
            "The first send did not start within 5 seconds.");

        for (var i = 0; i < 8; i++)
        {
            AppendCustomMessage(pipe, i);
        }

        // Leave accumulated data intact (Dispose clears pendingFrames, not hasAccumulatedData)
        // so this test exercises the drain loop's disposal guard.
        AppendHeartbeat(pipe);

        var flushTask = pipe.FlushAsync(TestContext.Current.CancellationToken);
        var drainTask = pipe.DrainTask;

        pipe.Dispose();
        await flushTask;

        transport.CompleteFirstSend();
        await drainTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(1, transport.SendCount);
    }

    [Fact]
    public void OpAmpPipe_UsesServerAssignedInstanceUid_AssignedWhileWaitingForTheSocket()
    {
        using var transport = new WaitingForSocketTransport();
        var settings = new OpAmpClientSettings();
        var processor = new FrameProcessor();
        using var pipe = new OpAmpPipe(settings, processor, transport);
        var newInstanceUid = ByteString.CopyFrom([.. Enumerable.Range(1, 16).Select(i => (byte)i)]);
        var serverFrame = new ServerToAgent
        {
            AgentIdentification = new AgentIdentification { NewInstanceUid = newInstanceUid },
        }.ToByteArray();

        AppendIdentification(pipe);
        Assert.True(
            transport.WaitForSendStarted(TimeSpan.FromSeconds(5)),
            "The send did not start within 5 seconds.");

        processor.OnServerFrame(new ReadOnlySequence<byte>(serverFrame));
        transport.FreeSocket();

        Assert.True(
            transport.WaitForSent(TimeSpan.FromSeconds(5)),
            "The message was not sent within 5 seconds.");
        Assert.Equal(newInstanceUid, transport.SentInstanceUid);
    }

    internal override MockControlledTransport GetTransport(Action? firstSendCallback = null) => new MockControlledWsTransport(firstSendCallback);

    private sealed class InlineCompletionTransport : IOpAmpTransport, IDisposable
    {
        // Hold the first send while the queue fills; every later send completes synchronously.
        private readonly TaskCompletionSource<bool> firstSendCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim firstSendStarted = new();
        private readonly Lock stateLock = new();
        private readonly HashSet<int> inlineSendThreadIds = [];
        private readonly List<ulong> sequenceNumbers = [];
        private readonly int? syncThrowOnSendNumber;
        private readonly int? faultedTaskOnSendNumber;
        private readonly int? throwingToStringExceptionOnSendNumber;
        private int maximumStackDepth;
        private int minimumStackDepth = int.MaxValue;
        private int sendCount;

        public InlineCompletionTransport(
            int? syncThrowOnSendNumber = null,
            int? faultedTaskOnSendNumber = null,
            int? throwingToStringExceptionOnSendNumber = null)
        {
            this.syncThrowOnSendNumber = syncThrowOnSendNumber;
            this.faultedTaskOnSendNumber = faultedTaskOnSendNumber;
            this.throwingToStringExceptionOnSendNumber = throwingToStringExceptionOnSendNumber;
        }

        public int SendCount => Volatile.Read(ref this.sendCount);

        public IReadOnlyCollection<int> InlineSendThreadIds
        {
            get
            {
                lock (this.stateLock)
                {
                    return [.. this.inlineSendThreadIds];
                }
            }
        }

        public IReadOnlyList<ulong> SequenceNumbers
        {
            get
            {
                lock (this.stateLock)
                {
                    return [.. this.sequenceNumbers];
                }
            }
        }

        public int StackDepthGrowth
        {
            get
            {
                lock (this.stateLock)
                {
                    return this.maximumStackDepth - this.minimumStackDepth;
                }
            }
        }

        public Task SendAsync<T>(T message, CancellationToken token, Action<T>? beforeSerialize = null)
            where T : IMessage<T>
        {
            var currentSend = Interlocked.Increment(ref this.sendCount);
            if (message is AgentToServer agentMessage)
            {
                lock (this.stateLock)
                {
                    this.sequenceNumbers.Add(agentMessage.SequenceNum);
                }
            }

            if (currentSend == 1)
            {
                this.firstSendStarted.Set();
                return this.firstSendCompletion.Task;
            }

            var stackDepth = new StackTrace().FrameCount;
            var threadId = Environment.CurrentManagedThreadId;
            lock (this.stateLock)
            {
                this.minimumStackDepth = Math.Min(this.minimumStackDepth, stackDepth);
                this.maximumStackDepth = Math.Max(this.maximumStackDepth, stackDepth);
                this.inlineSendThreadIds.Add(threadId);
            }

            if (currentSend == this.syncThrowOnSendNumber)
            {
                throw new InvalidOperationException($"Simulated synchronous send failure on send #{currentSend}.");
            }

            if (currentSend == this.faultedTaskOnSendNumber)
            {
                return Task.FromException(new InvalidOperationException($"Simulated faulted task on send #{currentSend}."));
            }

            if (currentSend == this.throwingToStringExceptionOnSendNumber)
            {
                throw new ThrowingToStringException();
            }

            return Task.CompletedTask;
        }

        public bool WaitForFirstSend(TimeSpan timeout) => this.firstSendStarted.Wait(timeout);

        public void CompleteFirstSend() => this.firstSendCompletion.SetResult(true);

        public void Dispose() => this.firstSendStarted.Dispose();
    }

    private sealed class WaitingForSocketTransport : IOpAmpTransport, IDisposable
    {
        // Like WsTransmitter waiting for its send lock, a send waits for the socket before it serializes the message.
        private readonly TaskCompletionSource<bool> socketFree = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim sendStarted = new();
        private readonly ManualResetEventSlim sent = new();

        public ByteString? SentInstanceUid { get; private set; }

        public async Task SendAsync<T>(T message, CancellationToken token, Action<T>? beforeSerialize = null)
            where T : IMessage<T>
        {
            this.sendStarted.Set();
            await this.socketFree.Task.ConfigureAwait(false);

            beforeSerialize?.Invoke(message);
            this.SentInstanceUid = ((AgentToServer)(object)message).InstanceUid;
            this.sent.Set();
        }

        public bool WaitForSendStarted(TimeSpan timeout) => this.sendStarted.Wait(timeout);

        public bool WaitForSent(TimeSpan timeout) => this.sent.Wait(timeout);

        public void FreeSocket() => this.socketFree.SetResult(true);

        public void Dispose()
        {
            this.sendStarted.Dispose();
            this.sent.Dispose();
        }
    }

    private sealed class ThrowingToStringException : Exception
    {
        public override string ToString() => throw new InvalidOperationException("Simulated ToString failure.");
    }

    private sealed class OpAmpErrorEventListener : EventListener
    {
        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            if (eventSource.Name == "OpenTelemetry-OpAmp-Client")
            {
                this.EnableEvents(eventSource, EventLevel.Error);
            }
        }
    }
}

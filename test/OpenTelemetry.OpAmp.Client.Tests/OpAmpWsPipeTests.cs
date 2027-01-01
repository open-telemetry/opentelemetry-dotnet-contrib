// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Reflection;
using Google.Protobuf;
using OpAmp.Proto.V1;
using OpenTelemetry.OpAmp.Client.Internal;
using OpenTelemetry.OpAmp.Client.Internal.Transport;
using OpenTelemetry.OpAmp.Client.Internal.Transport.WebSocket;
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

    [Fact]
    public async Task OpAmpPipe_WhileDisconnected_CoalescesStatePreservesFifoAndAttachesStatusToFirstFrame()
    {
        using var transport = new ReconnectableMockWsTransport();
        var settings = new OpAmpClientSettings
        {
            ConnectionType = ConnectionType.WebSocket,
        };
        settings.EffectiveConfigurationReporting.EnableReporting = true;
        settings.Heartbeat.IsEnabled = true;

        var processor = new FrameProcessor();
        using var pipe = new OpAmpPipe(settings, processor, transport);

        // Initial connection sends frame 0 with identification, capabilities, and health.
        transport.NotifyConnected(pipe, isReconnect: false);
        AppendIdentification(pipe);
        await transport.WaitForMessagesAsync(1);
        transport.CompleteNextSend();

        Assert.Equal(0UL, transport.Messages[0].SequenceNum);
        Assert.NotNull(transport.Messages[0].AgentDescription);
        Assert.NotNull(transport.Messages[0].Health);

        // Disconnect: nothing should be sent while disconnected.
        transport.SetConnected(pipe, connected: false);

        // Queue two custom messages, then overwrite effective config twice so only the latest state is sent last.
        AppendCustomMessage(pipe, 0);
        AppendCustomMessage(pipe, 1);
        AppendEffectiveConfig(pipe, size: 8);
        AppendEffectiveConfig(pipe, size: 32);

        Assert.Single(transport.Messages);

        // Reconnect: frames keep strict FIFO order (custom 0, custom 1, then latest state),
        // and the first frame on the new connection carries AgentDescription, Capabilities, and Health.
        transport.SetConnected(pipe, connected: true);

        await transport.WaitForMessagesAsync(2);
        transport.CompleteNextSend();
        await transport.WaitForMessagesAsync(3);
        transport.CompleteNextSend();
        await transport.WaitForMessagesAsync(4);
        transport.CompleteNextSend();

        var sent = transport.Messages;
        Assert.Equal(4, sent.Count);
        Assert.Equal([0UL, 1UL, 2UL, 3UL], [.. sent.Select(m => m.SequenceNum)]);

        // First frame on reconnected session (custom-0) carries AgentDescription, Capabilities, and Health.
        Assert.Equal("type-0", sent[1].CustomMessage.Type);
        Assert.NotNull(sent[1].AgentDescription);
        Assert.NotNull(sent[1].Health);
        Assert.True(sent[1].Capabilities > 0);

        // Second frame is custom-1.
        Assert.Equal("type-1", sent[2].CustomMessage.Type);

        // Latest accumulated state is sent last without stale size=8 replay.
        Assert.Null(sent[3].CustomMessage);
        Assert.NotNull(sent[3].EffectiveConfig);
        Assert.Equal(32, sent[3].EffectiveConfig.ConfigMap.ConfigMap["config"].Body.Length);
    }

    [Fact]
    public async Task OpAmpPipe_PreWriteFailureIsRetainedFirstOnReconnect_WhileMidWriteFailureLeavesSequenceGap()
    {
        using var transport = new ReconnectableMockWsTransport();
        var settings = new OpAmpClientSettings { ConnectionType = ConnectionType.WebSocket };
        settings.Heartbeat.IsEnabled = true;
        var processor = new FrameProcessor();
        using var pipe = new OpAmpPipe(settings, processor, transport);

        transport.NotifyConnected(pipe, isReconnect: false);
        AppendIdentification(pipe);
        await transport.WaitForMessagesAsync(1);
        transport.CompleteNextSend();

        // Queue custom-0 (seq 1) and custom-1 (seq 2); fail custom-0 BEFORE any byte was written.
        AppendCustomMessage(pipe, 0);
        await transport.WaitForMessagesAsync(2);
        AppendCustomMessage(pipe, 1);

        transport.SetConnected(pipe, connected: false);
        transport.FaultNextSend(WsConnectionUnavailable.CreateException("closed before write"));

        // Start a FlushAsync while disconnected; it must complete only after reconnect flushes
        // both custom-0 and custom-1.
        var flushAcrossReconnect = pipe.FlushAsync(TestContext.Current.CancellationToken);
        Assert.False(flushAcrossReconnect.IsCompleted);

        transport.SetConnected(pipe, connected: true);

        // custom-0 (seq 1) is re-sent first on the new connection with connection status attached!
        await transport.WaitForMessagesAsync(3);
        Assert.Equal(1UL, transport.Messages[2].SequenceNum);
        Assert.Equal("type-0", transport.Messages[2].CustomMessage.Type);
        Assert.NotNull(transport.Messages[2].AgentDescription);
        Assert.NotNull(transport.Messages[2].Health);
        transport.CompleteNextSend();

        // custom-1 (seq 2) follows in strict FIFO order, completing FlushAsync.
        await transport.WaitForMessagesAsync(4);
        Assert.Equal(2UL, transport.Messages[3].SequenceNum);
        Assert.Equal("type-1", transport.Messages[3].CustomMessage.Type);
        transport.CompleteNextSend();

        await CompleteWithinTimeoutAsync(flushAcrossReconnect);

        // Now send custom-2 (seq 3) and fail it mid-write (plain WebSocketException); it must not
        // be replayed, leaving a gap before custom-3 (seq 4).
        AppendCustomMessage(pipe, 2);
        await transport.WaitForMessagesAsync(5);
        transport.FaultNextSend(new WebSocketException("aborted mid-write"));

        AppendCustomMessage(pipe, 3);
        await transport.WaitForMessagesAsync(6);
        transport.CompleteNextSend();

        Assert.Equal(3UL, transport.Messages[4].SequenceNum);
        Assert.Equal(4UL, transport.Messages[5].SequenceNum);
        Assert.Equal("type-3", transport.Messages[5].CustomMessage.Type);
    }

    [Fact]
    public async Task OpAmpPipe_StopAsyncWhileDisconnected_CompletesImmediatelyAndAbandonsDisconnectFrame()
    {
        using var transport = new ReconnectableMockWsTransport();
        var settings = new OpAmpClientSettings { ConnectionType = ConnectionType.WebSocket };
        var processor = new FrameProcessor();
        using var pipe = new OpAmpPipe(settings, processor, transport);

        transport.SetConnected(pipe, connected: false);
        AppendCustomMessage(pipe, 0);
        AppendHeartbeat(pipe);

        var pendingFlush = pipe.FlushAsync(TestContext.Current.CancellationToken);
        Assert.False(pendingFlush.IsCompleted);

        await CompleteWithinTimeoutAsync(pipe.StopAsync(TestContext.Current.CancellationToken));
        await CompleteWithinTimeoutAsync(pendingFlush);

        Assert.Empty(transport.Messages);
    }

    [Fact]
    public async Task OpAmpPipe_ReconnectWithEmptyQueue_AutomaticallySendsIdentificationAndHealth()
    {
        using var transport = new ReconnectableMockWsTransport();
        var settings = new OpAmpClientSettings { ConnectionType = ConnectionType.WebSocket };
        settings.Heartbeat.IsEnabled = true;
        var processor = new FrameProcessor();
        using var pipe = new OpAmpPipe(settings, processor, transport);

        transport.NotifyConnected(pipe, isReconnect: false);
        AppendIdentification(pipe);
        await transport.WaitForMessagesAsync(1);
        transport.CompleteNextSend();
        await pipe.FlushAsync(TestContext.Current.CancellationToken);

        // Drop and reconnect with no pending messages queued while disconnected.
        transport.SetConnected(pipe, connected: false);
        transport.SetConnected(pipe, connected: true);

        await transport.WaitForMessagesAsync(2);
        transport.CompleteNextSend();

        Assert.Equal(1UL, transport.Messages[1].SequenceNum);
        Assert.NotNull(transport.Messages[1].AgentDescription);
        Assert.NotNull(transport.Messages[1].Health);

        var assignedUid = ByteString.CopyFrom([.. Enumerable.Range(10, 16).Select(i => (byte)i)]);
        processor.OnServerFrame(new ReadOnlySequence<byte>(new ServerToAgent
        {
            AgentIdentification = new AgentIdentification { NewInstanceUid = assignedUid },
        }.ToByteArray()));

        var disconnectFrame = (AgentToServer)typeof(OpAmpPipe)
            .GetMethod("BuildOversizedDisconnectFrame", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(pipe, null)!;
        Assert.Equal(assignedUid, disconnectFrame.InstanceUid);
        Assert.NotNull(disconnectFrame.AgentDisconnect);
    }

    [Fact]
    public async Task OpAmpPipe_PreWriteRetryCountingInFlightStopDisconnectAndLifecycleGuards()
    {
        using var transport = new ReconnectableMockWsTransport();
        var settings = new OpAmpClientSettings
        {
            ConnectionType = ConnectionType.WebSocket,
            MaxPendingCustomMessages = 1,
        };
        settings.Heartbeat.IsEnabled = true;

        var processor = new FrameProcessor();
        using var pipe = new OpAmpPipe(settings, processor, transport);

        // 1. Pre-write failure on the very first frame (hadConnectionStatus == true) restores
        //    needsConnectionStatus and retains a non-custom retryFrame (IsCustom == false).
        transport.NotifyConnected(pipe, isReconnect: false);
        AppendIdentification(pipe);
        await transport.WaitForMessagesAsync(1);
        transport.SetConnected(pipe, connected: false);
        transport.FaultNextSend(WsConnectionUnavailable.CreateException("closed before initial frame"));
        await ReconnectableMockWsTransport.WaitForInFlightSendSettledAsync(pipe);

        // Non-custom retryFrame does not count towards MaxPendingCustomMessages == 1.
        AppendCustomMessage(pipe, 0);

        // Reconnect: non-custom retryFrame flushes first with connection status, then custom-0 starts.
        transport.SetConnected(pipe, connected: true);
        await transport.WaitForMessagesAsync(2);
        Assert.NotNull(transport.Messages[1].AgentDescription);
        Assert.NotNull(transport.Messages[1].Health);
        transport.CompleteNextSend();

        await transport.WaitForMessagesAsync(3);
        transport.SetConnected(pipe, connected: false);
        transport.FaultNextSend(WsConnectionUnavailable.CreateException("closed before custom-0"));
        await ReconnectableMockWsTransport.WaitForInFlightSendSettledAsync(pipe);

        // Custom retryFrame (IsCustom == true) DOES count towards MaxPendingCustomMessages == 1.
        var limitEx = Assert.Throws<InvalidOperationException>(() => AppendCustomMessage(pipe, 1));
        Assert.Contains("limit of 1 messages", limitEx.Message, StringComparison.Ordinal);

        // 2. Reconnect so custom-0 is in-flight (isBusy == true), then begin StopAsync and drop
        //    the transport before faulting the in-flight send so SendMessageAsync abandons unsent state.
        transport.SetConnected(pipe, connected: true);
        await transport.WaitForMessagesAsync(4);
        var stopTask = pipe.StopAsync(TestContext.Current.CancellationToken);
        transport.SetConnected(pipe, connected: false);
        transport.FaultNextSend(new WebSocketException("dropped while stopping"));
        await ReconnectableMockWsTransport.WaitForInFlightSendSettledAsync(pipe);

        await CompleteWithinTimeoutAsync(stopTask);

        // 3. Notifications arriving after StopAsync or Dispose are ignored safely.
        transport.NotifyConnected(pipe, isReconnect: true);
        pipe.Dispose();
        transport.NotifyConnected(pipe, isReconnect: true);
        Assert.Equal(4, transport.Messages.Count);
    }

    internal override MockControlledTransport GetTransport(Action? firstSendCallback = null) => new MockControlledWsTransport(firstSendCallback);

    private sealed class InlineCompletionTransport : IOpAmpTransport, IDisposable
    {
        // Hold the first send while the queue fills; every later send completes synchronously.
        private readonly TaskCompletionSource<bool> firstSendCompletion = new();
        private readonly ManualResetEventSlim firstSendStarted = new();
        private readonly Lock stackDepthLock = new();
        private int maximumStackDepth;
        private int minimumStackDepth = int.MaxValue;
        private int sendCount;

        public int SendCount => Volatile.Read(ref this.sendCount);

        public bool IsConnected => true;

        public int StackDepthGrowth
        {
            get
            {
                lock (this.stackDepthLock)
                {
                    return this.maximumStackDepth - this.minimumStackDepth;
                }
            }
        }

        public Task SendAsync<T>(T message, CancellationToken token, Action<T>? beforeSerialize = null)
            where T : IMessage<T>
        {
            if (Interlocked.Increment(ref this.sendCount) == 1)
            {
                this.firstSendStarted.Set();
                return this.firstSendCompletion.Task;
            }

            var stackDepth = new StackTrace().FrameCount;
            lock (this.stackDepthLock)
            {
                this.minimumStackDepth = Math.Min(this.minimumStackDepth, stackDepth);
                this.maximumStackDepth = Math.Max(this.maximumStackDepth, stackDepth);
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

        public bool IsConnected => true;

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

    private sealed class ReconnectableMockWsTransport : MockControlledWsTransport
    {
        private volatile bool connected = true;

        public override bool IsConnected => this.connected;

        public static Task WaitForInFlightSendSettledAsync(OpAmpPipe pipe)
            => (Task?)typeof(OpAmpPipe)
                .GetField("flushTask", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(pipe) ?? Task.CompletedTask;

        public void SetConnected(OpAmpPipe pipe, bool connected)
        {
            if (connected)
            {
                this.connected = true;
                this.NotifyConnected(pipe, isReconnect: true);
            }
            else
            {
                this.connected = false;
                typeof(OpAmpPipe)
                    .GetMethod("OnTransportDisconnected", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(pipe, null);
            }
        }

        public void NotifyConnected(OpAmpPipe pipe, bool isReconnect)
        {
            typeof(OpAmpPipe)
                .GetMethod("OnTransportConnected", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(pipe, [isReconnect]);
        }
    }
}

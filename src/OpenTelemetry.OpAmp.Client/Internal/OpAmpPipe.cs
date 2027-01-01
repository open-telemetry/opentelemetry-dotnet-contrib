// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Net.WebSockets;
using Google.Protobuf;
using OpAmp.Proto.V1;
using OpenTelemetry.OpAmp.Client.Internal.Messages;
using OpenTelemetry.OpAmp.Client.Internal.Services.Heartbeat;
using OpenTelemetry.OpAmp.Client.Internal.Transport;
using OpenTelemetry.OpAmp.Client.Internal.Transport.Http;
using OpenTelemetry.OpAmp.Client.Internal.Transport.WebSocket;
using OpenTelemetry.OpAmp.Client.Listeners;
using OpenTelemetry.OpAmp.Client.Settings;

namespace OpenTelemetry.OpAmp.Client.Internal;

internal sealed class OpAmpPipe : IDisposable
{
    private static readonly byte[] EmptyInstanceUid = new byte[16];

    private readonly OpAmpClientSettings settings;
    private readonly IOpAmpTransport transport;
    private readonly FrameProcessor processor;
    private readonly ulong pipeStartTimeUnixNano;
    private readonly int maxPendingCustomMessages;
    private readonly int maxPendingMessageBytes;
    private readonly Lock frameLock = new();
    private readonly CancellationTokenSource tokenSource = new();
    private readonly ServerFrameHandler frameHandler;
    private readonly Action<AgentToServer> applyAssignedInstanceUid;
    private readonly FrameBuilder currentFrame;
    private readonly Queue<PendingFrame> pendingFrames = [];

    // Flush waiters ordered by target. Targets are captured under frameLock from a monotonic counter,
    // so appending keeps the list sorted.
    private readonly LinkedList<FlushWaiter> flushWaiters = new();

    private PendingFrame? retryFrame;
    private bool needsConnectionStatus;
    private bool isBusy;
    private bool isDisposed;
    private bool isStopped;
    private bool hasAccumulatedData;
    private long pendingMessageBytes;
    private ByteString? assignedInstanceUid;
    private Task? flushTask;
    private long framesBuilt;
    private long framesCompleted;

    public OpAmpPipe(OpAmpClientSettings settings, FrameProcessor processor)
        : this(settings, processor, ConstructTransport(settings, processor))
    {
    }

    public OpAmpPipe(
        OpAmpClientSettings settings,
        FrameProcessor processor,
        IOpAmpTransport transport)
    {
        this.settings = settings;
        this.processor = processor;
        this.transport = transport;
        this.pipeStartTimeUnixNano = GetCurrentTimeInNanoseconds();
        this.currentFrame = new FrameBuilder(settings);
        this.maxPendingCustomMessages = settings.MaxPendingCustomMessages;
        this.maxPendingMessageBytes = settings.MaxPendingMessageBytes;

        this.frameHandler = new(this.OnServerFrameReceived);
        this.processor.Subscribe(this.frameHandler);
        this.applyAssignedInstanceUid = this.ApplyAssignedInstanceUid;

        if (this.transport is WsTransport wsTransport)
        {
            this.needsConnectionStatus = true;
            wsTransport.ConfigurePipeCallbacks(
                this.OnTransportConnected,
                this.OnTransportDisconnected,
                this.BuildOversizedDisconnectFrame);
        }
    }

    public async Task StartAsync(CancellationToken token = default)
    {
        lock (this.frameLock)
        {
            this.needsConnectionStatus = true;
        }

        if (this.transport is WsTransport wsTransport)
        {
            await wsTransport.StartAsync(token)
                .ConfigureAwait(false);
        }

        this.AppendMessage(MessageBuilderHelper.AppendIdentification);

        // Ensure identification is sent.
        await this.FlushAsync(token)
            .ConfigureAwait(false);
    }

    public async Task StopAsync(CancellationToken token = default)
    {
        var wsTransport = this.transport as WsTransport;
        wsTransport?.SuppressReconnects();

        // Set the pipe to stopped state. New data should not accumulate.
        lock (this.frameLock)
        {
            this.isStopped = true;
        }

        // Drain all accumulated data on the current connection on a best-effort basis.
        await this.FlushAsyncCore(force: true, token)
            .ConfigureAwait(false);

        token.ThrowIfCancellationRequested();

        var shouldSendDisconnect = false;
        lock (this.frameLock)
        {
            if (this.transport.IsConnected)
            {
                // Do not use AppendMessage(), it is already locked for closure and does extra flush attempt.
                MessageBuilderHelper.AppendAgentDisconnect(this.currentFrame);

                // Mark the stop frame is available.
                this.hasAccumulatedData = true;
                shouldSendDisconnect = true;
            }
        }

        if (shouldSendDisconnect)
        {
            // Do final flush and send disconnect
            await this.FlushAsyncCore(force: true, token)
                .ConfigureAwait(false);
        }

        if (wsTransport is not null)
        {
            await wsTransport.StopAsync(token)
                .ConfigureAwait(false);
        }
    }

    public void AppendMessage(Action<IFrameBuilder> messageRequest)
    {
        lock (this.frameLock)
        {
            if (!this.IsAcceptingMessagesLocked())
            {
                return; // Discard any new messages
            }

            // Mark before invoking: the callback may partially modify the builder and then throw,
            // and any retained data must still be counted against the byte limit.
            this.hasAccumulatedData = true;
            messageRequest(this.currentFrame);
        }

        this.TryFlush(this.tokenSource.Token);
    }

    public void AppendCustomMessage(string capability, string type, ReadOnlyMemory<byte> data)
    {
        lock (this.frameLock)
        {
            if (!this.IsAcceptingMessagesLocked())
            {
                return; // Discard any new messages
            }

            var queuedCustomCount = this.pendingFrames.Count + (this.retryFrame is { IsCustom: true } ? 1 : 0);
            if (queuedCustomCount >= this.maxPendingCustomMessages)
            {
                throw new InvalidOperationException(
                    $"The pending message queue has reached its limit of {this.maxPendingCustomMessages} messages.");
            }

            // Accumulated state reports are sent in the same frame, so they count towards the byte
            // limit. The size is measured before the builder is modified so a rejected message
            // leaves those reports intact.
            var availableBytes = this.maxPendingMessageBytes - this.pendingMessageBytes;
            var frameBytes = (long)data.Length;

            // Only measure the accumulated reports when the payload alone fits.
            if (frameBytes <= availableBytes && this.hasAccumulatedData)
            {
                frameBytes += this.currentFrame.CalculateSize();
            }

            if (frameBytes > availableBytes)
            {
                throw new InvalidOperationException(
                    $"The pending message queue would exceed its limit of {this.maxPendingMessageBytes} bytes.");
            }

            MessageBuilderHelper.AppendCustomMessage(this.currentFrame, capability, type, data);

            this.pendingFrames.Enqueue(new PendingFrame(this.currentFrame.Build(), frameBytes, isCustom: true));
            this.framesBuilt++;
            this.pendingMessageBytes += frameBytes;
            this.hasAccumulatedData = false;
        }

        this.TryFlush(this.tokenSource.Token);
    }

    public Task FlushAsync(CancellationToken token = default) =>
        this.FlushAsyncCore(force: false, token);

    public void Dispose()
    {
        lock (this.frameLock)
        {
            if (this.isDisposed)
            {
                return;
            }

            this.isDisposed = true;
            this.retryFrame = null;
            this.pendingFrames.Clear();
            this.pendingMessageBytes = 0;
            this.CompleteFlushWaitersLocked();
        }

        this.tokenSource.Cancel();
        this.tokenSource.Dispose();

        this.processor.Unsubscribe(this.frameHandler);

        if (this.transport is IDisposable disposableTransport)
        {
            disposableTransport.Dispose();
        }
    }

    private static ulong GetCurrentTimeInNanoseconds()
        => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000;

    private static IOpAmpTransport ConstructTransport(OpAmpClientSettings settings, FrameProcessor processor) => settings.ConnectionType switch
    {
        ConnectionType.WebSocket => new WsTransport(settings, processor),
        ConnectionType.Http => new PlainHttpTransport(settings, processor),
        _ => throw new NotSupportedException("Unsupported transport type"),
    };

    private void OnTransportConnected(bool isReconnect)
    {
        lock (this.frameLock)
        {
            if (this.isDisposed || this.isStopped)
            {
                return;
            }

            this.needsConnectionStatus = true;

            if (isReconnect && !this.HasDataToSendLocked() && this.IsAcceptingMessagesLocked())
            {
                MessageBuilderHelper.AppendIdentification(this.currentFrame);
                this.hasAccumulatedData = true;
            }

            this.TryStartFlushLocked(this.tokenSource.Token);
            this.CompleteFlushWaitersLocked();
        }
    }

    private void OnTransportDisconnected()
    {
        lock (this.frameLock)
        {
            this.needsConnectionStatus = true;

            if (this.isStopped && !this.isBusy)
            {
                this.AbandonUnsentLocked();
            }
        }
    }

    private AgentToServer BuildOversizedDisconnectFrame()
    {
        lock (this.frameLock)
        {
            return this.currentFrame.BuildDisconnectFrame(this.assignedInstanceUid);
        }
    }

    private HealthReport? CreateCurrentHealthReport()
        => this.settings.Heartbeat.IsEnabled
            ? new HealthReport
            {
                StartTime = this.pipeStartTimeUnixNano,
                StatusTime = GetCurrentTimeInNanoseconds(),
                IsHealthy = true,
                Status = "OK",
            }
            : null;

    private void AbandonUnsentLocked()
    {
        this.retryFrame = null;
        this.pendingFrames.Clear();
        this.pendingMessageBytes = 0;
        if (this.hasAccumulatedData)
        {
            this.framesBuilt++;
            this.hasAccumulatedData = false;
        }

        this.framesCompleted = this.framesBuilt;
        this.CompleteFlushWaitersLocked();
    }

    private async Task WaitForFlushAsync(LinkedListNode<FlushWaiter> waiterNode, CancellationToken token)
    {
        var flushTask = waiterNode.Value.Completion.Task;

        if (!token.CanBeCanceled)
        {
            await flushTask.ConfigureAwait(false);
            return;
        }

        var cancellationCompletion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = token.Register(
            static state => ((TaskCompletionSource<bool>?)state)?.TrySetResult(true),
            cancellationCompletion);

        if (await Task.WhenAny(flushTask, cancellationCompletion.Task).ConfigureAwait(false) == cancellationCompletion.Task)
        {
            // Do not leave abandoned waiters queued behind a stalled send.
            lock (this.frameLock)
            {
                if (waiterNode.List is not null)
                {
                    this.flushWaiters.Remove(waiterNode);
                }
            }

            token.ThrowIfCancellationRequested();
        }

        await flushTask.ConfigureAwait(false);
    }

    private bool IsAcceptingMessagesLocked()
        => !this.isStopped &&
            !this.isDisposed &&
            !this.tokenSource.IsCancellationRequested;

    private Task FlushAsyncCore(bool force, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        lock (this.frameLock)
        {
            if (!force && (this.isStopped ||
                this.isDisposed ||
                this.tokenSource.IsCancellationRequested))
            {
                return Task.CompletedTask;
            }

            // Snapshot: everything built so far plus the frame that will carry accumulated data.
            // Data appended after this point does not extend this flush.
            var targetFrameCount = this.framesBuilt + (this.hasAccumulatedData ? 1 : 0);

            this.TryStartFlushLocked(token);

            if (this.isDisposed || this.framesCompleted >= targetFrameCount)
            {
                return Task.CompletedTask;
            }

            var waiterNode = this.flushWaiters.AddLast(new FlushWaiter(targetFrameCount));
            return this.WaitForFlushAsync(waiterNode, token);
        }
    }

    private void TryFlush(CancellationToken token)
    {
        lock (this.frameLock)
        {
            this.TryStartFlushLocked(token);
            this.CompleteFlushWaitersLocked();
        }
    }

    private bool HasDataToSendLocked()
        => this.retryFrame is not null || this.hasAccumulatedData || this.pendingFrames.Count > 0;

    private Task? TryStartFlushLocked(CancellationToken token)
    {
        if (this.isDisposed || !this.HasDataToSendLocked() || this.isBusy)
        {
            return null;
        }

        if (!this.transport.IsConnected)
        {
            if (this.isStopped)
            {
                this.AbandonUnsentLocked();
            }

            return null;
        }

        this.isBusy = true;

        PendingFrame inFlight;
        var attachConnectionStatus = this.needsConnectionStatus;
        this.needsConnectionStatus = false;

        if (this.retryFrame is { } retry)
        {
            this.retryFrame = null;
            if (retry.IsCustom)
            {
                this.pendingMessageBytes -= retry.Bytes;
            }

            inFlight = retry;
        }
        else if (this.pendingFrames.Count > 0)
        {
            inFlight = this.pendingFrames.Dequeue();
            this.pendingMessageBytes -= inFlight.Bytes;
        }
        else
        {
            var message = this.currentFrame.Build();
            this.framesBuilt++;
            this.hasAccumulatedData = false;
            inFlight = new PendingFrame(message, bytes: 0, isCustom: false);
        }

        if (attachConnectionStatus && inFlight.Message.AgentDisconnect is null)
        {
            this.currentFrame.PopulateConnectionStatus(inFlight.Message, this.CreateCurrentHealthReport());
        }

        // Always dispatch asynchronously so a synchronously completing transport cannot
        // recursively drain the queue and eventually overflow the call stack. The send task
        // must start even when token is canceled so SendMessageAsync can release the busy state.
        this.flushTask = Task.Run(
            () => this.SendMessageAsync(inFlight, attachConnectionStatus, token),
            CancellationToken.None);

        return this.flushTask;
    }

    private void CompleteFlushWaitersLocked()
    {
        while (this.flushWaiters.First is { } first &&
            (this.isDisposed || first.Value.Target <= this.framesCompleted))
        {
            this.flushWaiters.RemoveFirst();
            first.Value.Completion.TrySetResult(true);
        }
    }

    private async Task SendMessageAsync(PendingFrame inFlight, bool hadConnectionStatus, CancellationToken token)
    {
        var retainForNextConnection = false;
        try
        {
            OpAmpClientEventSource.Log.SendingMessage();

            await this.transport.SendAsync(inFlight.Message, token, this.applyAssignedInstanceUid)
                .ConfigureAwait(false);
        }
        catch (WebSocketException ex) when (WsConnectionUnavailable.IsBeforeWrite(ex))
        {
            retainForNextConnection = true;
        }
        catch (Exception ex)
        {
            OpAmpClientEventSource.Log.SendMessageException(ex);
        }
        finally
        {
            // HTTP sends include synchronous response dispatch. Keep the slot busy until
            // every listener has returned so later responses cannot overtake this one.
            lock (this.frameLock)
            {
                this.isBusy = false;

                if (retainForNextConnection && !this.isDisposed && !this.isStopped)
                {
                    this.retryFrame = inFlight;
                    if (inFlight.IsCustom)
                    {
                        this.pendingMessageBytes += inFlight.Bytes;
                    }

                    if (hadConnectionStatus)
                    {
                        this.needsConnectionStatus = true;
                    }
                }
                else
                {
                    if (hadConnectionStatus && !this.transport.IsConnected)
                    {
                        this.needsConnectionStatus = true;
                    }

                    this.framesCompleted++;
                }

                if (this.isStopped && !this.transport.IsConnected)
                {
                    this.AbandonUnsentLocked();
                }
                else
                {
                    this.TryStartFlushLocked(token);
                    this.CompleteFlushWaitersLocked();
                }
            }
        }
    }

    // The transport calls this right before it serializes the frame, so frames queued or
    // waiting to be sent when the server assigned a new UID are still sent with it.
    private void ApplyAssignedInstanceUid(AgentToServer message)
    {
        lock (this.frameLock)
        {
            if (this.assignedInstanceUid is { } instanceUid)
            {
                message.InstanceUid = instanceUid;
            }
        }
    }

    private void OnServerFrameReceived(ServerToAgent message)
    {
        // Handled here rather than by an AgentIdentificationMessage listener so the
        // new UID is applied before any field listener can queue another frame.
        if (message.AgentIdentification is { } agentIdentification)
        {
            this.SetInstanceUid(agentIdentification.NewInstanceUid);
        }
    }

    private void SetInstanceUid(ByteString instanceUid)
    {
        if (instanceUid.Length != 16)
        {
            OpAmpClientEventSource.Log.InvalidInstanceUid($"expected 16 bytes, received {instanceUid.Length}");
            return;
        }

        if (instanceUid.Span.SequenceEqual(EmptyInstanceUid))
        {
            OpAmpClientEventSource.Log.InvalidInstanceUid("all bytes are zero");
            return;
        }

        lock (this.frameLock)
        {
            this.assignedInstanceUid = instanceUid;
        }
    }

    // A queued frame and the bytes it counts towards MaxPendingMessageBytes.
    private readonly struct PendingFrame
    {
        public PendingFrame(AgentToServer message, long bytes, bool isCustom)
        {
            this.Message = message;
            this.Bytes = bytes;
            this.IsCustom = isCustom;
        }

        public AgentToServer Message { get; }

        public long Bytes { get; }

        public bool IsCustom { get; }
    }

    private readonly struct FlushWaiter
    {
        public FlushWaiter(long target)
        {
            this.Target = target;
        }

        public long Target { get; }

        public TaskCompletionSource<bool> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class ServerFrameHandler : IOpAmpListener<ServerToAgentMessage>
    {
        public ServerFrameHandler(Action<ServerToAgent> callback)
        {
            this.Callback = callback;
        }

        public Action<ServerToAgent> Callback { get; }

        public void HandleMessage(ServerToAgentMessage message) => this.Callback(message.Message);
    }
}

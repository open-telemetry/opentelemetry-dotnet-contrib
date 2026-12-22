// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using Google.Protobuf;
using OpAmp.Proto.V1;
using OpenTelemetry.OpAmp.Client.Internal.Messages;
using OpenTelemetry.OpAmp.Client.Internal.Transport;
using OpenTelemetry.OpAmp.Client.Internal.Transport.Http;
using OpenTelemetry.OpAmp.Client.Internal.Transport.WebSocket;
using OpenTelemetry.OpAmp.Client.Listeners;
using OpenTelemetry.OpAmp.Client.Settings;

namespace OpenTelemetry.OpAmp.Client.Internal;

internal sealed class OpAmpPipe : IDisposable
{
    private static readonly byte[] EmptyInstanceUid = new byte[16];

    private readonly IOpAmpTransport transport;
    private readonly FrameProcessor processor;
    private readonly int maxPendingCustomMessages;
    private readonly int maxPendingMessageBytes;
    private readonly bool retriesHttpFailures;
    private readonly Lock frameLock = new();
    private readonly CancellationTokenSource tokenSource = new();
    private readonly ServerFrameHandler frameHandler;
    private readonly Action<AgentToServer> applyAssignedInstanceUid;
    private readonly FrameBuilder currentFrame;
    private readonly Queue<PendingFrame> pendingFrames = [];

    // Flush waiters ordered by target. Targets are captured under frameLock from a monotonic counter,
    // so appending keeps the list sorted.
    private readonly LinkedList<FlushWaiter> flushWaiters = new();

    private bool isBusy;
    private bool isDisposed;
    private bool isStopped;
    private bool hasAccumulatedData;
    private bool retryReady;
    private long pendingMessageBytes;
    private ByteString? assignedInstanceUid;
    private Task? flushTask;
    private long framesBuilt;
    private long framesCompleted;
    private AgentToServer? retryMessage;
    private TimeSpan retryDelay = OpAmpClientDefaults.HttpRetryInitialDelay;
    private Timer? retryTimer;

    public OpAmpPipe(OpAmpClientSettings settings, FrameProcessor processor)
        : this(settings, processor, ConstructTransport(settings, processor))
    {
    }

    public OpAmpPipe(OpAmpClientSettings settings, FrameProcessor processor, IOpAmpTransport transport)
    {
        this.processor = processor;
        this.transport = transport;
        this.currentFrame = new FrameBuilder(settings);
        this.maxPendingCustomMessages = settings.MaxPendingCustomMessages;
        this.maxPendingMessageBytes = settings.MaxPendingMessageBytes;

        // Only the plain HTTP transport reports failures that allow the frame to be retried.
        // A failed WebSocket send means the connection is gone; that transport handles its lifecycle.
        this.retriesHttpFailures = transport is PlainHttpTransport;

        this.frameHandler = new(this.OnServerFrameReceived);
        this.processor.Subscribe(this.frameHandler);
        this.applyAssignedInstanceUid = this.ApplyAssignedInstanceUid;
    }

    public async Task StartAsync(CancellationToken token = default)
    {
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
        // Set the pipe to stopped state. New data should not accumulate.
        lock (this.frameLock)
        {
            this.isStopped = true;

            // Attempt a retained frame as part of draining instead of waiting for its backoff
            // delay. An attempt that fails during shutdown is not retried again.
            this.retryReady = true;
            this.retryTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        // Drain all accumulated data.
        await this.FlushAsyncCore(force: true, token)
            .ConfigureAwait(false);

        token.ThrowIfCancellationRequested();

        lock (this.frameLock)
        {
            // Do not use AppendMessage(), it is already locked for closure and does extra flush attempt.
            MessageBuilderHelper.AppendAgentDisconnect(this.currentFrame);

            // Mark the stop frame is available.
            this.hasAccumulatedData = true;
        }

        // Do final flush and send disconnect
        await this.FlushAsyncCore(force: true, token)
            .ConfigureAwait(false);

        if (this.transport is WsTransport wsTransport)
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

            if (this.pendingFrames.Count >= this.maxPendingCustomMessages)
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

            this.pendingFrames.Enqueue(new PendingFrame(this.currentFrame.Build(), frameBytes));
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
        Timer? retryTimer;
        lock (this.frameLock)
        {
            if (this.isDisposed)
            {
                return;
            }

            this.isDisposed = true;
            this.retryMessage = null;
            this.pendingFrames.Clear();
            this.pendingMessageBytes = 0;
            this.CompleteFlushWaitersLocked();
            retryTimer = this.retryTimer;
            this.retryTimer = null;
        }

        this.tokenSource.Cancel();
        this.tokenSource.Dispose();
        retryTimer?.Dispose();

        this.processor.Unsubscribe(this.frameHandler);

        if (this.transport is IDisposable disposableTransport)
        {
            disposableTransport.Dispose();
        }
    }

    private static IOpAmpTransport ConstructTransport(OpAmpClientSettings settings, FrameProcessor processor) => settings.ConnectionType switch
    {
        ConnectionType.WebSocket => new WsTransport(settings, processor),
        ConnectionType.Http => new PlainHttpTransport(settings, processor),
        _ => throw new NotSupportedException("Unsupported transport type"),
    };

    // Overlays the fields of a newer frame onto a retained frame so the retry carries the latest
    // state of each kind while keeping the data only the failed frame had.
    private static void MergeAccumulatedState(AgentToServer target, AgentToServer newer)
    {
        if (newer.AgentDescription is not null)
        {
            target.AgentDescription = newer.AgentDescription;
        }

        if (newer.Health is not null)
        {
            target.Health = newer.Health;
        }

        if (newer.EffectiveConfig is not null)
        {
            target.EffectiveConfig = newer.EffectiveConfig;
        }

        if (newer.RemoteConfigStatus is not null)
        {
            target.RemoteConfigStatus = newer.RemoteConfigStatus;
        }

        if (newer.PackageStatuses is not null)
        {
            target.PackageStatuses = newer.PackageStatuses;
        }

        if (newer.AgentDisconnect is not null)
        {
            target.AgentDisconnect = newer.AgentDisconnect;
        }

        if (newer.CustomCapabilities is not null)
        {
            target.CustomCapabilities = newer.CustomCapabilities;
        }

        if (newer.CustomMessage is not null)
        {
            target.CustomMessage = newer.CustomMessage;
        }

        if (newer.ConnectionSettingsRequest is not null)
        {
            target.ConnectionSettingsRequest = newer.ConnectionSettingsRequest;
        }

        if (newer.AvailableComponents is not null)
        {
            target.AvailableComponents = newer.AvailableComponents;
        }

        if (newer.ConnectionSettingsStatus is not null)
        {
            target.ConnectionSettingsStatus = newer.ConnectionSettingsStatus;
        }

        if (newer.Capabilities != 0)
        {
            target.Capabilities = newer.Capabilities;
        }

        if (newer.Flags != 0)
        {
            target.Flags = newer.Flags;
        }

        target.SequenceNum = newer.SequenceNum;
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
            // A retained frame counts as one future attempt because its retry was not started yet,
            // and accumulated data rides along with that attempt instead of being sent separately.
            // Data appended after this point does not extend this flush.
            var targetFrameCount = this.framesBuilt +
                (this.hasAccumulatedData || this.retryMessage is not null ? 1 : 0);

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
        => this.hasAccumulatedData || this.pendingFrames.Count > 0 || this.retryMessage is not null;

    private Task? TryStartFlushLocked(CancellationToken token)
    {
        if (this.isDisposed || !this.HasDataToSendLocked())
        {
            return null;
        }

        if (this.isBusy)
        {
            return null;
        }

        // Hold sends while a retained frame waits for its retry. New data accumulates and is
        // merged into the retried frame instead of racing ahead of it.
        if (this.retryMessage is not null && !this.retryReady)
        {
            return null;
        }

        this.isBusy = true;

        AgentToServer message;
        if (this.retryMessage is { } retryMessage)
        {
            message = retryMessage;
            this.retryMessage = null;
            this.retryReady = false;

            // The failed attempt was already counted as completed when the frame was retained,
            // so the retry attempt counts as a new frame for flush waiters.
            this.framesBuilt++;

            if (this.hasAccumulatedData)
            {
                this.hasAccumulatedData = false;
                MergeAccumulatedState(message, this.currentFrame.Build());
            }
        }
        else if (this.pendingFrames.Count > 0)
        {
            var pending = this.pendingFrames.Dequeue();
            message = pending.Message;
            this.pendingMessageBytes -= pending.Bytes;
        }
        else
        {
            message = this.currentFrame.Build();
            this.framesBuilt++;
            this.hasAccumulatedData = false;
        }

        // Always dispatch asynchronously so a synchronously completing transport cannot
        // recursively drain the queue and eventually overflow the call stack. The send task
        // must start even when token is canceled so SendMessageAsync can release the busy state.
        this.flushTask = Task.Run(
            () => this.SendMessageAsync(message, token),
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

    private async Task SendMessageAsync(AgentToServer message, CancellationToken token)
    {
        try
        {
            OpAmpClientEventSource.Log.SendingMessage();

            await this.transport.SendAsync(message, token, this.applyAssignedInstanceUid)
                .ConfigureAwait(false);

            this.ResetRetryState();
        }
        catch (Exception ex)
        {
            OpAmpClientEventSource.Log.SendMessageException(ex);

            if (this.retriesHttpFailures && ex is OpAmpHttpRequestException httpException)
            {
                this.RetainFailedFrame(message, httpException.RetryAfter);
            }
        }
        finally
        {
            // HTTP sends include synchronous response dispatch. Keep the slot busy until
            // every listener has returned so later responses cannot overtake this one.
            this.ReleaseBusy();
            this.TryFlush(token);
        }
    }

    // Keeps a frame whose HTTP request failed retryably so it can be sent again after a backoff
    // delay. The frame replaces the failed one as the message of record, so a newer frame built
    // from accumulated data is merged into it rather than losing the state it carried.
    private void RetainFailedFrame(AgentToServer message, TimeSpan? retryAfter)
    {
        lock (this.frameLock)
        {
            if (this.isDisposed || this.isStopped || this.retryMessage is not null)
            {
                return;
            }

            var delay = this.retryDelay;
            if (retryAfter is { } serverDelay && serverDelay > delay)
            {
                delay = serverDelay;
            }

            if (delay > OpAmpClientDefaults.HttpRetryMaxDelay)
            {
                delay = OpAmpClientDefaults.HttpRetryMaxDelay;
            }

            this.retryMessage = message;
            this.retryReady = false;

            OpAmpClientEventSource.Log.RetryingMessage((int)delay.TotalMilliseconds);

            this.retryTimer ??= new Timer(
                this.OnRetryTimer,
                null,
                Timeout.InfiniteTimeSpan,
                Timeout.InfiniteTimeSpan);
            this.retryTimer.Change(delay, Timeout.InfiniteTimeSpan);

            // Back off exponentially for the next failure, up to the maximum delay.
            var nextDelay = this.retryDelay.Ticks * 2;
            var maxDelay = OpAmpClientDefaults.HttpRetryMaxDelay.Ticks;
            this.retryDelay = TimeSpan.FromTicks(nextDelay < maxDelay ? nextDelay : maxDelay);
        }
    }

    private void ResetRetryState()
    {
        if (!this.retriesHttpFailures)
        {
            return;
        }

        lock (this.frameLock)
        {
            this.retryReady = false;
            this.retryDelay = OpAmpClientDefaults.HttpRetryInitialDelay;
            this.retryTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnRetryTimer(object? state)
    {
        lock (this.frameLock)
        {
            if (this.isDisposed || this.isStopped || this.retryMessage is null)
            {
                return;
            }

            this.retryReady = true;
            this.TryStartFlushLocked(this.tokenSource.Token);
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

    private void ReleaseBusy()
    {
        lock (this.frameLock)
        {
            this.isBusy = false;
            this.framesCompleted++;
        }
    }

    // A queued frame and the bytes it counts towards MaxPendingMessageBytes.
    private readonly struct PendingFrame(AgentToServer message, long bytes)
    {
        public AgentToServer Message { get; } = message;

        public long Bytes { get; } = bytes;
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

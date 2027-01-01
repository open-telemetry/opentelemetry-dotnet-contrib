// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Net.WebSockets;
using Google.Protobuf;
using OpenTelemetry.Internal;
using OpenTelemetry.OpAmp.Client.Internal.Utils;
using SystemNetWebSocket = System.Net.WebSockets.WebSocket;

namespace OpenTelemetry.OpAmp.Client.Internal.Transport.WebSocket;

/// <summary>
/// Reads OpAMP WebSocket messages from the server and dispatches them to the frame processor.
/// </summary>
internal sealed class WsReceiver : IDisposable
{
    internal static readonly TimeSpan DefaultOversizedDisconnectTimeout = TimeSpan.FromSeconds(2);

    private const int RentalBufferSize = 4 * 1024; // 4 KB
    private const int ReceiveBufferSize = 8 * 1024; // 8 KB

    private readonly SystemNetWebSocket ws;
    private readonly FrameProcessor processor;
    private readonly SemaphoreSlim sendLock;
    private readonly Func<IMessage>? createDisconnectFrame;
    private readonly TimeSpan oversizedDisconnectTimeout;
    private readonly CancellationTokenSource disposeTokenSource = new();

    private readonly byte[] receiveBuffer = new byte[ReceiveBufferSize];

    private CancellationTokenSource? linkedReceiveTokenSource;
    private Task? receiveTask;
    private bool disposed;

    public WsReceiver(
        SystemNetWebSocket ws,
        FrameProcessor processor,
        SemaphoreSlim sendLock,
        Func<IMessage>? createDisconnectFrame = null,
        TimeSpan? oversizedDisconnectTimeout = null)
    {
        Guard.ThrowIfNull(ws, nameof(ws));
        Guard.ThrowIfNull(processor, nameof(processor));
        Guard.ThrowIfNull(sendLock, nameof(sendLock));

        this.ws = ws;
        this.processor = processor;
        this.sendLock = sendLock;
        this.createDisconnectFrame = createDisconnectFrame;
        this.oversizedDisconnectTimeout = oversizedDisconnectTimeout ?? DefaultOversizedDisconnectTimeout;
    }

    public Task Completion => this.receiveTask ?? Task.CompletedTask;

    public void Start(CancellationToken token = default)
    {
#if NET
        ObjectDisposedException.ThrowIf(this.disposed, this);
#else
        if (this.disposed)
        {
            throw new ObjectDisposedException(nameof(WsReceiver));
        }
#endif

        if (this.receiveTask != null)
        {
            throw new InvalidOperationException("The WebSocket receiver has already been started.");
        }

        this.linkedReceiveTokenSource = CancellationTokenSource.CreateLinkedTokenSource(token, this.disposeTokenSource.Token);

        // Always dispatch to the thread pool. Invoked directly, the loop would run on the caller's
        // thread until a receive has to wait for data, which a server that keeps sending can postpone
        // indefinitely, so Start (and WsTransport.StartAsync) would never return.
        var receiveToken = this.linkedReceiveTokenSource.Token;
        this.receiveTask = Task.Run(
            () => this.ReceiveLoopAsync(receiveToken),
            CancellationToken.None);
    }

    /// <summary>
    /// Releases resources used by the receiver.
    /// </summary>
    /// <remarks>
    /// This method blocks until the background receive task has finished so pooled receive buffers
    /// are always returned and the <see cref="ClientWebSocket"/> is not used concurrently after
    /// disposal. <see cref="WsConnection.Dispose"/> aborts the socket before calling this method, so
    /// the wait is usually brief. For cooperative shutdown without blocking here, cancel the token
    /// passed to <see cref="Start"/> and complete a graceful close on the transport before disposing.
    /// </remarks>
    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        this.disposeTokenSource.Cancel();

        try
        {
            // Synchronous wait: see remarks on this method. WsConnection.Dispose aborts the socket
            // before disposing the receiver, and the receive path uses ConfigureAwait(false).
            this.receiveTask?.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            // Swallow any other fault so Dispose() does not throw, per IDisposable contract.
            // This can happen if, for example, the frame processor throws while handling a frame.
            OpAmpClientEventSource.Log.TransportCloseException(ex);
        }
        finally
        {
            this.linkedReceiveTokenSource?.Dispose();
            this.disposeTokenSource.Dispose();
        }
    }

    private static void StopReading(out bool continueRead, out bool isClosed)
    {
        continueRead = false;
        isClosed = true;
    }

    private static void ReturnRentalBuffers(List<byte[]>? rentalBuffers)
    {
        if (rentalBuffers == null)
        {
            return;
        }

        // Skip index 0 because that is always the non-pooled receiveBuffer field.
        for (var i = 1; i < rentalBuffers.Count; i++)
        {
            ArrayPool<byte>.Shared.Return(rentalBuffers[i]);
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested && this.ws.State == WebSocketState.Open)
        {
            await this.ReceiveAsync(token).ConfigureAwait(false);
        }
    }

    private async Task ReceiveAsync(CancellationToken token)
    {
        var totalCount = 0;
        var workingCount = 0;
        WebSocketReceiveResult? result = null;
        var workingBuffer = this.receiveBuffer;

        List<byte[]>? rentalBuffers = null;

        bool continueRead;
        bool isClosed;

        do
        {
            // out of space, need to rent more
            if (workingBuffer.Length - workingCount == 0)
            {
                rentalBuffers ??= [this.receiveBuffer];

                workingBuffer = ArrayPool<byte>.Shared.Rent(RentalBufferSize);
                workingCount = 0;
                rentalBuffers.Add(workingBuffer);
            }

            if (this.ws.State != WebSocketState.Open)
            {
                // Connection is closed, nothing more to read.
                isClosed = true;
                break;
            }

            var segment1 = new ArraySegment<byte>(workingBuffer, workingCount, workingBuffer.Length - workingCount);

            try
            {
                result = await this.ws
                    .ReceiveAsync(segment1, token)
                    .ConfigureAwait(false);

                continueRead = !result.EndOfMessage;
                isClosed = result.CloseStatus != null || result.MessageType == WebSocketMessageType.Close;
                workingCount += result.Count;
                totalCount += result.Count;
            }
            catch (OperationCanceledException)
            {
                StopReading(out continueRead, out isClosed);
            }
            catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException)
            {
                StopReading(out continueRead, out isClosed);
            }

            if (result?.MessageType == WebSocketMessageType.Close && this.ws.State == WebSocketState.CloseReceived)
            {
                await this.AcknowledgeServerCloseAsync().ConfigureAwait(false);
                isClosed = true;
                break;
            }

            // Reject only after a receive pushes past the limit (see TransportConstants.MaxMessageSize remarks).
            if (totalCount > TransportConstants.MaxMessageSize)
            {
                OpAmpClientEventSource.Log.OversizedWebSocketMessageReceived(totalCount, TransportConstants.MaxMessageSize);

                await this.DisconnectOnOversizedMessageAsync().ConfigureAwait(false);

                isClosed = true;
                break;
            }
        }
        while (continueRead && !token.IsCancellationRequested);

        try
        {
            if (!isClosed)
            {
                var sequence =
                    rentalBuffers?.Count > 1
                        ? rentalBuffers.CreateSequenceFromBuffers(workingCount)
                        : new ReadOnlySequence<byte>(this.receiveBuffer, 0, totalCount);

                this.processor.OnServerFrame(sequence, totalCount, verifyHeader: true);
            }
        }
        catch (Exception ex)
        {
            // Frame deserialization or listener dispatch failed. Log and continue the
            // receive loop so a single bad frame does not kill the long-lived connection.
            OpAmpClientEventSource.Log.FrameProcessingException(ex);
        }
        finally
        {
            ReturnRentalBuffers(rentalBuffers);
        }
    }

    private Task AcknowledgeServerCloseAsync()
        => this.RunWithSendLockTimeoutAsync(
            async timeoutToken =>
            {
                if (this.ws.State == WebSocketState.CloseReceived)
                {
                    await this.ws
                        .CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Acknowledge close", timeoutToken)
                        .ConfigureAwait(false);
                }
            },
            abortOnFailure: false);

    private Task DisconnectOnOversizedMessageAsync()
    {
        // Before closing the connection over an oversized message, send AgentDisconnect within a
        // short timeout, send the MessageTooBig close frame, and drain the peer close reply so the
        // connection can close cleanly before the supervisor disposes the socket and reconnects.
        return this.RunWithSendLockTimeoutAsync(
            async timeoutToken =>
            {
                if (this.ws.State == WebSocketState.Open)
                {
                    if (this.createDisconnectFrame is not null)
                    {
                        var disconnectMessage = this.createDisconnectFrame();
                        var messageSize = disconnectMessage.CalculateSize();
                        var disconnectBuffer = new byte[16 + messageSize];
                        var headerSize = OpAmpWsHeaderHelper.WriteHeader(new ArraySegment<byte>(disconnectBuffer));
                        disconnectMessage.WriteTo(new ArraySegment<byte>(disconnectBuffer, headerSize, messageSize));

                        await this.ws
                            .SendAsync(
                                new ArraySegment<byte>(disconnectBuffer, 0, headerSize + messageSize),
                                WebSocketMessageType.Binary,
                                endOfMessage: true,
                                timeoutToken)
                            .ConfigureAwait(false);
                    }

                    await this.ws
                        .CloseOutputAsync(WebSocketCloseStatus.MessageTooBig, "Message too large", timeoutToken)
                        .ConfigureAwait(false);
                }

                while (this.ws.State == WebSocketState.CloseSent)
                {
                    var drainResult = await this.ws
                        .ReceiveAsync(new ArraySegment<byte>(this.receiveBuffer), timeoutToken)
                        .ConfigureAwait(false);
                    if (drainResult.MessageType == WebSocketMessageType.Close)
                    {
                        break;
                    }
                }
            },
            abortOnFailure: true);
    }

    private async Task RunWithSendLockTimeoutAsync(Func<CancellationToken, Task> action, bool abortOnFailure)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(this.disposeTokenSource.Token);
        timeoutCts.CancelAfter(this.oversizedDisconnectTimeout);

        try
        {
            await this.sendLock.WaitAsync(timeoutCts.Token).ConfigureAwait(false);

            try
            {
                await action(timeoutCts.Token).ConfigureAwait(false);
            }
            finally
            {
                this.sendLock.Release();
            }
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or OperationCanceledException)
        {
            if (ex is WebSocketException)
            {
                OpAmpClientEventSource.Log.TransportCloseException(ex);
            }

            if (abortOnFailure)
            {
                try
                {
                    this.ws.Abort();
                }
                catch
                {
                }
            }
        }
    }
}

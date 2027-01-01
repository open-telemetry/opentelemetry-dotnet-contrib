// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Net.WebSockets;
using Google.Protobuf;
using OpenTelemetry.Internal;
using SystemNetWebSocket = System.Net.WebSockets.WebSocket;

namespace OpenTelemetry.OpAmp.Client.Internal.Transport.WebSocket;

/// <summary>
/// Owns a single-use WebSocket instance, its send lock, receiver, and transmitter.
/// </summary>
internal sealed class WsConnection : IDisposable
{
    private readonly SystemNetWebSocket webSocket;

    // SemaphoreSlim allocates no unmanaged kernel handle unless AvailableWaitHandle is accessed.
    // Leaving it undisposed avoids ObjectDisposedException races with in-flight sends during teardown.
#pragma warning disable CA2213
    private readonly SemaphoreSlim sendLock = new(1, 1);
#pragma warning restore CA2213
    private readonly WsReceiver receiver;
    private readonly WsTransmitter transmitter;

    private int disposed;

    public WsConnection(
        SystemNetWebSocket webSocket,
        FrameProcessor processor,
        Func<IMessage>? createDisconnectFrame,
        TimeSpan oversizedDisconnectTimeout)
    {
        Guard.ThrowIfNull(webSocket, nameof(webSocket));
        Guard.ThrowIfNull(processor, nameof(processor));

        this.webSocket = webSocket;
        this.receiver = new WsReceiver(
            this.webSocket,
            processor,
            this.sendLock,
            createDisconnectFrame,
            oversizedDisconnectTimeout);
        this.transmitter = new WsTransmitter(this.webSocket, this.sendLock);
    }

    public bool IsOpen => Volatile.Read(ref this.disposed) == 0 && this.webSocket.State == WebSocketState.Open;

    public Task Completion => this.receiver.Completion;

#if NET
    public Task ConnectAsync(Uri uri, HttpMessageInvoker? connectInvoker, CancellationToken token)
    {
        var clientWebSocket = (ClientWebSocket)this.webSocket;
        return connectInvoker is not null
            ? clientWebSocket.ConnectAsync(uri, connectInvoker, token)
            : clientWebSocket.ConnectAsync(uri, token);
    }
#else
    public Task ConnectAsync(Uri uri, CancellationToken token)
        => ((ClientWebSocket)this.webSocket).ConnectAsync(uri, token);
#endif

    public void StartReceiver() => this.receiver.Start(CancellationToken.None);

    public Task SendAsync(IMessage message, Action? beforeSerialize, CancellationToken token)
    {
        if (Volatile.Read(ref this.disposed) != 0)
        {
            throw WsConnectionUnavailable.CreateException("The WebSocket connection has been closed.");
        }

        return this.transmitter.SendAsync(message, beforeSerialize, token);
    }

    public async Task CloseOutputGracefullyAsync(CancellationToken token)
    {
        if (Volatile.Read(ref this.disposed) != 0)
        {
            return;
        }

        await this.sendLock.WaitAsync(token).ConfigureAwait(false);

        try
        {
            if (this.webSocket.State is not (WebSocketState.Open or WebSocketState.CloseReceived))
            {
                return;
            }

            // Use CloseOutputAsync (send-only) rather than CloseAsync (send + wait for server
            // close frame). CloseAsync also calls ReceiveAsync internally, which conflicts with
            // the concurrent ReceiveAsync in WsReceiver and can hang on .NET Framework. The
            // receive loop will consume the server's close response and exit naturally.
            await this.webSocket
                .CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Client closed connection", token)
                .ConfigureAwait(false);
        }
        catch (WebSocketException ex)
        {
            OpAmpClientEventSource.Log.TransportCloseException(ex);
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            this.sendLock.Release();
        }
    }

    public void Abort()
    {
        try
        {
            this.webSocket.Abort();
        }
        catch
        {
            // Best effort: Abort may throw if the socket is already in a terminal state.
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref this.disposed, 1) != 0)
        {
            return;
        }

        this.Abort();

        try
        {
            this.receiver.Dispose();
        }
        finally
        {
            this.webSocket.Dispose();
        }
    }
}

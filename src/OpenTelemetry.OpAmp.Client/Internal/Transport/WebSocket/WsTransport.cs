// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Net.WebSockets;
using Google.Protobuf;
using OpAmp.Proto.V1;
using OpenTelemetry.Internal;
using OpenTelemetry.OpAmp.Client.Internal.Utils;
using OpenTelemetry.OpAmp.Client.Settings;

namespace OpenTelemetry.OpAmp.Client.Internal.Transport.WebSocket;

/// <summary>
/// Represents an <see cref="IOpAmpTransport"/> implementation that exchanges OpAMP frames over a WebSocket connection
/// and automatically restores the connection with exponential backoff and jitter on unexpected drops.
/// </summary>
internal sealed class WsTransport : IOpAmpTransport, IDisposable
{
    internal const double InitialReconnectDelayMs = 1_000.0;
    internal const double MaxReconnectDelayMs = 30_000.0;

    private const int NotStarted = 0;
    private const int Running = 1;
    private const int PermanentlyFailed = 2;

#if !NET
    private static readonly Random JitterRandom = new();
#endif

    private readonly OpAmpClientSettings settings;
    private readonly FrameProcessor processor;
    private readonly Uri uri;
    private readonly Func<int, TimeSpan> reconnectDelayProvider;
    private readonly TimeSpan oversizedDisconnectTimeout;
    private readonly CancellationTokenSource reconnectCts = new();
#if NET
    private readonly HttpMessageInvoker? connectInvoker;
#endif

    // Ownership transfers to WsConnection in StartAsync; disposed in Dispose if StartAsync never ran.
#pragma warning disable CA2213
    private ClientWebSocket? initialWebSocket;
#pragma warning restore CA2213
    private WsConnection? activeConnection;
    private WsConnection? connectingConnection;
    private Task? supervisorTask;

    private Action<bool>? onConnected;
    private Action? onDisconnected;
    private Func<IMessage> createDisconnectFrame;

    private int startState;
    private int disposed;
    private int reconnectAttempt;

    /// <summary>
    /// Initializes a new instance of the <see cref="WsTransport"/> class.
    /// </summary>
    /// <param name="settings">The client settings containing the target endpoint and WebSocket factory.</param>
    /// <param name="processor">The frame processor used to handle server frames received on the connection.</param>
    /// <param name="reconnectDelayProvider">Optional backoff provider for testing.</param>
    /// <param name="oversizedDisconnectTimeout">Optional oversized-message disconnect timeout for testing.</param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="settings"/> or <paramref name="processor"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when <see cref="OpAmpClientSettings.ClientWebSocketFactory"/> returns <see langword="null"/>.
    /// </exception>
    public WsTransport(
        OpAmpClientSettings settings,
        FrameProcessor processor,
        Func<int, TimeSpan>? reconnectDelayProvider = null,
        TimeSpan? oversizedDisconnectTimeout = null)
    {
        Guard.ThrowIfNull(settings, nameof(settings));
        Guard.ThrowIfNull(processor, nameof(processor));

        this.initialWebSocket = CreateClientWebSocket(settings);

#if NET
        // Only the default client is restricted: a custom invoker is incompatible with options
        // set on a custom ClientWebSocket (e.g. proxy, certificates), so custom factories own
        // their redirect behavior.
        if (!settings.AllowRedirects && settings.UsesDefaultClientWebSocketFactory)
        {
#pragma warning disable CA2000 // The handler is owned and disposed by the invoker (disposeHandler: true).
            this.connectInvoker = new HttpMessageInvoker(
                new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false },
                disposeHandler: true);
#pragma warning restore CA2000
        }
#endif

        this.settings = settings;
        this.processor = processor;
        this.uri = settings.ServerUrl;
        this.reconnectDelayProvider = reconnectDelayProvider ?? CalculateDefaultBackoffDelay;
        this.oversizedDisconnectTimeout = oversizedDisconnectTimeout ?? WsReceiver.DefaultOversizedDisconnectTimeout;
        this.createDisconnectFrame = this.CreateStandaloneDisconnectFrame;

        this.processor.ValidServerFrameReceived += this.OnValidServerFrameReceived;
    }

    public bool IsConnected => Volatile.Read(ref this.activeConnection) is { IsOpen: true };

    /// <summary>
    /// Connects the initial WebSocket and starts receiving server frames and supervising reconnections.
    /// </summary>
    /// <param name="token">A cancellation token scoped to the initial connect handshake only.</param>
    /// <returns>
    /// A task that completes when the initial connection is established and the receive loop has started.
    /// </returns>
    /// <exception cref="ObjectDisposedException">Thrown when the transport has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the transport has already been started or has permanently failed after a previous start attempt.
    /// </exception>
    public async Task StartAsync(CancellationToken token = default)
    {
        this.ThrowIfDisposed();

        var priorState = Interlocked.CompareExchange(ref this.startState, Running, NotStarted);
        if (priorState != NotStarted)
        {
            throw new InvalidOperationException(priorState == PermanentlyFailed
                ? "The WebSocket transport permanently failed during a previous start attempt and cannot be reused. " +
                  "Create a new WsTransport instance to reconnect."
                : "The WebSocket transport has already been started.");
        }

        var webSocket = Interlocked.Exchange(ref this.initialWebSocket, null);
        this.ThrowIfDisposed();

        // Ownership transfers to activeConnection and the supervisor loop on success; disposed in catch on failure.
#pragma warning disable CA2000
        var connection = this.CreateConnection(webSocket!);
#pragma warning restore CA2000

        try
        {
            await this.ConnectAsync(connection, token).ConfigureAwait(false);
            this.ThrowIfDisposed();

            Volatile.Write(ref this.activeConnection, connection);
            connection.StartReceiver();
            this.onConnected?.Invoke(false);

            var reconnectToken = this.reconnectCts.Token;
            this.supervisorTask = Task.Run(
                () => this.SuperviseAsync(reconnectToken),
                CancellationToken.None);
        }
        catch
        {
            Interlocked.CompareExchange(ref this.activeConnection, null, connection);
            connection.Dispose();
            Interlocked.Exchange(ref this.startState, PermanentlyFailed);
            throw;
        }
    }

    /// <summary>
    /// Suppresses future reconnect attempts and initiates a graceful shutdown of the active WebSocket connection.
    /// </summary>
    /// <param name="token">A cancellation token for the close operation.</param>
    /// <returns>A task that completes when the close frame has been sent or when no close was required.</returns>
    /// <exception cref="ObjectDisposedException">Thrown when the transport has been disposed.</exception>
    public async Task StopAsync(CancellationToken token = default)
    {
        this.ThrowIfDisposed();

        this.SuppressReconnects();

        var connection = Volatile.Read(ref this.activeConnection);
        if (connection is not null)
        {
            await connection.CloseOutputGracefullyAsync(token).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Sends an OpAMP message over the currently active WebSocket connection.
    /// </summary>
    /// <typeparam name="T">The protobuf message type to send.</typeparam>
    /// <param name="message">The message to serialize and transmit.</param>
    /// <param name="token">A cancellation token for the send operation.</param>
    /// <param name="beforeSerialize">
    /// Called with the message once the socket is free, right before it is serialized.
    /// </param>
    /// <returns>A task that completes when the message has been serialized and written to the socket.</returns>
    /// <exception cref="ObjectDisposedException">Thrown when the transport has been disposed.</exception>
    public Task SendAsync<T>(T message, CancellationToken token = default, Action<T>? beforeSerialize = null)
        where T : IMessage<T>
    {
        this.ThrowIfDisposed();

        var connection = Volatile.Read(ref this.activeConnection)
            ?? throw WsConnectionUnavailable.CreateException("No active WebSocket connection.");

        return connection.SendAsync(message, beforeSerialize is null ? null : () => beforeSerialize(message), token);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref this.disposed, 1) != 0)
        {
            return;
        }

        this.processor.ValidServerFrameReceived -= this.OnValidServerFrameReceived;
        this.SuppressReconnects();

        Interlocked.Exchange(ref this.initialWebSocket, null)?.Dispose();

        var active = Interlocked.Exchange(ref this.activeConnection, null);
        active?.Dispose();

        try
        {
            this.supervisorTask?.GetAwaiter().GetResult();
        }
        finally
        {
#if NET
            this.connectInvoker?.Dispose();
#endif
            this.reconnectCts.Dispose();
        }
    }

    internal static TimeSpan CalculateDefaultBackoffDelay(int attempt)
    {
        if (attempt <= 0)
        {
            return TimeSpan.Zero;
        }

        var exponent = Math.Min(attempt - 1, 16);
        var baseMs = Math.Min(MaxReconnectDelayMs, InitialReconnectDelayMs * Math.Pow(2.0, exponent));

        double jitterSample;
#pragma warning disable CA5394 // Do not use insecure randomness - used only for non-security reconnect backoff jitter.
#if NET
        jitterSample = Random.Shared.NextDouble();
#else
        lock (JitterRandom)
        {
            jitterSample = JitterRandom.NextDouble();
        }
#endif
#pragma warning restore CA5394

        // Apply +-20% uniform jitter and clamp to MaxReconnectDelayMs.
        var jitteredMs = Math.Min(MaxReconnectDelayMs, baseMs * (0.8 + (0.4 * jitterSample)));
        return TimeSpan.FromMilliseconds(jitteredMs);
    }

    internal void ConfigurePipeCallbacks(
        Action<bool> onConnected,
        Action onDisconnected,
        Func<IMessage> createDisconnectFrame)
    {
        this.onConnected = onConnected;
        this.onDisconnected = onDisconnected;
        this.createDisconnectFrame = createDisconnectFrame;
    }

    internal void SuppressReconnects()
    {
        try
        {
            this.reconnectCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        Volatile.Read(ref this.connectingConnection)?.Abort();
    }

    private static ClientWebSocket CreateClientWebSocket(OpAmpClientSettings settings)
    {
        return settings.ClientWebSocketFactory()
            ?? throw new InvalidOperationException(
                "ClientWebSocketFactory returned null. " +
                "The factory must return a new, unconnected ClientWebSocket instance.");
    }

    private WsConnection CreateConnection(ClientWebSocket webSocket)
        => new(
            webSocket,
            this.processor,
            () => this.createDisconnectFrame(),
            this.oversizedDisconnectTimeout);

    private async Task ConnectAsync(WsConnection connection, CancellationToken token)
    {
        Volatile.Write(ref this.connectingConnection, connection);
        try
        {
#if NET
            await connection.ConnectAsync(this.uri, this.connectInvoker, token).ConfigureAwait(false);
#else
            await connection.ConnectAsync(this.uri, token).ConfigureAwait(false);
#endif
        }
        finally
        {
            Interlocked.CompareExchange(ref this.connectingConnection, null, connection);
        }
    }

    private void OnValidServerFrameReceived()
        => Interlocked.Exchange(ref this.reconnectAttempt, 0);

    private AgentToServer CreateStandaloneDisconnectFrame()
    {
        return new AgentToServer
        {
            InstanceUid = ByteString.CopyFrom(this.settings.InstanceUid.ToBigEndianByteArray()),
            Capabilities = (ulong)AgentCapabilities.ReportsStatus,
            AgentDisconnect = new AgentDisconnect(),
        };
    }

    private async Task SuperviseAsync(CancellationToken reconnectToken)
    {
        var current = Volatile.Read(ref this.activeConnection);
        if (current is null)
        {
            return;
        }

        while (true)
        {
            await current.Completion.ConfigureAwait(false);

            Interlocked.CompareExchange(ref this.activeConnection, null, current);
            this.onDisconnected?.Invoke();
            current.Dispose();

            var reconnected = await this.ReconnectAsync(reconnectToken).ConfigureAwait(false);
            if (reconnected is null)
            {
                return;
            }

            current = reconnected;
        }
    }

    private async Task<WsConnection?> ReconnectAsync(CancellationToken reconnectToken)
    {
        while (!reconnectToken.IsCancellationRequested)
        {
            // Reconnect at once on the first drop after a healthy session (attempt == 0), then back off.
            // reconnectAttempt is only reset to 0 once the server sends a valid frame on the new connection.
            var attempt = Interlocked.Increment(ref this.reconnectAttempt) - 1;
            WsConnection? candidate = null;
            try
            {
                if (attempt > 0)
                {
                    var delay = this.reconnectDelayProvider(attempt);
                    if (delay > TimeSpan.Zero)
                    {
                        await Task.Delay(delay, reconnectToken).ConfigureAwait(false);
                    }
                }

                candidate = this.CreateConnection(CreateClientWebSocket(this.settings));
                await this.ConnectAsync(candidate, reconnectToken).ConfigureAwait(false);
                reconnectToken.ThrowIfCancellationRequested();

                Volatile.Write(ref this.activeConnection, candidate);
                candidate.StartReceiver();
                OpAmpClientEventSource.Log.WebSocketReconnected();
                this.onConnected?.Invoke(true);

                var connected = candidate;
                candidate = null;
                return connected;
            }
            catch (Exception ex)
            {
                if (reconnectToken.IsCancellationRequested)
                {
                    return null;
                }

                OpAmpClientEventSource.Log.WebSocketReconnectAttemptException(attempt + 1, ex);
            }
            finally
            {
                candidate?.Dispose();
            }
        }

        return null;
    }

    private void ThrowIfDisposed()
    {
#if NET
        ObjectDisposedException.ThrowIf(Volatile.Read(ref this.disposed) != 0, this);
#else
        if (Volatile.Read(ref this.disposed) != 0)
        {
            throw new ObjectDisposedException(nameof(WsTransport));
        }
#endif
    }
}

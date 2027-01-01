// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Net.WebSockets;
using System.Text;
using Google.Protobuf;
using OpAmp.Proto.V1;
using OpenTelemetry.OpAmp.Client.Internal;
using OpenTelemetry.OpAmp.Client.Internal.Transport;
using OpenTelemetry.OpAmp.Client.Internal.Transport.WebSocket;
using OpenTelemetry.OpAmp.Client.Listeners;
using OpenTelemetry.OpAmp.Client.Messages;
using OpenTelemetry.OpAmp.Client.Settings;
using OpenTelemetry.OpAmp.Client.Tests.Mocks;
using OpenTelemetry.OpAmp.Client.Tests.Tools;
using OpenTelemetry.Tests;

namespace OpenTelemetry.OpAmp.Client.Tests;

public class WsTransportTest
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WsTransport_SendReceiveCommunication(bool useSmallPackets)
    {
        // Arrange
        using var opAmpServer = new OpAmpFakeWebSocketServer(useSmallPackets);
        var opAmpEndpoint = opAmpServer.Endpoint;

        using var mockListener = new MockListener();
        var frameProcessor = new FrameProcessor();
        frameProcessor.Subscribe(mockListener);

        using var cts = new CancellationTokenSource();
        var settings = new OpAmpClientSettings
        {
            ConnectionType = ConnectionType.WebSocket,
            ServerUrl = opAmpEndpoint,
        };
        using var wsTransport = new WsTransport(settings, frameProcessor);
        await wsTransport.StartAsync(cts.Token);

        var mockFrame = FrameGenerator.GenerateMockAgentFrame(useSmallPackets);

        // Act
        await wsTransport.SendAsync(mockFrame.Frame, cts.Token);

        mockListener.WaitForMessages(TimeSpan.FromSeconds(30));

        await wsTransport.StopAsync(cts.Token);

        cts.Cancel();

        // Assert
        var serverReceivedFrames = opAmpServer.GetFrames();
        var clientReceivedFrames = mockListener.Messages;
        var receivedTextData =
#if NET
            Encoding.UTF8.GetString(clientReceivedFrames.First().Data);
#else
            Encoding.UTF8.GetString([.. clientReceivedFrames.First().Data]);
#endif

        var frames = Assert.Single(serverReceivedFrames);
        Assert.Equal(mockFrame.Uid, frames.InstanceUid);

        Assert.Single(clientReceivedFrames);
        Assert.StartsWith("This is a mock server frame for testing purposes.", receivedTextData);
    }

    [Fact]
    public async Task WsTransport_CallsBeforeSerializeBeforeSendingTheMessage()
    {
        using var opAmpServer = new OpAmpFakeWebSocketServer(useSmallPackets: true);

        using var mockListener = new MockListener();
        var frameProcessor = new FrameProcessor();
        frameProcessor.Subscribe(mockListener);

        var settings = new OpAmpClientSettings
        {
            ConnectionType = ConnectionType.WebSocket,
            ServerUrl = opAmpServer.Endpoint,
        };
        using var wsTransport = new WsTransport(settings, frameProcessor);
        await wsTransport.StartAsync(CancellationToken.None);

        var instanceUid = ByteString.CopyFrom([.. Enumerable.Range(1, 16).Select(i => (byte)i)]);
        var mockFrame = FrameGenerator.GenerateMockAgentFrame();

        await wsTransport.SendAsync(mockFrame.Frame, CancellationToken.None, message => message.InstanceUid = instanceUid);

        mockListener.WaitForMessages(TimeSpan.FromSeconds(30));
        await wsTransport.StopAsync(CancellationToken.None);

        var frame = Assert.Single(opAmpServer.GetFrames());
        Assert.Equal(instanceUid, frame.InstanceUid);
    }

    [Fact]
    public async Task WsTransport_UsesConfiguredClientWebSocketFactory()
    {
        using var opAmpServer = new OpAmpFakeWebSocketServer(useSmallPackets: false);

        var settings = new OpAmpClientSettings
        {
            ConnectionType = ConnectionType.WebSocket,
            ServerUrl = opAmpServer.Endpoint,
            ClientWebSocketFactory = () =>
            {
                var clientWebSocket = new ClientWebSocket();
                clientWebSocket.Options.SetRequestHeader("X-Test-Header", "ConfiguredByFactory");
                return clientWebSocket;
            },
        };

        var frameProcessor = new FrameProcessor();

        using var wsTransport = new WsTransport(settings, frameProcessor);
        await wsTransport.StartAsync(CancellationToken.None);
        await wsTransport.StopAsync(CancellationToken.None);

        Assert.True(opAmpServer.TryGetRequestHeaders(TimeSpan.FromSeconds(5), out var requestHeaders));
        Assert.Equal("ConfiguredByFactory", requestHeaders?["X-Test-Header"]);
    }

    [Fact]
    public async Task WsTransport_RejectsOversizedFragmentedResponseBeforeEndOfMessage()
    {
        using var thresholdReached = new ManualResetEventSlim();
        var oversizedFrame = FrameGenerator.GenerateMockServerFrameOfTotalSize(TransportConstants.MaxMessageSize + 1, addHeader: true);

        using var opAmpServer = new OpAmpFakeWebSocketServer(
            async (frame, socket, token) =>
            {
                var boundarySegment = new ArraySegment<byte>(oversizedFrame.Frame.Array!, oversizedFrame.Frame.Offset, TransportConstants.MaxMessageSize);
                var overflowSegment = new ArraySegment<byte>(oversizedFrame.Frame.Array!, oversizedFrame.Frame.Offset + TransportConstants.MaxMessageSize, 1);

                await socket.SendAsync(boundarySegment, WebSocketMessageType.Binary, false, token).ConfigureAwait(false);
                await socket.SendAsync(overflowSegment, WebSocketMessageType.Binary, false, token).ConfigureAwait(false);
                thresholdReached.Set();
            });

        var frameProcessor = new FrameProcessor();
        using var wsTransport = CreateTransport(opAmpServer.Endpoint, frameProcessor);

        await wsTransport.StartAsync(CancellationToken.None);
        await wsTransport.SendAsync(FrameGenerator.GenerateMockAgentFrame().Frame, CancellationToken.None);

        var timeout = TimeSpan.FromSeconds(5);

        Assert.True(thresholdReached.Wait(timeout, TestContext.Current.CancellationToken), "The server did not send enough bytes to exceed the transport limit.");
        Assert.True(opAmpServer.TryGetClientCloseStatus(timeout, out var closeStatus));
        Assert.Equal(WebSocketCloseStatus.MessageTooBig, closeStatus);
    }

    [Fact]
    public async Task WsTransport_AcceptsLargeFragmentedMessageAcrossRentalBuffers()
    {
        var largeFrame = FrameGenerator.GenerateMockServerFrame(useSmallPackets: false, addHeader: true);

        using var opAmpServer = new OpAmpFakeWebSocketServer(
            (frame, socket, token) => SendMessageInChunksAsync(socket, largeFrame.Frame, WebSocketMessageType.Binary, chunkSize: 1024, token));

        using var mockListener = new MockListener();
        var frameProcessor = new FrameProcessor();
        frameProcessor.Subscribe(mockListener);

        using var wsTransport = CreateTransport(opAmpServer.Endpoint, frameProcessor);
        await wsTransport.StartAsync(TestContext.Current.CancellationToken);
        await wsTransport.SendAsync(FrameGenerator.GenerateMockAgentFrame().Frame, TestContext.Current.CancellationToken);

        Assert.True(mockListener.TryWaitForMessage(TimeSpan.FromSeconds(5)), "The client did not receive the large fragmented response.");

#if NET
        var receivedTextData = Encoding.UTF8.GetString(mockListener.Messages.Single().Data);
#else
        var receivedTextData = Encoding.UTF8.GetString([.. mockListener.Messages.Single().Data]);
#endif

        Assert.Equal(largeFrame.ExpectedContent, receivedTextData);

        await wsTransport.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task WsTransport_DropsInvalidBinaryFrameWithoutDispatchingMessage()
    {
        using var eventListener = new InMemoryEventListener(OpAmpClientEventSource.Log, EventLevel.Verbose);
        var invalidFrame = new ArraySegment<byte>([0x01]);

        using var opAmpServer = new OpAmpFakeWebSocketServer(
            (frame, socket, token) => socket.SendAsync(invalidFrame, WebSocketMessageType.Binary, true, token));

        using var mockListener = new MockListener();
        var frameProcessor = new FrameProcessor();
        frameProcessor.Subscribe(mockListener);

        using var wsTransport = CreateTransport(opAmpServer.Endpoint, frameProcessor);
        await wsTransport.StartAsync(CancellationToken.None);
        await wsTransport.SendAsync(FrameGenerator.GenerateMockAgentFrame().Frame, CancellationToken.None);

        Assert.False(mockListener.TryWaitForMessage(TimeSpan.FromMilliseconds(500)));
        Assert.Empty(mockListener.Messages);

        await eventListener.WaitForEventAsync(
            e => e.EventName == nameof(OpAmpClientEventSource.InvalidWsFrame)
                && e.Payload![0] is string errorMessage
                && string.Equals(errorMessage, "Invalid OpAmp WebSocket header: 1.", StringComparison.Ordinal),
            $"{nameof(OpAmpClientEventSource.InvalidWsFrame)} for header 1",
            TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task WsTransport_ContinuesAfterInvalidBinaryFrame()
    {
        using var eventListener = new InMemoryEventListener(OpAmpClientEventSource.Log, EventLevel.Verbose);
        var invalidFrame = new ArraySegment<byte>([0x02]);
        var validFrame = FrameGenerator.GenerateMockServerFrame(addHeader: true);

        using var opAmpServer = new OpAmpFakeWebSocketServer(
            async (frame, socket, token) =>
            {
                await socket.SendAsync(invalidFrame, WebSocketMessageType.Binary, true, token).ConfigureAwait(false);
                await socket.SendAsync(validFrame.Frame, WebSocketMessageType.Binary, true, token).ConfigureAwait(false);
            });

        using var mockListener = new MockListener();
        var frameProcessor = new FrameProcessor();
        frameProcessor.Subscribe(mockListener);

        using var wsTransport = CreateTransport(opAmpServer.Endpoint, frameProcessor);
        await wsTransport.StartAsync(CancellationToken.None);
        await wsTransport.SendAsync(FrameGenerator.GenerateMockAgentFrame().Frame, CancellationToken.None);

        var timeout = TimeSpan.FromSeconds(5);

        Assert.True(mockListener.TryWaitForMessage(timeout), "The client did not receive the valid response after the invalid frame.");

        await eventListener.WaitForEventAsync(
            e => e.EventName == nameof(OpAmpClientEventSource.InvalidWsFrame)
                && e.Payload![0] is string errorMessage
                && string.Equals(errorMessage, "Invalid OpAmp WebSocket header: 2.", StringComparison.Ordinal),
            $"{nameof(OpAmpClientEventSource.InvalidWsFrame)} for header 2",
            timeout);

#if NET
        var receivedTextData = Encoding.UTF8.GetString(mockListener.Messages.Single().Data);
#else
        var receivedTextData = Encoding.UTF8.GetString([.. mockListener.Messages.Single().Data]);
#endif

        Assert.Equal(validFrame.ExpectedContent, receivedTextData);

        await wsTransport.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task WsTransport_AcceptsResponseAtExactMaxSize()
    {
        var exactFrame = FrameGenerator.GenerateMockServerFrameOfTotalSize(TransportConstants.MaxMessageSize, addHeader: true);

        using var opAmpServer = new OpAmpFakeWebSocketServer(
            (frame, socket, token) => socket.SendAsync(exactFrame.Frame, WebSocketMessageType.Binary, true, token));

        using var mockListener = new MockListener();
        var frameProcessor = new FrameProcessor();
        frameProcessor.Subscribe(mockListener);

        using var wsTransport = CreateTransport(opAmpServer.Endpoint, frameProcessor);
        await wsTransport.StartAsync(CancellationToken.None);
        await wsTransport.SendAsync(FrameGenerator.GenerateMockAgentFrame().Frame, CancellationToken.None);

        Assert.True(mockListener.TryWaitForMessage(TimeSpan.FromSeconds(5)), "The client did not receive the exact-boundary response.");
        Assert.Single(mockListener.Messages);

        await wsTransport.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task WsTransport_DropsOversizedResponseWithoutDispatchingFrame()
    {
        var oversizedFrame = FrameGenerator.GenerateMockServerFrameOfTotalSize(TransportConstants.MaxMessageSize + 1, addHeader: true);

        using var opAmpServer = new OpAmpFakeWebSocketServer(
            (frame, socket, token) => socket.SendAsync(oversizedFrame.Frame, WebSocketMessageType.Binary, true, token));

        using var mockListener = new MockListener();
        var frameProcessor = new FrameProcessor();
        frameProcessor.Subscribe(mockListener);

        using var wsTransport = CreateTransport(opAmpServer.Endpoint, frameProcessor);
        await wsTransport.StartAsync(CancellationToken.None);

        // SendAsync can race with the receiver aborting the socket after detecting the oversized response.
        // On .NET Framework this may surface as a WebSocketException (Aborted state) or OperationCanceledException.
        var sendException = await Record.ExceptionAsync(
            () => wsTransport.SendAsync(FrameGenerator.GenerateMockAgentFrame().Frame, CancellationToken.None));
        Assert.True(
            sendException is null or WebSocketException or OperationCanceledException,
            $"Unexpected exception from SendAsync: {sendException}");

        Assert.True(opAmpServer.TryGetClientCloseStatus(TimeSpan.FromSeconds(5), out var closeStatus));
        Assert.Equal(WebSocketCloseStatus.MessageTooBig, closeStatus);
        Assert.False(mockListener.TryWaitForMessage(TimeSpan.FromMilliseconds(500)));
        Assert.Empty(mockListener.Messages);
    }

    [Fact]
    public async Task WsTransport_DropsPartialMessageWhenServerClosesBeforeEndOfMessage()
    {
        var partialFrame = FrameGenerator.GenerateMockServerFrame(addHeader: true);
        var partialLength = partialFrame.Frame.Count / 2;

        using var opAmpServer = new OpAmpFakeWebSocketServer(
            async (frame, socket, token) =>
            {
                var partialSegment = Slice(partialFrame.Frame, 0, partialLength);
                await socket.SendAsync(partialSegment, WebSocketMessageType.Binary, false, token).ConfigureAwait(false);
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closed before end of message", token).ConfigureAwait(false);
            });

        using var mockListener = new MockListener();
        var frameProcessor = new FrameProcessor();
        frameProcessor.Subscribe(mockListener);

        using var wsTransport = CreateTransport(opAmpServer.Endpoint, frameProcessor);
        await wsTransport.StartAsync(CancellationToken.None);
        await wsTransport.SendAsync(FrameGenerator.GenerateMockAgentFrame().Frame, CancellationToken.None);

        Assert.False(mockListener.TryWaitForMessage(TimeSpan.FromMilliseconds(500)));
        Assert.Empty(mockListener.Messages);
    }

    [Fact]
    public async Task WsTransport_DropsTextFrameWithoutDispatchingMessage()
    {
        using var eventListener = new InMemoryEventListener(OpAmpClientEventSource.Log, EventLevel.Verbose);
        var textFrame = new ArraySegment<byte>(Encoding.UTF8.GetBytes("not-opamp"));

        using var opAmpServer = new OpAmpFakeWebSocketServer(
            (frame, socket, token) => socket.SendAsync(textFrame, WebSocketMessageType.Text, true, token));

        using var mockListener = new MockListener();
        var frameProcessor = new FrameProcessor();
        frameProcessor.Subscribe(mockListener);

        using var wsTransport = CreateTransport(opAmpServer.Endpoint, frameProcessor);
        await wsTransport.StartAsync(CancellationToken.None);
        await wsTransport.SendAsync(FrameGenerator.GenerateMockAgentFrame().Frame, CancellationToken.None);

        Assert.False(mockListener.TryWaitForMessage(TimeSpan.FromMilliseconds(500)));
        Assert.Empty(mockListener.Messages);

        await eventListener.WaitForEventAsync(
            e => e.EventName == nameof(OpAmpClientEventSource.InvalidWsFrame)
                && e.Payload![0] is string errorMessage
                && string.Equals(errorMessage, "Invalid OpAmp WebSocket header: 110.", StringComparison.Ordinal),
            $"{nameof(OpAmpClientEventSource.InvalidWsFrame)} for header 110",
            TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task WsTransport_LogsOversizedResponseWarning()
    {
        var timeout = TimeSpan.FromSeconds(5);

        using var eventListener = new InMemoryEventListener(OpAmpClientEventSource.Log, EventLevel.Verbose);

        var oversizedFrame = FrameGenerator.GenerateMockServerFrameOfTotalSize(TransportConstants.MaxMessageSize + 1, addHeader: true);

        using var opAmpServer = new OpAmpFakeWebSocketServer(
            (frame, socket, token) => socket.SendAsync(oversizedFrame.Frame, WebSocketMessageType.Binary, true, token));

        using var wsTransport = CreateTransport(opAmpServer.Endpoint, new FrameProcessor());
        await wsTransport.StartAsync(CancellationToken.None);

        // SendAsync can race with the receiver aborting the socket after detecting the oversized response.
        // On .NET Framework this may surface as a WebSocketException (Aborted state) or OperationCanceledException.
        var sendException = await Record.ExceptionAsync(
            () => wsTransport.SendAsync(FrameGenerator.GenerateMockAgentFrame().Frame, CancellationToken.None));
        Assert.True(
            sendException is null or WebSocketException or OperationCanceledException,
            $"Unexpected exception from SendAsync: {sendException}");

        Assert.True(opAmpServer.TryGetClientCloseStatus(timeout, out var closeStatus));
        Assert.Equal(WebSocketCloseStatus.MessageTooBig, closeStatus);

        var oversizedEvent = await eventListener.WaitForEventAsync(
            e => e.EventName == nameof(OpAmpClientEventSource.OversizedWebSocketMessage)
                && e.Payload![0] is int minimumBytes
                && minimumBytes == TransportConstants.MaxMessageSize + 1
                && e.Payload[1] is int limitBytes
                && limitBytes == TransportConstants.MaxMessageSize,
            $"{nameof(OpAmpClientEventSource.OversizedWebSocketMessage)} for {TransportConstants.MaxMessageSize + 1} bytes",
            timeout);

        Assert.Equal(EventLevel.Warning, oversizedEvent.Level);
        Assert.Equal(TransportConstants.MaxMessageSize + 1, Assert.IsType<int>(oversizedEvent.Payload![0]));
        Assert.Equal(TransportConstants.MaxMessageSize, Assert.IsType<int>(oversizedEvent.Payload![1]));
    }

    [Fact]
    public async Task WsTransport_StartAsyncTwiceThrows()
    {
        using var opAmpServer = new OpAmpFakeWebSocketServer(useSmallPackets: false);
        using var wsTransport = CreateTransport(opAmpServer.Endpoint, new FrameProcessor());

        await wsTransport.StartAsync(CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(() => wsTransport.StartAsync(CancellationToken.None));

        await wsTransport.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task WsTransport_StartAsync_WhenCanceled_ThrowsAndTransitionsToPermanentlyFailed()
    {
        // Use a URI that accepts the TCP connection but never completes the WebSocket handshake
        // so that ConnectAsync is still in-flight when we cancel.
        var tcpListener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        var acceptTask = Task.CompletedTask;

        try
        {
            tcpListener.Start();
            var port = ((System.Net.IPEndPoint)tcpListener.LocalEndpoint).Port;
            var hangingUri = new Uri($"ws://127.0.0.1:{port}");

            // Accept the TCP connection to prevent an immediate connection-refused, then do nothing
            // so the WebSocket handshake never completes. Dispose the accepted client promptly
            // to avoid unobserved-task noise when the listener stops.
            acceptTask =
#if NET
                tcpListener.AcceptTcpClientAsync(TestContext.Current.CancellationToken).AsTask()
#else
                tcpListener.AcceptTcpClientAsync()
#endif
                .ContinueWith(
                t =>
                {
                    if (t.Status == TaskStatus.RanToCompletion)
                    {
                        t.Result.Dispose();
                    }
                },
                TaskContinuationOptions.ExecuteSynchronously);

            var settings = new OpAmpClientSettings
            {
                ConnectionType = ConnectionType.WebSocket,
                ServerUrl = hangingUri,
            };
            using var wsTransport = new WsTransport(settings, new FrameProcessor());

            using var cts = new CancellationTokenSource();
            var startTask = wsTransport.StartAsync(cts.Token);
            cts.Cancel();

            // .NET Framework throws WebSocketException instead of OperationCanceledException on cancellation.
            var startException = await Record.ExceptionAsync(() => startTask);
            Assert.True(
                startException is OperationCanceledException or WebSocketException,
                $"Expected OperationCanceledException or WebSocketException, but got: {startException?.GetType().Name ?? "null"}");

            // After a canceled start the transport is permanently failed; a second call must
            // throw InvalidOperationException (not OperationCanceledException).
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => wsTransport.StartAsync(CancellationToken.None));
            Assert.Contains("permanently failed", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            tcpListener.Stop();
            await acceptTask;
        }
    }

    [Fact]
    public async Task WsTransport_AfterFailedStart_SecondStartThrowsPermanentlyFailed()
    {
        // Port 1 is reserved/unreachable on all platforms - ConnectAsync fails immediately.
        var settings = new OpAmpClientSettings
        {
            ConnectionType = ConnectionType.WebSocket,
            ServerUrl = new Uri("ws://127.0.0.1:1"),
        };
        using var wsTransport = new WsTransport(settings, new FrameProcessor());

        // First call: ConnectAsync fails (connection refused or similar).
        await Assert.ThrowsAnyAsync<Exception>(() => wsTransport.StartAsync(CancellationToken.None));

        // Second call: must throw InvalidOperationException with the "permanently failed" message,
        // not the "already started" message.
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => wsTransport.StartAsync(CancellationToken.None));
        Assert.Contains("permanently failed", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WsTransport_MethodsThrowAfterDispose()
    {
        var settings = new OpAmpClientSettings
        {
            ConnectionType = ConnectionType.WebSocket,
            ServerUrl = new Uri("ws://localhost:1234"),
        };

        var wsTransport = new WsTransport(settings, new FrameProcessor());
        wsTransport.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => wsTransport.StartAsync(CancellationToken.None));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => wsTransport.StopAsync(CancellationToken.None));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => wsTransport.SendAsync(FrameGenerator.GenerateMockAgentFrame().Frame, CancellationToken.None));
    }

    [Fact]
    public async Task WsTransport_StopCompletesWhenReceiveIsPending()
    {
        var opAmpServer = new OpAmpFakeWebSocketServer(
            (frame, socket, token) => Task.CompletedTask);

        var wsTransport = CreateTransport(opAmpServer.Endpoint, new FrameProcessor());

        try
        {
            await wsTransport.StartAsync(CancellationToken.None);

            var stopTask = wsTransport.StopAsync(CancellationToken.None);
            var timeout = TimeSpan.FromSeconds(10);

#if NET
            await stopTask.WaitAsync(timeout, TestContext.Current.CancellationToken);
#else
            using var cts = new CancellationTokenSource(timeout);
            var completedTask = await Task.WhenAny(stopTask, Task.Delay(timeout, cts.Token));
            Assert.Same(stopTask, completedTask);
            await stopTask;
#endif

            Assert.True(opAmpServer.TryGetClientCloseStatus(timeout, out var closeStatus), "The server did not observe the client close frame.");
            Assert.Equal(WebSocketCloseStatus.NormalClosure, closeStatus);
        }
        finally
        {
            wsTransport.Dispose();

            try
            {
                opAmpServer.Dispose();
            }
            catch (ApplicationException)
            {
                // Ignore exceptions from the server when the client has already closed the connection
            }
        }
    }

    [Fact]
    public async Task WsTransport_DisposeCompletesWithoutStopWhenReceiveIsPending()
    {
        var opAmpServer = new OpAmpFakeWebSocketServer(
            (frame, socket, token) => Task.CompletedTask);

        // No `using` here so we can call Dispose in a separate task while the transport is still active.
        var wsTransport = CreateTransport(opAmpServer.Endpoint, new FrameProcessor());
        await wsTransport.StartAsync(CancellationToken.None);

        var disposeTask = Task.Run(wsTransport.Dispose, TestContext.Current.CancellationToken);
        var timeout = TimeSpan.FromSeconds(10);

        try
        {
#if NET
            await disposeTask.WaitAsync(timeout, TestContext.Current.CancellationToken);
#else
            using var cts = new CancellationTokenSource(timeout);
            var completedTask = await Task.WhenAny(disposeTask, Task.Delay(timeout, cts.Token));
            Assert.Same(disposeTask, completedTask);
            await disposeTask;
#endif
        }
        finally
        {
            try
            {
                opAmpServer.Dispose();
            }
            catch (ApplicationException)
            {
                // Ignore exceptions from the server when the client has already closed the connection
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WsReceiver_StartDoesNotReceiveSynchronouslyAvailableStreamOnCallingThread(bool malformed)
    {
        const int frameCount = 10;

        // OpAMP header 0, followed by either ReportFullState flags or truncated protobuf.
        byte[] payload = malformed ? [0x00, 0xff] : [0x00, 0x30, 0x01];
        using var socket = new SynchronousReceiveWebSocket(new ArraySegment<byte>(payload), frameCount);
        using var sendLock = new SemaphoreSlim(1, 1);
        var listener = new RecordingFlagsMessageListener();
        var frameProcessor = new FrameProcessor();
        frameProcessor.Subscribe(listener);
        using var receiver = new WsReceiver(socket, frameProcessor, sendLock);
        var token = TestContext.Current.CancellationToken;
        Exception? startException = null;

        // A dedicated thread cannot also execute the queued receive loop. Using a test runner
        // or thread-pool thread here could reuse that thread after Start returns.
        var startThread = new Thread(() =>
        {
            try
            {
                receiver.Start(token);
            }
            catch (Exception ex)
            {
                startException = ex;
            }
        });

        startThread.Start();
        startThread.Join();
        Assert.Null(startException);

        // Wait for every receive before disposing, including when malformed frames never reach
        // the listener. Dispose then joins the loop so the final frame finishes processing.
        socket.FramesReceived.Wait(token);
        receiver.Dispose();

        Assert.Equal(frameCount, socket.ReceiveCount);
        Assert.NotNull(socket.ReceiveThread);
        Assert.NotSame(startThread, socket.ReceiveThread);
        Assert.Equal(malformed ? 0 : frameCount, listener.MessageCount);
    }

    [Fact]
    public async Task WsTransport_DisposeCompletesWithoutStopAfterOutstandingSend()
    {
        var timeout = TimeSpan.FromSeconds(10);

        using var responseBlocked = new ManualResetEventSlim();
        using var requestSeen = new ManualResetEventSlim();

        var opAmpServer = new OpAmpFakeWebSocketServer(
            (frame, socket, token) =>
            {
                requestSeen.Set();
                responseBlocked.Wait(token);
                return Task.CompletedTask;
            });

        using var wsTransport = CreateTransport(opAmpServer.Endpoint, new FrameProcessor());
        await wsTransport.StartAsync(TestContext.Current.CancellationToken);
        await wsTransport.SendAsync(FrameGenerator.GenerateMockAgentFrame().Frame, TestContext.Current.CancellationToken);
        Assert.True(requestSeen.Wait(timeout, TestContext.Current.CancellationToken), "The server did not receive the client request.");

        var disposeTask = Task.Run(wsTransport.Dispose, TestContext.Current.CancellationToken);

        try
        {
#if NET
            await disposeTask.WaitAsync(timeout, TestContext.Current.CancellationToken);
#else
            using var cts = new CancellationTokenSource(timeout);
            var completedTask = await Task.WhenAny(disposeTask, Task.Delay(timeout, cts.Token));
            Assert.Same(disposeTask, completedTask);
            await disposeTask;
#endif
        }
        finally
        {
            responseBlocked.Set();

            try
            {
                opAmpServer.Dispose();
            }
            catch (ApplicationException)
            {
                // Ignore exceptions from the server when the client has already closed the connection
            }
        }
    }

    [Fact]
    public void WsReceiver_StartTwiceThrows()
    {
        using var ws = new ClientWebSocket();
        using var sendLock = new SemaphoreSlim(1, 1);
        var receiver = new WsReceiver(ws, new FrameProcessor(), sendLock);

        try
        {
            receiver.Start(TestContext.Current.CancellationToken);

            Assert.Throws<InvalidOperationException>(() => receiver.Start(TestContext.Current.CancellationToken));
        }
        finally
        {
            receiver.Dispose();
        }
    }

    [Fact]
    public void WsReceiver_DisposeBeforeStartIsHarmless()
    {
        using var ws = new ClientWebSocket();
        using var sendLock = new SemaphoreSlim(1, 1);
        var receiver = new WsReceiver(ws, new FrameProcessor(), sendLock);

        receiver.Dispose();
        receiver.Dispose();
    }

    [Fact]
    public void WsTransport_ThrowsWhenClientWebSocketFactoryReturnsNull()
    {
        var settings = new OpAmpClientSettings
        {
            ConnectionType = ConnectionType.WebSocket,
            ServerUrl = new Uri("ws://localhost:1234"),
            ClientWebSocketFactory = () => null!,
        };

        var frameProcessor = new FrameProcessor();

        var exception = Assert.Throws<InvalidOperationException>(() => new WsTransport(settings, frameProcessor));

        Assert.Equal("ClientWebSocketFactory returned null. The factory must return a new, unconnected ClientWebSocket instance.", exception.Message);
    }

    [Theory]
    [InlineData(false)] // Server closes gracefully with NormalClosure
    [InlineData(true)] // Server aborts connection abruptly
    public async Task OpAmpClient_WebSocket_ReconnectsOnServerCloseOrAbort_AndResumesCommunication(
        bool abortServerSocket)
    {
        var connectionCount = 0;
        using var secondConnectionEstablished = new ManualResetEventSlim();
        using var secondConnectionFrameSeen = new ManualResetEventSlim();
        var receivedFrames = new ConcurrentQueue<(int ConnectionId, AgentToServer Frame)>();

        using var server = TestWebSocketServer.RunServer(
            async (ctx, socket) =>
            {
                var connId = Interlocked.Increment(ref connectionCount);
                if (connId == 2)
                {
                    secondConnectionEstablished.Set();
                }

                var buf = new byte[8192];
                try
                {
                    while (socket.State == WebSocketState.Open)
                    {
                        var res = await socket.ReceiveAsync(new ArraySegment<byte>(buf), CancellationToken.None);
                        if (res.MessageType == WebSocketMessageType.Close)
                        {
                            await socket.CloseOutputAsync(
                                WebSocketCloseStatus.NormalClosure,
                                "bye",
                                CancellationToken.None);
                            break;
                        }

                        // Parse frame after skipping varint header (0x00 = 1 byte).
                        var frame = AgentToServer.Parser.ParseFrom(buf, 1, res.Count - 1);
                        receivedFrames.Enqueue((connId, frame));

                        // Send a valid OpAMP server response so backoff resets.
                        var reply = FrameGenerator.GenerateMockServerFrame(
                            frame.InstanceUid,
                            useSmallPackets: true,
                            addHeader: true);
                        await socket.SendAsync(reply.Frame, WebSocketMessageType.Binary, true, CancellationToken.None);

                        if (connId == 1)
                        {
                            if (abortServerSocket)
                            {
                                socket.Abort();
                                socket.Dispose();
                                ctx.Response.Abort();
                            }
                            else
                            {
                                await socket.CloseAsync(
                                    WebSocketCloseStatus.NormalClosure,
                                    "Server restarting",
                                    CancellationToken.None);
                            }

                            break;
                        }

                        if (connId >= 2 && frame.CustomMessage is not null)
                        {
                            secondConnectionFrameSeen.Set();
                        }
                    }
                }
                catch (WebSocketException)
                {
                }
                catch (OperationCanceledException)
                {
                }
                catch (ObjectDisposedException)
                {
                }
            },
            out var host,
            out var port);

        using var client = new OpAmpClient(o =>
        {
            o.ConnectionType = ConnectionType.WebSocket;
            o.ServerUrl = new Uri($"ws://{host}:{port}/v1/opamp");
            o.Heartbeat.Interval = TimeSpan.FromMinutes(10);
        });

        await client.StartAsync(TestContext.Current.CancellationToken);

        var timeout = TimeSpan.FromSeconds(10);
        Assert.True(
            secondConnectionEstablished.Wait(timeout, TestContext.Current.CancellationToken),
            $"Client did not reconnect (connections: {Volatile.Read(ref connectionCount)}).");

        // Send a frame after reconnecting and verify it arrives on connection 2.
        client.SendCustomCapabilities(["cap-after-reconnect"]);
        client.SendCustomMessage("cap-after-reconnect", "post-reconnect", Encoding.UTF8.GetBytes("hello"));
        await client.FlushAsync(TestContext.Current.CancellationToken);

        Assert.True(
            secondConnectionFrameSeen.Wait(timeout, TestContext.Current.CancellationToken),
            "Post-reconnect frame did not arrive on the new connection.");

        await client.StopAsync(TestContext.Current.CancellationToken);

        var allFrames = receivedFrames.ToArray();
        var firstConnFirstFrame = Assert.Single(allFrames, f => f.ConnectionId == 1);
        Assert.Equal(0UL, firstConnFirstFrame.Frame.SequenceNum);
        Assert.NotNull(firstConnFirstFrame.Frame.AgentDescription);
        Assert.NotNull(firstConnFirstFrame.Frame.Health);

        var secondConnFrames = allFrames.Where(f => f.ConnectionId == 2).Select(f => f.Frame).ToArray();
        Assert.NotEmpty(secondConnFrames);
        Assert.NotNull(secondConnFrames[0].AgentDescription);
        Assert.NotNull(secondConnFrames[0].Health);
        Assert.Contains(secondConnFrames, f => f.CustomMessage?.Type == "post-reconnect");
    }

    [Fact]
    public async Task WsTransport_BackoffResetsOnlyAfterValidServerFrame_AndCalculatesJitteredBackoff()
    {
        // Verify default backoff bounds (exponential + +-20% jitter, clamped to MaxReconnectDelayMs).
        Assert.Equal(TimeSpan.Zero, WsTransport.CalculateDefaultBackoffDelay(0));
        var delay1 = WsTransport.CalculateDefaultBackoffDelay(1);
        Assert.InRange(delay1.TotalMilliseconds, 800.0, 1200.0);
        var delay20 = WsTransport.CalculateDefaultBackoffDelay(20);
        Assert.InRange(delay20.TotalMilliseconds, 24_000.0, 30_000.0);

        var recordedAttempts = new ConcurrentQueue<int>();
        var connectionNumber = 0;
        using var fourthConnectionReady = new ManualResetEventSlim();

        using var server = TestWebSocketServer.RunServer(
            async (_, socket) =>
            {
                var conn = Interlocked.Increment(ref connectionNumber);
                if (conn == 1)
                {
                    // Drop initial connection without sending a frame (attempt 0 is immediate).
                    await socket.CloseOutputAsync(
                        WebSocketCloseStatus.EndpointUnavailable,
                        "drop-1",
                        CancellationToken.None);
                    return;
                }

                if (conn == 2)
                {
                    // Accept connection 2, send no server frame, and close so backoff does not reset.
                    await socket.CloseOutputAsync(
                        WebSocketCloseStatus.EndpointUnavailable,
                        "drop-2",
                        CancellationToken.None);
                    return;
                }

                if (conn == 3)
                {
                    // Send a valid OpAMP frame on connection 3 to reset reconnectAttempt to 0, then drop.
                    var validServerFrame = FrameGenerator.GenerateMockServerFrame(addHeader: true);
                    await socket.SendAsync(
                        validServerFrame.Frame,
                        WebSocketMessageType.Binary,
                        true,
                        CancellationToken.None);
                    await socket.CloseOutputAsync(
                        WebSocketCloseStatus.NormalClosure,
                        "drop-3",
                        CancellationToken.None);
                    return;
                }

                // Connection 4 reached after immediate reconnect (since connection 3 received a valid server frame).
                fourthConnectionReady.Set();
                var buf = new byte[256];
                try
                {
                    while (socket.State == WebSocketState.Open)
                    {
                        var r = await socket.ReceiveAsync(new ArraySegment<byte>(buf), CancellationToken.None);
                        if (r.MessageType == WebSocketMessageType.Close)
                        {
                            break;
                        }
                    }
                }
                catch
                {
                }
            },
            out var host,
            out var port);

        var settings = new OpAmpClientSettings
        {
            ConnectionType = ConnectionType.WebSocket,
            ServerUrl = new Uri($"ws://{host}:{port}/v1/opamp"),
        };
        var processor = new FrameProcessor();
        using var transport = new WsTransport(
            settings,
            processor,
            reconnectDelayProvider: attempt =>
            {
                recordedAttempts.Enqueue(attempt);
                return TimeSpan.FromMilliseconds(15);
            });

        await transport.StartAsync(TestContext.Current.CancellationToken);

        Assert.True(
            fourthConnectionReady.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken),
            $"Transport did not reach 4th connection (reached {Volatile.Read(ref connectionNumber)}).");
        await transport.StopAsync(TestContext.Current.CancellationToken);

        // Connection 1->2 was attempt 0 (immediate, delay provider not called).
        // Connection 2->3 had no server frame on conn 2, so delay provider was called with attempt == 1.
        // Connection 3->4 had a valid server frame on conn 3, resetting attempt to 0 (immediate).
        Assert.Equal([1], recordedAttempts.ToArray());
    }

    [Fact]
    public async Task WsTransport_OversizedServerMessage_SendsAgentDisconnectClosesAndReconnects()
    {
        var connectionCount = 0;
        using var disconnectSeenOnConn1 = new ManualResetEventSlim();
        using var closeSeenOnConn1 = new ManualResetEventSlim();
        using var reconnectedOnConn2 = new ManualResetEventSlim();
        WebSocketCloseStatus? observedCloseStatus = null;

        var oversizedFrame = FrameGenerator.GenerateMockServerFrameOfTotalSize(
            TransportConstants.MaxMessageSize + 1,
            addHeader: true);

        using var server = TestWebSocketServer.RunServer(
            async (_, socket) =>
            {
                var conn = Interlocked.Increment(ref connectionCount);
                if (conn == 1)
                {
                    await socket.SendAsync(
                        oversizedFrame.Frame,
                        WebSocketMessageType.Binary,
                        true,
                        CancellationToken.None);

                    var buf = new byte[4096];
                    while (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                    {
                        var res = await socket.ReceiveAsync(new ArraySegment<byte>(buf), CancellationToken.None);
                        if (res.MessageType == WebSocketMessageType.Binary && res.EndOfMessage)
                        {
                            var frame = AgentToServer.Parser.ParseFrom(buf, 1, res.Count - 1);
                            if (frame.AgentDisconnect is not null)
                            {
                                disconnectSeenOnConn1.Set();
                            }
                        }
                        else if (res.MessageType == WebSocketMessageType.Close)
                        {
                            observedCloseStatus = res.CloseStatus;
                            closeSeenOnConn1.Set();
                            await socket.CloseOutputAsync(
                                WebSocketCloseStatus.MessageTooBig,
                                "ack",
                                CancellationToken.None);
                            break;
                        }
                    }

                    return;
                }

                reconnectedOnConn2.Set();
                var idleBuf = new byte[256];
                try
                {
                    while (socket.State == WebSocketState.Open)
                    {
                        var r = await socket.ReceiveAsync(new ArraySegment<byte>(idleBuf), CancellationToken.None);
                        if (r.MessageType == WebSocketMessageType.Close)
                        {
                            break;
                        }
                    }
                }
                catch
                {
                }
            },
            out var host,
            out var port);

        var settings = new OpAmpClientSettings
        {
            ConnectionType = ConnectionType.WebSocket,
            ServerUrl = new Uri($"ws://{host}:{port}/v1/opamp"),
        };
        using var transport = new WsTransport(
            settings,
            new FrameProcessor(),
            reconnectDelayProvider: _ => TimeSpan.FromMilliseconds(10),
            oversizedDisconnectTimeout: TimeSpan.FromSeconds(2));

        await transport.StartAsync(TestContext.Current.CancellationToken);

        var timeout = TimeSpan.FromSeconds(10);
        Assert.True(
            disconnectSeenOnConn1.Wait(timeout, TestContext.Current.CancellationToken),
            "Server did not receive AgentDisconnect before oversized close.");
        Assert.True(
            closeSeenOnConn1.Wait(timeout, TestContext.Current.CancellationToken),
            "Server did not receive MessageTooBig close frame.");
        Assert.Equal(WebSocketCloseStatus.MessageTooBig, observedCloseStatus);
        Assert.True(
            reconnectedOnConn2.Wait(timeout, TestContext.Current.CancellationToken),
            $"Client did not reconnect after oversized close (connections: {Volatile.Read(ref connectionCount)}).");

        await transport.StopAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(false)] // StopAsync during reconnect backoff
    [InlineData(true)] // Dispose during reconnect backoff
    public async Task WsTransport_StopOrDisposeDuringReconnectBackoff_CancelsReconnectPromptly(bool disposeDirectly)
    {
        using var backoffEntered = new ManualResetEventSlim();
        var connCount = 0;

        var server = TestWebSocketServer.RunServer(
            async (_, socket) =>
            {
                if (Interlocked.Increment(ref connCount) <= 2)
                {
                    try
                    {
                        await socket.CloseOutputAsync(
                            WebSocketCloseStatus.EndpointUnavailable,
                            "drop",
                            CancellationToken.None);
                    }
                    catch
                    {
                    }
                }
            },
            out var host,
            out var port);

        var settings = new OpAmpClientSettings
        {
            ConnectionType = ConnectionType.WebSocket,
            ServerUrl = new Uri($"ws://{host}:{port}/v1/opamp"),
        };
        var transport = new WsTransport(
            settings,
            new FrameProcessor(),
            reconnectDelayProvider: _ =>
            {
                backoffEntered.Set();
                return TimeSpan.FromMinutes(5);
            });

        try
        {
            await transport.StartAsync(TestContext.Current.CancellationToken);
            Assert.True(
                backoffEntered.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken),
                $"Supervisor did not enter reconnect backoff (connections: {Volatile.Read(ref connCount)}).");

            var sw = Stopwatch.StartNew();
            if (disposeDirectly)
            {
                transport.Dispose();
            }
            else
            {
                await transport.StopAsync(TestContext.Current.CancellationToken);
                transport.Dispose();
            }

            sw.Stop();
            Assert.True(
                sw.Elapsed < TimeSpan.FromSeconds(5),
                $"Shutdown blocked on reconnect backoff ({sw.Elapsed}).");
        }
        finally
        {
            transport.Dispose();
            server.Dispose();
        }
    }

    [Fact]
    public async Task WsTransport_FailedReconnectAttempt_LogsWarningAndRecoversOnNextAttempt()
    {
        using var eventListener = new InMemoryEventListener(OpAmpClientEventSource.Log, EventLevel.Informational);
        using var backoffEntered = new ManualResetEventSlim();
        using var secondConnectionReady = new ManualResetEventSlim();
        var serverConnections = 0;
        var factoryCalls = 0;

        using var server = TestWebSocketServer.RunServer(
            async (_, socket) =>
            {
                var conn = Interlocked.Increment(ref serverConnections);
                if (conn == 1)
                {
                    await socket.CloseOutputAsync(
                        WebSocketCloseStatus.EndpointUnavailable,
                        "drop",
                        CancellationToken.None);
                    return;
                }

                secondConnectionReady.Set();
                var buf = new byte[128];
                try
                {
                    while (socket.State == WebSocketState.Open)
                    {
                        var r = await socket.ReceiveAsync(new ArraySegment<byte>(buf), CancellationToken.None);
                        if (r.MessageType == WebSocketMessageType.Close)
                        {
                            break;
                        }
                    }
                }
                catch
                {
                }
            },
            out var host,
            out var port);

        var settings = new OpAmpClientSettings
        {
            ConnectionType = ConnectionType.WebSocket,
            ServerUrl = new Uri($"ws://{host}:{port}/v1/opamp"),
            ClientWebSocketFactory = () =>
            {
                if (Interlocked.Increment(ref factoryCalls) == 2)
                {
                    throw new InvalidOperationException("Simulated transient WebSocket creation failure.");
                }

                return new ClientWebSocket();
            },
        };

        using var transport = new WsTransport(
            settings,
            new FrameProcessor(),
            reconnectDelayProvider: _ =>
            {
                backoffEntered.Set();
                return TimeSpan.FromMilliseconds(10);
            });

        await transport.StartAsync(TestContext.Current.CancellationToken);

        Assert.True(
            secondConnectionReady.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken),
            $"Transport did not recover after transient reconnect failure (factoryCalls: {factoryCalls}).");
        Assert.True(backoffEntered.IsSet);

        await eventListener.WaitForEventAsync(
            e => e.EventName == nameof(OpAmpClientEventSource.WebSocketReconnectFailure),
            nameof(OpAmpClientEventSource.WebSocketReconnectFailure),
            TimeSpan.FromSeconds(5));
        await eventListener.WaitForEventAsync(
            e => e.EventName == nameof(OpAmpClientEventSource.WebSocketReconnected),
            nameof(OpAmpClientEventSource.WebSocketReconnected),
            TimeSpan.FromSeconds(5));

        // Starting an already-started transport must throw InvalidOperationException.
        var duplicateStart = await Assert.ThrowsAsync<InvalidOperationException>(
            () => transport.StartAsync(TestContext.Current.CancellationToken));
        Assert.Contains("already been started", duplicateStart.Message, StringComparison.Ordinal);

        await transport.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task WsTransport_AndWsConnection_GuardLifecycleAndOversizedPeerCloseTimeout()
    {
        // 1. Disposing a never-started WsTransport disposes the eager initial socket cleanly.
        var unstartedSettings = new OpAmpClientSettings
        {
            ConnectionType = ConnectionType.WebSocket,
            ServerUrl = new Uri("ws://localhost:4320/v1/opamp"),
        };
        var unstarted = new WsTransport(unstartedSettings, new FrameProcessor());
        Assert.False(unstarted.IsConnected);
        unstarted.Dispose();
        unstarted.Dispose();
        unstarted.SuppressReconnects();
        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => unstarted.StartAsync(TestContext.Current.CancellationToken));

        // 2. WsConnection before connect and after Dispose marks pre-write sends with WsConnectionUnavailable.
        var connection = new WsConnection(
            new ClientWebSocket(),
            new FrameProcessor(),
            createDisconnectFrame: null,
            oversizedDisconnectTimeout: TimeSpan.FromMilliseconds(50));
        Assert.False(connection.IsOpen);
        Assert.True(connection.Completion.IsCompleted);
        await connection.CloseOutputGracefullyAsync(TestContext.Current.CancellationToken);

        var notOpenEx = await Assert.ThrowsAsync<WebSocketException>(() =>
            connection.SendAsync(
                FrameGenerator.GenerateMockAgentFrame().Frame,
                beforeSerialize: null,
                TestContext.Current.CancellationToken));
        Assert.True(WsConnectionUnavailable.IsBeforeWrite(notOpenEx));

        connection.Dispose();
        connection.Dispose();
        Assert.False(connection.IsOpen);
        await connection.CloseOutputGracefullyAsync(TestContext.Current.CancellationToken);

        var disposedConnEx = await Assert.ThrowsAsync<WebSocketException>(() =>
            connection.SendAsync(
                FrameGenerator.GenerateMockAgentFrame().Frame,
                beforeSerialize: null,
                TestContext.Current.CancellationToken));
        Assert.True(WsConnectionUnavailable.IsBeforeWrite(disposedConnEx));

        // 3. Oversized frame when peer never echoes Close times out, aborts, and reconnects;
        //    also verify SendAsync while disconnected throws a pre-write WebSocketException.
        using var reconnected = new ManualResetEventSlim();
        using var inBackoff = new ManualResetEventSlim();
        using var releaseBackoff = new ManualResetEventSlim();
        var connCount = 0;
        var oversizedFrame = FrameGenerator.GenerateMockServerFrameOfTotalSize(
            TransportConstants.MaxMessageSize + 1,
            addHeader: true);

        using var stallingServer = TestWebSocketServer.RunServer(
            async (ctx, socket) =>
            {
                var c = Interlocked.Increment(ref connCount);
                if (c == 1)
                {
                    await socket.SendAsync(
                        oversizedFrame.Frame,
                        WebSocketMessageType.Binary,
                        true,
                        CancellationToken.None);

                    // Intentionally stall beyond oversizedDisconnectTimeout (60ms) without replying to Close.
                    await Task.Delay(TimeSpan.FromMilliseconds(200));
                    try
                    {
                        socket.Abort();
                        socket.Dispose();
                        ctx.Response.Abort();
                    }
                    catch
                    {
                    }

                    return;
                }

                if (c == 2)
                {
                    try
                    {
                        await socket.CloseOutputAsync(
                            WebSocketCloseStatus.EndpointUnavailable,
                            "drop",
                            CancellationToken.None);
                    }
                    catch
                    {
                    }

                    return;
                }

                reconnected.Set();
                var idleBuf = new byte[128];
                try
                {
                    while (socket.State == WebSocketState.Open)
                    {
                        var r = await socket.ReceiveAsync(new ArraySegment<byte>(idleBuf), CancellationToken.None);
                        if (r.MessageType == WebSocketMessageType.Close)
                        {
                            break;
                        }
                    }
                }
                catch
                {
                }
            },
            out var host,
            out var port);

        var reconnectSettings = new OpAmpClientSettings
        {
            ConnectionType = ConnectionType.WebSocket,
            ServerUrl = new Uri($"ws://{host}:{port}/v1/opamp"),
        };
        using var transport = new WsTransport(
            reconnectSettings,
            new FrameProcessor(),
            reconnectDelayProvider: _ =>
            {
                inBackoff.Set();
                releaseBackoff.Wait(TimeSpan.FromSeconds(5));
                return TimeSpan.Zero;
            },
            oversizedDisconnectTimeout: TimeSpan.FromMilliseconds(60));

        await transport.StartAsync(TestContext.Current.CancellationToken);
        Assert.True(
            inBackoff.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken),
            "Transport did not enter backoff after stalled oversized close.");

        var disconnectedSendEx = await Assert.ThrowsAsync<WebSocketException>(() =>
            transport.SendAsync(
                FrameGenerator.GenerateMockAgentFrame().Frame,
                TestContext.Current.CancellationToken));
        Assert.True(WsConnectionUnavailable.IsBeforeWrite(disconnectedSendEx));

        releaseBackoff.Set();
        Assert.True(
            reconnected.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken),
            "Transport did not reconnect after backoff release.");
        Assert.True(
            SpinWait.SpinUntil(() => transport.IsConnected, TimeSpan.FromSeconds(5)),
            "Client activeConnection did not publish after server handshake.");

        await transport.StopAsync(TestContext.Current.CancellationToken);
        Assert.False(transport.IsConnected);
    }

    [Fact]
    public async Task WsConnection_AndWsReceiver_HandleCloseAndAbortExceptionsGracefully()
    {
        // 1. WsConnection.CloseOutputGracefullyAsync swallows WebSocketException and ObjectDisposedException,
        //    and Dispose swallows exceptions thrown by Abort().
        using var closeWebSocketFault = new ControlledTestWebSocket(
            WebSocketState.CloseReceived,
            closeOutputException: new WebSocketException("peer reset during close"),
            abortException: new InvalidOperationException("already terminal"));
        var conn1 = new WsConnection(
            closeWebSocketFault,
            new FrameProcessor(),
            createDisconnectFrame: null,
            oversizedDisconnectTimeout: TimeSpan.FromMilliseconds(50));
        await conn1.CloseOutputGracefullyAsync(TestContext.Current.CancellationToken);
        conn1.Dispose();

        using var closeDisposedFault = new ControlledTestWebSocket(
            WebSocketState.Open,
            closeOutputException: new ObjectDisposedException(nameof(ControlledTestWebSocket)));
        var conn2 = new WsConnection(
            closeDisposedFault,
            new FrameProcessor(),
            createDisconnectFrame: null,
            oversizedDisconnectTimeout: TimeSpan.FromMilliseconds(50));
        await conn2.CloseOutputGracefullyAsync(TestContext.Current.CancellationToken);
        conn2.Dispose();

        // 2. WsReceiver.AcknowledgeServerCloseAsync (abortOnFailure: false) logs and swallows WebSocketException.
        using var ackCloseSocket = new ControlledTestWebSocket(
            WebSocketState.Open,
            closeOutputException: new WebSocketException("close ack failed"));
        ackCloseSocket.EnqueueReceive(
            new WebSocketReceiveResult(0, WebSocketMessageType.Close, true, WebSocketCloseStatus.NormalClosure, "bye"),
            WebSocketState.CloseReceived);
        using (var ackReceiver = new WsReceiver(ackCloseSocket, new FrameProcessor(), new SemaphoreSlim(1, 1)))
        {
            ackReceiver.Start(TestContext.Current.CancellationToken);
            await ackReceiver.Completion;
        }

        // 3. WsReceiver.DisconnectOnOversizedMessageAsync (abortOnFailure: true, createDisconnectFrame: null)
        //    aborts when CloseOutputAsync throws ObjectDisposedException and swallows Abort() exceptions.
        using var oversizedFaultSocket = new ControlledTestWebSocket(
            WebSocketState.Open,
            closeOutputException: new ObjectDisposedException(nameof(ControlledTestWebSocket)),
            abortException: new InvalidOperationException("abort fault"));
        oversizedFaultSocket.EnqueueReceive(
            new WebSocketReceiveResult(TransportConstants.MaxMessageSize + 1, WebSocketMessageType.Binary, true),
            WebSocketState.Open);
        using (var oversizedReceiver = new WsReceiver(
            oversizedFaultSocket,
            new FrameProcessor(),
            new SemaphoreSlim(1, 1),
            createDisconnectFrame: null))
        {
            oversizedReceiver.Start(TestContext.Current.CancellationToken);
            await oversizedReceiver.Completion;
        }

        Assert.True(oversizedFaultSocket.AbortCalled);

        // 4. WsReceiver.DisconnectOnOversizedMessageAsync skips sending/closing when socket leaves Open
        //    while waiting on sendLock.
        var heldSendLock = new SemaphoreSlim(0, 1);
        using var lockAcquiredByTest = new ManualResetEventSlim();
        using var stateChangedSocket = new ControlledTestWebSocket(
            WebSocketState.Open,
            onAfterReceive: () => lockAcquiredByTest.Set());
        stateChangedSocket.EnqueueReceive(
            new WebSocketReceiveResult(TransportConstants.MaxMessageSize + 1, WebSocketMessageType.Binary, true),
            WebSocketState.Open);
        using (var stateChangedReceiver = new WsReceiver(
            stateChangedSocket,
            new FrameProcessor(),
            heldSendLock,
            createDisconnectFrame: null,
            oversizedDisconnectTimeout: TimeSpan.FromSeconds(5)))
        {
            stateChangedReceiver.Start(TestContext.Current.CancellationToken);
            Assert.True(
                lockAcquiredByTest.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken),
                "Receiver did not read oversized frame.");
            stateChangedSocket.SetState(WebSocketState.Aborted);
            heldSendLock.Release();
            await stateChangedReceiver.Completion;
        }

        // 5. Disposing WsTransport while a reconnect handshake is in progress aborts connectingConnection
        //    and disposes the candidate WsConnection cleanly without logging a reconnect warning.
        using var reconnectHandshakeEntered = new ManualResetEventSlim();
        using var releaseHandshake = new ManualResetEventSlim();
        var upgradeRequests = 0;
        using var stallingUpgradeServer = TestHttpServer.RunServer(
            ctx =>
            {
                if (Interlocked.Increment(ref upgradeRequests) == 1 && ctx.Request.IsWebSocketRequest)
                {
                    var wsContext = ctx.AcceptWebSocketAsync(subProtocol: null).GetAwaiter().GetResult();
                    wsContext.WebSocket.CloseOutputAsync(
                        WebSocketCloseStatus.EndpointUnavailable,
                        "drop",
                        CancellationToken.None).GetAwaiter().GetResult();
                    return;
                }

                reconnectHandshakeEntered.Set();
                releaseHandshake.Wait(TimeSpan.FromSeconds(5));
                try
                {
                    ctx.Response.StatusCode = 503;
                    ctx.Response.Close();
                }
                catch
                {
                }
            },
            out var upgradeUri);

        var handshakeSettings = new OpAmpClientSettings
        {
            ConnectionType = ConnectionType.WebSocket,
            ServerUrl = new UriBuilder(upgradeUri) { Scheme = "ws" }.Uri,
        };
        var midHandshakeTransport = new WsTransport(
            handshakeSettings,
            new FrameProcessor(),
            reconnectDelayProvider: _ => TimeSpan.Zero);
        try
        {
            await midHandshakeTransport.StartAsync(TestContext.Current.CancellationToken);
            Assert.True(
                reconnectHandshakeEntered.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken),
                "Transport did not start reconnect HTTP upgrade handshake.");
            midHandshakeTransport.Dispose();
        }
        finally
        {
            releaseHandshake.Set();
            midHandshakeTransport.Dispose();
        }
    }

#if NET
    [Theory]
    [InlineData(false, false, false)] // default client blocks redirects
    [InlineData(true, false, true)] // default client follows redirects when allowed
    [InlineData(false, true, true)] // custom factory owns redirect behavior
    public async Task WebSocket_Redirect(bool allowRedirects, bool customFactory, bool expectFollowed)
    {
        using var targetReached = new ManualResetEventSlim();
        using var target = TestWebSocketServer.RunServer(
            (WebSocket _) =>
            {
                targetReached.Set();
                return Task.CompletedTask;
            },
            out var targetHost,
            out var targetPort);
        using var redirector = RunRedirector(new Uri($"http://{targetHost}:{targetPort}/"), out var redirectorUri);

        var settings = new OpAmpClientSettings
        {
            ConnectionType = ConnectionType.WebSocket,
            ServerUrl = new UriBuilder(redirectorUri) { Scheme = "ws" }.Uri,
            AllowRedirects = allowRedirects,
        };
        if (customFactory)
        {
            settings.ClientWebSocketFactory = () => new ClientWebSocket();
        }

        using var transport = new WsTransport(settings, new FrameProcessor());

        if (expectFollowed)
        {
            await transport.StartAsync(TestContext.Current.CancellationToken);
            Assert.True(targetReached.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken), "Target server was not reached.");
        }
        else
        {
            // The handshake fails on the redirect response, so the target is never contacted.
            await Assert.ThrowsAsync<WebSocketException>(() => transport.StartAsync(TestContext.Current.CancellationToken));
            Assert.False(targetReached.IsSet);
        }
    }
#endif

    private static WsTransport CreateTransport(Uri endpoint, FrameProcessor frameProcessor)
    {
        var settings = new OpAmpClientSettings
        {
            ConnectionType = ConnectionType.WebSocket,
            ServerUrl = endpoint,
        };

        return new WsTransport(settings, frameProcessor);
    }

    private static async Task SendMessageInChunksAsync(WebSocket socket, ArraySegment<byte> message, WebSocketMessageType messageType, int chunkSize, CancellationToken token)
    {
        var offset = 0;

        while (offset < message.Count)
        {
            var count = Math.Min(chunkSize, message.Count - offset);
            var segment = Slice(message, offset, count);
            var endOfMessage = (offset + count) == message.Count;

            await socket.SendAsync(segment, messageType, endOfMessage, token).ConfigureAwait(false);

            offset += count;
        }
    }

    private static ArraySegment<byte> Slice(ArraySegment<byte> segment, int offset, int count) =>
#if NET
        new(segment.Array!, segment.Offset + offset, count);
#else
        new(segment.Array, segment.Offset + offset, count);
#endif

    private static IDisposable RunRedirector(Uri location, out Uri address)
        => TestHttpServer.RunServer(
            ctx =>
            {
                ctx.Response.StatusCode = 307;
                ctx.Response.RedirectLocation = location.ToString();
                ctx.Response.Close();
            },
            out address);

    private sealed class RecordingFlagsMessageListener : IOpAmpListener<FlagsMessage>
    {
        public int MessageCount { get; private set; }

        public void HandleMessage(FlagsMessage message)
        {
            this.MessageCount++;
        }
    }

    private sealed class ControlledTestWebSocket : WebSocket
    {
        private readonly ConcurrentQueue<(WebSocketReceiveResult Result, WebSocketState NextState)> receives = new();
        private readonly Exception? closeOutputException;
        private readonly Exception? abortException;
        private readonly Action? onAfterReceive;
        private volatile WebSocketState state;

        public ControlledTestWebSocket(
            WebSocketState initialState,
            Exception? closeOutputException = null,
            Exception? abortException = null,
            Action? onAfterReceive = null)
        {
            this.state = initialState;
            this.closeOutputException = closeOutputException;
            this.abortException = abortException;
            this.onAfterReceive = onAfterReceive;
        }

        public bool AbortCalled { get; private set; }

        public override WebSocketCloseStatus? CloseStatus => null;

        public override string? CloseStatusDescription => null;

        public override WebSocketState State => this.state;

        public override string? SubProtocol => null;

        public void SetState(WebSocketState nextState) => this.state = nextState;

        public void EnqueueReceive(WebSocketReceiveResult result, WebSocketState nextState)
            => this.receives.Enqueue((result, nextState));

        public override void Abort()
        {
            this.AbortCalled = true;
            this.state = WebSocketState.Aborted;
            if (this.abortException is not null)
            {
                throw this.abortException;
            }
        }

        public override Task CloseAsync(
            WebSocketCloseStatus closeStatus,
            string? statusDescription,
            CancellationToken cancellationToken)
        {
            this.state = WebSocketState.Closed;
            return Task.CompletedTask;
        }

        public override Task CloseOutputAsync(
            WebSocketCloseStatus closeStatus,
            string? statusDescription,
            CancellationToken cancellationToken)
        {
            if (this.closeOutputException is not null)
            {
                throw this.closeOutputException;
            }

            this.state = WebSocketState.CloseSent;
            return Task.CompletedTask;
        }

        public override void Dispose()
        {
            if (this.state != WebSocketState.Closed)
            {
                this.state = WebSocketState.Aborted;
            }
        }

        public override Task<WebSocketReceiveResult> ReceiveAsync(
            ArraySegment<byte> buffer,
            CancellationToken cancellationToken)
        {
            if (this.receives.TryDequeue(out var next))
            {
                this.state = next.NextState;
                this.onAfterReceive?.Invoke();
                return Task.FromResult(next.Result);
            }

            this.state = WebSocketState.Closed;
            return Task.FromResult(
                new WebSocketReceiveResult(0, WebSocketMessageType.Close, true, WebSocketCloseStatus.NormalClosure, string.Empty));
        }

        public override Task SendAsync(
            ArraySegment<byte> buffer,
            WebSocketMessageType messageType,
            bool endOfMessage,
            CancellationToken cancellationToken)
            => Task.CompletedTask;
    }
}

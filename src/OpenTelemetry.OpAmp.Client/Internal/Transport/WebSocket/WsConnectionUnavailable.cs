// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Net.WebSockets;

namespace OpenTelemetry.OpAmp.Client.Internal.Transport.WebSocket;

/// <summary>
/// Marks a <see cref="WebSocketException"/> thrown when a send fails before any byte was written
/// to the underlying socket, allowing <see cref="OpAmpPipe"/> to retain the frame and send it first
/// on the next connection.
/// </summary>
internal static class WsConnectionUnavailable
{
    private static readonly object MarkerKey = new();

    public static WebSocketException CreateException(string message, Exception? innerException = null)
    {
        var exception = new WebSocketException(WebSocketError.InvalidState, message, innerException);
        exception.Data[MarkerKey] = true;
        return exception;
    }

    public static bool IsBeforeWrite(WebSocketException exception)
        => exception.Data.Contains(MarkerKey);
}

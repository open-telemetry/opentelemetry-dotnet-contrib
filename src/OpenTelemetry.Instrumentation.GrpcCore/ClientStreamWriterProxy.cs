// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using Grpc.Core;

namespace OpenTelemetry.Instrumentation.GrpcCore;

/// <summary>
/// A proxy client stream writer.
/// </summary>
/// <remarks>
/// Borrowed heavily from
/// https://github.com/opentracing-contrib/csharp-grpc/blob/master/src/OpenTracing.Contrib.Grpc/Streaming/TracingClientStreamWriter.cs.
/// </remarks>
/// <typeparam name="T">The message type.</typeparam>
/// <seealso cref="IClientStreamWriter{T}" />
internal class ClientStreamWriterProxy<T> : IClientStreamWriter<T>
{
    /// <summary>
    /// The writer.
    /// </summary>
    private readonly IClientStreamWriter<T> writer;

    /// <summary>
    /// The on write action.
    /// </summary>
    private readonly Action<T> onWrite;

    /// <summary>
    /// Reports errors from recording a message.
    /// </summary>
    private readonly Action<Exception> onRecordingException;

    /// <summary>
    /// Reports errors from the request stream, if its caller needs them to track completion.
    /// </summary>
    private readonly Action<Exception>? onTransportException;

    /// <summary>
    /// Initializes a new instance of the <see cref="ClientStreamWriterProxy{T}"/> class.
    /// </summary>
    /// <param name="writer">The writer.</param>
    /// <param name="onWrite">The message recording action.</param>
    /// <param name="onRecordingException">The message recording error action.</param>
    /// <param name="onTransportException">The optional request stream error action.</param>
    public ClientStreamWriterProxy(
        IClientStreamWriter<T> writer,
        Action<T> onWrite,
        Action<Exception> onRecordingException,
        Action<Exception>? onTransportException = null)
    {
        this.writer = writer;
        this.onWrite = onWrite;
        this.onRecordingException = onRecordingException;
        this.onTransportException = onTransportException;
    }

    /// <inheritdoc/>
    public WriteOptions? WriteOptions
    {
        get => this.writer.WriteOptions;
        set => this.writer.WriteOptions = value;
    }

#if NETSTANDARD2_1_OR_GREATER
    /// <inheritdoc/>
    public Task WriteAsync(T message) => this.WriteCoreAsync(message, cancellationToken: null);

    /// <inheritdoc/>
    public Task WriteAsync(T message, CancellationToken cancellationToken) => this.WriteCoreAsync(message, cancellationToken);

#endif

    /// <inheritdoc/>
    public async Task CompleteAsync()
    {
        try
        {
            await this.writer.CompleteAsync().ConfigureAwait(false);
        }
        catch (Exception e)
        {
            this.onTransportException?.Invoke(e);
            throw;
        }
    }

#if NETSTANDARD2_1_OR_GREATER
    private async Task WriteCoreAsync(T message, CancellationToken? cancellationToken)
#else
    /// <inheritdoc/>
    public async Task WriteAsync(T message)
#endif
    {
        try
        {
            this.onWrite(message);
        }
        catch (Exception e)
        {
            this.onRecordingException(e);
            throw;
        }

        try
        {
#if NETSTANDARD2_1_OR_GREATER
            var write = cancellationToken is { } token
                ? this.writer.WriteAsync(message, token)
                : this.writer.WriteAsync(message);
            await write.ConfigureAwait(false);
#else
            await this.writer.WriteAsync(message).ConfigureAwait(false);
#endif
        }
        catch (Exception e)
        {
            this.onTransportException?.Invoke(e);
            throw;
        }
    }
}

// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

#if NETFRAMEWORK
using System.Net.Http;
#endif

using Google.Protobuf;
using OpAmp.Proto.V1;
using OpenTelemetry.Internal;
using OpenTelemetry.OpAmp.Client.Internal.Utils;
using OpenTelemetry.OpAmp.Client.Settings;

namespace OpenTelemetry.OpAmp.Client.Internal.Transport.Http;

internal sealed class PlainHttpTransport : IOpAmpTransport, IDisposable
{
    private const string HeaderContentType = "Content-Type";
    private const string HeaderOpAmpInstanceUUID = "OpAMP-Instance-UID";
    private const int TooManyRequestsStatusCode = 429;
    private const int ServiceUnavailableStatusCode = 503;

    private readonly Uri uri;
    private readonly HttpClient httpClient;
    private readonly FrameProcessor processor;

    public PlainHttpTransport(OpAmpClientSettings settings, FrameProcessor processor)
    {
        Guard.ThrowIfNull(settings, nameof(settings));
        Guard.ThrowIfNull(processor, nameof(processor));

        this.uri = settings.ServerUrl;
        this.processor = processor;
        this.httpClient = settings.HttpClientFactory();
    }

    public async Task SendAsync<T>(T message, CancellationToken token, Action<T>? beforeSerialize = null)
        where T : IMessage<T>
    {
        beforeSerialize?.Invoke(message);

        var content = message.ToByteArray();

        using var byteContent = new ByteArrayContent(content);
        byteContent.Headers.Add(HeaderContentType, "application/x-protobuf");

        if (message is AgentToServer { InstanceUid.Length: 16 } agentToServer)
        {
            var instanceUid = GuidExtensions.FromBigEndianBytes(agentToServer.InstanceUid.Span);
            byteContent.Headers.Add(HeaderOpAmpInstanceUUID, instanceUid.ToString());
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, this.uri)
        {
            Content = byteContent,
        };

        // ResponseHeadersRead prevents HttpClient from buffering the entire response body
        // before we can enforce the transport size limit.
        using var response = await this.SendRequestAsync(request, token).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var statusCode = (int)response.StatusCode;
            var errorMessage = $"The OpAMP HTTP request failed with status code {statusCode} ({response.ReasonPhrase}).";

            // Throttling and server errors may succeed when the frame is sent again later.
            if (statusCode == TooManyRequestsStatusCode || statusCode >= 500)
            {
                throw new OpAmpHttpRequestException(
                    errorMessage,
                    retryAfter: GetRetryAfter(response),
                    innerException: null);
            }

            // Other error responses reject the request itself, so resending the frame cannot succeed.
            throw new HttpRequestException(errorMessage);
        }

        var responseMessage = await HttpClientHelpers.GetResponseBodyAsByteArrayAsync(
            TransportConstants.MaxMessageSize,
            response,
            token).ConfigureAwait(false);

        OpAmpClientEventSource.Log.HttpResponseBytesReceived(responseMessage.Length);

        this.processor.OnServerFrame(responseMessage.AsSequence());
    }

    public void Dispose() => this.httpClient?.Dispose();

    private static TimeSpan? GetRetryAfter(HttpResponseMessage response)
    {
        var statusCode = (int)response.StatusCode;
        if (statusCode != TooManyRequestsStatusCode && statusCode != ServiceUnavailableStatusCode)
        {
            return null;
        }

        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter is null)
        {
            return null;
        }

        if (retryAfter.Delta is { } delta)
        {
            return delta > TimeSpan.Zero ? delta : TimeSpan.Zero;
        }

        if (retryAfter.Date is { } date)
        {
            var delay = date - DateTimeOffset.UtcNow;
            return delay > TimeSpan.Zero ? delay : TimeSpan.Zero;
        }

        return null;
    }

    private async Task<HttpResponseMessage> SendRequestAsync(HttpRequestMessage request, CancellationToken token)
    {
        try
        {
            return await this.httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // No response was received (connection failure, timeout, ...), so the request
            // can be retried. The caller decides whether the frame is retained.
            throw new OpAmpHttpRequestException("Failed to send the OpAMP HTTP request.", retryAfter: null, innerException: ex);
        }
    }
}

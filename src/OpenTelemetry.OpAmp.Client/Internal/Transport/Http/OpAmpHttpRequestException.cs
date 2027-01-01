// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

#if NETFRAMEWORK
using System.Net.Http;
#endif

namespace OpenTelemetry.OpAmp.Client.Internal.Transport.Http;

/// <summary>
/// Exception thrown when an OpAMP HTTP request fails in a way that allows the frame to be retried,
/// such as a connection failure or a throttling or server error response.
/// </summary>
internal sealed class OpAmpHttpRequestException : HttpRequestException
{
    public OpAmpHttpRequestException()
    {
    }

    public OpAmpHttpRequestException(string message)
        : base(message)
    {
    }

    public OpAmpHttpRequestException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    public OpAmpHttpRequestException(string message, TimeSpan? retryAfter, Exception? innerException)
        : base(message, innerException)
    {
        this.RetryAfter = retryAfter;
    }

    /// <summary>
    /// Gets the delay requested by the server through the <c>Retry-After</c> header, if any.
    /// </summary>
    public TimeSpan? RetryAfter { get; }
}

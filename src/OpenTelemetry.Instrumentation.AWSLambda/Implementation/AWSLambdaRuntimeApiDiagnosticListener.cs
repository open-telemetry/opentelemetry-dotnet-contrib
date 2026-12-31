// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace OpenTelemetry.Instrumentation.AWSLambda.Implementation;

internal sealed class AWSLambdaRuntimeApiDiagnosticListener(string runtimeApiHost, int runtimeApiPort)
    : ListenerHandler(DiagnosticSourceName)
{
    internal const string DiagnosticSourceName = "HttpHandlerDiagnosticListener";
    internal const string HttpRequestOutActivityName = "System.Net.Http.HttpRequestOut";
    internal const string HttpRequestOutStartEventName = "System.Net.Http.HttpRequestOut.Start";

    private static readonly PropertyFetcher<HttpRequestMessage> RequestFetcher = new("Request");

    private readonly string runtimeApiHost = runtimeApiHost;
    private readonly int runtimeApiPort = runtimeApiPort;

    public override void OnEventWritten(string name, object? payload)
    {
        if (name != HttpRequestOutStartEventName ||
            Activity.Current is not { OperationName: HttpRequestOutActivityName, IsAllDataRequested: true } activity)
        {
            return;
        }

        if (TryFetchRequest(payload, out var request) &&
            request.RequestUri is { } requestUri &&
            this.IsRuntimeApiUri(requestUri))
        {
            activity.IsAllDataRequested = false;
            activity.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
        }
    }

    internal static bool IsEnabled(string eventName, object? arg1, object? arg2) =>
        eventName == HttpRequestOutStartEventName &&
        Activity.Current is { OperationName: HttpRequestOutActivityName, IsAllDataRequested: true };

    internal static bool TryParseRuntimeApiEndpoint(
        string? runtimeApi,
        [NotNullWhen(true)] out string? host,
        out int port)
    {
        host = null;
        port = 0;

        if (string.IsNullOrWhiteSpace(runtimeApi))
        {
            return false;
        }

        var trimmed = runtimeApi!.Trim();
        if (!Uri.TryCreate($"http://{trimmed}", UriKind.Absolute, out var uri) ||
            string.IsNullOrEmpty(uri.Host) ||
            uri.Port <= 0 ||
            !string.Equals(uri.PathAndQuery, "/", StringComparison.Ordinal) ||
            !string.IsNullOrEmpty(uri.Fragment) ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        host = uri.Host;
        port = uri.Port;
        return true;
    }

    internal bool IsRuntimeApiUri(Uri uri) =>
        uri.IsAbsoluteUri &&
        uri.Port == this.runtimeApiPort &&
        string.Equals(uri.Host, this.runtimeApiHost, StringComparison.OrdinalIgnoreCase) &&
        (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase));

#if NET
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The event source guarantees that top level properties are preserved.")]
#endif
    private static bool TryFetchRequest(object? payload, [NotNullWhen(true)] out HttpRequestMessage? request) =>
        RequestFetcher.TryFetch(payload, out request) && request != null;
}

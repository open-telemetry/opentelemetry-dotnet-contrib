// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
#if NET
using System.Runtime.CompilerServices;
#endif
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Trace;
using ActivitySourceFactory = OpenTelemetry.Trace.ActivitySourceFactory;

namespace OpenTelemetry.Instrumentation.GrpcNetClient.Implementation;

internal sealed class GrpcClientDiagnosticListener : ListenerHandler
{
    internal static readonly Version SemanticConventionsVersion = new(1, 45, 0);
    internal static readonly ActivitySource ActivitySource = ActivitySourceFactory.Create<GrpcClientDiagnosticListener>(SemanticConventionsVersion);

    private const string OnStartEvent = "Grpc.Net.Client.GrpcOut.Start";
    private const string OnStopEvent = "Grpc.Net.Client.GrpcOut.Stop";

#if NET
    private const int MaxCachedGrpcMethods = 1024;
#endif

    private static readonly PropertyFetcher<HttpRequestMessage> StartRequestFetcher = new("Request");
    private static readonly PropertyFetcher<HttpRequestMessage> StopRequestFetcher = new("Request");
    private static readonly PropertyFetcher<HttpResponseMessage> StopResponseFetcher = new("Response");

#if NET
    private static readonly ConditionalWeakTable<string, string> CachedGrpcMethods = [];
    private static int cachedGrpcMethodsAdded;
#endif

    private readonly GrpcClientTraceInstrumentationOptions options;

    public GrpcClientDiagnosticListener(GrpcClientTraceInstrumentationOptions options)
        : base("Grpc.Net.Client")
    {
        this.options = options;
    }

    public override void OnEventWritten(string name, object? payload)
    {
        if (Activity.Current is not { } activity)
        {
            return;
        }

        switch (name)
        {
            case OnStartEvent:
                this.OnStartActivity(activity, payload);
                break;

            case OnStopEvent:
                this.OnStopActivity(activity, payload);
                break;

            default:
                break;
        }
    }

    public void OnStartActivity(Activity activity, object? payload)
    {
        // The overall flow of what GrpcClient library does is as below:
        // Activity.Start()
        // DiagnosticSource.WriteEvent("Start", payload)
        // DiagnosticSource.WriteEvent("Stop", payload)
        // Activity.Stop()

        // This method is in the WriteEvent("Start", payload) path.
        // By this time, samplers have already run and
        // activity.IsAllDataRequested populated accordingly.

        if (Sdk.SuppressInstrumentation)
        {
            return;
        }

        // Ensure context propagation irrespective of sampling decision
        if (!TryFetchRequest(payload, out var request))
        {
            GrpcInstrumentationEventSource.Log.NullPayload(nameof(GrpcClientDiagnosticListener), nameof(this.OnStartActivity));
            return;
        }

        if (this.options.SuppressDownstreamInstrumentation)
        {
            SuppressInstrumentationScope.Enter();
        }

        // A filtered-out request clears the Recorded flag, so the filter has to
        // run before the context is injected below.
        if (activity.IsAllDataRequested && !this.options.EventFilter(request))
        {
            GrpcInstrumentationEventSource.Log.RequestIsFilteredOut(activity.OperationName);
            activity.IsAllDataRequested = false;
            activity.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
        }

        // HttpClient only adds trace context headers that are missing, so
        // injecting here parents the downstream span to the Grpc.Net.Client
        // span unless HttpClient instrumentation injects too.
        var textMapPropagator = Propagators.DefaultTextMapPropagator;
        textMapPropagator.Inject(
            new PropagationContext(activity.Context, Baggage.Current),
            request,
            HttpRequestMessageContextPropagation.HeaderValueSetter);

        if (activity.IsAllDataRequested)
        {
            ActivityInstrumentationHelper.SetActivitySourceProperty(activity, ActivitySource);
            ActivityInstrumentationHelper.SetKindProperty(activity, ActivityKind.Client);

            GrpcTagHelper.SetGrpcSystemName(activity);

            if (GrpcTagHelper.GetGrpcMethodFromActivity(activity) is { } grpcMethod)
            {
                GrpcTagHelper.SetGrpcMethodAndDisplayName(activity, GetGrpcMethodWithoutLeadingSlash(grpcMethod));
            }

            var requestUri = request.RequestUri;

            // Grpc.Net.Client uses this host for a resolver target until the load balancer picks an address.
            if (requestUri != null && !string.Equals(requestUri.Host, "loadbalancer.temporary.invalid", StringComparison.OrdinalIgnoreCase))
            {
                activity.SetTag(SemanticConventions.AttributeServerAddress, GetHostWithoutBrackets(requestUri));
                var boxedPort = PortTelemetryHelper.GetBoxedPort(requestUri.Port, cacheValue: true);
                activity.SetTag(SemanticConventions.AttributeServerPort, boxedPort);

                if (IsIPAddress(requestUri))
                {
                    activity.SetTag(SemanticConventions.AttributeNetworkPeerAddress, requestUri.Host);
                    activity.SetTag(SemanticConventions.AttributeNetworkPeerPort, boxedPort);
                }
            }

            if (this.options.EnrichWithHttpRequestMessage is { } enrich)
            {
                try
                {
                    enrich(activity, request);
                }
                catch (Exception ex)
                {
                    GrpcInstrumentationEventSource.Log.EnrichmentException(ex);
                }
            }
        }

        // See https://github.com/grpc/grpc-dotnet/blob/ff1a07b90c498f259e6d9f4a50cdad7c89ecd3c0/src/Grpc.Net.Client/Internal/GrpcCall.cs#L1180-L1183
        // this makes sure that top-level properties on the payload object are always preserved.
#if NET
        [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The event source guarantees that top level properties are preserved")]
#endif
        static bool TryFetchRequest(object? payload, [NotNullWhen(true)] out HttpRequestMessage? request)
        {
            return StartRequestFetcher.TryFetch(payload, out request) && request != null;
        }
    }

    public void OnStopActivity(Activity activity, object? payload)
    {
        if (!activity.IsAllDataRequested)
        {
            return;
        }

        var validConversion = GrpcTagHelper.TryGetGrpcStatusCodeFromActivity(activity, out var status);
        if (validConversion)
        {
            var spanStatus = GrpcTagHelper.ResolveSpanStatusForGrpcStatusCodeOnClient(status);
            if (activity.Status == ActivityStatusCode.Unset)
            {
                activity.SetStatus(spanStatus);
            }

            var grpcStatusName = GrpcTagHelper.GetGrpcStatusCodeName(status);
            activity.SetTag(SemanticConventions.AttributeRpcStatusCode, grpcStatusName);

            // error.type is conditionally required when the operation failed. For gRPC client
            // spans all status codes other than OK are considered errors, and error.type is set
            // to the status code name.
            // See https://github.com/open-telemetry/semantic-conventions/blob/v1.45.0/docs/rpc/grpc.md
            if (spanStatus == ActivityStatusCode.Error)
            {
                activity.SetTag(SemanticConventions.AttributeErrorType, grpcStatusName);
            }
        }

        // Remove the grpc.status_code tag added by the gRPC .NET library
        activity.SetTag(GrpcTagHelper.GrpcStatusCodeTagName, null);

        // The DNS resolver or a "host" call metadata entry sets the Host header, and the grpc scheme
        // has no default port, so an explicit 80 or 443 is kept.
        if (TryFetchRequest(payload, out var request) &&
            request.Headers.Host is { } host &&
            Uri.TryCreate($"grpc://{host}", UriKind.Absolute, out var hostUri))
        {
            activity.SetTag(SemanticConventions.AttributeServerAddress, GetHostWithoutBrackets(hostUri));
            activity.SetTag(SemanticConventions.AttributeServerPort, hostUri.IsDefaultPort ? null : PortTelemetryHelper.GetBoxedPort(hostUri.Port, cacheValue: true));
        }

        if (TryFetchResponse(payload, out var response))
        {
            if (response.RequestMessage?.RequestUri is { } requestUri)
            {
                if (IsIPAddress(requestUri))
                {
                    activity.SetTag(SemanticConventions.AttributeNetworkPeerAddress, requestUri.Host);
                    activity.SetTag(SemanticConventions.AttributeNetworkPeerPort, PortTelemetryHelper.GetBoxedPort(requestUri.Port, cacheValue: true));
                }
            }

            if (this.options.EnrichWithHttpResponseMessage is { } enrich)
            {
                try
                {
                    enrich(activity, response);
                }
                catch (Exception ex)
                {
                    GrpcInstrumentationEventSource.Log.EnrichmentException(ex);
                }
            }
        }

        // See https://github.com/grpc/grpc-dotnet/blob/ff1a07b90c498f259e6d9f4a50cdad7c89ecd3c0/src/Grpc.Net.Client/Internal/GrpcCall.cs#L1180-L1183
        // this makes sure that top-level properties on the payload object are always preserved.
#if NET
        [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The event source guarantees that top level properties are preserved")]
#endif
        static bool TryFetchResponse(object? payload, [NotNullWhen(true)] out HttpResponseMessage? response)
        {
            return StopResponseFetcher.TryFetch(payload, out response) && response != null;
        }

#if NET
        [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The event source guarantees that top level properties are preserved")]
#endif
        static bool TryFetchRequest(object? payload, [NotNullWhen(true)] out HttpRequestMessage? request)
        {
            return StopRequestFetcher.TryFetch(payload, out request) && request != null;
        }
    }

    internal static bool IsIPAddress(Uri uri)
        => uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6;

    internal static string GetGrpcMethodWithoutLeadingSlash(string grpcMethod)
    {
#if NET
        if (CachedGrpcMethods.TryGetValue(grpcMethod, out var methodWithoutLeadingSlash))
        {
            return methodWithoutLeadingSlash;
        }

        methodWithoutLeadingSlash = GrpcTagHelper.RemoveLeadingSlash(grpcMethod);

        if (TryReserveCachedGrpcMethodSlot() &&
            !CachedGrpcMethods.TryAdd(grpcMethod, methodWithoutLeadingSlash))
        {
            // Another thread added the same method first, so release the slot
            Interlocked.Decrement(ref cachedGrpcMethodsAdded);
        }

        return methodWithoutLeadingSlash;
#else
        return GrpcTagHelper.RemoveLeadingSlash(grpcMethod);
#endif
    }

    private static string GetHostWithoutBrackets(Uri uri)
        => uri.HostNameType == UriHostNameType.IPv6 ? uri.Host.Substring(1, uri.Host.Length - 2) : uri.Host;

#if NET
    private static bool TryReserveCachedGrpcMethodSlot()
    {
        var added = Volatile.Read(ref cachedGrpcMethodsAdded);

        while (added < MaxCachedGrpcMethods)
        {
            var current = Interlocked.CompareExchange(ref cachedGrpcMethodsAdded, added + 1, added);

            if (current == added)
            {
                return true;
            }

            added = current;
        }

        return false;
    }
#endif
}

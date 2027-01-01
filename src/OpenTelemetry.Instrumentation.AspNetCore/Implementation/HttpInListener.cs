// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Http;
#if NET
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
#endif
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Internal;
using OpenTelemetry.Trace;
using ActivitySourceFactory = OpenTelemetry.Trace.ActivitySourceFactory;

namespace OpenTelemetry.Instrumentation.AspNetCore.Implementation;

internal class HttpInListener : ListenerHandler
{
    internal const string ActivityOperationName = "Microsoft.AspNetCore.Hosting.HttpRequestIn";
    internal const string OnStartEvent = "Microsoft.AspNetCore.Hosting.HttpRequestIn.Start";
    internal const string OnStopEvent = "Microsoft.AspNetCore.Hosting.HttpRequestIn.Stop";
    internal const string OnUnhandledHostingExceptionEvent = "Microsoft.AspNetCore.Hosting.UnhandledException";
    internal const string OnUnHandledDiagnosticsExceptionEvent = "Microsoft.AspNetCore.Diagnostics.UnhandledException";

    // https://github.com/dotnet/aspnetcore/blob/8d6554e655b64da75b71e0e20d6db54a3ba8d2fb/src/Hosting/Hosting/src/GenericHost/GenericWebHostBuilder.cs#L85
    internal const string AspNetCoreActivitySourceName = "Microsoft.AspNetCore";

    internal static readonly ActivitySource ActivitySource = ActivitySourceFactory.Create<HttpInListener>(AspNetCoreInstrumentation.SemanticConventionsVersion);
    internal static readonly bool Net7OrGreater = Environment.Version.Major >= 7;
    internal static readonly bool Net10OrGreater = Environment.Version.Major >= 10;
    internal static readonly bool Net11OrGreater = Environment.Version.Major >= 11;

    private const string DiagnosticSourceName = "Microsoft.AspNetCore";
    private const string CreatedByInstrumentationPropertyName = "OpenTelemetry.AspNetCore.CreatedByInstrumentation";
    private const string FrameworkActivityPropertyName = "OpenTelemetry.AspNetCore.FrameworkActivity";

    // The gRPC .NET library adds these tags to the Activity created by ASP.NET Core
    // (and not necessarily to Activity.Current). When the instrumentation creates a
    // sibling Activity these tags must be copied from the original (framework) Activity.
    // See https://github.com/open-telemetry/opentelemetry-dotnet-contrib/issues/1778
    private static readonly string[] GrpcSourceTagNames =
    [
        GrpcTagHelper.GrpcMethodTagName,
        GrpcTagHelper.GrpcStatusCodeTagName,
        GrpcTagHelper.GrpcStatusTagName,
        GrpcTagHelper.GrpcTargetTagName,
    ];

    private static readonly Func<HttpRequest, string, IEnumerable<string>> HttpRequestHeaderValuesGetter = (request, name) =>
    {
        if (request.Headers.TryGetValue(name, out var value))
        {
            // This causes allocation as the `StringValues` struct has to be casted to an `IEnumerable<string>` object.
            return value;
        }

        return [];
    };

    private static readonly PropertyFetcher<Exception> ExceptionPropertyFetcher = new("Exception");
    private static readonly object CreatedByInstrumentationMarker = new();

    private readonly AspNetCoreTraceInstrumentationOptions options;
    private readonly bool nativeAspNetCoreOpenTelemetryEnabled;

    public HttpInListener(AspNetCoreTraceInstrumentationOptions options)
        : base(DiagnosticSourceName)
    {
        Guard.ThrowIfNull(options);

        this.options = options;
        this.nativeAspNetCoreOpenTelemetryEnabled = AspNetCoreHasNativeOpenTelemetryTags();
    }

    public override void OnEventWritten(string name, object? payload)
    {
        var activity = Activity.Current!;

        switch (name)
        {
            case OnStartEvent:
                this.OnStartActivity(activity, payload);
                break;

            case OnStopEvent:
                this.OnStopActivity(activity, payload);
                break;

            case OnUnhandledHostingExceptionEvent:
            case OnUnHandledDiagnosticsExceptionEvent:
                this.OnException(activity, payload);
                break;

            default:
                break;
        }
    }

    public void OnStartActivity(Activity activity, object? payload)
    {
        // The overall flow of what AspNetCore library does is as below:
        // Activity.Start()
        // DiagnosticSource.WriteEvent("Start", payload)
        // DiagnosticSource.WriteEvent("Stop", payload)
        // Activity.Stop()

        // This method is in the WriteEvent("Start", payload) path.
        // By this time, samplers have already run and
        // activity.IsAllDataRequested populated accordingly.

        if (payload is not HttpContext context)
        {
            AspNetCoreInstrumentationEventSource.Log.NullPayload(nameof(HttpInListener), nameof(this.OnStartActivity), activity.OperationName);
            return;
        }

        // Tracks whether the instrumentation created a sibling Activity. When it does,
        // ASP.NET Core 11+ writes its native OpenTelemetry tags to the framework Activity
        // (which is no longer sampled) rather than to the exported sibling, so the
        // instrumentation must set those tags itself instead of deferring to the framework.
        var createdSibling = false;

        // The method-based display name, when the HTTP method was normalized while collecting the request tags.
        string? displayName = null;

        // Ensure context extraction irrespective of sampling decision
        var request = context.Request;
        var textMapPropagator = Propagators.DefaultTextMapPropagator;
        PropagationContext ctx = default;
        if (textMapPropagator is not TraceContextPropagator)
        {
            ctx = textMapPropagator.Extract(default, request, HttpRequestHeaderValuesGetter);
            if (ctx.ActivityContext.IsValid()
#if NET
                && !this.options.EnableNewRootSpan
#endif
                && !((ctx.ActivityContext.TraceId == activity.TraceId)
                    && (ctx.ActivityContext.SpanId == activity.ParentSpanId)
                    && (ctx.ActivityContext.TraceState == activity.TraceStateString)))
            {
                // Create a new activity with its parent set from the extracted context.
                // This makes the new activity as a "sibling" of the activity created by
                // Asp.Net Core.
                Activity? newOne;
                var tags = this.GetRequestTags(request, createdSibling: true, out displayName);
                if (Net7OrGreater)
                {
                    // For NET7.0 onwards activity is created using ActivitySource so,
                    // we will use the source of the activity to create the new one.
                    newOne = activity.Source.CreateActivity(ActivityOperationName, ActivityKind.Server, ctx.ActivityContext, tags);

                    if (newOne is not null)
                    {
                        var tagCount = 0;
                        var tagEnumerator = newOne.EnumerateTagObjects();
                        while (tagEnumerator.MoveNext())
                        {
                            tagCount++;
                        }

                        // The runtime keeps the creation tags on a dropped activity, and appends
                        // sampler attributes after them even when the key is already there.
                        if (!newOne.IsAllDataRequested || tagCount > tags.Count)
                        {
                            for (var i = 0; i < tags.Count; i++)
                            {
                                var tag = tags[i];
                                newOne.SetTag(tag.Key, null);

                                if (newOne.IsAllDataRequested)
                                {
                                    newOne.SetTag(tag.Key, tag.Value);
                                }
                            }
                        }
                    }
                }
                else
                {
#pragma warning disable CA2000
                    newOne = new Activity(ActivityOperationName);
#pragma warning restore CA2000
                    newOne.SetParentId(ctx.ActivityContext.TraceId, ctx.ActivityContext.SpanId, ctx.ActivityContext.TraceFlags);

                    for (var i = 0; i < tags.Count; i++)
                    {
                        var tag = tags[i];
                        newOne.SetTag(tag.Key, tag.Value);
                    }
                }

                newOne!.TraceStateString = ctx.ActivityContext.TraceState;

                newOne.SetCustomProperty(CreatedByInstrumentationPropertyName, CreatedByInstrumentationMarker);

                // Keep a reference to the framework Activity. The gRPC .NET library may add
                // its tags to that Activity rather than to Activity.Current, so they need to
                // be copied onto the sibling Activity when it is stopped.
                // See https://github.com/open-telemetry/opentelemetry-dotnet-contrib/issues/1778
                newOne.SetCustomProperty(FrameworkActivityPropertyName, activity);

                // Starting the new activity make it the Activity.Current one.
                newOne.Start();

                // The SDK samples a legacy activity in Start(), where it keeps the tags of a
                // dropped activity and lets sampler attributes replace request values.
                if (!Net7OrGreater)
                {
                    for (var i = 0; i < tags.Count; i++)
                    {
                        var tag = tags[i];
                        newOne.SetTag(tag.Key, newOne.IsAllDataRequested ? tag.Value : null);
                    }
                }

                // Set IsAllDataRequested to false for the activity created by the framework to only export the sibling activity and not the framework activity
                activity.IsAllDataRequested = false;
                activity = newOne;
                createdSibling = true;
            }

            // Assigning Baggage.Current allocates a holder when one does not already exist, so avoid
            // the assignment on the common path where both the incoming and ambient baggage are empty.
            // Existing ambient baggage must still be cleared to prevent it leaking into this request.
            var baggage = ctx.Baggage;
            if (baggage.Count > 0 || Baggage.Current.Count > 0)
            {
                Baggage.Current = baggage;
            }
        }
#if NET
        else if (this.options.EnableNewRootSpan)
        {
            // Extracted for the new root span only, Baggage.Current is left as it is.
            ctx = textMapPropagator.Extract(default, request, HttpRequestHeaderValuesGetter);
        }
#endif

#if NET
        if (this.options.EnableNewRootSpan && (activity.ParentId is not null || ctx.ActivityContext.IsValid()))
        {
            var linkContext = ctx.ActivityContext.IsValid()
                ? ctx.ActivityContext
                : ActivityContext.TryParse(activity.ParentId, activity.TraceStateString, activity.HasRemoteParent, out var parentContext) ? parentContext : default;

            // A default parent context adopts Activity.Current, so it must be cleared to start a root.
            Activity.Current = null;

            var root = activity.Source.CreateActivity(
                ActivityOperationName,
                ActivityKind.Server,
                default(ActivityContext),
                this.GetRequestTags(request, createdSibling: true, out displayName),
                links: linkContext.IsValid() ? [new ActivityLink(linkContext)] : null);

            if (root is null)
            {
                Activity.Current = activity;
            }
            else
            {
                foreach (var item in activity.Baggage.Reverse())
                {
                    root.AddBaggage(item.Key, item.Value);
                }

                root.SetCustomProperty(CreatedByInstrumentationPropertyName, CreatedByInstrumentationMarker);
                root.SetCustomProperty(FrameworkActivityPropertyName, activity);
                root.Start();

                activity.IsAllDataRequested = false;
                activity = root;
                createdSibling = true;
            }
        }
#endif

        // enrich Activity from payload only if sampling decision
        // is favorable.
        if (activity.IsAllDataRequested)
        {
            if (this.options.Filter is { } filter)
            {
                try
                {
                    if (!filter(context))
                    {
                        AspNetCoreInstrumentationEventSource.Log.RequestIsFilteredOut(nameof(HttpInListener), nameof(this.OnStartActivity), activity.OperationName);
                        DisableActivity(activity);
                        return;
                    }
                }
                catch (Exception ex)
                {
                    AspNetCoreInstrumentationEventSource.Log.RequestFilterException(nameof(HttpInListener), nameof(this.OnStartActivity), activity.OperationName, ex);
                    DisableActivity(activity);
                    return;
                }

                static void DisableActivity(Activity activity)
                {
                    activity.IsAllDataRequested = false;
                    activity.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
                }
            }

            if (!Net7OrGreater)
            {
                ActivityInstrumentationHelper.SetActivitySourceProperty(activity, ActivitySource);
                ActivityInstrumentationHelper.SetKindProperty(activity, ActivityKind.Server);
            }

            // The sibling and the root were created with these tags.
            if (!createdSibling)
            {
                var tags = this.GetRequestTags(request, createdSibling: false, out displayName);

                // Indexed, as foreach over a TagList boxes its enumerator.
                for (var i = 0; i < tags.Count; i++)
                {
                    var tag = tags[i];
                    activity.SetTag(tag.Key, tag.Value);
                }
            }

            // ASP.NET Core sets the route-based display name natively from .NET 11, so only set the
            // (method-based) display name ourselves when the framework will not. On earlier versions
            // (and when a sibling Activity is created) the framework's display name is not used, so it
            // must still be set here. It must also be set when the user supplied a custom set of known
            // methods via OTEL_INSTRUMENTATION_HTTP_KNOWN_METHODS, as the framework does not honour that
            // and the normalized method may differ. See https://github.com/dotnet/aspnetcore/issues/65873.
            // Whenever http.request.method is set the display name is also set, so when the method was
            // normalized to set the tag the display name derived from it is reused rather than normalizing again.
            if (displayName is not null)
            {
                activity.DisplayName = displayName;
            }
            else if (!Net11OrGreater || !this.nativeAspNetCoreOpenTelemetryEnabled || createdSibling || TelemetryHelper.RequestDataHelper.HasCustomKnownMethods)
            {
                TelemetryHelper.RequestDataHelper.SetActivityDisplayName(activity, request.Method);
            }

            activity.SetTag(SemanticConventions.AttributeNetworkProtocolVersion, RequestDataHelper.GetHttpProtocolVersion(request.Protocol));

            if (this.options.EnrichWithHttpRequest is { } enricher)
            {
                try
                {
                    enricher(activity, request);
                }
                catch (Exception ex)
                {
                    AspNetCoreInstrumentationEventSource.Log.EnrichmentException(nameof(HttpInListener), nameof(this.OnStartActivity), activity.OperationName, ex);
                }
            }
        }
    }

    public void OnStopActivity(Activity activity, object? payload)
    {
        if (activity.IsAllDataRequested)
        {
            if (payload is not HttpContext context)
            {
                AspNetCoreInstrumentationEventSource.Log.NullPayload(nameof(HttpInListener), nameof(this.OnStopActivity), activity.OperationName);
                return;
            }

            var response = context.Response;
            var statusCodeSet = false;

            // When the instrumentation created a sibling Activity, ASP.NET Core 11+ wrote its
            // native tags (route, display name, status code) to the unsampled framework Activity,
            // so the instrumentation must set them on the exported sibling instead.
            var createdSibling = ReferenceEquals(activity.GetCustomProperty(CreatedByInstrumentationPropertyName), CreatedByInstrumentationMarker);

            if (!Net11OrGreater || !this.nativeAspNetCoreOpenTelemetryEnabled || createdSibling)
            {
#if NET
                var routePattern = context.GetHttpRoute();
                if (!string.IsNullOrEmpty(routePattern))
                {
                    TelemetryHelper.RequestDataHelper.SetActivityDisplayName(activity, context.Request.Method, routePattern);
                    activity.SetTag(SemanticConventions.AttributeHttpRoute, routePattern);
                }
#endif

                activity.SetTag(SemanticConventions.AttributeHttpResponseStatusCode, TelemetryHelper.GetBoxedStatusCode(response.StatusCode));
                statusCodeSet = true;

                if (activity.Status == ActivityStatusCode.Unset)
                {
                    activity.SetStatus(SpanHelper.ResolveActivityStatusForHttpStatusCode(activity.Kind, response.StatusCode));
                }

                // See https://github.com/open-telemetry/semantic-conventions/blob/v1.40.0/docs/http/http-spans.md#http-server-span.
                // If an exception was observed, error.type has already been set to its type.
                if (SpanHelper.ResolveActivityStatusForHttpStatusCode(activity.Kind, response.StatusCode) == ActivityStatusCode.Error &&
                    activity.GetTagItem(SemanticConventions.AttributeErrorType) is null)
                {
                    activity.SetTag(SemanticConventions.AttributeErrorType, TelemetryHelper.GetStatusCodeString(response.StatusCode));
                }
            }

            // If the instrumentation created a sibling Activity, the gRPC .NET library may
            // have added its grpc.* tags to the original (framework) Activity instead of to
            // the sibling Activity that is exported. Copy them across so that gRPC requests
            // are handled the same regardless of whether a sibling Activity was created.
            // See https://github.com/open-telemetry/opentelemetry-dotnet-contrib/issues/1778
            CopyGrpcTagsFromFrameworkActivity(activity);

            if (this.options.EnableGrpcAspNetCoreSupport && IsGrpcRequest(activity, out var grpcMethod))
            {
                // Single pass over the tag collection to retrieve both gRPC tags,
                // avoiding separate GetTagValue iterations.
                var grpcStatusCode = -1;
                var hasGrpcStatusCode = false;

                var tagEnumerator = activity.EnumerateTagObjects();
                while (tagEnumerator.MoveNext())
                {
                    ref readonly var tag = ref tagEnumerator.Current;
                    if (grpcMethod is null && tag.Key == GrpcTagHelper.GrpcMethodTagName)
                    {
                        grpcMethod = tag.Value as string;
                    }
                    else if (!hasGrpcStatusCode && tag.Key == GrpcTagHelper.GrpcStatusCodeTagName)
                    {
                        hasGrpcStatusCode = int.TryParse(tag.Value as string, NumberStyles.None, CultureInfo.InvariantCulture, out grpcStatusCode);
                    }

                    if (grpcMethod is not null && hasGrpcStatusCode)
                    {
                        break;
                    }
                }

                if (grpcMethod is { Length: > 0 })
                {
                    if (!statusCodeSet)
                    {
                        activity.SetTag(SemanticConventions.AttributeHttpResponseStatusCode, TelemetryHelper.GetBoxedStatusCode(response.StatusCode));
                    }

#if NET
                    // grpc.method keeps a trailing '/' and any route group prefix, so prefer the literal route segments.
                    if (GetGrpcMethodFromRoutePattern(context) is { } routeMethod)
                    {
                        var requestedMethod = GetGrpcMethodPath(grpcMethod.AsSpan()).TrimEnd('/');
                        grpcMethod = routeMethod;
                        if (!requestedMethod.IsEmpty && !requestedMethod.SequenceEqual(grpcMethod.AsSpan()))
                        {
                            activity.SetTag(SemanticConventions.AttributeRpcMethodOriginal, requestedMethod.ToString());
                        }
                    }
#endif

                    GrpcTagHelper.SetGrpcMethodAndDisplayNameFromActivity(activity, grpcMethod);
                    AddGrpcAttributes(
                        activity,
                        context,
                        grpcStatusCode,
                        hasGrpcStatusCode);
                }
            }
#if NET
            else if (this.options.EnableGrpcAspNetCoreSupport &&
                TryGetGrpcStatusCodeOfUnimplementedMethod(context, out var grpcStatusCode))
            {
                // Grpc.AspNetCore.Server answers a call to a method or service that it does not
                // implement from this route, and does not add a grpc.method tag.
                if (!statusCodeSet)
                {
                    activity.SetTag(SemanticConventions.AttributeHttpResponseStatusCode, TelemetryHelper.GetBoxedStatusCode(response.StatusCode));
                }

                activity.DisplayName = GrpcTagHelper.RpcSystemGrpc;
                activity.SetTag(SemanticConventions.AttributeRpcMethod, GrpcTagHelper.RpcMethodOther);

                // UsePathBase and Map restore their prefix to Request.Path, so keep the two route segments.
                activity.SetTag(
                    SemanticConventions.AttributeRpcMethodOriginal,
                    GetGrpcMethodPath(context.Request.Path.Value.AsSpan()).ToString());
                AddGrpcAttributes(activity, context, grpcStatusCode, validStatusCode: true);
            }
#endif

            if (activity.Status == ActivityStatusCode.Unset)
            {
                activity.SetStatus(SpanHelper.ResolveActivityStatusForHttpStatusCode(activity.Kind, response.StatusCode));
            }

            if (this.options.EnrichWithHttpResponse is { } enricher)
            {
                try
                {
                    enricher(activity, response);
                }
                catch (Exception ex)
                {
                    AspNetCoreInstrumentationEventSource.Log.EnrichmentException(nameof(HttpInListener), nameof(this.OnStopActivity), activity.OperationName, ex);
                }
            }
        }

        if (ReferenceEquals(activity.GetCustomProperty(CreatedByInstrumentationPropertyName), CreatedByInstrumentationMarker))
        {
            // If instrumentation started a new Activity, it must
            // be stopped here.
            activity.Stop();

#if NET
            if (this.options.EnableNewRootSpan)
            {
                Activity.Current = activity.GetCustomProperty(FrameworkActivityPropertyName) as Activity;
            }
#endif
        }
    }

    public void OnException(Activity activity, object? payload)
    {
        if (activity.IsAllDataRequested)
        {
            // We need to use reflection here as the payload type is not a defined public type.
            if (!TryFetchException(payload, out var exc))
            {
                AspNetCoreInstrumentationEventSource.Log.NullPayload(nameof(HttpInListener), nameof(this.OnException), activity.OperationName);
                return;
            }

            activity.SetTag(SemanticConventions.AttributeErrorType, exc.GetType().FullName);

            if (this.options.RecordException)
            {
                activity.AddException(exc);
            }

            activity.SetStatus(ActivityStatusCode.Error);

            if (this.options.EnrichWithException is { } enricher)
            {
                try
                {
                    enricher(activity, exc);
                }
                catch (Exception ex)
                {
                    AspNetCoreInstrumentationEventSource.Log.EnrichmentException(nameof(HttpInListener), nameof(this.OnException), activity.OperationName, ex);
                }
            }
        }

        // See https://github.com/dotnet/aspnetcore/blob/690d78279e940d267669f825aa6627b0d731f64c/src/Hosting/Hosting/src/Internal/HostingApplicationDiagnostics.cs#L252
        // and https://github.com/dotnet/aspnetcore/blob/690d78279e940d267669f825aa6627b0d731f64c/src/Middleware/Diagnostics/src/DeveloperExceptionPage/DeveloperExceptionPageMiddlewareImpl.cs#L174
        // this makes sure that top-level properties on the payload object are always preserved.
#if NET
        [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The event source guarantees that top level properties are preserved")]
#endif
        static bool TryFetchException(object? payload, [NotNullWhen(true)] out Exception? exc)
        {
            return ExceptionPropertyFetcher.TryFetch(payload, out exc) && exc != null;
        }
    }

#if NET
    internal static string? GetGrpcMethodFromRoutePattern(HttpContext context)
    {
        if ((context.GetEndpoint() as RouteEndpoint)?.RoutePattern.PathSegments is
            [.., { Parts: [RoutePatternLiteralPart service] }, { Parts: [RoutePatternLiteralPart method] }])
        {
            return $"{service.Content}/{method.Content}";
        }

        return null;
    }

    internal static bool TryGetGrpcStatusCodeOfUnimplementedMethod(HttpContext context, out int grpcStatusCode)
        => int.TryParse(
                context.Response.Headers.GrpcStatus,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out grpcStatusCode) &&
            context.Request.RouteValues.ContainsKey("unimplementedMethod") &&
            (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.GetParameter("unimplementedMethod")?.ParameterPolicies is [{ Content: "grpcunimplemented" }];

    private static ReadOnlySpan<char> GetGrpcMethodPath(ReadOnlySpan<char> path)
    {
        var methodSeparator = path.TrimEnd('/').LastIndexOf('/');
        var serviceStart = path[..Math.Max(methodSeparator, 0)].LastIndexOf('/') + 1;
        var methodPath = path[serviceStart..];
        return methodPath is ['/', ..] ? methodPath[1..] : methodPath;
    }
#endif

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddGrpcAttributes(
        Activity activity,
        HttpContext context,
        int grpcStatusCode,
        bool validStatusCode)
    {
        // See the specs for semantic conventions.
        // https://github.com/open-telemetry/semantic-conventions/blob/v1.45.0/docs/rpc/rpc-spans.md
        GrpcTagHelper.SetGrpcSystemName(activity);

        if (context.Connection.RemoteIpAddress != null)
        {
            activity.SetTag(SemanticConventions.AttributeNetworkPeerAddress, context.Connection.RemoteIpAddress.ToString());
        }

        // Intentionally not caching the port value here: this is the client's ephemeral
        // TCP source port, which is different on essentially every connection.
        activity.SetTag(SemanticConventions.AttributeNetworkPeerPort, PortTelemetryHelper.GetBoxedPort(context.Connection.RemotePort));

        var spanStatus = ActivityStatusCode.Unset;
        if (validStatusCode)
        {
            spanStatus = GrpcTagHelper.ResolveSpanStatusForGrpcStatusCodeOnServer(grpcStatusCode);
            activity.SetStatus(spanStatus);
        }

        // The grpc.method tag has now been mapped to rpc.method, so the source tag can be removed.
        // See https://github.com/open-telemetry/semantic-conventions/blob/v1.45.0/docs/non-normative/compatibility/grpc.md#attribute-mapping
        activity.SetTag(GrpcTagHelper.GrpcMethodTagName, null);
        activity.SetTag(GrpcTagHelper.GrpcTargetTagName, null);

        if (validStatusCode)
        {
            // rpc.status_code is the string representation of the gRPC status code, e.g. "OK".
            var grpcStatusName = GrpcTagHelper.GetGrpcStatusCodeName(grpcStatusCode);
            activity.SetTag(SemanticConventions.AttributeRpcStatusCode, grpcStatusName);

            // The grpc.status/grpc.status_code tags have now been mapped to rpc.status_code, so they can be removed.
            // The source tags are only removed once mapped so that an unrecognized status code is not silently dropped.
            activity.SetTag(GrpcTagHelper.GrpcStatusTagName, null);
            activity.SetTag(GrpcTagHelper.GrpcStatusCodeTagName, null);

            // error.type is conditionally required when the operation failed; for gRPC it is set to the status code.
            if (spanStatus == ActivityStatusCode.Error)
            {
                activity.SetTag(SemanticConventions.AttributeErrorType, grpcStatusName);
            }
        }
    }

    private static bool AspNetCoreHasNativeOpenTelemetryTags()
    {
        bool? suppressed = null;

        // ASP.NET Core 10 added a feature switch to specify whether to suppress OpenTelemetry
        // tags being added natively by default, so we can take an optimal path if the user has
        // not explicitly opted-out of suppressing the OpenTelemetry data.
        if (AppContext.TryGetSwitch("Microsoft.AspNetCore.Hosting.SuppressActivityOpenTelemetryData", out var configuredValue))
        {
            suppressed = configuredValue;
        }

        if (suppressed is { } suppressedValue)
        {
            return !suppressedValue;
        }

        // In ASP.NET Core 8 and 9 the feature switch does not exist and there are no native OpenTelemetry tags.
        // In ASP.NET Core 10 OpenTelemetry tags are suppressed by default,
        // see https://github.com/dotnet/aspnetcore/blob/7387de91234d3ef751fa50b3d1bfede4130213ff/src/Hosting/Hosting/src/Internal/HostingApplicationDiagnostics.cs#L59-L67.
        // In ASP.NET Core 11+ OpenTelemetry tags are emitted by default,
        // see https://github.com/dotnet/aspnetcore/blob/655f41d52f2fc75992eac41496b8e9cc119e1b54/src/Hosting/Hosting/src/Internal/HostingApplicationDiagnostics.cs#L59-L67.
        return Net11OrGreater;
    }

    private static void CopyGrpcTagsFromFrameworkActivity(Activity activity)
    {
        // Only sibling activities created by the instrumentation have this property set.
        if (activity.GetCustomProperty(FrameworkActivityPropertyName) is not Activity frameworkActivity)
        {
            return;
        }

        foreach (var tagName in GrpcSourceTagNames)
        {
            if (frameworkActivity.GetTagValue(tagName) is { } value)
            {
                activity.SetTag(tagName, value);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsGrpcRequest(Activity activity, [NotNullWhen(true)] out string? grpcMethod)
    {
        // gRPC-Web (https://learn.microsoft.com/aspnet/core/grpc/grpcweb) allows ASP.NET Core
        // to support using gRPC from clients that do not support HTTP/2 or HTTP/3, so we
        // can't just look at the HTTP protocol version to attempt to shortcut the test.
        grpcMethod = GrpcTagHelper.GetGrpcMethodFromActivity(activity);
        return !string.IsNullOrEmpty(grpcMethod);
    }

    /// <summary>
    /// Gets the tags to set on the server span for the specified request.
    /// </summary>
    /// <param name="request">The incoming request.</param>
    /// <param name="createdSibling">Whether the instrumentation created a sibling <see cref="Activity"/>.</param>
    /// <param name="displayName">
    /// When this method returns, contains the method-based display name for the span if the
    /// <c>http.request.method</c> tag was added; otherwise, <see langword="null"/>.
    /// </param>
    /// <returns>The tags to set on the span.</returns>
    private TagList GetRequestTags(HttpRequest request, bool createdSibling, out string? displayName)
    {
        var tags = default(TagList);
        displayName = null;

        // When a sibling Activity was created the framework's native tags land on the
        // (now unsampled) framework Activity, so set them here on the exported sibling.
        var setNativeTags = !Net10OrGreater || !this.nativeAspNetCoreOpenTelemetryEnabled || createdSibling;

        // ASP.NET Core sets http.request.method natively from .NET 10, so only set it ourselves when
        // the framework will not, or when a custom set of known methods is in use.
        // Whenever http.request.method is set the display name is also set, so normalize the method only once.
        if (setNativeTags || TelemetryHelper.RequestDataHelper.HasCustomKnownMethods)
        {
            displayName = TelemetryHelper.RequestDataHelper.SetHttpMethodTagAndGetDisplayName(ref tags, request.Method);
        }

        if (setNativeTags)
        {
            // Each access to HttpRequest.Host re-reads and re-parses the Host header, so only read it once
            var host = request.Host;
            if (host.HasValue)
            {
                var server = ServerHostCache.Get(host);

                tags.Add(SemanticConventions.AttributeServerAddress, server.Address);

                if (server.Port is { } port)
                {
                    tags.Add(SemanticConventions.AttributeServerPort, port);
                }
            }

            if (request.Headers.TryGetValue("User-Agent", out var values))
            {
                var userAgent = values.Count > 0 ? values[0] : null;
                if (!string.IsNullOrEmpty(userAgent))
                {
                    tags.Add(SemanticConventions.AttributeUserAgentOriginal, userAgent);
                }
            }

            tags.Add(SemanticConventions.AttributeUrlScheme, request.Scheme);

            // See the spec: https://github.com/open-telemetry/semantic-conventions/blob/v1.40.0/docs/http/http-spans.md
            tags.Add(SemanticConventions.AttributeUrlPath, (request.PathBase.HasValue || request.Path.HasValue) ? (request.PathBase + request.Path).ToString() : "/");
        }

        if (request.QueryString.HasValue)
        {
            var query = request.QueryString.Value.Substring(1);
            if (this.options.DisableUrlQueryRedaction)
            {
                tags.Add(SemanticConventions.AttributeUrlQuery, query);
            }
            else
            {
                // ASP.NET Core 11+ sets url.query natively (https://github.com/dotnet/aspnetcore/pull/68824)
                // but what it redacts is narrower in scope, so overwrite it for backwards compatibility.
                tags.Add(SemanticConventions.AttributeUrlQuery, RedactionHelper.GetRedactedQueryString(query));
            }
        }

        return tags;
    }
}

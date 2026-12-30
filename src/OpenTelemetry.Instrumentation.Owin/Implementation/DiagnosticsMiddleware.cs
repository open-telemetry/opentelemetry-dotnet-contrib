// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Owin;
using OpenTelemetry.Context;
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Instrumentation.Owin.Implementation;
using OpenTelemetry.Internal;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.Owin;

/// <summary>
/// Instruments incoming request with <see cref="Activity"/> and notifies listeners with <see cref="ActivitySource"/>.
/// </summary>
internal sealed class DiagnosticsMiddleware : OwinMiddleware
{
    private const string ContextKey = "__OpenTelemetry.Context__";
    private const string BaggageSlotName = "otel.baggage";

    private static readonly Func<IOwinRequest, string, IEnumerable<string>> OwinRequestHeaderValuesGetter =
        static (request, name) => request.Headers.GetValues(name);

    private static readonly RequestDataHelper RequestDataHelper = new(configureByHttpKnownMethodsEnvironmentalVariable: false);

    /// <summary>
    /// Initializes a new instance of the <see cref="DiagnosticsMiddleware"/> class.
    /// </summary>
    /// <param name="next">An optional pointer to the next component.</param>
    public DiagnosticsMiddleware(OwinMiddleware next)
        : base(next)
    {
    }

    /// <inheritdoc />
    public override async Task Invoke(IOwinContext context)
    {
        long startTimestamp = -1;

        try
        {
            BeginRequest(context);

            if (OwinInstrumentationMetrics.HttpServerDuration.Enabled &&
                !context.Environment.ContainsKey(ContextKey))
            {
                startTimestamp = Stopwatch.GetTimestamp();
            }

            await this.Next.Invoke(context).ConfigureAwait(false);
            RequestEnd(context, null, startTimestamp);
        }
        catch (Exception ex)
        {
            RequestEnd(context, ex, startTimestamp);
            throw;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void BeginRequest(IOwinContext owinContext)
    {
        if (!OwinInstrumentationActivitySource.ActivitySource.HasListeners())
        {
            return;
        }

        var options = OwinInstrumentationActivitySource.Options;

        if (options?.Filter is { } filter)
        {
            try
            {
                if (!filter(owinContext))
                {
                    OwinInstrumentationEventSource.Log.RequestIsFilteredOut();
                    return;
                }
            }
#pragma warning disable CA1031 // Do not catch general exception types
            catch (Exception ex)
#pragma warning restore CA1031 // Do not catch general exception types
            {
                OwinInstrumentationEventSource.Log.RequestFilterException(ex);
                return;
            }
        }

        var textMapPropagator = Propagators.DefaultTextMapPropagator;
        var ctx = textMapPropagator.Extract(default, owinContext.Request, OwinRequestHeaderValuesGetter);

        var activity = OwinInstrumentationActivitySource.ActivitySource.StartActivity(
            OwinInstrumentationActivitySource.IncomingRequestActivityName,
            ActivityKind.Server,
            ctx.ActivityContext);

        if (activity != null)
        {
            owinContext.Environment[ContextKey] = activity;

            if (textMapPropagator is not TraceContextPropagator)
            {
                // Setting Baggage.Current updates the baggage holder of the current execution
                // context in place. A holder that already exists where the host was started is
                // inherited by every request, so remove it to make the assignment below create
                // a holder for this request only. This is done before anything below can throw
                // so that RequestEnd only ever clears the holder of this request. Reading
                // Baggage.Current first ensures that the baggage slot is registered.
                _ = Baggage.Current;
                RuntimeContext.SetValue(BaggageSlotName, null);
                Baggage.Current = ctx.Baggage;
            }

            var request = owinContext.Request;

            // Note: Display name is intentionally set to a low cardinality
            // value because OWIN does not expose any kind of route/template.
            // See: https://github.com/open-telemetry/semantic-conventions/blob/v1.41.0/docs/http/http-spans.md#name
            RequestDataHelper.SetActivityDisplayName(activity, request.Method);

            if (activity.IsAllDataRequested)
            {
                var queryString = options?.DisableUrlQueryRedaction is true
                    ? request.QueryString.Value
                    : RedactionHelper.GetRedactedQueryString(request.QueryString.Value);

                RequestDataHelper.SetHttpMethodTag(activity, request.Method);
                activity.SetTag(SemanticConventions.AttributeServerAddress, request.Uri.Host);
                activity.SetTag(SemanticConventions.AttributeServerPort, PortTelemetryHelper.GetBoxedPort(request.Uri.Port, cacheValue: true));
                activity.SetTag(
                    SemanticConventions.AttributeNetworkProtocolVersion,
                    RequestDataHelper.GetHttpProtocolVersion(request.Protocol));

                activity.SetTag(SemanticConventions.AttributeUrlPath, request.Uri.AbsolutePath);
                activity.SetTag(SemanticConventions.AttributeUrlQuery, queryString);
                activity.SetTag(SemanticConventions.AttributeUrlScheme, owinContext.Request.Scheme);

                if (request.Headers.TryGetValue("User-Agent", out var userAgent) && userAgent.Length > 0)
                {
                    activity.SetTag(SemanticConventions.AttributeUserAgentOriginal, userAgent[0]);
                }

                if (options?.Enrich is { } enrich)
                {
                    try
                    {
                        enrich(
                            activity,
                            OwinEnrichEventType.BeginRequest,
                            owinContext,
                            null);
                    }
#pragma warning disable CA1031 // Do not catch general exception types
                    catch (Exception ex)
#pragma warning restore CA1031 // Do not catch general exception types
                    {
                        OwinInstrumentationEventSource.Log.EnrichmentException(ex);
                    }
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void RequestEnd(IOwinContext owinContext, Exception? exception, long startTimestamp)
    {
        if (owinContext.Environment.TryGetValue(ContextKey, out var context)
            && context is Activity activity)
        {
            if (Activity.Current != activity)
            {
                Activity.Current = activity;
            }

            if (activity.IsAllDataRequested)
            {
                var response = owinContext.Response;
                var options = OwinInstrumentationActivitySource.Options;

                if (exception != null)
                {
                    activity.SetStatus(ActivityStatusCode.Error);

                    if (options?.RecordException == true)
                    {
                        activity.AddException(exception);
                    }
                }
                else if (activity.Status == ActivityStatusCode.Unset)
                {
                    activity.SetStatus(SpanHelper.ResolveActivityStatusForHttpStatusCode(activity.Kind, response.StatusCode));
                }

                activity.SetTag(SemanticConventions.AttributeHttpResponseStatusCode, response.StatusCode);

                if (options?.Enrich is { } enrich)
                {
                    try
                    {
                        enrich(
                            activity,
                            OwinEnrichEventType.EndRequest,
                            owinContext,
                            exception);
                    }
#pragma warning disable CA1031 // Do not catch general exception types
                    catch (Exception ex)
#pragma warning restore CA1031 // Do not catch general exception types
                    {
                        OwinInstrumentationEventSource.Log.EnrichmentException(ex);
                    }
                }
            }

            activity.Stop();

            if (OwinInstrumentationMetrics.HttpServerDuration.Enabled)
            {
                RecordDuration(activity.Duration, owinContext, exception);
            }

            if (Propagators.DefaultTextMapPropagator is not TraceContextPropagator)
            {
                Baggage.Current = default;
            }
        }
        else if (OwinInstrumentationMetrics.HttpServerDuration.Enabled)
        {
            var duration = Stopwatch.GetElapsedTime(startTimestamp);
            RecordDuration(duration, owinContext, exception);
        }

        static void RecordDuration(TimeSpan duration, IOwinContext owinContext, Exception? exception)
        {
            var tagList = default(TagList);

            var normalizedMethod = RequestDataHelper.GetNormalizedHttpMethod(owinContext.Request.Method);
            tagList.Add(SemanticConventions.AttributeHttpRequestMethod, normalizedMethod);

            tagList.Add(SemanticConventions.AttributeUrlScheme, owinContext.Request.Scheme);
            tagList.Add(SemanticConventions.AttributeHttpResponseStatusCode, owinContext.Response.StatusCode);

            if (exception is not null)
            {
                tagList.Add(SemanticConventions.AttributeErrorType, exception.GetType().FullName);
            }

            OwinInstrumentationMetrics.HttpServerDuration.Record(duration.TotalSeconds, in tagList);
        }
    }
}

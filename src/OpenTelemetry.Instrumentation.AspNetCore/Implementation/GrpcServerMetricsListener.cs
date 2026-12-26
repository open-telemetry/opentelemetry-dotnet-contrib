// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

#if NET
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.AspNetCore.Implementation;

internal sealed class GrpcServerMetricsListener : ListenerHandler
{
    internal static readonly Meter Meter = MeterFactory.Create<GrpcServerMetricsListener>(AspNetCoreInstrumentation.SemanticConventionsVersion);

    internal static readonly InstrumentationHandleManager HandleManager = new();

    private static readonly Histogram<double> RpcServerCallDuration = Meter.CreateHistogram(
        "rpc.server.call.duration",
        unit: "s",
        description: "Measures the duration of an incoming gRPC call.",
        advice: new InstrumentAdvice<double>
        {
            HistogramBucketBoundaries =
            [
                0, 0.00001, 0.00005, 0.0001, 0.0003, 0.0006, 0.0008, 0.001, 0.002, 0.003, 0.004, 0.005, 0.006, 0.008, 0.01, 0.013, 0.016, 0.02, 0.025, 0.03, 0.04,
                0.05, 0.065, 0.08, 0.1, 0.13, 0.16, 0.2, 0.25, 0.3, 0.4, 0.5, 0.65, 0.8, 1, 2, 5, 10, 20, 50, 100,
            ],
        });

    // ASP.NET Core writes the Stop event only when the Start event is enabled.
    private static readonly DiagnosticSourceSubscriber Subscriber = new(
        new GrpcServerMetricsListener("Microsoft.AspNetCore"),
        static (eventName, _, _) => HandleManager.MetricHandles > 0 &&
            eventName is HttpInListener.ActivityOperationName or HttpInListener.OnStartEvent or HttpInListener.OnStopEvent,
        AspNetCoreInstrumentationEventSource.Log.UnknownErrorProcessingEvent);

    static GrpcServerMetricsListener()
    {
        Subscriber.Subscribe();
    }

    internal GrpcServerMetricsListener(string name)
        : base(name)
    {
    }

    public override void OnEventWritten(string name, object? payload)
    {
        // grpc-dotnet tags the hosting Activity, which is not Activity.Current when a sibling or new root span exists.
        if (HandleManager.MetricHandles == 0 ||
            name != HttpInListener.OnStopEvent ||
            payload is not HttpContext context ||
            context.Features.Get<IHttpActivityFeature>()?.Activity is not { } activity)
        {
            return;
        }

        string? grpcMethod = null;
        string? grpcStatusCode = null;
        string? rpcMethod = null;
        string? rpcStatusCode = null;
        string? rpcSystemName = null;

        var tagEnumerator = activity.EnumerateTagObjects();
        while (tagEnumerator.MoveNext())
        {
            ref readonly var tag = ref tagEnumerator.Current;
            switch (tag.Key)
            {
                case GrpcTagHelper.GrpcMethodTagName:
                    grpcMethod = tag.Value as string;
                    break;
                case GrpcTagHelper.GrpcStatusCodeTagName:
                    grpcStatusCode = tag.Value as string;
                    break;
                case SemanticConventions.AttributeRpcMethod:
                    rpcMethod = tag.Value as string;
                    break;
                case SemanticConventions.AttributeRpcStatusCode:
                    rpcStatusCode = tag.Value as string;
                    break;
                case SemanticConventions.AttributeRpcSystemName:
                    rpcSystemName = tag.Value as string;
                    break;
                default:
                    break;
            }
        }

        int statusCode;

        if (grpcMethod is { Length: > 0 })
        {
            if (!int.TryParse(grpcStatusCode, NumberStyles.None, CultureInfo.InvariantCulture, out statusCode))
            {
                return;
            }

            rpcMethod = GrpcTagHelper.GetRecognizedGrpcMethod(
                HttpInListener.GetGrpcMethodFromRoutePattern(context) ?? GrpcTagHelper.RemoveLeadingSlash(grpcMethod))
                ?? GrpcTagHelper.RpcMethodOther;
        }
        else if (rpcSystemName == GrpcTagHelper.RpcSystemGrpc && rpcMethod != null && rpcStatusCode != null)
        {
            // HttpInListener ran first and replaced the grpc.* tags with rpc.* tags.
            statusCode = (int)GrpcStatusCanonicalCode.MaxValue;
            while (statusCode >= 0 && GrpcTagHelper.GetGrpcStatusCodeName(statusCode) != rpcStatusCode)
            {
                statusCode--;
            }

            if (statusCode < 0 &&
                !int.TryParse(rpcStatusCode, NumberStyles.None, CultureInfo.InvariantCulture, out statusCode))
            {
                return;
            }
        }
        else if (HttpInListener.TryGetGrpcStatusCodeOfUnimplementedMethod(context, out statusCode))
        {
            rpcMethod = GrpcTagHelper.RpcMethodOther;
        }
        else
        {
            return;
        }

        var statusCodeName = GrpcTagHelper.GetGrpcStatusCodeName(statusCode);

        var tags = new TagList
        {
            { SemanticConventions.AttributeRpcSystemName, GrpcTagHelper.RpcSystemGrpc },
            { SemanticConventions.AttributeRpcMethod, rpcMethod },
            { SemanticConventions.AttributeRpcStatusCode, statusCodeName },
        };

        if (GrpcTagHelper.ResolveSpanStatusForGrpcStatusCodeOnServer(statusCode) == ActivityStatusCode.Error)
        {
            tags.Add(SemanticConventions.AttributeErrorType, statusCodeName);
        }

        RpcServerCallDuration.Record(activity.Duration.TotalSeconds, tags);
    }
}
#endif

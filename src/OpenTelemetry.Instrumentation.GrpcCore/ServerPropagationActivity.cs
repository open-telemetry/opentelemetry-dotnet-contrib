// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;

namespace OpenTelemetry.Instrumentation.GrpcCore;

// The runtime cannot make a remote ActivityContext current directly. Use a
// separate source so the propagation bridge does not notify legacy listeners.
internal static class ServerPropagationActivity
{
    private static readonly ActivitySource Source = Trace.ActivitySourceFactory.Create(
        typeof(ServerPropagationActivity),
        GrpcCoreInstrumentation.SemanticConventionsVersion,
        name: "OpenTelemetry.Instrumentation.GrpcCore.Propagation");

    private static readonly ActivityListener Listener = new()
    {
        ShouldListenTo = static source => ReferenceEquals(source, Source),
        Sample = static (ref _) => ActivitySamplingResult.PropagationData,
    };

    static ServerPropagationActivity()
    {
        ActivitySource.AddActivityListener(Listener);
    }

    public static Activity? Create(ActivityContext parentContext)
    {
        var activity = Source.CreateActivity("grpc", ActivityKind.Internal, parentContext, idFormat: ActivityIdFormat.W3C);
        if (activity is not null)
        {
            activity.IsAllDataRequested = false;
            activity.ActivityTraceFlags = parentContext.TraceFlags;
        }

        return activity;
    }
}

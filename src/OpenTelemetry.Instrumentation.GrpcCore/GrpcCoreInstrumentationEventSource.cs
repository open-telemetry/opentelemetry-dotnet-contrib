// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.Tracing;

namespace OpenTelemetry.Instrumentation.GrpcCore;

/// <summary>
/// EventSource events emitted from the project.
/// </summary>
[EventSource(Name = "OpenTelemetry-Instrumentation-GrpcCore")]
internal sealed class GrpcCoreInstrumentationEventSource : EventSource
{
    public static readonly GrpcCoreInstrumentationEventSource Log = new();

    [Event(1, Message = "The limit of {1} message events was reached for a call to '{0}'. Further message events for the call will not be recorded.", Level = EventLevel.Warning)]
    public void MessageEventLimitExceeded(string method, int limit)
    {
        this.WriteEvent(1, method, limit);
    }

    [Event(2, Message = "The {0} step failed while cleaning up a client call after setup: {1}.", Level = EventLevel.Warning)]
    public void CallHandoffCleanupFailed(string step, string exceptionType)
    {
        this.WriteEvent(2, step, exceptionType);
    }

    [Event(3, Message = "The {0} activity observer failed during RPC completion: {1}.", Level = EventLevel.Warning)]
    public void CompletionObserverFailed(string operation, string exceptionType)
    {
        this.WriteEvent(3, operation, exceptionType);
    }

    [NonEvent]
    public void ReportCompletionObserverFailure(string operation, Exception exception)
    {
        try
        {
            this.CompletionObserverFailed(operation, exception.GetType().Name);
        }
        catch (EventSourceException)
        {
            // Diagnostics may themselves have a throwing listener.
        }
    }
}

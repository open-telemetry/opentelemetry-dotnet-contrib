// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.Tracing;
using OpenTelemetry.Internal;

namespace OpenTelemetry.Instrumentation.AWS.Implementation;

/// <summary>
/// EventSource events emitted from the project.
/// </summary>
[EventSource(Name = "OpenTelemetry-Instrumentation-AWS")]
internal sealed class AWSInstrumentationEventSource : EventSource
{
    public static readonly AWSInstrumentationEventSource Log = new();

    [NonEvent]
    public void FailedToAddDynamoDbAttribute(string operationName, string parameterName, Exception ex)
    {
        if (this.IsEnabled(EventLevel.Warning, (EventKeywords)(-1)))
        {
            this.FailedToAddDynamoDbAttribute(operationName, parameterName, ex.ToInvariantString());
        }
    }

    [Event(1, Message = "Failed to add the DynamoDB attribute for parameter '{1}' of operation '{0}'. Exception: {2}", Level = EventLevel.Warning)]
    public void FailedToAddDynamoDbAttribute(string operationName, string parameterName, string exception)
    {
        this.WriteEvent(1, operationName, parameterName, exception);
    }
}

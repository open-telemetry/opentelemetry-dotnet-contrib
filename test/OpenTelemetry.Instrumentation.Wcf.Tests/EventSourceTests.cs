// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.Tracing;
using OpenTelemetry.Instrumentation.Wcf.Implementation;
using OpenTelemetry.Tests;

namespace OpenTelemetry.Instrumentation.Wcf.Tests;

public class EventSourceTests
{
    [Fact]
    public void EventSourceTests_WcfInstrumentationEventSource() =>
        EventSourceTestHelper.ValidateEventSourceIds<WcfInstrumentationEventSource>();

    [Fact]
    public void EventSource_LogsPropagationAndTimeoutExceptions()
    {
        using var listener = new RecordingEventListener();
        listener.EnableEvents(WcfInstrumentationEventSource.Log, EventLevel.Verbose);

        WcfInstrumentationEventSource.Log.PropagationException(new InvalidOperationException("Propagation failed."));
        WcfInstrumentationEventSource.Log.TelemetryTimeoutException(new TimeoutException("Request timed out."));

        Assert.Contains(7, listener.EventIds);
        Assert.Contains(6, listener.EventIds);
    }

    private sealed class RecordingEventListener : EventListener
    {
        public List<int> EventIds { get; } = [];

        protected override void OnEventWritten(EventWrittenEventArgs eventData)
        {
            this.EventIds.Add(eventData.EventId);
        }
    }
}

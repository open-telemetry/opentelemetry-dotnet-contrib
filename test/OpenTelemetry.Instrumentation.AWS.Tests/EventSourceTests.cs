// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using OpenTelemetry.Instrumentation.AWS.Implementation;
using OpenTelemetry.Tests;

namespace OpenTelemetry.Instrumentation.AWS.Tests;

public class EventSourceTests
{
    [Fact]
    public void EventSourceTests_AWSInstrumentationEventSource() =>
        EventSourceTestHelper.ValidateEventSourceIds<AWSInstrumentationEventSource>();

    [Fact]
    public void EventSourceTests_AWSInstrumentationEventSource_WritesEvents() =>
        EventSourceTestHelper.ExerciseEventSource<AWSInstrumentationEventSource>();
}

// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using Amazon.DynamoDBv2.Model;
using OpenTelemetry.Instrumentation.AWS.Implementation;
using OpenTelemetry.Tests;

namespace OpenTelemetry.Instrumentation.AWS.Tests.Implementation;

public class DynamoDbAttributeHelperTests
{
    [Fact]
    public void SkipsValuesThatCannotBeConverted()
    {
        DynamoDbParameter[] parameters =
        [
            new("Object", DynamoDbValueKind.String),
            new("Object", DynamoDbValueKind.Bool),
            new("Object", DynamoDbValueKind.Long),
            new("Object", DynamoDbValueKind.Double),
            new("Object", DynamoDbValueKind.Count),
            new("Object", DynamoDbValueKind.Keys),
            new("Object", (DynamoDbValueKind)int.MaxValue),
            new("Empty", DynamoDbValueKind.String),
            new("EmptyModel", DynamoDbValueKind.StringArray),
            new("Null.Length", DynamoDbValueKind.Long),
            new("Missing", DynamoDbValueKind.String),
            new("Throws", DynamoDbValueKind.String),
        ];

        using var activity = new Activity("test");

        DynamoDbAttributeHelper.AddAttributes(
            activity,
            new Dictionary<string, DynamoDbParameter[]> { ["Op"] = parameters },
            "Op",
            new Source(),
            parameters.Select(p => p.Name).Distinct().ToDictionary(n => n, n => n));

        Assert.Empty(activity.TagObjects);
    }

    [Fact]
    public void LogsExceptionsToEventSource()
    {
        DynamoDbParameter[] parameters = [new("Throws", DynamoDbValueKind.String)];

        using var listener = new InMemoryEventListener(AWSInstrumentationEventSource.Log);
        using var activity = new Activity("test");

        DynamoDbAttributeHelper.AddAttributes(
            activity,
            new Dictionary<string, DynamoDbParameter[]> { ["ThrowingOp"] = parameters },
            "ThrowingOp",
            new Source(),
            new Dictionary<string, string> { ["Throws"] = "Throws" });

        var logged = Assert.Single(
            listener.Events,
            e => e.EventName == nameof(AWSInstrumentationEventSource.FailedToAddDynamoDbAttribute)
                && Equals(e.Payload?[0], "ThrowingOp"));

        Assert.Equal("Throws", logged.Payload![1]);
        Assert.Contains(nameof(InvalidOperationException), Assert.IsType<string>(logged.Payload[2]), StringComparison.Ordinal);
        Assert.Empty(activity.TagObjects);
    }

    private sealed class Source
    {
        public object Object { get; } = new();

        public string Empty { get; } = string.Empty;

        public ConsumedCapacity EmptyModel { get; } = new();

        public string? Null { get; }

        public string Throws => throw new InvalidOperationException();
    }
}

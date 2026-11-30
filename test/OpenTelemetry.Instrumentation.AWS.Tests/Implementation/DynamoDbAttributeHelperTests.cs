// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using Amazon.DynamoDBv2.Model;
using OpenTelemetry.Instrumentation.AWS.Implementation;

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

    private sealed class Source
    {
        public object Object { get; } = new();

        public string Empty { get; } = string.Empty;

        public ConsumedCapacity EmptyModel { get; } = new();

        public string? Null { get; }

        public string Throws => throw new InvalidOperationException();
    }
}

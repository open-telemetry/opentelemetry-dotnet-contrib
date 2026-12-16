// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

namespace OpenTelemetry.Instrumentation.AWS.Implementation;

/// <summary>
/// A DynamoDB request or response parameter, by property name or one-level property path (for
/// example <c>ProvisionedThroughput.ReadCapacityUnits</c>), and how its value is converted.
/// </summary>
internal readonly struct DynamoDbParameter
{
    public DynamoDbParameter(string name, DynamoDbValueKind kind)
    {
        this.Name = name;
        this.Kind = kind;

        var dot =
#if NET
            name.IndexOf('.', StringComparison.Ordinal);
#else
            name.IndexOf('.');
#endif
        if (dot < 0)
        {
            this.Property = name;
        }
        else
        {
            this.Parent = name.Substring(0, dot);
            this.Property = name.Substring(dot + 1);
        }
    }

    public string Name { get; }

    /// <summary>
    /// Gets the name of the property that holds <see cref="Property"/>, or <see langword="null"/>
    /// if <see cref="Property"/> is read from the request or response itself.
    /// </summary>
    public string? Parent { get; }

    public string Property { get; }

    public DynamoDbValueKind Kind { get; }
}

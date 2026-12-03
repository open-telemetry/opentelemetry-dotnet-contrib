// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using Amazon.Runtime;

namespace OpenTelemetry.Instrumentation.AWS.Implementation;

/// <summary>
/// How a DynamoDB request or response parameter is converted to an attribute value.
/// </summary>
internal enum DynamoDbValueKind
{
    /// <summary>A string, or the value of an SDK <see cref="ConstantClass"/>.</summary>
    String,

    Bool,

    /// <summary>An integer, recorded as a <see cref="long"/>.</summary>
    Long,

    /// <summary>A number, recorded as a <see cref="double"/>.</summary>
    Double,

    /// <summary>A list of strings, or a list of objects each serialized to JSON.</summary>
    StringArray,

    /// <summary>The number of items in a collection.</summary>
    Count,

    /// <summary>The keys of a dictionary.</summary>
    Keys,

    Json,
}

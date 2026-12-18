// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

namespace OpenTelemetry.Instrumentation.AWS.Tests.Tools;

internal sealed class FailingComparer : IEqualityComparer<string>
{
    public bool Fail { get; set; }

    public bool Equals(string? x, string? y)
        => this.Fail ? ThrowFailure<bool>() : string.Equals(x, y, StringComparison.Ordinal);

    public int GetHashCode(string obj)
        => this.Fail ? ThrowFailure<int>() : StringComparer.Ordinal.GetHashCode(obj);

    private static T ThrowFailure<T>() => throw new InvalidOperationException("Failed.");
}

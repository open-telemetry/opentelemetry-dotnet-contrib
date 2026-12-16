// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

namespace OpenTelemetry.OpAmp.Client.Internal;

internal static class OpAmpClientDefaults
{
    internal const int MaxPendingCustomMessages = 2048;
    internal const int MaxPendingMessageBytes = 64 * 1024 * 1024;

    internal static readonly TimeSpan HttpRetryInitialDelay = TimeSpan.FromMilliseconds(500);
    internal static readonly TimeSpan HttpRetryMaxDelay = TimeSpan.FromSeconds(30);
}

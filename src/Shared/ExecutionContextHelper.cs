// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace OpenTelemetry.Internal;

internal static class ExecutionContextHelper
{
    public static void RunIsolated(Action action) => RunIsolated(action, static callback => callback());

    public static void RunIsolated<TState>(TState state, Action<TState> callback)
    {
        // Start runs MoveNext synchronously and restores the original execution and
        // synchronization contexts, even when execution context flow is suppressed.
        var stateMachine = new SynchronousCallback<TState>(state, callback);
        AsyncTaskMethodBuilder.Create().Start(ref stateMachine);
    }

    private readonly struct SynchronousCallback<TState>(TState state, Action<TState> callback) : IAsyncStateMachine
    {
        public void MoveNext() => callback(state);

        // This callback never registers a continuation.
        public void SetStateMachine(IAsyncStateMachine stateMachine) => throw new NotSupportedException();
    }
}

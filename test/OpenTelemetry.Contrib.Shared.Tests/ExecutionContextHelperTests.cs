// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;

namespace OpenTelemetry.Internal.Tests;

public class ExecutionContextHelperTests
{
    [Fact]
    public void RunsActionSynchronouslyAndRestoresCallerValue()
    {
        var callerThread = Environment.CurrentManagedThreadId;
        var value = new AsyncLocal<int> { Value = 1 };
        var called = false;

        ExecutionContextHelper.RunIsolated(() =>
        {
            Assert.Equal(callerThread, Environment.CurrentManagedThreadId);
            Assert.Equal(1, value.Value);
            value.Value = 2;
            called = true;
        });

        Assert.True(called);
        Assert.Equal(1, value.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RestoresCallerContextWhenCallbackThrows(bool suppressFlow)
    {
        using var caller = new Activity("caller").Start();
        var context = ExecutionContext.Capture()!;
        caller.Stop();

        ExecutionContext.Run(context, _ => VerifyThrowingCallback(caller, suppressFlow), null);
    }

    private static void VerifyThrowingCallback(Activity caller, bool suppressFlow)
    {
        Assert.True(caller.IsStopped);
        Assert.Same(caller, Activity.Current);
        var value = new AsyncLocal<int> { Value = 1 };
        var previousSynchronizationContext = SynchronizationContext.Current;
        var callerSynchronizationContext = new SynchronizationContext();
        var error = new InvalidOperationException("The callback failed.");
        SynchronizationContext.SetSynchronizationContext(callerSynchronizationContext);

        try
        {
            using AsyncFlowControl? flow = suppressFlow ? ExecutionContext.SuppressFlow() : null;

            var actualError = Assert.Throws<InvalidOperationException>(() => ExecutionContextHelper.RunIsolated(caller, state =>
            {
                Assert.Same(caller, state);
                Assert.Same(caller, Activity.Current);
                Assert.Same(callerSynchronizationContext, SynchronizationContext.Current);
                Assert.Equal(1, value.Value);
                Assert.Equal(suppressFlow, ExecutionContext.IsFlowSuppressed());
                Activity.Current = null;
                value.Value = 2;
                SynchronizationContext.SetSynchronizationContext(null);
                throw error;
            }));

            Assert.Same(error, actualError);
            Assert.Same(caller, Activity.Current);
            Assert.Equal(1, value.Value);
            Assert.Same(callerSynchronizationContext, SynchronizationContext.Current);
            Assert.Equal(suppressFlow, ExecutionContext.IsFlowSuppressed());
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousSynchronizationContext);
        }
    }
}

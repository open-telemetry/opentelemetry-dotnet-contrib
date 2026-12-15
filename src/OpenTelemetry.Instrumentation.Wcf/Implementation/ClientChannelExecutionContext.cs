// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;

namespace OpenTelemetry.Instrumentation.Wcf.Implementation;

internal static class ClientChannelExecutionContext
{
    private static readonly Lazy<bool> BaggageFlow = new(DetectBaggageFlow);
    private static readonly Lazy<bool> SuppressionFlow = new(DetectSuppressionFlow);

    internal static bool SuppressionFlows => SuppressionFlow.Value;

    internal static void RestoreActivity(Activity? activity)
    {
        // Assigning a stopped Activity leaves the current Activity in place.
        Activity.Current = activity is { IsStopped: false } ? activity : null;
    }

    internal static Snapshot Capture()
        => new(Activity.Current, Baggage.Current, ExecutionContext.IsFlowSuppressed());

    internal static void RunIsolated(Action action)
    {
        // Capture() returns null while execution-context flow is suppressed. Temporarily restore the flow
        // to capture a child context, then reapply suppression within it and on the caller's context.
        var flowWasSuppressed = ExecutionContext.IsFlowSuppressed();
        if (flowWasSuppressed)
        {
            ExecutionContext.RestoreFlow();
        }

        try
        {
            var executionContext = ExecutionContext.Capture();
            if (executionContext == null)
            {
                action();
            }
            else
            {
                Run(executionContext, action, flowWasSuppressed);
            }
        }
        finally
        {
            if (flowWasSuppressed)
            {
                _ = ExecutionContext.SuppressFlow();
            }
        }
    }

    internal static void RunWithBaggageRestoration(Action action, bool isolateExecutionContext = true)
    {
        // Scoped assignments rely on the SDK's default safe baggage flow.
        var previousBaggage = Baggage.Current;
        try
        {
            if (isolateExecutionContext)
            {
                RunIsolated(action);
            }
            else
            {
                action();
            }
        }
        finally
        {
            // Inline completion and thread-local baggage can change the caller's value.
            if (Baggage.Current != previousBaggage)
            {
                Baggage.Current = previousBaggage;
            }
        }
    }

    private static bool DetectBaggageFlow()
    {
        // The global selector can change after the baggage carrier registers. Capture a
        // different value and check whether it flows once the original value is restored.
        var previousBaggage = Baggage.Current;
        var probeBaggage = previousBaggage.Count == 0
            ? default(Baggage).SetBaggage("wcf-carrier-probe", "true")
            : default;
        ExecutionContext capturedContext;
        try
        {
            Baggage.Current = probeBaggage;
            capturedContext = CaptureWithFlow();
        }
        finally
        {
            Baggage.Current = previousBaggage;
        }

        var flowed = false;
        ExecutionContext.Run(capturedContext, _ => flowed = Baggage.Current == probeBaggage, null);
        return flowed;
    }

    private static bool DetectSuppressionFlow()
    {
        // Probe the carrier already in use by the SDK using a temporary public scope.
        var suppressed = !Sdk.SuppressInstrumentation;
        ExecutionContext capturedContext;
        using (SuppressInstrumentationScope.Begin(suppressed))
        {
            capturedContext = CaptureWithFlow();
        }

        var observed = !suppressed;
        ExecutionContext.Run(capturedContext, _ => observed = Sdk.SuppressInstrumentation, null);
        return observed == suppressed;
    }

    private static ExecutionContext CaptureWithFlow()
    {
        var flowWasSuppressed = ExecutionContext.IsFlowSuppressed();
        if (flowWasSuppressed)
        {
            ExecutionContext.RestoreFlow();
        }

        try
        {
            return ExecutionContext.Capture()!;
        }
        finally
        {
            if (flowWasSuppressed)
            {
                _ = ExecutionContext.SuppressFlow();
            }
        }
    }

    private static void Run(ExecutionContext context, Action action, bool suppressFlow)
    {
        // .NET Framework copies SynchronizationContext when it runs a captured ExecutionContext.
        // Keep the context belonging to the thread that is actually invoking the channel or callback.
        var state = new RunState(action, SynchronizationContext.Current);
        if (suppressFlow)
        {
            ExecutionContext.Run(
                context,
                static state =>
                {
                    var runState = (RunState)state!;
                    SynchronizationContext.SetSynchronizationContext(runState.SynchronizationContext);

                    // This context is discarded by Run. The callback may restore flow itself.
                    _ = ExecutionContext.SuppressFlow();
                    runState.Action();
                },
                state);
        }
        else
        {
            ExecutionContext.Run(
                context,
                static state =>
                {
                    var runState = (RunState)state!;
                    SynchronizationContext.SetSynchronizationContext(runState.SynchronizationContext);
                    runState.Action();
                },
                state);
        }
    }

    internal readonly struct Snapshot(
        Activity? callerActivity,
        Baggage callerBaggage,
        bool callerFlowSuppressed)
    {
        public void Run(Action action, BeginInvocation beginInvocation)
        {
            var isInline = beginInvocation.IsInitiatingThread && beginInvocation.IsActive;
            var restoreCallerContext = !callerFlowSuppressed || isInline;
            var restoreCallerBaggage = restoreCallerContext && (isInline || BaggageFlow.Value);
            var preRequestActivity = callerActivity;
            var preRequestBaggage = callerBaggage;
            RunWithBaggageRestoration(() =>
            {
                // Keep the dispatcher's other AsyncLocal values, culture, and synchronization context.
                // Suppressed flow only permits the initiating thread's truly inline callback to use
                // the caller's telemetry context.
                RestoreActivity(restoreCallerContext ? preRequestActivity : null);

                if (restoreCallerBaggage)
                {
                    Baggage.Current = preRequestBaggage;
                }

                action();
            });
        }
    }

    internal sealed class BeginInvocation
    {
        private readonly int initiatingThreadId = Environment.CurrentManagedThreadId;
        private int active = 1;

        public bool IsActive => Volatile.Read(ref this.active) != 0;

        public bool IsInitiatingThread => Environment.CurrentManagedThreadId == this.initiatingThreadId;

        public void Complete() => Volatile.Write(ref this.active, 0);
    }

    private sealed class RunState(Action action, SynchronizationContext? synchronizationContext)
    {
        public Action Action { get; } = action;

        public SynchronizationContext? SynchronizationContext { get; } = synchronizationContext;
    }
}

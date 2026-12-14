// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Reflection;
using System.Security;
using OpenTelemetry.Context;

namespace OpenTelemetry.Instrumentation.Wcf.Implementation;

internal static class ClientChannelExecutionContext
{
    internal const string SuppressionSlotName = "otel.suppress_instrumentation";

    private const string BaggageSlotName = "otel.baggage";

    private static readonly Lazy<bool> BaggageFlow = new(DetectBaggageFlow);
    private static readonly Lazy<bool> SuppressionFlow = new(DetectSuppressionFlow);
    private static readonly Lazy<(object Sdk, object Wcf)?> ExplicitSuppressionValues =
        new(() => CreateExplicitSuppressionValues(CloneSuppressionValue));

    [ThreadStatic]
    private static object? threadLocalSuppressionOwner;

    internal static bool SuppressionFlows => SuppressionFlow.Value;

    internal static object? ThreadLocalSuppressionOwner
    {
        get => threadLocalSuppressionOwner;
        set => threadLocalSuppressionOwner = value;
    }

    internal static void RestoreActivity(Activity? activity)
    {
        // Assigning a stopped Activity leaves the current Activity in place.
        Activity.Current = activity is { IsStopped: false } ? activity : null;
    }

    internal static Snapshot Capture()
    {
        // Reading Current registers the SDK's runtime context slot before the callback runs.
        var callerBaggage = Baggage.Current;
        return new Snapshot(
            Activity.Current,
            callerBaggage,
            GetSuppressionValue(),
            ExecutionContext.IsFlowSuppressed());
    }

    internal static object? GetSuppressionValue()
    {
        // Reading the SDK flag registers the suppression slot on first use.
        _ = Sdk.SuppressInstrumentation;
        return RuntimeContext.GetValue(SuppressionSlotName);
    }

    internal static (object Sdk, object Wcf)? GetExplicitSuppressionValues() => ExplicitSuppressionValues.Value;

    internal static IDisposable? BeginRequestSuppression((object Sdk, object Wcf) values, out object? requestValue)
    {
        requestValue = null;
        var scope = SuppressInstrumentationScope.Begin();
        if (!ReferenceEquals(RuntimeContext.GetValue(SuppressionSlotName), values.Sdk))
        {
            scope.Dispose();
            return null;
        }

        RuntimeContext.SetValue(SuppressionSlotName, values.Wcf);
        requestValue = values.Wcf;
        return scope;
    }

    internal static void RunIsolated(Action action)
    {
        var suppressionFlows = SuppressionFlows;
        var originalSuppression = suppressionFlows ? null : RuntimeContext.GetValue(SuppressionSlotName);
        var originalSuppressionOwner = threadLocalSuppressionOwner;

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
            try
            {
                if (!suppressionFlows)
                {
                    // A thread-local slot survives ExecutionContext.Run. Restore its exact SDK state.
                    threadLocalSuppressionOwner = originalSuppressionOwner;
                    RuntimeContext.SetValue(SuppressionSlotName, originalSuppression);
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
    }

    internal static void RunWithDetachedBaggage(Action action)
    {
        var baggage = Baggage.Current;
        RunWithBaggageRestoration(() =>
        {
            SetDetachedBaggage(baggage);
            action();
        });
    }

    internal static void RunWithBaggageRestoration(Action action, bool isolateExecutionContext = true)
    {
        // Reading Current registers the slot even when the SDK has not yet used baggage.
        _ = Baggage.Current;
        var previousBaggageSlot = RuntimeContext.GetValue(BaggageSlotName);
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
            // Restore the exact previous holder, including when the slot is thread-local.
            RuntimeContext.SetValue(BaggageSlotName, previousBaggageSlot);
        }
    }

    internal static void SetDetachedBaggage(Baggage baggage)
    {
        // Copied contexts can share a mutable SDK holder. Give the action its own holder.
        RuntimeContext.SetValue(BaggageSlotName, null);
        Baggage.Current = baggage;
    }

    internal static (object Sdk, object Wcf)? CreateExplicitSuppressionValues(Func<object, object?> cloneValue)
    {
        using var scope = SuppressInstrumentationScope.Begin();
        var sdkValue = RuntimeContext.GetValue(SuppressionSlotName);
        if (sdkValue == null || sdkValue.GetType().IsValueType)
        {
            return null;
        }

        try
        {
            if (cloneValue(sdkValue) is not { } wcfValue || ReferenceEquals(sdkValue, wcfValue))
            {
                return null;
            }

            RuntimeContext.SetValue(SuppressionSlotName, wcfValue);
            if (!Sdk.SuppressInstrumentation
                || SuppressInstrumentationScope.Enter() >= 0
                || !ReferenceEquals(RuntimeContext.GetValue(SuppressionSlotName), wcfValue))
            {
                return null;
            }

            using (SuppressInstrumentationScope.Begin())
            {
                if (!ReferenceEquals(RuntimeContext.GetValue(SuppressionSlotName), sdkValue))
                {
                    return null;
                }
            }

            return ReferenceEquals(RuntimeContext.GetValue(SuppressionSlotName), wcfValue) ? (sdkValue, wcfValue) : null;
        }
        catch (Exception ex) when (ex is MemberAccessException or TargetInvocationException or NotSupportedException
            or SecurityException or ArgumentException or InvalidCastException)
        {
            return null;
        }
    }

    private static object? CloneSuppressionValue(object sdkValue)
    {
        // Begin() reuses one SDK object for every explicit scope. A distinct object lets
        // WCF detect a later application Begin(), even when the WCF context flowed to the
        // callback dispatcher. Clone the opaque SDK value once to retain explicit (negative
        // depth) suppression semantics without relying on the SDK's private type or fields.
        var cloneMethod = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);
        return cloneMethod?.Invoke(sdkValue, parameters: null);
    }

    private static bool DetectBaggageFlow()
    {
        // The global carrier selection can change after the slot is registered. Check whether
        // a temporary holder survives after the original holder has been restored.
        var originalSlot = RuntimeContext.GetValue(BaggageSlotName);
        object? temporarySlot;
        ExecutionContext context;
        try
        {
            SetDetachedBaggage(default(Baggage).SetBaggage("wcf-carrier-probe", "true"));
            temporarySlot = RuntimeContext.GetValue(BaggageSlotName);
            context = CaptureWithFlow();
        }
        finally
        {
            RuntimeContext.SetValue(BaggageSlotName, originalSlot);
        }

        var flowed = false;
        ExecutionContext.Run(context, _ => flowed = ReferenceEquals(RuntimeContext.GetValue(BaggageSlotName), temporarySlot), null);
        return flowed;
    }

    private static bool DetectSuppressionFlow()
    {
        // Check the registered carrier even when it differs from the current global default.
        var temporarySuppression = !Sdk.SuppressInstrumentation;
        ExecutionContext context;
        using (SuppressInstrumentationScope.Begin(temporarySuppression))
        {
            context = CaptureWithFlow();
        }

        var observedSuppression = !temporarySuppression;
        ExecutionContext.Run(context, _ => observedSuppression = Sdk.SuppressInstrumentation, null);
        return observedSuppression == temporarySuppression;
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
        object? callerSuppression,
        bool callerFlowSuppressed)
    {
        public void Run(Action action, BeginInvocation beginInvocation, bool replaceSuppression = true)
        {
            var isInline = beginInvocation.IsInitiatingThread && beginInvocation.IsActive;
            var restoreCallerContext = !callerFlowSuppressed || isInline;
            var restoreCallerBaggage = restoreCallerContext && (isInline || BaggageFlow.Value);
            var preRequestActivity = callerActivity;
            var preRequestBaggage = callerBaggage;
            var preRequestSuppression = callerSuppression;
            RunWithBaggageRestoration(() =>
            {
                // Keep the dispatcher's other AsyncLocal values, culture, and synchronization context.
                // Suppressed flow only permits the initiating thread's truly inline callback to use
                // the caller's telemetry context.
                RestoreActivity(restoreCallerContext ? preRequestActivity : null);

                SetDetachedBaggage(restoreCallerBaggage ? preRequestBaggage : Baggage.Current);
                if (replaceSuppression)
                {
                    RuntimeContext.SetValue(SuppressionSlotName, restoreCallerContext ? preRequestSuppression : null);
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

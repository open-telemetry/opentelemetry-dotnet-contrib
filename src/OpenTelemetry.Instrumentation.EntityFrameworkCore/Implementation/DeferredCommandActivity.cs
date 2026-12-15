// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace OpenTelemetry.Instrumentation.EntityFrameworkCore.Implementation;

internal static class DeferredCommandActivity
{
    private static readonly object Gate = new();
    private static readonly ConditionalWeakTable<Activity, WeakReference<Activity>> Pending = new();
    private static readonly bool IsCollectible = EntityFrameworkDiagnosticListener.CompletionLifetime.IsCollectible;

    static DeferredCommandActivity()
    {
        // A child can restore a completed command after its tracer provider is disposed.
        if (IsCollectible)
        {
            CollectibleObserverLease.ObserveBeforeUnload();
        }
        else
        {
            Activity.CurrentChanged += OnCurrentChanged;
        }
    }

    public static void StopObservingWhenIdle() => CollectibleObserverLease.ReleaseIfIdle();

    public static Activity? GetAmbientParent(Activity activity) =>
        activity.Parent ?? (IsCollectible ? AmbientPredecessor.Get(activity) : null);

    public static void Complete(Activity activity)
    {
        var current = Activity.Current;
        if (activity.IsStopped || ReferenceEquals(current, activity))
        {
            Stop(activity);
            return;
        }

        for (var child = current; child is { IsStopped: false } && GetAmbientParent(child) is { } parent; child = parent)
        {
            if (!ReferenceEquals(activity, parent))
            {
                continue;
            }

            // Preserve the command's end time while the interceptor finishes its child.
            if (activity.Duration == TimeSpan.Zero)
            {
                activity.SetEndTime(DateTime.UtcNow);
            }

            if (IsCollectible)
            {
                CollectibleObserverLease.Retain(child);
            }

            var pendingEntry = new WeakReference<Activity>(child);
            Pending.Add(activity, pendingEntry);

            // A stop on another thread might already have restored the command.
            // If the observer did not claim it, let the completion path stop it.
            if (child.IsStopped && TryTakePending(activity, pendingEntry, out var lease))
            {
                using (lease)
                {
                    Stop(activity);
                }
            }

            return;
        }

        Stop(activity);
    }

    public static void Stop(Activity activity)
    {
        if (!ReferenceEquals(Activity.Current, activity))
        {
            // Run Stop synchronously and restore the completion context, including a
            // stopped ambient activity or a context with flow suppressed.
            var callback = new StopActivityCallback(activity);
            AsyncTaskMethodBuilder.Create().Start(ref callback);
            return;
        }

        try
        {
            activity.Stop();
        }
        finally
        {
            // A throwing stop observer can prevent the runtime from unwinding this activity.
            if (activity.IsStopped && ReferenceEquals(Activity.Current, activity))
            {
                RestoreParent(activity);
            }
        }
    }

    private static bool TryTakePending(
        Activity activity,
        WeakReference<Activity>? expectedEntry,
        out CollectibleObserverLease? lease)
    {
        lock (Gate)
        {
            lease = null;

            // A different callback may already have deferred this command to a new child.
            if (!Pending.TryGetValue(activity, out var entry)
                || (expectedEntry != null && !ReferenceEquals(expectedEntry, entry)))
            {
                return false;
            }

            _ = Pending.Remove(activity);
            if (IsCollectible && entry.TryGetTarget(out var child))
            {
                lease = CollectibleObserverLease.TakeUnderLock(child);
            }

            return true;
        }
    }

    private static void RestoreParent(Activity activity)
    {
        // The public setter cannot reattach a stopped caller. Follow the local ancestry
        // to the nearest running activity, or clear the completed command from Current.
        for (var parent = activity.Parent; parent != null; parent = parent.Parent)
        {
            if (parent.IsStopped)
            {
                continue;
            }

            var previous = Activity.Current;
            Activity.Current = parent;
            var current = Activity.Current;
            if (ReferenceEquals(current, parent))
            {
                if (!parent.IsStopped)
                {
                    return;
                }
            }
            else if (!ReferenceEquals(current, previous))
            {
                // Honor a different context selected by a CurrentChanged observer.
                return;
            }
        }

        Activity.Current = null;
    }

    private static void OnCurrentChanged(object? sender, ActivityChangedEventArgs args)
    {
        if (args.Current is not { } activity
            || !EntityFrameworkDiagnosticListener.IsCommandActivitySource(activity.Source))
        {
            return;
        }

        try
        {
            if (activity.IsStopped)
            {
                // Activity.Stop can restore its start-time ambient predecessor even
                // if the child detached or selected a different trace parent.
                _ = TryTakePending(activity, expectedEntry: null, out var restorationLease);
                using (restorationLease)
                {
                    if (ReferenceEquals(Activity.Current, activity))
                    {
                        RestoreParent(activity);
                    }
                }
            }
            else if (Pending.TryGetValue(activity, out var childReference)
                && (!childReference.TryGetTarget(out var child) || child.IsStopped)
                && TryTakePending(activity, childReference, out var completionLease))
            {
                using (completionLease)
                {
                    // An earlier observer may have selected a different live child.
                    Complete(activity);
                }
            }
        }
        catch (Exception ex)
        {
            EntityFrameworkInstrumentationEventSource.Log.UnknownErrorProcessingEvent(
                EntityFrameworkDiagnosticListener.DiagnosticSourceName,
                nameof(OnCurrentChanged),
                ex);
        }
    }

    private readonly struct StopActivityCallback(Activity activity) : IAsyncStateMachine
    {
        public void MoveNext() => activity.Stop();

        // Start calls MoveNext synchronously. This callback never registers a continuation.
        public void SetStateMachine(IAsyncStateMachine stateMachine) => throw new NotSupportedException();
    }

    private static class AmbientPredecessor
    {
        // DiagnosticSource saves the ambient activity even when the new activity has an
        // explicit trace parent. Use the same predecessor that Activity.Stop will restore.
        // https://github.com/dotnet/runtime/blob/v11.0.0/src/libraries/System.Diagnostics.DiagnosticSource/src/System/Diagnostics/Activity.cs
        private static readonly FieldInfo? PreviousActiveActivity =
            typeof(Activity).GetField("_previousActiveActivity", BindingFlags.Instance | BindingFlags.NonPublic);

        internal static Activity? Get(Activity activity) => PreviousActiveActivity?.FieldType == typeof(Activity)
            ? (Activity?)PreviousActiveActivity.GetValue(activity)
            : null;
    }

    private sealed class CollectibleObserverLease : IDisposable
    {
        private static readonly ConditionalWeakTable<Activity, CollectibleObserverLease> Leases = new();
        private static readonly EventHandler<ActivityChangedEventArgs> Handler = OnCurrentChanged;
        private static int leaseCount;
        private static bool observing;

        ~CollectibleObserverLease() => Release();

        public void Dispose()
        {
            GC.SuppressFinalize(this);
            Release();
        }

        internal static void ObserveBeforeUnload()
        {
            lock (Gate)
            {
                if (!EntityFrameworkDiagnosticListener.CompletionLifetime.IsUnloading)
                {
                    ObserveUnderLock();
                }
            }
        }

        internal static void Retain(Activity child)
        {
            lock (Gate)
            {
                // An abandoned child can be collected without pinning its instrumentation.
                CollectibleObserverLease? lease = new();
                leaseCount++;
                try
                {
                    Leases.Add(child, lease);
                    lease = null;
                }
                finally
                {
                    lease?.Dispose();
                }

                // A completion already in progress can defer after the unload callback ran.
                ObserveUnderLock();
            }
        }

        internal static CollectibleObserverLease? TakeUnderLock(Activity child)
        {
            if (Leases.TryGetValue(child, out var lease))
            {
                _ = Leases.Remove(child);
            }

            return lease;
        }

        internal static void ReleaseIfIdle()
        {
            lock (Gate)
            {
                ReleaseIfIdleUnderLock();
            }
        }

        private static void Release()
        {
            lock (Gate)
            {
                leaseCount--;
                ReleaseIfIdleUnderLock();
            }
        }

        private static void ObserveUnderLock()
        {
            if (!observing)
            {
                Activity.CurrentChanged += Handler;
                observing = true;
            }
        }

        private static void ReleaseIfIdleUnderLock()
        {
            if (observing && leaseCount == 0 && EntityFrameworkDiagnosticListener.CompletionLifetime.IsUnloading)
            {
                Activity.CurrentChanged -= Handler;
                observing = false;
            }
        }
    }
}

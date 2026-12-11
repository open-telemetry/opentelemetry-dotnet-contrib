// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace OpenTelemetry.Instrumentation.EntityFrameworkCore.Implementation;

internal static class DeferredCommandActivity
{
    private static readonly object Gate = new();
    private static readonly ConditionalWeakTable<Activity, LinkedListNode<WeakReference<Activity>>> Pending = new();
    private static readonly LinkedList<WeakReference<Activity>> PendingOrder = [];

    private static WeakReference<Activity>? firstPending;
    private static long nextPruneAt = 64;

    public static bool TryDefer(Activity activity)
    {
        var current = Activity.Current;
        if (activity.IsStopped || ReferenceEquals(current, activity))
        {
            return false;
        }

        for (var child = current; child is { IsStopped: false, Parent: { } parent }; child = parent)
        {
            if (!ReferenceEquals(activity, parent))
            {
                continue;
            }

            // The interceptor still owns its child. Ending the EF span now would let the
            // child's eventual Stop put a stopped EF span back into Activity.Current.
            if (activity.Duration == TimeSpan.Zero)
            {
                activity.SetEndTime(DateTime.UtcNow);
            }

            lock (Gate)
            {
                var wasEmpty = PendingOrder.Count == 0;

                // The runtime reports the exact immediate child as Previous when it restores
                // the EF activity. That child already owns its Parent, so only weakly track it.
                var node = new LinkedListNode<WeakReference<Activity>>(new(child));
                Pending.Add(child, node);
                PendingOrder.AddLast(node);

                if (PendingOrder.Count >= nextPruneAt)
                {
                    PruneAbandoned();
                    nextPruneAt = Math.Max(64, 2L * PendingOrder.Count);
                }

                Volatile.Write(ref firstPending, PendingOrder.First?.Value);
                if (wasEmpty)
                {
                    Activity.CurrentChanged += OnCurrentChanged;
                }
            }

            // A descendant can be stopped by another thread before the handler is registered.
            // If that stop never reaches this handler, finish the EF activity normally.
            return !child.IsStopped || !TryRemove(child);
        }

        return false;
    }

    private static void OnCurrentChanged(object? sender, ActivityChangedEventArgs args)
    {
        if (args is { Current: { } activity, Previous: { IsStopped: true } child }
            && ReferenceEquals(child.Parent, activity)
            && ReferenceEquals(Activity.Current, activity)
            && TryRemove(child))
        {
            // The runtime has already restored the EF activity as current. It can now
            // unwind its own previous ambient activity, even if that activity is stopped.
            try
            {
                EntityFrameworkDiagnosticListener.StopCommandActivity(activity);
            }
            catch (Exception ex)
            {
                EntityFrameworkInstrumentationEventSource.Log.UnknownErrorProcessingEvent(
                    EntityFrameworkDiagnosticListener.DiagnosticSourceName,
                    nameof(OnCurrentChanged),
                    ex);
            }
        }
        else if (Volatile.Read(ref firstPending) is { } first && !first.TryGetTarget(out _))
        {
            lock (Gate)
            {
                UpdateSubscription();
            }
        }
    }

    private static bool TryRemove(Activity child)
    {
        if (!Pending.TryGetValue(child, out var node))
        {
            return false;
        }

        lock (Gate)
        {
            if (node.List == null)
            {
                return false;
            }

            _ = Pending.Remove(child);
            PendingOrder.Remove(node);
            UpdateSubscription();
            return true;
        }
    }

    // Called with Gate held. Periodically remove dead entries anywhere in the list so a live
    // head cannot retain the bookkeeping of other commands whose activities were collected.
    private static void PruneAbandoned()
    {
        for (var node = PendingOrder.First; node != null;)
        {
            var next = node.Next;
            if (!node.Value.TryGetTarget(out _))
            {
                PendingOrder.Remove(node);
            }

            node = next;
        }
    }

    private static void UpdateSubscription()
    {
        while (PendingOrder.First is { } head && !head.Value.TryGetTarget(out _))
        {
            PendingOrder.RemoveFirst();
        }

        Volatile.Write(ref firstPending, PendingOrder.First?.Value);
        if (PendingOrder.First == null)
        {
            Activity.CurrentChanged -= OnCurrentChanged;
        }

        if (4L * PendingOrder.Count < nextPruneAt)
        {
            nextPruneAt = Math.Max(64, 2L * PendingOrder.Count);
        }
    }
}

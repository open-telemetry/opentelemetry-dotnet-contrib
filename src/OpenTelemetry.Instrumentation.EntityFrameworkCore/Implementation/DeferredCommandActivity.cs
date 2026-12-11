// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace OpenTelemetry.Instrumentation.EntityFrameworkCore.Implementation;

internal static class DeferredCommandActivity
{
    private static readonly object Gate = new();
    private static readonly ConditionalWeakTable<Activity, DeferredStop> Pending = new();
    private static readonly LinkedList<DeferredStop> PendingOrder = [];

    private static DeferredStop? firstPending;
    private static long nextPruneAt = 64;

    public static bool TryDefer(Activity activity, Action<Activity> stop)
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
                var pending = new DeferredStop(activity, child, stop);
                pending.Node = PendingOrder.AddLast(pending);
                Pending.Add(activity, pending);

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
            return !child.IsStopped || !TryRemove(activity, out _);
        }

        return false;
    }

    private static void OnCurrentChanged(object? sender, ActivityChangedEventArgs args)
    {
        if (args is { Current: { } activity, Previous: { IsStopped: true } child }
            && ReferenceEquals(Activity.Current, activity)
            && Pending.TryGetValue(activity, out var pending)
            && pending.Child.TryGetTarget(out var expectedChild)
            && ReferenceEquals(child, expectedChild)
            && TryRemove(activity, out var claimed))
        {
            // The runtime has already restored the EF activity as current. It can now
            // unwind its own previous ambient activity, even if that activity is stopped.
            try
            {
                claimed.Stop(activity);
            }
            catch (Exception ex)
            {
                EntityFrameworkInstrumentationEventSource.Log.UnknownErrorProcessingEvent(
                    EntityFrameworkDiagnosticListener.DiagnosticSourceName,
                    nameof(OnCurrentChanged),
                    ex);
            }
        }
        else if (Volatile.Read(ref firstPending) is { IsLive: false })
        {
            lock (Gate)
            {
                UpdateSubscription();
            }
        }
    }

    private static bool TryRemove(Activity activity, [NotNullWhen(true)] out DeferredStop? pending)
    {
        lock (Gate)
        {
            if (!Pending.TryGetValue(activity, out pending))
            {
                return false;
            }

            _ = Pending.Remove(activity);
            PendingOrder.Remove(pending.Node!);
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
            if (!node.Value.IsLive)
            {
                RemoveAbandoned(node);
            }

            node = next;
        }
    }

    private static void RemoveAbandoned(LinkedListNode<DeferredStop> node)
    {
        if (node.Value.Parent.TryGetTarget(out var activity))
        {
            _ = Pending.Remove(activity);
        }

        PendingOrder.Remove(node);
    }

    private static void UpdateSubscription()
    {
        while (PendingOrder.First is { Value.IsLive: false } head)
        {
            RemoveAbandoned(head);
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

    private sealed class DeferredStop(Activity parent, Activity child, Action<Activity> stop)
    {
        public WeakReference<Activity> Parent { get; } = new(parent);

        public WeakReference<Activity> Child { get; } = new(child);

        public LinkedListNode<DeferredStop>? Node { get; set; }

        public Action<Activity> Stop { get; } = stop;

        public bool IsLive => this.Parent.TryGetTarget(out _) && this.Child.TryGetTarget(out _);
    }
}

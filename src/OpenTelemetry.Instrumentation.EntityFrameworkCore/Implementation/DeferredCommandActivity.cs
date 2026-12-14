// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace OpenTelemetry.Instrumentation.EntityFrameworkCore.Implementation;

internal static class DeferredCommandActivity
{
    private static readonly object Gate = new();
    private static readonly ConditionalWeakTable<Activity, LinkedListNode<PendingStop>> Pending = new();
    private static readonly LinkedList<PendingStop> PendingOrder = [];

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

            // Stop restores the command as Current even when the child was detached.
            // Keep both references weak because either activity may be abandoned.
            var node = new LinkedListNode<PendingStop>(new(activity, child));
            lock (Gate)
            {
                var wasEmpty = PendingOrder.Count == 0;
                Pending.Add(activity, node);
                PendingOrder.AddLast(node);

                if (PendingOrder.Count >= nextPruneAt)
                {
                    PruneAbandoned();
                    nextPruneAt = Math.Max(64, 2L * PendingOrder.Count);
                }

                Volatile.Write(ref firstPending, PendingOrder.First?.Value.Command);
                if (wasEmpty)
                {
                    Activity.CurrentChanged += OnCurrentChanged;
                }
            }

            // A descendant can be stopped by another thread before the handler is registered.
            // If that stop never reaches this handler, finish the EF activity normally.
            return !child.IsStopped || !TryRemove(activity, node);
        }

        return false;
    }

    private static void OnCurrentChanged(object? sender, ActivityChangedEventArgs args)
    {
        if (args.Current is { } activity
            && ReferenceEquals(Activity.Current, activity)
            && Pending.TryGetValue(activity, out var node)
            && (!node.Value.Child.TryGetTarget(out var child) || child.IsStopped)
            && TryRemove(activity, node))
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

    private static bool TryRemove(Activity activity, LinkedListNode<PendingStop> node)
    {
        lock (Gate)
        {
            if (node.List == null)
            {
                return false;
            }

            _ = Pending.Remove(activity);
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
            if (!node.Value.Command.TryGetTarget(out _))
            {
                PendingOrder.Remove(node);
            }

            node = next;
        }
    }

    private static void UpdateSubscription()
    {
        while (PendingOrder.First is { } head && !head.Value.Command.TryGetTarget(out _))
        {
            PendingOrder.RemoveFirst();
        }

        Volatile.Write(ref firstPending, PendingOrder.First?.Value.Command);
        if (PendingOrder.First == null)
        {
            Activity.CurrentChanged -= OnCurrentChanged;
        }

        if (4L * PendingOrder.Count < nextPruneAt)
        {
            nextPruneAt = Math.Max(64, 2L * PendingOrder.Count);
        }
    }

    private readonly struct PendingStop(Activity command, Activity child)
    {
        public WeakReference<Activity> Command { get; } = new(command);

        public WeakReference<Activity> Child { get; } = new(child);
    }
}

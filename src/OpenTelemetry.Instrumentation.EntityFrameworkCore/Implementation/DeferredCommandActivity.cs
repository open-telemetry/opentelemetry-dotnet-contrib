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

        for (var child = current; child is { IsStopped: false }; child = child.Parent)
        {
            if (child.Parent == null && child.ParentId != null)
            {
                // An explicit trace parent hides the ambient predecessor. Finish now and
                // repair the ambient context only if this command is actually restored.
                _ = AddPending(activity, null);
                return false;
            }

            if (!ReferenceEquals(activity, child.Parent))
            {
                continue;
            }

            // The interceptor still owns its child. Ending the EF span now would let the
            // child's eventual Stop put a stopped EF span back into Activity.Current.
            if (activity.Duration == TimeSpan.Zero)
            {
                activity.SetEndTime(DateTime.UtcNow);
            }

            var node = AddPending(activity, child);

            // A descendant can be stopped by another thread before the handler is registered.
            // If that stop never reaches this handler, finish the EF activity normally.
            return !child.IsStopped || !TryRemove(activity, node);
        }

        return false;
    }

    private static LinkedListNode<PendingStop> AddPending(Activity activity, Activity? child)
    {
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

        return node;
    }

    private static void OnCurrentChanged(object? sender, ActivityChangedEventArgs args)
    {
        if (args.Current is { } activity
            && ReferenceEquals(Activity.Current, activity)
            && Pending.TryGetValue(activity, out var node))
        {
            try
            {
                ResumeCommandActivity(activity, node);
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

    private static void ResumeCommandActivity(Activity activity, LinkedListNode<PendingStop> node)
    {
        if (node.Value.Child is { } childReference)
        {
            if ((!childReference.TryGetTarget(out var child) || child.IsStopped) && TryRemove(activity, node))
            {
                // The runtime has restored the command, so Stop can unwind its original context.
                EntityFrameworkDiagnosticListener.StopCommandActivity(activity);
            }
        }
        else if (activity.IsStopped)
        {
            // Several explicitly parented activities can restore the same command independently.
            var parent = activity.Parent;
            while (parent is { IsStopped: true } && Pending.TryGetValue(parent, out _))
            {
                parent = parent.Parent;
            }

            // Do not leave a finished command ambient when its caller has also stopped.
            Activity.Current = parent is { IsStopped: false } ? parent : null;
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

    private readonly struct PendingStop(Activity command, Activity? child)
    {
        public WeakReference<Activity> Command { get; } = new(command);

        public WeakReference<Activity>? Child { get; } = child == null ? null : new(child);
    }
}

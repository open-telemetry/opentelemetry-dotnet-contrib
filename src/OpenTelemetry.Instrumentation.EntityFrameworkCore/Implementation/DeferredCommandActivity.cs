// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace OpenTelemetry.Instrumentation.EntityFrameworkCore.Implementation;

internal static class DeferredCommandActivity
{
    private static readonly ConditionalWeakTable<Activity, WeakReference<Activity>> Pending = new();

    static DeferredCommandActivity()
    {
#if NET
        if (EntityFrameworkDiagnosticListener.CompletionLifetime.IsUnloading)
        {
            return;
        }
#endif

        // A child can restore a completed command after its tracer provider is disposed.
        Activity.CurrentChanged += OnCurrentChanged;

#if NET
        if (EntityFrameworkDiagnosticListener.CompletionLifetime.IsUnloading)
        {
            StopObserving();
        }
#endif
    }

#if NET
    public static void StopObserving() => Activity.CurrentChanged -= OnCurrentChanged;
#endif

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

            // Preserve the command's end time while the interceptor finishes its child.
            if (activity.Duration == TimeSpan.Zero)
            {
                activity.SetEndTime(DateTime.UtcNow);
            }

            Pending.Add(activity, new(child));

            // A stop on another thread might already have restored the command.
            // If the observer did not claim it, let the completion path stop it.
            return !child.IsStopped || !Pending.Remove(activity);
        }

        return false;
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
            || !EntityFrameworkDiagnosticListener.IsCommandActivitySource(activity.Source)
            || !ReferenceEquals(Activity.Current, activity))
        {
            return;
        }

        try
        {
            if (activity.IsStopped)
            {
                // Activity.Stop can restore its start-time ambient predecessor even
                // if the child detached or selected a different trace parent.
                _ = Pending.Remove(activity);
                RestoreParent(activity);
            }
            else if (Pending.TryGetValue(activity, out var childReference)
                && (!childReference.TryGetTarget(out var child) || child.IsStopped)
                && Pending.Remove(activity))
            {
                Stop(activity);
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
}

// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace OpenTelemetry.Instrumentation.EntityFrameworkCore.Implementation;

internal static class CollectibleActivityRestoration
{
    private const string MarkerKey = "OpenTelemetry.Instrumentation.EntityFrameworkCore.CollectibleActivityRestoration";
    private const string ObserversKey = MarkerKey + ".Observers";

    private static readonly ConditionalWeakTable<Activity, object> Commands = new();
    private static readonly object Tracked = new();

    internal static void Track(Activity activity)
    {
        Commands.Add(activity, Tracked);
        if (EntityFrameworkDiagnosticListener.CompletionLifetime.IsUnloading)
        {
            Mark(activity);
        }
    }

    internal static void EnableForUnload()
    {
        // A terminal diagnostic can finish a command before a copied async flow
        // attempts to restore it. The weak registry includes those finished commands.
        try
        {
            foreach (var command in (IEnumerable<KeyValuePair<Activity, object>>)(object)Commands)
            {
                Mark(command.Key);
            }
        }
        catch (Exception ex)
        {
            EntityFrameworkInstrumentationEventSource.Log.UnknownErrorProcessingEvent(
                EntityFrameworkDiagnosticListener.DiagnosticSourceName,
                nameof(EnableForUnload),
                ex);
        }
    }

    private static void Mark(Activity activity)
    {
        // Share one observer for each DiagnosticSource assembly. A plugin can load
        // its own copy, so the assembly key in this process-wide registry is weak.
        lock (Thread.GetNamedDataSlot(ObserversKey))
        {
            var domain = AppDomain.CurrentDomain;
            if (domain.GetData(ObserversKey) is not ConditionalWeakTable<Assembly, WeakReference<object>> observers)
            {
                observers = new();
                domain.SetData(ObserversKey, observers);
            }

            var diagnostics = typeof(Activity).Assembly;
            if (!observers.TryGetValue(diagnostics, out var lifetime) || !lifetime.TryGetTarget(out var marker))
            {
                marker = new object();
                lifetime = new(marker);
                Activity.CurrentChanged += CreateObserver(lifetime);
                _ = observers.Remove(diagnostics);
                observers.Add(diagnostics, lifetime);
            }

            activity.SetCustomProperty(MarkerKey, marker);
        }
    }

    private static EventHandler<ActivityChangedEventArgs> CreateObserver(WeakReference<object> lifetime)
    {
        // The delegate must be able to run after this assembly is collected. Its
        // expression references only framework members and framework objects.
        var sender = Expression.Parameter(typeof(object));
        var change = Expression.Parameter(typeof(ActivityChangedEventArgs));
        var command = Expression.Variable(typeof(Activity), "command");
        var marker = Expression.Variable(typeof(object), "marker");
        var ambient = Expression.Property(null, typeof(Activity).GetProperty(nameof(Activity.Current))!);

        var subscription = new StrongBox<EventHandler<ActivityChangedEventArgs>>();
        var unsubscribe = Expression.Call(
            typeof(Activity).GetEvent(nameof(Activity.CurrentChanged))!.GetRemoveMethod()!,
            Expression.Field(Expression.Constant(subscription), typeof(StrongBox<EventHandler<ActivityChangedEventArgs>>).GetField(nameof(subscription.Value))!));
        var hasLiveCommands = Expression.Call(
            Expression.Constant(lifetime),
            typeof(WeakReference<object>).GetMethod(nameof(WeakReference<object>.TryGetTarget))!,
            marker);
        var commandMarker = Expression.Call(
            command,
            typeof(Activity).GetMethod(nameof(Activity.GetCustomProperty))!,
            Expression.Constant(MarkerKey));
        var isRestoredCommand = Expression.AndAlso(
            Expression.ReferenceNotEqual(command, Expression.Constant(null, typeof(Activity))),
            Expression.AndAlso(
                IsStopped(command),
                Expression.AndAlso(Expression.ReferenceEqual(command, ambient), Expression.ReferenceEqual(commandMarker, marker))));

        // Each marked command owns the marker. When the last one collects, the
        // observer removes itself at the next ambient activity change.
        var observe = Expression.IfThenElse(
            hasLiveCommands,
            Expression.Block(
                Expression.Assign(command, Expression.Property(change, typeof(ActivityChangedEventArgs).GetProperty(nameof(ActivityChangedEventArgs.Current))!)),
                Expression.IfThen(isRestoredCommand, RestoreCaller(command, ambient))),
            unsubscribe);
        subscription.Value = Expression.Lambda<EventHandler<ActivityChangedEventArgs>>(
            Expression.Block(
                [command, marker],
                Expression.TryCatch(observe, Expression.Catch(typeof(Exception), Expression.Empty()))),
            sender,
            change).Compile();
        return subscription.Value;
    }

    private static BlockExpression RestoreCaller(ParameterExpression command, MemberExpression ambient)
    {
        var parent = Expression.Variable(typeof(Activity), "parent");
        var previous = Expression.Variable(typeof(Activity), "previous");
        var selected = Expression.Variable(typeof(Activity), "selected");
        var none = Expression.Constant(null, typeof(Activity));
        var done = Expression.Label();
        var parentProperty = typeof(Activity).GetProperty(nameof(Activity.Parent))!;

        // As with ordinary EF restoration, skip stopped callers and honor a
        // different activity chosen by a reentrant CurrentChanged callback.
        var restoreParent = Expression.Block(
            Expression.Assign(previous, ambient),
            Expression.Assign(ambient, parent),
            Expression.Assign(selected, ambient),
            Expression.IfThen(
                Expression.Condition(
                    Expression.ReferenceEqual(selected, parent),
                    Expression.Not(IsStopped(parent)),
                    Expression.ReferenceNotEqual(selected, previous)),
                Expression.Break(done)));

        return Expression.Block(
            [parent, previous, selected],
            Expression.Assign(parent, Expression.Property(command, parentProperty)),
            Expression.Loop(
                Expression.Block(
                    Expression.IfThen(
                        Expression.ReferenceEqual(parent, none),
                        Expression.Block(Expression.Assign(ambient, none), Expression.Break(done))),
                    Expression.IfThen(Expression.Not(IsStopped(parent)), restoreParent),
                    Expression.Assign(parent, Expression.Property(parent, parentProperty))),
                done));
    }

    private static MemberExpression IsStopped(Expression activity) =>
        Expression.Property(activity, typeof(Activity).GetProperty(nameof(Activity.IsStopped))!);
}

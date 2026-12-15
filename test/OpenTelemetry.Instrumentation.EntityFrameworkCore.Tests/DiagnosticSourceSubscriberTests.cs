// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Data.Common;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Runtime.Versioning;
using Microsoft.Data.Sqlite;
using OpenTelemetry.Instrumentation.EntityFrameworkCore.Implementation;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.EntityFrameworkCore.Tests;

public class DiagnosticSourceSubscriberTests
{
    private const string CurrentInstrumentationResource = "CollectibleInstrumentation.dll";
    private const string NetStandardInstrumentationResource = "CollectibleInstrumentation.NetStandard.dll";

    public enum UnloadTiming
    {
        AfterCompletion,
        DuringSubscription,
        DuringSubscriptionOnUnrelatedThread,
        DuringFailingSubscriptionOnUnrelatedThread,
        DuringSourcePublication,
    }

    public enum RestoreTarget
    {
        Caller,
        UnrelatedActivity,
        SiblingChild,
    }

    public enum ExplicitChildUnloadTiming
    {
        AfterCompletion,
        BeforeCompletion,
        OnWorkerBeforeChild,
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReleasesSubscriptionsThatFinishDuringDisposal(bool discoverAllListeners)
    {
        using var source = new CallbackDiagnosticListener("EntityFrameworkCore.Tests.Disposal");
        var reference = SubscribeAndDispose(source, discoverAllListeners);

        Assert.False(source.IsEnabled("TestEvent"));

        GC.Collect();
        Assert.False(reference.TryGetTarget(out _));
    }

    [Fact]
    public void CompletionObserverDoesNotRetainEarlierDisposedObserver()
    {
        using var source = new DiagnosticListener("EntityFrameworkCore.Tests.ObserverRetention");
        var reference = SubscribeBeforeCompletionObserver(source);

        GC.Collect();
        Assert.False(reference.TryGetTarget(out _));
        GC.KeepAlive(source);
    }

    [Fact]
    public void CompletionObserverDoesNotRetainCollectiblePayloadType()
    {
        using var source = new DiagnosticListener(EntityFrameworkDiagnosticListener.DiagnosticSourceName);
        var reference = CompleteCommandWithCollectiblePayload(source);

        AssertCollected(reference);
        GC.KeepAlive(source);
    }

    [Theory]
    [InlineData("System.Diagnostics.DiagnosticSource", CurrentInstrumentationResource)]
    [InlineData("System.Threading", CurrentInstrumentationResource)]
#if NET11_0_OR_GREATER
    [InlineData("System.Diagnostics.DiagnosticSource", NetStandardInstrumentationResource)]
#endif
    public void CollectibleContextCanUnloadWhileProviderActivationFinishes(string dependency, string instrumentationResource)
    {
        using var source = new DiagnosticListener(EntityFrameworkDiagnosticListener.DiagnosticSourceName);
        var reference = UnloadDuringProviderActivation(source, dependency, instrumentationResource);

        AssertCollected(reference);
        GC.KeepAlive(source);
    }

    [Theory]
    [InlineData(false, RestoreTarget.Caller, CurrentInstrumentationResource)]
    [InlineData(true, RestoreTarget.Caller, CurrentInstrumentationResource)]
    [InlineData(false, RestoreTarget.UnrelatedActivity, CurrentInstrumentationResource)]
    [InlineData(false, RestoreTarget.SiblingChild, CurrentInstrumentationResource)]
#if NET11_0_OR_GREATER
    [InlineData(false, RestoreTarget.Caller, NetStandardInstrumentationResource)]
    [InlineData(true, RestoreTarget.Caller, NetStandardInstrumentationResource)]
    [InlineData(false, RestoreTarget.UnrelatedActivity, NetStandardInstrumentationResource)]
    [InlineData(false, RestoreTarget.SiblingChild, NetStandardInstrumentationResource)]
#endif
    public void DeferredCommandFinishesAfterCollectibleContextStartsUnloading(
        bool unloadDuringCompletion,
        RestoreTarget restoreTarget,
        string instrumentationResource)
    {
        using var source = new DiagnosticListener(EntityFrameworkDiagnosticListener.DiagnosticSourceName);
        var (reference, activity, child, alternate) = UnloadWhileCommandIsDeferred(
            source,
            instrumentationResource,
            finishChild: true,
            unloadDuringCompletion: unloadDuringCompletion,
            restoreTarget: restoreTarget);

        AssertCollected(reference);
        GC.KeepAlive(activity);
        GC.KeepAlive(child);
        GC.KeepAlive(alternate);
        GC.KeepAlive(source);
    }

    [Theory]
    [InlineData(ExplicitChildUnloadTiming.AfterCompletion, CurrentInstrumentationResource)]
    [InlineData(ExplicitChildUnloadTiming.BeforeCompletion, CurrentInstrumentationResource)]
    [InlineData(ExplicitChildUnloadTiming.OnWorkerBeforeChild, CurrentInstrumentationResource)]
#if NET11_0_OR_GREATER
    [InlineData(ExplicitChildUnloadTiming.AfterCompletion, NetStandardInstrumentationResource)]
    [InlineData(ExplicitChildUnloadTiming.BeforeCompletion, NetStandardInstrumentationResource)]
    [InlineData(ExplicitChildUnloadTiming.OnWorkerBeforeChild, NetStandardInstrumentationResource)]
#endif
    public void ExplicitlyParentedChildRestoresCallerAfterCollectibleUnload(ExplicitChildUnloadTiming timing, string instrumentationResource)
    {
        using var source = new DiagnosticListener(EntityFrameworkDiagnosticListener.DiagnosticSourceName);
        var (reference, activity, child) = CompleteWithExplicitlyParentedChild(source, timing, instrumentationResource);

        AssertCollected(reference);
        GC.KeepAlive(source);
        GC.KeepAlive(activity);
        GC.KeepAlive(child);
    }

    [Theory]
    [InlineData(false, false, CurrentInstrumentationResource)]
    [InlineData(true, false, CurrentInstrumentationResource)]
    [InlineData(true, true, CurrentInstrumentationResource)]
#if NET11_0_OR_GREATER
    [InlineData(false, false, NetStandardInstrumentationResource)]
    [InlineData(true, false, NetStandardInstrumentationResource)]
    [InlineData(true, true, NetStandardInstrumentationResource)]
#endif
    public async Task DetachedChildRestoresCallerAfterCollectibleUnload(bool explicitParent, bool clearCurrentBeforeStop, string instrumentationResource)
    {
        using var source = new DiagnosticListener(EntityFrameworkDiagnosticListener.DiagnosticSourceName);
        using var caller = new Activity("caller").SetIdFormat(ActivityIdFormat.W3C).Start();
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (reference, activity, continuation) = CompleteWithDetachedChild(source, instrumentationResource, StartChildAsync);
        try
        {
            // Collection must succeed while the detached child is still waiting.
            AssertCollected(reference);
        }
        finally
        {
            resume.SetResult();
        }

        var child = await continuation;
        Assert.Same(caller, Activity.Current);
        GC.KeepAlive(source);
        GC.KeepAlive(activity);
        GC.KeepAlive(child);

        async Task<Activity> StartChildAsync()
        {
            var command = Activity.Current;
            Assert.NotNull(command);
            using var child = new Activity("interceptor child");
            if (explicitParent)
            {
                child.SetParentId(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom());
            }

            child.Start();
            Assert.Same(explicitParent ? null : command, child.Parent);
            await resume.Task.ConfigureAwait(false);

            Assert.Same(child, Activity.Current);
            if (clearCurrentBeforeStop)
            {
                Activity.Current = null;
            }

            child.Stop();
            Assert.Same(caller, Activity.Current);
            using var next = new Activity("subsequent work").Start();
            Assert.Same(caller, next.Parent);
            return child;
        }
    }

    [Theory]
    [InlineData(CurrentInstrumentationResource)]
#if NET11_0_OR_GREATER
    [InlineData(NetStandardInstrumentationResource)]
#endif
    public void DetachedChildRestoresCallerWhileCollectibleUnloadDiscardsCommand(string instrumentationResource)
    {
        using var source = new DiagnosticListener(EntityFrameworkDiagnosticListener.DiagnosticSourceName);
        var (reference, activity, child) = UnloadWhileDetachedChildIsRunning(source, instrumentationResource);

        AssertCollected(reference);
        GC.KeepAlive(source);
        GC.KeepAlive(activity);
        GC.KeepAlive(child);
    }

    [Theory]
    [InlineData(true, CurrentInstrumentationResource)]
    [InlineData(false, CurrentInstrumentationResource)]
#if NET11_0_OR_GREATER
    [InlineData(true, NetStandardInstrumentationResource)]
    [InlineData(false, NetStandardInstrumentationResource)]
#endif
    public void ExplicitlyParentedChildRestoresCallerWhenStartCallbacksReenter(bool unloadFromStartCallback, string instrumentationResource)
    {
        using var source = new DiagnosticListener(EntityFrameworkDiagnosticListener.DiagnosticSourceName);
        var (reference, activity, child) = CompleteDuringExplicitChildStart(source, unloadFromStartCallback, instrumentationResource);

        AssertCollected(reference);
        GC.KeepAlive(source);
        GC.KeepAlive(activity);
        GC.KeepAlive(child);
    }

    [Theory]
    [InlineData(CurrentInstrumentationResource)]
#if NET11_0_OR_GREATER
    [InlineData(NetStandardInstrumentationResource)]
#endif
    public void ManuallySelectedActivityDoesNotDelayCollectibleUnload(string instrumentationResource)
    {
        using var source = new DiagnosticListener(EntityFrameworkDiagnosticListener.DiagnosticSourceName);
        var (reference, activity, unrelated) = CompleteWithManuallySelectedActivity(source, instrumentationResource);

        AssertCollected(reference);
        Assert.False(unrelated.IsStopped);
        GC.KeepAlive(source);
        GC.KeepAlive(activity);
    }

    [Theory]
    [InlineData(CurrentInstrumentationResource)]
#if NET11_0_OR_GREATER
    [InlineData(NetStandardInstrumentationResource)]
#endif
    public void AbandonedDeferredChildDoesNotRetainCollectibleContext(string instrumentationResource)
    {
        using var source = new DiagnosticListener(EntityFrameworkDiagnosticListener.DiagnosticSourceName);
        var (reference, activity, _, _) = UnloadWhileCommandIsDeferred(source, instrumentationResource, finishChild: false);
        var caller = Activity.Current;

        try
        {
            AssertCollected(reference);
        }
        finally
        {
            activity.Dispose();
            Activity.Current = caller;
        }

        GC.KeepAlive(source);
    }

    [Theory]
    [InlineData(false, CurrentInstrumentationResource)]
    [InlineData(true, CurrentInstrumentationResource)]
#if NET11_0_OR_GREATER
    [InlineData(false, NetStandardInstrumentationResource)]
    [InlineData(true, NetStandardInstrumentationResource)]
#endif
    public void CollectibleUnloadDiscardsCommandsWithoutTerminalEvents(bool startChild, string instrumentationResource)
    {
        using var source = new DiagnosticListener(EntityFrameworkDiagnosticListener.DiagnosticSourceName);
        var (reference, outer, inner, child) = UnloadBeforeCommandCompletion(source, startChild, instrumentationResource);

        AssertCollected(reference);
        GC.KeepAlive(source);
        GC.KeepAlive(outer);
        GC.KeepAlive(inner);
        GC.KeepAlive(child);
    }

    [Theory]
    [InlineData(false, false, CurrentInstrumentationResource)]
    [InlineData(true, false, CurrentInstrumentationResource)]
    [InlineData(false, true, CurrentInstrumentationResource)]
    [InlineData(true, true, CurrentInstrumentationResource)]
#if NET11_0_OR_GREATER
    [InlineData(false, false, NetStandardInstrumentationResource)]
    [InlineData(true, false, NetStandardInstrumentationResource)]
    [InlineData(false, true, NetStandardInstrumentationResource)]
    [InlineData(true, true, NetStandardInstrumentationResource)]
#endif
    public void UnloadOnWorkerThreadLetsCommandFinishInItsOwnFlow(
        bool startChild,
        bool flowExecutionContext,
        string instrumentationResource)
    {
        using var source = new DiagnosticListener(EntityFrameworkDiagnosticListener.DiagnosticSourceName);
        using var command = new SqliteCommand("select 1");
        var (reference, activity, child) = CompleteAfterUnloadOnWorkerThread(
            source,
            command,
            startChild,
            flowExecutionContext,
            instrumentationResource);

        AssertCollected(reference);
        GC.KeepAlive(source);
        GC.KeepAlive(command);
        GC.KeepAlive(activity);
        GC.KeepAlive(child);
    }

    [Theory]
    [InlineData(CurrentInstrumentationResource)]
#if NET11_0_OR_GREATER
    [InlineData(NetStandardInstrumentationResource)]
#endif
    public void AbandonedCommandReleasesCompletionSubscriptionAfterUnrelatedUnload(string instrumentationResource)
    {
        using var source = new DiagnosticListener(EntityFrameworkDiagnosticListener.DiagnosticSourceName);
        var (reference, activity) = AbandonAfterUnloadOnUnrelatedThread(source, instrumentationResource);

        AssertCollectedAfterAbandonment(reference);
        Assert.False(source.IsEnabled(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuted));
        GC.KeepAlive(source);
        GC.KeepAlive(activity);
    }

    [Theory]
    [InlineData(CurrentInstrumentationResource)]
#if NET11_0_OR_GREATER
    [InlineData(NetStandardInstrumentationResource)]
#endif
    public void AbandonedActivityReleasesCompletionSubscriptionWhileCommandStaysAlive(string instrumentationResource)
    {
        using var source = new DiagnosticListener(EntityFrameworkDiagnosticListener.DiagnosticSourceName);
        using var command = new SqliteCommand("select 1");
        var reference = AbandonActivityAfterUnload(source, command, instrumentationResource);

        AssertCollectedAfterAbandonment(reference);
        Assert.False(source.IsEnabled(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuted));
        GC.KeepAlive(source);
        GC.KeepAlive(command);
    }

    [Theory]
    [InlineData(UnloadTiming.AfterCompletion, CurrentInstrumentationResource)]
    [InlineData(UnloadTiming.DuringSubscription, CurrentInstrumentationResource)]
    [InlineData(UnloadTiming.DuringSubscriptionOnUnrelatedThread, CurrentInstrumentationResource)]
    [InlineData(UnloadTiming.DuringFailingSubscriptionOnUnrelatedThread, CurrentInstrumentationResource)]
    [InlineData(UnloadTiming.DuringSourcePublication, CurrentInstrumentationResource)]
#if NET11_0_OR_GREATER
    // The .NET Standard asset uses the Microsoft.Extensions 11 dependencies.
    [InlineData(UnloadTiming.AfterCompletion, NetStandardInstrumentationResource)]
    [InlineData(UnloadTiming.DuringSubscription, NetStandardInstrumentationResource)]
    [InlineData(UnloadTiming.DuringSubscriptionOnUnrelatedThread, NetStandardInstrumentationResource)]
    [InlineData(UnloadTiming.DuringFailingSubscriptionOnUnrelatedThread, NetStandardInstrumentationResource)]
    [InlineData(UnloadTiming.DuringSourcePublication, NetStandardInstrumentationResource)]
#endif
    public void ReleasesCompletionSubscriptionOnCollectibleContextUnload(UnloadTiming timing, string instrumentationResource)
    {
        using var source = new CallbackDiagnosticListener(EntityFrameworkDiagnosticListener.DiagnosticSourceName);
        using var command = new SqliteCommand("select 1");
        var reference = SubscribeInCollectibleContext(source, command, timing, instrumentationResource);

        AssertCollected(reference);
        GC.KeepAlive(source);
        GC.KeepAlive(command);
    }

    [Theory]
    [InlineData(false, CurrentInstrumentationResource)]
    [InlineData(true, CurrentInstrumentationResource)]
#if NET11_0_OR_GREATER
    [InlineData(false, NetStandardInstrumentationResource)]
    [InlineData(true, NetStandardInstrumentationResource)]
#endif
    public void DisposedCollectibleProvidersDoNotRetainOtherLoadContexts(bool startCommand, string instrumentationResource)
    {
        using var source = new DiagnosticListener(EntityFrameworkDiagnosticListener.DiagnosticSourceName);
        var remainingReference = UnloadProvidersInOrder(source, startCommand, instrumentationResource);

        // Wait for this copy so its EventSource cannot affect tests using the default context.
        AssertCollected(remainingReference);
        GC.KeepAlive(source);
    }

    private static void AssertCollected(WeakReference reference)
    {
        for (var i = 0; i < 10 && reference.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(reference.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Context, Activity Command, Task<Activity> Continuation) CompleteWithDetachedChild(
        DiagnosticListener source,
        string instrumentationResource,
        Func<Task<Activity>> startChild)
    {
        var context = new AssemblyLoadContext("EFCore detached child", isCollectible: true);
        using var provider = CreateCollectibleProvider(context, instrumentationResource);
        using var command = new SqliteCommand("select 1");
        var payload = new { Command = command, CommandId = Guid.NewGuid() };
        var caller = Activity.Current;
        source.Write(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuting, payload);
        var activity = Activity.Current;
        Assert.NotNull(activity);
        Assert.Same(caller, activity.Parent);

        try
        {
            var continuation = startChild();

            // The async call has yielded with the live child in its captured context.
            Assert.Same(activity, Activity.Current);
            source.Write(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuted, payload);
            Assert.True(activity.IsStopped);
            Assert.Same(caller, Activity.Current);
            return (new(context, trackResurrection: true), activity, continuation);
        }
        finally
        {
            provider.Dispose();
            context.Unload();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Context, Activity Command, Activity Child) UnloadWhileDetachedChildIsRunning(
        DiagnosticListener source,
        string instrumentationResource)
    {
        var context = new AssemblyLoadContext("EFCore detached child during unload", isCollectible: true);
        using var provider = CreateCollectibleProvider(context, instrumentationResource);
        using var caller = new Activity("caller").SetIdFormat(ActivityIdFormat.W3C).Start();
        using var command = new SqliteCommand("select 1");
        source.Write(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuting, new { Command = command, CommandId = Guid.NewGuid() });
        var activity = Activity.Current;
        Assert.NotNull(activity);
        Assert.Same(caller, activity.Parent);

        Activity? child = null;
        ExecutionContext? childFlow = null;
        ExecutionContext.Run(
            ExecutionContext.Capture()!,
            _ =>
            {
                child = new Activity("interceptor child")
                    .SetParentId(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom()).Start();
                childFlow = ExecutionContext.Capture();
            },
            null);
        Assert.Same(activity, Activity.Current);
        Assert.NotNull(child);
        Assert.NotNull(childFlow);

        Activity? restored = null;
        using var listener = new ActivityListener
        {
            ShouldListenTo = observed => ReferenceEquals(observed, activity.Source),
            ActivityStopped = stopped =>
            {
                if (ReferenceEquals(stopped, activity))
                {
                    ExecutionContext.Run(
                        childFlow,
                        _ =>
                        {
                            child.Stop();
                            restored = Activity.Current;
                        },
                        null);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);

        provider.Dispose();
        context.Unload();

        Assert.True(activity.IsStopped);
        Assert.True(child.IsStopped);
        Assert.Same(caller, restored);
        Assert.Same(caller, Activity.Current);
        return (new(context, trackResurrection: true), activity, child);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Context, Activity Command, Activity Child) CompleteWithExplicitlyParentedChild(
        DiagnosticListener source,
        ExplicitChildUnloadTiming timing,
        string instrumentationResource)
    {
        var context = new AssemblyLoadContext("EFCore explicit-parent child", isCollectible: true);
        using var provider = CreateCollectibleProvider(context, instrumentationResource);
        using var caller = new Activity("caller").SetIdFormat(ActivityIdFormat.W3C).Start();
        using var command = new SqliteCommand("select 1");
        var payload = new { Command = command, CommandId = Guid.NewGuid() };
        source.Write(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuting, payload);
        using var activity = Activity.Current;
        Assert.NotNull(activity);
        Assert.Same(caller, activity.Parent);
        if (timing == ExplicitChildUnloadTiming.OnWorkerBeforeChild)
        {
            provider.Dispose();
            UnloadFromWorkerThread(context);
        }

        var explicitTraceId = ActivityTraceId.CreateRandom();
        using var child = new Activity("explicit-parent child")
            .SetParentId(explicitTraceId, ActivitySpanId.CreateRandom())
            .Start();
        Assert.Null(child.Parent);
        Assert.Equal(explicitTraceId, child.TraceId);

        try
        {
            if (timing == ExplicitChildUnloadTiming.AfterCompletion)
            {
                source.Write(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuted, payload);
            }
        }
        finally
        {
            if (timing != ExplicitChildUnloadTiming.OnWorkerBeforeChild)
            {
                provider.Dispose();
                context.Unload();
            }
        }

        Assert.Same(child, Activity.Current);
        if (timing != ExplicitChildUnloadTiming.AfterCompletion)
        {
            source.Write(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuted, payload);
        }

        child.Stop();
        Assert.True(activity.IsStopped);
        Assert.Equal(timing != ExplicitChildUnloadTiming.BeforeCompletion, activity.Recorded);
        Assert.Same(caller, Activity.Current);
        using var subsequent = new Activity("subsequent work").Start();
        Assert.Same(caller, subsequent.Parent);
        return (new(context, trackResurrection: true), activity, child);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Context, Activity Command, Activity Child) CompleteDuringExplicitChildStart(
        DiagnosticListener source,
        bool unloadFromStartCallback,
        string instrumentationResource)
    {
        var context = new AssemblyLoadContext("EFCore reentrant child start", isCollectible: true);
        using var provider = CreateCollectibleProvider(context, instrumentationResource);
        using var caller = new Activity("caller").SetIdFormat(ActivityIdFormat.W3C).Start();
        using var command = new SqliteCommand("select 1");
        var payload = new { Command = command, CommandId = Guid.NewGuid() };
        using var childSource = new ActivitySource("EFCore.Tests.ExplicitChild");
        using var listener = new ActivityListener
        {
            ShouldListenTo = observed => ReferenceEquals(observed, childSource),
            Sample = (ref _) => ActivitySamplingResult.PropagationData,
            ActivityStarted = _ =>
            {
                if (unloadFromStartCallback)
                {
                    CompleteAndUnload();
                }
            },
        };
        ActivitySource.AddActivityListener(listener);

        Activity? activity = null;
        using var sibling = new Activity("interceptor sibling");
        Activity.CurrentChanged += TemporarilySelectSibling;
        try
        {
            source.Write(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuting, payload);
            activity = Activity.Current;
            Assert.NotNull(activity);
            Assert.Same(caller, activity.Parent);
            if (!unloadFromStartCallback)
            {
                sibling.Start();
                Activity.Current = activity;
            }

            var explicitParent = new ActivityContext(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(), ActivityTraceFlags.None);
            using var child = childSource.StartActivity("explicit-parent child", ActivityKind.Internal, explicitParent);
            Assert.NotNull(child);
            Assert.Null(child.Parent);
            Assert.Equal(explicitParent.TraceId, child.TraceId);
            if (!unloadFromStartCallback)
            {
                CompleteAndUnload();
            }

            Assert.False(activity.IsStopped);
            Assert.Same(child, Activity.Current);
            child.Stop();
            Assert.True(activity.IsStopped);
            Assert.Same(caller, Activity.Current);
            return (new(context, trackResurrection: true), activity, child);
        }
        finally
        {
            Activity.CurrentChanged -= TemporarilySelectSibling;
        }

        void CompleteAndUnload()
        {
            source.Write(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuted, payload);
            provider.Dispose();
            context.Unload();
        }

        void TemporarilySelectSibling(object? sender, ActivityChangedEventArgs args)
        {
            if (!unloadFromStartCallback
                && args.Current is { } child
                && ReferenceEquals(child.Source, childSource)
                && ReferenceEquals(args.Previous, activity))
            {
                Activity.Current = sibling;
                Activity.Current = child;
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Context, Activity Command, Activity Unrelated) CompleteWithManuallySelectedActivity(
        DiagnosticListener source,
        string instrumentationResource)
    {
        var context = new AssemblyLoadContext("EFCore selected activity", isCollectible: true);
        using var provider = CreateCollectibleProvider(context, instrumentationResource);
        using var caller = new Activity("caller").Start();
        var unrelated = new Activity("unrelated")
            .SetParentId(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom())
            .Start();
        Activity.Current = caller;

        using var command = new SqliteCommand("select 1");
        var payload = new { Command = command, CommandId = Guid.NewGuid() };
        source.Write(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuting, payload);
        using var activity = Activity.Current;
        Assert.NotNull(activity);
        Assert.Same(caller, activity.Parent);
        Activity.Current = unrelated;

        try
        {
            source.Write(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuted, payload);
        }
        finally
        {
            provider.Dispose();
            context.Unload();
        }

        Assert.True(activity.IsStopped);
        Assert.Same(unrelated, Activity.Current);
        Activity.Current = caller;
        return (new(context, trackResurrection: true), activity, unrelated);
    }

    private static void AssertCollectedAfterAbandonment(WeakReference reference)
    {
        Assert.True(SpinWait.SpinUntil(
            () =>
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                return !reference.IsAlive;
            },
            TimeSpan.FromSeconds(5)));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Context, Activity Command, Activity? Child) CompleteAfterUnloadOnWorkerThread(
        DiagnosticListener source,
        SqliteCommand command,
        bool startChild,
        bool flowExecutionContext,
        string instrumentationResource)
    {
        var context = new AssemblyLoadContext("EFCore outstanding command", isCollectible: true);
        using var provider = CreateCollectibleProvider(context, instrumentationResource);
        using var caller = new Activity("caller").Start();
        var payload = new { Command = command, CommandId = Guid.NewGuid() };
        source.Write(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuting, payload);
        using var activity = Activity.Current;
        Assert.NotNull(activity);
        Assert.Same(caller, activity.Parent);
        using var child = startChild ? new Activity("interceptor child").Start() : null;

        provider.Dispose();
        UnloadFromWorkerThread(context, flowExecutionContext);

        Assert.False(activity.IsStopped);
        Assert.Same(child ?? activity, Activity.Current);
        Assert.True(source.IsEnabled(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuted));
        source.Write(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuted, payload);
        if (child != null)
        {
            Assert.Same(child, Activity.Current);
            Assert.False(activity.IsStopped);
            child.Stop();
        }

        Assert.True(activity.IsStopped);
        Assert.True(activity.Recorded);
        Assert.Same(caller, Activity.Current);
        Assert.False(source.IsEnabled(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuted));
        using var subsequent = new Activity("subsequent work").Start();
        Assert.Same(caller, subsequent.Parent);
        return (new(context, trackResurrection: true), activity, child);
    }

    private static void UnloadFromWorkerThread(AssemblyLoadContext context, bool flowExecutionContext = false)
    {
        var expectedCurrent = flowExecutionContext ? Activity.Current : null;
        Exception? unloadFailure = null;
        var worker = new Thread(() =>
        {
            try
            {
                Assert.Same(expectedCurrent, Activity.Current);
                context.Unload();
            }
            catch (Exception ex)
            {
                unloadFailure = ex;
            }
        })
        {
            IsBackground = true,
        };

        if (flowExecutionContext)
        {
            worker.Start();
        }
        else
        {
            using (ExecutionContext.SuppressFlow())
            {
                worker.Start();
            }
        }

        Assert.True(worker.Join(TimeSpan.FromSeconds(10)));
        Assert.Null(unloadFailure);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Context, Activity Command) AbandonAfterUnloadOnUnrelatedThread(
        DiagnosticListener source,
        string instrumentationResource,
        SqliteCommand? commandToRetain = null)
    {
        var context = new AssemblyLoadContext("EFCore abandoned outstanding command", isCollectible: true);
        using var provider = CreateCollectibleProvider(context, instrumentationResource);
        using var caller = new Activity("caller").Start();
        using var localCommand = commandToRetain == null ? new SqliteCommand("select 1") : null;
        var command = commandToRetain ?? localCommand!;
        source.Write(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuting, new { Command = command, CommandId = Guid.NewGuid() });
        var activity = Activity.Current;
        Assert.NotNull(activity);
        Assert.Same(caller, activity.Parent);

        provider.Dispose();
        UnloadFromWorkerThread(context);

        Assert.False(activity.IsStopped);
        Assert.True(source.IsEnabled(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuted));
        Activity.Current = caller;
        return (new(context, trackResurrection: true), activity);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference AbandonActivityAfterUnload(DiagnosticListener source, SqliteCommand command, string instrumentationResource) =>
        AbandonAfterUnloadOnUnrelatedThread(source, instrumentationResource, command).Context;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Context, Activity Outer, Activity Inner, Activity? Child) UnloadBeforeCommandCompletion(
        DiagnosticListener source,
        bool startChild,
        string instrumentationResource)
    {
        var context = new AssemblyLoadContext("EFCore unfinished commands", isCollectible: true);
        using var provider = CreateCollectibleProvider(context, instrumentationResource);
        using var caller = new Activity("caller").Start();
        using var outerCommand = new SqliteCommand("select 1");
        var outerPayload = new { Command = outerCommand, CommandId = Guid.NewGuid() };
        source.Write(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuting, outerPayload);
        using var outer = Activity.Current;
        Assert.NotNull(outer);
        Assert.Same(caller, outer.Parent);

        using var innerCommand = new SqliteCommand("select 2");
        var innerPayload = new { Command = innerCommand, CommandId = Guid.NewGuid() };
        source.Write(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuting, innerPayload);
        using var inner = Activity.Current;
        Assert.NotNull(inner);
        Assert.Same(outer, inner.Parent);
        using var child = startChild ? new Activity("interceptor child").Start() : null;

        provider.Dispose();
        try
        {
            Assert.True(source.IsEnabled(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuted));
        }
        finally
        {
            context.Unload();
        }

        if (child != null)
        {
            Assert.Same(child, Activity.Current);
            Assert.False(inner.IsStopped);
            Assert.False(outer.IsStopped);
            child.Stop();
        }

        Assert.True(inner.IsStopped);
        Assert.True(outer.IsStopped);
        Assert.Same(caller, Activity.Current);
        Assert.False(inner.Recorded);
        Assert.False(outer.Recorded);
        Assert.False(source.IsEnabled(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuted));
        source.Write(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuted, innerPayload);
        source.Write(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuted, outerPayload);
        Assert.Same(caller, Activity.Current);
        return (new(context, trackResurrection: true), outer, inner, child);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Context, Activity Command, Activity? Child, Activity? Alternate) UnloadWhileCommandIsDeferred(
        DiagnosticListener source,
        string instrumentationResource,
        bool finishChild,
        bool unloadDuringCompletion = false,
        RestoreTarget restoreTarget = RestoreTarget.Caller)
    {
        var context = new AssemblyLoadContext("EFCore deferred command", isCollectible: true);
        var unloaded = false;
        using var provider = CreateCollectibleProvider(context, instrumentationResource);
        using var caller = new Activity("caller").Start();
        using var alternate = restoreTarget switch
        {
            RestoreTarget.UnrelatedActivity => new Activity("alternate caller").Start(),
            RestoreTarget.SiblingChild => new Activity("sibling child"),
            _ => null,
        };
        if (restoreTarget == RestoreTarget.UnrelatedActivity)
        {
            Activity.Current = caller;
        }

        using var command = new SqliteCommand("select 1");
        var payload = new { Command = command, CommandId = Guid.NewGuid() };
        source.Write(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuting, payload);
        var activity = Activity.Current;
        Assert.NotNull(activity);
        Assert.NotSame(caller, activity);
        if (restoreTarget == RestoreTarget.SiblingChild)
        {
            alternate!.Start();
            Activity.Current = activity;
        }

        var child = new Activity("interceptor child").Start();
        if (alternate != null)
        {
            Activity.CurrentChanged += RedirectWhenChildStops;
        }

        try
        {
            if (unloadDuringCompletion)
            {
                // Unload from the error payload getter before completion can register its deferral.
                source.Write(
                    EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandError,
                    new UnloadingCompletionPayload(command, payload.CommandId, UnloadOnce));
                Assert.True(unloaded);
                Assert.Equal(ActivityStatusCode.Error, activity.Status);
            }
            else
            {
                source.Write(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuted, payload);
            }

            Assert.False(activity.IsStopped);
            UnloadOnce();
            Assert.Same(child, Activity.Current);

            var reference = new WeakReference(context, trackResurrection: true);
            if (!finishChild)
            {
                Activity.Current = caller;
                return (reference, activity, null, null);
            }

            child.Stop();
            if (restoreTarget == RestoreTarget.SiblingChild)
            {
                Assert.Same(alternate, Activity.Current);
                Assert.False(activity.IsStopped);
                alternate!.Stop();
            }

            Assert.True(activity.IsStopped);
            Assert.Same(restoreTarget == RestoreTarget.UnrelatedActivity ? alternate : caller, Activity.Current);
            return (reference, activity, child, alternate);
        }
        finally
        {
            if (alternate != null)
            {
                Activity.CurrentChanged -= RedirectWhenChildStops;
            }

            UnloadOnce();
        }

        void RedirectWhenChildStops(object? sender, ActivityChangedEventArgs args)
        {
            if (alternate is { IsStopped: false } && child.IsStopped && ReferenceEquals(args.Current, activity))
            {
                Activity.Current = alternate;
            }
        }

        void UnloadOnce()
        {
            if (!unloaded)
            {
                unloaded = true;
                provider.Dispose();
                context.Unload();
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference UnloadDuringProviderActivation(DiagnosticListener source, string dependency, string instrumentationResource)
    {
        using var bindingStarted = new ManualResetEventSlim();
        using var continueBinding = new ManualResetEventSlim();
        var context = new BlockingAssemblyLoadContext(dependency, bindingStarted, continueBinding);
        Exception? activationFailure = null;
        var worker = new Thread(() =>
        {
            try
            {
                using var provider = CreateCollectibleProvider(context, instrumentationResource);
                using var command = new SqliteCommand("select 1");
                var payload = new { Command = command, CommandId = Guid.NewGuid() };
                var caller = Activity.Current;
                source.Write(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuting, payload);
                source.Write(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuted, payload);
                Assert.Same(caller, Activity.Current);
            }
            catch (Exception ex)
            {
                activationFailure = ex;
            }
        })
        {
            IsBackground = true,
        };

        context.Unloading += _ =>
        {
            // A host can drain work in a callback that was registered before the instrumentation.
            continueBinding.Set();
            Assert.True(worker.Join(TimeSpan.FromSeconds(10)), "Provider activation failed to finish during unload.");
        };
        worker.Start();

        try
        {
            Assert.True(bindingStarted.Wait(TimeSpan.FromSeconds(10)), $"Provider activation did not reach {dependency} binding.");
        }
        finally
        {
            context.Unload();
        }

        Assert.Null(activationFailure);
        return new(context, trackResurrection: true);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CompleteCommandWithCollectiblePayload(DiagnosticListener source)
    {
        var context = new AssemblyLoadContext("EFCore completion payload", isCollectible: true);
        try
        {
            using var provider = Sdk.CreateTracerProviderBuilder()
                .SetSampler(new AlwaysOnSampler())
                .AddEntityFrameworkCoreInstrumentation()
                .Build();
            using var command = new SqliteCommand("select 1");
            var commandId = Guid.NewGuid();
            var caller = Activity.Current;
            source.Write(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuting, new { Command = command, CommandId = commandId });
            var activity = Activity.Current;
            Assert.NotNull(activity);
            Assert.NotSame(caller, activity);
            provider.Dispose();

            using var assemblyStream = File.OpenRead(typeof(DiagnosticSourceSubscriberTests).Assembly.Location);
            var assembly = context.LoadFromStream(assemblyStream);
            var payloadType = assembly.GetType(typeof(CollectibleCompletionPayload).FullName!, throwOnError: true)!;
            var payload = Activator.CreateInstance(payloadType, command, commandId, new InvalidOperationException());
            source.Write(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandError, payload);

            Assert.True(activity.IsStopped);
            Assert.Equal(ActivityStatusCode.Error, activity.Status);
            Assert.Same(caller, Activity.Current);
        }
        finally
        {
            context.Unload();
        }

        return new(context, trackResurrection: true);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference UnloadProvidersInOrder(DiagnosticListener source, bool startCommand, string instrumentationResource)
    {
        var remainingContext = new AssemblyLoadContext("EFCore remaining instrumentation", isCollectible: true);
        try
        {
            AssertCollected(UnloadEarlierProvider(source, remainingContext, startCommand, instrumentationResource));
        }
        finally
        {
            remainingContext.Unload();
        }

        return new(remainingContext, trackResurrection: true);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference UnloadEarlierProvider(
        DiagnosticListener source,
        AssemblyLoadContext remainingContext,
        bool startCommand,
        string instrumentationResource)
    {
        var earlierContext = new AssemblyLoadContext("EFCore earlier instrumentation", isCollectible: true);
        try
        {
            using var earlier = CreateCollectibleProvider(earlierContext, instrumentationResource);
            using var remaining = CreateCollectibleProvider(remainingContext, instrumentationResource);
            using var command = new SqliteCommand("select 1");
            var payload = new { Command = command, CommandId = Guid.NewGuid() };
            var caller = Activity.Current;
            Activity? activity = null;
            if (startCommand)
            {
                source.Write(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuting, payload);
                activity = Activity.Current;
                Assert.NotNull(activity);
                Assert.NotSame(caller, activity);
            }

            remaining.Dispose();
            earlier.Dispose();

            if (activity != null)
            {
                source.Write(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuted, payload);
                Assert.True(activity.IsStopped);
                Assert.Same(caller, Activity.Current);
            }
        }
        finally
        {
            earlierContext.Unload();
        }

        return new(earlierContext);
    }

    private static TracerProvider CreateCollectibleProvider(AssemblyLoadContext context, string instrumentationResource)
    {
        var assembly = LoadCollectibleInstrumentation(context, instrumentationResource);
        var extensions = assembly.GetType("OpenTelemetry.Trace.TracerProviderBuilderExtensions", throwOnError: true)!;
        var addInstrumentation = extensions.GetMethod("AddEntityFrameworkCoreInstrumentation", [typeof(TracerProviderBuilder)])!;
        var builder = Sdk.CreateTracerProviderBuilder().SetSampler(new AlwaysOnSampler());
        addInstrumentation.Invoke(null, [builder]);
        return builder.Build();
    }

    private static Assembly LoadCollectibleInstrumentation(AssemblyLoadContext context, string instrumentationResource)
    {
        using var assemblyStream = typeof(DiagnosticSourceSubscriberTests).Assembly.GetManifestResourceStream(instrumentationResource);
        Assert.NotNull(assemblyStream);

        var assembly = context.LoadFromStream(assemblyStream);
        if (instrumentationResource == NetStandardInstrumentationResource)
        {
            Assert.Equal(".NETStandard,Version=v2.0", assembly.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName);
        }

        return assembly;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<DiagnosticSourceListener> SubscribeBeforeCompletionObserver(DiagnosticListener source)
    {
        var observer = new DiagnosticSourceListener(new TestListenerHandler(source.Name), static (_, _, _) => { });
        using var subscription = source.Subscribe(observer);

        _ = new EntityFrameworkDiagnosticListener(source, options: null);
        return new(observer);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference SubscribeInCollectibleContext(
        CallbackDiagnosticListener source,
        SqliteCommand command,
        UnloadTiming timing,
        string instrumentationResource)
    {
        var loadContext = new AssemblyLoadContext("EFCore completion subscription test", isCollectible: true);
        var unloaded = false;
        Thread? unloadWorker = null;
        Exception? unloadFailure = null;
        var unloadedBeforePublicationReturned = false;
        try
        {
            var assembly = LoadCollectibleInstrumentation(loadContext, instrumentationResource);
            var sourceName = EntityFrameworkDiagnosticListener.ActivitySource.Name;
            var unloadWhenPublished = false;
            using var sampler = new ActivityListener
            {
                ShouldListenTo = activitySource =>
                {
                    if (activitySource.Name != sourceName)
                    {
                        return false;
                    }

                    if (unloadWhenPublished)
                    {
                        unloadWhenPublished = false;
                        unloadWorker = StartUnloadWorker();
                        unloadedBeforePublicationReturned = unloadWorker.Join(TimeSpan.FromSeconds(5));
                    }

                    return timing != UnloadTiming.DuringSourcePublication;
                },
                Sample = (ref _) => ActivitySamplingResult.AllData,
            };
            ActivitySource.AddActivityListener(sampler);
            unloadWhenPublished = timing == UnloadTiming.DuringSourcePublication;

            var deferred = assembly.GetType(typeof(DeferredCommandActivity).FullName!, throwOnError: true)!;
            RuntimeHelpers.RunClassConstructor(deferred.TypeHandle);

            if (timing == UnloadTiming.DuringSubscription)
            {
                source.OnSubscribed = UnloadOnce;
            }
            else if (timing is UnloadTiming.DuringSubscriptionOnUnrelatedThread or UnloadTiming.DuringFailingSubscriptionOnUnrelatedThread)
            {
                source.OnSubscribed = () =>
                {
                    using (ExecutionContext.SuppressFlow())
                    {
                        unloadWorker = StartUnloadWorker();
                    }

                    Assert.True(unloadWorker.Join(TimeSpan.FromSeconds(5)));
                    Assert.Null(unloadFailure);
                    if (timing == UnloadTiming.DuringFailingSubscriptionOnUnrelatedThread)
                    {
                        throw new InvalidOperationException("Completion subscription failed.");
                    }
                };
            }

            var listener = assembly.GetType(typeof(EntityFrameworkDiagnosticListener).FullName!, throwOnError: true)!;
            RuntimeHelpers.RunClassConstructor(listener.TypeHandle);
            var instance = Activator.CreateInstance(listener, source, null);
            Assert.False(unloadWhenPublished);
            if (timing == UnloadTiming.DuringSourcePublication)
            {
                Assert.NotNull(unloadWorker);
                Assert.True(unloadWorker.Join(TimeSpan.FromSeconds(5)));
                Assert.Null(unloadFailure);
                Assert.True(unloadedBeforePublicationReturned, "Unload waited for activity source publication.");
            }

            if (timing != UnloadTiming.DuringSourcePublication)
            {
                var payload = new { Command = command, CommandId = Guid.NewGuid() };
                var onEventWritten = listener.GetMethod(nameof(EntityFrameworkDiagnosticListener.OnEventWritten))!;
                var caller = Activity.Current;
                if (timing == UnloadTiming.DuringFailingSubscriptionOnUnrelatedThread)
                {
                    var error = Assert.Throws<TargetInvocationException>(() =>
                        onEventWritten.Invoke(instance, [EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuting, payload]));
                    Assert.IsType<InvalidOperationException>(error.InnerException);
                }
                else
                {
                    onEventWritten.Invoke(instance, [EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuting, payload]);
                }

                if (timing is UnloadTiming.DuringSubscription
                    or UnloadTiming.DuringSubscriptionOnUnrelatedThread
                    or UnloadTiming.DuringFailingSubscriptionOnUnrelatedThread)
                {
                    Assert.True(unloaded);
                    Assert.Same(caller, Activity.Current);
                }
                else
                {
                    var activity = Activity.Current;
                    Assert.NotNull(activity);
                    Assert.False(activity.IsStopped);

                    source.Write(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuted, payload);
                    Assert.True(activity.IsStopped);
                }
            }
        }
        finally
        {
            source.OnSubscribed = null;
            UnloadOnce();
        }

        return new(loadContext);

        Thread StartUnloadWorker()
        {
            var worker = new Thread(() =>
            {
                try
                {
                    UnloadOnce();
                }
                catch (Exception ex)
                {
                    unloadFailure = ex;
                }
            })
            {
                IsBackground = true,
            };
            worker.Start();
            return worker;
        }

        void UnloadOnce()
        {
            if (!unloaded)
            {
                unloaded = true;
                loadContext.Unload();
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<DiagnosticSourceSubscriber> SubscribeAndDispose(
        CallbackDiagnosticListener source,
        bool discoverAllListeners)
    {
        using var subscriber = new DiagnosticSourceSubscriber(
            listener => ReferenceEquals(listener, source) ? new TestListenerHandler(listener.Name) : null,
            static (_, _, _) => true,
            static (_, _, _) => { });

        source.OnSubscribed = subscriber.Dispose;
        try
        {
            if (discoverAllListeners)
            {
                subscriber.Subscribe();
            }
            else
            {
                subscriber.OnNext(source);
            }
        }
        finally
        {
            source.OnSubscribed = null;
        }

        return new(subscriber);
    }

    private sealed class CallbackDiagnosticListener(string name) : DiagnosticListener(name)
    {
        public Action? OnSubscribed { get; set; }

        public override IDisposable Subscribe(
            IObserver<KeyValuePair<string, object?>> observer,
            Func<string, object?, object?, bool>? isEnabled)
        {
            var subscription = base.Subscribe(observer, isEnabled);
            try
            {
                this.OnSubscribed?.Invoke();
                return subscription;
            }
            catch
            {
                subscription.Dispose();
                throw;
            }
        }
    }

    private sealed class BlockingAssemblyLoadContext(string dependency, ManualResetEventSlim bindingStarted, ManualResetEventSlim continueBinding)
        : AssemblyLoadContext(isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (assemblyName.Name == dependency && !bindingStarted.IsSet)
            {
                bindingStarted.Set();
                Assert.True(continueBinding.Wait(TimeSpan.FromSeconds(10)), $"Unload did not release {dependency} binding.");
            }

            return null;
        }
    }

    private sealed class CollectibleCompletionPayload(DbCommand command, Guid commandId, Exception exception)
    {
        public DbCommand Command { get; } = command;

        public Guid CommandId { get; } = commandId;

        public Exception Exception { get; } = exception;
    }

    private sealed class UnloadingCompletionPayload(DbCommand command, Guid commandId, Action unload)
    {
        public DbCommand Command { get; } = command;

        public Guid CommandId { get; } = commandId;

        public Exception Exception
        {
            get
            {
                unload();
                return new InvalidOperationException();
            }
        }
    }

    private sealed class TestListenerHandler(string name) : ListenerHandler(name);
}

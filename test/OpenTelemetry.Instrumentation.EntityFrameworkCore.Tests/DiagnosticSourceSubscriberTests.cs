// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Microsoft.Data.Sqlite;
using OpenTelemetry.Instrumentation.EntityFrameworkCore.Implementation;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.EntityFrameworkCore.Tests;

public class DiagnosticSourceSubscriberTests
{
    public enum UnloadTiming
    {
        AfterCompletion,
        DuringSubscription,
        DuringSourcePublication,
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

    [Theory]
    [InlineData(UnloadTiming.AfterCompletion)]
    [InlineData(UnloadTiming.DuringSubscription)]
    [InlineData(UnloadTiming.DuringSourcePublication)]
    public void ReleasesCompletionSubscriptionOnCollectibleContextUnload(UnloadTiming timing)
    {
        using var source = new CallbackDiagnosticListener(EntityFrameworkDiagnosticListener.DiagnosticSourceName);
        using var command = new SqliteCommand("select 1");
        var reference = SubscribeInCollectibleContext(source, command, timing);

        AssertCollected(reference);
        GC.KeepAlive(source);
        GC.KeepAlive(command);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisposedCollectibleProvidersDoNotRetainOtherLoadContexts(bool startCommand)
    {
        using var source = new DiagnosticListener(EntityFrameworkDiagnosticListener.DiagnosticSourceName);
        var remainingReference = UnloadProvidersInOrder(source, startCommand);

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
    private static WeakReference UnloadProvidersInOrder(DiagnosticListener source, bool startCommand)
    {
        var remainingContext = new AssemblyLoadContext("EFCore remaining instrumentation", isCollectible: true);
        try
        {
            AssertCollected(UnloadEarlierProvider(source, remainingContext, startCommand));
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
        bool startCommand)
    {
        var earlierContext = new AssemblyLoadContext("EFCore earlier instrumentation", isCollectible: true);
        try
        {
            using var earlier = CreateCollectibleProvider(earlierContext);
            using var remaining = CreateCollectibleProvider(remainingContext);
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

    private static TracerProvider CreateCollectibleProvider(AssemblyLoadContext context)
    {
        var assembly = LoadCollectibleInstrumentation(context);
        var extensions = assembly.GetType("OpenTelemetry.Trace.TracerProviderBuilderExtensions", throwOnError: true)!;
        var addInstrumentation = extensions.GetMethod("AddEntityFrameworkCoreInstrumentation", [typeof(TracerProviderBuilder)])!;
        var builder = Sdk.CreateTracerProviderBuilder().SetSampler(new AlwaysOnSampler());
        addInstrumentation.Invoke(null, [builder]);
        return builder.Build();
    }

    private static Assembly LoadCollectibleInstrumentation(AssemblyLoadContext context)
    {
        using var assemblyStream = typeof(DiagnosticSourceSubscriberTests).Assembly
            .GetManifestResourceStream("CollectibleInstrumentation.dll");
        Assert.NotNull(assemblyStream);
        return context.LoadFromStream(assemblyStream);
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
        UnloadTiming timing)
    {
        var loadContext = new AssemblyLoadContext("EFCore completion subscription test", isCollectible: true);
        var unloaded = false;
        Thread? unloadWorker = null;
        Exception? unloadFailure = null;
        var unloadedBeforePublicationReturned = false;
        try
        {
            var assembly = LoadCollectibleInstrumentation(loadContext);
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
                        unloadWorker = new Thread(() =>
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
                        unloadWorker.Start();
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
                onEventWritten.Invoke(instance, [EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuting, payload]);

                if (timing == UnloadTiming.DuringSubscription)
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
            this.OnSubscribed?.Invoke();
            return subscription;
        }
    }

    private sealed class TestListenerHandler(string name) : ListenerHandler(name);
}

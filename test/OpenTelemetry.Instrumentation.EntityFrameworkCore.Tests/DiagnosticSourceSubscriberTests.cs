// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Microsoft.Data.Sqlite;
using OpenTelemetry.Instrumentation.EntityFrameworkCore.Implementation;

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

        for (var i = 0; i < 10 && reference.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(reference.IsAlive);
        GC.KeepAlive(source);
        GC.KeepAlive(command);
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
            var assembly = loadContext.LoadFromAssemblyPath(typeof(EntityFrameworkDiagnosticListener).Assembly.Location);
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

                    return timing == UnloadTiming.AfterCompletion;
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

            if (timing == UnloadTiming.AfterCompletion)
            {
                var payload = new { Command = command, CommandId = Guid.NewGuid() };
                var onEventWritten = listener.GetMethod(nameof(EntityFrameworkDiagnosticListener.OnEventWritten))!;
                onEventWritten.Invoke(instance, [EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuting, payload]);
                var activity = Activity.Current;
                Assert.NotNull(activity);
                Assert.False(activity.IsStopped);

                source.Write(EntityFrameworkDiagnosticListener.EntityFrameworkCoreCommandExecuted, payload);
                Assert.True(activity.IsStopped);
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

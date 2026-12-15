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
    [InlineData(UnloadTiming.AfterCompletion, CurrentInstrumentationResource)]
    [InlineData(UnloadTiming.DuringSubscription, CurrentInstrumentationResource)]
    [InlineData(UnloadTiming.DuringSourcePublication, CurrentInstrumentationResource)]
#if NET11_0_OR_GREATER
    // The .NET Standard asset uses the Microsoft.Extensions 11 dependencies.
    [InlineData(UnloadTiming.AfterCompletion, NetStandardInstrumentationResource)]
    [InlineData(UnloadTiming.DuringSubscription, NetStandardInstrumentationResource)]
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

    private sealed class TestListenerHandler(string name) : ListenerHandler(name);
}

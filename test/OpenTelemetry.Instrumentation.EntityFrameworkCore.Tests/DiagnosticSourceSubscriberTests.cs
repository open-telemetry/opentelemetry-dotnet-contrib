// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Data.Common;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Microsoft.Data.Sqlite;
using OpenTelemetry.Instrumentation.EntityFrameworkCore.Implementation;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.EntityFrameworkCore.Tests;

public class DiagnosticSourceSubscriberTests
{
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
    public void ReleasesRemainingSubscriptionsWhenDisposalThrows()
    {
        var exception = new InvalidOperationException("Subscription disposal failed.");
        using var throwingSource = new CallbackDiagnosticListener("EntityFrameworkCore.Tests.ThrowingDisposal")
        {
            OnUnsubscribed = () => throw exception,
        };
        using var otherSource = new DiagnosticListener("EntityFrameworkCore.Tests.OtherDisposal");
        using var subscriber = new DiagnosticSourceSubscriber(
            static source => new TestListenerHandler(source.Name),
            static (_, _, _) => true,
            static (_, _, _) => { });
        subscriber.OnNext(throwingSource);
        subscriber.OnNext(otherSource);

        Assert.Same(exception, Assert.Throws<InvalidOperationException>(subscriber.Dispose));
        Assert.False(throwingSource.IsEnabled("TestEvent"));
        Assert.False(otherSource.IsEnabled("TestEvent"));
    }

    [Fact]
    public void DisposalCallbackCanWaitForLateSubscription()
    {
        var timeout = TimeSpan.FromSeconds(10);
        var cancellationToken = TestContext.Current.CancellationToken;
        using var lateSubscribeStarted = new ManualResetEventSlim();
        using var resumeLateSubscribe = new ManualResetEventSlim();
        using var firstSource = new CallbackDiagnosticListener("EntityFrameworkCore.Tests.WaitingDisposal");
        using var lateSource = new CallbackDiagnosticListener("EntityFrameworkCore.Tests.LateSubscription")
        {
            OnSubscribed = () =>
            {
                lateSubscribeStarted.Set();
                Assert.True(resumeLateSubscribe.Wait(timeout, cancellationToken));
            },
        };
        using var subscriber = new DiagnosticSourceSubscriber(
            static source => new TestListenerHandler(source.Name),
            static (_, _, _) => true,
            static (_, _, _) => { });
        Exception? workerError = null;
        var worker = new Thread(() =>
        {
            try
            {
                subscriber.OnNext(lateSource);
            }
            catch (Exception ex)
            {
                workerError = ex;
            }
        })
        {
            IsBackground = true,
        };
        firstSource.OnUnsubscribed = () =>
        {
            resumeLateSubscribe.Set();
            Assert.True(worker.Join(timeout));
        };
        subscriber.OnNext(firstSource);
        worker.Start();

        try
        {
            Assert.True(lateSubscribeStarted.Wait(timeout, cancellationToken));
            subscriber.Dispose();
        }
        finally
        {
            resumeLateSubscribe.Set();
            Assert.True(worker.Join(timeout));
        }

        Assert.Null(workerError);
        Assert.False(firstSource.IsEnabled("TestEvent"));
        Assert.False(lateSource.IsEnabled("TestEvent"));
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
    private static WeakReference<DiagnosticSourceListener> SubscribeBeforeCompletionObserver(DiagnosticListener source)
    {
        var observer = new DiagnosticSourceListener(new TestListenerHandler(source.Name), static (_, _, _) => { });
        using var subscription = source.Subscribe(observer);

        _ = new EntityFrameworkDiagnosticListener(source, options: null);
        return new(observer);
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

        public Action? OnUnsubscribed { get; set; }

        public override IDisposable Subscribe(
            IObserver<KeyValuePair<string, object?>> observer,
            Func<string, object?, object?, bool>? isEnabled)
        {
            var subscription = base.Subscribe(observer, isEnabled);
            try
            {
                this.OnSubscribed?.Invoke();
                return this.OnUnsubscribed is { } onUnsubscribed
                    ? new CallbackSubscription(subscription, onUnsubscribed)
                    : subscription;
            }
            catch
            {
                subscription.Dispose();
                throw;
            }
        }

        private sealed class CallbackSubscription(IDisposable subscription, Action onUnsubscribed) : IDisposable
        {
            public void Dispose()
            {
                subscription.Dispose();
                onUnsubscribed();
            }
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

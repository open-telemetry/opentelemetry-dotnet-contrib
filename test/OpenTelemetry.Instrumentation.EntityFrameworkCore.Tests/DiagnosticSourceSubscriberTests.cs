// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Runtime.CompilerServices;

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

    private sealed class TestListenerHandler(string name) : ListenerHandler(name)
    {
    }
}

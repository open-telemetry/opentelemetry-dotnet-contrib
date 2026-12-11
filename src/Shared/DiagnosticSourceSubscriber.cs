// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using OpenTelemetry.Internal;

namespace OpenTelemetry.Instrumentation;

internal sealed class DiagnosticSourceSubscriber : IDisposable, IObserver<DiagnosticListener>
{
    private readonly List<IDisposable> listenerSubscriptions;
    private readonly Func<DiagnosticListener, ListenerHandler?> handlerFactory;
    private readonly Func<string, object?, object?, bool>? isEnabledFilter;
    private readonly Action<string, string, Exception> logUnknownException;
    private long disposed;
    private int subscriptionStarted;
    private IDisposable? allSourcesSubscription;

    public DiagnosticSourceSubscriber(
        ListenerHandler handler,
        Func<string, object?, object?, bool>? isEnabledFilter,
        Action<string, string, Exception> logUnknownException)
        : this(_ => handler, value => handler.SourceName == value.Name, isEnabledFilter, logUnknownException)
    {
    }

    public DiagnosticSourceSubscriber(
        Func<string, ListenerHandler> handlerFactory,
        Func<DiagnosticListener, bool> diagnosticSourceFilter,
        Func<string, object?, object?, bool>? isEnabledFilter,
        Action<string, string, Exception> logUnknownException)
        : this(value => diagnosticSourceFilter(value) ? handlerFactory(value.Name) : null, isEnabledFilter, logUnknownException)
    {
        Guard.ThrowIfNull(handlerFactory);
    }

    public DiagnosticSourceSubscriber(
        Func<DiagnosticListener, ListenerHandler?> handlerFactory,
        Func<string, object?, object?, bool>? isEnabledFilter,
        Action<string, string, Exception> logUnknownException)
    {
        Guard.ThrowIfNull(handlerFactory);

        this.listenerSubscriptions = [];
        this.handlerFactory = handlerFactory;
        this.isEnabledFilter = isEnabledFilter;
        this.logUnknownException = logUnknownException;
    }

    public void Subscribe()
    {
        if (Interlocked.Read(ref this.disposed) != 0
            || Interlocked.CompareExchange(ref this.subscriptionStarted, 1, 0) != 0)
        {
            return;
        }

        try
        {
            Volatile.Write(ref this.allSourcesSubscription, DiagnosticListener.AllListeners.Subscribe(this));
        }
        catch
        {
            Volatile.Write(ref this.subscriptionStarted, 0);
            throw;
        }

        // AllListeners can call OnNext before returning the subscription.
        if (Interlocked.Read(ref this.disposed) != 0)
        {
            Interlocked.Exchange(ref this.allSourcesSubscription, null)?.Dispose();
        }
    }

    public void OnNext(DiagnosticListener value)
    {
        if (Interlocked.Read(ref this.disposed) == 0 && this.handlerFactory(value) is { } handler)
        {
            var listener = new DiagnosticSourceListener(handler, this.logUnknownException);
            var subscription = this.isEnabledFilter == null
                ? value.Subscribe(listener)
                : value.Subscribe(listener, this.isEnabledFilter);

            lock (this.listenerSubscriptions)
            {
                if (Interlocked.Read(ref this.disposed) == 0)
                {
                    this.listenerSubscriptions.Add(subscription);
                    return;
                }
            }

            subscription.Dispose();
        }
    }

    public void OnCompleted()
    {
    }

    public void OnError(Exception error)
    {
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        this.Dispose(true);
        GC.SuppressFinalize(this);
    }

    private void Dispose(bool disposing)
    {
        if (Interlocked.CompareExchange(ref this.disposed, 1, 0) == 1)
        {
            return;
        }

        lock (this.listenerSubscriptions)
        {
            if (disposing)
            {
                foreach (var listenerSubscription in this.listenerSubscriptions)
                {
                    listenerSubscription?.Dispose();
                }
            }

            this.listenerSubscriptions.Clear();
        }

        var allSourcesSubscription = Interlocked.Exchange(ref this.allSourcesSubscription, null);
        if (disposing)
        {
            allSourcesSubscription?.Dispose();
        }
    }
}

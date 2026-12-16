// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Runtime.ExceptionServices;
using OpenTelemetry.Internal;

namespace OpenTelemetry.Instrumentation;

internal sealed class DiagnosticSourceSubscriber : IDisposable, IObserver<DiagnosticListener>
{
    private readonly object gate = new();
    private readonly Func<DiagnosticListener, ListenerHandler?> handlerFactory;
    private readonly Func<string, object?, object?, bool>? isEnabledFilter;
    private readonly Action<string, string, Exception> logUnknownException;
    private List<IDisposable>? listenerSubscriptions = [];
    private IDisposable? allSourcesSubscription;
    private bool subscriptionStarted;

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

        this.handlerFactory = handlerFactory;
        this.isEnabledFilter = isEnabledFilter;
        this.logUnknownException = logUnknownException;
    }

    public void Subscribe()
    {
        lock (this.gate)
        {
            if (this.listenerSubscriptions == null || this.subscriptionStarted)
            {
                return;
            }

            this.subscriptionStarted = true;
        }

        IDisposable subscription;
        try
        {
            // AllListeners can call OnNext before returning the subscription.
            subscription = DiagnosticListener.AllListeners.Subscribe(this);
        }
        catch
        {
            lock (this.gate)
            {
                this.subscriptionStarted = false;
            }

            throw;
        }

        lock (this.gate)
        {
            if (this.listenerSubscriptions != null)
            {
                this.allSourcesSubscription = subscription;
                return;
            }
        }

        subscription.Dispose();
    }

    public void OnNext(DiagnosticListener value)
    {
        lock (this.gate)
        {
            if (this.listenerSubscriptions == null)
            {
                return;
            }
        }

        if (this.handlerFactory(value) is not { } handler)
        {
            return;
        }

        var listener = new DiagnosticSourceListener(handler, this.logUnknownException);
        var subscription = this.isEnabledFilter == null
            ? value.Subscribe(listener)
            : value.Subscribe(listener, this.isEnabledFilter);

        lock (this.gate)
        {
            if (this.listenerSubscriptions != null)
            {
                this.listenerSubscriptions.Add(subscription);
                return;
            }
        }

        subscription.Dispose();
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
        List<IDisposable> subscriptions;
        IDisposable? allSources;
        lock (this.gate)
        {
            if (this.listenerSubscriptions is not { } activeSubscriptions)
            {
                return;
            }

            subscriptions = activeSubscriptions;
            this.listenerSubscriptions = null;
            allSources = this.allSourcesSubscription;
            this.allSourcesSubscription = null;
        }

        ExceptionDispatchInfo? error = null;
        foreach (var subscription in subscriptions)
        {
            try
            {
                subscription.Dispose();
            }
            catch (Exception ex)
            {
                error ??= ExceptionDispatchInfo.Capture(ex);
            }
        }

        try
        {
            allSources?.Dispose();
        }
        catch (Exception ex)
        {
            error ??= ExceptionDispatchInfo.Capture(ex);
        }

        error?.Throw();
    }
}

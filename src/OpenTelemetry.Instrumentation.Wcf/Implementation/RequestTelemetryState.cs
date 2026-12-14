// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using OpenTelemetry.Context;

namespace OpenTelemetry.Instrumentation.Wcf.Implementation;

internal sealed class RequestTelemetryState
{
    private const int SendInProgress = 0;
    private const int SendCompleted = 1;
    private const int ChannelClosedDuringSend = 2;

    // Flow only an identity so a copied execution context cannot retain the request state or channel.
    private static readonly AsyncLocal<object?> CurrentRequest = new();

    private readonly object beginSync = new();
    private readonly object? suppressionBeforeScope;
    private readonly object? requestSuppression;
    private int completed;
    private int sendState;
    private bool suppressionScopeDisposed;
    private int callbackReservations;
    private object? requestToken;
    private object? previousRequestToken;
    private object? previousSuppressionOwner;

    public RequestTelemetryState(bool suppressDownstreamInstrumentation = false)
        : this(suppressDownstreamInstrumentation ? ClientChannelExecutionContext.GetExplicitSuppressionValues() : null)
    {
    }

    internal RequestTelemetryState((object Sdk, object Wcf)? suppressionValues)
    {
        // A shared SDK suppression value cannot be distinguished from an application scope.
        // Leave downstream instrumentation enabled when we cannot safely unwind our own scope.
        if (suppressionValues is { } values)
        {
            this.suppressionBeforeScope = ClientChannelExecutionContext.GetSuppressionValue();
            this.SuppressionScope = ClientChannelExecutionContext.BeginRequestSuppression(values, out this.requestSuppression);
        }
    }

    public bool CanCompleteInCurrentContext => this.Activity is { } activity
        ? ReferenceEquals(Activity.Current, activity)
            || (this.HasCurrentRequestToken
                && activity.IsStopped
                && Activity.Current is { IsStopped: true } parent
                && ReferenceEquals(parent, activity.Parent))
        : this.SuppressionScope == null || this.HasCurrentRequestToken;

    public bool OwnsCurrentSuppression => this.HasCurrentRequestToken
        && this.requestSuppression != null
        && ReferenceEquals(RuntimeContext.GetValue(ClientChannelExecutionContext.SuppressionSlotName), this.requestSuppression)
        && (ClientChannelExecutionContext.SuppressionFlows
            || ReferenceEquals(ClientChannelExecutionContext.ThreadLocalSuppressionOwner, this.requestToken));

    public bool IsCompleted => Volatile.Read(ref this.completed) != 0;

    public IDisposable? SuppressionScope { get; }

    public Activity? Activity { get; set; }

    public Baggage RequestBaggage { get; set; }

    public bool IsOneWay { get; set; }

    public string? MessageId { get; set; }

    /// <summary>
    /// Gets or sets the object (the channel) that sent the request, used to release its outstanding requests when it closes.
    /// </summary>
    public object? Owner { get; set; }

    public object? ReplyCorrelationScope { get; set; }

    private bool HasCurrentRequestToken => this.requestToken != null && ReferenceEquals(CurrentRequest.Value, this.requestToken);

    public void EnterContext()
    {
        this.previousRequestToken = CurrentRequest.Value;
        CurrentRequest.Value = this.requestToken ??= new();

        if (this.SuppressionScope != null && !ClientChannelExecutionContext.SuppressionFlows)
        {
            this.previousSuppressionOwner = ClientChannelExecutionContext.ThreadLocalSuppressionOwner;
            ClientChannelExecutionContext.ThreadLocalSuppressionOwner = this.requestToken;
        }
    }

    public void LeaveContext()
    {
        if (this.HasCurrentRequestToken)
        {
            CurrentRequest.Value = this.previousRequestToken;
            if (ReferenceEquals(ClientChannelExecutionContext.ThreadLocalSuppressionOwner, this.requestToken))
            {
                ClientChannelExecutionContext.ThreadLocalSuppressionOwner = this.previousSuppressionOwner;
            }
        }
    }

    public bool ReserveCallbackContext()
    {
        // The marker also identifies sampled requests when the inner channel has changed Activity.Current.
        if (!this.HasCurrentRequestToken
            && (this.Activity is not { } activity || !ReferenceEquals(Activity.Current, activity)))
        {
            return false;
        }

        lock (this.beginSync)
        {
            ++this.callbackReservations;
        }

        return true;
    }

    public void ReleaseCallbackContext()
    {
        var ownsRequestContext = this.HasCurrentRequestToken;
        var ownsCurrentSuppression = this.OwnsCurrentSuppression;
        IDisposable? suppressionScope;
        bool completed;
        bool restoreSuppression;
        lock (this.beginSync)
        {
            --this.callbackReservations;
            completed = this.completed != 0;
            restoreSuppression = completed && ownsCurrentSuppression;
            suppressionScope = restoreSuppression && this.callbackReservations == 0 ? this.TakeSuppressionScope() : null;
        }

        if (completed)
        {
            this.LeaveContext();
            if (restoreSuppression)
            {
                this.RestoreSuppression(suppressionScope);
            }

            this.RestoreActivityAfterCompletion(restoreStoppedParent: ownsRequestContext);
        }
    }

    public void RestoreOwnedSuppression()
    {
        IDisposable? suppressionScope;
        lock (this.beginSync)
        {
            suppressionScope = this.callbackReservations == 0 ? this.TakeSuppressionScope() : null;
        }

        this.RestoreSuppression(suppressionScope);
    }

    public void RestoreOwningContextIfCompleted()
    {
        if (!this.IsCompleted)
        {
            return;
        }

        var ownsRequestContext = this.HasCurrentRequestToken;
        var ownsCurrentSuppression = this.OwnsCurrentSuppression;
        this.LeaveContext();
        if (ownsCurrentSuppression)
        {
            this.RestoreOwnedSuppression();
        }

        this.RestoreActivityAfterCompletion(restoreStoppedParent: ownsRequestContext);
    }

    public void RestoreActivityAfterCompletion(bool restoreStoppedParent)
    {
        if (this.Activity is not { } activity)
        {
            return;
        }

        var current = Activity.Current;
        var parent = activity.Parent;

        // Stop can restore a parent that already stopped in another context.
        if (ReferenceEquals(current, activity)
            || (restoreStoppedParent && current is { IsStopped: true } && ReferenceEquals(current, parent)))
        {
            ClientChannelExecutionContext.RestoreActivity(parent);
        }
    }

    /// <summary>
    /// Called when the channel that sent the request has closed or faulted. If the send has not finished yet,
    /// completion is deferred so that the send's own failure path can report why it failed.
    /// </summary>
    /// <returns><see langword="true"/> if completion was deferred until the send finishes.</returns>
    public bool TryDeferCompletionWhileSending()
        => Interlocked.CompareExchange(ref this.sendState, ChannelClosedDuringSend, SendInProgress) == SendInProgress;

    /// <summary>
    /// Called when the send of the request has finished without failing.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> if the channel closed or faulted while the send was in progress,
    /// in which case the request is no longer tracked and must be completed by the caller.
    /// </returns>
    public bool MarkSendCompleted()
        => Interlocked.CompareExchange(ref this.sendState, SendCompleted, SendInProgress) == ChannelClosedDuringSend;

    public bool TryMarkCompleted()
    {
        lock (this.beginSync)
        {
            if (this.completed != 0)
            {
                return false;
            }

            Volatile.Write(ref this.completed, 1);
            return true;
        }
    }

    private void RestoreSuppression(IDisposable? suppressionScope)
    {
        if (suppressionScope != null)
        {
            suppressionScope.Dispose();
        }
        else
        {
            // A callback can reserve the one-shot disposable, or another owning copy can dispose it.
            // This copy still needs to restore its own SDK slot.
            RuntimeContext.SetValue(ClientChannelExecutionContext.SuppressionSlotName, this.suppressionBeforeScope);
        }
    }

    private IDisposable? TakeSuppressionScope()
    {
        if (this.suppressionScopeDisposed)
        {
            return null;
        }

        this.suppressionScopeDisposed = true;
        return this.SuppressionScope;
    }
}

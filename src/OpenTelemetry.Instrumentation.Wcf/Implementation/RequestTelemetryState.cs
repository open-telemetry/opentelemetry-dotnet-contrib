// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;

namespace OpenTelemetry.Instrumentation.Wcf.Implementation;

internal sealed class RequestTelemetryState
{
    private const int SendInProgress = 0;
    private const int SendCompleted = 1;
    private const int ChannelClosedDuringSend = 2;

    // Flow only an identity so a copied execution context cannot retain the request state or channel.
    private static readonly AsyncLocal<object?> CurrentRequest = new();

    private int completed;
    private int sendState;
    private object? requestToken;
    private object? previousRequestToken;

    public RequestTelemetryState(bool suppressDownstreamInstrumentation = false)
    {
        this.SuppressDownstreamInstrumentation = suppressDownstreamInstrumentation;
    }

    public bool CanCompleteInCurrentContext => this.Activity is { } activity
        ? ReferenceEquals(Activity.Current, activity)
            || (this.HasCurrentRequestToken
                && activity.IsStopped
                && Activity.Current is { IsStopped: true } parent
                && ReferenceEquals(parent, activity.Parent))
        : this.HasCurrentRequestToken;

    public bool IsCurrentRequestContext => this.HasCurrentRequestToken
        || (this.Activity is { } activity && ReferenceEquals(Activity.Current, activity));

    public bool IsCompleted => Volatile.Read(ref this.completed) != 0;

    public object? RequestToken => this.requestToken;

    public bool SuppressDownstreamInstrumentation { get; }

    public bool WasSuppressedAtStart { get; set; }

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

    public IDisposable? BeginDownstreamSuppression()
        => this.SuppressDownstreamInstrumentation && !Sdk.SuppressInstrumentation
            ? SuppressInstrumentationScope.Begin()
            : null;

    public void EnterContext()
    {
        this.previousRequestToken = CurrentRequest.Value;
        CurrentRequest.Value = this.requestToken ??= new();
    }

    public void LeaveContext()
    {
        if (this.HasCurrentRequestToken)
        {
            CurrentRequest.Value = this.previousRequestToken;
        }
    }

    public void RestoreOwningContextIfCompleted()
    {
        if (!this.IsCompleted)
        {
            return;
        }

        var ownsRequestContext = this.HasCurrentRequestToken;
        this.LeaveContext();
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

    public bool TryMarkCompleted() => Interlocked.Exchange(ref this.completed, 1) == 0;
}

// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;

namespace OpenTelemetry.Instrumentation.Wcf.Implementation;

internal sealed class AsyncResultWithTelemetryState : IAsyncResult
{
    // Flow only an identity so a task started by a callback cannot retain its result's telemetry.
    private static readonly AsyncLocal<object?> ActiveCallbackToken = new();

    [ThreadStatic]
    private static CallbackContext? activeCallbackContext;

    public AsyncResultWithTelemetryState(IAsyncResult inner, RequestTelemetryState telemetryState)
    {
        this.Inner = inner;
        this.TelemetryState = telemetryState;
    }

    public IAsyncResult Inner { get; }

    public RequestTelemetryState TelemetryState { get; }

    object? IAsyncResult.AsyncState => this.Inner.AsyncState;

    WaitHandle IAsyncResult.AsyncWaitHandle => this.Inner.AsyncWaitHandle;

    bool IAsyncResult.CompletedSynchronously => this.Inner.CompletedSynchronously;

    bool IAsyncResult.IsCompleted => this.Inner.IsCompleted;

    public static bool IsInApplicationCallback(RequestTelemetryState telemetryState)
        => ReferenceEquals(GetActiveCallbackContext()?.Result.TelemetryState, telemetryState);

    public static AsyncCallback? GetAsyncCallback(
        AsyncCallback? innerCallback,
        RequestTelemetryState telemetryState,
        ClientChannelExecutionContext.Snapshot callerContext,
        ClientChannelExecutionContext.BeginInvocation? beginInvocation)
    {
        if (innerCallback == null)
        {
            return null;
        }

        return ar =>
        {
            var result = new AsyncResultWithTelemetryState(ar, telemetryState);
            if (!telemetryState.IsCurrentRequestContext)
            {
                innerCallback(result);
                return;
            }

            try
            {
                // Only replace the dispatcher's context when it carries WCF state for this request.
                var innerActivity = Activity.Current;
                var innerBaggage = Baggage.Current;
                callerContext.Run(
                    () =>
                    {
                        telemetryState.LeaveContext();
                        var previousContext = activeCallbackContext;
                        var previousToken = ActiveCallbackToken.Value;
                        var callbackContext = new CallbackContext(result, Activity.Current, innerActivity, innerBaggage, previousContext);
                        try
                        {
                            activeCallbackContext = callbackContext;
                            ActiveCallbackToken.Value = callbackContext.Token;
                            innerCallback(result);
                        }
                        finally
                        {
                            ActiveCallbackToken.Value = previousToken;
                            activeCallbackContext = previousContext;
                        }
                    },
                    beginInvocation!);
            }
            finally
            {
                telemetryState.RestoreOwningContextIfCompleted();
            }
        };
    }

    public void EndInInnerContext(Action end)
    {
        var context = GetActiveCallbackContext();

        // End may receive the wrapper returned by Begin or the separate callback wrapper.
        var suppressDownstream = this.TelemetryState.SuppressDownstreamInstrumentation;
        var ownsCallbackContext = context != null
            && ReferenceEquals(this.TelemetryState, context.Result.TelemetryState)
            && ReferenceEquals(this.Inner, context.Result.Inner)
            && ReferenceEquals(Activity.Current, context.ApplicationActivity);
        if (!suppressDownstream && !ownsCallbackContext)
        {
            end();
            return;
        }

        void EndWithTelemetry()
        {
            if (ownsCallbackContext)
            {
                var callback = context!;

                // Restore only the activity displaced by this callback while it is still active.
                if (callback.InnerActivity is not { IsStopped: true })
                {
                    Activity.Current = callback.InnerActivity;
                }

                ClientChannelExecutionContext.SetDetachedBaggage(callback.InnerBaggage);
            }

            using var suppression = this.TelemetryState.BeginDownstreamSuppression();
            end();
        }

        if (ownsCallbackContext)
        {
            ClientChannelExecutionContext.RunWithBaggageRestoration(EndWithTelemetry);
        }
        else
        {
            ClientChannelExecutionContext.RunWithDetachedBaggage(EndWithTelemetry);
        }
    }

    private static CallbackContext? GetActiveCallbackContext()
    {
        var token = ActiveCallbackToken.Value;
        var context = activeCallbackContext;
        while (context != null && !ReferenceEquals(token, context.Token))
        {
            context = context.Previous;
        }

        return context;
    }

    private sealed class CallbackContext(
        AsyncResultWithTelemetryState result,
        Activity? applicationActivity,
        Activity? innerActivity,
        Baggage innerBaggage,
        CallbackContext? previous)
    {
        public object Token { get; } = new();

        public AsyncResultWithTelemetryState Result { get; } = result;

        public Activity? ApplicationActivity { get; } = applicationActivity;

        public Activity? InnerActivity { get; } = innerActivity;

        public Baggage InnerBaggage { get; } = innerBaggage;

        public CallbackContext? Previous { get; } = previous;
    }
}

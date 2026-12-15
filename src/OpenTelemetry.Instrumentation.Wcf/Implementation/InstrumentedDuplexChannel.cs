// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.ServiceModel;
using System.ServiceModel.Channels;
using OpenTelemetry.Internal;

namespace OpenTelemetry.Instrumentation.Wcf.Implementation;

internal class InstrumentedDuplexChannel : InstrumentedChannel<IDuplexChannel>, IDuplexChannel
{
    private readonly TimeSpan telemetryTimeout;

    public InstrumentedDuplexChannel(IDuplexChannel inner, TimeSpan telemetryTimeout, object? replyCorrelationScope = null)
        : base(inner)
    {
        this.telemetryTimeout = telemetryTimeout;
        this.ReplyCorrelationScope = replyCorrelationScope ?? new();

        // When this channel closes, clean up the outstanding requests it owns.
        inner.Closed += this.OnChannelClosedOrFaulted;
        inner.Faulted += this.OnChannelClosedOrFaulted;
    }

    public EndpointAddress LocalAddress => this.Inner.LocalAddress;

    public EndpointAddress RemoteAddress => this.Inner.RemoteAddress;

    public Uri Via => this.Inner.Via;

    internal object ReplyCorrelationScope { get; }

    public void Send(Message message)
    {
        Guard.ThrowIfNull(message);

        this.SendInternal(message, this.telemetryTimeout, _ => this.Inner.Send(message));
    }

    public void Send(Message message, TimeSpan timeout)
    {
        Guard.ThrowIfNull(message);

        this.SendInternal(message, timeout, _ => this.Inner.Send(message, timeout));
    }

    public IAsyncResult BeginSend(Message message, AsyncCallback? callback, object? state)
    {
        Guard.ThrowIfNull(message);

        return this.SendInternal(message, this.telemetryTimeout, (cb, s) => this.Inner.BeginSend(message, cb, s), callback, state);
    }

    public IAsyncResult BeginSend(Message message, TimeSpan timeout, AsyncCallback? callback, object? state)
    {
        Guard.ThrowIfNull(message);

        return this.SendInternal(message, timeout, (cb, s) => this.Inner.BeginSend(message, timeout, cb, s), callback, state);
    }

    public void EndSend(IAsyncResult result)
    {
        Guard.ThrowIfNull(result);

        var asyncResult = (AsyncResultWithTelemetryState)result;
        try
        {
            asyncResult.EndInInnerContext(() => this.Inner.EndSend(asyncResult.Inner));
            if (asyncResult.TelemetryState.IsOneWay)
            {
                ClientChannelInstrumentation.AfterRequestCompleted(null, asyncResult.TelemetryState);
            }
            else
            {
                OnSendCompleted(asyncResult.TelemetryState);
            }
        }
        catch (Exception ex)
        {
            RequestTelemetryStateTracker.RemoveTelemetryState(asyncResult.TelemetryState);
            ClientChannelInstrumentation.AfterRequestCompleted(null, asyncResult.TelemetryState, ex);
            throw;
        }
    }

    public Message Receive()
    {
        var message = this.Inner.Receive();
        this.HandleReceivedMessage(message);
        return message;
    }

    public Message Receive(TimeSpan timeout)
    {
        var message = this.Inner.Receive(timeout);
        this.HandleReceivedMessage(message);
        return message;
    }

    public IAsyncResult BeginReceive(AsyncCallback? callback, object? state)
    {
        return this.Inner.BeginReceive(callback, state);
    }

    public IAsyncResult BeginReceive(TimeSpan timeout, AsyncCallback? callback, object? state)
    {
        return this.Inner.BeginReceive(timeout, callback, state);
    }

    public Message EndReceive(IAsyncResult result)
    {
        Guard.ThrowIfNull(result);

        var message = this.Inner.EndReceive(result);
        this.HandleReceivedMessage(message);
        return message;
    }

    public bool TryReceive(TimeSpan timeout, out Message message)
    {
        var returnValue = this.Inner.TryReceive(timeout, out message);
        this.HandleReceivedMessage(message);
        return returnValue;
    }

    public IAsyncResult BeginTryReceive(TimeSpan timeout, AsyncCallback? callback, object? state)
    {
        return this.Inner.BeginTryReceive(timeout, callback, state);
    }

    public bool EndTryReceive(IAsyncResult result, out Message message)
    {
        Guard.ThrowIfNull(result);

        var returnValue = this.Inner.EndTryReceive(result, out message);
        this.HandleReceivedMessage(message);
        return returnValue;
    }

    public bool WaitForMessage(TimeSpan timeout)
    {
        return this.Inner.WaitForMessage(timeout);
    }

    public IAsyncResult BeginWaitForMessage(TimeSpan timeout, AsyncCallback? callback, object? state)
    {
        return this.Inner.BeginWaitForMessage(timeout, callback, state);
    }

    public bool EndWaitForMessage(IAsyncResult result)
    {
        Guard.ThrowIfNull(result);

        return this.Inner.EndWaitForMessage(result);
    }

    private static void OnTelemetryStateTimedOut(RequestTelemetryState telemetryState)
    {
        ClientChannelInstrumentation.AfterRequestCompleted(null, telemetryState);
    }

    private static void CompleteWithoutReply(RequestTelemetryState telemetryState)
    {
        try
        {
            OnTelemetryStateTimedOut(telemetryState);
        }
        catch (Exception ex)
        {
            WcfInstrumentationEventSource.Log.TelemetryTimeoutException(ex);
        }
    }

    private static void OnSendCompleted(RequestTelemetryState telemetryState)
    {
        // The channel went away while sending, so no reply will arrive for this request.
        if (telemetryState.MarkSendCompleted())
        {
            CompleteWithoutReply(telemetryState);
        }
        else
        {
            // A reply or timeout may have completed the request in another context.
            telemetryState.RestoreOwningContextIfCompleted();
        }
    }

    private void HandleReceivedMessage(Message message)
    {
        var telemetryState = RequestTelemetryStateTracker.PopTelemetryState(message, this.ReplyCorrelationScope);
        if (telemetryState != null)
        {
            // A duplex receive can deliver another caller's reply on this thread.
            ClientChannelInstrumentation.AfterRequestCompleted(message, telemetryState);
        }
    }

    private void OnChannelClosedOrFaulted(object? sender, EventArgs e)
    {
        var telemetryStates = RequestTelemetryStateTracker.RemoveTelemetryStates(this);
        if (telemetryStates.Count == 0)
        {
            return;
        }

        foreach (var telemetryState in telemetryStates)
        {
            // A channel typically faults before the failed send throws. Leave those requests to the
            // send's failure path, which knows the exception, and complete them here only if it succeeds.
            if (!telemetryState.TryDeferCompletionWhileSending())
            {
                CompleteWithoutReply(telemetryState);
            }
        }
    }

    private IAsyncResult SendInternal(Message message, TimeSpan timeout, Func<AsyncCallback?, object?, IAsyncResult> executeSend, AsyncCallback? callback, object? state)
    {
        IAsyncResult? result = null;
        var callerContext = callback == null ? default : ClientChannelExecutionContext.Capture();
        this.SendInternal(
            message,
            timeout,
            telemetryState =>
            {
                var beginInvocation = callback == null ? null : new ClientChannelExecutionContext.BeginInvocation();
                var asyncCallback = AsyncResultWithTelemetryState.GetAsyncCallback(callback, telemetryState, callerContext, beginInvocation);
                try
                {
                    result = new AsyncResultWithTelemetryState(executeSend(asyncCallback, state), telemetryState);
                }
                finally
                {
                    beginInvocation?.Complete();
                    telemetryState.RestoreOwningContextIfCompleted();
                }
            },
            completeOneWay: false);
        return result!;
    }

    private void SendInternal(
        Message message,
        TimeSpan timeout,
        Action<RequestTelemetryState> executeSend,
        bool completeOneWay = true)
    {
        RequestTelemetryState? telemetryState = null;

        void ExecuteInChildContext()
        {
            telemetryState = ClientChannelInstrumentation.BeforeSendRequest(message, this.RemoteAddress?.Uri);
            if (!telemetryState.IsOneWay)
            {
                telemetryState.Owner = this;
                telemetryState.ReplyCorrelationScope = this.ReplyCorrelationScope;
                RequestTelemetryStateTracker.PushTelemetryState(message, telemetryState, timeout, OnTelemetryStateTimedOut);

                // WCF assigns an ID before it sends a request expecting a reply. For a raw
                // send without an ID, only the send completion is observable for telemetry.
                telemetryState.IsOneWay = telemetryState.MessageId == null;
            }

            using (telemetryState.BeginDownstreamSuppression())
            {
                executeSend(telemetryState);
            }

            if (completeOneWay)
            {
                // A synchronous send has finished. An asynchronous one finishes in EndSend.
                if (telemetryState.IsOneWay)
                {
                    ClientChannelInstrumentation.AfterRequestCompleted(null, telemetryState);
                }
                else
                {
                    OnSendCompleted(telemetryState);
                }
            }
        }

        try
        {
            // A reply may complete on another caller's thread, even when execution-context flow is suppressed.
            ClientChannelExecutionContext.RunWithBaggageRestoration(ExecuteInChildContext);
        }
        catch (Exception ex)
        {
            if (telemetryState != null)
            {
                RequestTelemetryStateTracker.RemoveTelemetryState(telemetryState);
                ClientChannelInstrumentation.AfterRequestCompleted(null, telemetryState, ex);
            }

            throw;
        }
    }
}

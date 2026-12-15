// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.ServiceModel;
using System.ServiceModel.Channels;
using OpenTelemetry.Internal;

namespace OpenTelemetry.Instrumentation.Wcf.Implementation;

internal class InstrumentedRequestChannel : InstrumentedChannel<IRequestChannel>, IRequestChannel
{
    public InstrumentedRequestChannel(IRequestChannel inner)
        : base(inner)
    {
    }

    EndpointAddress IRequestChannel.RemoteAddress => this.Inner.RemoteAddress;

    Uri IRequestChannel.Via => this.Inner.Via;

    Message IRequestChannel.Request(Message message)
    {
        Guard.ThrowIfNull(message);

        return this.RequestInternal(message, () => this.Inner.Request(message));
    }

    Message IRequestChannel.Request(Message message, TimeSpan timeout)
    {
        Guard.ThrowIfNull(message);

        return this.RequestInternal(message, () => this.Inner.Request(message, timeout));
    }

    IAsyncResult IRequestChannel.BeginRequest(Message message, TimeSpan timeout, AsyncCallback? callback, object? state)
    {
        Guard.ThrowIfNull(message);

        return this.InternalBeginRequest(message, (cb, s) => this.Inner.BeginRequest(message, timeout, cb, s), callback, state);
    }

    IAsyncResult IRequestChannel.BeginRequest(Message message, AsyncCallback? callback, object? state)
    {
        Guard.ThrowIfNull(message);

        return this.InternalBeginRequest(message, (cb, s) => this.Inner.BeginRequest(message, cb, s), callback, state);
    }

    Message IRequestChannel.EndRequest(IAsyncResult result)
    {
        Guard.ThrowIfNull(result);

        var asyncResult = (AsyncResultWithTelemetryState)result;
        Message? reply = null;
        try
        {
            asyncResult.EndInInnerContext(() => reply = this.Inner.EndRequest(asyncResult.Inner));
        }
        catch (Exception ex)
        {
            ClientChannelInstrumentation.AfterRequestCompleted(null, asyncResult.TelemetryState, ex);
            throw;
        }

        ClientChannelInstrumentation.AfterRequestCompleted(reply, asyncResult.TelemetryState);
        return reply!;
    }

    private Message RequestInternal(Message message, Func<Message> request)
    {
        Message? reply = null;
        var callerActivity = Activity.Current;
        ExceptionDispatchInfo? error = null;

        void ExecuteRequest()
        {
            var telemetryState = ClientChannelInstrumentation.BeforeSendRequest(message, ((IRequestChannel)this).RemoteAddress?.Uri);
            try
            {
                using var suppression = telemetryState.BeginDownstreamSuppression();
                reply = request();
            }
            catch (Exception ex)
            {
                ClientChannelInstrumentation.AfterRequestCompleted(null, telemetryState, ex);
                throw;
            }

            ClientChannelInstrumentation.AfterRequestCompleted(reply, telemetryState);
        }

        try
        {
            // Preserve application context changes while restoring the caller's telemetry.
            ClientChannelExecutionContext.RunWithBaggageRestoration(ExecuteRequest, isolateExecutionContext: false);
        }
        catch (Exception ex)
        {
            // Finish restoring telemetry before an application exception filter runs.
            error = ExceptionDispatchInfo.Capture(ex);
        }
        finally
        {
            ClientChannelExecutionContext.RestoreActivity(callerActivity);
        }

        error?.Throw();
        return reply!;
    }

    private IAsyncResult InternalBeginRequest(Message message, Func<AsyncCallback?, object?, IAsyncResult> beginRequestDelegate, AsyncCallback? callback, object? state)
    {
        IAsyncResult? result = null;
        var callerContext = callback == null ? default : ClientChannelExecutionContext.Capture();

        void ExecuteInChildContext()
        {
            var telemetryState = ClientChannelInstrumentation.BeforeSendRequest(message, ((IRequestChannel)this).RemoteAddress?.Uri);
            var beginInvocation = callback == null ? null : new ClientChannelExecutionContext.BeginInvocation();
            var asyncCallback = AsyncResultWithTelemetryState.GetAsyncCallback(callback, telemetryState, callerContext, beginInvocation);
            try
            {
                using var suppression = telemetryState.BeginDownstreamSuppression();
                result = new AsyncResultWithTelemetryState(beginRequestDelegate(asyncCallback, state), telemetryState);
            }
            catch (Exception ex)
            {
                ClientChannelInstrumentation.AfterRequestCompleted(null, telemetryState, ex);
                throw;
            }
            finally
            {
                beginInvocation?.Complete();
                telemetryState.RestoreOwningContextIfCompleted();
            }
        }

        ClientChannelExecutionContext.RunWithBaggageRestoration(ExecuteInChildContext);

        return result!;
    }
}

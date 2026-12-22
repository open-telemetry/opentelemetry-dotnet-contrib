// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Diagnostics.Tracing;
using Grpc.Core;
using Grpc.Core.Interceptors;
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Internal;

namespace OpenTelemetry.Instrumentation.GrpcCore;

/// <summary>
/// A client interceptor that starts and stops an Activity for each outbound RPC.
/// </summary>
/// <seealso cref="Interceptor" />
public class ClientTracingInterceptor : Interceptor
{
    /// <summary>
    /// The options.
    /// </summary>
    private readonly ClientTracingInterceptorOptions options;

    /// <summary>
    /// Initializes a new instance of the <see cref="ClientTracingInterceptor"/> class.
    /// </summary>
    /// <param name="options">The options.</param>
    public ClientTracingInterceptor(ClientTracingInterceptorOptions options)
    {
        Guard.ThrowIfNull(options);

        this.options = options;
    }

    /// <inheritdoc/>
    public override TResponse BlockingUnaryCall<TRequest, TResponse>(
        TRequest request,
        ClientInterceptorContext<TRequest, TResponse> context,
        BlockingUnaryCallContinuation<TRequest, TResponse> continuation)
    {
        Guard.ThrowIfNull(context);
        Guard.ThrowIfNull(continuation);

        ClientRpcScope<TRequest, TResponse>? rpcScope = null;

        try
        {
            rpcScope = new ClientRpcScope<TRequest, TResponse>(context, this.options);
            rpcScope.StartActivity(this.options);
            rpcScope.RecordRequest(request);
            var response = continuation(request, rpcScope.Context);
            rpcScope.RecordResponse(response);
            rpcScope.Complete();
            return response;
        }
        catch (Exception e)
        {
            rpcScope?.CompleteWithException(e);
            throw;
        }
        finally
        {
            try
            {
                rpcScope?.RestoreParentActivity();
            }
            catch (Exception observerError)
            {
                GrpcCoreInstrumentationEventSource.Log.ReportCompletionObserverFailure("activity restoration", observerError);
            }
            finally
            {
                rpcScope?.Dispose();
            }
        }
    }

    /// <inheritdoc/>
    public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
        TRequest request,
        ClientInterceptorContext<TRequest, TResponse> context,
        AsyncUnaryCallContinuation<TRequest, TResponse> continuation)
    {
        Guard.ThrowIfNull(context);
        Guard.ThrowIfNull(continuation);

        ClientRpcScope<TRequest, TResponse>? rpcScope = null;
        AsyncUnaryCall<TResponse>? responseContinuation = null;

        try
        {
#pragma warning  disable CA2000
            rpcScope = new ClientRpcScope<TRequest, TResponse>(context, this.options);
#pragma warning restore CA2000
            rpcScope.StartActivity(this.options);
            rpcScope.RecordRequest(request);
            responseContinuation = continuation(request, rpcScope.Context);
            var responseHeaders = responseContinuation.ResponseHeadersAsync;
            var responseAsync = RestoreCallerAndTrackResponse(responseContinuation.ResponseAsync, rpcScope, responseContinuation.GetStatus);

            return new AsyncUnaryCall<TResponse>(
                responseAsync,
                responseHeaders,
                responseContinuation.GetStatus,
                responseContinuation.GetTrailers,
                () => rpcScope.DisposeUnaryResponse(responseContinuation, responseContinuation.ResponseAsync, responseContinuation.GetStatus));
        }
        catch (Exception e)
        {
            CleanupFailedHandoff(responseContinuation, rpcScope, e);
            throw;
        }
    }

    /// <inheritdoc/>
    public override AsyncClientStreamingCall<TRequest, TResponse> AsyncClientStreamingCall<TRequest, TResponse>(
        ClientInterceptorContext<TRequest, TResponse> context,
        AsyncClientStreamingCallContinuation<TRequest, TResponse> continuation)
    {
        Guard.ThrowIfNull(context);
        Guard.ThrowIfNull(continuation);

        ClientRpcScope<TRequest, TResponse>? rpcScope = null;
        AsyncClientStreamingCall<TRequest, TResponse>? responseContinuation = null;

        try
        {
#pragma warning disable CA2000
            rpcScope = new ClientRpcScope<TRequest, TResponse>(context, this.options);
#pragma warning restore CA2000
            rpcScope.StartActivity(this.options, synchronizeRequestEvents: true);
            responseContinuation = continuation(rpcScope.Context);
            var clientRequestStreamProxy = new ClientStreamWriterProxy<TRequest>(
                responseContinuation.RequestStream,
                rpcScope.RecordRequest,
                rpcScope.CompleteWithException);

            var responseHeaders = responseContinuation.ResponseHeadersAsync;
            var responseAsync = RestoreCallerAndTrackResponse(responseContinuation.ResponseAsync, rpcScope, responseContinuation.GetStatus);

            return new AsyncClientStreamingCall<TRequest, TResponse>(
                clientRequestStreamProxy,
                responseAsync,
                responseHeaders,
                responseContinuation.GetStatus,
                responseContinuation.GetTrailers,
                () => rpcScope.DisposeUnaryResponse(responseContinuation, responseContinuation.ResponseAsync, responseContinuation.GetStatus));
        }
        catch (Exception e)
        {
            CleanupFailedHandoff(responseContinuation, rpcScope, e);
            throw;
        }
    }

    /// <inheritdoc/>
    public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(
        TRequest request,
        ClientInterceptorContext<TRequest, TResponse> context,
        AsyncServerStreamingCallContinuation<TRequest, TResponse> continuation)
    {
        Guard.ThrowIfNull(context);
        Guard.ThrowIfNull(continuation);

        ClientRpcScope<TRequest, TResponse>? rpcScope = null;
        AsyncServerStreamingCall<TResponse>? responseContinuation = null;

        try
        {
#pragma warning disable CA2000
            rpcScope = new ClientRpcScope<TRequest, TResponse>(context, this.options);
#pragma warning restore CA2000
            rpcScope.StartActivity(this.options);
            rpcScope.RecordRequest(request);
            responseContinuation = continuation(request, rpcScope.Context);

            var responseStreamProxy = rpcScope.TrackResponseStream(responseContinuation.ResponseStream, responseContinuation.GetStatus);

            var call = new AsyncServerStreamingCall<TResponse>(
                responseStreamProxy,
                responseContinuation.ResponseHeadersAsync,
                responseContinuation.GetStatus,
                responseContinuation.GetTrailers,
                () => rpcScope.DisposeResponseStream(responseContinuation, responseContinuation.GetStatus));

            rpcScope.RestoreParentActivity();
            return call;
        }
        catch (Exception e)
        {
            CleanupFailedHandoff(responseContinuation, rpcScope, e);
            throw;
        }
    }

    /// <inheritdoc/>
    public override AsyncDuplexStreamingCall<TRequest, TResponse> AsyncDuplexStreamingCall<TRequest, TResponse>(
        ClientInterceptorContext<TRequest, TResponse> context,
        AsyncDuplexStreamingCallContinuation<TRequest, TResponse> continuation)
    {
        Guard.ThrowIfNull(context);
        Guard.ThrowIfNull(continuation);

        ClientRpcScope<TRequest, TResponse>? rpcScope = null;
        AsyncDuplexStreamingCall<TRequest, TResponse>? responseContinuation = null;

        try
        {
#pragma warning disable CA2000
            rpcScope = new ClientRpcScope<TRequest, TResponse>(context, this.options);
#pragma warning restore CA2000
            rpcScope.StartActivity(this.options);
            responseContinuation = continuation(rpcScope.Context);

            var requestStreamProxy = new ClientStreamWriterProxy<TRequest>(
                responseContinuation.RequestStream,
                rpcScope.RecordRequest,
                rpcScope.CompleteWithException,
                exception => rpcScope.ObserveRequestStreamFailure(exception, responseContinuation.GetStatus));

            var responseStreamProxy = rpcScope.TrackResponseStream(responseContinuation.ResponseStream, responseContinuation.GetStatus);

            var call = new AsyncDuplexStreamingCall<TRequest, TResponse>(
                requestStreamProxy,
                responseStreamProxy,
                responseContinuation.ResponseHeadersAsync,
                responseContinuation.GetStatus,
                responseContinuation.GetTrailers,
                () => rpcScope.DisposeResponseStream(responseContinuation, responseContinuation.GetStatus));

            rpcScope.RestoreParentActivity();
            return call;
        }
        catch (Exception e)
        {
            CleanupFailedHandoff(responseContinuation, rpcScope, e);
            throw;
        }
    }

    // Observe the transport response so cancellation requests do not hide its terminal status.
    private static Task<TResponse> RestoreCallerAndTrackResponse<TRequest, TResponse>(
        Task<TResponse> response,
        ClientRpcScope<TRequest, TResponse> scope,
        Func<Status> getStatus)
        where TRequest : class
        where TResponse : class
    {
        var callContext = ExecutionContext.Capture();
        scope.RestoreParentActivity();

        // Start observing the response after restoration succeeds, but keep the context of the RPC.
        if (callContext is null)
        {
            return TrackResponse();
        }

        Task<TResponse>? trackedResponse = null;
        ExecutionContext.Run(callContext, _ => trackedResponse = TrackResponse(), null);
        return trackedResponse!;

        Task<TResponse> TrackResponse() => response.ContinueWith(
            responseTask =>
            {
                TResponse result;
                try
                {
                    result = responseTask.GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    scope.CompleteResponseFailure(ex, getStatus);

                    // Let Unwrap copy the transport task's terminal state and exceptions.
                    return responseTask;
                }

                try
                {
                    scope.CompleteUnaryResponse(result);
                    return responseTask;
                }
                catch (Exception ex)
                {
                    scope.CompleteWithException(ex);
                    throw;
                }
            },
            TaskScheduler.Default).Unwrap();
    }

    private static void CleanupFailedHandoff<TRequest, TResponse>(
        IDisposable? call,
        ClientRpcScope<TRequest, TResponse>? scope,
        Exception failure)
        where TRequest : class
        where TResponse : class
    {
        // Each cleanup must run even if an observer or transport throws. The caller sees the handoff failure.
        TryCleanup("span completion", () => scope?.CompleteWithException(failure));
        TryCleanup("call disposal", () => call?.Dispose());
        TryCleanup("activity restoration", () => scope?.RestoreParentActivity());

        static void TryCleanup(string step, Action cleanup)
        {
            try
            {
                cleanup();
            }
            catch (Exception cleanupException)
            {
                try
                {
                    GrpcCoreInstrumentationEventSource.Log.CallHandoffCleanupFailed(step, cleanupException.GetType().Name);
                }
                catch (EventSourceException)
                {
                    // A legacy framework listener can throw while receiving the cleanup diagnostic.
                }
            }
        }
    }

    /// <summary>
    /// A class to help track the lifetime of a client-side RPC.
    /// </summary>
    /// <typeparam name="TRequest">The type of the request.</typeparam>
    /// <typeparam name="TResponse">The type of the response.</typeparam>
    private sealed class ClientRpcScope<TRequest, TResponse> : RpcScope<TRequest, TResponse>
        where TRequest : class
        where TResponse : class
    {
        private const int DisposedResponseGracePeriodMilliseconds = 1000;

        /// <summary>
        /// The parent activity.
        /// </summary>
        private readonly Activity? parentActivity;

        private int pendingResponseReads;
        private int responseStreamDisposed;
        private int unaryDisposalFallbackScheduled;

        /// <summary>
        /// Initializes a new instance of the <see cref="ClientRpcScope{TRequest, TResponse}" /> class.
        /// </summary>
        /// <param name="context">The context.</param>
        /// <param name="options">The options.</param>
        public ClientRpcScope(ClientInterceptorContext<TRequest, TResponse> context, ClientTracingInterceptorOptions options)
            : base(context.Host, context.Method?.FullName, options.RecordMessageEvents, options.RecordException)
        {
            this.Context = context;
            this.parentActivity = Activity.Current;
        }

        /// <summary>
        /// Gets the context.
        /// </summary>
        public ClientInterceptorContext<TRequest, TResponse> Context { get; private set; }

        /// <summary>
        /// Starts the client activity and injects its context into the call headers.
        /// </summary>
        /// <param name="options">The interceptor options.</param>
        /// <param name="synchronizeRequestEvents">Whether request events can race a completion fallback.</param>
        public void StartActivity(ClientTracingInterceptorOptions options, bool synchronizeRequestEvents = false)
        {
            // A reentrant outbound call can run before the baggage transition callback.
            ServerBaggageContext.SynchronizeCurrent();

            // Starting a client activity makes it current during invocation. The outer
            // handler restores the caller's activity at handoff.
            var parentContext = this.parentActivity?.Context ?? default;
            var hasListeners = GrpcCoreInstrumentation.ActivitySource.HasListeners();
            var rpcActivity = hasListeners
                ? GrpcCoreInstrumentation.ActivitySource.CreateActivity(
                    GrpcTagHelper.GetRecognizedGrpcMethod(this.FullServiceName) ?? GrpcTagHelper.RpcSystemGrpc,
                    ActivityKind.Client,
                    parentContext,
                    tags: this.CreateActivityTags(options.AdditionalTags, options.ChannelTarget))
                : null;

            var outgoingContext = parentContext;
            if (rpcActivity != null)
            {
                if (!parentContext.IsValid())
                {
                    rpcActivity.SetIdFormat(ActivityIdFormat.W3C);
                }

                this.SetActivity(rpcActivity, synchronizeRequestEvents);
                rpcActivity.Start();
                outgoingContext = rpcActivity.Context;
            }
            else
            {
                // A passive interceptor can forward either trace context or baggage.
                // Keep the existing conservative fallback when listeners declined a span.
                var canPropagate = parentContext.IsValid() || (!hasListeners && Baggage.Current != default);
                if (!canPropagate || !CanPropagateWithoutActivity(options.Propagator, this.Context.Options.Headers))
                {
                    return;
                }
            }

            var context = this.Context;
            var originalHeaders = context.Options.Headers;
            var metadata = new Metadata();
            if (originalHeaders is { Count: > 0 })
            {
                // A new span replaces propagation as a unit, including optional fields
                // such as tracestate that can be absent from the new context.
                CopyHeaders(originalHeaders, metadata, rpcActivity != null ? options.Propagator.Fields : null);
            }

            options.Propagator.Inject(new PropagationContext(outgoingContext, Baggage.Current), metadata, SetMetadataValue);

            // A custom propagator can inspect the complete carrier and reuse the setter across calls.
            // Keep explicit metadata intact if a dynamically selected key changed an original entry.
            if (rpcActivity == null &&
                (metadata.Count == (originalHeaders?.Count ?? 0) ||
                 (originalHeaders is { Count: > 0 } && !PreservedOriginalHeaders(originalHeaders, metadata))))
            {
                return;
            }

            this.Context = new ClientInterceptorContext<TRequest, TResponse>(context.Method!, context.Host, context.Options.WithHeaders(metadata));
        }

        /// <summary>
        /// Restores the parent activity.
        /// </summary>
        public void RestoreParentActivity()
            => RestoreActivity(this.parentActivity, this.RpcActivity);

        public AsyncStreamReaderProxy<TResponse> TrackResponseStream(IAsyncStreamReader<TResponse> reader, Func<Status> getStatus)
            => new AsyncStreamReaderProxy<TResponse>(
                reader,
                this.RecordResponse,
                this.Complete,
                this.CompleteWithException,
                () => Interlocked.Increment(ref this.pendingResponseReads),
                () =>
                {
                    if (Interlocked.Decrement(ref this.pendingResponseReads) == 0 &&
                        Volatile.Read(ref this.responseStreamDisposed) != 0)
                    {
                        this.CompleteAbandonedResponse(getStatus);
                    }
                },
                exception => this.CompleteResponseFailure(exception, getStatus));

        public void CompleteResponseFailure(Exception exception, Func<Status> getStatus)
        {
            if (!this.HasOpenActivity)
            {
                return;
            }

            if (exception is RpcException rpcException)
            {
                this.CompleteWithException(exception, rpcException.StatusCode);
                return;
            }

            var statusCode = TryGetFinalStatus(getStatus);
            if (statusCode is null or StatusCode.OK)
            {
                statusCode = exception is OperationCanceledException ? StatusCode.Cancelled : StatusCode.Unknown;
            }

            this.CompleteWithException(exception, statusCode.Value);
        }

        public void DisposeUnaryResponse(IDisposable call, Task response, Func<Status> getStatus)
        {
            try
            {
                call.Dispose();
            }
            catch
            {
                // A custom interceptor can fail to dispose before settling its response.
                this.CompleteAbandonedResponse(getStatus);
                throw;
            }

            // Native disposal requests cancellation, and its status can arrive asynchronously.
            // A wrapped call may never settle, so give the transport a bounded grace period.
            if (this.HasOpenActivity && !response.IsCompleted &&
                Interlocked.Exchange(ref this.unaryDisposalFallbackScheduled, 1) == 0)
            {
                if (ExecutionContext.IsFlowSuppressed())
                {
                    _ = this.CompleteUnsettledResponseAsync(response);
                }
                else
                {
                    using (ExecutionContext.SuppressFlow())
                    {
                        _ = this.CompleteUnsettledResponseAsync(response);
                    }
                }
            }
        }

        public void ObserveRequestStreamFailure(Exception exception, Func<Status> getStatus)
        {
            if (!this.HasOpenActivity)
            {
                return;
            }

            // The native writer can be cancelled before the final status arrives. It can also
            // reject a write after an early successful response whose messages remain readable.
            var statusCode = TryGetFinalStatus(getStatus) ?? (exception as RpcException)?.StatusCode;
            if (statusCode is { } terminalStatus && terminalStatus != StatusCode.OK)
            {
                this.CompleteWithException(exception, terminalStatus);
            }
        }

        public void DisposeResponseStream(IDisposable call, Func<Status> getStatus)
        {
            var statusCode = this.HasOpenActivity ? TryGetFinalStatus(getStatus) : null;
            var disposed = false;
            try
            {
                call.Dispose();
                disposed = true;
            }
            finally
            {
                if (this.HasOpenActivity)
                {
                    statusCode ??= TryGetFinalStatus(getStatus);
                    if (statusCode is { } terminalStatus)
                    {
                        this.Complete(terminalStatus);
                    }
                    else if (!disposed)
                    {
                        this.Complete(StatusCode.Cancelled);
                    }
                    else
                    {
                        // Native disposal requests cancellation. A read already in flight can
                        // still report the final status. Without one there is no public status task.
                        Interlocked.Exchange(ref this.responseStreamDisposed, 1);
                        if (Volatile.Read(ref this.pendingResponseReads) == 0)
                        {
                            this.CompleteAbandonedResponse(getStatus);
                        }
                    }
                }
            }
        }

        private static StatusCode? TryGetFinalStatus(Func<Status> getStatus)
        {
            try
            {
                return getStatus().StatusCode;
            }
            catch (Exception)
            {
                // A native call throws InvalidOperationException before the status is available.
                // A wrapped call can supply its own callback. A failed telemetry probe must not
                // change application behavior during disposal or after a failed write.
                return null;
            }
        }

        private static void CopyHeaders(Metadata original, Metadata copy, ISet<string>? excludedFields)
        {
            foreach (var entry in original)
            {
                if (excludedFields?.Contains(entry.Key, StringComparer.OrdinalIgnoreCase) != true)
                {
                    copy.Add(entry);
                }
            }
        }

        private static bool PreservedOriginalHeaders(Metadata original, Metadata injected)
        {
            // The copy initially contains the same entries. An injected entry with an
            // original key counts as a collision even when it has an identical value.
            var originalIndex = 0;
            foreach (var entry in injected)
            {
                if (originalIndex < original.Count && ReferenceEquals(entry, original[originalIndex]))
                {
                    originalIndex++;
                }
                else if (original.Get(entry.Key) != null)
                {
                    return false;
                }
            }

            return originalIndex == original.Count;
        }

        private static void SetMetadataValue(Metadata metadata, string key, string value)
        {
            for (var i = metadata.Count - 1; i >= 0; i--)
            {
                if (string.Equals(metadata[i].Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    metadata.RemoveAt(i);
                }
            }

            metadata.Add(key, value);
        }

        private static bool CanPropagateWithoutActivity(TextMapPropagator propagator, Metadata? headers)
        {
            // Preserve explicit propagation as a unit. Mixing an existing trace ID with the
            // ambient parent's tracestate or custom propagator fields can create invalid context.
            if (headers is not { Count: > 0 })
            {
                return true;
            }

            var fields = propagator.Fields;
            return fields is not null && !headers.Any(entry => fields.Contains(entry.Key, StringComparer.OrdinalIgnoreCase));
        }

        private async Task CompleteUnsettledResponseAsync(Task response)
        {
            using var timeout = new CancellationTokenSource();
            await Task.WhenAny(response, Task.Delay(DisposedResponseGracePeriodMilliseconds, timeout.Token)).ConfigureAwait(false);
            if (response.IsCompleted)
            {
                timeout.Cancel();
            }
            else
            {
                // The raw response is still pending. Finish as Cancelled without
                // calling a custom status callback that could outlast the grace period.
                this.Complete(StatusCode.Cancelled);
            }
        }

        private void CompleteAbandonedResponse(Func<Status> getStatus)
        {
            if (this.HasOpenActivity)
            {
                this.Complete(TryGetFinalStatus(getStatus) ?? StatusCode.Cancelled);
            }
        }
    }
}

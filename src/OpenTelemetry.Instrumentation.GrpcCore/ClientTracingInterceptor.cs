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
            rpcScope?.RestoreParentActivity();
            rpcScope?.Dispose();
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
            var responseAsync = RestoreCallerAndTrackResponse(responseContinuation.ResponseAsync, rpcScope);

            return new AsyncUnaryCall<TResponse>(
                responseAsync,
                responseHeaders,
                responseContinuation.GetStatus,
                responseContinuation.GetTrailers,
                responseContinuation.WithBestEffortDispose(rpcScope));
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
            rpcScope.StartActivity(this.options);
            responseContinuation = continuation(rpcScope.Context);
            var clientRequestStreamProxy = new ClientStreamWriterProxy<TRequest>(
                responseContinuation.RequestStream,
                rpcScope.RecordRequest,
                onException: rpcScope.CompleteWithException);

            var responseHeaders = responseContinuation.ResponseHeadersAsync;
            var responseAsync = RestoreCallerAndTrackResponse(responseContinuation.ResponseAsync, rpcScope);

            return new AsyncClientStreamingCall<TRequest, TResponse>(
                clientRequestStreamProxy,
                responseAsync,
                responseHeaders,
                responseContinuation.GetStatus,
                responseContinuation.GetTrailers,
                responseContinuation.WithBestEffortDispose(rpcScope));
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

            var responseStreamProxy = new AsyncStreamReaderProxy<TResponse>(
                responseContinuation.ResponseStream,
                rpcScope.RecordResponse,
                rpcScope.Complete,
                rpcScope.CompleteWithException);

            var call = new AsyncServerStreamingCall<TResponse>(
                responseStreamProxy,
                responseContinuation.ResponseHeadersAsync,
                responseContinuation.GetStatus,
                responseContinuation.GetTrailers,
                responseContinuation.WithBestEffortDispose(rpcScope));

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
                onException: rpcScope.CompleteWithException);

            var responseStreamProxy = new AsyncStreamReaderProxy<TResponse>(
                responseContinuation.ResponseStream,
                rpcScope.RecordResponse,
                rpcScope.Complete,
                rpcScope.CompleteWithException);

            var call = new AsyncDuplexStreamingCall<TRequest, TResponse>(
                requestStreamProxy,
                responseStreamProxy,
                responseContinuation.ResponseHeadersAsync,
                responseContinuation.GetStatus,
                responseContinuation.GetTrailers,
                responseContinuation.WithBestEffortDispose(rpcScope));

            rpcScope.RestoreParentActivity();
            return call;
        }
        catch (Exception e)
        {
            CleanupFailedHandoff(responseContinuation, rpcScope, e);
            throw;
        }
    }

    private static Task<TResponse> RestoreCallerAndTrackResponse<TRequest, TResponse>(
        Task<TResponse> response,
        ClientRpcScope<TRequest, TResponse> scope)
        where TRequest : class
        where TResponse : class
    {
        var callContext = ExecutionContext.Capture();
        var scheduler = TaskScheduler.Current;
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
                try
                {
                    var result = responseTask.Result;
                    scope.RecordResponse(result);
                    scope.Complete();
                    return result;
                }
                catch (AggregateException ex) when (ex.InnerException is { } innerException)
                {
                    scope.CompleteWithException(innerException);
                    throw innerException;
                }
                catch (Exception ex)
                {
                    scope.CompleteWithException(ex);
                    throw;
                }
            },
            scheduler);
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
        /// <summary>
        /// The parent activity.
        /// </summary>
        private readonly Activity? parentActivity;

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
        public void StartActivity(ClientTracingInterceptorOptions options)
        {
            // Short-circuit if nobody is listening
            if (!GrpcCoreInstrumentation.ActivitySource.HasListeners())
            {
                return;
            }

            // We want to start an activity but don't activate it.
            // After calling StartActivity, Activity.Current will be the new Activity.
            // This scope is created synchronously before the RPC invocation starts and so this new Activity will overwrite
            // the callers current Activity which isn't what we want. We need to restore the original immediately after doing this.
            // If this call happened after some kind of async context await then a restore wouldn't be necessary.
            // gRPC Core just doesn't have the hooks to do this as far as I can tell.
            var parentContext = this.parentActivity?.Context ?? default;
            var rpcActivity = GrpcCoreInstrumentation.ActivitySource.CreateActivity(
                GrpcTagHelper.GetRecognizedGrpcMethod(this.FullServiceName) ?? GrpcTagHelper.RpcSystemGrpc,
                ActivityKind.Client,
                parentContext,
                tags: this.CreateActivityTags(options.AdditionalTags, options.ChannelTarget));

            var outgoingContext = parentContext;
            if (rpcActivity != null)
            {
                if (!parentContext.IsValid())
                {
                    rpcActivity.SetIdFormat(ActivityIdFormat.W3C);
                }

                this.SetActivity(rpcActivity);
                rpcActivity.Start();
                outgoingContext = rpcActivity.Context;
            }
            else if (!parentContext.IsValid() ||
                !CanPropagateWithoutActivity(options.Propagator, this.Context.Options.Headers))
            {
                return;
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
            if (rpcActivity == null && originalHeaders is { Count: > 0 } && !PreservedOriginalHeaders(originalHeaders, metadata))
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
    }
}

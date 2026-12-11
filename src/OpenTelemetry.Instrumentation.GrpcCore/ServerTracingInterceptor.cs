// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using Grpc.Core;
using Grpc.Core.Interceptors;
using OpenTelemetry.Context;
using OpenTelemetry.Internal;

namespace OpenTelemetry.Instrumentation.GrpcCore;

/// <summary>
/// A service interceptor that starts and stops an Activity for each inbound RPC.
/// </summary>
/// <seealso cref="Interceptor" />
public class ServerTracingInterceptor : Interceptor
{
    private static readonly AsyncLocal<ServerCall?> CurrentServerCall = new();

    /// <summary>
    /// The options.
    /// </summary>
    private readonly ServerTracingInterceptorOptions options;

    /// <summary>
    /// Initializes a new instance of the <see cref="ServerTracingInterceptor"/> class.
    /// </summary>
    /// <param name="options">The options.</param>
    public ServerTracingInterceptor(ServerTracingInterceptorOptions options)
    {
        Guard.ThrowIfNull(options);

        this.options = options;
    }

    /// <inheritdoc/>
    public override Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
        TRequest request,
        ServerCallContext context,
        UnaryServerMethod<TRequest, TResponse> continuation)
    {
        using var baggageHandoff = new BaggageHandoff();
        return HandleAsync();

        async Task<TResponse> HandleAsync()
        {
            Guard.ThrowIfNull(context);
            Guard.ThrowIfNull(continuation);

            using var baggageScope = BeginBaggageContext(context);
            using var rpcScope = new ServerRpcScope<TRequest, TResponse>(context, this.options);

            try
            {
                rpcScope.RecordRequest(request);
                var response = await continuation(request, context).ConfigureAwait(false);
                rpcScope.RecordResponse(response);
                rpcScope.Complete(context.Status.StatusCode);
                return response;
            }
            catch (Exception e)
            {
                rpcScope.CompleteWithException(e);
                throw;
            }
        }
    }

    /// <inheritdoc/>
    public override Task<TResponse> ClientStreamingServerHandler<TRequest, TResponse>(
        IAsyncStreamReader<TRequest> requestStream,
        ServerCallContext context,
        ClientStreamingServerMethod<TRequest, TResponse> continuation)
    {
        using var baggageHandoff = new BaggageHandoff();
        return HandleAsync();

        async Task<TResponse> HandleAsync()
        {
            Guard.ThrowIfNull(context);
            Guard.ThrowIfNull(continuation);

            using var baggageScope = BeginBaggageContext(context);
            using var rpcScope = new ServerRpcScope<TRequest, TResponse>(context, this.options);

            try
            {
                var requestStreamReaderProxy = new AsyncStreamReaderProxy<TRequest>(
                    requestStream,
                    rpcScope.RecordRequest);

                var response = await continuation(requestStreamReaderProxy, context).ConfigureAwait(false);
                rpcScope.RecordResponse(response);
                rpcScope.Complete(context.Status.StatusCode);
                return response;
            }
            catch (Exception e)
            {
                rpcScope.CompleteWithException(e);
                throw;
            }
        }
    }

    /// <inheritdoc/>
    public override Task ServerStreamingServerHandler<TRequest, TResponse>(
        TRequest request,
        IServerStreamWriter<TResponse> responseStream,
        ServerCallContext context,
        ServerStreamingServerMethod<TRequest, TResponse> continuation)
    {
        using var baggageHandoff = new BaggageHandoff();
        return HandleAsync();

        async Task HandleAsync()
        {
            Guard.ThrowIfNull(context);
            Guard.ThrowIfNull(continuation);

            using var baggageScope = BeginBaggageContext(context);
            using var rpcScope = new ServerRpcScope<TRequest, TResponse>(context, this.options);

            try
            {
                rpcScope.RecordRequest(request);

                var responseStreamProxy = new ServerStreamWriterProxy<TResponse>(
                    responseStream,
                    rpcScope.RecordResponse);

                await continuation(request, responseStreamProxy, context).ConfigureAwait(false);
                rpcScope.Complete(context.Status.StatusCode);
            }
            catch (Exception e)
            {
                rpcScope.CompleteWithException(e);
                throw;
            }
        }
    }

    /// <inheritdoc/>
    public override Task DuplexStreamingServerHandler<TRequest, TResponse>(IAsyncStreamReader<TRequest> requestStream, IServerStreamWriter<TResponse> responseStream, ServerCallContext context, DuplexStreamingServerMethod<TRequest, TResponse> continuation)
    {
        using var baggageHandoff = new BaggageHandoff();
        return HandleAsync();

        async Task HandleAsync()
        {
            Guard.ThrowIfNull(context);
            Guard.ThrowIfNull(continuation);

            using var baggageScope = BeginBaggageContext(context);
            using var rpcScope = new ServerRpcScope<TRequest, TResponse>(context, this.options);

            try
            {
                var requestStreamReaderProxy = new AsyncStreamReaderProxy<TRequest>(
                    requestStream,
                    rpcScope.RecordRequest);

                var responseStreamProxy = new ServerStreamWriterProxy<TResponse>(
                    responseStream,
                    rpcScope.RecordResponse);

                await continuation(requestStreamReaderProxy, responseStreamProxy, context).ConfigureAwait(false);
                rpcScope.Complete(context.Status.StatusCode);
            }
            catch (Exception e)
            {
                rpcScope.CompleteWithException(e);
                throw;
            }
        }
    }

    private static ServerBaggageContext.Scope BeginBaggageContext(ServerCallContext context)
        => CurrentServerCall.Value?.Matches(context) == true ? default : ServerBaggageContext.Enter();

    private readonly struct BaggageHandoff : IDisposable
    {
        private readonly object? callerHolder;

        public BaggageHandoff()
        {
            ServerBaggageContext.SynchronizeCurrent();
            _ = Baggage.Current; // Ensure the SDK has registered the baggage slot.
            this.callerHolder = RuntimeContext.GetValue(ServerBaggageContext.SlotName);
        }

        public void Dispose()
        {
            // The async handler restores flowing slots on return. Restore a thread-local slot
            // on the initiating thread before the caller can continue or another RPC runs there.
            if (!ReferenceEquals(this.callerHolder, RuntimeContext.GetValue(ServerBaggageContext.SlotName)))
            {
                RuntimeContext.SetValue(ServerBaggageContext.SlotName, this.callerHolder);
            }
        }
    }

    /// <summary>
    /// A class to help track the lifetime of a service-side RPC.
    /// </summary>
    /// <typeparam name="TRequest">The type of the request.</typeparam>
    /// <typeparam name="TResponse">The type of the response.</typeparam>
    private class ServerRpcScope<TRequest, TResponse> : RpcScope<TRequest, TResponse>
        where TRequest : class
        where TResponse : class
    {
        /// <summary>
        /// Gets the text values for a propagation key in their original order.
        /// </summary>
        private static readonly Func<Metadata, string, IEnumerable<string>> MetadataGetter = static (metadata, key) =>
            metadata.GetAll(key).Where(static entry => !entry.IsBinary).Select(static entry => entry.Value);

        /// <summary>
        /// Initializes a new instance of the <see cref="ServerRpcScope{TRequest, TResponse}"/> class.
        /// </summary>
        /// <param name="context">The context.</param>
        /// <param name="options">The options.</param>
        public ServerRpcScope(ServerCallContext context, ServerTracingInterceptorOptions options)
            : base(context.Host, context.Method, options.RecordMessageEvents, options.RecordException)
        {
            var hasListeners = GrpcCoreInstrumentation.ActivitySource.HasListeners();
            var activeCall = CurrentServerCall.Value;
            var nested = activeCall?.Matches(context) == true;
            var ambient = Activity.Current;
            var parentContext = ambient?.Context ?? default;

            if (!nested)
            {
                // Install an empty request holder before Activity.CurrentChanged can run
                // application code. A new RPC must not propagate the worker's baggage.
                RuntimeContext.SetValue(ServerBaggageContext.SlotName, null);
                Baggage.Current = default;

                // Native gRPC can dispatch under the execution context that initialized its
                // completion threads. Only an incoming header can provide a parent for a new RPC.
                if (ambient is not null)
                {
                    Activity.Current = null;
                }

                parentContext = default;

                if (context.RequestHeaders is { } metadata)
                {
                    // Start extraction with an empty context so ambient values do not hide the headers.
                    var propagationContext = options.Propagator.Extract(default, metadata, MetadataGetter);
                    if (propagationContext.ActivityContext.IsValid())
                    {
                        parentContext = propagationContext.ActivityContext;
                    }

                    if (propagationContext.Baggage != default)
                    {
                        Baggage.Current = propagationContext.Baggage;
                    }
                }

                // Flowed work can enter the request context before this handler yields.
                ServerBaggageContext.Publish();
            }
            else if (activeCall!.TryGetParentWithoutActivity(ambient, out var savedParent))
            {
                parentContext = savedParent;
            }

            Activity? activity = null;
            if (hasListeners)
            {
                activity = GrpcCoreInstrumentation.ActivitySource.CreateActivity(
                    GrpcTagHelper.GetRecognizedGrpcMethod(this.FullServiceName) ?? GrpcTagHelper.RpcSystemGrpc,
                    ActivityKind.Server,
                    parentContext,
                    tags: this.CreateActivityTags(options.AdditionalTags));
            }
            else if (!nested && parentContext.IsValid())
            {
                activity = ServerPropagationActivity.Create(parentContext);
            }

            this.SetActivity(activity);

            if (!nested)
            {
                CurrentServerCall.Value = new ServerCall(
                    context,
                    Activity.Current,
                    hasListeners && activity is null ? parentContext : default);
            }

            try
            {
                activity?.Start();
            }
            catch (Exception e)
            {
                this.CompleteWithException(e);
                throw;
            }
        }
    }

    // Track same-call nesting in the async flow without retaining the request context or previous activity.
    private sealed class ServerCall(
        ServerCallContext context,
        Activity? ambient,
        ActivityContext parentWithoutActivity)
    {
        private readonly WeakReference<ServerCallContext> context = new(context);
        private readonly WeakReference<Activity>? originalActivity =
            parentWithoutActivity.IsValid() && ambient != null ? new(ambient) : null;

        public bool Matches(ServerCallContext other)
            => this.context.TryGetTarget(out var active) && ReferenceEquals(active, other);

        public bool TryGetParentWithoutActivity(Activity? current, out ActivityContext parent)
        {
            parent = parentWithoutActivity;

            // Prefer a local span that started after the outer scope declined to create one.
            return parent.IsValid() && (this.originalActivity is null
                ? current is null
                : this.originalActivity.TryGetTarget(out var original) && ReferenceEquals(current, original));
        }
    }
}

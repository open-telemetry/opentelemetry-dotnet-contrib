// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

#if NETFRAMEWORK

using System.Collections;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Internal;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.Http.Implementation;

/// <summary>
/// Hooks into the <see cref="HttpWebRequest"/> class reflectively and writes diagnostic events as requests are processed.
/// </summary>
/// <remarks>
/// Inspired from the System.Diagnostics.DiagnosticSource.HttpHandlerDiagnosticListener class which has some bugs and feature gaps.
/// See https://github.com/dotnet/runtime/pull/33732 for details.
/// </remarks>
internal static class HttpWebRequestActivitySource
{
    internal const string ActivitySourceName = "OpenTelemetry.Instrumentation.Http.HttpWebRequest";
    internal const string ActivityName = ActivitySourceName + ".HttpRequestOut";

    internal static readonly Func<HttpWebRequest, string, IEnumerable<string>> HttpWebRequestHeaderValuesGetter = (request, name) => request.Headers.GetValues(name);
    internal static readonly Action<HttpWebRequest, string, string> HttpWebRequestHeaderValuesSetter = (request, name, value) => request.Headers.Add(name, value);

    internal static readonly ActivitySource WebRequestActivitySource = Trace.ActivitySourceFactory.Create(typeof(HttpWebRequestActivitySource), HttpClientInstrumentation.SemanticConventionsVersion, name: ActivitySourceName);
    internal static readonly Meter WebRequestMeter = Metrics.MeterFactory.Create(typeof(HttpWebRequestActivitySource), HttpClientInstrumentation.SemanticConventionsVersion);

    private static readonly Histogram<double> HttpClientRequestDuration = WebRequestMeter.CreateHistogram(
        "http.client.request.duration",
        unit: "s",
        description: "Duration of HTTP client requests.",
        advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = [0.005, 0.01, 0.025, 0.05, 0.075, 0.1, 0.25, 0.5, 0.75, 1, 2.5, 5, 7.5, 10] });

    private static readonly FieldInfo? WebExceptionInternalStatusField = typeof(WebException).GetField("m_InternalStatus", BindingFlags.NonPublic | BindingFlags.Instance);

    // All of the objects resolved via reflection used to hook into HttpWebRequest.
    // Populated once during static initialization and non-null only if every required
    // member was resolved; otherwise it remains null and instrumentation is a no-op.
    private static readonly ReflectionHolder? Reflection = CreateReflectionObjects();

    static HttpWebRequestActivitySource()
    {
        if (Reflection is null)
        {
            // The reflection objects could not be resolved, so there is nothing to hook into.
            return;
        }

        try
        {
            PerformInjection();
        }
        catch (Exception ex)
        {
            // If anything went wrong, just no-op. Write an event so at least we can find out.
            HttpInstrumentationEventSource.Log.ExceptionInitializingInstrumentation(typeof(HttpWebRequestActivitySource).FullName, ex);
        }
    }

    internal static HttpClientTraceInstrumentationOptions TracingOptions { get; set; } = new();

    /// <summary>
    /// Processes a request that was just added to <c>Connection.m_WriteList</c> using the
    /// ambient context (<see cref="Activity.Current"/> and <see cref="Baggage.Current"/>)
    /// of its own caller.
    /// <para/>
    /// A request that has to wait for a free connection is added to the list later by the
    /// thread that released the connection, typically while it reads the response of an
    /// unrelated request, so the ambient context of the current thread cannot be trusted.
    /// </summary>
    /// <param name="request">The request that was added to the write list.</param>
    internal static void ProcessRequestInCallerContext(HttpWebRequest request)
    {
        var reflection = Reflection;

        // Requests issued with the blocking GetRequestStream()/GetResponse() have no captured
        // context, so the ambient context of the current thread is all that is available.
        var asyncResult = reflection is null
            ? null
            : reflection.WriteAResultAccessor(request) ?? reflection.ReadAResultAccessor(request);

        if (reflection is null || asyncResult is null || !reflection.IsContextAwareResultChecker(asyncResult))
        {
            ProcessRequestWithAmbientContext(request);
            return;
        }

        // Set by Begin* of the caller once it has returned control to the caller.
        var capturedContext = reflection.ContextAccessor(asyncResult);
        if (capturedContext is null)
        {
            // Begin* is still running. If this is the thread running it, it is the caller's
            // thread. The lock must not be waited for: this thread holds the connection lock,
            // which the caller's thread may be waiting for while it holds this one.
            var postingLock = reflection.PostingLockAccessor(asyncResult);
            if (postingLock is null || Monitor.IsEntered(postingLock))
            {
                ProcessRequestWithAmbientContext(request);
            }
            else
            {
                ProcessRequestWithoutAmbientContext(request);
            }

            return;
        }

        ExecutionContext callerContext;
        try
        {
            // As for ContextAwareResult.ContextCopy, the captured
            // context can only be applied once, so run on a copy.
            callerContext = capturedContext.CreateCopy();
        }
        catch (InvalidOperationException)
        {
            // The result completed concurrently and its completion already applied the context.
            ProcessRequestWithoutAmbientContext(request);
            return;
        }

        ExecutionContext.Run(callerContext, static state => ProcessRequest((HttpWebRequest)state!), request);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddRequestTagsAndInstrumentRequest(HttpWebRequest request, Activity activity, (string Address, int Port) serverAuthority)
    {
        HttpTagHelper.RequestDataHelper.SetActivityDisplayName(activity, request.Method);

        if (activity.IsAllDataRequested)
        {
            // See the spec: https://github.com/open-telemetry/semantic-conventions/blob/v1.40.0/docs/http/http-spans.md#http-client-span
            HttpTagHelper.RequestDataHelper.SetHttpMethodTag(activity, request.Method);

            activity.SetTag(SemanticConventions.AttributeServerAddress, serverAuthority.Address);
            activity.SetTag(SemanticConventions.AttributeServerPort, PortTelemetryHelper.GetBoxedPort(serverAuthority.Port, cacheValue: true));

            activity.SetTag(SemanticConventions.AttributeUrlFull, HttpTagHelper.GetUriTagValueFromRequestUri(request.RequestUri, TracingOptions.DisableUrlQueryRedaction));

            try
            {
                TracingOptions.EnrichWithHttpWebRequest?.Invoke(activity, request);
            }
            catch (Exception ex)
            {
                HttpInstrumentationEventSource.Log.EnrichmentException(ex);
            }
        }
    }

    private static (string Address, int Port) GetServerAuthority(ReflectionHolder reflection, HttpWebRequest request)
    {
        var uri = request.RequestUri;
        try
        {
            // The framework's internal CONNECT request exposes the proxy through Host, but
            // serializes the destination as its authority. Only read an explicit Host override
            // on an origin-form request.
            if (reflection.UseCustomHostAccessor?.Invoke(request) == true &&
                reflection.RequestUsesProxySemanticsAccessor?.Invoke(request) == false &&
                Uri.TryCreate(string.Concat(uri.Scheme, Uri.SchemeDelimiter, request.Host, "/"), UriKind.Absolute, out var hostUri) &&
                string.IsNullOrEmpty(hostUri.UserInfo) &&
                string.Equals(hostUri.AbsolutePath, "/", StringComparison.Ordinal) &&
                string.IsNullOrEmpty(hostUri.Query) &&
                string.IsNullOrEmpty(hostUri.Fragment))
            {
                return (hostUri.Host, hostUri.Port);
            }
        }
        catch (Exception ex)
        {
            HttpInstrumentationEventSource.Log.ExceptionInitializingInstrumentation(typeof(HttpWebRequestActivitySource).FullName, ex);
        }

        return (uri.Host, uri.Port);
    }

    private static bool IsTerminalConnectionException(Exception? exception, bool onceFailed)
    {
        if (exception is WebException webException)
        {
            // SetResponse retries a Recoverable failure only on its first attempt.
            var internalStatus = WebExceptionInternalStatusField?.GetValue(webException)?.ToString();
            return string.Equals(internalStatus, "RequestFatal", StringComparison.Ordinal) ||
                (onceFailed && string.Equals(internalStatus, "Recoverable", StringComparison.Ordinal));
        }

        return true;
    }

    private static Exception GetConnectionFailure(Exception? innerException, WebExceptionStatus? status)
    {
        // Connection.PrepareCloseConnectionSocket passes these exception types through. Otherwise it
        // constructs a WebException from m_Error before clearing the write list. The framework holds
        // that exception in ConnectionReturnResult, so create a telemetry representation with its
        // status and cause; this is not the framework's exception instance or exact message.
        if (innerException is WebException or System.Security.SecurityException)
        {
            return innerException;
        }

        var finalStatus = status is null or WebExceptionStatus.Success
            ? WebExceptionStatus.ConnectionClosed
            : status.Value;
        var message = $"HTTP request failed with {finalStatus}.";
        return finalStatus is WebExceptionStatus.SecureChannelFailure or WebExceptionStatus.Timeout
            ? new WebException(message, finalStatus)
            : new WebException(message, innerException, finalStatus, null);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddResponseTags(HttpWebResponse response, Activity activity)
    {
        if (activity.IsAllDataRequested)
        {
            activity.SetTag(SemanticConventions.AttributeNetworkProtocolVersion, RequestDataHelper.GetHttpProtocolVersion(response.ProtocolVersion));
            activity.SetTag(SemanticConventions.AttributeHttpResponseStatusCode, TelemetryHelper.GetBoxedStatusCode(response.StatusCode));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string? GetErrorType(Exception exception)
    {
        if (exception is WebException wexc)
        {
            // TODO: consider other Status values from
            // https://learn.microsoft.com/dotnet/api/system.net.webexceptionstatus?view=netframework-4.6.2
#pragma warning disable IDE0072 // Add missing cases
            return wexc.Status switch
            {
                WebExceptionStatus.NameResolutionFailure => "name_resolution_failure",
                WebExceptionStatus.ConnectFailure => "connect_failure",
                WebExceptionStatus.ReceiveFailure => "receive_failure",
                WebExceptionStatus.SendFailure => "send_failure",
                WebExceptionStatus.PipelineFailure => "pipeline_failure",
                WebExceptionStatus.RequestCanceled => "request_cancelled",
                WebExceptionStatus.ProtocolError => "protocol_error",
                WebExceptionStatus.ConnectionClosed => "connection_closed",
                WebExceptionStatus.TrustFailure => "trust_failure",
                WebExceptionStatus.SecureChannelFailure => "secure_channel_failure",
                WebExceptionStatus.ServerProtocolViolation => "server_protocol_violation",
                WebExceptionStatus.KeepAliveFailure => "keep_alive_failure",
                WebExceptionStatus.Timeout => "timeout",
                WebExceptionStatus.ProxyNameResolutionFailure => "proxy_name_resolution_failure",
                WebExceptionStatus.MessageLengthLimitExceeded => "message_length_limit_exceeded",
                WebExceptionStatus.RequestProhibitedByCachePolicy => "request_prohibited_by_cache_policy",
                WebExceptionStatus.RequestProhibitedByProxy => "request_prohibited_by_proxy",
                _ => wexc.GetType().FullName,
            };
#pragma warning restore IDE0072 // Add missing cases
        }

        return exception.GetType().FullName;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddExceptionEvent(Exception exception, Activity activity, DateTime? timestamp = null)
    {
        if (!activity.IsAllDataRequested)
        {
            return;
        }

        if (TracingOptions.RecordException)
        {
            activity.AddException(exception, timestamp: timestamp is { } time ? new DateTimeOffset(time) : default);
        }

        try
        {
            TracingOptions.EnrichWithException?.Invoke(activity, exception);
        }
        catch (Exception ex)
        {
            HttpInstrumentationEventSource.Log.EnrichmentException(ex);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void InstrumentRequest(HttpWebRequest request, ActivityContext activityContext)
        => Propagators.DefaultTextMapPropagator.Inject(new PropagationContext(activityContext, Baggage.Current), request, HttpWebRequestHeaderValuesSetter);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsRequestInstrumented(HttpWebRequest request)
        => Propagators.DefaultTextMapPropagator.Extract(default, request, HttpWebRequestHeaderValuesGetter) != default;

    private static void ProcessRequest(HttpWebRequest request)
    {
        // There are subscribers to the ActivitySource and no user-provided filter is
        // filtering this request.
        var enableTracing = WebRequestActivitySource.HasListeners()
            && TracingOptions.EventFilterHttpWebRequest(request);

        if (IsRequestInstrumented(request))
        {
            // This request was instrumented by previous
            // ProcessRequest, such is the case with redirect responses where the same request is sent again.
            return;
        }

        var reflection = Reflection;
        if (reflection != null)
        {
            // Metrics-only requests may have no traceparent header to identify a resend.
            // Their original callback wrapper carries the authority and completion state.
            var writeResult = reflection.WriteAResultAccessor(request);
            var readResult = reflection.ReadAResultAccessor(request);
            if ((writeResult != null && reflection.AsyncCallbackAccessor(writeResult)?.Target is AsyncCallbackWrapper) ||
                (readResult != null && reflection.AsyncCallbackAccessor(readResult)?.Target is AsyncCallbackWrapper))
            {
                return;
            }
        }

        if (!enableTracing && !HttpClientRequestDuration.Enabled)
        {
            // Tracing and metrics are not enabled, so we can skip generating signals
            // Propagation must still be done in such cases, to allow
            // downstream services to continue from parent context, if any.
            // Eg: Parent could be the Asp.Net activity.
            InstrumentRequest(request, Activity.Current?.Context ?? default);
            return;
        }

        var callerActivity = Activity.Current;
        var activity = enableTracing
            ? WebRequestActivitySource.StartActivity(ActivityName, ActivityKind.Client)
            : null;

        try
        {
            var activityContext = activity?.Context ?? callerActivity?.Context ?? default;

            // Propagation must still be done in all cases, to allow
            // downstream services to continue from parent context, if any.
            // Eg: Parent could be the Asp.Net activity.
            InstrumentRequest(request, activityContext);

            if (reflection is null)
            {
                return;
            }

            // A redirect may later change Host while RequestUri remains the original URI.
            // Keep the span and metric on one authority snapshot, including metrics-only requests.
            var serverAuthority = GetServerAuthority(reflection, request);

            var asyncContext = reflection.WriteAResultAccessor(request);
            if (asyncContext != null)
            {
                // Flow here is for [Begin]GetRequestStream[Async].

                var callback = new AsyncCallbackWrapper(
                    request,
                    activity,
                    reflection.AsyncCallbackAccessor(asyncContext),
                    Stopwatch.GetTimestamp(),
                    serverAuthority);
                reflection.AsyncCallbackModifier(asyncContext, callback.AsyncCallback);
            }
            else
            {
                // Flow here is for [Begin]GetResponse[Async] without a prior call to [Begin]GetRequestStream[Async].

                asyncContext = reflection.ReadAResultAccessor(request)!;
                var callback = new AsyncCallbackWrapper(
                    request,
                    activity,
                    reflection.AsyncCallbackAccessor(asyncContext),
                    Stopwatch.GetTimestamp(),
                    serverAuthority);
                reflection.AsyncCallbackModifier(asyncContext, callback.AsyncCallback);
            }

            if (activity != null)
            {
                AddRequestTagsAndInstrumentRequest(request, activity, serverAuthority);
            }
        }
        finally
        {
            // The request can finish on a different execution context. Keep the caller's ambient
            // context intact; the completion callback restores this activity when processing results.
            if (activity != null && Activity.Current == activity)
            {
                Activity.Current = callerActivity is { IsStopped: false } ? callerActivity : null;
            }
        }
    }

    private static void ProcessRequestWithAmbientContext(HttpWebRequest request)
    {
        if (Activity.Current != null)
        {
            // An activity can stop in another context while this request starts. The public
            // Activity.Current setter cannot restore it if it stops before we finish.
            RunInExecutionContext(ProcessRequest, request);
        }
        else
        {
            ProcessRequest(request);
        }
    }

    private static void ProcessRequestWithoutAmbientContext(HttpWebRequest request)
    {
        // The context of the caller is not available, but the one of this thread
        // belongs to somebody else. Treating the request as having no parent is
        // better than parenting it to, and propagating the baggage of, the wrong caller.
        RunInExecutionContext(
            static request =>
            {
                var baggage = Baggage.Current;
                try
                {
                    Activity.Current = null;
                    Baggage.Current = default;

                    ProcessRequest(request);
                }
                finally
                {
                    Baggage.Current = baggage;
                }
            },
            request);
    }

    private static void RunInExecutionContext<TState>(Action<TState> callback, TState state)
    {
        // Starting an async state machine establishes a copy-on-write execution context
        // even when flow is suppressed. MoveNext runs synchronously and never schedules work.
        var scope = new ExecutionContextScope<TState>(callback, state);
        AsyncTaskMethodBuilder.Create().Start(ref scope);
    }

    private static void HookOrProcessResult(
        HttpWebRequest request,
        object? terminalConnection = null,
        (Exception? Cause, WebExceptionStatus? Status)? connectionFailure = null)
    {
        var reflection = Reflection;
        if (reflection is null)
        {
            return;
        }

        var writeAsyncContext = reflection.WriteAResultAccessor(request);
        if (writeAsyncContext == null || reflection.AsyncCallbackAccessor(writeAsyncContext)?.Target is not AsyncCallbackWrapper writeAsyncContextCallback)
        {
            // If we already hooked into the read result during ProcessRequest or we hooked up after the fact already we don't need to do anything here.
            return;
        }

        // If we got here it means the user called [Begin]GetRequestStream[Async] and we have to hook the read result after the fact.

        var readAsyncContext = reflection.ReadAResultAccessor(request);
        if (readAsyncContext == null)
        {
            if (terminalConnection != null &&
                reflection.ResultAccessor(writeAsyncContext) is Stream &&
                writeAsyncContextCallback.TryStartTerminalCompletion())
            {
                // The stream result can be published before the write callback runs. Leave the
                // wrapper in place so the framework still delivers the caller's callback.
                // No response was requested and this request cannot be retried.

                var rawException = connectionFailure?.Cause;
                var exception = GetConnectionFailure(rawException, connectionFailure?.Status);
                var completion = (DateTime.UtcNow, Stopwatch.GetTimestamp(), rawException);

                // Do not flow the teardown thread's context, which may belong to another request.
                ThreadPool.UnsafeQueueUserWorkItem(
                    _ =>
                    {
                        try
                        {
                            lock (terminalConnection)
                            {
                                // Wait for the framework to close the socket. Dispatch only after releasing the monitor.
                            }

                            ProcessResult(
                                reflection,
                                writeAsyncContext,
                                null,
                                writeAsyncContextCallback.Activity,
                                exception,
                                forceResponseCopy: false,
                                request,
                                writeAsyncContextCallback.StartTimestamp,
                                writeAsyncContextCallback.ServerAuthority,
                                completion);
                        }
                        catch (Exception ex)
                        {
                            HttpInstrumentationEventSource.Log.FailedProcessResult(ex);
                        }
                    },
                    null);
            }

            // Otherwise a response can still be requested or the connection failure may be retried.
            return;
        }

        if (!writeAsyncContextCallback.TryHookReadResult())
        {
            return;
        }

        if (reflection.EndCalledAccessor.Invoke(readAsyncContext) || readAsyncContext.CompletedSynchronously)
        {
            // We need to process the result directly because the read callback has already fired. Force a copy because response has likely already been disposed.
            if (writeAsyncContextCallback.TryStartCompletion())
            {
                ProcessResult(
                    reflection,
                    readAsyncContext,
                    null,
                    writeAsyncContextCallback.Activity,
                    reflection.ResultAccessor(readAsyncContext)!,
                    forceResponseCopy: true,
                    request,
                    writeAsyncContextCallback.StartTimestamp,
                    writeAsyncContextCallback.ServerAuthority);
            }

            return;
        }

        // Hook into the result callback if it hasn't already fired.
        var callback = new AsyncCallbackWrapper(
            writeAsyncContextCallback.Request,
            writeAsyncContextCallback.Activity,
            reflection.AsyncCallbackAccessor(readAsyncContext),
            writeAsyncContextCallback.StartTimestamp,
            writeAsyncContextCallback.ServerAuthority,
            writeAsyncContextCallback);
        reflection.AsyncCallbackModifier(readAsyncContext, callback.AsyncCallback);
    }

    private static bool IsUnwrappedCancellation(Exception? exception)
        => exception is WebException { Status: WebExceptionStatus.RequestCanceled, Response: null, InnerException: null };

    private static void ProcessResult(
        ReflectionHolder reflection,
        IAsyncResult asyncResult,
        AsyncCallback? asyncCallback,
        Activity? activity,
        object result,
        bool forceResponseCopy,
        HttpWebRequest request,
        long startTimestamp,
        (string Address, int Port) serverAuthority,
        (DateTime EndTimeUtc, long EndTimestamp, Exception? RawException)? completion = null)
    {
        var state = new RequestCompletion(
            reflection,
            asyncResult,
            asyncCallback,
            activity,
            result,
            forceResponseCopy,
            request,
            startTimestamp,
            serverAuthority,
            completion);
        if (activity != null && Activity.Current is { } ambientActivity && ambientActivity != activity)
        {
            RunInExecutionContext(ProcessResultCore, state);
        }
        else
        {
            ProcessResultCore(state);
        }
    }

    private static void ProcessResultCore(RequestCompletion state)
    {
        var reflection = state.Reflection;
        var activity = state.Activity;
        var completion = state.Completion;
        HttpStatusCode? httpStatusCode = null;
        string? errorType = null;
        Version? protocolVersion = null;
        var activityStatus = ActivityStatusCode.Unset;

        // The activity of the context this is completing in, which is the one the original callback will see.
        var completionActivity = Activity.Current;

        // Activity may be null if we are not tracing in these cases:
        // 1. No listeners
        // 2. Request was filtered out
        // 3. Request was not sampled
        // We could be executing on a different thread now so restore the activity if needed.
        if (activity != null && Activity.Current != activity)
        {
            Activity.Current = activity;
        }

        HttpWebResponse? response = null;
        try
        {
            if (state.Result is Exception ex)
            {
                errorType = GetErrorType(ex);
                if (ex is WebException { Response: HttpWebResponse hwr })
                {
                    response = hwr;
                    httpStatusCode = response.StatusCode;
                    protocolVersion = response.ProtocolVersion;
                    activityStatus = SpanHelper.ResolveActivityStatusForHttpStatusCode(ActivityKind.Client, (int)response.StatusCode);
                    if (activityStatus == ActivityStatusCode.Error)
                    {
                        // override the errorType to statusCode for failures.
                        errorType = TelemetryHelper.GetStatusCodeString(response.StatusCode);
                    }

                    if (activity != null)
                    {
                        AddResponseTags(response, activity);
                        AddExceptionEvent(ex, activity, completion?.EndTimeUtc);
                    }
                }
                else
                {
                    activityStatus = ActivityStatusCode.Error;

                    // The terminal path can derive an HTTP status without having the exception
                    // that the framework will publish. Record only the raw exception available now.
                    var rawException = completion is { } terminal ? terminal.RawException : ex;
                    if (activity != null && rawException != null)
                    {
                        AddExceptionEvent(rawException, activity, completion?.EndTimeUtc);
                    }
                }
            }
            else
            {
                response = (HttpWebResponse)state.Result;

                if (state.ForceResponseCopy ||
                    (state.AsyncCallback == null && reflection.IsContextAwareResultChecker(state.AsyncResult)))
                {
                    // For async calls (where asyncResult is ContextAwareResult)...
                    // If no callback was set assume the user is manually calling BeginGetResponse & EndGetResponse
                    // in which case they could dispose the HttpWebResponse before our listeners have a chance to work with it.
                    // Disposed HttpWebResponse throws when accessing properties, so let's make a copy of the data to ensure that doesn't happen.

                    var responseCopy = reflection.HttpWebResponseCtor(
                    [
                        reflection.UriAccessor(response), reflection.VerbAccessor(response), reflection.CoreResponseDataAccessor(response), reflection.MediaTypeAccessor(response),
                        reflection.UsesProxySemanticsAccessor(response), DecompressionMethods.None,
                        reflection.IsWebSocketResponseAccessor(response), reflection.ConnectionGroupNameAccessor(response),
                    ]);

                    if (activity != null)
                    {
                        AddResponseTags(responseCopy, activity);
                    }

                    httpStatusCode = responseCopy.StatusCode;
                    protocolVersion = responseCopy.ProtocolVersion;
                }
                else
                {
                    if (activity != null)
                    {
                        AddResponseTags(response, activity);
                    }

                    httpStatusCode = response.StatusCode;
                    protocolVersion = response.ProtocolVersion;
                }

                activityStatus = SpanHelper.ResolveActivityStatusForHttpStatusCode(ActivityKind.Client, (int)httpStatusCode.Value);

                if (activityStatus == ActivityStatusCode.Error)
                {
                    // set the errorType to statusCode for failures.
                    errorType = TelemetryHelper.GetStatusCodeString(httpStatusCode.Value);
                }
            }
        }
        catch (Exception ex)
        {
            HttpInstrumentationEventSource.Log.FailedProcessResult(ex);
        }

        if (activity != null && activity.IsAllDataRequested)
        {
            activity.SetStatus(activityStatus);
            if (errorType != null)
            {
                activity.SetTag(SemanticConventions.AttributeErrorType, errorType);
            }

            if (response != null)
            {
                try
                {
                    TracingOptions.EnrichWithHttpWebResponse?.Invoke(activity, response);
                }
                catch (Exception ex)
                {
                    HttpInstrumentationEventSource.Log.EnrichmentException(ex);
                }
            }
        }

        if (activity != null)
        {
            try
            {
                if (completion is { } recordedCompletion)
                {
                    activity.SetEndTime(recordedCompletion.EndTimeUtc);
                }

                activity.Stop();
            }
            catch (Exception ex) when (completion != null)
            {
                HttpInstrumentationEventSource.Log.FailedProcessResult(ex);
            }
            finally
            {
                if (completionActivity != activity)
                {
                    // Stopping the request restores its parent, which may be unrelated to the context
                    // that ran the completion. Leave that context intact for the original callback.
                    Activity.Current = completionActivity is { IsStopped: false } ? completionActivity : null;
                }
            }
        }

        if (HttpClientRequestDuration.Enabled)
        {
            double durationS;
            if (activity != null)
            {
                durationS = activity.Duration.TotalSeconds;
            }
            else
            {
                var endTimestamp = completion?.EndTimestamp ?? Stopwatch.GetTimestamp();
                durationS = (endTimestamp - state.StartTimestamp) / (double)Stopwatch.Frequency;
            }

            TagList tags = default;

            var httpMethod = HttpTagHelper.RequestDataHelper.GetNormalizedHttpMethod(state.Request.Method);
            tags.Add(new KeyValuePair<string, object?>(SemanticConventions.AttributeHttpRequestMethod, httpMethod));

            tags.Add(SemanticConventions.AttributeServerAddress, state.ServerAuthority.Address);
            tags.Add(SemanticConventions.AttributeUrlScheme, state.Request.RequestUri.Scheme);
            if (protocolVersion != null)
            {
                tags.Add(SemanticConventions.AttributeNetworkProtocolVersion, RequestDataHelper.GetHttpProtocolVersion(protocolVersion));
            }

            tags.Add(SemanticConventions.AttributeServerPort, PortTelemetryHelper.GetBoxedPort(state.ServerAuthority.Port, cacheValue: true));

            if (httpStatusCode is { } statusCode)
            {
                tags.Add(SemanticConventions.AttributeHttpResponseStatusCode, TelemetryHelper.GetBoxedStatusCode(statusCode));
            }

            if (errorType != null)
            {
                tags.Add(SemanticConventions.AttributeErrorType, errorType);
            }

            HttpClientRequestDuration.Record(durationS, tags);
        }
    }

    private static ReflectionHolder? CreateReflectionObjects()
    {
        try
        {
            return new ReflectionHolder();
        }
        catch (Exception ex)
        {
            // If anything went wrong, just no-op. Write an event so at least we can find out.
            HttpInstrumentationEventSource.Log.ExceptionInitializingInstrumentation(typeof(HttpWebRequestActivitySource).FullName, ex);
            return null;
        }
    }

    private static void PerformInjection()
    {
        var servicePointTableField = typeof(ServicePointManager).GetField("s_ServicePointTable", BindingFlags.Static | BindingFlags.NonPublic)
                                     ?? throw new InvalidOperationException("Unable to access the ServicePointTable field");

        var originalTable = servicePointTableField.GetValue(null) as Hashtable ?? [];
        var newTable = new ServicePointHashtable(originalTable);

        foreach (DictionaryEntry existingServicePoint in originalTable)
        {
            HookServicePoint(existingServicePoint.Value);
        }

        servicePointTableField.SetValue(null, newTable);
    }

    private static void HookServicePoint(object value)
    {
        var reflection = Reflection;
        if (reflection is null)
        {
            return;
        }

        if (value is WeakReference weakRef
            && weakRef.IsAlive
            && weakRef.Target is ServicePoint servicePoint)
        {
            // Replace the ConnectionGroup hashtable inside this ServicePoint object,
            // which allows us to intercept each new ConnectionGroup object added under
            // this ServicePoint.
            var originalTable = reflection.ConnectionGroupListField.GetValue(servicePoint) as Hashtable ?? [];
            var newTable = new ConnectionGroupHashtable(originalTable);

            foreach (DictionaryEntry existingConnectionGroup in originalTable)
            {
                HookConnectionGroup(existingConnectionGroup.Value);
            }

            reflection.ConnectionGroupListField.SetValue(servicePoint, newTable);
        }
    }

    private static void HookConnectionGroup(object value)
    {
        var reflection = Reflection;
        if (reflection is null)
        {
            return;
        }

        if (reflection.ConnectionGroupType.IsInstanceOfType(value))
        {
            // Replace the Connection arraylist inside this ConnectionGroup object,
            // which allows us to intercept each new Connection object added under
            // this ConnectionGroup.
            var originalArrayList = reflection.ConnectionListField.GetValue(value) as ArrayList ?? [];
            var newArrayList = new ConnectionArrayList(originalArrayList);

            foreach (var connection in originalArrayList)
            {
                HookConnection(connection);
            }

            reflection.ConnectionListField.SetValue(value, newArrayList);
        }
    }

    private static void HookConnection(object value)
    {
        var reflection = Reflection;
        if (reflection is null)
        {
            return;
        }

        if (reflection.ConnectionType.IsInstanceOfType(value))
        {
            // Replace the HttpWebRequest arraylist inside this Connection object,
            // which allows us to intercept each new HttpWebRequest object added under
            // this Connection.
            var originalArrayList = reflection.WriteListField.GetValue(value) as ArrayList ?? [];
            var newArrayList = new HttpWebRequestArrayList(originalArrayList, value);

            reflection.WriteListField.SetValue(value, newArrayList);
        }
    }

    private static Func<HttpWebRequest, bool>? CreateRequestPropertyGetter(string name)
    {
        try
        {
            var getter = typeof(HttpWebRequest).GetProperty(name, BindingFlags.NonPublic | BindingFlags.Instance)?.GetGetMethod(nonPublic: true);
            return getter == null
                ? null
                : Delegate.CreateDelegate(typeof(Func<HttpWebRequest, bool>), getter, throwOnBindFailure: false) as Func<HttpWebRequest, bool>;
        }
        catch (Exception ex)
        {
            // Authority tagging can use the URI when private getters cannot be bound.
            HttpInstrumentationEventSource.Log.ExceptionInitializingInstrumentation(typeof(HttpWebRequestActivitySource).FullName, ex);
            return null;
        }
    }

    private static Func<TClass, TField>? CreateFieldGetter<TClass, TField>(string fieldName, BindingFlags flags)
        where TClass : class
    {
        var field = typeof(TClass).GetField(fieldName, flags);
        if (field != null)
        {
            var methodName = field.ReflectedType.FullName + ".get_" + field.Name;
            var getterMethod = new DynamicMethod(methodName, typeof(TField), [typeof(TClass)], true);
            var generator = getterMethod.GetILGenerator();
            generator.Emit(OpCodes.Ldarg_0);
            generator.Emit(OpCodes.Ldfld, field);
            generator.Emit(OpCodes.Ret);
            return (Func<TClass, TField>)getterMethod.CreateDelegate(typeof(Func<TClass, TField>));
        }

        return null;
    }

    /// <summary>
    /// Creates getter for a field defined in private or internal type
    /// represented with classType variable.
    /// </summary>
    private static Func<object, TField>? CreateFieldGetter<TField>(Type classType, string fieldName, BindingFlags flags)
    {
        var field = classType.GetField(fieldName, flags);
        if (field != null)
        {
            var methodName = classType.FullName + ".get_" + field.Name;
            var getterMethod = new DynamicMethod(methodName, typeof(TField), [typeof(object)], true);
            var generator = getterMethod.GetILGenerator();
            generator.Emit(OpCodes.Ldarg_0);
            generator.Emit(OpCodes.Castclass, classType);
            generator.Emit(OpCodes.Ldfld, field);
            generator.Emit(OpCodes.Ret);

            return (Func<object, TField>)getterMethod.CreateDelegate(typeof(Func<object, TField>));
        }

        return null;
    }

    /// <summary>
    /// Creates setter for a field defined in private or internal type
    /// represented with classType variable.
    /// </summary>
    private static Action<object, TField>? CreateFieldSetter<TField>(Type classType, string fieldName, BindingFlags flags)
    {
        var field = classType.GetField(fieldName, flags);
        if (field != null)
        {
            var methodName = classType.FullName + ".set_" + field.Name;
            var setterMethod = new DynamicMethod(methodName, null, [typeof(object), typeof(TField)], true);
            var generator = setterMethod.GetILGenerator();
            generator.Emit(OpCodes.Ldarg_0);
            generator.Emit(OpCodes.Castclass, classType);
            generator.Emit(OpCodes.Ldarg_1);
            generator.Emit(OpCodes.Stfld, field);
            generator.Emit(OpCodes.Ret);

            return (Action<object, TField>)setterMethod.CreateDelegate(typeof(Action<object, TField>));
        }

        return null;
    }

    /// <summary>
    /// Creates an "is" method for the private or internal type.
    /// </summary>
    private static Func<object, bool> CreateTypeChecker(Type classType)
    {
        var methodName = classType.FullName + ".typeCheck";
        var setterMethod = new DynamicMethod(methodName, typeof(bool), [typeof(object)], true);
        var generator = setterMethod.GetILGenerator();
        generator.Emit(OpCodes.Ldarg_0);
        generator.Emit(OpCodes.Isinst, classType);
        generator.Emit(OpCodes.Ldnull);
        generator.Emit(OpCodes.Cgt_Un);
        generator.Emit(OpCodes.Ret);

        return (Func<object, bool>)setterMethod.CreateDelegate(typeof(Func<object, bool>));
    }

    /// <summary>
    /// Creates an instance of T using a private or internal ctor.
    /// </summary>
    private static Func<object?[], T> CreateTypeInstance<T>(ConstructorInfo constructorInfo)
    {
        var classType = typeof(T);
        var methodName = classType.FullName + ".ctor";
        var setterMethod = new DynamicMethod(methodName, classType, [typeof(object[])], true);
        var generator = setterMethod.GetILGenerator();

        var ctorParams = constructorInfo.GetParameters();
        for (var i = 0; i < ctorParams.Length; i++)
        {
            generator.Emit(OpCodes.Ldarg_0);
            switch (i)
            {
                case 0: generator.Emit(OpCodes.Ldc_I4_0); break;
                case 1: generator.Emit(OpCodes.Ldc_I4_1); break;
                case 2: generator.Emit(OpCodes.Ldc_I4_2); break;
                case 3: generator.Emit(OpCodes.Ldc_I4_3); break;
                case 4: generator.Emit(OpCodes.Ldc_I4_4); break;
                case 5: generator.Emit(OpCodes.Ldc_I4_5); break;
                case 6: generator.Emit(OpCodes.Ldc_I4_6); break;
                case 7: generator.Emit(OpCodes.Ldc_I4_7); break;
                case 8: generator.Emit(OpCodes.Ldc_I4_8); break;
                default: generator.Emit(OpCodes.Ldc_I4, i); break;
            }

            generator.Emit(OpCodes.Ldelem_Ref);
            var paramType = ctorParams[i].ParameterType;
            generator.Emit(paramType.IsValueType ? OpCodes.Unbox_Any : OpCodes.Castclass, paramType);
        }

        generator.Emit(OpCodes.Newobj, constructorInfo);
        generator.Emit(OpCodes.Ret);

        return (Func<object?[], T>)setterMethod.CreateDelegate(typeof(Func<object?[], T>));
    }

    private readonly struct RequestCompletion(
        ReflectionHolder reflection,
        IAsyncResult asyncResult,
        AsyncCallback? asyncCallback,
        Activity? activity,
        object result,
        bool forceResponseCopy,
        HttpWebRequest request,
        long startTimestamp,
        (string Address, int Port) serverAuthority,
        (DateTime EndTimeUtc, long EndTimestamp, Exception? RawException)? completion)
    {
        public ReflectionHolder Reflection { get; } = reflection;

        public IAsyncResult AsyncResult { get; } = asyncResult;

        public AsyncCallback? AsyncCallback { get; } = asyncCallback;

        public Activity? Activity { get; } = activity;

        public object Result { get; } = result;

        public bool ForceResponseCopy { get; } = forceResponseCopy;

        public HttpWebRequest Request { get; } = request;

        public long StartTimestamp { get; } = startTimestamp;

        public (string Address, int Port) ServerAuthority { get; } = serverAuthority;

        public (DateTime EndTimeUtc, long EndTimestamp, Exception? RawException)? Completion { get; } = completion;
    }

    private readonly struct ExecutionContextScope<TState>(Action<TState> callback, TState state) : IAsyncStateMachine
    {
        public void MoveNext() => callback(state);

        public void SetStateMachine(IAsyncStateMachine stateMachine) => throw new NotSupportedException();
    }

    private class HashtableWrapper : Hashtable, IEnumerable
    {
        private readonly Hashtable table;

        internal HashtableWrapper(Hashtable table)
            : base()
        {
            this.table = table;
        }

        public override int Count => this.table.Count;

        public override bool IsReadOnly => this.table.IsReadOnly;

        public override bool IsFixedSize => this.table.IsFixedSize;

        public override bool IsSynchronized => this.table.IsSynchronized;

        public override object SyncRoot => this.table.SyncRoot;

        public override ICollection Keys => this.table.Keys;

        public override ICollection Values => this.table.Values;

        public override object this[object key]
        {
            get => this.table[key];
            set => this.table[key] = value;
        }

        public override void Add(object key, object value)
            => this.table.Add(key, value);

        public override void Clear()
            => this.table.Clear();

        public override bool Contains(object key)
            => this.table.Contains(key);

        public override bool ContainsKey(object key)
            => this.table.ContainsKey(key);

        public override bool ContainsValue(object value)
            => this.table.ContainsValue(value);

        public override void CopyTo(Array array, int arrayIndex)
            => this.table.CopyTo(array, arrayIndex);

        public override object Clone()
            => new HashtableWrapper((Hashtable)this.table.Clone());

        IEnumerator IEnumerable.GetEnumerator()
            => this.table.GetEnumerator();

        public override IDictionaryEnumerator GetEnumerator()
            => this.table.GetEnumerator();

        public override void Remove(object key)
            => this.table.Remove(key);
    }

    /// <summary>
    /// Helper class used for ServicePointManager.s_ServicePointTable. The goal here is to
    /// intercept each new ServicePoint object being added to ServicePointManager.s_ServicePointTable
    /// and replace its ConnectionGroupList hashtable field.
    /// </summary>
    private sealed class ServicePointHashtable(Hashtable table) : HashtableWrapper(table)
    {
        public override object this[object key]
        {
            get => base[key];
            set
            {
                HookServicePoint(value);
                base[key] = value;
            }
        }
    }

    /// <summary>
    /// Helper class used for ServicePoint.m_ConnectionGroupList. The goal here is to
    /// intercept each new ConnectionGroup object being added to ServicePoint.m_ConnectionGroupList
    /// and replace its m_ConnectionList arraylist field.
    /// </summary>
    private sealed class ConnectionGroupHashtable(Hashtable table) : HashtableWrapper(table)
    {
        public override object this[object key]
        {
            get => base[key];
            set
            {
                HookConnectionGroup(value);
                base[key] = value;
            }
        }
    }

    /// <summary>
    /// Helper class used to wrap the array list object. This class itself doesn't actually
    /// have the array elements, but rather access another array list that's given at
    /// construction time.
    /// </summary>
    private class ArrayListWrapper(ArrayList list) : ArrayList
    {
        private ArrayList list = list;

        public override int Capacity
        {
            get => this.list.Capacity;
            set => this.list.Capacity = value;
        }

        public override int Count => this.list.Count;

        public override bool IsReadOnly => this.list.IsReadOnly;

        public override bool IsFixedSize => this.list.IsFixedSize;

        public override bool IsSynchronized => this.list.IsSynchronized;

        public override object SyncRoot => this.list.SyncRoot;

        public override object this[int index]
        {
            get => this.list[index];
            set => this.list[index] = value;
        }

        public override int Add(object value)
            => this.list.Add(value);

        public override void AddRange(ICollection c)
            => this.list.AddRange(c);

        public override int BinarySearch(object value)
            => this.list.BinarySearch(value);

        public override int BinarySearch(object value, IComparer comparer)
            => this.list.BinarySearch(value, comparer);

        public override int BinarySearch(int index, int count, object value, IComparer comparer)
            => this.list.BinarySearch(index, count, value, comparer);

        public override void Clear()
            => this.list.Clear();

        public override object Clone()
            => new ArrayListWrapper((ArrayList)this.list.Clone());

        public override bool Contains(object item)
            => this.list.Contains(item);

        public override void CopyTo(Array array)
            => this.list.CopyTo(array);

        public override void CopyTo(Array array, int arrayIndex)
            => this.list.CopyTo(array, arrayIndex);

        public override void CopyTo(int index, Array array, int arrayIndex, int count)
            => this.list.CopyTo(index, array, arrayIndex, count);

        public override IEnumerator GetEnumerator()
            => this.list.GetEnumerator();

        public override IEnumerator GetEnumerator(int index, int count)
            => this.list.GetEnumerator(index, count);

        public override int IndexOf(object value)
            => this.list.IndexOf(value);

        public override int IndexOf(object value, int startIndex)
            => this.list.IndexOf(value, startIndex);

        public override int IndexOf(object value, int startIndex, int count)
            => this.list.IndexOf(value, startIndex, count);

        public override void Insert(int index, object value)
            => this.list.Insert(index, value);

        public override void InsertRange(int index, ICollection c)
            => this.list.InsertRange(index, c);

        public override int LastIndexOf(object value)
            => this.list.LastIndexOf(value);

        public override int LastIndexOf(object value, int startIndex)
            => this.list.LastIndexOf(value, startIndex);

        public override int LastIndexOf(object value, int startIndex, int count)
            => this.list.LastIndexOf(value, startIndex, count);

        public override void Remove(object obj)
            => this.list.Remove(obj);

        public override void RemoveAt(int index)
            => this.list.RemoveAt(index);

        public override void RemoveRange(int index, int count)
            => this.list.RemoveRange(index, count);

        public override void Reverse(int index, int count)
            => this.list.Reverse(index, count);

        public override void SetRange(int index, ICollection c)
            => this.list.SetRange(index, c);

        public override ArrayList GetRange(int index, int count)
            => this.list.GetRange(index, count);

        public override void Sort()
            => this.list.Sort();

        public override void Sort(IComparer comparer)
            => this.list.Sort(comparer);

        public override void Sort(int index, int count, IComparer comparer)
            => this.list.Sort(index, count, comparer);

        public override object[] ToArray()
            => this.list.ToArray();

        public override Array ToArray(Type type)
            => this.list.ToArray(type);

        public override void TrimToSize()
            => this.list.TrimToSize();

        public ArrayList Swap()
        {
            var old = this.list;
            this.list = [with(old.Capacity)];
            return old;
        }
    }

    /// <summary>
    /// Helper class used for ConnectionGroup.m_ConnectionList. The goal here is to
    /// intercept each new Connection object being added to ConnectionGroup.m_ConnectionList
    /// and replace its m_WriteList arraylist field.
    /// </summary>
    private sealed class ConnectionArrayList(ArrayList list) : ArrayListWrapper(list)
    {
        public override int Add(object value)
        {
            HookConnection(value);
            return base.Add(value);
        }
    }

    /// <summary>
    /// Helper class used for Connection.m_WriteList. The goal here is to
    /// intercept all new HttpWebRequest objects being added to Connection.m_WriteList
    /// and notify the listener about the HttpWebRequest that's about to send a request.
    /// It also intercepts all HttpWebRequest objects that are about to get removed from
    /// Connection.m_WriteList as they have completed the request.
    /// </summary>
    private sealed class HttpWebRequestArrayList(ArrayList list, object connection) : ArrayListWrapper(list)
    {
        public override int Add(object value)
        {
            // Add before firing events so if some user code cancels/aborts the request it will be found in the outstanding list.
            var index = base.Add(value);

            if (value is HttpWebRequest request)
            {
                ProcessRequestInCallerContext(request);
            }

            return index;
        }

        public override void RemoveAt(int index)
        {
            var request = this[index];

            base.RemoveAt(index);

            if (request is HttpWebRequest webRequest)
            {
                HookOrProcessResult(webRequest);
            }
        }

        public override void Clear()
        {
            var oldList = this.Swap();
            var reflection = Reflection;
            var connectionInnerExceptionAccessor = reflection?.ConnectionInnerExceptionAccessor;
            var connectionErrorAccessor = reflection?.ConnectionErrorAccessor;
            var abortedAccessor = reflection?.AbortedAccessor;
            var bodyStartedAccessor = reflection?.BodyStartedAccessor;
            var onceFailedAccessor = reflection?.OnceFailedAccessor;
            var connectionException = connectionInnerExceptionAccessor?.Invoke(connection);
            var connectionStatus = connectionErrorAccessor?.Invoke(connection);
            HttpWebRequest? pipelinedCancellation = null;
            if (oldList.Count > 1 &&
                abortedAccessor != null &&
                connectionStatus == WebExceptionStatus.RequestCanceled &&
                IsUnwrappedCancellation(connectionException))
            {
                pipelinedCancellation = FindOnlyAbortedRequest(oldList, abortedAccessor);
            }

            for (var i = 0; i < oldList.Count; i++)
            {
                if (oldList[i] is HttpWebRequest request)
                {
                    // Other requests in the pipeline can retry. A cancellation can identify the
                    // aborted request, but the connection exception itself is shared across the list.
                    var isPipelinedCancellation = request == pipelinedCancellation;
                    var terminalWriteFailure = isPipelinedCancellation ||
                        (oldList.Count == 1 &&
                         connectionInnerExceptionAccessor != null &&
                         abortedAccessor != null &&
                         bodyStartedAccessor != null &&
                         (abortedAccessor(request) != 0 ||
                          (bodyStartedAccessor(request) &&
                           IsTerminalConnectionException(connectionException, onceFailedAccessor?.Invoke(request) == true))));

                    HookOrProcessResult(
                        request,
                        terminalWriteFailure ? connection : null,
                        (isPipelinedCancellation ? null : connectionException, connectionStatus));
                }
            }
        }

        private static HttpWebRequest? FindOnlyAbortedRequest(ArrayList requests, Func<object, int> abortedAccessor)
        {
            HttpWebRequest? abortedRequest = null;
            foreach (var entry in requests)
            {
                if (entry is HttpWebRequest request && abortedAccessor(request) != 0)
                {
                    if (abortedRequest != null)
                    {
                        return null;
                    }

                    abortedRequest = request;
                }
            }

            return abortedRequest;
        }
    }

    /// <summary>
    /// A closure object so our state is available when our callback executes.
    /// </summary>
    private sealed class AsyncCallbackWrapper
    {
        private readonly AsyncCallbackWrapper completionOwner;
        private AsyncCallback? originalCallback;
        private int completionState;

        public AsyncCallbackWrapper(
            HttpWebRequest request,
            Activity? activity,
            AsyncCallback? originalCallback,
            long startTimestamp,
            (string Address, int Port) serverAuthority,
            AsyncCallbackWrapper? completionOwner = null)
        {
            this.Request = request;
            this.Activity = activity;
            this.originalCallback = originalCallback;
            this.StartTimestamp = startTimestamp;
            this.ServerAuthority = serverAuthority;
            this.completionOwner = completionOwner ?? this;
        }

        public HttpWebRequest Request { get; }

        public Activity? Activity { get; }

        public long StartTimestamp { get; }

        public (string Address, int Port) ServerAuthority { get; }

        public bool TryHookReadResult() => Interlocked.CompareExchange(ref this.completionOwner.completionState, 1, 0) == 0;

        public bool TryStartTerminalCompletion() => Interlocked.CompareExchange(ref this.completionOwner.completionState, 2, 0) == 0;

        public bool TryStartCompletion() => Interlocked.Exchange(ref this.completionOwner.completionState, 2) != 2;

        public void AsyncCallback(IAsyncResult asyncResult)
        {
            // The framework can queue this callback after publishing the result. Take
            // the caller's callback only when the framework dispatches the wrapper.
            var callback = Interlocked.Exchange(ref this.originalCallback, null);

            try
            {
                var reflection = Reflection;
                if (reflection is not null)
                {
                    var result = reflection.ResultAccessor(asyncResult);
                    if ((result is Exception or HttpWebResponse) && this.TryStartCompletion())
                    {
                        ProcessResult(
                            reflection,
                            asyncResult,
                            callback,
                            this.Activity,
                            result,
                            forceResponseCopy: false,
                            this.Request,
                            this.StartTimestamp,
                            this.ServerAuthority);
                    }
                }
            }
            finally
            {
                callback?.Invoke(asyncResult);
            }
        }
    }

    /// <summary>
    /// Holds every object resolved via reflection that is required to hook into
    /// <see cref="HttpWebRequest"/>. Resolving all members up-front and storing them as
    /// non-nullable fields means callers can use them without null-forgiving operators;
    /// the constructor throws if any member cannot be resolved so an incomplete instance
    /// is never observed.
    /// </summary>
    private sealed class ReflectionHolder
    {
        public readonly FieldInfo ConnectionGroupListField;
        public readonly Type ConnectionGroupType;
        public readonly FieldInfo ConnectionListField;
        public readonly Type ConnectionType;
        public readonly FieldInfo WriteListField;
        public readonly Func<object, Exception?>? ConnectionInnerExceptionAccessor;
        public readonly Func<object, WebExceptionStatus>? ConnectionErrorAccessor;
        public readonly Func<object, IAsyncResult?> WriteAResultAccessor;
        public readonly Func<object, IAsyncResult?> ReadAResultAccessor;
        public readonly Func<object, int>? AbortedAccessor;
        public readonly Func<object, bool>? BodyStartedAccessor;
        public readonly Func<object, bool>? OnceFailedAccessor;
        public readonly Func<HttpWebRequest, bool>? UseCustomHostAccessor;
        public readonly Func<HttpWebRequest, bool>? RequestUsesProxySemanticsAccessor;

        // LazyAsyncResult & ContextAwareResult
        public readonly Func<object, AsyncCallback?> AsyncCallbackAccessor;
        public readonly Action<object, AsyncCallback?> AsyncCallbackModifier;
        public readonly Func<object, bool> EndCalledAccessor;
        public readonly Func<object, object?> ResultAccessor;
        public readonly Func<object, bool> IsContextAwareResultChecker;
        public readonly Func<object, ExecutionContext?> ContextAccessor;
        public readonly Func<object, object?> PostingLockAccessor;

        // HttpWebResponse
        public readonly Func<object?[], HttpWebResponse> HttpWebResponseCtor;
        public readonly Func<HttpWebResponse, Uri> UriAccessor;
        public readonly Func<HttpWebResponse, object?> VerbAccessor;
        public readonly Func<HttpWebResponse, string?> MediaTypeAccessor;
        public readonly Func<HttpWebResponse, bool> UsesProxySemanticsAccessor;
        public readonly Func<HttpWebResponse, object?> CoreResponseDataAccessor;
        public readonly Func<HttpWebResponse, bool> IsWebSocketResponseAccessor;
        public readonly Func<HttpWebResponse, string?> ConnectionGroupNameAccessor;

        public ReflectionHolder()
        {
            // At any point, if the operation failed, it should just throw. The caller should catch all exceptions and swallow.

            var servicePointType = typeof(ServicePoint);
            var systemNetHttpAssembly = servicePointType.Assembly;

            var connectionGroupListField = servicePointType.GetField("m_ConnectionGroupList", BindingFlags.Instance | BindingFlags.NonPublic);
            var connectionGroupType = systemNetHttpAssembly?.GetType("System.Net.ConnectionGroup");
            var connectionListField = connectionGroupType?.GetField("m_ConnectionList", BindingFlags.Instance | BindingFlags.NonPublic);
            var connectionType = systemNetHttpAssembly?.GetType("System.Net.Connection");
            var writeListField = connectionType?.GetField("m_WriteList", BindingFlags.Instance | BindingFlags.NonPublic);
            var connectionInnerExceptionAccessor = connectionType == null
                ? null
                : CreateFieldGetter<Exception?>(connectionType, "m_InnerException", BindingFlags.NonPublic | BindingFlags.Instance);
            var connectionErrorAccessor = connectionType == null
                ? null
                : CreateFieldGetter<WebExceptionStatus>(connectionType, "m_Error", BindingFlags.NonPublic | BindingFlags.Instance);

            var writeAResultAccessor = CreateFieldGetter<IAsyncResult?>(typeof(HttpWebRequest), "_WriteAResult", BindingFlags.NonPublic | BindingFlags.Instance);
            var readAResultAccessor = CreateFieldGetter<IAsyncResult?>(typeof(HttpWebRequest), "_ReadAResult", BindingFlags.NonPublic | BindingFlags.Instance);
            var abortedAccessor = CreateFieldGetter<int>(typeof(HttpWebRequest), "m_Aborted", BindingFlags.NonPublic | BindingFlags.Instance);
            var bodyStartedAccessor = CreateFieldGetter<bool>(typeof(HttpWebRequest), "m_BodyStarted", BindingFlags.NonPublic | BindingFlags.Instance);
            var onceFailedAccessor = CreateFieldGetter<bool>(typeof(HttpWebRequest), "m_OnceFailed", BindingFlags.NonPublic | BindingFlags.Instance);

            // LazyAsyncResult & ContextAwareResult
            Func<object, AsyncCallback?>? asyncCallbackAccessor = null;
            Action<object, AsyncCallback?>? asyncCallbackModifier = null;
            Func<object, object?>? asyncStateAccessor = null;
            Action<object, object?>? asyncStateModifier = null;
            Func<object, bool>? endCalledAccessor = null;
            Func<object, object?>? resultAccessor = null;
            Func<object, bool>? isContextAwareResultChecker = null;
            Func<object, ExecutionContext?>? contextAccessor = null;
            Func<object, object?>? postingLockAccessor = null;

            var lazyAsyncResultType = systemNetHttpAssembly?.GetType("System.Net.LazyAsyncResult");
            if (lazyAsyncResultType != null)
            {
                asyncCallbackAccessor = CreateFieldGetter<AsyncCallback?>(lazyAsyncResultType, "m_AsyncCallback", BindingFlags.NonPublic | BindingFlags.Instance);
                asyncCallbackModifier = CreateFieldSetter<AsyncCallback?>(lazyAsyncResultType, "m_AsyncCallback", BindingFlags.NonPublic | BindingFlags.Instance);
                asyncStateAccessor = CreateFieldGetter<object?>(lazyAsyncResultType, "m_AsyncState", BindingFlags.NonPublic | BindingFlags.Instance);
                asyncStateModifier = CreateFieldSetter<object?>(lazyAsyncResultType, "m_AsyncState", BindingFlags.NonPublic | BindingFlags.Instance);
                endCalledAccessor = CreateFieldGetter<bool>(lazyAsyncResultType, "m_EndCalled", BindingFlags.NonPublic | BindingFlags.Instance);
                resultAccessor = CreateFieldGetter<object?>(lazyAsyncResultType, "m_Result", BindingFlags.NonPublic | BindingFlags.Instance);
            }

            var contextAwareResultType = systemNetHttpAssembly?.GetType("System.Net.ContextAwareResult");
            if (contextAwareResultType != null)
            {
                isContextAwareResultChecker = CreateTypeChecker(contextAwareResultType);
                contextAccessor = CreateFieldGetter<ExecutionContext?>(contextAwareResultType, "_Context", BindingFlags.NonPublic | BindingFlags.Instance);
                postingLockAccessor = CreateFieldGetter<object?>(contextAwareResultType, "_Lock", BindingFlags.NonPublic | BindingFlags.Instance);
            }

            // HttpWebResponse
            Func<object?[], HttpWebResponse>? httpWebResponseCtor = null;

            var knownHttpVerbType = systemNetHttpAssembly?.GetType("System.Net.KnownHttpVerb");
            var coreResponseData = systemNetHttpAssembly?.GetType("System.Net.CoreResponseData");

            if (knownHttpVerbType != null && coreResponseData != null)
            {
                var constructorParameterTypes = new Type[]
                {
                    typeof(Uri), knownHttpVerbType, coreResponseData, typeof(string),
                    typeof(bool), typeof(DecompressionMethods),
                    typeof(bool), typeof(string),
                };

                var ctor = typeof(HttpWebResponse).GetConstructor(
                    BindingFlags.NonPublic | BindingFlags.Instance,
                    null,
                    constructorParameterTypes,
                    null);

                if (ctor != null)
                {
                    httpWebResponseCtor = CreateTypeInstance<HttpWebResponse>(ctor);
                }
            }

            var uriAccessor = CreateFieldGetter<HttpWebResponse, Uri>("m_Uri", BindingFlags.NonPublic | BindingFlags.Instance);
            var verbAccessor = CreateFieldGetter<HttpWebResponse, object?>("m_Verb", BindingFlags.NonPublic | BindingFlags.Instance);
            var mediaTypeAccessor = CreateFieldGetter<HttpWebResponse, string?>("m_MediaType", BindingFlags.NonPublic | BindingFlags.Instance);
            var usesProxySemanticsAccessor = CreateFieldGetter<HttpWebResponse, bool>("m_UsesProxySemantics", BindingFlags.NonPublic | BindingFlags.Instance);
            var coreResponseDataAccessor = CreateFieldGetter<HttpWebResponse, object?>("m_CoreResponseData", BindingFlags.NonPublic | BindingFlags.Instance);
            var isWebSocketResponseAccessor = CreateFieldGetter<HttpWebResponse, bool>("m_IsWebSocketResponse", BindingFlags.NonPublic | BindingFlags.Instance);
            var connectionGroupNameAccessor = CreateFieldGetter<HttpWebResponse, string?>("m_ConnectionGroupName", BindingFlags.NonPublic | BindingFlags.Instance);

            // Double checking to make sure we have all the pieces initialized.
            // asyncStateAccessor/asyncStateModifier are validated here to keep the original
            // initialization gate even though they are not consumed at runtime.
            if (connectionGroupListField == null ||
                connectionGroupType == null ||
                connectionListField == null ||
                connectionType == null ||
                writeListField == null ||
                writeAResultAccessor == null ||
                readAResultAccessor == null ||
                asyncCallbackAccessor == null ||
                asyncCallbackModifier == null ||
                asyncStateAccessor == null ||
                asyncStateModifier == null ||
                endCalledAccessor == null ||
                resultAccessor == null ||
                isContextAwareResultChecker == null ||
                httpWebResponseCtor == null ||
                uriAccessor == null ||
                verbAccessor == null ||
                mediaTypeAccessor == null ||
                usesProxySemanticsAccessor == null ||
                coreResponseDataAccessor == null ||
                isWebSocketResponseAccessor == null ||
                connectionGroupNameAccessor == null)
            {
                // If anything went wrong here, just throw. There is nothing we can do.
                throw new InvalidOperationException("Unable to initialize all required reflection objects");
            }

            this.ConnectionGroupListField = connectionGroupListField;
            this.ConnectionGroupType = connectionGroupType;
            this.ConnectionListField = connectionListField;
            this.ConnectionType = connectionType;
            this.WriteListField = writeListField;
            this.ConnectionInnerExceptionAccessor = connectionInnerExceptionAccessor;
            this.ConnectionErrorAccessor = connectionErrorAccessor;
            this.WriteAResultAccessor = writeAResultAccessor;
            this.ReadAResultAccessor = readAResultAccessor;
            this.AbortedAccessor = abortedAccessor;
            this.BodyStartedAccessor = bodyStartedAccessor;
            this.OnceFailedAccessor = onceFailedAccessor;
            this.UseCustomHostAccessor = CreateRequestPropertyGetter("UseCustomHost");
            this.RequestUsesProxySemanticsAccessor = CreateRequestPropertyGetter("UsesProxySemantics");
            this.AsyncCallbackAccessor = asyncCallbackAccessor;
            this.AsyncCallbackModifier = asyncCallbackModifier;
            this.EndCalledAccessor = endCalledAccessor;
            this.ResultAccessor = resultAccessor;
            this.IsContextAwareResultChecker = isContextAwareResultChecker;

            // These are only used to attribute queued requests to their caller. If they are not
            // available, requests are processed in the context of the current thread as before.
            this.ContextAccessor = contextAccessor ?? (static _ => null);
            this.PostingLockAccessor = postingLockAccessor ?? (static _ => null);
            this.HttpWebResponseCtor = httpWebResponseCtor;
            this.UriAccessor = uriAccessor;
            this.VerbAccessor = verbAccessor;
            this.MediaTypeAccessor = mediaTypeAccessor;
            this.UsesProxySemanticsAccessor = usesProxySemanticsAccessor;
            this.CoreResponseDataAccessor = coreResponseDataAccessor;
            this.IsWebSocketResponseAccessor = isWebSocketResponseAccessor;
            this.ConnectionGroupNameAccessor = connectionGroupNameAccessor;
        }
    }
}
#endif

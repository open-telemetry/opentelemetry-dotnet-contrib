// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using Amazon.Lambda.Core;
using OpenTelemetry.AWS;
using OpenTelemetry.Context;
using OpenTelemetry.Instrumentation.AWSLambda.Implementation;
using OpenTelemetry.Internal;
using OpenTelemetry.Trace;
using ActivitySourceFactory = OpenTelemetry.Trace.ActivitySourceFactory;

namespace OpenTelemetry.Instrumentation.AWSLambda;

/// <summary>
/// Wrapper class for AWS Lambda handlers.
/// </summary>
public static class AWSLambdaWrapper
{
    internal const string ActivitySourceName = "OpenTelemetry.Instrumentation.AWSLambda";

    internal const string DisableUrlQueryRedactionEnvVarName = "OTEL_DOTNET_EXPERIMENTAL_AWS_LAMBDA_DISABLE_URL_QUERY_REDACTION";

    internal const string RuntimeApiEnvVarName = "AWS_LAMBDA_RUNTIME_API";

    private const string BaggageSlotName = "otel.baggage";

    private const string ErrorTypeAttributeName = "error.type";

    private static readonly Lazy<ActivitySource> AWSLambdaActivitySource = new(CreateActivitySource);

    private static int isColdStart = 1;

    /// <summary>
    /// Gets or sets a value indicating whether AWS X-Ray propagation should be ignored. Default value is false.
    /// </summary>
    internal static bool DisableAwsXRayContextExtraction { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether query string value redaction in HTTP span
    /// attributes is disabled. Default value is false (redaction enabled). Configured from the
    /// <see cref="DisableUrlQueryRedactionEnvVarName"/> environment variable.
    /// </summary>
    internal static bool DisableUrlQueryRedaction { get; set; } = IsUrlQueryRedactionDisabledFromEnvironment();

    internal static AWSSemanticConventions AWSSemanticConventions { get; set; } = new();

    internal static Action<Activity, object?, ILambdaContext>? EnrichWithInput { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether exceptions thrown by the handler are recorded
    /// as <c>exception</c> events on the invocation activity. Default value is false.
    /// </summary>
    internal static bool RecordException { get; set; }

#pragma warning disable RS0026 // Do not add multiple public overloads with optional parameters

    /// <summary>
    /// Tracing wrapper for Lambda handler.
    /// </summary>
    /// <typeparam name="TInput">Input.</typeparam>
    /// <typeparam name="TResult">Output result.</typeparam>
    /// <param name="tracerProvider">TracerProvider passed in.</param>
    /// <param name="lambdaHandler">Lambda handler function passed in.</param>
    /// <param name="input">Instance of input.</param>
    /// <param name="context">Instance of lambda context.</param>
    /// <param name="parentContext">
    /// The optional parent context <see cref="ActivityContext"/> is used for Activity object creation.
    /// If no parent context provided, incoming request is used to extract one.
    /// If parent is not extracted from incoming request then X-Ray propagation is used to extract one
    /// unless X-Ray propagation is disabled in the configuration for this wrapper.
    /// </param>
    /// <returns>Instance of output result.</returns>
    public static TResult Trace<TInput, TResult>(
        TracerProvider? tracerProvider,
        Func<TInput, ILambdaContext, TResult> lambdaHandler,
        TInput input,
        ILambdaContext context,
        ActivityContext parentContext = default)
    {
        Guard.ThrowIfNull(lambdaHandler);

        return TraceInternal(tracerProvider, lambdaHandler, input, context, parentContext);
    }

    /// <summary>
    /// Tracing wrapper for Lambda handler.
    /// </summary>
    /// <typeparam name="TInput">Input.</typeparam>
    /// <param name="tracerProvider">TracerProvider passed in.</param>
    /// <param name="lambdaHandler">Lambda handler function passed in.</param>
    /// <param name="input">Instance of input.</param>
    /// <param name="context">Instance of lambda context.</param>
    /// <param name="parentContext">
    /// The optional parent context <see cref="ActivityContext"/> is used for Activity object creation.
    /// If no parent context provided, incoming request is used to extract one.
    /// If parent is not extracted from incoming request then X-Ray propagation is used to extract one
    /// unless X-Ray propagation is disabled in the configuration for this wrapper.
    /// </param>
    public static void Trace<TInput>(
        TracerProvider? tracerProvider,
        Action<TInput, ILambdaContext> lambdaHandler,
        TInput input,
        ILambdaContext context,
        ActivityContext parentContext = default)
    {
        Guard.ThrowIfNull(lambdaHandler);

        object? Handler(TInput input, ILambdaContext context)
        {
            lambdaHandler(input, context);
            return null;
        }

        TraceInternal(tracerProvider, Handler, input, context, parentContext);
    }

    /// <summary>
    /// Tracing wrapper for async Lambda handler.
    /// </summary>
    /// <typeparam name="TInput">Input.</typeparam>
    /// <param name="tracerProvider">TracerProvider passed in.</param>
    /// <param name="lambdaHandler">Lambda handler function passed in.</param>
    /// <param name="input">Instance of input.</param>
    /// <param name="context">Lambda context (optional, but strongly recommended).</param>
    /// <param name="parentContext">
    /// The optional parent context <see cref="ActivityContext"/> is used for Activity object creation.
    /// If no parent context provided, incoming request is used to extract one.
    /// If parent is not extracted from incoming request then X-Ray propagation is used to extract one
    /// unless X-Ray propagation is disabled in the configuration for this wrapper.
    /// </param>
    /// <returns>Task.</returns>
    public static Task TraceAsync<TInput>(
        TracerProvider? tracerProvider,
        Func<TInput, ILambdaContext, Task> lambdaHandler,
        TInput input,
        ILambdaContext context,
        ActivityContext parentContext = default)
    {
        Guard.ThrowIfNull(lambdaHandler);

        async Task<object?> Handler(TInput input, ILambdaContext context)
        {
            await lambdaHandler(input, context).ConfigureAwait(false);
            return null;
        }

        return TraceInternalAsync(tracerProvider, Handler, input, context, parentContext);
    }

    /// <summary>
    /// Tracing wrapper for async Lambda handler.
    /// </summary>
    /// <typeparam name="TInput">Input.</typeparam>
    /// <typeparam name="TResult">Output result.</typeparam>
    /// <param name="tracerProvider">TracerProvider passed in.</param>
    /// <param name="lambdaHandler">Lambda handler function passed in.</param>
    /// <param name="input">Instance of input.</param>
    /// <param name="context">Instance of lambda context.</param>
    /// <param name="parentContext">
    /// The optional parent context <see cref="ActivityContext"/> is used for Activity object creation.
    /// If no parent context provided, incoming request is used to extract one.
    /// If parent is not extracted from incoming request then X-Ray propagation is used to extract one
    /// unless X-Ray propagation is disabled in the configuration for this wrapper.
    /// </param>
    /// <returns>Task of result.</returns>
    public static Task<TResult> TraceAsync<TInput, TResult>(
        TracerProvider? tracerProvider,
        Func<TInput, ILambdaContext, Task<TResult>> lambdaHandler,
        TInput input,
        ILambdaContext context,
        ActivityContext parentContext = default)
    {
        Guard.ThrowIfNull(lambdaHandler);

        return TraceInternalAsync(tracerProvider, lambdaHandler, input, context, parentContext);
    }

#pragma warning restore RS0026 // Do not add multiple public overloads with optional parameters

    internal static Activity? OnFunctionStart<TInput>(TInput input, ILambdaContext context, ActivityContext parentContext = default)
    {
        IEnumerable<ActivityLink>? links = null;
        if (parentContext == default)
        {
            var extracted = AWSLambdaUtils.ExtractParentContext(input);
            parentContext = extracted.ParentContext.ActivityContext;
            links = extracted.Links;

            if (extracted.ParentContext.Baggage.Count > 0)
            {
                Baggage.Current = extracted.ParentContext.Baggage;
            }

            if (parentContext == default && !DisableAwsXRayContextExtraction)
            {
                parentContext = AWSLambdaUtils.GetXRayParentContext();
            }
        }

        // With Lambda Managed Instances an execution environment can process several invocations at the
        // same time, so only one of them may claim the cold start (the flag is read first so that it is not
        // written on every invocation), and each gets builders of its own from AWSSemanticConventions.
        var coldStart = Volatile.Read(ref isColdStart) == 1 && Interlocked.Exchange(ref isColdStart, 0) == 1;
        var functionTags = new AWSLambdaUtils(AWSSemanticConventions).GetFunctionTags(input, context, coldStart);
        var httpTags = AWSLambdaHttpUtils.GetHttpTags(AWSSemanticConventions, input, DisableUrlQueryRedaction);

        // We assume that functionTags and httpTags have no intersection.
        var activityName = AWSLambdaUtils.GetFunctionName(context) ?? "AWS Lambda Invoke";
        var activity = AWSLambdaActivitySource.Value.StartActivity(activityName, ActivityKind.Server, parentContext, functionTags.Concat(httpTags)!, links);

        if (activity is { IsAllDataRequested: true } && EnrichWithInput is { } enrich)
        {
            try
            {
                enrich(activity, input, context);
            }
            catch
            {
                // A failure in the caller's action must not fail the invocation. It is not
                // reported, so the action should be defensive or handle its own errors.
            }
        }

        return activity;
    }

    // Use only for testing.
    internal static void ResetColdStart() => Volatile.Write(ref isColdStart, 1);

    internal static bool IsUrlQueryRedactionDisabledFromEnvironment() =>
        bool.TryParse(
            Environment.GetEnvironmentVariable(DisableUrlQueryRedactionEnvVarName),
            out var disableUrlQueryRedaction) &&
        disableUrlQueryRedaction;

    private static void OnFunctionStop(Activity? activity, TracerProvider? tracerProvider, object? previousBaggageHolder)
    {
        try
        {
            activity?.Stop();

            // force flush before function quit in case of Lambda freeze.
            tracerProvider?.ForceFlush();
        }
        finally
        {
            // Stop and flush may call user code that updates baggage.
            RuntimeContext.SetValue(BaggageSlotName, previousBaggageHolder);
        }
    }

    private static void OnException(Activity? activity, Exception exception)
    {
        if (activity != null)
        {
            if (activity.IsAllDataRequested)
            {
                if (RecordException)
                {
                    activity.AddException(exception);
                }

                activity.SetStatus(ActivityStatusCode.Error);
                activity.SetTag(ErrorTypeAttributeName, exception.GetType().FullName);
            }
        }
    }

    // Assigning Baggage.Current writes into the holder already present in the execution context. With
    // Lambda Managed Instances invocations run at the same time and a holder that exists in the context
    // they all start from is shared by them. Detach it and give the invocation a holder of its own that
    // starts with the same baggage. The caller puts the returned holder back when the invocation ends.
    private static object? IsolateBaggage()
    {
        // Reading Baggage.Current first ensures the baggage slot is registered.
        var baggage = Baggage.Current;
        var previousBaggageHolder = RuntimeContext.GetValue(BaggageSlotName);
        RuntimeContext.SetValue(BaggageSlotName, null);
        Baggage.Current = baggage;

        return previousBaggageHolder;
    }

    private static TResult TraceInternal<TInput, TResult>(
        TracerProvider? tracerProvider,
        Func<TInput, ILambdaContext, TResult> handler,
        TInput input,
        ILambdaContext context,
        ActivityContext parentContext = default)
    {
        Guard.ThrowIfNull(context);

        var previousBaggageHolder = IsolateBaggage();
        Activity? activity = null;
        try
        {
            activity = OnFunctionStart(input, context, parentContext);
            var result = handler(input, context);
            AWSLambdaHttpUtils.SetHttpTagsFromResult(AWSSemanticConventions, activity, result);
            return result;
        }
        catch (Exception ex)
        {
            OnException(activity, ex);

            throw;
        }
        finally
        {
            OnFunctionStop(activity, tracerProvider, previousBaggageHolder);
        }
    }

    private static async Task<TResult> TraceInternalAsync<TInput, TResult>(
        TracerProvider? tracerProvider,
        Func<TInput, ILambdaContext, Task<TResult>> handlerAsync,
        TInput input,
        ILambdaContext context,
        ActivityContext parentContext = default)
    {
        Guard.ThrowIfNull(context);

        var previousBaggageHolder = IsolateBaggage();
        Activity? activity = null;
        try
        {
            activity = OnFunctionStart(input, context, parentContext);
            var result = await handlerAsync(input, context).ConfigureAwait(false);
            AWSLambdaHttpUtils.SetHttpTagsFromResult(AWSSemanticConventions, activity, result);
            return result;
        }
        catch (Exception ex)
        {
            OnException(activity, ex);

            throw;
        }
        finally
        {
            OnFunctionStop(activity, tracerProvider, previousBaggageHolder);
        }
    }

    private static ActivitySource CreateActivitySource() =>
        ActivitySourceFactory.Create(typeof(AWSLambdaWrapper), AWSSemanticConventions.Version);
}

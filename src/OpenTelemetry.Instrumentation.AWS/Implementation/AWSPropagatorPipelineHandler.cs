// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Reflection;
using System.Text;
using Amazon.Runtime;
using Amazon.Runtime.Internal;
using Amazon.Runtime.Telemetry;
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Extensions.AWS.Trace;

namespace OpenTelemetry.Instrumentation.AWS.Implementation;

/// <summary>
/// Uses <see cref="AWSXRayPropagator"/> to inject the current Activity Context and
/// Baggage into the outgoing AWS SDK Request.
/// <para />
/// Must execute after the AWS SDK has marshalled (ie serialized)
/// the outgoing request object so that it can work with the <see cref="IRequest"/>'s
/// <see cref="IRequest.Headers"/>.
/// <para />
/// The AWS SDK may already have written an <c>X-Amzn-Trace-Id</c> header. In AWS Lambda it copies the
/// trace header of the current invocation, which can carry fields such as <c>Lineage</c> that Lambda
/// uses to detect recursive loops. Root, Parent and Sampled are taken from the current Activity, and
/// every other field of the existing header is kept unchanged and in order.
/// </summary>
internal sealed class AWSPropagatorPipelineHandler : PipelineHandler
{
    internal const string TraceHeaderName = "X-Amzn-Trace-Id";

    private const string LambdaFunctionNameEnvVar = "AWS_LAMBDA_FUNCTION_NAME";
    private const string LambdaTraceIdEnvVar = "_X_AMZN_TRACE_ID";

    private static readonly AWSXRayPropagator AwsPropagator = new();

    private static readonly Action<IDictionary<string, string>, string, string> Setter = static (carrier, name, value) =>
    {
        carrier[name] = value;
    };

    // Amazon.Lambda.Core is not a dependency of this package. When the function references a version
    // that has LambdaTraceProvider (the per-invocation trace header, needed when one execution
    // environment runs several invocations at once), it is read through reflection. Otherwise this is
    // null and only the _X_AMZN_TRACE_ID environment variable is used.
    private static readonly Lazy<PropertyInfo?> LambdaCurrentTraceIdProperty = new(FindLambdaCurrentTraceIdProperty);

    public override void InvokeSync(IExecutionContext executionContext)
    {
        ProcessBeginRequest(executionContext);

        base.InvokeSync(executionContext);
    }

    public override async Task<T> InvokeAsync<T>(IExecutionContext executionContext)
    {
        ProcessBeginRequest(executionContext);

        return await base.InvokeAsync<T>(executionContext).ConfigureAwait(false);
    }

    /// <summary>
    /// Injects the context of <paramref name="activity"/> into <paramref name="headers"/>, keeping every
    /// field of an existing <c>X-Amzn-Trace-Id</c> header other than Root, Parent and Sampled.
    /// </summary>
    /// <param name="activity">Activity whose context is injected. Headers are left unchanged when <see langword="null"/>.</param>
    /// <param name="baggage">Baggage to propagate.</param>
    /// <param name="headers">Headers of the outgoing request.</param>
    internal static void InjectTraceHeader(Activity? activity, Baggage baggage, IDictionary<string, string> headers)
    {
        if (activity == null)
        {
            return;
        }

        var carrier = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        AwsPropagator.Inject(new PropagationContext(activity.Context, baggage), carrier, Setter);

        foreach (var entry in carrier)
        {
            if (string.Equals(entry.Key, TraceHeaderName, StringComparison.OrdinalIgnoreCase))
            {
                var headerKey = FindTraceHeaderKey(headers) ?? TraceHeaderName;
                headers.TryGetValue(headerKey, out var existing);
                if (string.IsNullOrEmpty(existing))
                {
                    existing = GetLambdaTraceHeader();
                }

                headers[headerKey] = MergeTraceHeader(entry.Value, existing);
            }
            else
            {
                headers[entry.Key] = entry.Value;
            }
        }
    }

    /// <summary>
    /// Appends to <paramref name="propagatedHeader"/> every field of <paramref name="existingHeader"/> whose
    /// key is not Root, Parent or Sampled, unchanged and in their original order.
    /// </summary>
    /// <param name="propagatedHeader">Header value produced by <see cref="AWSXRayPropagator"/>.</param>
    /// <param name="existingHeader">Header value already present, if any.</param>
    /// <returns>The merged header value.</returns>
    internal static string MergeTraceHeader(string propagatedHeader, string? existingHeader)
    {
        if (existingHeader == null || existingHeader.Length == 0)
        {
            return propagatedHeader;
        }

        StringBuilder? merged = null;
        foreach (var field in existingHeader.Split(';'))
        {
            var trimmed = field.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

#if NET
            var separator = trimmed.IndexOf('=', StringComparison.Ordinal);
#else
            var separator = trimmed.IndexOf('=');
#endif
            var key = (separator < 0 ? trimmed : trimmed.Substring(0, separator)).Trim();
            if (string.Equals(key, "Root", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(key, "Parent", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(key, "Sampled", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            merged ??= new StringBuilder(propagatedHeader);
            merged.Append(';').Append(trimmed);
        }

        return merged?.ToString() ?? propagatedHeader;
    }

    private static string? FindTraceHeaderKey(IDictionary<string, string> headers)
    {
        // Keep the casing of a header that is already present.
        foreach (var key in headers.Keys)
        {
            if (string.Equals(key, TraceHeaderName, StringComparison.OrdinalIgnoreCase))
            {
                return key;
            }
        }

        return null;
    }

    private static string? GetLambdaTraceHeader()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(LambdaFunctionNameEnvVar)))
        {
            return null;
        }

        try
        {
            if (LambdaCurrentTraceIdProperty.Value?.GetValue(null) is string traceId && traceId.Length > 0)
            {
                return traceId;
            }
        }
        catch (Exception)
        {
            // Fall back to the environment variable.
        }

        return Environment.GetEnvironmentVariable(LambdaTraceIdEnvVar);
    }

    private static PropertyInfo? FindLambdaCurrentTraceIdProperty()
    {
        try
        {
            var type = Type.GetType("Amazon.Lambda.Core.LambdaTraceProvider, Amazon.Lambda.Core", throwOnError: false);
            var property = type?.GetProperty("CurrentTraceId", BindingFlags.Public | BindingFlags.Static);
            return property?.PropertyType == typeof(string) ? property : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void ProcessBeginRequest(IExecutionContext executionContext)
    {
        var currentActivity = Activity.Current;

        // Propagate the current activity if it was created by the AWS SDK
        if (currentActivity == null || !currentActivity.Source.Name.StartsWith(TelemetryConstants.TelemetryScopePrefix, StringComparison.Ordinal))
        {
            return;
        }

        InjectTraceHeader(currentActivity, Baggage.Current, executionContext.RequestContext.Request.Headers);
    }
}

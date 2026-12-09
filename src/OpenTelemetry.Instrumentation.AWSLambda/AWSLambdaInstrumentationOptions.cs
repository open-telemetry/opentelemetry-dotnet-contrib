// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using Amazon.Lambda.Core;
using OpenTelemetry.AWS;

namespace OpenTelemetry.Instrumentation.AWSLambda;

/// <summary>
/// AWS lambda instrumentation options.
/// </summary>
public class AWSLambdaInstrumentationOptions
{
    /// <summary>
    /// Gets or sets a value indicating whether AWS X-Ray context extraction should be disabled.
    /// </summary>
    public bool DisableAwsXRayContextExtraction { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether filtering of HTTP client activities for calls to the
    /// AWS Lambda Runtime API (configured by the <c>AWS_LAMBDA_RUNTIME_API</c> environment variable)
    /// should be disabled.
    /// </summary>
    /// <remarks>
    /// The default value is configured from the
    /// <c>OTEL_DOTNET_EXPERIMENTAL_AWS_LAMBDA_DISABLE_RUNTIME_API_FILTER</c> environment variable,
    /// or <see langword="false"/> if the environment variable is not set or cannot be parsed.
    /// </remarks>
    public bool DisableRuntimeApiFilter { get; set; } = AWSLambdaWrapper.IsRuntimeApiFilterDisabledFromEnvironment();

    /// <summary>
    /// Gets or sets a value indicating whether the parent Activity should be set when a potentially batched event is received where multiple parents are potentially available (e.g. SQS).
    /// If set to true, the parent is set using the last received record (e.g. last message). Otherwise the parent is not set. In both cases, links will be created for such events.
    /// </summary>
    /// <remarks>
    /// Currently, the only event type to which this applies is SQS.
    /// </remarks>
    public bool SetParentFromBatch { get; set; }

    /// <summary>
    /// Gets or sets an action to enrich the invocation Activity from the function input and
    /// the Lambda context. Use it to describe a trigger the instrumentation does not recognise,
    /// for example to set <c>faas.trigger</c> and the <c>faas.document.*</c> attributes for an
    /// Amazon S3 event.
    /// </summary>
    /// <remarks>
    /// The action runs after the activity is created, so values it sets are not seen by samplers,
    /// and it applies process-wide rather than per-provider.
    /// </remarks>
    public Action<Activity, object?, ILambdaContext>? EnrichWithInput { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether exceptions thrown by the Lambda handler are
    /// recorded as <c>exception</c> events on the invocation Activity. Default value is false.
    /// </summary>
    /// <remarks>
    /// Exception messages and stack traces can contain data from the function input,
    /// so they are not recorded by default.
    /// </remarks>
    public bool RecordException { get; set; }

    /// <inheritdoc cref="AWSLambda.SemanticConventionVersion"/>
    public SemanticConventionVersion SemanticConventionVersion { get; set; } = AWSSemanticConventions.DefaultSemanticConventionVersion;
}

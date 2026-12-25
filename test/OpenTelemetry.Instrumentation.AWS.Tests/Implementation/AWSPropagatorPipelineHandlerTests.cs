// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
#if !NETFRAMEWORK
using System.Net;
using Amazon;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Amazon.Runtime;
using Amazon.Runtime.Internal;
#endif
using OpenTelemetry.Instrumentation.AWS.Implementation;
#if !NETFRAMEWORK
using OpenTelemetry.Instrumentation.AWS.Tests.Tools;
using OpenTelemetry.Trace;
#endif

namespace OpenTelemetry.Instrumentation.AWS.Tests.Implementation;

/// <summary>
/// Verifies how <see cref="AWSPropagatorPipelineHandler"/> writes the <c>X-Amzn-Trace-Id</c> header.
/// </summary>
public sealed class AWSPropagatorPipelineHandlerTests : IDisposable
{
    private const string FunctionNameEnvVar = "AWS_LAMBDA_FUNCTION_NAME";
    private const string TraceIdEnvVar = "_X_AMZN_TRACE_ID";
    private const string PlatformHeader = "Root=1-11111111-111111111111111111111111;Parent=2222222222222222;Sampled=0";
    private const string Lineage = "Lineage=2:a87bd80c:1";

    private readonly string? originalFunctionName = Environment.GetEnvironmentVariable(FunctionNameEnvVar);
    private readonly string? originalTraceId = Environment.GetEnvironmentVariable(TraceIdEnvVar);
    private readonly Activity activity;

    public AWSPropagatorPipelineHandlerTests()
    {
        Environment.SetEnvironmentVariable(FunctionNameEnvVar, null);
        Environment.SetEnvironmentVariable(TraceIdEnvVar, null);

        this.activity = new Activity("aws-sdk-call")
        {
            ActivityTraceFlags = ActivityTraceFlags.Recorded,
        };
        this.activity.SetIdFormat(ActivityIdFormat.W3C);
        this.activity.Start();
    }

    public void Dispose()
    {
        this.activity.Stop();
        Environment.SetEnvironmentVariable(FunctionNameEnvVar, this.originalFunctionName);
        Environment.SetEnvironmentVariable(TraceIdEnvVar, this.originalTraceId);
#if !NETFRAMEWORK
        RuntimePipelineCustomizerRegistry.Instance.Deregister(AWSTracingPipelineCustomizer.UniqueName);
#endif
    }

    [Fact]
    public void InjectTraceHeader_KeepsLineageAndTakesContextFromActivity()
    {
        var headers = CreateHeaders($"{PlatformHeader};{Lineage}");

        this.Inject(headers);

        Assert.Equal($"{ExpectedHeader(this.activity)};{Lineage}", headers[AWSPropagatorPipelineHandler.TraceHeaderName]);
    }

    [Fact]
    public void InjectTraceHeader_KeepsEncodedLineageUnchanged()
    {
        var headers = CreateHeaders($"{PlatformHeader};Lineage=a87bd80c%7C1");

        this.Inject(headers);

        Assert.Equal($"{ExpectedHeader(this.activity)};Lineage=a87bd80c%7C1", headers[AWSPropagatorPipelineHandler.TraceHeaderName]);
    }

    [Fact]
    public void InjectTraceHeader_ReplacesHeaderWithoutOtherFields()
    {
        var headers = CreateHeaders(PlatformHeader);

        this.Inject(headers);

        Assert.Equal(ExpectedHeader(this.activity), headers[AWSPropagatorPipelineHandler.TraceHeaderName]);
    }

    [Fact]
    public void InjectTraceHeader_KeepsOtherFieldsInOrder()
    {
        var headers = CreateHeaders($"Self=1-33333333-333333333333333333333333;{PlatformHeader};{Lineage};Foo=bar");

        this.Inject(headers);

        Assert.Equal(
            $"{ExpectedHeader(this.activity)};Self=1-33333333-333333333333333333333333;{Lineage};Foo=bar",
            headers[AWSPropagatorPipelineHandler.TraceHeaderName]);
    }

    [Fact]
    public void InjectTraceHeader_KeepsCasingOfExistingHeaderName()
    {
        var headers = new Dictionary<string, string>(StringComparer.Ordinal) { ["x-amzn-trace-id"] = $"{PlatformHeader};{Lineage}" };

        this.Inject(headers);

        var header = Assert.Single(headers);
        Assert.Equal("x-amzn-trace-id", header.Key);
        Assert.Equal($"{ExpectedHeader(this.activity)};{Lineage}", header.Value);
    }

    [Fact]
    public void InjectTraceHeader_WithoutActivity_LeavesHeadersUnchanged()
    {
        var headers = CreateHeaders($"{PlatformHeader};{Lineage}");

        AWSPropagatorPipelineHandler.InjectTraceHeader(null, Baggage.Current, headers);

        Assert.Equal(2, headers.Count);
        Assert.Equal($"{PlatformHeader};{Lineage}", headers[AWSPropagatorPipelineHandler.TraceHeaderName]);
    }

    [Fact]
    public void InjectTraceHeader_InLambdaWithoutHeader_UsesTraceIdEnvironmentVariable()
    {
        Environment.SetEnvironmentVariable(FunctionNameEnvVar, "test-function");
        Environment.SetEnvironmentVariable(TraceIdEnvVar, $"{PlatformHeader};{Lineage}");
        var headers = CreateHeaders(null);

        this.Inject(headers);

        Assert.Equal($"{ExpectedHeader(this.activity)};{Lineage}", headers[AWSPropagatorPipelineHandler.TraceHeaderName]);
    }

    [Fact]
    public void InjectTraceHeader_OutsideLambda_IgnoresTraceIdEnvironmentVariable()
    {
        Environment.SetEnvironmentVariable(TraceIdEnvVar, $"{PlatformHeader};{Lineage}");
        var headers = CreateHeaders(null);

        this.Inject(headers);

        Assert.Equal(ExpectedHeader(this.activity), headers[AWSPropagatorPipelineHandler.TraceHeaderName]);
    }

    [Fact]
    public void InjectTraceHeader_IsIdempotent()
    {
        var headers = CreateHeaders($"{PlatformHeader};{Lineage}");

        this.Inject(headers);
        var first = headers[AWSPropagatorPipelineHandler.TraceHeaderName];
        this.Inject(headers);

        Assert.Equal($"{ExpectedHeader(this.activity)};{Lineage}", first);
        Assert.Equal(first, headers[AWSPropagatorPipelineHandler.TraceHeaderName]);
    }

    [Theory]
    [InlineData(null, "Root=1-a-b;Parent=c;Sampled=1")]
    [InlineData("", "Root=1-a-b;Parent=c;Sampled=1")]
    [InlineData("Root=1-x-y;Parent=z;Sampled=0", "Root=1-a-b;Parent=c;Sampled=1")]
    [InlineData(" root=1-x-y ; LINEAGE=2:a87bd80c:1 ;; Flag ", "Root=1-a-b;Parent=c;Sampled=1;LINEAGE=2:a87bd80c:1;Flag")]
    public void MergeTraceHeader_KeepsOnlyFieldsOtherThanTraceContext(string? existing, string expected)
    {
        var merged = AWSPropagatorPipelineHandler.MergeTraceHeader("Root=1-a-b;Parent=c;Sampled=1", existing);

        Assert.Equal(expected, merged);
    }

#if !NETFRAMEWORK
    [Fact]
    public async Task AWSClient_InLambda_SendsLineageFromInvocationTraceHeader()
    {
        this.activity.Stop();
        Environment.SetEnvironmentVariable(FunctionNameEnvVar, "test-function");
        Environment.SetEnvironmentVariable(TraceIdEnvVar, $"{PlatformHeader};{Lineage}");

        var exportedItems = new List<Activity>();
        IDictionary<string, string>? sentHeaders = null;

        using (Sdk.CreateTracerProviderBuilder()
                   .SetSampler(new AlwaysOnSampler())
                   .AddAWSInstrumentation()
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            var ddb = new AmazonDynamoDBClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
            CustomResponses.SetResponse(ddb, request =>
            {
                sentHeaders = request.RequestHeaders;
                return MockWebResponse.Create(HttpStatusCode.OK, null, "{}");
            });

            await ddb.ScanAsync(new ScanRequest { TableName = "SampleProduct" }, TestContext.Current.CancellationToken);
        }

        var awsActivity = Assert.Single(exportedItems, a => a.DisplayName == "DynamoDB.Scan");
        Assert.NotNull(sentHeaders);
        Assert.True(sentHeaders.TryGetValue(AWSPropagatorPipelineHandler.TraceHeaderName, out var sent), "The request has no X-Amzn-Trace-Id header.");
        Assert.Equal($"{ExpectedHeader(awsActivity)};{Lineage}", sent);
    }
#endif

    private static string ExpectedHeader(Activity activity)
    {
        var traceId = activity.TraceId.ToHexString();
        var sampled = activity.Recorded ? "1" : "0";
        return $"Root=1-{traceId.Substring(0, 8)}-{traceId.Substring(8)};Parent={activity.SpanId.ToHexString()};Sampled={sampled}";
    }

    // The AWS SDK keeps request headers in a case-insensitive dictionary.
    private static Dictionary<string, string> CreateHeaders(string? traceHeader)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Content-Type"] = "application/x-amz-json-1.0" };
        if (traceHeader != null)
        {
            headers[AWSPropagatorPipelineHandler.TraceHeaderName] = traceHeader;
        }

        return headers;
    }

    private void Inject(IDictionary<string, string> headers) =>
        AWSPropagatorPipelineHandler.InjectTraceHeader(this.activity, Baggage.Current, headers);
}

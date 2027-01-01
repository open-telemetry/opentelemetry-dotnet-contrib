// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using Amazon;
using Amazon.Bedrock;
using Amazon.Bedrock.Model;
using Amazon.BedrockAgent;
using Amazon.BedrockAgent.Model;
using Amazon.BedrockAgentRuntime;
using Amazon.BedrockAgentRuntime.Model;
using Amazon.BedrockRuntime;
using Amazon.BedrockRuntime.Model;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Amazon.Runtime;
using Amazon.Runtime.Internal;
using Amazon.Runtime.Telemetry;
using Amazon.SimpleNotificationService;
using Amazon.SQS;
using Amazon.SQS.Model;
using Amazon.StepFunctions;
using Amazon.StepFunctions.Model;
using OpenTelemetry.Instrumentation.AWS.Tests.Tools;
using OpenTelemetry.Trace;
using AWSTracingPipelineHandler = OpenTelemetry.Instrumentation.AWS.Implementation.AWSTracingPipelineHandler;

namespace OpenTelemetry.Instrumentation.AWS.Tests;

public class TestAWSClientInstrumentation : IDisposable
{
    private static readonly string[] ExpectedDynamoTableNames = ["SampleProduct"];

    [Fact]
#if NETFRAMEWORK
    public void TestDDBScanSuccessful()
#else
    public async Task TestDDBScanSuccessful()
#endif
    {
        var exportedItems = new List<Activity>();

        var parent = new Activity("parent").Start();
        var requestId = "fakerequ-esti-dfak-ereq-uestidfakere";
        var extendedRequestId = "wzHcyEWfmOGDIE5QOhTAqFDoDWP3y8IUvpNINCwL9N4TEHbUw0/gZJ+VZTmCNCWR7fezEN3eCiQ=";

        using (Sdk.CreateTracerProviderBuilder()
                   .SetSampler(new AlwaysOnSampler())
                   .AddXRayTraceId()
                   .AddAWSInstrumentation(o =>
                   {
                       o.SemanticConventionVersion = SemanticConventionVersion.Latest;
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            var ddb = new AmazonDynamoDBClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
            CustomResponses.SetResponse(ddb, "{}", requestId, extendedRequestId, true);
            var scan_request = new ScanRequest
            {
                TableName = "SampleProduct",
                AttributesToGet = ["Id", "Name"],
            };
#if NETFRAMEWORK
            ddb.Scan(scan_request);
#else
            await ddb.ScanAsync(scan_request, TestContext.Current.CancellationToken);
#endif
        }

        Assert.NotEmpty(exportedItems);

        var awssdk_activity = exportedItems.FirstOrDefault(e => e.DisplayName == "DynamoDB.Scan");
        Assert.NotNull(awssdk_activity);

        this.ValidateAWSActivity(awssdk_activity, parent);
        this.ValidateDynamoActivityTags(awssdk_activity);

        Assert.Equal(ActivityStatusCode.Unset, awssdk_activity.Status);
        Assert.Equal(requestId, Utils.GetTagValue(awssdk_activity, "aws.request_id"));
    }

    [Fact]
#if NETFRAMEWORK
    public void TestDDBSubtypeScanSuccessful()
#else
    public async Task TestDDBSubtypeScanSuccessful()
#endif
    {
        var exportedItems = new List<Activity>();

        var parent = new Activity("parent").Start();
        var requestId = "fakerequ-esti-dfak-ereq-uestidfakere";
        var extendedRequestId = "wzHcyEWfmOGDIE5QOhTAqFDoDWP3y8IUvpNINCwL9N4TEHbUw0/gZJ+VZTmCNCWR7fezEN3eCiQ=";

        using (Sdk.CreateTracerProviderBuilder()
                   .SetSampler(new AlwaysOnSampler())
                   .AddXRayTraceId()
                   .AddAWSInstrumentation(o =>
                   {
                       o.SemanticConventionVersion = SemanticConventionVersion.Latest;
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            var ddb = new TestAmazonDynamoDBClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
            CustomResponses.SetResponse(ddb, "{}", requestId, extendedRequestId, true);
            var scan_request = new ScanRequest
            {
                TableName = "SampleProduct",
                AttributesToGet = ["Id", "Name"],
            };
#if NETFRAMEWORK
            ddb.Scan(scan_request);
#else
            await ddb.ScanAsync(scan_request, TestContext.Current.CancellationToken);
#endif
        }

        Assert.NotEmpty(exportedItems);

        var awssdk_activity = exportedItems.FirstOrDefault(e => e.DisplayName == "DynamoDB.Scan");
        Assert.NotNull(awssdk_activity);

        this.ValidateAWSActivity(awssdk_activity, parent);
        this.ValidateDynamoActivityTags(awssdk_activity);

        Assert.Equal(ActivityStatusCode.Unset, awssdk_activity.Status);
        Assert.Equal(requestId, Utils.GetTagValue(awssdk_activity, "aws.request_id"));
        Assert.Equal(extendedRequestId, Utils.GetTagValue(awssdk_activity, "aws.extended_request_id"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
#if NETFRAMEWORK
    public void TestDDBScanUnsuccessful(bool recordException)
#else
    public async Task TestDDBScanUnsuccessful(bool recordException)
#endif
    {
        var exportedItems = new List<Activity>();

        var parent = new Activity("parent").Start();
        var requestId = "fakerequ-esti-dfak-ereq-uestidfakere";

        using (Sdk.CreateTracerProviderBuilder()
                   .SetSampler(new AlwaysOnSampler())
                   .AddXRayTraceId()
                   .AddAWSInstrumentation(o =>
                   {
                       o.SemanticConventionVersion = SemanticConventionVersion.Latest;
                       o.RecordException = recordException;
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            var ddb = new AmazonDynamoDBClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
            var amazonServiceException = new AmazonServiceException
            {
                StatusCode = System.Net.HttpStatusCode.NotFound,
                RequestId = requestId,
            };
            CustomResponses.SetResponse(ddb, (request) => { throw amazonServiceException; });
            var scan_request = new ScanRequest
            {
                TableName = "SampleProduct",
                AttributesToGet = ["Id", "Name"],
                Limit = 1,
            };

            try
            {
#if NETFRAMEWORK
                ddb.Scan(scan_request);
#else
                await ddb.ScanAsync(scan_request, TestContext.Current.CancellationToken);
#endif
            }
            catch (AmazonServiceException ex)
            {
                Assert.Equal(System.Net.HttpStatusCode.NotFound, ex.StatusCode);
            }
        }

        Assert.NotEmpty(exportedItems);

        var awssdk_activity = exportedItems.FirstOrDefault(e => e.DisplayName == "DynamoDB.Scan");
        Assert.NotNull(awssdk_activity);

        this.ValidateAWSActivity(awssdk_activity, parent);
        this.ValidateDynamoActivityTags(awssdk_activity);

        Assert.Equal(requestId, Utils.GetTagValue(awssdk_activity, "aws.request_id"));
        Assert.Equal(1L, Utils.GetTagValue(awssdk_activity, "aws.dynamodb.limit"));
        Assert.Equal(ActivityStatusCode.Error, awssdk_activity.Status);
        Assert.Null(awssdk_activity.StatusDescription);
        Assert.Equal(typeof(AmazonServiceException).FullName, Utils.GetTagValue(awssdk_activity, "error.type"));

        if (recordException)
        {
            Assert.Equal("exception", awssdk_activity.Events.First().Name);
            Assert.Equal("Exception of type 'Amazon.Runtime.AmazonServiceException' was thrown.", Utils.GetTagValue(awssdk_activity, "exception.message"));
            Assert.NotNull(Utils.GetTagValue(awssdk_activity, "exception.stacktrace"));
        }
        else
        {
            Assert.DoesNotContain(awssdk_activity.Events, e => e.Name == "exception");
            Assert.Null(Utils.GetTagValue(awssdk_activity, "exception.message"));
            Assert.Null(Utils.GetTagValue(awssdk_activity, "exception.stacktrace"));
        }
    }

    [Fact]
#if NETFRAMEWORK
    public void TestSQSSendMessageSuccessfulSampled()
#else
    public async Task TestSQSSendMessageSuccessfulSampled()
#endif
    {
        var exportedItems = new List<Activity>();

        var parent = new Activity("parent").Start();
        var requestId = "fakerequ-esti-dfak-ereq-uestidfakere";
        var extendedRequestId = "wzHcyEWfmOGDIE5QOhTAqFDoDWP3y8IUvpNINCwL9N4TEHbUw0/gZJ+VZTmCNCWR7fezEN3eCiQ=";

        SendMessageRequest send_msg_req;

        using (Sdk.CreateTracerProviderBuilder()
                   .AddXRayTraceId()
                   .SetSampler(new AlwaysOnSampler())
                   .AddAWSInstrumentation(o =>
                   {
                       o.SemanticConventionVersion = SemanticConventionVersion.Latest;
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            var sqs = new AmazonSQSClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
            var dummyResponse =
                """
                {
                  "MessageId": "567910cd-659e-55d4-bc19-f29d9g3b2378"
                }
                """;
            CustomResponses.SetResponse(sqs, dummyResponse, requestId, extendedRequestId, true);
            send_msg_req = new SendMessageRequest
            {
                QueueUrl = "https://sqs.us-east-1.amazonaws.com/123456789/MyTestQueue",
                MessageBody = "Hello from OT",
                MessageAttributes = [],
            };
            send_msg_req.MessageAttributes.Add("Custom", new MessageAttributeValue { StringValue = "Value", DataType = "String" });
#if NETFRAMEWORK
            sqs.SendMessage(send_msg_req);
#else
            await sqs.SendMessageAsync(send_msg_req, TestContext.Current.CancellationToken);
#endif
        }

        Assert.NotEmpty(exportedItems);
        var awssdk_activity = exportedItems.FirstOrDefault(e => e.DisplayName == "SQS.SendMessage");
        Assert.NotNull(awssdk_activity);

        this.ValidateAWSActivity(awssdk_activity, parent, ActivityKind.Producer);
        this.ValidateSqsActivityTags(awssdk_activity);

        Assert.Equal(ActivityStatusCode.Unset, awssdk_activity.Status);
        Assert.Equal(requestId, Utils.GetTagValue(awssdk_activity, "aws.request_id"));
        Assert.Equal(extendedRequestId, Utils.GetTagValue(awssdk_activity, "aws.extended_request_id"));

        Assert.Equal(2, send_msg_req.MessageAttributes.Count);
        Assert.Contains(
            send_msg_req.MessageAttributes,
            kv => kv.Key == "traceparent" && kv.Value.StringValue == $"00-{awssdk_activity.TraceId}-{awssdk_activity.SpanId}-01");
        Assert.Contains(
            send_msg_req.MessageAttributes,
            kv => kv.Key == "Custom" && kv.Value.StringValue == "Value");
    }

    [Fact]
#if NETFRAMEWORK
    public void TestSQSSendMessageSuccessfulNotSampled()
#else
    public async Task TestSQSSendMessageSuccessfulNotSampled()
#endif
    {
        var exportedItems = new List<Activity>();

        var parent = new Activity("parent").Start();
        var requestId = "fakerequ-esti-dfak-ereq-uestidfakere";
        var extendedRequestId = "wzHcyEWfmOGDIE5QOhTAqFDoDWP3y8IUvpNINCwL9N4TEHbUw0/gZJ+VZTmCNCWR7fezEN3eCiQ=";

        SendMessageRequest send_msg_req;

        using (Sdk.CreateTracerProviderBuilder()
                   .AddXRayTraceId()
                   .SetSampler(new AlwaysOffSampler())
                   .AddAWSInstrumentation(o =>
                   {
                       o.SemanticConventionVersion = SemanticConventionVersion.Latest;
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            var sqs = new AmazonSQSClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
            var dummyResponse =
                """
                {
                  "MessageId": "567910cd-659e-55d4-bc19-f29d9g3b2378"
                }
                """;
            CustomResponses.SetResponse(sqs, dummyResponse, requestId, extendedRequestId, true);
            send_msg_req = new SendMessageRequest
            {
                QueueUrl = "https://sqs.us-east-1.amazonaws.com/123456789/MyTestQueue",
                MessageBody = "Hello from OT",
                MessageAttributes = [],
            };
            send_msg_req.MessageAttributes.Add("Custom", new MessageAttributeValue { StringValue = "Value", DataType = "String" });
#if NETFRAMEWORK
            sqs.SendMessage(send_msg_req);
#else
            await sqs.SendMessageAsync(send_msg_req, TestContext.Current.CancellationToken);
#endif
        }

        Assert.Empty(exportedItems);

        Assert.Equal(2, send_msg_req.MessageAttributes.Count);
        Assert.Contains(
            send_msg_req.MessageAttributes,
            kv => kv.Key == "traceparent" && kv.Value.StringValue == $"00-{parent.TraceId}-{parent.SpanId}-00");
        Assert.Contains(
            send_msg_req.MessageAttributes,
            kv => kv.Key == "Custom" && kv.Value.StringValue == "Value");
    }

    [Fact]
#if NETFRAMEWORK
    public void TestSNSPublishSuccessful()
#else
    public async Task TestSNSPublishSuccessful()
#endif
    {
        var exportedItems = new List<Activity>();

        var parent = new Activity("parent").Start();
        var requestId = "fakerequ-esti-dfak-ereq-uestidfakere";
        var extendedRequestId = "wzHcyEWfmOGDIE5QOhTAqFDoDWP3y8IUvpNINCwL9N4TEHbUw0/gZJ+VZTmCNCWR7fezEN3eCiQ=";

        using (Sdk.CreateTracerProviderBuilder()
                  .AddXRayTraceId()
                  .SetSampler(new AlwaysOnSampler())
                  .AddAWSInstrumentation(o => o.SemanticConventionVersion = SemanticConventionVersion.Latest)
                  .AddInMemoryExporter(exportedItems)
                  .Build())
        {
            var sns = new AmazonSimpleNotificationServiceClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
            var dummyResponse = """
                <PublishResponse xmlns="https://sns.amazonaws.com/doc/2010-03-31/">
                  <PublishResult>
                    <MessageId>567910cd-659e-55d4-bc19-f29d9g3b2378</MessageId>
                  </PublishResult>
                  <ResponseMetadata>
                    <RequestId>fakerequ-esti-dfak-ereq-uestidfakere</RequestId>
                  </ResponseMetadata>
                </PublishResponse>
                """;
            CustomResponses.SetResponse(sns, dummyResponse, requestId, extendedRequestId, true);
            var publishRequest = new Amazon.SimpleNotificationService.Model.PublishRequest
            {
                TopicArn = "arn:aws:sns:us-east-1:123456789:MyTestTopic",
                Message = "Hello from OT",
            };
#if NETFRAMEWORK
            sns.Publish(publishRequest);
#else
            await sns.PublishAsync(publishRequest, TestContext.Current.CancellationToken);
#endif
        }

        Assert.NotEmpty(exportedItems);

        var activity = exportedItems.FirstOrDefault(e => e.DisplayName == "SNS.Publish");
        Assert.NotNull(activity);

        this.ValidateAWSActivity(activity, parent, ActivityKind.Producer);
        this.ValidateSnsActivityTags(activity);

        Assert.Equal(ActivityStatusCode.Unset, activity.Status);
        Assert.Equal(requestId, Utils.GetTagValue(activity, "aws.request_id"));
    }

    [Fact]
#if NETFRAMEWORK
    public void TestBedrockGetGuardrailSuccessful()
#else
    public async Task TestBedrockGetGuardrailSuccessful()
#endif
    {
        var exportedItems = new List<Activity>();

        var parent = new Activity("parent").Start();
        var requestId = "fakerequ-esti-dfak-ereq-uestidfakere";
        var extendedRequestId = "wzHcyEWfmOGDIE5QOhTAqFDoDWP3y8IUvpNINCwL9N4TEHbUw0/gZJ+VZTmCNCWR7fezEN3eCiQ=";

        using (Sdk.CreateTracerProviderBuilder()
                   .AddXRayTraceId()
                   .SetSampler(new AlwaysOnSampler())
                   .AddAWSInstrumentation(o =>
                   {
                       o.SemanticConventionVersion = SemanticConventionVersion.Latest;
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            var bedrock = new AmazonBedrockClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
            var dummyResponse = "{\"guardrailId\":\"123456789\"}";
            CustomResponses.SetResponse(bedrock, dummyResponse, requestId, extendedRequestId, true);
            var getGuardrailRequest = new GetGuardrailRequest { GuardrailIdentifier = "123456789" };
#if NETFRAMEWORK
            bedrock.GetGuardrail(getGuardrailRequest);
#else
            await bedrock.GetGuardrailAsync(getGuardrailRequest, TestContext.Current.CancellationToken);
#endif
        }

        Assert.NotEmpty(exportedItems);
        var awssdk_activity = exportedItems.FirstOrDefault(e => e.DisplayName == "Bedrock.GetGuardrail");
        Assert.NotNull(awssdk_activity);

        this.ValidateAWSActivity(awssdk_activity, parent);
        this.ValidateBedrockActivityTags(awssdk_activity);

        Assert.Equal(ActivityStatusCode.Unset, awssdk_activity.Status);
        Assert.Equal(requestId, Utils.GetTagValue(awssdk_activity, "aws.request_id"));
        Assert.Equal(extendedRequestId, Utils.GetTagValue(awssdk_activity, "aws.extended_request_id"));
    }

    [Fact]
#if NETFRAMEWORK
    public void TestBedrockRuntimeInvokeModelSuccessful()
#else
    public async Task TestBedrockRuntimeInvokeModelSuccessful()
#endif
    {
        var exportedItems = new List<Activity>();

        var parent = new Activity("parent").Start();
        var requestId = "fakerequ-esti-dfak-ereq-uestidfakere";
        var extendedRequestId = "wzHcyEWfmOGDIE5QOhTAqFDoDWP3y8IUvpNINCwL9N4TEHbUw0/gZJ+VZTmCNCWR7fezEN3eCiQ=";

        using (Sdk.CreateTracerProviderBuilder()
                   .AddXRayTraceId()
                   .SetSampler(new AlwaysOnSampler())
                   .AddAWSInstrumentation(o =>
                   {
                       o.SemanticConventionVersion = SemanticConventionVersion.Latest;
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            var bedrockruntime = new AmazonBedrockRuntimeClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
            var dummyResponse = "{}";
            CustomResponses.SetResponse(bedrockruntime, dummyResponse, requestId, extendedRequestId, true);
            var invokeModelRequest = new InvokeModelRequest { ModelId = "amazon.titan-text-express-v1" };
#if NETFRAMEWORK
            var response = bedrockruntime.InvokeModel(invokeModelRequest);
#else
            var response = await bedrockruntime.InvokeModelAsync(invokeModelRequest, TestContext.Current.CancellationToken);
#endif
        }

        Assert.NotEmpty(exportedItems);
        var awssdk_activity = exportedItems.FirstOrDefault(e => e.DisplayName == "Bedrock Runtime.InvokeModel");
        Assert.NotNull(awssdk_activity);

        this.ValidateAWSActivity(awssdk_activity, parent);
        this.ValidateBedrockRuntimeActivityTags(awssdk_activity);

        Assert.Equal(ActivityStatusCode.Unset, awssdk_activity.Status);
        Assert.Equal(requestId, Utils.GetTagValue(awssdk_activity, "aws.request_id"));
        Assert.Equal(extendedRequestId, Utils.GetTagValue(awssdk_activity, "aws.extended_request_id"));
    }

    [Fact]
#if NETFRAMEWORK
    public void TestBedrockAgentGetAgentSuccessful()
#else
    public async Task TestBedrockAgentGetAgentSuccessful()
#endif
    {
        var exportedItems = new List<Activity>();

        var parent = new Activity("parent").Start();
        var requestId = "fakerequ-esti-dfak-ereq-uestidfakere";
        var extendedRequestId = "wzHcyEWfmOGDIE5QOhTAqFDoDWP3y8IUvpNINCwL9N4TEHbUw0/gZJ+VZTmCNCWR7fezEN3eCiQ=";

        using (Sdk.CreateTracerProviderBuilder()
                   .AddXRayTraceId()
                   .SetSampler(new AlwaysOnSampler())
                   .AddAWSInstrumentation(o =>
                   {
                       o.SemanticConventionVersion = SemanticConventionVersion.Latest;
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            var bedrockagent = new AmazonBedrockAgentClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
            var dummyResponse = "{}";
            CustomResponses.SetResponse(bedrockagent, dummyResponse, requestId, extendedRequestId, true);
            var getAgentRequest = new GetAgentRequest { AgentId = "1234567890" };
#if NETFRAMEWORK
            var response = bedrockagent.GetAgent(getAgentRequest);
#else
            var response = await bedrockagent.GetAgentAsync(getAgentRequest, TestContext.Current.CancellationToken);
#endif
        }

        Assert.NotEmpty(exportedItems);
        var awssdk_activity = exportedItems.FirstOrDefault(e => e.DisplayName == "Bedrock Agent.GetAgent");
        Assert.NotNull(awssdk_activity);

        this.ValidateAWSActivity(awssdk_activity, parent);
        this.ValidateBedrockAgentAgentOpsActivityTags(awssdk_activity);

        Assert.Equal(ActivityStatusCode.Unset, awssdk_activity.Status);
        Assert.Equal(requestId, Utils.GetTagValue(awssdk_activity, "aws.request_id"));
        Assert.Equal(extendedRequestId, Utils.GetTagValue(awssdk_activity, "aws.extended_request_id"));
    }

    [Fact]
#if NETFRAMEWORK
    public void TestBedrockAgentGetKnowledgeBaseSuccessful()
#else
    public async Task TestBedrockAgentGetKnowledgeBaseSuccessful()
#endif
    {
        var exportedItems = new List<Activity>();

        var parent = new Activity("parent").Start();
        var requestId = "fakerequ-esti-dfak-ereq-uestidfakere";
        var extendedRequestId = "wzHcyEWfmOGDIE5QOhTAqFDoDWP3y8IUvpNINCwL9N4TEHbUw0/gZJ+VZTmCNCWR7fezEN3eCiQ=";

        using (Sdk.CreateTracerProviderBuilder()
                   .AddXRayTraceId()
                   .SetSampler(new AlwaysOnSampler())
                   .AddAWSInstrumentation(o =>
                   {
                       o.SemanticConventionVersion = SemanticConventionVersion.Latest;
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            var bedrockagent = new AmazonBedrockAgentClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
            var dummyResponse = "{}";
            CustomResponses.SetResponse(bedrockagent, dummyResponse, requestId, extendedRequestId, true);
            var getKnowledgeBaseRequest = new GetKnowledgeBaseRequest { KnowledgeBaseId = "1234567890" };
#if NETFRAMEWORK
            var response = bedrockagent.GetKnowledgeBase(getKnowledgeBaseRequest);
#else
            var response = await bedrockagent.GetKnowledgeBaseAsync(getKnowledgeBaseRequest, TestContext.Current.CancellationToken);
#endif
        }

        Assert.NotEmpty(exportedItems);
        var awssdk_activity = exportedItems.FirstOrDefault(e => e.DisplayName == "Bedrock Agent.GetKnowledgeBase");
        Assert.NotNull(awssdk_activity);

        this.ValidateAWSActivity(awssdk_activity, parent);
        this.ValidateBedrockAgentKnowledgeBaseOpsActivityTags(awssdk_activity);

        Assert.Equal(ActivityStatusCode.Unset, awssdk_activity.Status);
        Assert.Equal(requestId, Utils.GetTagValue(awssdk_activity, "aws.request_id"));
        Assert.Equal(extendedRequestId, Utils.GetTagValue(awssdk_activity, "aws.extended_request_id"));
    }

    [Fact]
#if NETFRAMEWORK
    public void TestBedrockAgentGetDataSourceSuccessful()
#else
    public async Task TestBedrockAgentGetDataSourceSuccessful()
#endif
    {
        var exportedItems = new List<Activity>();

        var parent = new Activity("parent").Start();
        var requestId = "fakerequ-esti-dfak-ereq-uestidfakere";
        var extendedRequestId = "wzHcyEWfmOGDIE5QOhTAqFDoDWP3y8IUvpNINCwL9N4TEHbUw0/gZJ+VZTmCNCWR7fezEN3eCiQ=";

        using (Sdk.CreateTracerProviderBuilder()
                   .AddXRayTraceId()
                   .SetSampler(new AlwaysOnSampler())
                   .AddAWSInstrumentation(o =>
                   {
                       o.SemanticConventionVersion = SemanticConventionVersion.Latest;
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            var bedrockagent = new AmazonBedrockAgentClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
            var dummyResponse = "{}";
            CustomResponses.SetResponse(bedrockagent, dummyResponse, requestId, extendedRequestId, true);
            var getDataSourceRequest = new GetDataSourceRequest { DataSourceId = "1234567890", KnowledgeBaseId = "1234567890", };
#if NETFRAMEWORK
            var response = bedrockagent.GetDataSource(getDataSourceRequest);
#else
            var response = await bedrockagent.GetDataSourceAsync(getDataSourceRequest, TestContext.Current.CancellationToken);
#endif
        }

        Assert.NotEmpty(exportedItems);
        var awssdk_activity = exportedItems.FirstOrDefault(e => e.DisplayName == "Bedrock Agent.GetDataSource");
        Assert.NotNull(awssdk_activity);

        this.ValidateAWSActivity(awssdk_activity, parent);
        this.ValidateBedrockAgentDataSourceOpsActivityTags(awssdk_activity);

        Assert.Equal(ActivityStatusCode.Unset, awssdk_activity.Status);
        Assert.Equal(requestId, Utils.GetTagValue(awssdk_activity, "aws.request_id"));
        Assert.Equal(extendedRequestId, Utils.GetTagValue(awssdk_activity, "aws.extended_request_id"));
    }

    [Fact]
#if NETFRAMEWORK
    public void TestBedrockAgentRuntimeInvokeAgentSuccessful()
#else
    public async Task TestBedrockAgentRuntimeInvokeAgentSuccessful()
#endif
    {
        var exportedItems = new List<Activity>();

        var parent = new Activity("parent").Start();
        var requestId = "fakerequ-esti-dfak-ereq-uestidfakere";
        var extendedRequestId = "wzHcyEWfmOGDIE5QOhTAqFDoDWP3y8IUvpNINCwL9N4TEHbUw0/gZJ+VZTmCNCWR7fezEN3eCiQ=";

        using (Sdk.CreateTracerProviderBuilder()
                   .AddXRayTraceId()
                   .SetSampler(new AlwaysOnSampler())
                   .AddAWSInstrumentation(o =>
                   {
                       o.SemanticConventionVersion = SemanticConventionVersion.Latest;
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            var bedrockAgentRuntimeClient = new AmazonBedrockAgentRuntimeClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
            var dummyResponse = "{}";
            CustomResponses.SetResponse(bedrockAgentRuntimeClient, dummyResponse, requestId, extendedRequestId, true);
            var invokeAgentRequest = new InvokeAgentRequest
            {
                AgentId = "123456789",
                AgentAliasId = "testalias",
                SessionId = "test-session-id",
                InputText = "sample input text",
            };
#if NETFRAMEWORK
            var response = bedrockAgentRuntimeClient.InvokeAgent(invokeAgentRequest);
#else
            var response = await bedrockAgentRuntimeClient.InvokeAgentAsync(invokeAgentRequest, TestContext.Current.CancellationToken);
#endif
        }

        Assert.NotEmpty(exportedItems);
        var awssdk_activity = exportedItems.FirstOrDefault(e => e.DisplayName == "Bedrock Agent Runtime.InvokeAgent");
        Assert.NotNull(awssdk_activity);

        this.ValidateAWSActivity(awssdk_activity, parent);
        this.ValidateBedrockAgentRuntimeAgentOpsActivityTags(awssdk_activity);

        Assert.Equal(ActivityStatusCode.Unset, awssdk_activity.Status);
        Assert.Equal(requestId, Utils.GetTagValue(awssdk_activity, "aws.request_id"));
        Assert.Equal(extendedRequestId, Utils.GetTagValue(awssdk_activity, "aws.extended_request_id"));
    }

    [Fact]
#if NETFRAMEWORK
    public void TestBedrockAgentRuntimeRetrieveSuccessful()
#else
    public async Task TestBedrockAgentRuntimeRetrieveSuccessful()
#endif
    {
        var exportedItems = new List<Activity>();

        var parent = new Activity("parent").Start();
        var requestId = "fakerequ-esti-dfak-ereq-uestidfakere";
        var extendedRequestId = "wzHcyEWfmOGDIE5QOhTAqFDoDWP3y8IUvpNINCwL9N4TEHbUw0/gZJ+VZTmCNCWR7fezEN3eCiQ=";

        using (Sdk.CreateTracerProviderBuilder()
                   .AddXRayTraceId()
                   .SetSampler(new AlwaysOnSampler())
                   .AddAWSInstrumentation(o =>
                   {
                       o.SemanticConventionVersion = SemanticConventionVersion.Latest;
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            var bedrockagentruntime = new AmazonBedrockAgentRuntimeClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
            var dummyResponse = "{}";
            CustomResponses.SetResponse(bedrockagentruntime, dummyResponse, requestId, extendedRequestId, true);
            var retrieveRequest = new RetrieveRequest { KnowledgeBaseId = "1234567890" };
#if NETFRAMEWORK
            var response = bedrockagentruntime.Retrieve(retrieveRequest);
#else
            var response = await bedrockagentruntime.RetrieveAsync(retrieveRequest, TestContext.Current.CancellationToken);
#endif
        }

        Assert.NotEmpty(exportedItems);
        var awssdk_activity = exportedItems.FirstOrDefault(e => e.DisplayName == "Bedrock Agent Runtime.Retrieve");
        Assert.NotNull(awssdk_activity);

        this.ValidateAWSActivity(awssdk_activity, parent);
        this.ValidateBedrockAgentRuntimeKnowledgeBaseOpsActivityTags(awssdk_activity);

        Assert.Equal(ActivityStatusCode.Unset, awssdk_activity.Status);
        Assert.Equal(requestId, Utils.GetTagValue(awssdk_activity, "aws.request_id"));
        Assert.Equal(extendedRequestId, Utils.GetTagValue(awssdk_activity, "aws.extended_request_id"));
    }

    [Fact]
#if NETFRAMEWORK
    public void TestS3PutObjectSuccessful()
#else
    public async Task TestS3PutObjectSuccessful()
#endif
    {
        var exportedItems = new List<Activity>();

        var parent = new Activity("parent").Start();
        var requestId = "fakerequ-esti-dfak-ereq-uestidfakere";
        var extendedRequestId = "wzHcyEWfmOGDIE5QOhTAqFDoDWP3y8IUvpNINCwL9N4TEHbUw0/gZJ+VZTmCNCWR7fezEN3eCiQ=";

        using (Sdk.CreateTracerProviderBuilder()
                   .SetSampler(new AlwaysOnSampler())
                   .AddXRayTraceId()
                   .AddAWSInstrumentation(o =>
                   {
                       o.SemanticConventionVersion = SemanticConventionVersion.Latest;
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            var s3 = new Amazon.S3.AmazonS3Client(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
            CustomResponses.SetResponse(s3, "{}", requestId, extendedRequestId, true);
            var putRequest = new Amazon.S3.Model.PutObjectRequest
            {
                BucketName = "my-test-bucket",
                Key = "test-key",
                ContentBody = "test content",
            };
#if NETFRAMEWORK
            s3.PutObject(putRequest);
#else
            await s3.PutObjectAsync(putRequest, TestContext.Current.CancellationToken);
#endif
        }

        Assert.NotEmpty(exportedItems);

        var awssdk_activity = exportedItems.FirstOrDefault(e => e.DisplayName == "S3.PutObject");
        Assert.NotNull(awssdk_activity);

        this.ValidateAWSActivity(awssdk_activity, parent);
        this.ValidateS3ActivityTags(awssdk_activity);

        Assert.Equal(ActivityStatusCode.Unset, awssdk_activity.Status);
        Assert.Equal(requestId, Utils.GetTagValue(awssdk_activity, "aws.request_id"));
        Assert.Equal(extendedRequestId, Utils.GetTagValue(awssdk_activity, "aws.extended_request_id"));
    }

    [Theory]
    [InlineData(SemanticConventionVersion.V1_28_0, null, null, ActivityKind.Client)]
    [InlineData(SemanticConventionVersion.V1_29_0, null, null, ActivityKind.Client)]
    [InlineData(SemanticConventionVersion.V1_40_0, "messaging.system", "aws_sqs", ActivityKind.Client)]
    [InlineData(SemanticConventionVersion.V1_45_0, "messaging.system.name", "aws.sqs", ActivityKind.Producer)]
    [InlineData(SemanticConventionVersion.V1_46_0, "messaging.system.name", "aws.sqs", ActivityKind.Producer)]
    [InlineData(SemanticConventionVersion.Latest, "messaging.system.name", "aws.sqs", ActivityKind.Producer)]
#if NETFRAMEWORK
    public void TestSQSSendMessageForSemanticConventionVersion(SemanticConventionVersion version, string? expectedKey, string? expectedValue, ActivityKind expectedKind)
#else
    public async Task TestSQSSendMessageForSemanticConventionVersion(SemanticConventionVersion version, string? expectedKey, string? expectedValue, ActivityKind expectedKind)
#endif
    {
        var exportedItems = new List<Activity>();
        var requestId = "fakerequ-esti-dfak-ereq-uestidfakere";
        var extendedRequestId = "wzHcyEWfmOGDIE5QOhTAqFDoDWP3y8IUvpNINCwL9N4TEHbUw0/gZJ+VZTmCNCWR7fezEN3eCiQ=";

        using (Sdk.CreateTracerProviderBuilder()
                   .SetSampler(new AlwaysOnSampler())
                   .AddAWSInstrumentation(o => o.SemanticConventionVersion = version)
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            var sqs = new AmazonSQSClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
            CustomResponses.SetResponse(sqs, """{ "MessageId": "567910cd-659e-55d4-bc19-f29d9g3b2378" }""", requestId, extendedRequestId, true);
            var request = new SendMessageRequest
            {
                QueueUrl = "https://sqs.us-east-1.amazonaws.com/123456789/MyTestQueue",
                MessageBody = "Hello from OT",
            };
#if NETFRAMEWORK
            sqs.SendMessage(request);
#else
            await sqs.SendMessageAsync(request, TestContext.Current.CancellationToken);
#endif
        }

        var activity = Assert.Single(exportedItems, e => e.DisplayName == "SQS.SendMessage");

        // Sending a single message is a producer span from v1.44.0 of the semantic conventions onwards.
        Assert.Equal(expectedKind, activity.Kind);

        // The messaging attributes are only emitted from 1.40.0 onwards, and only the name
        // defined by the selected version of the semantic conventions should be emitted.
        Assert.Equal(expectedKey == "messaging.system" ? expectedValue : null, Utils.GetTagValue(activity, "messaging.system"));
        Assert.Equal(expectedKey == "messaging.system.name" ? expectedValue : null, Utils.GetTagValue(activity, "messaging.system.name"));

        // The batch message count must not be set for operations on a single message.
        Assert.Null(Utils.GetTagValue(activity, "messaging.batch.message_count"));
    }

    [Theory]
    [InlineData(SemanticConventionVersion.V1_28_0, null)]
    [InlineData(SemanticConventionVersion.V1_29_0, null)]
    [InlineData(SemanticConventionVersion.V1_40_0, null)]
    [InlineData(SemanticConventionVersion.V1_45_0, 2)]
    [InlineData(SemanticConventionVersion.Latest, 2)]
#if NETFRAMEWORK
    public void TestSQSSendMessageBatchForSemanticConventionVersion(SemanticConventionVersion version, int? expectedMessageCount)
#else
    public async Task TestSQSSendMessageBatchForSemanticConventionVersion(SemanticConventionVersion version, int? expectedMessageCount)
#endif
    {
        var exportedItems = new List<Activity>();
        var requestId = "fakerequ-esti-dfak-ereq-uestidfakere";
        var extendedRequestId = "wzHcyEWfmOGDIE5QOhTAqFDoDWP3y8IUvpNINCwL9N4TEHbUw0/gZJ+VZTmCNCWR7fezEN3eCiQ=";

        using (Sdk.CreateTracerProviderBuilder()
                   .SetSampler(new AlwaysOnSampler())
                   .AddAWSInstrumentation(o => o.SemanticConventionVersion = version)
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            var sqs = new AmazonSQSClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
            CustomResponses.SetResponse(sqs, """{ "Successful": [], "Failed": [] }""", requestId, extendedRequestId, true);
            var request = new SendMessageBatchRequest
            {
                QueueUrl = "https://sqs.us-east-1.amazonaws.com/123456789/MyTestQueue",
                Entries =
                [
                    new SendMessageBatchRequestEntry { Id = "1", MessageBody = "Hello" },
                    new SendMessageBatchRequestEntry { Id = "2", MessageBody = "from OT" },
                ],
            };
#if NETFRAMEWORK
            sqs.SendMessageBatch(request);
#else
            await sqs.SendMessageBatchAsync(request, TestContext.Current.CancellationToken);
#endif
        }

        var activity = Assert.Single(exportedItems, e => e.DisplayName == "SQS.SendMessageBatch");

        Assert.Equal(expectedMessageCount, Utils.GetTagValue(activity, "messaging.batch.message_count"));

        if (expectedMessageCount is not null)
        {
            Assert.Equal("SendMessageBatch", Utils.GetTagValue(activity, "messaging.operation.name"));
            Assert.Equal("send", Utils.GetTagValue(activity, "messaging.operation.type"));
            Assert.Equal("MyTestQueue", Utils.GetTagValue(activity, "messaging.destination.name"));
        }
    }

    [Theory]
    [InlineData(SemanticConventionVersion.V1_28_0, 2, null)]
    [InlineData(SemanticConventionVersion.V1_29_0, 2, null)]
    [InlineData(SemanticConventionVersion.V1_40_0, 2, null)]
    [InlineData(SemanticConventionVersion.V1_45_0, 2, 2)]
    [InlineData(SemanticConventionVersion.V1_45_0, 1, 1)]
    [InlineData(SemanticConventionVersion.V1_45_0, 0, 0)]
    [InlineData(SemanticConventionVersion.Latest, 2, 2)]
#if NETFRAMEWORK
    public void TestSQSReceiveMessageForSemanticConventionVersion(SemanticConventionVersion version, int receivedMessages, int? expectedMessageCount)
#else
    public async Task TestSQSReceiveMessageForSemanticConventionVersion(SemanticConventionVersion version, int receivedMessages, int? expectedMessageCount)
#endif
    {
        var exportedItems = new List<Activity>();
        var requestId = "fakerequ-esti-dfak-ereq-uestidfakere";
        var extendedRequestId = "wzHcyEWfmOGDIE5QOhTAqFDoDWP3y8IUvpNINCwL9N4TEHbUw0/gZJ+VZTmCNCWR7fezEN3eCiQ=";

        var messages = string.Join(
            ",",
            Enumerable.Range(1, receivedMessages).Select(i => $$"""{ "MessageId": "message-{{i}}", "ReceiptHandle": "receipt-{{i}}", "Body": "Hello from OT", "MD5OfBody": "31e2ad304c624ee219a98386463498d9" }"""));

        using (Sdk.CreateTracerProviderBuilder()
                   .SetSampler(new AlwaysOnSampler())
                   .AddAWSInstrumentation(o => o.SemanticConventionVersion = version)
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            var sqs = new AmazonSQSClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
            CustomResponses.SetResponse(sqs, $$"""{ "Messages": [{{messages}}] }""", requestId, extendedRequestId, true);
            var request = new ReceiveMessageRequest
            {
                QueueUrl = "https://sqs.us-east-1.amazonaws.com/123456789/MyTestQueue",
                MaxNumberOfMessages = 10,
            };
#if NETFRAMEWORK
            sqs.ReceiveMessage(request);
#else
            await sqs.ReceiveMessageAsync(request, TestContext.Current.CancellationToken);
#endif
        }

        var activity = Assert.Single(exportedItems, e => e.DisplayName == "SQS.ReceiveMessage");

        // Receiving messages remains a client span.
        Assert.Equal(ActivityKind.Client, activity.Kind);
        Assert.Equal(expectedMessageCount, Utils.GetTagValue(activity, "messaging.batch.message_count"));

        if (expectedMessageCount is not null)
        {
            Assert.Equal("ReceiveMessage", Utils.GetTagValue(activity, "messaging.operation.name"));
            Assert.Equal("receive", Utils.GetTagValue(activity, "messaging.operation.type"));
            Assert.Equal("MyTestQueue", Utils.GetTagValue(activity, "messaging.destination.name"));
        }
    }

    [Theory]
    [InlineData(SemanticConventionVersion.V1_28_0, null)]
    [InlineData(SemanticConventionVersion.V1_29_0, null)]
    [InlineData(SemanticConventionVersion.V1_40_0, null)]
    [InlineData(SemanticConventionVersion.V1_45_0, 3)]
    [InlineData(SemanticConventionVersion.Latest, 3)]
#if NETFRAMEWORK
    public void TestSNSPublishBatchForSemanticConventionVersion(SemanticConventionVersion version, int? expectedMessageCount)
#else
    public async Task TestSNSPublishBatchForSemanticConventionVersion(SemanticConventionVersion version, int? expectedMessageCount)
#endif
    {
        var exportedItems = new List<Activity>();
        var requestId = "fakerequ-esti-dfak-ereq-uestidfakere";
        var extendedRequestId = "wzHcyEWfmOGDIE5QOhTAqFDoDWP3y8IUvpNINCwL9N4TEHbUw0/gZJ+VZTmCNCWR7fezEN3eCiQ=";

        using (Sdk.CreateTracerProviderBuilder()
                   .SetSampler(new AlwaysOnSampler())
                   .AddAWSInstrumentation(o => o.SemanticConventionVersion = version)
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            var sns = new AmazonSimpleNotificationServiceClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
            var dummyResponse = """
                <PublishBatchResponse xmlns="https://sns.amazonaws.com/doc/2010-03-31/">
                  <PublishBatchResult>
                    <Successful />
                    <Failed />
                  </PublishBatchResult>
                  <ResponseMetadata>
                    <RequestId>fakerequ-esti-dfak-ereq-uestidfakere</RequestId>
                  </ResponseMetadata>
                </PublishBatchResponse>
                """;
            CustomResponses.SetResponse(sns, dummyResponse, requestId, extendedRequestId, true);
            var request = new Amazon.SimpleNotificationService.Model.PublishBatchRequest
            {
                TopicArn = "arn:aws:sns:us-east-1:123456789:MyTestTopic",
                PublishBatchRequestEntries =
                [
                    new Amazon.SimpleNotificationService.Model.PublishBatchRequestEntry { Id = "1", Message = "Hello" },
                    new Amazon.SimpleNotificationService.Model.PublishBatchRequestEntry { Id = "2", Message = "from" },
                    new Amazon.SimpleNotificationService.Model.PublishBatchRequestEntry { Id = "3", Message = "OT" },
                ],
            };
#if NETFRAMEWORK
            sns.PublishBatch(request);
#else
            await sns.PublishBatchAsync(request, TestContext.Current.CancellationToken);
#endif
        }

        var activity = Assert.Single(exportedItems, e => e.DisplayName == "SNS.PublishBatch");

        Assert.Equal(expectedMessageCount, Utils.GetTagValue(activity, "messaging.batch.message_count"));

        if (expectedMessageCount is not null)
        {
            Assert.Equal("PublishBatch", Utils.GetTagValue(activity, "messaging.operation.name"));
            Assert.Equal("send", Utils.GetTagValue(activity, "messaging.operation.type"));
            Assert.Equal("MyTestTopic", Utils.GetTagValue(activity, "messaging.destination.name"));
        }
    }

    [Theory]
    [InlineData(true, SemanticConventionVersion.V1_28_0, false)]
    [InlineData(false, SemanticConventionVersion.V1_28_0, false)]
    [InlineData(true, SemanticConventionVersion.V1_40_0, false)]
    [InlineData(false, SemanticConventionVersion.V1_40_0, false)]
    [InlineData(true, SemanticConventionVersion.V1_45_0, true)]
    [InlineData(false, SemanticConventionVersion.V1_45_0, true)]
    [InlineData(true, SemanticConventionVersion.Latest, true)]
    [InlineData(false, SemanticConventionVersion.Latest, true)]
#if NETFRAMEWORK
    public void TestMessageSendBatchContextInjectedIntoEachEntry(
        bool isSqs,
        SemanticConventionVersion version,
        bool expectedInjected)
#else
    public async Task TestMessageSendBatchContextInjectedIntoEachEntry(
        bool isSqs,
        SemanticConventionVersion version,
        bool expectedInjected)
#endif
    {
        Dictionary<string, string>?[] entries = [null, new() { ["Custom"] = "Value" }];

#if NETFRAMEWORK
        var (sends, sentEntries) = SendBatch(isSqs, version, entries);
#else
        var (sends, sentEntries) = await SendBatchAsync(isSqs, version, entries);
#endif

        var activity = Assert.Single(sends);
        Assert.Empty(activity.Links);

        if (expectedInjected)
        {
            Assert.Equal(ActivityKind.Producer, activity.Kind);
            Assert.All(sentEntries, entry => Assert.Contains(
                $"-{activity.SpanId.ToHexString()}-",
                entry["traceparent"],
                StringComparison.Ordinal));
            Assert.Equal("Value", sentEntries[1]["Custom"]);
        }
        else
        {
            Assert.Equal(ActivityKind.Client, activity.Kind);
            Assert.Empty(sentEntries[0]);
            Assert.Equal("Custom", Assert.Single(sentEntries[1].Keys));
        }
    }

    [Theory]
    [InlineData(true, true, ActivityKind.Producer)]
    [InlineData(false, true, ActivityKind.Producer)]
    [InlineData(true, false, ActivityKind.Client)]
    [InlineData(false, false, ActivityKind.Client)]
#if NETFRAMEWORK
    public void TestMessageSendBatchKindAndLinksDependOnEntries(
        bool isSqs,
        bool includePlainEntry,
        ActivityKind expectedKind)
#else
    public async Task TestMessageSendBatchKindAndLinksDependOnEntries(
        bool isSqs,
        bool includePlainEntry,
        ActivityKind expectedKind)
#endif
    {
        const string TraceParent = "00-5759e988bd862e3fe1be46a994272793-53995c3f42cd8ad8-01";
        const string TraceState = "key=value";

        var fullEntry = Enumerable.Range(0, 10).ToDictionary(i => $"application-{i}", _ => "value");
        var applicationContextEntry = new Dictionary<string, string>
        {
            ["traceparent"] = TraceParent,
            ["tracestate"] = TraceState,
        };
        var otherTraceStateEntry = new Dictionary<string, string>(applicationContextEntry)
        {
            ["tracestate"] = "other=value",
        };
        List<Dictionary<string, string>?> entries = [fullEntry, applicationContextEntry, otherTraceStateEntry];
        if (includePlainEntry)
        {
            entries.Add(null);
        }

#if NETFRAMEWORK
        var (sends, sentEntries) = SendBatch(isSqs, SemanticConventionVersion.V1_45_0, entries);
#else
        var (sends, sentEntries) = await SendBatchAsync(isSqs, SemanticConventionVersion.V1_45_0, entries);
#endif

        // Only the plain entry can take the span's context, so the span is a producer span only when it is included.
        // The two application contexts of one span give a single link, to the first.
        var activity = Assert.Single(sends);
        Assert.Equal(expectedKind, activity.Kind);
        Assert.True(ActivityContext.TryParse(TraceParent, TraceState, isRemote: true, out var creationContext));
        Assert.Equal(creationContext, Assert.Single(activity.Links).Context);

        Assert.Equal(fullEntry, sentEntries[0]);
        Assert.Equal(applicationContextEntry, sentEntries[1]);
        Assert.Equal(otherTraceStateEntry, sentEntries[2]);

        if (includePlainEntry)
        {
            Assert.Contains(
                $"-{activity.SpanId.ToHexString()}-",
                sentEntries[3]["traceparent"],
                StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
#if NETFRAMEWORK
    public void TestMessageSendBatchReusedEntryCarriesContextOfLastSend(bool isSqs)
#else
    public async Task TestMessageSendBatchReusedEntryCarriesContextOfLastSend(bool isSqs)
#endif
    {
        Dictionary<string, string>?[] entries = [new() { ["Custom"] = "Value" }];

#if NETFRAMEWORK
        var (sends, sentEntries) = SendBatch(isSqs, SemanticConventionVersion.V1_45_0, entries, sendCount: 2);
#else
        var (sends, sentEntries) = await SendBatchAsync(
            isSqs,
            SemanticConventionVersion.V1_45_0,
            entries,
            sendCount: 2);
#endif

        Assert.Equal(2, sends.Count);
        Assert.All(sends, activity =>
        {
            Assert.Equal(ActivityKind.Producer, activity.Kind);
            Assert.Empty(activity.Links);
        });

        var traceParent = Assert.Single(sentEntries)["traceparent"];
        Assert.Contains(sends[1].SpanId.ToHexString(), traceParent, StringComparison.Ordinal);
        Assert.DoesNotContain(sends[0].SpanId.ToHexString(), traceParent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
#if NETFRAMEWORK
    public void TestMessageSendBatchEntryWithoutRoomForTraceStateNotInjected(bool isSqs)
#else
    public async Task TestMessageSendBatchEntryWithoutRoomForTraceStateNotInjected(bool isSqs)
#endif
    {
        // Nine attributes leave no room for traceparent and the slot reserved for tracestate, so the entry
        // takes no context and the span stays a client span.
        Dictionary<string, string>?[] entries =
            [Enumerable.Range(0, 9).ToDictionary(i => $"application-{i}", _ => "value")];

#if NETFRAMEWORK
        var (sends, sentEntries) = SendBatch(isSqs, SemanticConventionVersion.V1_45_0, entries);
#else
        var (sends, sentEntries) = await SendBatchAsync(isSqs, SemanticConventionVersion.V1_45_0, entries);
#endif

        Assert.Equal(ActivityKind.Client, Assert.Single(sends).Kind);
        Assert.DoesNotContain("traceparent", Assert.Single(sentEntries).Keys);
    }

    [Theory]
    [InlineData("json", false, ActivityKind.Client)]
    [InlineData("json", true, ActivityKind.Producer)]
    [InlineData("JSON", false, ActivityKind.Client)]
#if NETFRAMEWORK
    public void TestSNSPublishBatchJsonEntryNotInjected(
        string messageStructure,
        bool includePlainEntry,
        ActivityKind expectedKind)
#else
    public async Task TestSNSPublishBatchJsonEntryNotInjected(
        string messageStructure,
        bool includePlainEntry,
        ActivityKind expectedKind)
#endif
    {
        // SNS does not deliver the message attributes of JSON messages, so they cannot carry the span's context.
        var exportedItems = new List<Activity>();
        var sent = new List<string?>();
        var entries = new List<Amazon.SimpleNotificationService.Model.PublishBatchRequestEntry>
        {
            new() { Id = "0", Message = """{ "default": "Hello" }""", MessageStructure = messageStructure },
        };
        if (includePlainEntry)
        {
            entries.Add(new() { Id = "1", Message = "Hello" });
        }

        var request = new Amazon.SimpleNotificationService.Model.PublishBatchRequest
        {
            TopicArn = "arn:aws:sns:us-east-1:123456789:MyTestTopic",
            PublishBatchRequestEntries = entries,
        };

        using (Sdk.CreateTracerProviderBuilder()
                   .SetSampler(new AlwaysOnSampler())
                   .AddAWSInstrumentation(o => o.SemanticConventionVersion = SemanticConventionVersion.V1_45_0)
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            using var sns = new AmazonSimpleNotificationServiceClient(
                new AnonymousAWSCredentials(),
                RegionEndpoint.USEast1);
            CustomResponses.SetResponse(sns, httpRequest =>
            {
                sent.AddRange(
                    ((Amazon.SimpleNotificationService.Model.PublishBatchRequest)httpRequest.SentRequest!)
                        .PublishBatchRequestEntries
                        .Select(e => e.MessageAttributes?["traceparent"].StringValue));
                return CustomResponses.Create(
                    """
                    <PublishBatchResponse xmlns="https://sns.amazonaws.com/doc/2010-03-31/">
                      <PublishBatchResult><Successful /><Failed /></PublishBatchResult>
                      <ResponseMetadata><RequestId>fakerequ-esti-dfak-ereq-uestidfakere</RequestId></ResponseMetadata>
                    </PublishBatchResponse>
                    """,
                    "fakerequ-esti-dfak-ereq-uestidfakere",
                    "extended-request-id",
                    true)(httpRequest);
            });
#if NETFRAMEWORK
            sns.PublishBatch(request);
#else
            await sns.PublishBatchAsync(request, TestContext.Current.CancellationToken);
#endif
        }

        var activity = Assert.Single(exportedItems, a => a.DisplayName == "SNS.PublishBatch");
        Assert.Equal(expectedKind, activity.Kind);
        Assert.Null(sent[0]);

        if (includePlainEntry)
        {
            Assert.Contains($"-{activity.SpanId.ToHexString()}-", sent[1], StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("json")]
    [InlineData("JSON")]
#if NETFRAMEWORK
    public void TestSNSPublishJsonMessageNotInjected(string messageStructure)
#else
    public async Task TestSNSPublishJsonMessageNotInjected(string messageStructure)
#endif
    {
        // SNS does not deliver the message attributes of JSON messages, so they cannot carry the span's context.
        var exportedItems = new List<Activity>();
        Dictionary<string, Amazon.SimpleNotificationService.Model.MessageAttributeValue>? sent = null;
        var request = new Amazon.SimpleNotificationService.Model.PublishRequest
        {
            TopicArn = "arn:aws:sns:us-east-1:123456789:MyTestTopic",
            Message = """{ "default": "Hello" }""",
            MessageStructure = messageStructure,
        };

        using (Sdk.CreateTracerProviderBuilder()
                   .SetSampler(new AlwaysOnSampler())
                   .AddAWSInstrumentation(o => o.SemanticConventionVersion = SemanticConventionVersion.V1_45_0)
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            using var sns = new AmazonSimpleNotificationServiceClient(
                new AnonymousAWSCredentials(),
                RegionEndpoint.USEast1);
            CustomResponses.SetResponse(sns, httpRequest =>
            {
                var sentRequest = (Amazon.SimpleNotificationService.Model.PublishRequest)httpRequest.SentRequest!;
                sent = sentRequest.MessageAttributes;
                return CustomResponses.Create(
                    """
                    <PublishResponse xmlns="https://sns.amazonaws.com/doc/2010-03-31/">
                      <PublishResult><MessageId>567910cd-659e-55d4-bc19-f29d9g3b2378</MessageId></PublishResult>
                      <ResponseMetadata>
                        <RequestId>fakerequ-esti-dfak-ereq-uestidfakere</RequestId>
                      </ResponseMetadata>
                    </PublishResponse>
                    """,
                    "fakerequ-esti-dfak-ereq-uestidfakere",
                    "extended-request-id",
                    true)(httpRequest);
            });
#if NETFRAMEWORK
            sns.Publish(request);
#else
            await sns.PublishAsync(request, TestContext.Current.CancellationToken);
#endif
        }

        Assert.Equal(ActivityKind.Client, Assert.Single(exportedItems, a => a.DisplayName == "SNS.Publish").Kind);
        Assert.False(sent?.ContainsKey("traceparent") ?? false);
    }

    // The injected attributes add 88 bytes to a message: traceparent (11 + 6 + 55) and the room kept
    // for tracestate (10 + 6).
    [Theory]
    [InlineData(true, new[] { 131_072, 131_072 }, new[] { false, false })] // Batch at the default limit of 256 KiB
    [InlineData(false, new[] { 131_072, 131_072 }, new[] { false, false })]
    [InlineData(true, new[] { 131_000, 131_000 }, new[] { true, false })] // The batch budget lasts for the first entry
    [InlineData(false, new[] { 131_000, 131_000 }, new[] { true, false })]
    [InlineData(true, new[] { 262_056 }, new[] { true })] // A message reaches the default limit
    [InlineData(false, new[] { 262_056 }, new[] { true })]
    [InlineData(true, new[] { 262_057 }, new[] { false })] // A message would exceed the default limit
    [InlineData(false, new[] { 262_057 }, new[] { false })]
    [InlineData(true, new[] { 204_800, 204_800 }, new[] { true, true })] // A batch above 256 KiB needs a 1 MiB limit
    [InlineData(false, new[] { 204_800, 204_800 }, new[] { true, true })]
#if NETFRAMEWORK
    public void TestMessageSendBatchContextInjectedWithinSizeLimits(
        bool isSqs,
        int[] bodySizes,
        bool[] expectedInjected)
#else
    public async Task TestMessageSendBatchContextInjectedWithinSizeLimits(
        bool isSqs,
        int[] bodySizes,
        bool[] expectedInjected)
#endif
    {
        // Queues and topics reject a message, or a batch, above their maximum message size, which counts the body
        // and the name, data type and value of each message attribute.
        var entries = new Dictionary<string, string>?[bodySizes.Length];

#if NETFRAMEWORK
        var (sends, sentEntries) = SendBatch(isSqs, SemanticConventionVersion.V1_45_0, entries, bodySizes: bodySizes);
#else
        var (sends, sentEntries) = await SendBatchAsync(
            isSqs,
            SemanticConventionVersion.V1_45_0,
            entries,
            bodySizes: bodySizes);
#endif

        Assert.Equal(expectedInjected, sentEntries.Select(e => e.ContainsKey("traceparent")));
        Assert.Equal(
            expectedInjected.Contains(true) ? ActivityKind.Producer : ActivityKind.Client,
            Assert.Single(sends).Kind);
    }

    // The sampler adds 7 bytes of trace state value to each entry that takes the context.
    [Theory]
    [InlineData(true, new[] { 262_056 }, false)] // The trace state would take the message over the default limit
    [InlineData(false, new[] { 262_056 }, false)]
    [InlineData(true, new[] { 5 }, true)]
    [InlineData(false, new[] { 5 }, true)]
    [InlineData(true, new[] { 262_056, 100 }, false)] // One message over the limit leaves the trace state out of all
    [InlineData(false, new[] { 262_056, 100 }, false)]
    [InlineData(true, new[] { 130_980, 130_980 }, false)] // The trace state would take the batch over the limit
    [InlineData(false, new[] { 130_980, 130_980 }, false)]
    [InlineData(true, new[] { 130_970, 130_970 }, true)] // The batch stays within the limit with the trace state
    [InlineData(false, new[] { 130_970, 130_970 }, true)]
#if NETFRAMEWORK
    public void TestMessageSendBatchSamplerTraceStateKeptWithinSizeLimits(
        bool isSqs,
        int[] bodySizes,
        bool expectedTraceState)
#else
    public async Task TestMessageSendBatchSamplerTraceStateKeptWithinSizeLimits(
        bool isSqs,
        int[] bodySizes,
        bool expectedTraceState)
#endif
    {
        // The size limits are checked before the sampler adds to the trace state of the span.
        var entries = new Dictionary<string, string>?[bodySizes.Length];

#if NETFRAMEWORK
        var (sends, sentEntries) = SendBatch(
            isSqs,
            SemanticConventionVersion.V1_45_0,
            entries,
            bodySizes: bodySizes,
            sampler: new TraceStateSampler());
#else
        var (sends, sentEntries) = await SendBatchAsync(
            isSqs,
            SemanticConventionVersion.V1_45_0,
            entries,
            bodySizes: bodySizes,
            sampler: new TraceStateSampler());
#endif

        var send = Assert.Single(sends);
        Assert.Equal(ActivityKind.Producer, send.Kind);
        Assert.Equal(bodySizes.Length, sentEntries.Count);
        Assert.All(sentEntries, sent =>
        {
            Assert.Contains($"-{send.SpanId.ToHexString()}-", sent["traceparent"], StringComparison.Ordinal);
            Assert.Equal(expectedTraceState, sent.ContainsKey("tracestate"));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
#if NETFRAMEWORK
    public void TestMessageSendBatchBaggageAddedWhenSpanStartsNotInjected(bool isSqs)
#else
    public async Task TestMessageSendBatchBaggageAddedWhenSpanStartsNotInjected(bool isSqs)
#endif
    {
        // The entry has room for traceparent and tracestate only. With the processor's baggage it would exceed
        // the attribute limit and take no context, although the span is a producer span.
        Dictionary<string, string>?[] entries =
            [Enumerable.Range(0, 8).ToDictionary(i => $"application-{i}", _ => "value")];

#if NETFRAMEWORK
        var (sends, sentEntries) = SendBatch(
            isSqs,
            SemanticConventionVersion.V1_45_0,
            entries,
            sampler: new TraceStateSampler(),
            processor: new BaggageProcessor());
#else
        var (sends, sentEntries) = await SendBatchAsync(
            isSqs,
            SemanticConventionVersion.V1_45_0,
            entries,
            sampler: new TraceStateSampler(),
            processor: new BaggageProcessor());
#endif

        var send = Assert.Single(sends);
        var sent = Assert.Single(sentEntries);
        Assert.Equal(ActivityKind.Producer, send.Kind);
        Assert.Contains($"-{send.SpanId.ToHexString()}-", sent["traceparent"], StringComparison.Ordinal);
        Assert.DoesNotContain("baggage", sent.Keys);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
#if NETFRAMEWORK
    public void TestMessageSendBatchFailureWhileInspectingEntriesSendsThemUnchanged(bool isSqs)
#else
    public async Task TestMessageSendBatchFailureWhileInspectingEntriesSendsThemUnchanged(bool isSqs)
#endif
    {
        // Inspecting the entry fails, so it is sent unchanged. The sampler's trace state would trigger the
        // size recheck if an entry took the context.
        var comparer = new FailingComparer();
        Dictionary<string, string>?[] entries = [new() { ["application"] = "value" }];

#if NETFRAMEWORK
        var (sends, sentEntries) = SendBatch(
            isSqs,
            SemanticConventionVersion.V1_45_0,
            entries,
            sampler: new TraceStateSampler(),
            attributeComparer: comparer,
            beforeSend: () => comparer.Fail = true);
#else
        var (sends, sentEntries) = await SendBatchAsync(
            isSqs,
            SemanticConventionVersion.V1_45_0,
            entries,
            sampler: new TraceStateSampler(),
            attributeComparer: comparer,
            beforeSend: () => comparer.Fail = true);
#endif

        Assert.Equal(ActivityKind.Client, Assert.Single(sends).Kind);
        Assert.Equal(entries[0], Assert.Single(sentEntries));
    }

    [Fact]
    public async Task TestSQSSendMessageBatchOverlappingSendsOfSharedEntryPassValidation()
    {
        // The second request is sent while the first waits for its response, which the SDK then validates
        // against the attributes of the entries of the first request.
        const string RequestId = "fakerequ-esti-dfak-ereq-uestidfakere";
        var entry = new SendMessageBatchRequestEntry { Id = "0", MessageBody = "Hello" };
        SendMessageBatchRequest[] requests =
        [
            new() { QueueUrl = "https://sqs.us-east-1.amazonaws.com/123456789/MyTestQueue", Entries = [entry] },
            new() { QueueUrl = "https://sqs.us-east-1.amazonaws.com/123456789/MyTestQueue", Entries = [entry] },
        ];
        using var firstSent = new ManualResetEventSlim();
        using var secondSent = new ManualResetEventSlim();
        var calls = 0;

        using (Sdk.CreateTracerProviderBuilder()
                   .SetSampler(new AlwaysOnSampler())
                   .AddAWSInstrumentation(o => o.SemanticConventionVersion = SemanticConventionVersion.V1_45_0)
                   .Build())
        {
            using var sqs = new AmazonSQSClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
            CustomResponses.SetResponse(sqs, httpRequest =>
            {
                var call = Interlocked.Increment(ref calls) - 1;

                // The service returns the MD5 of what was sent.
                var sent = Assert.Single(((SendMessageBatchRequest)httpRequest.SentRequest!).Entries);
                var bodyMd5 = Amazon.SQS.Internal.ValidationResponseHandler.CalculateMD5(sent.MessageBody);
                var attributesMd5 = Amazon.SQS.Internal.ValidationResponseHandler.CalculateMD5(sent.MessageAttributes);
                var content = $$"""
                    {
                      "Successful": [{
                        "Id": "0",
                        "MessageId": "{{call}}",
                        "MD5OfMessageBody": "{{bodyMd5}}",
                        "MD5OfMessageAttributes": "{{attributesMd5}}"
                      }],
                      "Failed": []
                    }
                    """;

                if (call == 0)
                {
                    firstSent.Set();
                    Assert.True(
                        secondSent.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken),
                        "The second send did not reach the service.");
                }
                else
                {
                    secondSent.Set();
                }

                return CustomResponses.Create(content, RequestId, "extended-request-id", true)(httpRequest);
            });

            var first = Send(requests[0]);
            Assert.True(
                firstSent.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken),
                "The first send did not reach the service.");
            await Send(requests[1]);
            await first;

#if NETFRAMEWORK
            Task Send(SendMessageBatchRequest request)
                => Task.Run(() => sqs.SendMessageBatch(request), TestContext.Current.CancellationToken);
#else
            Task Send(SendMessageBatchRequest request) => Task.Run(
                () => sqs.SendMessageBatchAsync(request, TestContext.Current.CancellationToken),
                TestContext.Current.CancellationToken);
#endif
        }

        Assert.Null(entry.MessageAttributes);
    }

    [Fact]
    public async Task TestSQSSendMessageBatchOverlappingSendsOfSameRequestPassValidation()
    {
        // The same request is sent again while the first send waits for its response, and the first send
        // completes before the second, so each send must be validated against what it sent.
        const string RequestId = "fakerequ-esti-dfak-ereq-uestidfakere";
        var entries = new List<SendMessageBatchRequestEntry> { new() { Id = "0", MessageBody = "Hello" } };
        var request = new SendMessageBatchRequest
        {
            QueueUrl = "https://sqs.us-east-1.amazonaws.com/123456789/MyTestQueue",
            Entries = entries,
        };
        using var firstSent = new ManualResetEventSlim();
        using var secondSent = new ManualResetEventSlim();
        using var firstCompleted = new ManualResetEventSlim();
        var calls = 0;

        using (Sdk.CreateTracerProviderBuilder()
                   .SetSampler(new AlwaysOnSampler())
                   .AddAWSInstrumentation(o => o.SemanticConventionVersion = SemanticConventionVersion.V1_45_0)
                   .Build())
        {
            using var sqs = new AmazonSQSClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
            CustomResponses.SetResponse(sqs, httpRequest =>
            {
                var call = Interlocked.Increment(ref calls) - 1;

                // The service returns the MD5 of what was sent.
                var sent = Assert.Single(((SendMessageBatchRequest)httpRequest.SentRequest!).Entries);
                var bodyMd5 = Amazon.SQS.Internal.ValidationResponseHandler.CalculateMD5(sent.MessageBody);
                var attributesMd5 = Amazon.SQS.Internal.ValidationResponseHandler.CalculateMD5(sent.MessageAttributes);
                var content = $$"""
                    {
                      "Successful": [{
                        "Id": "0",
                        "MessageId": "{{call}}",
                        "MD5OfMessageBody": "{{bodyMd5}}",
                        "MD5OfMessageAttributes": "{{attributesMd5}}"
                      }],
                      "Failed": []
                    }
                    """;

                if (call == 0)
                {
                    firstSent.Set();
                    Assert.True(
                        secondSent.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken),
                        "The second send did not reach the service.");
                }
                else
                {
                    secondSent.Set();
                    Assert.True(
                        firstCompleted.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken),
                        "The first send did not complete.");
                }

                return CustomResponses.Create(content, RequestId, "extended-request-id", true)(httpRequest);
            });

            var first = Send();
            Assert.True(
                firstSent.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken),
                "The first send did not reach the service.");
            var second = Send();
            Exception? firstError = null;
            try
            {
                await first;
            }
            catch (AmazonSQSException e)
            {
                firstError = e;
            }
            finally
            {
                firstCompleted.Set();
            }

            await second;
            Assert.Null(firstError);

#if NETFRAMEWORK
            Task Send() => Task.Run(() => sqs.SendMessageBatch(request), TestContext.Current.CancellationToken);
#else
            Task Send() => Task.Run(
                () => sqs.SendMessageBatchAsync(request, TestContext.Current.CancellationToken),
                TestContext.Current.CancellationToken);
#endif
        }

        // Later refills of the application's list are sent.
        Assert.Same(entries, request.Entries);
        Assert.Null(Assert.Single(entries).MessageAttributes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TestMessageSendBatchReusedRequestSendsRefilledApplicationEntries(bool isSqs)
    {
        // The application keeps its own list of entries and refills it before sending the same request again.
        const string RequestId = "fakerequ-esti-dfak-ereq-uestidfakere";
        var sent = new List<(string Id, string? TraceParent)>();

        using (Sdk.CreateTracerProviderBuilder()
                   .SetSampler(new AlwaysOnSampler())
                   .AddAWSInstrumentation(o => o.SemanticConventionVersion = SemanticConventionVersion.V1_45_0)
                   .Build())
        {
            if (isSqs)
            {
                using var sqs = new AmazonSQSClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
                var entries = new List<SendMessageBatchRequestEntry> { new() { Id = "0", MessageBody = "Hello" } };
                var request = new SendMessageBatchRequest
                {
                    QueueUrl = "https://sqs.us-east-1.amazonaws.com/123456789/MyTestQueue",
                    Entries = entries,
                };
                CustomResponses.SetResponse(sqs, httpRequest =>
                {
                    sent.AddRange(((SendMessageBatchRequest)httpRequest.SentRequest!).Entries
                        .Select(e => (e.Id, e.MessageAttributes?["traceparent"].StringValue)));
                    return CustomResponses.Create(
                        """{ "Successful": [], "Failed": [] }""",
                        RequestId,
                        "extended-request-id",
                        true)(httpRequest);
                });

                await Send();
                entries.Clear();
                entries.Add(new() { Id = "1", MessageBody = "World" });
                await Send();

                Assert.Same(entries, request.Entries);
                Assert.Null(Assert.Single(entries).MessageAttributes);

#if NETFRAMEWORK
                Task Send() => Task.Run(() => sqs.SendMessageBatch(request), TestContext.Current.CancellationToken);
#else
                Task Send() => sqs.SendMessageBatchAsync(request, TestContext.Current.CancellationToken);
#endif
            }
            else
            {
                using var sns = new AmazonSimpleNotificationServiceClient(
                    new AnonymousAWSCredentials(),
                    RegionEndpoint.USEast1);
                var entries = new List<Amazon.SimpleNotificationService.Model.PublishBatchRequestEntry>
                {
                    new() { Id = "0", Message = "Hello" },
                };
                var request = new Amazon.SimpleNotificationService.Model.PublishBatchRequest
                {
                    TopicArn = "arn:aws:sns:us-east-1:123456789:MyTestTopic",
                    PublishBatchRequestEntries = entries,
                };
                CustomResponses.SetResponse(sns, httpRequest =>
                {
                    sent.AddRange(
                        ((Amazon.SimpleNotificationService.Model.PublishBatchRequest)httpRequest.SentRequest!)
                            .PublishBatchRequestEntries
                            .Select(e => (e.Id, e.MessageAttributes?["traceparent"].StringValue)));
                    return CustomResponses.Create(
                        """
                        <PublishBatchResponse xmlns="https://sns.amazonaws.com/doc/2010-03-31/">
                          <PublishBatchResult><Successful /><Failed /></PublishBatchResult>
                          <ResponseMetadata>
                            <RequestId>fakerequ-esti-dfak-ereq-uestidfakere</RequestId>
                          </ResponseMetadata>
                        </PublishBatchResponse>
                        """,
                        RequestId,
                        "extended-request-id",
                        true)(httpRequest);
                });

                await Send();
                entries.Clear();
                entries.Add(new() { Id = "1", Message = "World" });
                await Send();

                Assert.Same(entries, request.PublishBatchRequestEntries);
                Assert.Null(Assert.Single(entries).MessageAttributes);

#if NETFRAMEWORK
                Task Send() => Task.Run(() => sns.PublishBatch(request), TestContext.Current.CancellationToken);
#else
                Task Send() => sns.PublishBatchAsync(request, TestContext.Current.CancellationToken);
#endif
            }
        }

        Assert.Equal(["0", "1"], sent.Select(e => e.Id));
        Assert.All(sent, e => Assert.NotNull(e.TraceParent));
    }

    [Fact]
#if NETFRAMEWORK
    public void TestSQSSendMessageBatchWithNullEntry()
#else
    public async Task TestSQSSendMessageBatchWithNullEntry()
#endif
    {
        // The SQS marshaller skips null entries, so the instrumentation must too.
        var exportedItems = new List<Activity>();
        string? sentTraceParent = null;

        using (Sdk.CreateTracerProviderBuilder()
                   .SetSampler(new AlwaysOnSampler())
                   .AddAWSInstrumentation(o => o.SemanticConventionVersion = SemanticConventionVersion.V1_45_0)
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            using var sqs = new AmazonSQSClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
            var request = new SendMessageBatchRequest
            {
                QueueUrl = "https://sqs.us-east-1.amazonaws.com/123456789/MyTestQueue",
                Entries = [null!, new SendMessageBatchRequestEntry { Id = "0", MessageBody = "Hello" }],
            };

            CustomResponses.SetResponse(sqs, httpRequest =>
            {
                var sentEntries = ((SendMessageBatchRequest)httpRequest.SentRequest!).Entries;
                Assert.Null(sentEntries[0]);
                sentTraceParent = sentEntries[1].MessageAttributes["traceparent"].StringValue;
                return CustomResponses.Create(
                    """{ "Successful": [], "Failed": [] }""",
                    "fakerequ-esti-dfak-ereq-uestidfakere",
                    "extended-request-id",
                    true)(httpRequest);
            });
#if NETFRAMEWORK
            sqs.SendMessageBatch(request);
#else
            await sqs.SendMessageBatchAsync(request, TestContext.Current.CancellationToken);
#endif
        }

        var activity = Assert.Single(exportedItems, a => a.DisplayName == "SQS.SendMessageBatch");
        Assert.Equal(ActivityKind.Producer, activity.Kind);
        Assert.Contains($"-{activity.SpanId.ToHexString()}-", sentTraceParent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, SemanticConventionVersion.V1_40_0)]
    [InlineData(false, SemanticConventionVersion.V1_40_0)]
    [InlineData(true, SemanticConventionVersion.V1_45_0)]
    [InlineData(false, SemanticConventionVersion.V1_45_0)]
    [InlineData(true, SemanticConventionVersion.Latest)]
    [InlineData(false, SemanticConventionVersion.Latest)]
#if NETFRAMEWORK
    public void TestMessageSendWithCreationContext(bool isSqs, SemanticConventionVersion version)
#else
    public async Task TestMessageSendWithCreationContext(bool isSqs, SemanticConventionVersion version)
#endif
    {
        const string TraceParent = "00-5759e988bd862e3fe1be46a994272793-53995c3f42cd8ad8-01";
        const string TraceState = "key=value";
        const string RequestId = "fakerequ-esti-dfak-ereq-uestidfakere";
        var exportedItems = new List<Activity>();
        var sampledKinds = new List<ActivityKind>();
        using var parent = new Activity("parent").Start();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name.StartsWith(TelemetryConstants.TelemetryScopePrefix, StringComparison.Ordinal),
            Sample = (ref ActivityCreationOptions<ActivityContext> options) =>
            {
                if (options.Name == (isSqs ? "SQS.SendMessage" : "SNS.Publish"))
                {
                    sampledKinds.Add(options.Kind);
                }

                return ActivitySamplingResult.None;
            },
        };
        ActivitySource.AddActivityListener(listener);

        using (Sdk.CreateTracerProviderBuilder()
                   .SetSampler(new AlwaysOnSampler())
                   .AddAWSInstrumentation(o => o.SemanticConventionVersion = version)
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            if (isSqs)
            {
                using var sqs = new AmazonSQSClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
                CustomResponses.SetResponse(sqs, """{ "MessageId": "567910cd-659e-55d4-bc19-f29d9g3b2378" }""", RequestId, "extended-request-id", true);
                var request = new SendMessageRequest
                {
                    QueueUrl = "https://sqs.us-east-1.amazonaws.com/123456789/MyTestQueue",
                    MessageBody = "Hello from OT",
                    MessageAttributes = new Dictionary<string, MessageAttributeValue>
                    {
                        ["traceparent"] = new() { DataType = "String", StringValue = TraceParent },
                        ["tracestate"] = new() { DataType = "String", StringValue = TraceState },
                    },
                };
#if NETFRAMEWORK
                sqs.SendMessage(request);
#else
                await sqs.SendMessageAsync(request, TestContext.Current.CancellationToken);
#endif
                Assert.Equal(TraceParent, request.MessageAttributes["traceparent"].StringValue);
                Assert.Equal(TraceState, request.MessageAttributes["tracestate"].StringValue);
            }
            else
            {
                using var sns = new AmazonSimpleNotificationServiceClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
                CustomResponses.SetResponse(
                    sns,
                    """
                    <PublishResponse xmlns="https://sns.amazonaws.com/doc/2010-03-31/">
                      <PublishResult><MessageId>567910cd-659e-55d4-bc19-f29d9g3b2378</MessageId></PublishResult>
                      <ResponseMetadata><RequestId>fakerequ-esti-dfak-ereq-uestidfakere</RequestId></ResponseMetadata>
                    </PublishResponse>
                    """,
                    RequestId,
                    "extended-request-id",
                    true);
                var request = new Amazon.SimpleNotificationService.Model.PublishRequest
                {
                    TopicArn = "arn:aws:sns:us-east-1:123456789:MyTestTopic",
                    Message = "Hello from OT",
                    MessageAttributes = new Dictionary<string, Amazon.SimpleNotificationService.Model.MessageAttributeValue>
                    {
                        ["traceparent"] = new() { DataType = "String", StringValue = TraceParent },
                        ["tracestate"] = new() { DataType = "String", StringValue = TraceState },
                    },
                };
#if NETFRAMEWORK
                sns.Publish(request);
#else
                await sns.PublishAsync(request, TestContext.Current.CancellationToken);
#endif
                Assert.Equal(TraceParent, request.MessageAttributes["traceparent"].StringValue);
                Assert.Equal(TraceState, request.MessageAttributes["tracestate"].StringValue);
            }

            Assert.Same(parent, Activity.Current);
        }

        var activity = Assert.Single(exportedItems, item => item.DisplayName == (isSqs ? "SQS.SendMessage" : "SNS.Publish"));
        this.ValidateAWSActivity(activity, parent);
        Assert.Equal(ActivityKind.Client, Assert.Single(sampledKinds));

        if (version == SemanticConventionVersion.V1_40_0)
        {
            Assert.Empty(activity.Links);
        }
        else
        {
            Assert.True(ActivityContext.TryParse(TraceParent, TraceState, isRemote: true, out var creationContext));
            Assert.Equal(creationContext, Assert.Single(activity.Links).Context);
        }
    }

    [Theory]
    [InlineData(true, SemanticConventionVersion.V1_45_0)]
    [InlineData(false, SemanticConventionVersion.V1_45_0)]
    [InlineData(true, SemanticConventionVersion.Latest)]
    [InlineData(false, SemanticConventionVersion.Latest)]
#if NETFRAMEWORK
    public void TestMessageSendReusedRequestIsProducerEachTime(bool isSqs, SemanticConventionVersion version)
#else
    public async Task TestMessageSendReusedRequestIsProducerEachTime(bool isSqs, SemanticConventionVersion version)
#endif
    {
        const string RequestId = "fakerequ-esti-dfak-ereq-uestidfakere";
        var exportedItems = new List<Activity>();
        string? lastInjectedTraceParent = null;

        using (Sdk.CreateTracerProviderBuilder()
                   .SetSampler(new AlwaysOnSampler())
                   .AddAWSInstrumentation(o => o.SemanticConventionVersion = version)
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            if (isSqs)
            {
                using var sqs = new AmazonSQSClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
                var request = new SendMessageRequest
                {
                    QueueUrl = "https://sqs.us-east-1.amazonaws.com/123456789/MyTestQueue",
                    MessageBody = "Hello from OT",
                };

                for (var i = 0; i < 2; i++)
                {
                    CustomResponses.SetResponse(sqs, """{ "MessageId": "567910cd-659e-55d4-bc19-f29d9g3b2378" }""", RequestId, "extended-request-id", true);
#if NETFRAMEWORK
                    sqs.SendMessage(request);
#else
                    await sqs.SendMessageAsync(request, TestContext.Current.CancellationToken);
#endif
                }

                lastInjectedTraceParent = request.MessageAttributes["traceparent"].StringValue;
            }
            else
            {
                using var sns = new AmazonSimpleNotificationServiceClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
                var request = new Amazon.SimpleNotificationService.Model.PublishRequest
                {
                    TopicArn = "arn:aws:sns:us-east-1:123456789:MyTestTopic",
                    Message = "Hello from OT",
                };

                for (var i = 0; i < 2; i++)
                {
                    CustomResponses.SetResponse(
                        sns,
                        """
                        <PublishResponse xmlns="https://sns.amazonaws.com/doc/2010-03-31/">
                          <PublishResult><MessageId>567910cd-659e-55d4-bc19-f29d9g3b2378</MessageId></PublishResult>
                          <ResponseMetadata><RequestId>fakerequ-esti-dfak-ereq-uestidfakere</RequestId></ResponseMetadata>
                        </PublishResponse>
                        """,
                        RequestId,
                        "extended-request-id",
                        true);
#if NETFRAMEWORK
                    sns.Publish(request);
#else
                    await sns.PublishAsync(request, TestContext.Current.CancellationToken);
#endif
                }

                lastInjectedTraceParent = request.MessageAttributes["traceparent"].StringValue;
            }
        }

        // The context injected by the first send is the instrumentation's own, not a creation context
        // supplied by the application, so the second send must not be a client span linked to the first.
        var sends = exportedItems.Where(a => a.DisplayName == (isSqs ? "SQS.SendMessage" : "SNS.Publish")).ToList();
        Assert.Equal(2, sends.Count);
        Assert.All(sends, activity =>
        {
            Assert.Equal(ActivityKind.Producer, activity.Kind);
            Assert.Empty(activity.Links);
        });

        // The context of the last send replaces the one injected by the first.
        Assert.Contains(sends[1].SpanId.ToHexString(), lastInjectedTraceParent, StringComparison.Ordinal);
        Assert.DoesNotContain(sends[0].SpanId.ToHexString(), lastInjectedTraceParent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, 8, null, ActivityKind.Producer, true, false, false)] // Fits: 8 + traceparent + room for tracestate = 10
    [InlineData(false, 8, null, ActivityKind.Producer, true, false, false)]
    [InlineData(true, 9, null, ActivityKind.Client, false, false, false)] // Room is kept for a sampler's tracestate
    [InlineData(false, 9, null, ActivityKind.Client, false, false, false)]
    [InlineData(true, 10, null, ActivityKind.Client, false, false, false)] // Full: the limit would be exceeded
    [InlineData(false, 10, null, ActivityKind.Client, false, false, false)]
    [InlineData(true, 0, "not-a-traceparent", ActivityKind.Client, false, false, false)] // Application supplied, but not a valid context
    [InlineData(false, 0, "not-a-traceparent", ActivityKind.Client, false, false, false)]
    [InlineData(true, 8, null, ActivityKind.Producer, true, true, false)] // Parent trace state is injected too: 8 + traceparent + tracestate = 10
    [InlineData(false, 8, null, ActivityKind.Producer, true, true, false)]
    [InlineData(true, 9, null, ActivityKind.Client, false, true, false)] // 9 + traceparent + tracestate = 11
    [InlineData(false, 9, null, ActivityKind.Client, false, true, false)]
    [InlineData(true, 8, null, ActivityKind.Producer, true, false, true)] // A sampler adds trace state: 8 + traceparent + tracestate = 10
    [InlineData(false, 8, null, ActivityKind.Producer, true, false, true)]
    [InlineData(true, 9, null, ActivityKind.Client, false, false, true)] // 9 + traceparent + tracestate = 11, so nothing is injected
    [InlineData(false, 9, null, ActivityKind.Client, false, false, true)]
#if NETFRAMEWORK
    public void TestMessageSendKindDependsOnWhetherContextIsInjected(bool isSqs, int applicationAttributes, string? traceParent, ActivityKind expectedKind, bool expectedInjected, bool parentHasTraceState, bool samplerAddsTraceState)
#else
    public async Task TestMessageSendKindDependsOnWhetherContextIsInjected(bool isSqs, int applicationAttributes, string? traceParent, ActivityKind expectedKind, bool expectedInjected, bool parentHasTraceState, bool samplerAddsTraceState)
#endif
    {
        const string RequestId = "fakerequ-esti-dfak-ereq-uestidfakere";
        var exportedItems = new List<Activity>();
        Dictionary<string, string?> sentAttributes;

        using var parent = parentHasTraceState ? new Activity("parent") { TraceStateString = "key=value" } : null;
        parent?.Start();

        using (Sdk.CreateTracerProviderBuilder()
                   .SetSampler(samplerAddsTraceState ? new TraceStateSampler() : new AlwaysOnSampler())
                   .AddAWSInstrumentation(o => o.SemanticConventionVersion = SemanticConventionVersion.V1_45_0)
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            if (isSqs)
            {
                using var sqs = new AmazonSQSClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
                CustomResponses.SetResponse(sqs, """{ "MessageId": "567910cd-659e-55d4-bc19-f29d9g3b2378" }""", RequestId, "extended-request-id", true);
                var request = new SendMessageRequest
                {
                    QueueUrl = "https://sqs.us-east-1.amazonaws.com/123456789/MyTestQueue",
                    MessageBody = "Hello from OT",
                    MessageAttributes = [],
                };

                for (var i = 0; i < applicationAttributes; i++)
                {
                    request.MessageAttributes[$"application-{i}"] = new() { DataType = "String", StringValue = "value" };
                }

                if (traceParent is not null)
                {
                    request.MessageAttributes["traceparent"] = new() { DataType = "String", StringValue = traceParent };
                }

#if NETFRAMEWORK
                sqs.SendMessage(request);
#else
                await sqs.SendMessageAsync(request, TestContext.Current.CancellationToken);
#endif
                sentAttributes = request.MessageAttributes.ToDictionary(a => a.Key, a => (string?)a.Value.StringValue);
            }
            else
            {
                using var sns = new AmazonSimpleNotificationServiceClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
                CustomResponses.SetResponse(
                    sns,
                    """
                    <PublishResponse xmlns="https://sns.amazonaws.com/doc/2010-03-31/">
                      <PublishResult><MessageId>567910cd-659e-55d4-bc19-f29d9g3b2378</MessageId></PublishResult>
                      <ResponseMetadata><RequestId>fakerequ-esti-dfak-ereq-uestidfakere</RequestId></ResponseMetadata>
                    </PublishResponse>
                    """,
                    RequestId,
                    "extended-request-id",
                    true);
                var request = new Amazon.SimpleNotificationService.Model.PublishRequest
                {
                    TopicArn = "arn:aws:sns:us-east-1:123456789:MyTestTopic",
                    Message = "Hello from OT",
                    MessageAttributes = [],
                };

                for (var i = 0; i < applicationAttributes; i++)
                {
                    request.MessageAttributes[$"application-{i}"] = new() { DataType = "String", StringValue = "value" };
                }

                if (traceParent is not null)
                {
                    request.MessageAttributes["traceparent"] = new() { DataType = "String", StringValue = traceParent };
                }

#if NETFRAMEWORK
                sns.Publish(request);
#else
                await sns.PublishAsync(request, TestContext.Current.CancellationToken);
#endif
                sentAttributes = request.MessageAttributes.ToDictionary(a => a.Key, a => (string?)a.Value.StringValue);
            }
        }

        var activity = Assert.Single(exportedItems, a => a.DisplayName == (isSqs ? "SQS.SendMessage" : "SNS.Publish"));

        // A span is only a producer span if its context becomes the creation context of the message.
        Assert.Equal(expectedKind, activity.Kind);
        Assert.Empty(activity.Links);

        if (expectedInjected)
        {
            Assert.Contains($"-{activity.SpanId.ToHexString()}-", sentAttributes["traceparent"], StringComparison.Ordinal);
        }
        else
        {
            Assert.True(sentAttributes.TryGetValue("traceparent", out var sentTraceParent) || traceParent is null);
            Assert.Equal(traceParent, sentTraceParent);
            Assert.Equal(applicationAttributes + (traceParent is null ? 0 : 1), sentAttributes.Count);
        }
    }

    [Fact]
#if NETFRAMEWORK
    public void TestSQSSendMessageReusedRequestWithoutActivity_ContextNotResent()
#else
    public async Task TestSQSSendMessageReusedRequestWithoutActivity_ContextNotResent()
#endif
    {
        var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddAWSInstrumentation()
            .Build();

        var sqs = new AmazonSQSClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
        CustomResponses.SetResponse(sqs, """{ "MessageId": "567910cd-659e-55d4-bc19-f29d9g3b2378" }""", "fakerequ-esti-dfak-ereq-uestidfakere", "extended", true);

        var request = new SendMessageRequest
        {
            QueueUrl = "https://sqs.us-east-1.amazonaws.com/123456789/MyTestQueue",
            MessageBody = "Hello from OT",
            MessageAttributes = new Dictionary<string, MessageAttributeValue>
            {
                ["Custom"] = new() { StringValue = "Value", DataType = "String" },
            },
        };

#if NETFRAMEWORK
        sqs.SendMessage(request);
#else
        await sqs.SendMessageAsync(request, TestContext.Current.CancellationToken);
#endif

        Assert.Contains("traceparent", request.MessageAttributes.Keys);

        // The client keeps its instrumented pipeline, but there is no longer any current activity.
        tracerProvider.Dispose();
        Assert.Null(Activity.Current);

#if NETFRAMEWORK
        sqs.SendMessage(request);
#else
        await sqs.SendMessageAsync(request, TestContext.Current.CancellationToken);
#endif

        Assert.Single(request.MessageAttributes);
        Assert.Contains("Custom", request.MessageAttributes.Keys);
    }

    [Fact]
#if NETFRAMEWORK
    public void TestSNSPublishReusedRequestWithoutActivity_ContextNotResent()
#else
    public async Task TestSNSPublishReusedRequestWithoutActivity_ContextNotResent()
#endif
    {
        var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddAWSInstrumentation()
            .Build();

        var sns = new AmazonSimpleNotificationServiceClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
        CustomResponses.SetResponse(
            sns,
            """
            <PublishResponse xmlns="https://sns.amazonaws.com/doc/2010-03-31/">
              <PublishResult>
                <MessageId>567910cd-659e-55d4-bc19-f29d9g3b2378</MessageId>
              </PublishResult>
              <ResponseMetadata>
                <RequestId>fakerequ-esti-dfak-ereq-uestidfakere</RequestId>
              </ResponseMetadata>
            </PublishResponse>
            """,
            "fakerequ-esti-dfak-ereq-uestidfakere",
            "extended",
            true);

        var request = new Amazon.SimpleNotificationService.Model.PublishRequest
        {
            TopicArn = "arn:aws:sns:us-east-1:123456789:MyTestTopic",
            Message = "Hello from OT",
            MessageAttributes = new Dictionary<string, Amazon.SimpleNotificationService.Model.MessageAttributeValue>
            {
                ["Custom"] = new() { StringValue = "Value", DataType = "String" },
            },
        };

#if NETFRAMEWORK
        sns.Publish(request);
#else
        await sns.PublishAsync(request, TestContext.Current.CancellationToken);
#endif

        Assert.Contains("traceparent", request.MessageAttributes.Keys);

        // The client keeps its instrumented pipeline, but there is no longer any current activity.
        tracerProvider.Dispose();
        Assert.Null(Activity.Current);

#if NETFRAMEWORK
        sns.Publish(request);
#else
        await sns.PublishAsync(request, TestContext.Current.CancellationToken);
#endif

        Assert.Single(request.MessageAttributes);
        Assert.Contains("Custom", request.MessageAttributes.Keys);
    }

    [Fact]
    public async Task SuppressDownstreamInstrumentation_RestoresSuppressionScope()
    {
        Assert.False(Sdk.SuppressInstrumentation);

        var previousActivity = Activity.Current;
        Activity.Current = null;

        try
        {
            var handler = new AWSTracingPipelineHandler(
                new AWSClientInstrumentationOptions { SuppressDownstreamInstrumentation = true })
            {
                InnerHandler = new SuppressionAssertPipelineHandler(),
            };

            var executionContext = new Amazon.Runtime.Internal.ExecutionContext(
                new TestRequestContext(new SendMessageRequest(), new TestRequest()),
                null);

            handler.InvokeSync(executionContext);
            Assert.False(Sdk.SuppressInstrumentation);

            await handler.InvokeAsync<AmazonWebServiceResponse>(executionContext);
            Assert.False(Sdk.SuppressInstrumentation);
        }
        finally
        {
            Activity.Current = previousActivity;
        }
    }

    [Theory]
    [InlineData(SemanticConventionVersion.V1_28_0, null)]
    [InlineData(SemanticConventionVersion.V1_29_0, null)]
    [InlineData(SemanticConventionVersion.V1_40_0, "arn:aws:states:us-east-1:123456789012:stateMachine:MyStateMachine")]
    [InlineData(SemanticConventionVersion.V1_45_0, "arn:aws:states:us-east-1:123456789012:stateMachine:MyStateMachine")]
    [InlineData(SemanticConventionVersion.Latest, "arn:aws:states:us-east-1:123456789012:stateMachine:MyStateMachine")]
#if NETFRAMEWORK
    public void TestStepFunctionsStartExecutionForSemanticConventionVersion(
        SemanticConventionVersion version,
        string? expectedStateMachineArn)
#else
    public async Task TestStepFunctionsStartExecutionForSemanticConventionVersion(
        SemanticConventionVersion version,
        string? expectedStateMachineArn)
#endif
    {
        var exportedItems = new List<Activity>();
        var requestId = "8e2b6f4a-1c7d-4a3e-b5f9-0d6c2e8a4b71";
        var extendedRequestId = "wzHcyEWfmOGDIE5QOhTAqFDoDWP3y8IUvpNINCwL9N4TEHbUw0/gZJ+VZTmCNCWR7fezEN3eCiQ=";

        using (Sdk.CreateTracerProviderBuilder()
                   .SetSampler(new AlwaysOnSampler())
                   .AddAWSInstrumentation(o => o.SemanticConventionVersion = version)
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            using var sfn = new AmazonStepFunctionsClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
            var dummyResponse = """
                {
                  "executionArn": "arn:aws:states:us-east-1:123456789012:execution:MyStateMachine:MyExecution",
                  "startDate": 1767225600
                }
                """;
            CustomResponses.SetResponse(sfn, dummyResponse, requestId, extendedRequestId, true);
            var request = new StartExecutionRequest
            {
                StateMachineArn = "arn:aws:states:us-east-1:123456789012:stateMachine:MyStateMachine",
                Name = "MyExecution",
                Input = "{}",
            };
#if NETFRAMEWORK
            sfn.StartExecution(request);
#else
            await sfn.StartExecutionAsync(request, TestContext.Current.CancellationToken);
#endif
        }

        var activity = Assert.Single(exportedItems, e => e.DisplayName == "SFN.StartExecution");

        // The Step Functions attributes were added in v1.34.0 of the semantic conventions,
        // so they are only emitted from 1.40.0 onwards.
        Assert.Equal(expectedStateMachineArn, Utils.GetTagValue(activity, "aws.step_functions.state_machine.arn"));
        Assert.Null(Utils.GetTagValue(activity, "aws.step_functions.activity.arn"));
    }

    [Theory]
    [InlineData(SemanticConventionVersion.V1_28_0, null)]
    [InlineData(SemanticConventionVersion.V1_29_0, null)]
    [InlineData(SemanticConventionVersion.V1_40_0, "arn:aws:states:us-east-1:123456789012:activity:MyActivity")]
    [InlineData(SemanticConventionVersion.V1_45_0, "arn:aws:states:us-east-1:123456789012:activity:MyActivity")]
    [InlineData(SemanticConventionVersion.Latest, "arn:aws:states:us-east-1:123456789012:activity:MyActivity")]
#if NETFRAMEWORK
    public void TestStepFunctionsGetActivityTaskForSemanticConventionVersion(
        SemanticConventionVersion version,
        string? expectedActivityArn)
#else
    public async Task TestStepFunctionsGetActivityTaskForSemanticConventionVersion(
        SemanticConventionVersion version,
        string? expectedActivityArn)
#endif
    {
        var exportedItems = new List<Activity>();
        var requestId = "8e2b6f4a-1c7d-4a3e-b5f9-0d6c2e8a4b71";
        var extendedRequestId = "wzHcyEWfmOGDIE5QOhTAqFDoDWP3y8IUvpNINCwL9N4TEHbUw0/gZJ+VZTmCNCWR7fezEN3eCiQ=";

        using (Sdk.CreateTracerProviderBuilder()
                   .SetSampler(new AlwaysOnSampler())
                   .AddAWSInstrumentation(o => o.SemanticConventionVersion = version)
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            using var sfn = new AmazonStepFunctionsClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
            var dummyResponse = """
                {
                  "taskToken": "AAAAKgAAAAIAAAAAAAAAAQ",
                  "input": "{}"
                }
                """;
            CustomResponses.SetResponse(sfn, dummyResponse, requestId, extendedRequestId, true);
            var request = new GetActivityTaskRequest
            {
                ActivityArn = "arn:aws:states:us-east-1:123456789012:activity:MyActivity",
                WorkerName = "MyWorker",
            };
#if NETFRAMEWORK
            sfn.GetActivityTask(request);
#else
            await sfn.GetActivityTaskAsync(request, TestContext.Current.CancellationToken);
#endif
        }

        var activity = Assert.Single(exportedItems, e => e.DisplayName == "SFN.GetActivityTask");

        // The Step Functions attributes were added in v1.34.0 of the semantic conventions,
        // so they are only emitted from 1.40.0 onwards.
        Assert.Equal(expectedActivityArn, Utils.GetTagValue(activity, "aws.step_functions.activity.arn"));
        Assert.Null(Utils.GetTagValue(activity, "aws.step_functions.state_machine.arn"));
    }

    [Fact]
#if NETFRAMEWORK
    public void TestStepFunctionsCreateStateMachineSuccessful()
#else
    public async Task TestStepFunctionsCreateStateMachineSuccessful()
#endif
    {
        var exportedItems = new List<Activity>();
        var requestId = "8e2b6f4a-1c7d-4a3e-b5f9-0d6c2e8a4b71";
        var extendedRequestId = "wzHcyEWfmOGDIE5QOhTAqFDoDWP3y8IUvpNINCwL9N4TEHbUw0/gZJ+VZTmCNCWR7fezEN3eCiQ=";

        using (Sdk.CreateTracerProviderBuilder()
                   .SetSampler(new AlwaysOnSampler())
                   .AddAWSInstrumentation(o => o.SemanticConventionVersion = SemanticConventionVersion.Latest)
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            using var sfn = new AmazonStepFunctionsClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
            var dummyResponse = """
                {
                  "stateMachineArn": "arn:aws:states:us-east-1:123456789012:stateMachine:MyStateMachine",
                  "creationDate": 1767225600
                }
                """;
            CustomResponses.SetResponse(sfn, dummyResponse, requestId, extendedRequestId, true);
            var request = new CreateStateMachineRequest
            {
                Name = "MyStateMachine",
                Definition = """{ "StartAt": "Done", "States": { "Done": { "Type": "Succeed" } } }""",
                RoleArn = "arn:aws:iam::123456789012:role/MyStateMachineRole",
            };
#if NETFRAMEWORK
            sfn.CreateStateMachine(request);
#else
            await sfn.CreateStateMachineAsync(request, TestContext.Current.CancellationToken);
#endif
        }

        var activity = Assert.Single(exportedItems, e => e.DisplayName == "SFN.CreateStateMachine");

        // The state machine ARN is only known once the state machine has been created.
        Assert.Equal(
            "arn:aws:states:us-east-1:123456789012:stateMachine:MyStateMachine",
            Utils.GetTagValue(activity, "aws.step_functions.state_machine.arn"));
    }

    [Fact]
#if NETFRAMEWORK
    public void TestStepFunctionsCreateActivitySuccessful()
#else
    public async Task TestStepFunctionsCreateActivitySuccessful()
#endif
    {
        var exportedItems = new List<Activity>();
        var requestId = "8e2b6f4a-1c7d-4a3e-b5f9-0d6c2e8a4b71";
        var extendedRequestId = "wzHcyEWfmOGDIE5QOhTAqFDoDWP3y8IUvpNINCwL9N4TEHbUw0/gZJ+VZTmCNCWR7fezEN3eCiQ=";

        using (Sdk.CreateTracerProviderBuilder()
                   .SetSampler(new AlwaysOnSampler())
                   .AddAWSInstrumentation(o => o.SemanticConventionVersion = SemanticConventionVersion.Latest)
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            using var sfn = new AmazonStepFunctionsClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
            var dummyResponse = """
                {
                  "activityArn": "arn:aws:states:us-east-1:123456789012:activity:MyActivity",
                  "creationDate": 1767225600
                }
                """;
            CustomResponses.SetResponse(sfn, dummyResponse, requestId, extendedRequestId, true);
            var request = new CreateActivityRequest
            {
                Name = "MyActivity",
            };
#if NETFRAMEWORK
            sfn.CreateActivity(request);
#else
            await sfn.CreateActivityAsync(request, TestContext.Current.CancellationToken);
#endif
        }

        var activity = Assert.Single(exportedItems, e => e.DisplayName == "SFN.CreateActivity");

        // The activity ARN is only known once the activity has been created.
        Assert.Equal(
            "arn:aws:states:us-east-1:123456789012:activity:MyActivity",
            Utils.GetTagValue(activity, "aws.step_functions.activity.arn"));
    }

    [Fact]
#if NETFRAMEWORK
    public void TestStepFunctionsStartSyncExecutionKeepsRequestStateMachineArn()
#else
    public async Task TestStepFunctionsStartSyncExecutionKeepsRequestStateMachineArn()
#endif
    {
        var exportedItems = new List<Activity>();
        var requestId = "8e2b6f4a-1c7d-4a3e-b5f9-0d6c2e8a4b71";
        var extendedRequestId = "wzHcyEWfmOGDIE5QOhTAqFDoDWP3y8IUvpNINCwL9N4TEHbUw0/gZJ+VZTmCNCWR7fezEN3eCiQ=";

        using (Sdk.CreateTracerProviderBuilder()
                   .SetSampler(new AlwaysOnSampler())
                   .AddAWSInstrumentation(o => o.SemanticConventionVersion = SemanticConventionVersion.Latest)
                   .AddInMemoryExporter(exportedItems)
                   .Build())
        {
            using var sfn = new AmazonStepFunctionsClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);

            // stateMachineArn is optional in the StartSyncExecution response.
            var dummyResponse = """
                {
                  "executionArn": "arn:aws:states:us-east-1:123456789012:express:MyStateMachine:MyExecution:1",
                  "status": "SUCCEEDED",
                  "startDate": 1767225600,
                  "stopDate": 1767225601
                }
                """;
            CustomResponses.SetResponse(sfn, dummyResponse, requestId, extendedRequestId, true);
            var request = new StartSyncExecutionRequest
            {
                StateMachineArn = "arn:aws:states:us-east-1:123456789012:stateMachine:MyStateMachine",
                Input = "{}",
            };
#if NETFRAMEWORK
            sfn.StartSyncExecution(request);
#else
            await sfn.StartSyncExecutionAsync(request, TestContext.Current.CancellationToken);
#endif
        }

        var activity = Assert.Single(exportedItems, e => e.DisplayName == "SFN.StartSyncExecution");

        // A response that omits the ARN must not remove the one taken from the request.
        Assert.Equal(
            "arn:aws:states:us-east-1:123456789012:stateMachine:MyStateMachine",
            Utils.GetTagValue(activity, "aws.step_functions.state_machine.arn"));
    }

    public void Dispose() =>
        RuntimePipelineCustomizerRegistry.Instance.Deregister(AWS.Implementation.AWSTracingPipelineCustomizer.UniqueName);

    // Sends one batch request sendCount times, each entry with the given attributes (none if null), keyed with
    // the given comparer, and a body of the given size in bytes, if any. beforeSend runs once the request is built.
    // Returns the send spans and each entry's attributes as sent by the last send.
#if NETFRAMEWORK
    private static (List<Activity> Sends, List<Dictionary<string, string>> Entries) SendBatch(
#else
    private static async Task<(List<Activity> Sends, List<Dictionary<string, string>> Entries)> SendBatchAsync(
#endif
        bool isSqs,
        SemanticConventionVersion version,
        IReadOnlyList<Dictionary<string, string>?> entries,
        int sendCount = 1,
        int[]? bodySizes = null,
        Sampler? sampler = null,
        BaseProcessor<Activity>? processor = null,
        IEqualityComparer<string>? attributeComparer = null,
        Action? beforeSend = null)
    {
        const string RequestId = "fakerequ-esti-dfak-ereq-uestidfakere";
        var exportedItems = new List<Activity>();
        List<Dictionary<string, string>> sentEntries = [];

        var tracerProviderBuilder = Sdk.CreateTracerProviderBuilder()
            .SetSampler(sampler ?? new AlwaysOnSampler())
            .AddAWSInstrumentation(o => o.SemanticConventionVersion = version)
            .AddInMemoryExporter(exportedItems);
        if (processor != null)
        {
            tracerProviderBuilder.AddProcessor(processor);
        }

        using (tracerProviderBuilder.Build())
        {
            if (isSqs)
            {
                using var sqs = new AmazonSQSClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast1);
                var applicationAttributes = entries
                    .Select(e => e?.ToDictionary(
                        a => a.Key,
                        a => new MessageAttributeValue { DataType = "String", StringValue = a.Value },
                        attributeComparer))
                    .ToList();
                var request = new SendMessageBatchRequest
                {
                    QueueUrl = "https://sqs.us-east-1.amazonaws.com/123456789/MyTestQueue",
                    Entries = applicationAttributes
                        .Select((attributes, i) => new SendMessageBatchRequestEntry
                        {
                            Id = $"{i}",
                            MessageBody = bodySizes is null ? "Hello" : new string('a', bodySizes[i]),
                            MessageAttributes = attributes,
                        })
                        .ToList(),
                };

                CustomResponses.SetResponse(sqs, httpRequest =>
                {
                    sentEntries = ((SendMessageBatchRequest)httpRequest.SentRequest!).Entries
                        .Select(e => e.MessageAttributes?.ToDictionary(a => a.Key, a => a.Value.StringValue) ?? [])
                        .ToList();
                    return CustomResponses.Create(
                        """{ "Successful": [], "Failed": [] }""",
                        RequestId,
                        "extended-request-id",
                        true)(httpRequest);
                });

                beforeSend?.Invoke();
                for (var i = 0; i < sendCount; i++)
                {
#if NETFRAMEWORK
                    sqs.SendMessageBatch(request);
#else
                    await sqs.SendMessageBatchAsync(request, TestContext.Current.CancellationToken);
#endif
                }

                // The application's own dictionaries keep their contents.
                Assert.Equal(entries.Select(e => e?.Count), applicationAttributes.Select(a => a?.Count));
            }
            else
            {
                using var sns = new AmazonSimpleNotificationServiceClient(
                    new AnonymousAWSCredentials(),
                    RegionEndpoint.USEast1);
                var applicationAttributes = entries
                    .Select(e => e?.ToDictionary(
                        a => a.Key,
                        a => new Amazon.SimpleNotificationService.Model.MessageAttributeValue
                        {
                            DataType = "String",
                            StringValue = a.Value,
                        },
                        attributeComparer))
                    .ToList();
                var request = new Amazon.SimpleNotificationService.Model.PublishBatchRequest
                {
                    TopicArn = "arn:aws:sns:us-east-1:123456789:MyTestTopic",
                    PublishBatchRequestEntries = applicationAttributes
                        .Select((attributes, i) => new Amazon.SimpleNotificationService.Model.PublishBatchRequestEntry
                        {
                            Id = $"{i}",
                            Message = bodySizes is null ? "Hello" : new string('a', bodySizes[i]),
                            MessageAttributes = attributes,
                        })
                        .ToList(),
                };

                CustomResponses.SetResponse(sns, httpRequest =>
                {
                    sentEntries = ((Amazon.SimpleNotificationService.Model.PublishBatchRequest)httpRequest.SentRequest!)
                        .PublishBatchRequestEntries
                        .Select(e => e.MessageAttributes?.ToDictionary(a => a.Key, a => a.Value.StringValue) ?? [])
                        .ToList();
                    return CustomResponses.Create(
                        """
                        <PublishBatchResponse xmlns="https://sns.amazonaws.com/doc/2010-03-31/">
                          <PublishBatchResult><Successful /><Failed /></PublishBatchResult>
                          <ResponseMetadata>
                            <RequestId>fakerequ-esti-dfak-ereq-uestidfakere</RequestId>
                          </ResponseMetadata>
                        </PublishBatchResponse>
                        """,
                        RequestId,
                        "extended-request-id",
                        true)(httpRequest);
                });

                beforeSend?.Invoke();
                for (var i = 0; i < sendCount; i++)
                {
#if NETFRAMEWORK
                    sns.PublishBatch(request);
#else
                    await sns.PublishBatchAsync(request, TestContext.Current.CancellationToken);
#endif
                }

                // The application's own dictionaries keep their contents.
                Assert.Equal(entries.Select(e => e?.Count), applicationAttributes.Select(a => a?.Count));
            }
        }

        var sends = exportedItems
            .Where(a => a.DisplayName == (isSqs ? "SQS.SendMessageBatch" : "SNS.PublishBatch"))
            .ToList();
        return (sends, sentEntries);
    }

    private void ValidateAWSActivity(Activity aws_activity, Activity parent, ActivityKind expectedKind = ActivityKind.Client)
    {
        Assert.Equal(parent.SpanId, aws_activity.ParentSpanId);
        Assert.Equal(expectedKind, aws_activity.Kind);
        Assert.NotNull(aws_activity.Source.Version);
        Assert.NotEmpty(aws_activity.Source.Version);
        Assert.StartsWith("https://opentelemetry.io/schemas/", aws_activity.Source.TelemetrySchemaUrl);
    }

    private void ValidateDynamoActivityTags(Activity ddb_activity)
    {
        Assert.Equal("DynamoDB.Scan", ddb_activity.DisplayName);
        Assert.Equal(ExpectedDynamoTableNames, Utils.GetTagValue(ddb_activity, "aws.dynamodb.table_names"));
        Assert.Equal("dynamodb", Utils.GetTagValue(ddb_activity, "db.system"));
        Assert.Equal("aws-api", Utils.GetTagValue(ddb_activity, "rpc.system.name"));
        Assert.Equal("DynamoDB", Utils.GetTagValue(ddb_activity, "rpc.service"));
        Assert.Equal("Scan", Utils.GetTagValue(ddb_activity, "rpc.method"));
        Assert.Equal("us-east-1", Utils.GetTagValue(ddb_activity, "cloud.region"));
    }

    private void ValidateSqsActivityTags(Activity sqs_activity)
    {
        Assert.Equal("SQS.SendMessage", sqs_activity.DisplayName);
        Assert.Equal("https://sqs.us-east-1.amazonaws.com/123456789/MyTestQueue", Utils.GetTagValue(sqs_activity, "aws.sqs.queue.url"));
        Assert.Equal("aws-api", Utils.GetTagValue(sqs_activity, "rpc.system.name"));
        Assert.Equal("SQS", Utils.GetTagValue(sqs_activity, "rpc.service"));
        Assert.Equal("SendMessage", Utils.GetTagValue(sqs_activity, "rpc.method"));
        Assert.Equal("us-east-1", Utils.GetTagValue(sqs_activity, "cloud.region"));
        Assert.Equal("MyTestQueue", Utils.GetTagValue(sqs_activity, "messaging.destination.name"));
        Assert.Equal("567910cd-659e-55d4-bc19-f29d9g3b2378", Utils.GetTagValue(sqs_activity, "messaging.message.id"));
        Assert.Equal("SendMessage", Utils.GetTagValue(sqs_activity, "messaging.operation.name"));
        Assert.Equal("send", Utils.GetTagValue(sqs_activity, "messaging.operation.type"));
        Assert.Equal("sqs.us-east-1.amazonaws.com", Utils.GetTagValue(sqs_activity, "server.address"));
        Assert.Equal("aws.sqs", Utils.GetTagValue(sqs_activity, "messaging.system.name"));
    }

    private void ValidateSnsActivityTags(Activity sns_activity)
    {
        Assert.Equal("SNS.Publish", sns_activity.DisplayName);
        Assert.Equal("arn:aws:sns:us-east-1:123456789:MyTestTopic", Utils.GetTagValue(sns_activity, "aws.sns.topic.arn"));
        Assert.Equal("aws-api", Utils.GetTagValue(sns_activity, "rpc.system.name"));
        Assert.Equal("SNS", Utils.GetTagValue(sns_activity, "rpc.service"));
        Assert.Equal("Publish", Utils.GetTagValue(sns_activity, "rpc.method"));
        Assert.Equal("MyTestTopic", Utils.GetTagValue(sns_activity, "messaging.destination.name"));
        Assert.Equal("567910cd-659e-55d4-bc19-f29d9g3b2378", Utils.GetTagValue(sns_activity, "messaging.message.id"));
        Assert.Equal("Publish", Utils.GetTagValue(sns_activity, "messaging.operation.name"));
        Assert.Equal("send", Utils.GetTagValue(sns_activity, "messaging.operation.type"));
        Assert.Equal("aws.sns", Utils.GetTagValue(sns_activity, "messaging.system.name"));
    }

    private void ValidateBedrockActivityTags(Activity bedrock_activity)
    {
        Assert.Equal("Bedrock.GetGuardrail", bedrock_activity.DisplayName);
        Assert.Equal("123456789", Utils.GetTagValue(bedrock_activity, "aws.bedrock.guardrail.id"));
        Assert.Equal("aws-api", Utils.GetTagValue(bedrock_activity, "rpc.system.name"));
        Assert.Equal("Bedrock", Utils.GetTagValue(bedrock_activity, "rpc.service"));
        Assert.Equal("GetGuardrail", Utils.GetTagValue(bedrock_activity, "rpc.method"));
        Assert.Equal("us-east-1", Utils.GetTagValue(bedrock_activity, "cloud.region"));
    }

    private void ValidateBedrockRuntimeActivityTags(Activity bedrock_activity)
    {
        Assert.Equal("Bedrock Runtime.InvokeModel", bedrock_activity.DisplayName);
        Assert.Equal("amazon.titan-text-express-v1", Utils.GetTagValue(bedrock_activity, "gen_ai.request.model"));
        Assert.Equal("aws.bedrock", Utils.GetTagValue(bedrock_activity, "gen_ai.system"));
        Assert.Equal("aws-api", Utils.GetTagValue(bedrock_activity, "rpc.system.name"));
        Assert.Equal("Bedrock Runtime", Utils.GetTagValue(bedrock_activity, "rpc.service"));
        Assert.Equal("InvokeModel", Utils.GetTagValue(bedrock_activity, "rpc.method"));
        Assert.Equal("us-east-1", Utils.GetTagValue(bedrock_activity, "cloud.region"));
    }

    private void ValidateBedrockAgentAgentOpsActivityTags(Activity bedrock_activity)
    {
        Assert.Equal("Bedrock Agent.GetAgent", bedrock_activity.DisplayName);
        Assert.Equal("1234567890", Utils.GetTagValue(bedrock_activity, "aws.bedrock.agent.id"));
        Assert.Equal("aws-api", Utils.GetTagValue(bedrock_activity, "rpc.system.name"));
        Assert.Equal("Bedrock Agent", Utils.GetTagValue(bedrock_activity, "rpc.service"));
        Assert.Equal("GetAgent", Utils.GetTagValue(bedrock_activity, "rpc.method"));
        Assert.Equal("us-east-1", Utils.GetTagValue(bedrock_activity, "cloud.region"));
    }

    private void ValidateBedrockAgentKnowledgeBaseOpsActivityTags(Activity bedrock_activity)
    {
        Assert.Equal("Bedrock Agent.GetKnowledgeBase", bedrock_activity.DisplayName);
        Assert.Equal("1234567890", Utils.GetTagValue(bedrock_activity, "aws.bedrock.knowledge_base.id"));
        Assert.Equal("aws-api", Utils.GetTagValue(bedrock_activity, "rpc.system.name"));
        Assert.Equal("Bedrock Agent", Utils.GetTagValue(bedrock_activity, "rpc.service"));
        Assert.Equal("GetKnowledgeBase", Utils.GetTagValue(bedrock_activity, "rpc.method"));
        Assert.Equal("us-east-1", Utils.GetTagValue(bedrock_activity, "cloud.region"));
    }

    private void ValidateBedrockAgentDataSourceOpsActivityTags(Activity bedrock_activity)
    {
        Assert.Equal("Bedrock Agent.GetDataSource", bedrock_activity.DisplayName);
        Assert.Equal("1234567890", Utils.GetTagValue(bedrock_activity, "aws.bedrock.data_source.id"));
        Assert.Equal("aws-api", Utils.GetTagValue(bedrock_activity, "rpc.system.name"));
        Assert.Equal("Bedrock Agent", Utils.GetTagValue(bedrock_activity, "rpc.service"));
        Assert.Equal("GetDataSource", Utils.GetTagValue(bedrock_activity, "rpc.method"));
        Assert.Equal("us-east-1", Utils.GetTagValue(bedrock_activity, "cloud.region"));
    }

    private void ValidateBedrockAgentRuntimeAgentOpsActivityTags(Activity bedrock_activity)
    {
        Assert.Equal("Bedrock Agent Runtime.InvokeAgent", bedrock_activity.DisplayName);
        Assert.Equal("123456789", Utils.GetTagValue(bedrock_activity, "aws.bedrock.agent.id"));
        Assert.Equal("aws-api", Utils.GetTagValue(bedrock_activity, "rpc.system.name"));
        Assert.Equal("Bedrock Agent Runtime", Utils.GetTagValue(bedrock_activity, "rpc.service"));
        Assert.Equal("InvokeAgent", Utils.GetTagValue(bedrock_activity, "rpc.method"));
        Assert.Equal("us-east-1", Utils.GetTagValue(bedrock_activity, "cloud.region"));
    }

    private void ValidateBedrockAgentRuntimeKnowledgeBaseOpsActivityTags(Activity bedrock_activity)
    {
        Assert.Equal("Bedrock Agent Runtime.Retrieve", bedrock_activity.DisplayName);
        Assert.Equal("1234567890", Utils.GetTagValue(bedrock_activity, "aws.bedrock.knowledge_base.id"));
        Assert.Equal("aws-api", Utils.GetTagValue(bedrock_activity, "rpc.system.name"));
        Assert.Equal("Bedrock Agent Runtime", Utils.GetTagValue(bedrock_activity, "rpc.service"));
        Assert.Equal("Retrieve", Utils.GetTagValue(bedrock_activity, "rpc.method"));
        Assert.Equal("us-east-1", Utils.GetTagValue(bedrock_activity, "cloud.region"));
    }

    private void ValidateS3ActivityTags(Activity s3_activity)
    {
        Assert.Equal("S3.PutObject", s3_activity.DisplayName);
        Assert.Equal("my-test-bucket", Utils.GetTagValue(s3_activity, "aws.s3.bucket"));
        Assert.Equal("test-key", Utils.GetTagValue(s3_activity, "aws.s3.key"));
        Assert.Equal("aws-api", Utils.GetTagValue(s3_activity, "rpc.system"));
        Assert.Equal("S3", Utils.GetTagValue(s3_activity, "rpc.service"));
        Assert.Equal("PutObject", Utils.GetTagValue(s3_activity, "rpc.method"));
    }

    private sealed class SuppressionAssertPipelineHandler : PipelineHandler
    {
        public override void InvokeSync(IExecutionContext executionContext) =>
            Assert.True(Sdk.SuppressInstrumentation);

        public override Task<T> InvokeAsync<T>(IExecutionContext executionContext)
        {
            Assert.True(Sdk.SuppressInstrumentation);
            return Task.FromResult(default(T)!);
        }
    }

    // Mimics samplers, such as consistent probability samplers, that add to the trace state of the span.
    private sealed class TraceStateSampler : Sampler
    {
        public override SamplingResult ShouldSample(in SamplingParameters samplingParameters)
            => new(SamplingDecision.RecordAndSample, attributes: null, traceStateString: "ot=th:0");
    }

    // Adds baggage when a span starts, after the messages have been checked for room for the injected attributes.
    private sealed class BaggageProcessor : BaseProcessor<Activity>
    {
        public override void OnStart(Activity data) => Baggage.SetBaggage("processor", "value");
    }
}

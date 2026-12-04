// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using Amazon.Lambda.SNSEvents;
using Amazon.Lambda.SQSEvents;
using OpenTelemetry.Instrumentation.AWSLambda.Implementation;
using OpenTelemetry.Trace;
using static Amazon.Lambda.SQSEvents.SQSEvent;

namespace OpenTelemetry.Instrumentation.AWSLambda.Tests.Implementation;

[Collection("TracerProviderDependent")]
public class AWSMessagingUtilsTests : IDisposable
{
    private const string TraceId = "0af7651916cd43dd8448eb211c80319c";
    private const string SpanId1 = "b9c7c989f97918e1";
    private const string SpanId2 = "b9c7c989f97918e2";

    private readonly TracerProvider? tracerProvider;

    public AWSMessagingUtilsTests()
    {
        this.tracerProvider = Sdk.CreateTracerProviderBuilder()
            .Build();
    }

    public void Dispose()
    {
        this.tracerProvider?.Dispose();
    }

    [Fact]
    public void ExtractParentContext_SetParentFromMessageBatchIsDisabled_ParentIsNotSet()
    {
        AWSMessagingUtils.SetParentFromMessageBatch = false;
        var sqsEvent = CreateSqsEventWithMessages([SpanId1, SpanId2]);

        (var parentContext, var links) = AWSMessagingUtils.ExtractParentContext(sqsEvent);

        Assert.Equal(default, parentContext);
        Assert.Equal(2, links!.Count());
    }

    [Fact]
    public void ExtractParentContext_SetParentFromMessageBatchIsEnabled_ParentIsSetFromLastMessage()
    {
        AWSMessagingUtils.SetParentFromMessageBatch = true;
        var sqsEvent = CreateSqsEventWithMessages([SpanId1, SpanId2]);

        (var parentContext, var links) = AWSMessagingUtils.ExtractParentContext(sqsEvent);

        Assert.NotEqual(default, parentContext);
        Assert.Equal(SpanId2, parentContext.ActivityContext.SpanId.ToHexString());
        Assert.Equal(2, links?.Count());
    }

    [Fact]
    public void ExtractParentContext_SetParentFromMessageBatchIsEnabled_ParentIsSetFromSnsMessage()
    {
        AWSMessagingUtils.SetParentFromMessageBatch = true;
        var sqsEvent = new SQSEvent
        {
            Records =
            [
                new SQSMessage
                {
                    MessageAttributes = [],

#pragma warning disable format // dotnet-format butchers the raw string & all following code (use dotnet format instead?)
                    Body = /*lang=json,strict*/ """
                    {
                      "Type" : "Notification",
                      "MessageId" : "f91f7f8e-77cc-51e7-ad08-231055044066",
                      "TopicArn" : "arn:aws:sqs:us-east-1:123456789012:foo-bar-test-queue",
                      "Subject" : "testsub",
                      "Message" : "{\"This JSON string\": \"is in the SNS body\"}",
                      "Timestamp" : "2023-03-29T11:27:04.056Z",
                      "SignatureVersion" : "1",
                      "Signature" : "base64string/redacted",
                      "SigningCertURL" : "https://sns.us-east-1.amazonaws.com/SimpleNotificationService-1234567abc123def1234567890123467.pem",
                      "UnsubscribeURL" : "https://sns.us-east-1.amazonaws.com/?Action=Unsubscribe&SubscriptionArn=arn:aws:sqs:us-east-1:123456789012:foo-bar-test-queue:123abcde-1234-1abc-1234-123456abcdef",
                      "MessageAttributes" : {
                        "traceparent" : {"Type":"String","Value":"00-0af7651916cd43dd8448eb211c80319c-b9c7c989f97918e1-00"}
                      }
                    }
                    """,
                },
            ],
        };

        (var parentContext, var links) = AWSMessagingUtils.ExtractParentContext(sqsEvent);

        Assert.NotEqual(default, parentContext);
        Assert.Equal(SpanId1, parentContext.ActivityContext.SpanId.ToHexString());
        Assert.Single(links!);
    }

    [Fact]
    public void ExtractParentContext_SetParentFromMessageBatchIsEnabled_BaggageIsSetFromSingleMessage()
    {
        AWSMessagingUtils.SetParentFromMessageBatch = true;
        var sqsEvent = CreateSqsEventWithMessages([SpanId1], ["tenant=first"]);

        (var parentContext, var links) = AWSMessagingUtils.ExtractParentContext(sqsEvent);

        Assert.Equal(SpanId1, parentContext.ActivityContext.SpanId.ToHexString());
        Assert.Equal("first", parentContext.Baggage.GetBaggage("tenant"));
        Assert.Single(links!);
    }

    [Theory]
    [InlineData("tenant=same", "tenant=same")]
    [InlineData("tenant=same,region=west", "tenant=same,region=west")]
    [InlineData("tenant=same,region=west", "region=west,tenant=same")]
    public void ExtractParentContext_SetParentFromMessageBatchIsEnabled_BaggageIsSetWhenAllMessagesCarryTheSame(string first, string last)
    {
        AWSMessagingUtils.SetParentFromMessageBatch = true;
        var sqsEvent = CreateSqsEventWithMessages([SpanId1, SpanId2], [first, last]);

        (var parentContext, var links) = AWSMessagingUtils.ExtractParentContext(sqsEvent);

        Assert.Equal(SpanId2, parentContext.ActivityContext.SpanId.ToHexString());
        Assert.Equal("same", parentContext.Baggage.GetBaggage("tenant"));
        Assert.Equal(2, links?.Count());
    }

    [Theory]
    [InlineData("tenant=first", "tenant=last")]
    [InlineData(null, "tenant=last")]
    [InlineData("tenant=last,other=value", "tenant=last")]
    public void ExtractParentContext_SetParentFromMessageBatchIsEnabled_BaggageIsNotSetWhenMessagesCarryDifferent(string? first, string last)
    {
        AWSMessagingUtils.SetParentFromMessageBatch = true;
        var sqsEvent = CreateSqsEventWithMessages([SpanId1, SpanId2], [first, last]);

        (var parentContext, var links) = AWSMessagingUtils.ExtractParentContext(sqsEvent);

        Assert.Equal(SpanId2, parentContext.ActivityContext.SpanId.ToHexString());
        Assert.Equal(0, parentContext.Baggage.Count);
        Assert.Equal(2, links?.Count());
    }

    [Fact]
    public void ExtractParentContext_SnsEvent_BaggageIsSetFromSingleRecord()
    {
        var snsEvent = CreateSnsEventWithRecords([SpanId1], ["tenant=first"]);

        var parentContext = AWSMessagingUtils.ExtractParentContext(snsEvent);

        Assert.Equal(SpanId1, parentContext.ActivityContext.SpanId.ToHexString());
        Assert.Equal("first", parentContext.Baggage.GetBaggage("tenant"));
    }

    [Fact]
    public void ExtractParentContext_SnsEvent_BaggageIsNotSetFromOneOfSeveralRecords()
    {
        var snsEvent = CreateSnsEventWithRecords([SpanId1, SpanId2], ["tenant=first", "tenant=last"]);

        var parentContext = AWSMessagingUtils.ExtractParentContext(snsEvent);

        Assert.Equal(SpanId2, parentContext.ActivityContext.SpanId.ToHexString());
        Assert.Equal(0, parentContext.Baggage.Count);
    }

    private static SQSEvent CreateSqsEventWithMessages(string[] spans, string?[]? baggage = null)
    {
        var @event = new SQSEvent { Records = [] };
        for (var i = 0; i < spans.Length; i++)
        {
            var message = new SQSMessage { MessageAttributes = [] };
            message.MessageAttributes.Add("traceparent", new MessageAttribute { StringValue = $"00-{TraceId}-{spans[i]}-01" });
            message.MessageAttributes.Add("tracestate", new MessageAttribute { StringValue = $"k1=v1,k2=v2" });
            if (baggage?[i] != null)
            {
                message.MessageAttributes.Add("baggage", new MessageAttribute { StringValue = baggage[i] });
            }

            @event.Records.Add(message);
        }

        return @event;
    }

    private static SNSEvent CreateSnsEventWithRecords(string[] spans, string[] baggage)
    {
        var @event = new SNSEvent { Records = [] };
        for (var i = 0; i < spans.Length; i++)
        {
            var message = new SNSEvent.SNSMessage
            {
                MessageAttributes = new Dictionary<string, SNSEvent.MessageAttribute>
                {
                    ["traceparent"] = new() { Type = "String", Value = $"00-{TraceId}-{spans[i]}-01" },
                    ["baggage"] = new() { Type = "String", Value = baggage[i] },
                },
            };
            @event.Records.Add(new SNSEvent.SNSRecord { Sns = message });
        }

        return @event;
    }
}

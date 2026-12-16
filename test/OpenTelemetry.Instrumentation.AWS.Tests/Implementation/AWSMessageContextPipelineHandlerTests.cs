// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using Amazon.Runtime;
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Instrumentation.AWS.Implementation;
using OpenTelemetry.Instrumentation.AWS.Tests.Tools;
using OpenTelemetry.Trace;
using SNS = Amazon.SimpleNotificationService.Model;
using SQS = Amazon.SQS.Model;

namespace OpenTelemetry.Instrumentation.AWS.Tests.Implementation;

[Collection(nameof(AWSMessageContextPipelineHandlerTests))]
[CollectionDefinition(nameof(AWSMessageContextPipelineHandlerTests), DisableParallelization = true)]
public class AWSMessageContextPipelineHandlerTests
{
    private const string TraceParent = "00-5759e988bd862e3fe1be46a994272793-53995c3f42cd8ad8-01";
    private const string TraceState = "key=value";

    static AWSMessageContextPipelineHandlerTests()
    {
        // The SDK configures the default propagator that is used to extract the context,
        // which is always the case when the instrumentation is in use.
        _ = Sdk.SuppressInstrumentation;
    }

    [Theory]
    [InlineData(SemanticConventionVersion.V1_28_0, false)]
    [InlineData(SemanticConventionVersion.V1_29_0, false)]
    [InlineData(SemanticConventionVersion.V1_40_0, false)]
    [InlineData(SemanticConventionVersion.V1_45_0, true)]
    [InlineData(SemanticConventionVersion.Latest, true)]
    public void UsesProducerSpansForMessageSend_ReturnsExpectedValue(SemanticConventionVersion version, bool expected)
        => Assert.Equal(expected, AWSServiceHelper.UsesProducerSpansForMessageSend(version));

    [Fact]
    public void ExtractCreationContext_SqsAttributesSuppliedByApplication_ReturnsContext()
    {
        var request = new SQS.SendMessageRequest
        {
            MessageAttributes = new Dictionary<string, SQS.MessageAttributeValue>
            {
                ["traceparent"] = new() { DataType = "String", StringValue = TraceParent },
                ["tracestate"] = new() { DataType = "String", StringValue = TraceState },
            },
        };

        var context = AWSMessageContextPipelineHandler.ExtractCreationContext(request.MessageAttributes);

        Assert.True(ActivityContext.TryParse(TraceParent, TraceState, isRemote: true, out var expected));
        Assert.Equal(expected, context);
    }

    [Fact]
    public void ExtractCreationContext_SnsAttributesSuppliedByApplication_ReturnsContext()
    {
        var request = new SNS.PublishRequest
        {
            MessageAttributes = new Dictionary<string, SNS.MessageAttributeValue>
            {
                ["traceparent"] = new() { DataType = "String", StringValue = TraceParent },
                ["tracestate"] = new() { DataType = "String", StringValue = TraceState },
            },
        };

        var context = AWSMessageContextPipelineHandler.ExtractCreationContext(request.MessageAttributes);

        Assert.True(ActivityContext.TryParse(TraceParent, TraceState, isRemote: true, out var expected));
        Assert.Equal(expected, context);
    }

    [Fact]
    public void ExtractCreationContext_SqsNullAttributeValues_ReturnsDefault()
    {
        var request = new SQS.SendMessageRequest
        {
            MessageAttributes = new Dictionary<string, SQS.MessageAttributeValue>
            {
                ["traceparent"] = null!,
                ["tracestate"] = new() { DataType = "String", StringValue = null },
            },
        };

        Assert.Equal(default, AWSMessageContextPipelineHandler.ExtractCreationContext(request.MessageAttributes));
    }

    [Fact]
    public void ExtractCreationContext_SnsNullAttributeValues_ReturnsDefault()
    {
        var request = new SNS.PublishRequest
        {
            MessageAttributes = new Dictionary<string, SNS.MessageAttributeValue>
            {
                ["traceparent"] = null!,
                ["tracestate"] = new() { DataType = "String", StringValue = null },
            },
        };

        Assert.Equal(default, AWSMessageContextPipelineHandler.ExtractCreationContext(request.MessageAttributes));
    }

    [Fact]
    public void ExtractCreationContext_NoAttributes_ReturnsDefault()
    {
        Dictionary<string, SQS.MessageAttributeValue>? attributes = null;
        Assert.Equal(default, AWSMessageContextPipelineHandler.ExtractCreationContext(attributes));
    }

    [Theory]
    [InlineData(true, 0, false, true)]
    [InlineData(false, 0, false, true)]
    [InlineData(true, 8, false, true)] // 8 + traceparent + room for tracestate = 10
    [InlineData(false, 8, false, true)]
    [InlineData(true, 9, false, false)] // 9 + traceparent + room for tracestate = 11
    [InlineData(false, 9, false, false)]
    [InlineData(true, 10, false, false)]
    [InlineData(false, 10, false, false)]
    [InlineData(true, 7, true, true)] // 7 + traceparent + baggage + room for tracestate = 10
    [InlineData(false, 7, true, true)]
    [InlineData(true, 8, true, false)] // 8 + traceparent + baggage + room for tracestate = 11
    [InlineData(false, 8, true, false)]
    public void TryGetSendContext_NoApplicationContext_CanInjectDependsOnAttributes(bool isSqs, int attributes, bool hasBaggage, bool expected)
    {
        var previousBaggage = Baggage.Current;

        try
        {
            if (hasBaggage)
            {
                Baggage.Current = Baggage.Create(new Dictionary<string, string> { ["key"] = "value" });
            }

            var request = CreateRequest(isSqs, Enumerable.Range(0, attributes).ToDictionary(i => $"application-{i}", _ => "value"));

            Assert.True(AWSMessageContextPipelineHandler.TryGetSendContext(request, out var sendContext));
            Assert.Empty(sendContext.CreationContexts);
            Assert.Equal(expected, sendContext.CanInjectContext);
        }
        finally
        {
            Baggage.Current = previousBaggage;
        }
    }

    [Theory]
    [InlineData(true, 0, null, true)]
    [InlineData(false, 0, null, true)]
    [InlineData(true, 8, null, true)] // 8 + traceparent + tracestate = 10
    [InlineData(false, 8, null, true)]
    [InlineData(true, 9, null, false)] // 9 + traceparent + tracestate = 11
    [InlineData(false, 9, null, false)]
    [InlineData(true, 0, "tracestate", false)] // The application's own tracestate would be replaced
    [InlineData(false, 0, "tracestate", false)]
    public void TryGetSendContext_ParentWithTraceState_TraceStateIsInjected(bool isSqs, int attributes, string? additionalAttribute, bool expected)
    {
        using var parent = new Activity("parent");
        parent.TraceStateString = TraceState;
        parent.Start();

        try
        {
            var values = Enumerable.Range(0, attributes).ToDictionary(i => $"application-{i}", _ => "value");

            if (additionalAttribute is not null)
            {
                values[additionalAttribute] = "value";
            }

            Assert.True(AWSMessageContextPipelineHandler.TryGetSendContext(CreateRequest(isSqs, values), out var sendContext));
            Assert.Empty(sendContext.CreationContexts);
            Assert.Equal(expected, sendContext.CanInjectContext);
        }
        finally
        {
            parent.Stop();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TryGetSendContext_NoMessageAttributes_CanInjectContext(bool isSqs)
    {
        Assert.True(AWSMessageContextPipelineHandler.TryGetSendContext(CreateRequest(isSqs, null), out var sendContext));
        Assert.Empty(sendContext.CreationContexts);
        Assert.True(sendContext.CanInjectContext);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TryGetSendContext_ApplicationContext_IsCreationContextAndNotInjected(bool isSqs)
    {
        var request = CreateRequest(isSqs, new Dictionary<string, string> { ["traceparent"] = TraceParent, ["tracestate"] = TraceState });

        Assert.True(AWSMessageContextPipelineHandler.TryGetSendContext(request, out var sendContext));
        Assert.True(ActivityContext.TryParse(TraceParent, TraceState, isRemote: true, out var expected));
        Assert.Equal(expected, Assert.Single(sendContext.CreationContexts));
        Assert.False(sendContext.CanInjectContext);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TryGetSendContext_MalformedApplicationContext_NotACreationContextAndNotInjected(bool isSqs)
    {
        // The context cannot be injected as the application's attribute would be replaced, so the span is not the creation context.
        var request = CreateRequest(isSqs, new Dictionary<string, string> { ["traceparent"] = "not-a-traceparent" });

        Assert.True(AWSMessageContextPipelineHandler.TryGetSendContext(request, out var sendContext));
        Assert.Empty(sendContext.CreationContexts);
        Assert.False(sendContext.CanInjectContext);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TryGetSendContext_ContextInjectedByEarlierSend_IsNotCreationContextAndCanBeReplaced(bool isSqs)
    {
        var request = CreateRequest(isSqs, null);
        var propagated = new Dictionary<string, string> { ["traceparent"] = TraceParent, ["tracestate"] = TraceState };

        if (isSqs)
        {
            SqsRequestContextHelper.AddAttributes(new TestRequestContext(request, new TestRequest()), propagated);
        }
        else
        {
            SnsRequestContextHelper.AddAttributes(new TestRequestContext(request, new TestRequest()), propagated);
        }

        Assert.True(AWSMessageContextPipelineHandler.TryGetSendContext(request, out var sendContext));
        Assert.Empty(sendContext.CreationContexts);
        Assert.True(sendContext.CanInjectContext);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TryGetSendContext_FailureWhileInspectingAttributes_DoesNotThrowAndCannotInject(bool isSqs)
    {
        var comparer = new FailingComparer();

        AmazonWebServiceRequest request;

        if (isSqs)
        {
            request = new SQS.SendMessageRequest
            {
                MessageAttributes = new Dictionary<string, SQS.MessageAttributeValue>(comparer)
                {
                    ["application"] = new() { DataType = "String", StringValue = "value" },
                },
            };
        }
        else
        {
            request = new SNS.PublishRequest
            {
                MessageAttributes = new Dictionary<string, SNS.MessageAttributeValue>(comparer)
                {
                    ["application"] = new() { DataType = "String", StringValue = "value" },
                },
            };
        }

        comparer.Fail = true;

        Assert.True(AWSMessageContextPipelineHandler.TryGetSendContext(request, out var sendContext));
        Assert.Empty(sendContext.CreationContexts);
        Assert.False(sendContext.CanInjectContext);

        // The span is a client span, so the message does not take its context.
        Assert.NotNull(sendContext.CanInjectMessages);
        Assert.DoesNotContain(true, sendContext.CanInjectMessages);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TryGetSendContext_FailureWhileInspectingBatch_NoEntryTakesContext(bool isSqs)
    {
        var comparer = new FailingComparer();

        AmazonWebServiceRequest request = isSqs
            ? new SQS.SendMessageBatchRequest
            {
                Entries =
                [
                    new() { Id = "1", MessageBody = "Hello" },
                    new()
                    {
                        Id = "2",
                        MessageBody = "Hello",
                        MessageAttributes = new(comparer)
                        {
                            ["application"] = new() { DataType = "String", StringValue = "value" },
                        },
                    },
                ],
            }
            : new SNS.PublishBatchRequest
            {
                PublishBatchRequestEntries =
                [
                    new() { Id = "1", Message = "Hello" },
                    new()
                    {
                        Id = "2",
                        Message = "Hello",
                        MessageAttributes = new(comparer)
                        {
                            ["application"] = new() { DataType = "String", StringValue = "value" },
                        },
                    },
                ],
            };

        comparer.Fail = true;

        Assert.True(AWSMessageContextPipelineHandler.TryGetSendContext(request, out var sendContext));
        Assert.Empty(sendContext.CreationContexts);
        Assert.False(sendContext.CanInjectContext);

        // Without a decision for each entry, none is changed, so the batch keeps within its size limits.
        Assert.NotNull(sendContext.CanInjectMessages);
        Assert.DoesNotContain(true, sendContext.CanInjectMessages);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TryGetSendContext_PropagatorInjectsOnlyBaggage_CannotInjectContext(bool isSqs)
    {
        var previousPropagator = Propagators.DefaultTextMapPropagator;
        var previousBaggage = Baggage.Current;

        try
        {
            Sdk.SetDefaultTextMapPropagator(new BaggagePropagator());
            Baggage.Current = Baggage.Create(new Dictionary<string, string> { ["key"] = "value" });

            AmazonWebServiceRequest request = isSqs ? new SQS.SendMessageRequest() : new SNS.PublishRequest();

            // The span would not be the creation context of the message as only its baggage is propagated.
            Assert.True(AWSMessageContextPipelineHandler.TryGetSendContext(request, out var sendContext));
            Assert.Empty(sendContext.CreationContexts);
            Assert.False(sendContext.CanInjectContext);
        }
        finally
        {
            Baggage.Current = previousBaggage;
            Sdk.SetDefaultTextMapPropagator(previousPropagator);
        }
    }

    [Theory]
    [InlineData(true, new[] { 131_072, 131_072 }, new[] { false, false })] // Batch at the default limit of 256 KiB
    [InlineData(false, new[] { 131_072, 131_072 }, new[] { false, false })]
    [InlineData(true, new[] { 5, 5 }, new[] { true, true })]
    [InlineData(false, new[] { 5, 5 }, new[] { true, true })]
    public void TryGetSendContext_PropagatorInjectsOnlyBaggage_BatchEntriesTakeItWithinSizeLimits(
        bool isSqs,
        int[] bodySizes,
        bool[] expected)
    {
        var previousPropagator = Propagators.DefaultTextMapPropagator;
        var previousBaggage = Baggage.Current;

        try
        {
            Sdk.SetDefaultTextMapPropagator(new BaggagePropagator());
            Baggage.Current = Baggage.Create(new Dictionary<string, string> { ["key"] = "value" });

            AmazonWebServiceRequest request = isSqs
                ? new SQS.SendMessageBatchRequest
                {
                    Entries =
                    [
                        .. bodySizes.Select((size, i) =>
                            new SQS.SendMessageBatchRequestEntry { Id = $"{i}", MessageBody = new string('a', size) }),
                    ],
                }
                : new SNS.PublishBatchRequest
                {
                    PublishBatchRequestEntries =
                    [
                        .. bodySizes.Select((size, i) =>
                            new SNS.PublishBatchRequestEntry { Id = $"{i}", Message = new string('a', size) }),
                    ],
                };

            Assert.True(AWSMessageContextPipelineHandler.TryGetSendContext(request, out var sendContext));
            Assert.False(sendContext.CanInjectContext);
            Assert.Equal(expected, sendContext.CanInjectMessages);
        }
        finally
        {
            Baggage.Current = previousBaggage;
            Sdk.SetDefaultTextMapPropagator(previousPropagator);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Send_PropagatorInjectsOnlyBaggage_BaggageInjectedIntoClientSpanMessage(bool isSqs)
    {
        const string RequestId = "fakerequ-esti-dfak-ereq-uestidfakere";
        var previousPropagator = Propagators.DefaultTextMapPropagator;
        var previousBaggage = Baggage.Current;
        var exportedItems = new List<Activity>();
        ICollection<string> sentKeys;

        try
        {
            using (Sdk.CreateTracerProviderBuilder()
                       .SetSampler(new AlwaysOnSampler())
                       .AddAWSInstrumentation(o => o.SemanticConventionVersion = SemanticConventionVersion.V1_45_0)
                       .AddInMemoryExporter(exportedItems)
                       .Build())
            {
                Sdk.SetDefaultTextMapPropagator(new BaggagePropagator());
                Baggage.Current = Baggage.Create(new Dictionary<string, string> { ["key"] = "value" });

                if (isSqs)
                {
                    using var sqs = new Amazon.SQS.AmazonSQSClient(
                        new AnonymousAWSCredentials(),
                        Amazon.RegionEndpoint.USEast1);
                    CustomResponses.SetResponse(
                        sqs,
                        """{ "MessageId": "567910cd-659e-55d4-bc19-f29d9g3b2378" }""",
                        RequestId,
                        "extended-request-id",
                        true);
                    var request = new SQS.SendMessageRequest
                    {
                        QueueUrl = "https://sqs.us-east-1.amazonaws.com/123456789/MyTestQueue",
                        MessageBody = "Hello",
                    };
#if NETFRAMEWORK
                    sqs.SendMessage(request);
#else
                    await sqs.SendMessageAsync(request, TestContext.Current.CancellationToken);
#endif
                    sentKeys = request.MessageAttributes.Keys;
                }
                else
                {
                    using var sns = new Amazon.SimpleNotificationService.AmazonSimpleNotificationServiceClient(
                        new AnonymousAWSCredentials(),
                        Amazon.RegionEndpoint.USEast1);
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
                    var request = new SNS.PublishRequest
                    {
                        TopicArn = "arn:aws:sns:us-east-1:123456789:MyTestTopic",
                        Message = "Hello",
                    };
#if NETFRAMEWORK
                    sns.Publish(request);
#else
                    await sns.PublishAsync(request, TestContext.Current.CancellationToken);
#endif
                    sentKeys = request.MessageAttributes.Keys;
                }
            }
        }
        finally
        {
            Baggage.Current = previousBaggage;
            Sdk.SetDefaultTextMapPropagator(previousPropagator);
            Amazon.Runtime.Internal.RuntimePipelineCustomizerRegistry.Instance
                .Deregister(AWSTracingPipelineCustomizer.UniqueName);
        }

        // The span is not the creation context of the message, but the baggage is still propagated.
        var activity = Assert.Single(exportedItems, a => a.DisplayName == (isSqs ? "SQS.SendMessage" : "SNS.Publish"));
        Assert.Equal(ActivityKind.Client, activity.Kind);
        Assert.Equal("baggage", Assert.Single(sentKeys));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TryGetSendContext_PropagatorInjectsNothing_CannotInjectContext(bool isSqs)
    {
        var previousPropagator = Propagators.DefaultTextMapPropagator;

        try
        {
            Sdk.SetDefaultTextMapPropagator(new CompositeTextMapPropagator([]));

            AmazonWebServiceRequest request = isSqs ? new SQS.SendMessageRequest() : new SNS.PublishRequest();

            Assert.True(AWSMessageContextPipelineHandler.TryGetSendContext(request, out var sendContext));
            Assert.False(sendContext.CanInjectContext);
        }
        finally
        {
            Sdk.SetDefaultTextMapPropagator(previousPropagator);
        }
    }

    [Theory]
    [InlineData(true, 9, true)] // 9 + the one attribute injected for the span, as no trace state is added by a sampler
    [InlineData(false, 9, true)]
    [InlineData(true, 10, false)]
    [InlineData(false, 10, false)]
    public void TryGetSendContext_PropagatorWithoutTraceState_DoesNotReserveRoomForIt(bool isSqs, int attributes, bool expected)
    {
        var previousPropagator = Propagators.DefaultTextMapPropagator;

        try
        {
            Sdk.SetDefaultTextMapPropagator(new SingleHeaderPropagator());

            var request = CreateRequest(isSqs, Enumerable.Range(0, attributes).ToDictionary(i => $"application-{i}", _ => "value"));

            Assert.True(AWSMessageContextPipelineHandler.TryGetSendContext(request, out var sendContext));
            Assert.Empty(sendContext.CreationContexts);
            Assert.Equal(expected, sendContext.CanInjectContext);
        }
        finally
        {
            Sdk.SetDefaultTextMapPropagator(previousPropagator);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TryGetSendContext_BatchWithNullEntries_NullsSkipped(bool isSqs)
    {
        AmazonWebServiceRequest noEntries = isSqs
            ? new SQS.SendMessageBatchRequest { Entries = null }
            : new SNS.PublishBatchRequest { PublishBatchRequestEntries = null };
        AmazonWebServiceRequest nullEntry = isSqs
            ? new SQS.SendMessageBatchRequest { Entries = [null!, new()] }
            : new SNS.PublishBatchRequest { PublishBatchRequestEntries = [null!, new()] };

        Assert.True(AWSMessageContextPipelineHandler.TryGetSendContext(noEntries, out var noEntriesContext));
        Assert.Empty(noEntriesContext.CreationContexts);
        Assert.False(noEntriesContext.CanInjectContext);

        Assert.True(AWSMessageContextPipelineHandler.TryGetSendContext(nullEntry, out var nullEntryContext));
        Assert.Empty(nullEntryContext.CreationContexts);
        Assert.True(nullEntryContext.CanInjectContext);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FitsWithinSizeLimits_BatchWithNullEntries_NullsSkipped(bool isSqs)
    {
        AmazonWebServiceRequest noEntries = isSqs
            ? new SQS.SendMessageBatchRequest { Entries = null }
            : new SNS.PublishBatchRequest { PublishBatchRequestEntries = null };
        AmazonWebServiceRequest nullEntry = isSqs
            ? new SQS.SendMessageBatchRequest { Entries = [null!, new() { MessageBody = "Hello" }] }
            : new SNS.PublishBatchRequest { PublishBatchRequestEntries = [null!, new() { Message = "Hello" }] };

        Assert.True(AWSMessageContextPipelineHandler.FitsWithinSizeLimits(noEntries, [], injectedSize: 100));
        Assert.True(AWSMessageContextPipelineHandler.FitsWithinSizeLimits(nullEntry, [false, true], injectedSize: 100));
    }

    [Fact]
    public void TryGetSendContext_OtherRequests_ReturnsFalse()
    {
        Assert.False(AWSMessageContextPipelineHandler.TryGetSendContext(new SQS.ReceiveMessageRequest(), out var sendContext));
        Assert.Empty(sendContext.CreationContexts);
        Assert.False(sendContext.CanInjectContext);
    }

    private static AmazonWebServiceRequest CreateRequest(bool isSqs, Dictionary<string, string>? attributes)
    {
        if (isSqs)
        {
            return new SQS.SendMessageRequest
            {
                MessageAttributes = attributes?.ToDictionary(a => a.Key, a => new SQS.MessageAttributeValue { DataType = "String", StringValue = a.Value }),
            };
        }

        return new SNS.PublishRequest
        {
            MessageAttributes = attributes?.ToDictionary(a => a.Key, a => new SNS.MessageAttributeValue { DataType = "String", StringValue = a.Value }),
        };
    }

    private sealed class FailingComparer : IEqualityComparer<string>
    {
        public bool Fail { get; set; }

        public bool Equals(string? x, string? y)
            => this.Fail ? ThrowFailure<bool>() : string.Equals(x, y, StringComparison.Ordinal);

        public int GetHashCode(string obj)
            => this.Fail ? ThrowFailure<int>() : StringComparer.Ordinal.GetHashCode(obj);

        private static T ThrowFailure<T>() => throw new InvalidOperationException("Failed.");
    }

    // Injects the span context as a single value and never any trace state, similar to B3 or X-Ray.
    private sealed class SingleHeaderPropagator : TextMapPropagator
    {
        public override ISet<string>? Fields => null;

        public override PropagationContext Extract<T>(PropagationContext context, T carrier, Func<T, string, IEnumerable<string>?> getter)
        {
            var value = getter(carrier, "x-trace-context")?.FirstOrDefault();
            var parts = value?.Split('-');

            return parts is { Length: 2 }
                ? new PropagationContext(
                    new ActivityContext(ActivityTraceId.CreateFromString(parts[0].AsSpan()), ActivitySpanId.CreateFromString(parts[1].AsSpan()), ActivityTraceFlags.Recorded, isRemote: true),
                    context.Baggage)
                : context;
        }

        public override void Inject<T>(PropagationContext context, T carrier, Action<T, string, string> setter)
            => setter(carrier, "x-trace-context", $"{context.ActivityContext.TraceId}-{context.ActivityContext.SpanId}");
    }
}

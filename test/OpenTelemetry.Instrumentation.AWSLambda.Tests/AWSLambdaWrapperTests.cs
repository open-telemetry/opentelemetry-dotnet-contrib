// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.ApplicationLoadBalancerEvents;
using Amazon.Lambda.Core;
using Amazon.Lambda.SNSEvents;
using Amazon.Lambda.SQSEvents;
using OpenTelemetry.AWS;
using OpenTelemetry.Instrumentation.AWSLambda.Implementation;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.AWSLambda.Tests;

[Collection("TracerProviderDependent")]
public class AWSLambdaWrapperTests : IDisposable
{
    private const string TraceId = "5759e988bd862e3fe1be46a994272793";
    private const string XRayParentId = "53995c3f42cd8ad8";
    private const string CustomParentId = "11195c3f42cd8222";

    private readonly SampleHandlers sampleHandlers;
    private readonly SampleLambdaContext sampleLambdaContext;
    private readonly IDisposable environmentScope;

    public AWSLambdaWrapperTests()
    {
        this.sampleHandlers = new SampleHandlers();
        this.sampleLambdaContext = new SampleLambdaContext();
        this.environmentScope = EnvironmentVariableScope.Create(
            ("_X_AMZN_TRACE_ID", $"Root=1-5759e988-bd862e3fe1be46a994272793;Parent={XRayParentId};Sampled=1"),
            ("AWS_REGION", "us-east-1"),
            ("AWS_LAMBDA_FUNCTION_NAME", "testfunction"),
            ("AWS_LAMBDA_FUNCTION_VERSION", "latest"),
            ("AWS_LAMBDA_FUNCTION_MEMORY_SIZE", "128"),
            ("AWS_LAMBDA_LOG_STREAM_NAME", "2025/07/21/[$LATEST]7b176c212e954e62adfb9b5451cb5374"),
            ("AWS_LAMBDA_LOG_GROUP_NAME", "/aws/lambda/testfunction"));
    }

    public void Dispose()
    {
        this.environmentScope.Dispose();

        // reset Semantic Convention to default
        Sdk.CreateTracerProviderBuilder()
            .AddAWSLambdaConfigurations();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TraceSyncWithInputAndReturn(bool setCustomParent)
    {
        var exportedItems = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations(opt =>
                   {
                       opt.SemanticConventionVersion = SemanticConventionVersion.Latest;
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build()!)
        {
            var parentContext = setCustomParent ? CreateParentContext() : default;
            var result = AWSLambdaWrapper.Trace(tracerProvider, this.sampleHandlers.SampleHandlerSyncInputAndReturn, "TestStream", this.sampleLambdaContext, parentContext);
            var resource = tracerProvider.GetResource();
            this.AssertResourceAttributes(resource);
        }

        var activity = Assert.Single(exportedItems);
        this.AssertSpanProperties(activity, setCustomParent ? CustomParentId : XRayParentId);
        this.AssertSpanAttributes(activity);
    }

    [Theory]
    [InlineData(SemanticConventionVersion.V1_28_0, "faas.invocation_id")]
    [InlineData(SemanticConventionVersion.V1_29_0, "faas.invocation_id")]
    [InlineData(SemanticConventionVersion.V1_40_0, "faas.invocation_id")]
    [InlineData(SemanticConventionVersion.V1_45_0, "faas.invocation.id")]
    [InlineData(SemanticConventionVersion.V1_46_0, "faas.invocation.id")]
    [InlineData(SemanticConventionVersion.Latest, "faas.invocation.id")]
    public void TraceSetsInvocationIdAttributeForSemanticConventionVersion(SemanticConventionVersion version, string expectedName)
    {
        var exportedItems = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations(opt => opt.SemanticConventionVersion = version)
                   .AddInMemoryExporter(exportedItems)
                   .Build()!)
        {
            AWSLambdaWrapper.Trace(tracerProvider, this.sampleHandlers.SampleHandlerSyncInputAndReturn, "TestStream", this.sampleLambdaContext, default);
        }

        var activity = Assert.Single(exportedItems);

        Assert.Equal(this.sampleLambdaContext.AwsRequestId, activity.GetTagValue(expectedName));

        var unexpectedName = expectedName == "faas.invocation.id" ? "faas.invocation_id" : "faas.invocation.id";
        Assert.Null(activity.GetTagValue(unexpectedName));
    }

    [Theory]
    [InlineData(SemanticConventionVersion.V1_28_0, "faas.coldstart", "faas.instance", "1.28.0")]
    [InlineData(SemanticConventionVersion.V1_29_0, "faas.coldstart", "faas.instance", "1.29.0")]
    [InlineData(SemanticConventionVersion.V1_40_0, "faas.coldstart", "faas.instance", "1.40.0")]
    [InlineData(SemanticConventionVersion.V1_45_0, "faas.coldstart", "faas.instance", "1.45.0")]
    [InlineData(SemanticConventionVersion.V1_46_0, "faas.invocation.cold_start", "faas.instance.id", "1.46.0")]
    [InlineData(SemanticConventionVersion.Latest, "faas.invocation.cold_start", "faas.instance.id", "1.46.0")]
    public void TraceSetsColdStartAndInstanceAttributesForSemanticConventionVersion(
        SemanticConventionVersion version,
        string expectedColdStartName,
        string expectedInstanceName,
        string expectedSchemaVersion)
    {
        AWSLambdaWrapper.ResetColdStart();

        var exportedItems = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations(opt => opt.SemanticConventionVersion = version)
                   .AddInMemoryExporter(exportedItems)
                   .Build()!)
        {
            AWSLambdaWrapper.Trace(tracerProvider, this.sampleHandlers.SampleHandlerSyncInputAndReturn, "TestStream", this.sampleLambdaContext, default);
        }

        var activity = Assert.Single(exportedItems);

        var coldStart = Assert.IsType<bool>(activity.GetTagItem(expectedColdStartName));
        Assert.True(coldStart);
        Assert.Equal(this.sampleLambdaContext.LogStreamName, activity.GetTagValue(expectedInstanceName));

        var unexpectedColdStartName = expectedColdStartName == "faas.coldstart" ? "faas.invocation.cold_start" : "faas.coldstart";
        var unexpectedInstanceName = expectedInstanceName == "faas.instance" ? "faas.instance.id" : "faas.instance";
        Assert.Null(activity.GetTagValue(unexpectedColdStartName));
        Assert.Null(activity.GetTagValue(unexpectedInstanceName));

        var resource = new AWSLambdaResourceDetector(new AWSSemanticConventions(version)).Detect();
        var resourceAttributes = resource.Attributes.ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal("2025/07/21/[$LATEST]7b176c212e954e62adfb9b5451cb5374", resourceAttributes[expectedInstanceName]);
        Assert.DoesNotContain(unexpectedInstanceName, resourceAttributes.Keys);
        Assert.Equal($"https://opentelemetry.io/schemas/{expectedSchemaVersion}", resource.SchemaUrl);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void ResourceOmitsLogGroupNamesWhenEnvironmentVariableIsUnsetOrEmpty(string? value)
    {
        using var envScope = EnvironmentVariableScope.Create("AWS_LAMBDA_LOG_GROUP_NAME", value);

        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddAWSLambdaConfigurations()
            .Build();

        var resource = tracerProvider.GetResource();

        Assert.DoesNotContain(resource.Attributes, x => x.Key == ExpectedSemanticConventions.AttributeLogGroupNames);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TraceSyncWithInputAndNoReturn(bool setCustomParent)
    {
        var exportedItems = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations(opt =>
                   {
                       opt.SemanticConventionVersion = SemanticConventionVersion.Latest;
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build()!)
        {
            var parentContext = setCustomParent ? CreateParentContext() : default;
            AWSLambdaWrapper.Trace(tracerProvider, this.sampleHandlers.SampleHandlerSyncInputAndNoReturn, "TestStream", this.sampleLambdaContext, parentContext);
            var resource = tracerProvider.GetResource();
            this.AssertResourceAttributes(resource);
        }

        var activity = Assert.Single(exportedItems);
        this.AssertSpanProperties(activity, setCustomParent ? CustomParentId : XRayParentId);
        this.AssertSpanAttributes(activity);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TraceAsyncWithInputAndReturn(bool setCustomParent)
    {
        var exportedItems = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations(opt =>
                       {
                           opt.SemanticConventionVersion = SemanticConventionVersion.Latest;
                       })
                   .AddInMemoryExporter(exportedItems)
                   .Build()!)
        {
            var parentContext = setCustomParent ? CreateParentContext() : default;
            var result = await AWSLambdaWrapper.TraceAsync(tracerProvider, this.sampleHandlers.SampleHandlerAsyncInputAndReturn, "TestStream", this.sampleLambdaContext, parentContext);
            var resource = tracerProvider.GetResource();
            this.AssertResourceAttributes(resource);
        }

        var activity = Assert.Single(exportedItems);
        this.AssertSpanProperties(activity, setCustomParent ? CustomParentId : XRayParentId);
        this.AssertSpanAttributes(activity);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TraceAsyncWithInputAndNoReturn(bool setCustomParent)
    {
        var exportedItems = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations(opt =>
                   {
                       opt.SemanticConventionVersion = SemanticConventionVersion.Latest;
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build()!)
        {
            var parentContext = setCustomParent ? CreateParentContext() : default;
            await AWSLambdaWrapper.TraceAsync(tracerProvider, this.sampleHandlers.SampleHandlerAsyncInputAndNoReturn, "TestStream", this.sampleLambdaContext, parentContext);
            var resource = tracerProvider.GetResource();
            this.AssertResourceAttributes(resource);
        }

        var activity = Assert.Single(exportedItems);
        this.AssertSpanProperties(activity, setCustomParent ? CustomParentId : XRayParentId);
        this.AssertSpanAttributes(activity);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void TestLambdaHandlerException(bool setCustomParent, bool recordException)
    {
        var exportedItems = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations(opt =>
                   {
                       opt.SemanticConventionVersion = SemanticConventionVersion.Latest;
                       opt.RecordException = recordException;
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build()!)
        {
            try
            {
                var parentContext = setCustomParent ? CreateParentContext() : default;
                AWSLambdaWrapper.Trace(tracerProvider, this.sampleHandlers.SampleHandlerSyncNoReturnException, "TestException", this.sampleLambdaContext, parentContext);
            }
            catch
            {
                var resource = tracerProvider.GetResource();
                this.AssertResourceAttributes(resource);
            }
        }

        var activity = Assert.Single(exportedItems);
        this.AssertSpanProperties(activity, setCustomParent ? CustomParentId : XRayParentId);
        this.AssertSpanAttributes(activity);
        this.AssertSpanException(activity, recordException);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TestLambdaHandlerAsyncException(bool recordException)
    {
        var exportedItems = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations(opt =>
                   {
                       opt.SemanticConventionVersion = SemanticConventionVersion.Latest;
                       opt.RecordException = recordException;
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build()!)
        {
            await Assert.ThrowsAsync<Exception>(() =>
                AWSLambdaWrapper.TraceAsync(tracerProvider, this.sampleHandlers.SampleHandlerAsyncNoReturnException, "TestException", this.sampleLambdaContext));
        }

        var activity = Assert.Single(exportedItems);
        this.AssertSpanException(activity, recordException);
    }

    [Fact]
    public void TestLambdaHandlerExceptionIsNotRecordedByDefault()
    {
        var exportedItems = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations()
                   .AddInMemoryExporter(exportedItems)
                   .Build()!)
        {
            Assert.Throws<Exception>(() =>
                AWSLambdaWrapper.Trace(tracerProvider, this.sampleHandlers.SampleHandlerSyncNoReturnException, "TestException", this.sampleLambdaContext));
        }

        var activity = Assert.Single(exportedItems);
        this.AssertSpanException(activity, recordException: false);
    }

    [Fact]
    public void TestLambdaHandlerNotSampled()
    {
        using (EnvironmentVariableScope.Create("_X_AMZN_TRACE_ID", "Root=1-5759e988-bd862e3fe1be46a994272793;Parent=53995c3f42cd8ad8;Sampled=0"))
        {
            var exportedItems = new List<Activity>();

            using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                       .AddAWSLambdaConfigurations(opt =>
                       {
                           opt.SemanticConventionVersion = SemanticConventionVersion.Latest;
                       })
                       .AddInMemoryExporter(exportedItems)
                       .Build()!)
            {
                AWSLambdaWrapper.Trace(tracerProvider, this.sampleHandlers.SampleHandlerSyncInputAndReturn, "TestStream", this.sampleLambdaContext);
                var resource = tracerProvider.GetResource();
                this.AssertResourceAttributes(resource);
            }

            Assert.Empty(exportedItems);
        }
    }

    [Fact]
    public void OnFunctionStart_NoParent_ActivityCreated()
    {
        using (EnvironmentVariableScope.Create("_X_AMZN_TRACE_ID", null))
        {
            Activity? activity = null;
            using (Sdk.CreateTracerProviderBuilder()
                      .AddAWSLambdaConfigurations(opt =>
                      {
                          opt.SemanticConventionVersion = SemanticConventionVersion.Latest;
                      })
                      .Build())
            {
                activity = AWSLambdaWrapper.OnFunctionStart("test-input", new SampleLambdaContext());
            }

            Assert.NotNull(activity);
        }
    }

    [Fact]
    public void OnFunctionStart_NoSampledAndAwsXRayContextExtractionDisabled_ActivityCreated()
    {
        using (EnvironmentVariableScope.Create("_X_AMZN_TRACE_ID", $"Root=1-5759e988-bd862e3fe1be46a994272793;Parent={XRayParentId};Sampled=0"))
        {
            Activity? activity = null;

            using (Sdk.CreateTracerProviderBuilder()
                      .AddAWSLambdaConfigurations(c => c.DisableAwsXRayContextExtraction = true)
                      .Build())
            {
                activity = AWSLambdaWrapper.OnFunctionStart("test-input", new SampleLambdaContext());
            }

            Assert.NotNull(activity);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void OnFunctionStart_ColdStart_ColdStartTagHasCorrectValue(int invocationsCount)
    {
        AWSLambdaWrapper.ResetColdStart();
        Activity? activity = null;

        using (Sdk.CreateTracerProviderBuilder()
                  .AddAWSLambdaConfigurations(c => c.DisableAwsXRayContextExtraction = true)
                  .Build())
        {
            for (var i = 1; i <= invocationsCount; i++)
            {
                activity = AWSLambdaWrapper.OnFunctionStart("test-input", new SampleLambdaContext());
            }
        }

        Assert.NotNull(activity);
        Assert.NotNull(activity.TagObjects);
        var expectedColdStartValue = invocationsCount == 1;
        Assert.Contains(activity.TagObjects, x => x.Key == ExpectedSemanticConventions.AttributeFaasColdStart && expectedColdStartValue.Equals(x.Value));
    }

    [Fact]
    public async Task TraceAsyncDoesNotCrashForEmptyLambdaContext()
    {
        var emptyLambdaContext = new SampleLambdaContext
        {
            AwsRequestId = null!,
            ClientContext = null,
            FunctionName = null!,
            FunctionVersion = null!,
            Identity = null!,
            InvokedFunctionArn = null!,
            Logger = null!,
            LogGroupName = null!,
            LogStreamName = null!,
            MemoryLimitInMB = 0,
            RemainingTime = TimeSpan.Zero,
        };

        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations(opt =>
                   {
                       opt.SemanticConventionVersion = SemanticConventionVersion.Latest;
                   })
                   .Build();

        // We simply verify that no exception is thrown here.
        await AWSLambdaWrapper.TraceAsync(tracerProvider, this.sampleHandlers.SampleHandlerAsyncInputAndNoReturn, "TestStream", emptyLambdaContext);
    }

    [Fact]
    public void ResourceAttributesFromEnvVarArePresentAfterAddAWSLambdaConfigurations()
    {
        using var envScope = EnvironmentVariableScope.Create(
            ("OTEL_RESOURCE_ATTRIBUTES", "application=TestApplication,env=prod"));

        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddAWSLambdaConfigurations()
            .Build();

        var resource = tracerProvider.GetResource();
        Assert.NotNull(resource);

        var attrs = resource.Attributes.ToDictionary(x => x.Key, x => x.Value);

        Assert.True(attrs.TryGetValue("application", out var actual), "Resource attribute 'application' is missing");
        Assert.Equal("TestApplication", actual);

        Assert.True(attrs.TryGetValue("env", out actual), "Resource attribute 'env' is missing");
        Assert.Equal("prod", actual);
    }

    [Fact]
    public void TraceSyncSqsEventSetsPubSubTrigger()
    {
        var exportedItems = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations(opt =>
                   {
                       opt.SemanticConventionVersion = SemanticConventionVersion.Latest;
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build()!)
        {
            AWSLambdaWrapper.Trace(tracerProvider, this.sampleHandlers.SampleHandlerSyncSqsEvent, new SQSEvent(), this.sampleLambdaContext);
        }

        var item = Assert.Single(exportedItems);
        Assert.Equal("pubsub", item.GetTagValue(ExpectedSemanticConventions.AttributeFaasTrigger));
    }

    [Fact]
    public void TraceSyncSnsEventSetsPubSubTrigger()
    {
        var exportedItems = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations(opt =>
                   {
                       opt.SemanticConventionVersion = SemanticConventionVersion.Latest;
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build()!)
        {
            AWSLambdaWrapper.Trace(tracerProvider, this.sampleHandlers.SampleHandlerSyncSnsEvent, new SNSEvent(), this.sampleLambdaContext);
        }

        var item = Assert.Single(exportedItems);
        Assert.Equal("pubsub", item.GetTagValue(ExpectedSemanticConventions.AttributeFaasTrigger));
    }

    [Fact]
    public void TraceSyncSqsMessageSetsPubSubTrigger()
    {
        var exportedItems = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations(opt =>
                   {
                       opt.SemanticConventionVersion = SemanticConventionVersion.Latest;
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build()!)
        {
            AWSLambdaWrapper.Trace(tracerProvider, this.sampleHandlers.SampleHandlerSyncSqsMessage, new SQSEvent.SQSMessage(), this.sampleLambdaContext);
        }

        var item = Assert.Single(exportedItems);
        Assert.Equal("pubsub", item.GetTagValue(ExpectedSemanticConventions.AttributeFaasTrigger));
    }

    [Fact]
    public void TraceSyncSnsRecordSetsPubSubTrigger()
    {
        var exportedItems = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations(opt =>
                   {
                       opt.SemanticConventionVersion = SemanticConventionVersion.Latest;
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build()!)
        {
            AWSLambdaWrapper.Trace(tracerProvider, this.sampleHandlers.SampleHandlerSyncSnsRecord, new SNSEvent.SNSRecord(), this.sampleLambdaContext);
        }

        var item = Assert.Single(exportedItems);
        Assert.Equal("pubsub", item.GetTagValue(ExpectedSemanticConventions.AttributeFaasTrigger));
    }

    [Fact]
    public void TraceSyncApiGatewayProxyRequestSetsHttpTrigger()
    {
        var exportedItems = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations(opt =>
                   {
                       opt.SemanticConventionVersion = SemanticConventionVersion.Latest;
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build()!)
        {
            AWSLambdaWrapper.Trace(tracerProvider, this.sampleHandlers.SampleHandlerSyncApiGatewayProxyRequest, new APIGatewayProxyRequest(), this.sampleLambdaContext);
        }

        var item = Assert.Single(exportedItems);
        Assert.Equal("http", item.GetTagValue(ExpectedSemanticConventions.AttributeFaasTrigger));
    }

    [Fact]
    public void TraceSyncApiGatewayHttpApiV2ProxyRequestSetsHttpTrigger()
    {
        var exportedItems = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations(opt =>
                   {
                       opt.SemanticConventionVersion = SemanticConventionVersion.Latest;
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build()!)
        {
            AWSLambdaWrapper.Trace(tracerProvider, this.sampleHandlers.SampleHandlerSyncApiGatewayHttpApiV2ProxyRequest, new APIGatewayHttpApiV2ProxyRequest(), this.sampleLambdaContext);
        }

        var item = Assert.Single(exportedItems);
        Assert.Equal("http", item.GetTagValue(ExpectedSemanticConventions.AttributeFaasTrigger));
    }

    [Fact]
    public void TraceSyncApplicationLoadBalancerRequestSetsHttpTrigger()
    {
        var exportedItems = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations(opt =>
                   {
                       opt.SemanticConventionVersion = SemanticConventionVersion.Latest;
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build()!)
        {
            AWSLambdaWrapper.Trace(tracerProvider, this.sampleHandlers.SampleHandlerSyncApplicationLoadBalancerRequest, new ApplicationLoadBalancerRequest(), this.sampleLambdaContext);
        }

        var item = Assert.Single(exportedItems);
        Assert.Equal("http", item.GetTagValue(ExpectedSemanticConventions.AttributeFaasTrigger));
    }

    [Fact]
    public void EnrichWithInputIsInvokedWithTheFunctionInputAndLambdaContext()
    {
        var exportedItems = new List<Activity>();
        object? observedInput = null;
        ILambdaContext? observedContext = null;

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations(opt =>
                   {
                       opt.SemanticConventionVersion = SemanticConventionVersion.Latest;
                       opt.EnrichWithInput = (_, input, context) =>
                       {
                           observedInput = input;
                           observedContext = context;
                       };
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build()!)
        {
            AWSLambdaWrapper.Trace(tracerProvider, this.sampleHandlers.SampleHandlerSyncInputAndNoReturn, "TestStream", this.sampleLambdaContext);
        }

        Assert.Single(exportedItems);
        Assert.Equal("TestStream", observedInput);
        Assert.Same(this.sampleLambdaContext, observedContext);
    }

    [Fact]
    public void EnrichWithInputCanAddAttributes()
    {
        var exportedItems = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations(opt =>
                   {
                       opt.SemanticConventionVersion = SemanticConventionVersion.Latest;
                       opt.EnrichWithInput = (activity, _, _) => activity.SetTag("custom.attribute", "value");
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build()!)
        {
            AWSLambdaWrapper.Trace(tracerProvider, this.sampleHandlers.SampleHandlerSyncInputAndNoReturn, "TestStream", this.sampleLambdaContext);
        }

        var item = Assert.Single(exportedItems);
        Assert.Equal("value", item.GetTagValue("custom.attribute"));
    }

    [Fact]
    public void EnrichWithInputCanOverrideFaasTrigger()
    {
        var exportedItems = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations(opt =>
                   {
                       opt.SemanticConventionVersion = SemanticConventionVersion.Latest;
                       opt.EnrichWithInput = (activity, _, _) =>
                       {
                           activity.SetTag(ExpectedSemanticConventions.AttributeFaasTrigger, "datasource");
                           activity.SetTag("faas.document.collection", "my-bucket");
                           activity.SetTag("faas.document.operation", "insert");
                       };
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build()!)
        {
            AWSLambdaWrapper.Trace(tracerProvider, this.sampleHandlers.SampleHandlerSyncInputAndNoReturn, "TestStream", this.sampleLambdaContext);
        }

        var item = Assert.Single(exportedItems);
        Assert.Equal("datasource", item.GetTagValue(ExpectedSemanticConventions.AttributeFaasTrigger));
        Assert.Equal("my-bucket", item.GetTagValue("faas.document.collection"));
        Assert.Equal("insert", item.GetTagValue("faas.document.operation"));
    }

    [Fact]
    public void EnrichWithInputExceptionDoesNotFailTheInvocation()
    {
        var exportedItems = new List<Activity>();
        var handlerRan = false;
        var enricherRan = false;

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations(opt =>
                   {
                       opt.SemanticConventionVersion = SemanticConventionVersion.Latest;
                       opt.EnrichWithInput = (_, _, _) =>
                       {
                           enricherRan = true;
                           throw new InvalidOperationException("enrichment failure");
                       };
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build()!)
        {
            AWSLambdaWrapper.Trace(
                tracerProvider,
                (_, _) => handlerRan = true,
                "TestStream",
                this.sampleLambdaContext);
        }

        Assert.True(enricherRan);
        Assert.True(handlerRan);
        var item = Assert.Single(exportedItems);
        Assert.Equal(ActivityStatusCode.Unset, item.Status);
    }

    [Fact]
    public async Task EnrichWithInputIsInvokedForAsyncHandlers()
    {
        var exportedItems = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations(opt =>
                   {
                       opt.SemanticConventionVersion = SemanticConventionVersion.Latest;
                       opt.EnrichWithInput = (activity, _, _) => activity.SetTag("custom.attribute", "async");
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build()!)
        {
            await AWSLambdaWrapper.TraceAsync(tracerProvider, this.sampleHandlers.SampleHandlerAsyncInputAndNoReturn, "TestStream", this.sampleLambdaContext);
        }

        var item = Assert.Single(exportedItems);
        Assert.Equal("async", item.GetTagValue("custom.attribute"));
    }

    [Fact]
    public void EnrichWithInputIsNotInvokedWhenTheActivityIsNotRecorded()
    {
        var invoked = false;

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations(opt =>
                   {
                       opt.SemanticConventionVersion = SemanticConventionVersion.Latest;
                       opt.EnrichWithInput = (_, _, _) => invoked = true;
                   })
                   .SetSampler(new AlwaysOffSampler())
                   .Build()!)
        {
            AWSLambdaWrapper.Trace(tracerProvider, this.sampleHandlers.SampleHandlerSyncInputAndNoReturn, "TestStream", this.sampleLambdaContext);
        }

        Assert.False(invoked);
    }

    [Fact]
    public void NoEnrichWithInputLeavesTheActivityUnchanged()
    {
        var exportedItems = new List<Activity>();

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations(opt =>
                   {
                       opt.SemanticConventionVersion = SemanticConventionVersion.Latest;
                   })
                   .AddInMemoryExporter(exportedItems)
                   .Build()!)
        {
            AWSLambdaWrapper.Trace(tracerProvider, this.sampleHandlers.SampleHandlerSyncInputAndNoReturn, "TestStream", this.sampleLambdaContext);
        }

        var item = Assert.Single(exportedItems);
        Assert.Equal("other", item.GetTagValue(ExpectedSemanticConventions.AttributeFaasTrigger));
        Assert.Null(item.GetTagValue("custom.attribute"));
    }

    [Fact]
    public void TraceSyncSqsMessageAppliesBaggageToCurrentContext()
    {
        var message = CreateSqsMessageWithBaggage("key1=value1,key2=value2");
        string? key1 = null;
        string? key2 = null;

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations()
                   .Build()!)
        {
            AWSLambdaWrapper.Trace(
                tracerProvider,
                (_, _) =>
                {
                    key1 = Baggage.GetBaggage("key1");
                    key2 = Baggage.GetBaggage("key2");
                },
                message,
                this.sampleLambdaContext);
        }

        Assert.Equal("value1", key1);
        Assert.Equal("value2", key2);
    }

    [Fact]
    public async Task TraceAsyncSqsMessageAppliesBaggageToCurrentContext()
    {
        var message = CreateSqsMessageWithBaggage("key1=value1");
        string? key1 = null;

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations()
                   .Build()!)
        {
            await AWSLambdaWrapper.TraceAsync(
                tracerProvider,
                async (_, _) =>
                {
                    await Task.Yield();
                    key1 = Baggage.GetBaggage("key1");
                },
                message,
                this.sampleLambdaContext);
        }

        Assert.Equal("value1", key1);
    }

    [Fact]
    public void TraceSyncSqsEventDoesNotApplyBaggageNotCarriedByAllMessages()
    {
        var sqsEvent = new SQSEvent
        {
            Records = [CreateSqsMessageWithBaggage("key1=value1"), CreateSqsMessageWithBaggage("key1=value2")],
        };
        var baggageCount = -1;

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations(opt => opt.SetParentFromBatch = true)
                   .Build()!)
        {
            AWSLambdaWrapper.Trace(
                tracerProvider,
                (_, _) => baggageCount = Baggage.Current.Count,
                sqsEvent,
                this.sampleLambdaContext);
        }

        Assert.Equal(0, baggageCount);
    }

    [Fact]
    public void TraceSyncApiGatewayRequestAppliesBaggageToCurrentContext()
    {
        var request = new APIGatewayProxyRequest
        {
            Headers = new Dictionary<string, string>
            {
                ["traceparent"] = $"00-{TraceId}-{CustomParentId}-01",
                ["baggage"] = "key1=value1",
            },
        };
        string? key1 = null;

        using (var tracerProvider = Sdk.CreateTracerProviderBuilder()
                   .AddAWSLambdaConfigurations()
                   .Build()!)
        {
            AWSLambdaWrapper.Trace(
                tracerProvider,
                (_, _) => key1 = Baggage.GetBaggage("key1"),
                request,
                this.sampleLambdaContext);
        }

        Assert.Equal("value1", key1);
    }

    [Fact]
    public void TraceSyncRestoresPreviousBaggageAfterInvocation()
    {
        var message = CreateSqsMessageWithBaggage("key1=value1");
        var previousBaggage = Baggage.Create(new Dictionary<string, string> { ["previous"] = "value" });
        Baggage.Current = previousBaggage;

        try
        {
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .AddAWSLambdaConfigurations()
                .Build()!;

            AWSLambdaWrapper.Trace(tracerProvider, this.sampleHandlers.SampleHandlerSyncSqsMessage, message, this.sampleLambdaContext);

            Assert.Equal(previousBaggage, Baggage.Current);
            Assert.Null(Baggage.GetBaggage("key1"));
        }
        finally
        {
            Baggage.Current = default;
        }
    }

    [Fact]
    public void TraceSyncWithoutBaggageInInputLeavesCurrentBaggageUnchanged()
    {
        var previousBaggage = Baggage.Create(new Dictionary<string, string> { ["previous"] = "value" });
        Baggage.Current = previousBaggage;
        string? observed = null;

        try
        {
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .AddAWSLambdaConfigurations()
                .Build()!;

            AWSLambdaWrapper.Trace(
                tracerProvider,
                (_, _) => observed = Baggage.GetBaggage("previous"),
                "TestStream",
                this.sampleLambdaContext);
        }
        finally
        {
            Baggage.Current = default;
        }

        Assert.Equal("value", observed);
    }

    [Fact]
    public void TraceSyncRestoresBaggageWhenActivityStartThrows()
    {
        var message = CreateSqsMessageWithBaggage("key1=value1");

        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "OpenTelemetry.Instrumentation.AWSLambda",
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStarted = _ => throw new InvalidOperationException(),
        };

        ActivitySource.AddActivityListener(listener);

        Assert.Throws<InvalidOperationException>(
            () => AWSLambdaWrapper.Trace(null, this.sampleHandlers.SampleHandlerSyncSqsMessage, message, this.sampleLambdaContext));

        Assert.Null(Baggage.GetBaggage("key1"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TraceRestoresBaggageWhenActivityStopThrows(bool asyncHandler)
    {
        var message = CreateSqsMessageWithBaggage("key1=value1");
        var previousBaggage = Baggage.Current;
        var ambientBaggage = previousBaggage.SetBaggage("ambient", "value");
        Baggage.Current = ambientBaggage;

        try
        {
            using var listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == AWSLambdaWrapper.ActivitySourceName,
                Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = _ =>
                {
                    Baggage.SetBaggage("stop", "value");
                    throw new InvalidOperationException();
                },
            };

            ActivitySource.AddActivityListener(listener);

            if (asyncHandler)
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => AWSLambdaWrapper.TraceAsync(
                    null,
                    async (_, _) => await Task.Yield(),
                    message,
                    this.sampleLambdaContext));
            }
            else
            {
                Assert.Throws<InvalidOperationException>(() => AWSLambdaWrapper.Trace(
                    null,
                    this.sampleHandlers.SampleHandlerSyncSqsMessage,
                    message,
                    this.sampleLambdaContext));
            }

            Assert.Equal(ambientBaggage, Baggage.Current);
        }
        finally
        {
            Baggage.Current = previousBaggage;
        }
    }

    [Fact]
    public async Task TraceAsyncIsolatesBaggageBetweenConcurrentInvocations()
    {
        var ambientBaggage = Baggage.Create(new Dictionary<string, string> { ["ambient"] = "value" });
        Baggage.Current = ambientBaggage;

        try
        {
            using var tracerProvider = Sdk.CreateTracerProviderBuilder()
                .AddAWSLambdaConfigurations()
                .Build()!;

            var secondStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var finishFirst = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var finishSecond = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Baggage firstBaggage = default;
            Baggage secondBaggage = default;
            Baggage secondBaggageAfterFirstEnded = default;

            // Both invocations start from the execution context of the test, as concurrent invocations
            // start from the one of the Lambda runtime. The first carries baggage. The second has none,
            // starts while the first is running and ends after it.
#pragma warning disable CA2025 // Do not pass 'IDisposable' instances into unawaited tasks
            var first = AWSLambdaWrapper.TraceAsync(
                tracerProvider,
                async (_, _) =>
                {
                    await secondStarted.Task;
                    firstBaggage = Baggage.Current;
                    await finishFirst.Task;
                },
                CreateSqsMessageWithBaggage("key1=value1"),
                this.sampleLambdaContext);

            var second = AWSLambdaWrapper.TraceAsync(
                tracerProvider,
                async (_, _) =>
                {
                    secondBaggage = Baggage.Current;
                    secondStarted.SetResult(true);
                    await finishSecond.Task;
                    secondBaggageAfterFirstEnded = Baggage.Current;
                },
                "TestStream",
                this.sampleLambdaContext);
#pragma warning restore CA2025 // Do not pass 'IDisposable' instances into unawaited tasks

            finishFirst.SetResult(true);
            await first;
            finishSecond.SetResult(true);
            await second;

            Assert.Equal("value1", firstBaggage.GetBaggage("key1"));
            Assert.Equal(ambientBaggage, secondBaggage);
            Assert.Equal(ambientBaggage, secondBaggageAfterFirstEnded);
            Assert.Equal(ambientBaggage, Baggage.Current);

            // An invocation that starts after both ended.
            Baggage laterBaggage = default;
            await AWSLambdaWrapper.TraceAsync(
                tracerProvider,
                (_, _) =>
                {
                    laterBaggage = Baggage.Current;
                    return Task.CompletedTask;
                },
                "TestStream",
                this.sampleLambdaContext);

            Assert.Equal(ambientBaggage, laterBaggage);
        }
        finally
        {
            Baggage.Current = default;
        }
    }

    [Fact]
    public void TraceSyncIsolatesBaggageSetByHandler()
    {
        var ambientBaggage = Baggage.Create(new Dictionary<string, string> { ["ambient"] = "value" });
        Baggage.Current = ambientBaggage;

        try
        {
            // What another invocation that starts from the same execution context sees.
            var ambientContext = ExecutionContext.Capture()!;
            Baggage handlerBaggage = default;
            Baggage ambientBaggageDuringInvocation = default;

            AWSLambdaWrapper.Trace(
                null,
                (_, _) =>
                {
                    Baggage.SetBaggage("key1", "value1");
                    handlerBaggage = Baggage.Current;
                    ExecutionContext.Run(ambientContext, _ => ambientBaggageDuringInvocation = Baggage.Current, null);
                },
                "TestStream",
                this.sampleLambdaContext);

            Assert.Equal("value", handlerBaggage.GetBaggage("ambient"));
            Assert.Equal("value1", handlerBaggage.GetBaggage("key1"));
            Assert.Equal(ambientBaggage, ambientBaggageDuringInvocation);
            Assert.Equal(ambientBaggage, Baggage.Current);
        }
        finally
        {
            Baggage.Current = default;
        }
    }

    private static SQSEvent.SQSMessage CreateSqsMessageWithBaggage(string baggage)
        => new()
        {
            MessageAttributes = new Dictionary<string, SQSEvent.MessageAttribute>
            {
                ["traceparent"] = new SQSEvent.MessageAttribute { StringValue = $"00-{TraceId}-{CustomParentId}-01" },
                ["baggage"] = new SQSEvent.MessageAttribute { StringValue = baggage },
            },
        };

    private static ActivityContext CreateParentContext()
    {
        var traceId = ActivityTraceId.CreateFromString(TraceId.AsSpan());
        var parentId = ActivitySpanId.CreateFromString(CustomParentId.AsSpan());
        return new ActivityContext(traceId, parentId, ActivityTraceFlags.Recorded);
    }

    private void AssertSpanProperties(Activity activity, string parentId)
    {
        Assert.Equal(TraceId, activity.TraceId.ToHexString());
        Assert.Equal(parentId, activity.ParentSpanId.ToHexString());
        Assert.Equal(ActivityTraceFlags.Recorded, activity.ActivityTraceFlags);
        Assert.Equal(ActivityKind.Server, activity.Kind);
        Assert.Equal("testfunction", activity.DisplayName);
        Assert.Equal("OpenTelemetry.Instrumentation.AWSLambda", activity.Source.Name);
        Assert.NotNull(activity.Source.Version);
        Assert.NotEmpty(activity.Source.Version);
        Assert.StartsWith("https://opentelemetry.io/schemas/", activity.Source.TelemetrySchemaUrl);

        // Version should consist of 3 decimals separated by dots followed by optional pre-release suffix
        Assert.Matches(@"^\d+(\.\d+){2}(-.+)?$", activity.Source.Version);
    }

    private void AssertResourceAttributes(Resource? resource)
    {
        Assert.NotNull(resource);

        // The merged schema URL depends on whether the SDK's semantic conventions version matches
        // the one used by the detector: a mismatch yields null, a match retains it.
        Assert.True(
            resource.SchemaUrl is null ||
            resource.SchemaUrl.StartsWith("https://opentelemetry.io/schemas/", StringComparison.Ordinal));

        var resourceAttributes = resource.Attributes.ToDictionary(x => x.Key, x => x.Value);
        Assert.Equal("aws", resourceAttributes[ExpectedSemanticConventions.AttributeCloudProvider]);
        Assert.Equal("us-east-1", resourceAttributes[ExpectedSemanticConventions.AttributeCloudRegion]);
        Assert.Equal("testfunction", resourceAttributes[ExpectedSemanticConventions.AttributeFaasName]);
        Assert.Equal("latest", resourceAttributes[ExpectedSemanticConventions.AttributeFaasVersion]);
        Assert.Equal("2025/07/21/[$LATEST]7b176c212e954e62adfb9b5451cb5374", resourceAttributes[ExpectedSemanticConventions.AttributeFaasInstance]);
        Assert.Equal(134217728L, resourceAttributes[ExpectedSemanticConventions.AttributeFaasMaxMemory]);
        Assert.Equal(
            ["/aws/lambda/testfunction"],
            Assert.IsType<string[]>(resourceAttributes[ExpectedSemanticConventions.AttributeLogGroupNames]));
    }

    private void AssertSpanAttributes(Activity activity)
    {
        Assert.Equal(this.sampleLambdaContext.AwsRequestId, activity.GetTagValue(ExpectedSemanticConventions.AttributeFaasExecution));
        Assert.Equal(this.sampleLambdaContext.InvokedFunctionArn, activity.GetTagValue(ExpectedSemanticConventions.AttributeFaasID));
        Assert.Equal(this.sampleLambdaContext.FunctionName, activity.GetTagValue(ExpectedSemanticConventions.AttributeFaasName));
        Assert.Equal("other", activity.GetTagValue(ExpectedSemanticConventions.AttributeFaasTrigger));
        Assert.Equal("111111111111", activity.GetTagValue(ExpectedSemanticConventions.AttributeCloudAccountID));
        Assert.Equal(this.sampleLambdaContext.LogStreamName, activity.GetTagValue(ExpectedSemanticConventions.AttributeFaasInstance));
        Assert.Equal(this.sampleLambdaContext.MemoryLimitInMB * 1024L * 1024L, activity.GetTagValue(ExpectedSemanticConventions.AttributeFaasMaxMemory));
    }

    private void AssertSpanException(Activity activity, bool recordException)
    {
        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        Assert.Null(activity.StatusDescription);
        Assert.Equal(typeof(Exception).FullName, activity.GetTagValue("error.type"));

        if (recordException)
        {
            var exception = Assert.Single(activity.Events);
            Assert.Equal("exception", exception.Name);
            Assert.Equal("TestException", exception.Tags.SingleOrDefault(t => t.Key.Equals("exception.message")).Value);
        }
        else
        {
            Assert.Empty(activity.Events);
        }
    }

    private static class ExpectedSemanticConventions
    {
        public const string AttributeCloudProvider = "cloud.provider";
        public const string AttributeCloudAccountID = "cloud.account.id";
        public const string AttributeCloudRegion = "cloud.region";
        public const string AttributeFaasColdStart = "faas.coldstart";
        public const string AttributeFaasName = "faas.name";
        public const string AttributeFaasExecution = "faas.invocation.id";
        public const string AttributeFaasID = "cloud.resource_id";
        public const string AttributeFaasTrigger = "faas.trigger";
        public const string AttributeFaasVersion = "faas.version";
        public const string AttributeFaasInstance = "faas.instance.id";
        public const string AttributeFaasMaxMemory = "faas.max_memory";
        public const string AttributeLogGroupNames = "aws.log.group.names";
    }
}

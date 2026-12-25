// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel;
using System.Diagnostics;

#if INSTRUMENTATION_AWSLAMBDA
using OpenTelemetry.Instrumentation.AWSLambda;
#elif INSTRUMENTATION_AWS
using OpenTelemetry.Instrumentation.AWS;
#elif RESOURCES_AWS
using OpenTelemetry.Resources.AWS;
#endif

// disable Style Warnings to improve readability of this specific file.
#pragma warning disable SA1124
#pragma warning disable SA1005
#pragma warning disable SA1514
#pragma warning disable SA1201
#pragma warning disable SA1623

namespace OpenTelemetry.AWS;

/// <summary>
/// Abstracts the complexities of honoring <see cref="SemanticConventionVersion"/>.
/// <para/>
/// Classes emitting attributes can use the extension methods in this class to build
/// a List of <see cref="KeyValuePair{K,V}"/>s containing
/// Attribute Name and Value without needing to know which version of the
/// Semantic Convention to use.
/// <example>
/// Below is a hypothetical example showing how attributes can be constructed.  It is not necessary
/// for this consumer to accommodate differing behavior based on <see cref="SemanticConventionVersion"/>,
/// as that will be handled by the extension methods
/// (ie <see cref="AttributeBuilderImpl.AddAttributeCloudResourceId"/>) themselves.
/// <code>
/// <![CDATA[
/// var resourceAttributes =
///     awsSemanticConventions
///         .AttributeBuilder
///         .AddAttributeCloudResourceId(containerArn)
///         .AddAttributeFoo("value 1")
///         .AddAttributeBar("value 2")
///         .Build();
/// ]]>
/// </code>
/// </example>
/// </summary>
internal partial class AWSSemanticConventions
{
    /// <summary>
    /// Options classes should use this value for initialization.
    /// <para />
    /// Example:
    /// <code>
    /// <![CDATA[
    /// public class AWSLambdaInstrumentationOptions
    /// {
    ///    /// <inheritdoc cref="OpenTelemetry.AWS.SemanticConventionVersion"/>
    ///    public SemanticConventionVersion SemanticConventionVersion { get; set; } = AWSSemanticConventions.DefaultSemanticConventionVersion;
    /// }
    /// ]]>
    /// </code>
    /// </summary>
    /// <remarks>
    /// Per SemanticConventionVersion, default should stay as
    /// <see cref="SemanticConventionVersion.V1_28_0"/> until next major version bump.
    /// </remarks>
    internal const SemanticConventionVersion DefaultSemanticConventionVersion = SemanticConventionVersion.V1_28_0;

    private readonly AWSSemanticConventions_V1_28_0 semanticConventionVersion;

    /// <summary>
    /// Gets a new <see cref="AttributeBuilderImpl"/> to build a List of Attribute KeyValuePairs with.
    /// <para/>
    /// Each access returns a new builder, so the same instance of <see cref="AWSSemanticConventions"/>
    /// can be used to build attributes concurrently (for example for concurrent AWS Lambda invocations).
    /// Hold on to the returned builder until <see cref="AttributeBuilderImpl.Build"/> has been called.
    /// </summary>
    public AttributeBuilderImpl AttributeBuilder => new(this);

    /// <summary>
    /// Gets a new <see cref="ParameterMappingBuilderImpl"/> to build a Dictionary of Attribute Names with.
    /// <para/>
    /// Each access returns a new builder. Hold on to the returned builder until
    /// <see cref="ParameterMappingBuilderImpl.Build"/> has been called.
    /// </summary>
    public ParameterMappingBuilderImpl ParameterMappingBuilder => new(this);

    /// <inheritdoc cref="TagBuilderImpl"/>
    public TagBuilderImpl TagBuilder { get; }

    public Version Version { get; }

    /// <summary>
    /// Returns attribute names whose values must be reported as a <c>string[]</c>
    /// (string array) rather than a plain <c>string</c>, as required by the
    /// OpenTelemetry Semantic Conventions specification.
    /// </summary>
    /// <returns>A collection of attribute names that require array values.</returns>
    public IReadOnlyCollection<string> GetArrayValueAttributeNames()
        => this.semanticConventionVersion.ArrayValueAttributeNames;

    /// <inheritdoc cref="AWSSemanticConventions"/>
    /// <param name="semanticConventionVersion">
    /// Sets the <see cref="SemanticConventionVersion"/> that will be used to resolve attribute names.
    /// </param>
    public AWSSemanticConventions(SemanticConventionVersion semanticConventionVersion = DefaultSemanticConventionVersion)
    {
        this.semanticConventionVersion = CreateSemanticConventionVersion(semanticConventionVersion);
        this.TagBuilder = new(this);
        this.Version = GetVersion(semanticConventionVersion);
    }

    /// <summary>
    /// Build a Dictionary of Attribute Names.
    /// </summary>
    public class ParameterMappingBuilderImpl
    {
        private readonly AWSSemanticConventions awsSemanticConventions;
        private readonly Dictionary<string, string> state = [];

        public ParameterMappingBuilderImpl(AWSSemanticConventions semanticConventions)
        {
            this.awsSemanticConventions = semanticConventions;
        }

        public void Add(string key, string value) => this.state.Add(key, value);

        public IDictionary<string, string> Build() => this.state;

        #region Service Parameter Mapping
        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSDynamoTableName"/>
        public ParameterMappingBuilderImpl AddAttributeAWSDynamoTableName(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSDynamoTableName, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSDynamoAttributeDefinitions"/>
        public ParameterMappingBuilderImpl AddAttributeAWSDynamoAttributeDefinitions(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSDynamoAttributeDefinitions, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSDynamoAttributesToGet"/>
        public ParameterMappingBuilderImpl AddAttributeAWSDynamoAttributesToGet(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSDynamoAttributesToGet, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSDynamoConsistentRead"/>
        public ParameterMappingBuilderImpl AddAttributeAWSDynamoConsistentRead(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSDynamoConsistentRead, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSDynamoConsumedCapacity"/>
        public ParameterMappingBuilderImpl AddAttributeAWSDynamoConsumedCapacity(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSDynamoConsumedCapacity, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSDynamoCount"/>
        public ParameterMappingBuilderImpl AddAttributeAWSDynamoCount(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSDynamoCount, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSDynamoExclusiveStartTable"/>
        public ParameterMappingBuilderImpl AddAttributeAWSDynamoExclusiveStartTable(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSDynamoExclusiveStartTable, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSDynamoGlobalSecondaryIndexUpdates"/>
        public ParameterMappingBuilderImpl AddAttributeAWSDynamoGlobalSecondaryIndexUpdates(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSDynamoGlobalSecondaryIndexUpdates, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSDynamoGlobalSecondaryIndexes"/>
        public ParameterMappingBuilderImpl AddAttributeAWSDynamoGlobalSecondaryIndexes(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSDynamoGlobalSecondaryIndexes, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSDynamoIndexName"/>
        public ParameterMappingBuilderImpl AddAttributeAWSDynamoIndexName(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSDynamoIndexName, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSDynamoItemCollectionMetrics"/>
        public ParameterMappingBuilderImpl AddAttributeAWSDynamoItemCollectionMetrics(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSDynamoItemCollectionMetrics, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSDynamoLimit"/>
        public ParameterMappingBuilderImpl AddAttributeAWSDynamoLimit(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSDynamoLimit, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSDynamoLocalSecondaryIndexes"/>
        public ParameterMappingBuilderImpl AddAttributeAWSDynamoLocalSecondaryIndexes(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSDynamoLocalSecondaryIndexes, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSDynamoProjection"/>
        public ParameterMappingBuilderImpl AddAttributeAWSDynamoProjection(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSDynamoProjection, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSDynamoProvisionedReadCapacity"/>
        public ParameterMappingBuilderImpl AddAttributeAWSDynamoProvisionedReadCapacity(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSDynamoProvisionedReadCapacity, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSDynamoProvisionedWriteCapacity"/>
        public ParameterMappingBuilderImpl AddAttributeAWSDynamoProvisionedWriteCapacity(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSDynamoProvisionedWriteCapacity, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSDynamoScanForward"/>
        public ParameterMappingBuilderImpl AddAttributeAWSDynamoScanForward(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSDynamoScanForward, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSDynamoScannedCount"/>
        public ParameterMappingBuilderImpl AddAttributeAWSDynamoScannedCount(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSDynamoScannedCount, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSDynamoSegment"/>
        public ParameterMappingBuilderImpl AddAttributeAWSDynamoSegment(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSDynamoSegment, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSDynamoSelect"/>
        public ParameterMappingBuilderImpl AddAttributeAWSDynamoSelect(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSDynamoSelect, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSDynamoTableCount"/>
        public ParameterMappingBuilderImpl AddAttributeAWSDynamoTableCount(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSDynamoTableCount, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSDynamoTotalSegments"/>
        public ParameterMappingBuilderImpl AddAttributeAWSDynamoTotalSegments(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSDynamoTotalSegments, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSSQSQueueUrl"/>
        public ParameterMappingBuilderImpl AddAttributeAWSSQSQueueUrl(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSSQSQueueUrl, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSSNSTopicArn"/>
        public ParameterMappingBuilderImpl AddAttributeAWSSNSTopicArn(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSSNSTopicArn, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeGenAiModelId"/>
        public ParameterMappingBuilderImpl AddAttributeGenAiModelId(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeGenAiModelId, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSBedrockAgentId"/>
        public ParameterMappingBuilderImpl AddAttributeAWSBedrockAgentId(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSBedrockAgentId, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSBedrockDataSourceId"/>
        public ParameterMappingBuilderImpl AddAttributeAWSBedrockDataSourceId(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSBedrockDataSourceId, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSBedrockGuardrailId"/>
        public ParameterMappingBuilderImpl AddAttributeAWSBedrockGuardrailId(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSBedrockGuardrailId, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSBedrockKnowledgeBaseId"/>
        public ParameterMappingBuilderImpl AddAttributeAWSBedrockKnowledgeBaseId(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSBedrockKnowledgeBaseId, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSS3BucketName"/>
        public ParameterMappingBuilderImpl AddAttributeAWSS3BucketName(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSS3BucketName, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSS3Key"/>
        public ParameterMappingBuilderImpl AddAttributeAWSS3Key(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSS3Key, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSStepFunctionsStateMachineArn"/>
        public ParameterMappingBuilderImpl AddAttributeAWSStepFunctionsStateMachineArn(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSStepFunctionsStateMachineArn, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSStepFunctionsActivityArn"/>
        public ParameterMappingBuilderImpl AddAttributeAWSStepFunctionsActivityArn(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeAWSStepFunctionsActivityArn, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeMessagingMessageId"/>
        public ParameterMappingBuilderImpl AddAttributeMessageId(string value)
            => this.awsSemanticConventions.AddDic(this, x => x.AttributeMessagingMessageId, value);
        #endregion
    }

    /// <summary>
    /// Build a List of Attribute KeyValuePairs.
    /// </summary>
    public class AttributeBuilderImpl
    {
        private readonly AWSSemanticConventions awsSemanticConventions;

        // Set the initial capacity to prevent array resizing on the hot path: the function attributes
        // built for every AWS Lambda invocation are at most 9 and the HTTP attributes at most 8.
        private readonly List<KeyValuePair<string, object>> state = [with(capacity: 9)];

        public AttributeBuilderImpl(AWSSemanticConventions semanticConventions)
        {
            this.awsSemanticConventions = semanticConventions;
        }

        public void Add(string key, object value) => this.state.Add(new(key, value));

        public List<KeyValuePair<string, object>> Build() => this.state;

        #region Cloud Attributes
        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeCloudAccountID"/>
        public AttributeBuilderImpl AddAttributeCloudAccountID(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeCloudAccountID, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeCloudAvailabilityZone"/>
        public AttributeBuilderImpl AddAttributeCloudAvailabilityZone(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeCloudAvailabilityZone, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeCloudPlatform"/>
        public AttributeBuilderImpl AddAttributeCloudPlatformIsAwsEc2() =>
            this.awsSemanticConventions.Add(this, x => x.AttributeCloudPlatform, x => x.CloudPlatformValuesAwsEc2);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeCloudPlatform"/>
        public AttributeBuilderImpl AddAttributeCloudPlatformIsAwsEcs() =>
            this.awsSemanticConventions.Add(this, x => x.AttributeCloudPlatform, x => x.CloudPlatformValuesAwsEcs);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeCloudPlatform"/>
        public AttributeBuilderImpl AddAttributeCloudPlatformIsAwsEks() =>
            this.awsSemanticConventions.Add(this, x => x.AttributeCloudPlatform, x => x.CloudPlatformValuesAwsEks);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeCloudPlatform"/>
        public AttributeBuilderImpl AddAttributeCloudPlatformIsAwsElasticBeanstalk() =>
            this.awsSemanticConventions.Add(this, x => x.AttributeCloudPlatform, x => x.CloudPlatformValuesAwsElasticBeanstalk);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeCloudProvider"/>
        public AttributeBuilderImpl AddAttributeCloudProviderIsAWS() =>
            this.awsSemanticConventions.Add(this, x => x.AttributeCloudProvider, x => x.CloudProviderValuesAws);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeCloudRegion"/>
        public AttributeBuilderImpl AddAttributeCloudRegion(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeCloudRegion, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeCloudResourceId"/>
        public AttributeBuilderImpl AddAttributeCloudResourceId(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeCloudResourceId, value, addIfEmpty);
        #endregion

        #region Container
        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeContainerID"/>
        public AttributeBuilderImpl AddAttributeContainerId(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeContainerID, value, addIfEmpty);
        #endregion

        #region AWS
        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeEcsContainerArn"/>
        public AttributeBuilderImpl AddAttributeEcsContainerArn(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeEcsContainerArn, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeEcsClusterArn"/>
        public AttributeBuilderImpl AddAttributeEcsClusterArn(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeEcsClusterArn, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeEcsLaunchtype"/>
        public AttributeBuilderImpl AddAttributeEcsLaunchtypeIsEc2() =>
            this.awsSemanticConventions.Add(this, x => x.AttributeEcsLaunchtype, x => x.ValueEcsLaunchTypeEc2);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeEcsLaunchtype"/>
        public AttributeBuilderImpl AddAttributeEcsLaunchtypeIsFargate() =>
            this.awsSemanticConventions.Add(this, x => x.AttributeEcsLaunchtype, x => x.ValueEcsLaunchTypeFargate);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeEcsTaskArn"/>
        public AttributeBuilderImpl AddAttributeEcsTaskArn(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeEcsTaskArn, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeEcsTaskFamily"/>
        public AttributeBuilderImpl AddAttributeEcsTaskFamily(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeEcsTaskFamily, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeEcsTaskRevision"/>
        public AttributeBuilderImpl AddAttributeEcsTaskRevision(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeEcsTaskRevision, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeLogGroupNames"/>
        public AttributeBuilderImpl AddAttributeLogGroupNames(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeLogGroupNames, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeLogGroupArns"/>
        public AttributeBuilderImpl AddAttributeLogGroupArns(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeLogGroupArns, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeLogStreamNames"/>
        public AttributeBuilderImpl AddAttributeLogStreamNames(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeLogStreamNames, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeLogStreamArns"/>
        public AttributeBuilderImpl AddAttributeLogStreamArns(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeLogStreamArns, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSLambdaInvokedArn"/>
        public AttributeBuilderImpl AddAttributeAWSLambdaInvokedArn(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeAWSLambdaInvokedArn, value, addIfEmpty);

        #endregion

        #region Faas
        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeFaasID"/>
        public AttributeBuilderImpl AddAttributeFaasID(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeFaasID, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeFaasExecution"/>
        public AttributeBuilderImpl AddAttributeFaasExecution(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeFaasExecution, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeFaasName"/>
        public AttributeBuilderImpl AddAttributeFaasName(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeFaasName, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeFaasVersion"/>
        public AttributeBuilderImpl AddAttributeFaasVersion(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeFaasVersion, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeFaasTrigger"/>
        public AttributeBuilderImpl AddAttributeFaasTrigger(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeFaasTrigger, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeFaasColdStart"/>
        public AttributeBuilderImpl AddAttributeFaasColdStart(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeFaasColdStart, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeFaasInstance"/>
        public AttributeBuilderImpl AddAttributeFaasInstance(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeFaasInstance, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeFaasMaxMemory"/>
        public AttributeBuilderImpl AddAttributeFaasMaxMemory(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeFaasMaxMemory, value, addIfEmpty);

        #endregion

        #region Host
        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeHostID"/>
        public AttributeBuilderImpl AddAttributeHostID(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeHostID, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeHostType"/>
        public AttributeBuilderImpl AddAttributeHostType(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeHostType, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeHostName"/>
        public AttributeBuilderImpl AddAttributeHostName(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeHostName, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeHostImageId"/>
        public AttributeBuilderImpl AddAttributeHostImageId(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeHostImageId, value, addIfEmpty);

        #endregion

        #region Http

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeHttpScheme"/>
        [Obsolete("Replaced by <c>url.scheme</c> instead.")]
        public AttributeBuilderImpl AddAttributeHttpScheme(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeHttpScheme, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeHttpTarget"/>
        [Obsolete("Split to <c>url.path</c> and `url.query.")]
        public AttributeBuilderImpl AddAttributeHttpTarget(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeHttpTarget, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeHttpMethod"/>
        [Obsolete("Replaced by <c>http.request.method</c>.")]
        public AttributeBuilderImpl AddAttributeHttpMethod(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeHttpMethod, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeHttpRequestMethod"/>
        public AttributeBuilderImpl AddAttributeHttpRequestMethod(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeHttpRequestMethod, value, addIfEmpty);
        #endregion

        #region Net
        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeNetHostName"/>
        [Obsolete("Replaced by <c>server.address</c>.")]
        public AttributeBuilderImpl AddAttributeNetHostName(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeNetHostName, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeNetHostPort"/>
        [Obsolete("Replaced by <c>server.port</c>.")]
        public AttributeBuilderImpl AddAttributeNetHostPort(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeNetHostPort, value, addIfEmpty);
        #endregion

        #region K8s
        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeK8SClusterName"/>
        public AttributeBuilderImpl AddAttributeK8SClusterName(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeK8SClusterName, value, addIfEmpty);
        #endregion

        #region Server
        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeServerAddress"/>
        public AttributeBuilderImpl AddAttributeServerAddress(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeServerAddress, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeServerPort"/>
        public AttributeBuilderImpl AddAttributeServerPort(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeServerPort, value, addIfEmpty);
        #endregion

        #region Service
        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeServiceName"/>
        public AttributeBuilderImpl AddAttributeServiceNameIsAwsElasticBeanstalk() =>
            this.awsSemanticConventions.Add(this, x => x.AttributeServiceName, x => x.ServiceNameValuesAwsElasticBeanstalk);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeServiceNamespace"/>
        public AttributeBuilderImpl AddAttributeServiceNamespace(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeServiceNamespace, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeServiceInstanceID"/>
        public AttributeBuilderImpl AddAttributeServiceInstanceID(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeServiceInstanceID, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeServiceVersion"/>
        public AttributeBuilderImpl AddAttributeServiceVersion(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeServiceVersion, value, addIfEmpty);
        #endregion

        #region Url
        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeUrlPath"/>
        public AttributeBuilderImpl AddAttributeUrlPath(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeUrlPath, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeServiceName"/>
        public AttributeBuilderImpl AddAttributeUrlQuery(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeUrlQuery, value, addIfEmpty);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeUrlScheme"/>
        public AttributeBuilderImpl AddAttributeUrlScheme(object? value, bool addIfEmpty = false) =>
            this.awsSemanticConventions.Add(this, x => x.AttributeUrlScheme, value, addIfEmpty);
        #endregion
    }

    /// <summary>
    /// Add Attributes to <see cref="Activity"/>.
    /// </summary>
    public class TagBuilderImpl
    {
        private readonly AWSSemanticConventions awsSemanticConventions;

        public TagBuilderImpl(AWSSemanticConventions semanticConventions)
        {
            this.awsSemanticConventions = semanticConventions;
        }

        #region AWS

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeDbSystem"/>
        public Activity? SetTagAttributeDbSystemToDynamoDb(Activity? activity)
            => this.awsSemanticConventions.SetTag(activity, x => x.AttributeDbSystem, x => x.AttributeDynamoDb);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeGenAiSystem"/>
        public Activity? SetTagAttributeGenAiSystemToBedrock(Activity? activity)
            => this.awsSemanticConventions.SetTag(activity, x => x.AttributeGenAiSystem, x => x.AttributeAWSBedrock);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeCloudRegion"/>
        public Activity? SetTagAttributeCloudRegion(Activity? activity, object? value)
            => this.awsSemanticConventions.SetTag(activity, x => x.AttributeCloudRegion, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeAWSExtendedRequestId"/>
        public Activity? SetTagAttributeAWSExtendedRequestId(Activity? activity, object? value)
            => this.awsSemanticConventions.SetTag(activity, x => x.AttributeAWSExtendedRequestId, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeGenAiSystem"/>
        public Activity? SetTagAttributeMessagingSystemToSns(Activity? activity)
            => this.awsSemanticConventions.SetTag(activity, x => x.AttributeMessagingSystem, x => x.AttributeAWSSNS);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeGenAiSystem"/>
        public Activity? SetTagAttributeMessagingSystemToSqs(Activity? activity)
            => this.awsSemanticConventions.SetTag(activity, x => x.AttributeMessagingSystem, x => x.AttributeAWSSQS);
        #endregion

        #region Http

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeHttpStatusCode"/>
        [Obsolete("Replaced by <c>http.response.status_code</c>.")]
        public Activity? SetTagAttributeHttpStatusCode(Activity? activity, int value)
            => this.awsSemanticConventions.SetTag(activity, x => x.AttributeHttpStatusCode, value);

        /// <inheritdoc cref="AWSSemanticConventionsBase.AttributeHttpResponseStatusCode"/>
        public Activity? SetTagAttributeHttpResponseStatusCode(Activity? activity, int value)
            => this.awsSemanticConventions.SetTag(activity, x => x.AttributeHttpResponseStatusCode, value);
        #endregion

        #region Messaging

        public Activity? SetTagAttributeMessagingBatchMessageCount(Activity? activity, int value)
            => this.awsSemanticConventions.SetTag(activity, x => x.AttributeMessagingBatchMessageCount, value);

        public Activity? SetTagAttributeMessagingDestinationName(Activity? activity, string value)
            => this.awsSemanticConventions.SetTag(activity, x => x.AttributeMessagingDestinationName, value);

        public Activity? SetTagAttributeMessagingMessageId(Activity? activity, string value)
            => this.awsSemanticConventions.SetTag(activity, x => x.AttributeMessagingMessageId, value);

        public Activity? SetTagAttributeMessagingOperationName(Activity? activity, string value)
            => this.awsSemanticConventions.SetTag(activity, x => x.AttributeMessagingOperationName, value);

        public Activity? SetTagAttributeMessagingOperationType(Activity? activity, string value)
            => this.awsSemanticConventions.SetTag(activity, x => x.AttributeMessagingOperationType, value);

        #endregion

        #region RPC
        public Activity? SetTagAttributeRpcSystemName(Activity? activity)
            => this.awsSemanticConventions.SetTag(activity, x => x.AttributeRpcSystemName, x => x.AttributeRpcSystemNameValue);
        #endregion
    }

    internal static Version GetVersion(SemanticConventionVersion semanticConventionVersion) => semanticConventionVersion switch
    {
        SemanticConventionVersion.Latest or SemanticConventionVersion.V1_45_0 => new(1, 45, 0),
        SemanticConventionVersion.V1_40_0 => new(1, 40, 0),
        SemanticConventionVersion.V1_29_0 => new(1, 29, 0),
        SemanticConventionVersion.V1_28_0 => new(1, 28, 0),
        _ => throw new InvalidEnumArgumentException(nameof(semanticConventionVersion), (int)semanticConventionVersion, typeof(SemanticConventionVersion)),
    };

    private static AWSSemanticConventions_V1_28_0 CreateSemanticConventionVersion(SemanticConventionVersion semanticConventionVersion) => semanticConventionVersion switch
    {
        SemanticConventionVersion.Latest or SemanticConventionVersion.V1_45_0 => new AWSSemanticConventions_V1_45_0(),
        SemanticConventionVersion.V1_40_0 => new AWSSemanticConventions_V1_40_0(),
        SemanticConventionVersion.V1_29_0 => new AWSSemanticConventions_V1_29_0(),
        SemanticConventionVersion.V1_28_0 => new AWSSemanticConventions_V1_28_0(),
        _ => throw new InvalidEnumArgumentException(
                argumentName: nameof(SemanticConventionVersion),
                (int)semanticConventionVersion,
                typeof(SemanticConventionVersion)),
    };

    /// <summary>
    /// Determines whether the value is <see langword="null"/> or formats as an empty string, without
    /// formatting strings or primitive values (such as <see cref="bool"/> and <see cref="long"/>), which
    /// are never empty when formatted.
    /// </summary>
    private static bool IsNullOrEmpty(object? value) => value switch
    {
        null => true,
        string text => text.Length == 0,
        _ when value.GetType().IsPrimitive => false,
        _ => string.IsNullOrEmpty(value.ToString()),
    };

    private AttributeBuilderImpl Add(AttributeBuilderImpl attributes, Func<AWSSemanticConventionsBase, string> attributeNameFunc, Func<AWSSemanticConventionsBase, string> valueFunc) =>
        this.Add(attributes, attributeNameFunc, valueFunc(this.semanticConventionVersion));

    private AttributeBuilderImpl Add(AttributeBuilderImpl attributes, Func<AWSSemanticConventionsBase, string> attributeNameFunc, object? value, bool addIfEmpty = false)
    {
        var attributeName = attributeNameFunc(this.semanticConventionVersion);

        // if attributeName is empty or there is no value, exit
        if (string.IsNullOrEmpty(attributeName) ||
           (!addIfEmpty && IsNullOrEmpty(value)))
        {
            return attributes;
        }

        attributes.Add(attributeName, value ?? string.Empty);

        return attributes;
    }

    private Activity? SetTag(Activity? activity, Func<AWSSemanticConventionsBase, string> attributeNameFunc, Func<AWSSemanticConventionsBase, object?> valueFunc) =>
        this.SetTag(activity, attributeNameFunc, valueFunc(this.semanticConventionVersion));

    private Activity? SetTag(Activity? activity, Func<AWSSemanticConventionsBase, string> attributeNameFunc, object? value)
    {
        var attributeName = attributeNameFunc(this.semanticConventionVersion);

        // if attributeName is empty, exit
        if (string.IsNullOrEmpty(attributeName))
        {
            return activity;
        }

        activity?.SetTag(attributeName, value);

        return activity;
    }

    private ParameterMappingBuilderImpl AddDic(ParameterMappingBuilderImpl dict, Func<AWSSemanticConventionsBase, string> attributeNameFunc, string value)
    {
        var attributeName = attributeNameFunc(this.semanticConventionVersion);

        if (!string.IsNullOrEmpty(attributeName))
        {
            dict.Add(value, attributeName);
        }

        return dict;
    }
}

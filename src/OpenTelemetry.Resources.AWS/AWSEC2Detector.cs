// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

#if NETFRAMEWORK
using System.Net.Http;
#endif
using OpenTelemetry.AWS;
using OpenTelemetry.Resources.AWS.Models;

namespace OpenTelemetry.Resources.AWS;

/// <summary>
/// Resource detector for application running on AWS EC2 instance.
/// </summary>
internal sealed class AWSEC2Detector : IResourceDetector
{
    private const string AWSEC2MetadataTokenTTLHeader = "X-aws-ec2-metadata-token-ttl-seconds";
    private const string AWSEC2MetadataTokenHeader = "X-aws-ec2-metadata-token";
    private const string AWSEC2MetadataTokenUrl = "http://169.254.169.254/latest/api/token";
    private const string AWSEC2HostNameUrl = "http://169.254.169.254/latest/meta-data/hostname";
    private const string AWSEC2IdentityDocumentUrl = "http://169.254.169.254/latest/dynamic/instance-identity/document";

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(1);

    private readonly AWSSemanticConventions semanticConventionBuilder;

    public AWSEC2Detector(AWSSemanticConventions semanticConventionBuilder)
    {
        this.semanticConventionBuilder = semanticConventionBuilder;
    }

    /// <summary>
    /// Detector the required and optional resource attributes from AWS EC2.
    /// </summary>
    /// <returns>Resource with key-value pairs of resource attributes.</returns>
    public Resource Detect()
    {
        try
        {
            // Prevents EC2 related HTTP calls from being instrumented.
            using var scope = SuppressInstrumentationScope.Begin();

            var token = GetAWSEC2Token();
            var identity = GetAWSEC2Identity(token);
            var hostName = GetAWSEC2HostName(token);

            return new Resource(
                this.ExtractResourceAttributes(identity, hostName),
                Internal.SchemaUrls.Get(this.semanticConventionBuilder.Version));
        }
        catch (Exception ex)
        {
            AWSResourcesEventSource.Log.ResourceAttributesExtractException(nameof(AWSEC2Detector), ex);
        }

        return Resource.Empty;
    }

    internal static AWSEC2IdentityDocumentModel? DeserializeResponse(string response) =>
#if NETFRAMEWORK
        ResourceDetectorUtils.DeserializeFromString<AWSEC2IdentityDocumentModel>(response);
#else
        ResourceDetectorUtils.DeserializeFromString(response, SourceGenerationContext.Default.AWSEC2IdentityDocumentModel);
#endif

    internal List<KeyValuePair<string, object>> ExtractResourceAttributes(AWSEC2IdentityDocumentModel? identity, string hostName)
    {
        var resourceAttributes =
            this.semanticConventionBuilder
                .AttributeBuilder
                .AddAttributeCloudProviderIsAWS()
                .AddAttributeCloudPlatformIsAwsEc2()
                .AddAttributeHostName(hostName)
                .AddAttributeCloudAccountID(identity?.AccountId)
                .AddAttributeCloudAvailabilityZone(identity?.AvailabilityZone)
                .AddAttributeHostID(identity?.InstanceId)
                .AddAttributeHostImageId(identity?.ImageId)
                .AddAttributeHostType(identity?.InstanceType)
                .AddAttributeCloudRegion(identity?.Region)
                .AddAttributeCloudResourceId(GetInstanceArn(identity))
                .Build();

        return resourceAttributes;
    }

    /// <summary>
    /// Builds the ARN of the EC2 instance from the instance identity document.
    /// </summary>
    /// <param name="identity">The instance identity document.</param>
    /// <returns>The instance ARN, or <see langword="null"/> if any part of it is not known.</returns>
    private static string? GetInstanceArn(AWSEC2IdentityDocumentModel? identity)
    {
        // https://docs.aws.amazon.com/service-authorization/latest/reference/list_amazonec2.html#amazonec2-resources-for-iam-policies
        if (identity is { Region: { Length: > 0 } region, AccountId: { Length: > 0 } accountId, InstanceId: { Length: > 0 } instanceId })
        {
            return $"arn:{GetPartition(region)}:ec2:{region}:{accountId}:instance/{instanceId}";
        }

        return null;
    }

    private static string GetPartition(string region)
    {
        // The identity document does not include the partition, so derive it from the region.
        // https://docs.aws.amazon.com/IAM/latest/UserGuide/reference-arns.html
        if (region.StartsWith("cn-", StringComparison.Ordinal))
        {
            return "aws-cn";
        }

        if (region.StartsWith("us-gov-", StringComparison.Ordinal))
        {
            return "aws-us-gov";
        }

        if (region.StartsWith("us-iso-", StringComparison.Ordinal))
        {
            return "aws-iso";
        }

        if (region.StartsWith("us-isob-", StringComparison.Ordinal))
        {
            return "aws-iso-b";
        }

        if (region.StartsWith("eu-isoe-", StringComparison.Ordinal))
        {
            return "aws-iso-e";
        }

        if (region.StartsWith("us-isof-", StringComparison.Ordinal))
        {
            return "aws-iso-f";
        }

        if (region.StartsWith("eusc-", StringComparison.Ordinal))
        {
            return "aws-eusc";
        }

        return "aws";
    }

    private static string GetAWSEC2Token()
        => ResourceDetectorUtils.SendOutRequest(AWSEC2MetadataTokenUrl, HttpMethod.Put, new KeyValuePair<string, string>(AWSEC2MetadataTokenTTLHeader, "60"), RequestTimeout);

    private static AWSEC2IdentityDocumentModel? GetAWSEC2Identity(string token)
    {
        var identity = GetIdentityResponse(token);
        var identityDocument = DeserializeResponse(identity);

        return identityDocument;
    }

    private static string GetIdentityResponse(string token)
        => ResourceDetectorUtils.SendOutRequest(AWSEC2IdentityDocumentUrl, HttpMethod.Get, new KeyValuePair<string, string>(AWSEC2MetadataTokenHeader, token), RequestTimeout);

    private static string GetAWSEC2HostName(string token)
        => ResourceDetectorUtils.SendOutRequest(AWSEC2HostNameUrl, HttpMethod.Get, new KeyValuePair<string, string>(AWSEC2MetadataTokenHeader, token), RequestTimeout);
}

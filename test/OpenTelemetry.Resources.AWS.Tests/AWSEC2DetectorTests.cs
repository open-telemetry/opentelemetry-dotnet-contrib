// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

#if NETFRAMEWORK
using System.Net.Http;
#endif
using OpenTelemetry.Resources.AWS.Models;

namespace OpenTelemetry.Resources.AWS.Tests;

public class AWSEC2DetectorTests
{
    private const string AwsEc2InstanceIdUrl = "http://169.254.169.254/latest/meta-data/instance-id";
    private static readonly HttpClient HttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(3),
    };

    public static TheoryData<SemanticConventionVersion> SemanticConventionVersions()
    {
        var data = new TheoryData<SemanticConventionVersion>();

        foreach (var version in Enum.GetValues<SemanticConventionVersion>())
        {
            data.Add(version);
        }

        return data;
    }

    public static async Task<bool> IsRunningOnEC2()
    {
        try
        {
            var instanceId = await HttpClient.GetStringAsync(new Uri(AwsEc2InstanceIdUrl));
            return !string.IsNullOrEmpty(instanceId);
        }
        catch
        {
            return false;
        }
    }

    [Fact]
    public async Task TestDetect()
    {
        var awsEC2Detector = new AWSEC2Detector(
            new OpenTelemetry.AWS.AWSSemanticConventions(
                SemanticConventionVersion.Latest));

        var resource = awsEC2Detector.Detect();

        Assert.NotNull(resource);

        var attributes = resource.Attributes;

        if (!await IsRunningOnEC2())
        {
            Assert.Empty(attributes); // Will be empty as it's not in EC2 environment
            Assert.Null(resource.SchemaUrl);
        }
        else
        {
            Assert.NotEmpty(attributes);
            Assert.StartsWith("https://opentelemetry.io/schemas/", resource.SchemaUrl);
        }
    }

    [Theory]
    [MemberData(nameof(SemanticConventionVersions))]
    public void TestExtractResourceAttributes(SemanticConventionVersion semanticConventionVersion)
    {
        var awsEC2Detector = new AWSEC2Detector(
            new OpenTelemetry.AWS.AWSSemanticConventions(
                semanticConventionVersion));

        var sampleEC2IdentityDocumentModel = new SampleAWSEC2IdentityDocumentModel();
        var hostName = "Test host name";
        var resourceAttributes = awsEC2Detector.ExtractResourceAttributes(sampleEC2IdentityDocumentModel, hostName).ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal("aws", resourceAttributes[ExpectedSemanticConventions.AttributeCloudProvider]);
        Assert.Equal("aws_ec2", resourceAttributes[ExpectedSemanticConventions.AttributeCloudPlatform]);
        Assert.Equal("Test account id", resourceAttributes[ExpectedSemanticConventions.AttributeCloudAccountID]);
        Assert.Equal("Test availability zone", resourceAttributes[ExpectedSemanticConventions.AttributeCloudAvailabilityZone]);
        Assert.Equal("Test instance id", resourceAttributes[ExpectedSemanticConventions.AttributeHostID]);
        Assert.Equal("Test instance type", resourceAttributes[ExpectedSemanticConventions.AttributeHostType]);
        Assert.Equal("Test image id", resourceAttributes[ExpectedSemanticConventions.AttributeHostImageId]);
        Assert.Equal("Test aws region", resourceAttributes[ExpectedSemanticConventions.AttributeCloudRegion]);
        Assert.Equal("Test host name", resourceAttributes[ExpectedSemanticConventions.AttributeHostName]);
        Assert.Equal("arn:aws:ec2:Test aws region:Test account id:instance/Test instance id", resourceAttributes[ExpectedSemanticConventions.AttributeCloudResourceId]);
    }

    [Theory]
    [InlineData("us-east-1", "aws")]
    [InlineData("eu-west-2", "aws")]
    [InlineData("cn-north-1", "aws-cn")]
    [InlineData("us-gov-west-1", "aws-us-gov")]
    [InlineData("us-iso-east-1", "aws-iso")]
    [InlineData("us-isob-east-1", "aws-iso-b")]
    [InlineData("eu-isoe-west-1", "aws-iso-e")]
    [InlineData("us-isof-south-1", "aws-iso-f")]
    [InlineData("eusc-de-east-1", "aws-eusc")]
    public void TestExtractResourceAttributesSetsInstanceArnForPartition(string region, string partition)
    {
        var awsEC2Detector = new AWSEC2Detector(new OpenTelemetry.AWS.AWSSemanticConventions(SemanticConventionVersion.Latest));
        var identity = new AWSEC2IdentityDocumentModel()
        {
            AccountId = "123456789012",
            InstanceId = "i-0123456789abcdef0",
            Region = region,
        };

        var resourceAttributes = awsEC2Detector.ExtractResourceAttributes(identity, "Test host name").ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal($"arn:{partition}:ec2:{region}:123456789012:instance/i-0123456789abcdef0", resourceAttributes[ExpectedSemanticConventions.AttributeCloudResourceId]);
    }

    [Theory]
    [InlineData(null, "123456789012", "i-0123456789abcdef0")]
    [InlineData("", "123456789012", "i-0123456789abcdef0")]
    [InlineData("us-east-1", null, "i-0123456789abcdef0")]
    [InlineData("us-east-1", "", "i-0123456789abcdef0")]
    [InlineData("us-east-1", "123456789012", null)]
    [InlineData("us-east-1", "123456789012", "")]
    public void TestExtractResourceAttributesOmitsInstanceArnWhenPartMissing(string? region, string? accountId, string? instanceId)
    {
        var awsEC2Detector = new AWSEC2Detector(new OpenTelemetry.AWS.AWSSemanticConventions(SemanticConventionVersion.Latest));
        var identity = new AWSEC2IdentityDocumentModel()
        {
            AccountId = accountId,
            InstanceId = instanceId,
            Region = region,
        };

        var resourceAttributes = awsEC2Detector.ExtractResourceAttributes(identity, "Test host name").ToDictionary(x => x.Key, x => x.Value);

        Assert.DoesNotContain(ExpectedSemanticConventions.AttributeCloudResourceId, resourceAttributes.Keys);
    }

    [Fact]
    public void TestExtractResourceAttributesOmitsInstanceArnWithoutIdentity()
    {
        var awsEC2Detector = new AWSEC2Detector(new OpenTelemetry.AWS.AWSSemanticConventions(SemanticConventionVersion.Latest));

        var resourceAttributes = awsEC2Detector.ExtractResourceAttributes(null, "Test host name").ToDictionary(x => x.Key, x => x.Value);

        Assert.DoesNotContain(ExpectedSemanticConventions.AttributeCloudResourceId, resourceAttributes.Keys);
    }

    [Fact]
    public void TestDeserializeResponse()
    {
        var ec2IdentityDocument = "{\"accountId\": \"123456789012\", \"architecture\": \"x86_64\", \"availabilityZone\": \"us-east-1a\", \"billingProducts\": null, \"devpayProductCodes\": null, \"marketplaceProductCodes\": null, \"imageId\": \"ami-12345678901234567\", \"instanceId\": \"i-12345678901234567\", \"instanceType\": \"t2.micro\", \"kernelId\": null, \"pendingTime\": \"2021-08-11T22:41:54Z\", \"privateIp\": \"123.456.789.123\", \"ramdiskId\": null, \"region\": \"us-east-1\", \"version\": \"2021-08-11\"}";

        var ec2IdentityDocumentModel = AWSEC2Detector.DeserializeResponse(ec2IdentityDocument);

        Assert.NotNull(ec2IdentityDocumentModel);
        Assert.Equal("123456789012", ec2IdentityDocumentModel.AccountId);
        Assert.Equal("us-east-1a", ec2IdentityDocumentModel.AvailabilityZone);
        Assert.Equal("i-12345678901234567", ec2IdentityDocumentModel.InstanceId);
        Assert.Equal("t2.micro", ec2IdentityDocumentModel.InstanceType);
        Assert.Equal("ami-12345678901234567", ec2IdentityDocumentModel.ImageId);
        Assert.Equal("us-east-1", ec2IdentityDocumentModel.Region);
    }

    private static class ExpectedSemanticConventions
    {
        public const string AttributeCloudProvider = "cloud.provider";
        public const string AttributeCloudPlatform = "cloud.platform";
        public const string AttributeCloudAccountID = "cloud.account.id";
        public const string AttributeCloudAvailabilityZone = "cloud.availability_zone";
        public const string AttributeCloudRegion = "cloud.region";
        public const string AttributeCloudResourceId = "cloud.resource_id";
        public const string AttributeHostID = "host.id";
        public const string AttributeHostImageId = "host.image.id";
        public const string AttributeHostType = "host.type";
        public const string AttributeHostName = "host.name";
    }
}

// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

#if !NETFRAMEWORK

using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace OpenTelemetry.Resources.AWS.Tests;

// These tests mutate the process-wide ECS_CONTAINER_METADATA_URI[_V4]
// variables, so they share the non-parallel collection with the metadata
// timeout tests that set the same variables.
[Collection(nameof(MetadataEndpointTimeoutTests))]
public class AWSECSDetectorTests
{
    private const string AWSECSMetadataFilePath = "SampleMetadataFiles/testcgroup";
    private const string AWSECSMetadataURLKey = "ECS_CONTAINER_METADATA_URI";
    private const string AWSECSMetadataURLV4Key = "ECS_CONTAINER_METADATA_URI_V4";

    public static TheoryData<SemanticConventionVersion> SemanticConventionVersions()
    {
        var data = new TheoryData<SemanticConventionVersion>();

        foreach (var version in Enum.GetValues<SemanticConventionVersion>())
        {
            data.Add(version);
        }

        return data;
    }

    [Fact]
    public void TestNotOnEcs()
    {
        var ecsResourceDetector = new AWSECSDetector(
            new OpenTelemetry.AWS.AWSSemanticConventions(
                SemanticConventionVersion.Latest));

        var resource = ecsResourceDetector.Detect();

        Assert.NotNull(resource);
        Assert.Null(resource.SchemaUrl);
        Assert.Empty(resource.Attributes);
    }

    [Fact]
    public void TestGetECSContainerId()
        => Assert.Equal("a4d00c9dd675d67f866c786181419e1b44832d4696780152e61afd44a3e02856", AWSECSDetector.GetECSContainerId(AWSECSMetadataFilePath));

    [Fact]
    public void TestEcsMetadataV3()
    {
        using (EnvironmentVariableScope.Create(AWSECSMetadataURLKey, "TestECSURIKey"))
        {
            var ecsResourceDetector = new AWSECSDetector(
                new OpenTelemetry.AWS.AWSSemanticConventions(
                    SemanticConventionVersion.Latest));

            var resource = ecsResourceDetector.Detect();

            Assert.NotNull(resource);
            Assert.StartsWith("https://opentelemetry.io/schemas/", resource.SchemaUrl);

            var resourceAttributes = resource.Attributes.ToDictionary(x => x.Key, x => x.Value);

            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeCloudProvider], "aws");
            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeCloudPlatform], "aws_ecs");
        }
    }

    [Fact]
    public async Task TestEcsMetadataV3WindowsWithoutCgroup()
    {
        // Windows tasks have no /proc/self/cgroup and may only expose the v3
        // metadata endpoint, so container.id must come from DockerId.
        await using var metadataEndpoint = new MockEcsMetadataEndpoint(
            "ecs_metadata/metadatav4-response-container-ec2.json",
            "ecs_metadata/metadatav4-response-task-ec2.json");
        metadataEndpoint.SetContainerJson(
            """{"DockerId":"43481a6ce4842eec8fe72fc28500c6b52edcc0917f105b83379f88cac1ff3946","Name":"app"}""");
        metadataEndpoint.SetTaskJson(
            """{"Cluster":"default","TaskARN":"arn:aws:ecs:us-east-2:012345678910:task/9781c248-0edd-4cdb-9a93-f63cb662a5d3","Family":"app","Revision":"5","AvailabilityZone":"us-east-2b"}""");
        using var cgroupFile = new TempFile("0::/");

        // Windows has no cgroup file at all, so reading it throws instead of
        // returning no container id. Detection must carry on to the v3 endpoint.
        File.Delete(cgroupFile.FilePath);

        using (EnvironmentVariableScope.Create(
            (AWSECSMetadataURLKey, metadataEndpoint.Address.ToString()),
            (AWSECSMetadataURLV4Key, null)))
        {
            var ecsResourceDetector = new AWSECSDetector(
                new OpenTelemetry.AWS.AWSSemanticConventions(SemanticConventionVersion.Latest),
                cgroupFile.FilePath);

            var resourceAttributes = ecsResourceDetector.Detect().Attributes.ToDictionary(x => x.Key, x => x.Value);

            Assert.Equal("aws", resourceAttributes[ExpectedSemanticConventions.AttributeCloudProvider]);
            Assert.Equal("aws_ecs", resourceAttributes[ExpectedSemanticConventions.AttributeCloudPlatform]);
            Assert.Equal(
                "43481a6ce4842eec8fe72fc28500c6b52edcc0917f105b83379f88cac1ff3946",
                resourceAttributes[ExpectedSemanticConventions.AttributeContainerId]);
            Assert.Equal(
                "arn:aws:ecs:us-east-2:012345678910:cluster/default",
                resourceAttributes[ExpectedSemanticConventions.AttributeEcsClusterArn]);
            Assert.Equal(
                "arn:aws:ecs:us-east-2:012345678910:task/9781c248-0edd-4cdb-9a93-f63cb662a5d3",
                resourceAttributes[ExpectedSemanticConventions.AttributeEcsTaskArn]);
            Assert.Equal("app", resourceAttributes[ExpectedSemanticConventions.AttributeEcsTaskFamily]);
            Assert.Equal("5", resourceAttributes[ExpectedSemanticConventions.AttributeEcsTaskRevision]);
            Assert.Equal("us-east-2b", resourceAttributes[ExpectedSemanticConventions.AttributeCloudAvailabilityZone]);
            Assert.Equal("us-east-2", resourceAttributes[ExpectedSemanticConventions.AttributeCloudRegion]);
            Assert.Equal("012345678910", resourceAttributes[ExpectedSemanticConventions.AttributeCloudAccountID]);
        }
    }

    [Fact]
    public async Task TestEcsMetadataV3SkipsContainerRequestWhenContainerIdKnown()
    {
        await using var metadataEndpoint = new MockEcsMetadataEndpoint(
            "ecs_metadata/metadatav4-response-container-ec2.json",
            "ecs_metadata/metadatav4-response-task-ec2.json");

        // The container response would fail to parse, so the task attributes
        // below can only be present if it was never requested.
        metadataEndpoint.SetContainerJson("{");
        metadataEndpoint.SetTaskJson(
            """{"Cluster":"default","TaskARN":"arn:aws:ecs:us-east-2:012345678910:task/9781c248-0edd-4cdb-9a93-f63cb662a5d3","Family":"app","Revision":"5"}""");
        using var cgroupFile = new TempFile("13:name=systemd:/docker/a4d00c9dd675d67f866c786181419e1b44832d4696780152e61afd44a3e02856");

        using (EnvironmentVariableScope.Create(
            (AWSECSMetadataURLKey, metadataEndpoint.Address.ToString()),
            (AWSECSMetadataURLV4Key, null)))
        {
            var ecsResourceDetector = new AWSECSDetector(
                new OpenTelemetry.AWS.AWSSemanticConventions(SemanticConventionVersion.Latest),
                cgroupFile.FilePath);

            var resourceAttributes = ecsResourceDetector.Detect().Attributes.ToDictionary(x => x.Key, x => x.Value);

            Assert.Equal(
                "a4d00c9dd675d67f866c786181419e1b44832d4696780152e61afd44a3e02856",
                resourceAttributes[ExpectedSemanticConventions.AttributeContainerId]);
            Assert.Equal("app", resourceAttributes[ExpectedSemanticConventions.AttributeEcsTaskFamily]);
        }
    }

    [Theory]
    [MemberData(nameof(SemanticConventionVersions))]
    public async Task TestEcsMetadataV4Ec2(SemanticConventionVersion semanticConventionVersion)
    {
        var source = new CancellationTokenSource();
        var token = source.Token;

        await using var metadataEndpoint = new MockEcsMetadataEndpoint(
            "ecs_metadata/metadatav4-response-container-ec2.json",
            "ecs_metadata/metadatav4-response-task-ec2.json");
        using var cgroupFile = new TempFile("0::/");

        using (EnvironmentVariableScope.Create(AWSECSMetadataURLV4Key, metadataEndpoint.Address.ToString()))
        {
            var ecsResourceDetector = new AWSECSDetector(
                new OpenTelemetry.AWS.AWSSemanticConventions(
                    semanticConventionVersion),
                cgroupFile.FilePath);

            var resource = ecsResourceDetector.Detect();

            Assert.NotNull(resource);
            Assert.StartsWith("https://opentelemetry.io/schemas/", resource.SchemaUrl);

            var resourceAttributes = resource.Attributes.ToDictionary(x => x.Key, x => x.Value);

            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeCloudProvider], "aws");
            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeCloudPlatform], "aws_ecs");
            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeCloudAccountID], "111122223333");
            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeCloudAvailabilityZone], "us-west-2d");
            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeCloudRegion], "us-west-2");
            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeCloudResourceId], "arn:aws:ecs:us-west-2:111122223333:container/0206b271-b33f-47ab-86c6-a0ba208a70a9");
            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeEcsClusterArn], "arn:aws:ecs:us-west-2:111122223333:cluster/default");
            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeEcsContainerArn], "arn:aws:ecs:us-west-2:111122223333:container/0206b271-b33f-47ab-86c6-a0ba208a70a9");
            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeEcsLaunchtype], "ec2");
            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeEcsTaskArn], "arn:aws:ecs:us-west-2:111122223333:task/default/158d1c8083dd49d6b527399fd6414f5c");
            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeEcsTaskFamily], "curltest");
            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeEcsTaskRevision], "26");
#pragma warning disable CA1861 // Avoid constant arrays as arguments
            Assert.NotStrictEqual(resourceAttributes[ExpectedSemanticConventions.AttributeLogGroupNames], new string[] { "/ecs/metadata" });
            Assert.NotStrictEqual(resourceAttributes[ExpectedSemanticConventions.AttributeLogGroupArns], new string[] { "arn:aws:logs:us-west-2:111122223333:log-group:/ecs/metadata" });
            Assert.NotStrictEqual(resourceAttributes[ExpectedSemanticConventions.AttributeLogStreamNames], new string[] { "ecs/curl/8f03e41243824aea923aca126495f665" });
            Assert.NotStrictEqual(resourceAttributes[ExpectedSemanticConventions.AttributeLogStreamArns], new string[] { "arn:aws:logs:us-west-2:111122223333:log-group:/ecs/metadata:log-stream:ecs/curl/8f03e41243824aea923aca126495f665" });
#pragma warning restore CA1861 // Avoid constant arrays as arguments

            Assert.Equal(
                "ea32192c8553fbff06c9340478a2ff089b2bb5646fb718b4ee206641c9086d66",
                resourceAttributes[ExpectedSemanticConventions.AttributeContainerId]);
        }
    }

    [Theory]
    [MemberData(nameof(SemanticConventionVersions))]
    public async Task TestEcsMetadataV4Fargate(SemanticConventionVersion semanticConventionVersion)
    {
        var source = new CancellationTokenSource();
        var token = source.Token;

        await using var metadataEndpoint = new MockEcsMetadataEndpoint(
            "ecs_metadata/metadatav4-response-container-fargate.json",
            "ecs_metadata/metadatav4-response-task-fargate.json");
        using var cgroupFile = new TempFile("0::/");

        using (EnvironmentVariableScope.Create(AWSECSMetadataURLV4Key, metadataEndpoint.Address.ToString()))
        {
            var ecsResourceDetector = new AWSECSDetector(
                new OpenTelemetry.AWS.AWSSemanticConventions(
                    semanticConventionVersion),
                cgroupFile.FilePath);

            var resource = ecsResourceDetector.Detect();

            Assert.NotNull(resource);
            Assert.StartsWith("https://opentelemetry.io/schemas/", resource.SchemaUrl);

            var resourceAttributes = resource.Attributes.ToDictionary(x => x.Key, x => x.Value);

            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeCloudProvider], "aws");
            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeCloudPlatform], "aws_ecs");
            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeCloudAccountID], "111122223333");
            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeCloudAvailabilityZone], "us-west-2a");
            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeCloudRegion], "us-west-2");
            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeCloudResourceId], "arn:aws:ecs:us-west-2:111122223333:container/05966557-f16c-49cb-9352-24b3a0dcd0e1");
            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeEcsClusterArn], "arn:aws:ecs:us-west-2:111122223333:cluster/default");
            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeEcsContainerArn], "arn:aws:ecs:us-west-2:111122223333:container/05966557-f16c-49cb-9352-24b3a0dcd0e1");
            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeEcsLaunchtype], "fargate");
            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeEcsTaskArn], "arn:aws:ecs:us-west-2:111122223333:task/default/e9028f8d5d8e4f258373e7b93ce9a3c3");
            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeEcsTaskFamily], "curltest");
            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeEcsTaskRevision], "3");
#pragma warning disable CA1861 // Avoid constant arrays as arguments
            Assert.NotStrictEqual(resourceAttributes[ExpectedSemanticConventions.AttributeLogGroupNames], new string[] { "/ecs/containerlogs" });
            Assert.NotStrictEqual(resourceAttributes[ExpectedSemanticConventions.AttributeLogGroupArns], new string[] { "arn:aws:logs:us-west-2:111122223333:log-group:/ecs/containerlogs" });
            Assert.NotStrictEqual(resourceAttributes[ExpectedSemanticConventions.AttributeLogStreamNames], new string[] { "ecs/curl/cd189a933e5849daa93386466019ab50" });
            Assert.NotStrictEqual(resourceAttributes[ExpectedSemanticConventions.AttributeLogStreamArns], new string[] { "arn:aws:logs:us-west-2:111122223333:log-group:/ecs/containerlogs:log-stream:ecs/curl/cd189a933e5849daa93386466019ab50" });
#pragma warning restore CA1861 // Avoid constant arrays as arguments

            Assert.Equal(
                "cd189a933e5849daa93386466019ab50-2495160603",
                resourceAttributes[ExpectedSemanticConventions.AttributeContainerId]);
        }
    }

    [Fact]
    public async Task TestEcsMetadataV4Ec2WithInvalidContainerArn()
    {
        await using var metadataEndpoint = new MockEcsMetadataEndpoint(
            "ecs_metadata/metadatav4-response-container-ec2-invalid-container-arn.json",
            "ecs_metadata/metadatav4-response-task-ec2.json");

        using (EnvironmentVariableScope.Create(AWSECSMetadataURLV4Key, metadataEndpoint.Address.ToString()))
        {
            var ecsResourceDetector = new AWSECSDetector(
                new OpenTelemetry.AWS.AWSSemanticConventions(
                    SemanticConventionVersion.Latest));

            var resource = ecsResourceDetector.Detect();

            Assert.NotNull(resource);
            Assert.StartsWith("https://opentelemetry.io/schemas/", resource.SchemaUrl);

            var resourceAttributes = resource.Attributes.ToDictionary(x => x.Key, x => x.Value);

            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeCloudProvider], "aws");
            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeCloudPlatform], "aws_ecs");
            Assert.DoesNotContain(ExpectedSemanticConventions.AttributeCloudResourceId, resourceAttributes.Keys);
            Assert.DoesNotContain(ExpectedSemanticConventions.AttributeEcsClusterArn, resourceAttributes.Keys);
            Assert.DoesNotContain(ExpectedSemanticConventions.AttributeEcsContainerArn, resourceAttributes.Keys);
        }
    }

    [Fact]
    public async Task TestEcsMetadataV4ContainerIdFromCgroupTakesPrecedence()
    {
        await using var metadataEndpoint = new MockEcsMetadataEndpoint(
            "ecs_metadata/metadatav4-response-container-fargate.json",
            "ecs_metadata/metadatav4-response-task-fargate.json");

        using var cgroupFile = new TempFile("13:name=systemd:/docker/a4d00c9dd675d67f866c786181419e1b44832d4696780152e61afd44a3e02856");

        using (EnvironmentVariableScope.Create(AWSECSMetadataURLV4Key, metadataEndpoint.Address.ToString()))
        {
            var ecsResourceDetector = new AWSECSDetector(
                new OpenTelemetry.AWS.AWSSemanticConventions(SemanticConventionVersion.Latest),
                cgroupFile.FilePath);

            var resource = ecsResourceDetector.Detect();

            var resourceAttributes = resource.Attributes.ToDictionary(x => x.Key, x => x.Value);

            Assert.Equal("a4d00c9dd675d67f866c786181419e1b44832d4696780152e61afd44a3e02856", resourceAttributes[ExpectedSemanticConventions.AttributeContainerId]);
        }
    }

    [Fact]
    public async Task TestEcsMetadataV4ContainerIdFallbackWithInvalidTaskResponse()
    {
        await using var metadataEndpoint = new MockEcsMetadataEndpoint(
            "ecs_metadata/metadatav4-response-container-fargate.json",
            "ecs_metadata/metadatav4-response-task-fargate.json");
        metadataEndpoint.SetTaskJson("{");
        using var cgroupFile = new TempFile("0::/");

        using (EnvironmentVariableScope.Create(AWSECSMetadataURLV4Key, metadataEndpoint.Address.ToString()))
        {
            var ecsResourceDetector = new AWSECSDetector(
                new OpenTelemetry.AWS.AWSSemanticConventions(SemanticConventionVersion.Latest),
                cgroupFile.FilePath);

            var resourceAttributes = ecsResourceDetector.Detect().Attributes.ToDictionary(x => x.Key, x => x.Value);

            Assert.Equal(
                "cd189a933e5849daa93386466019ab50-2495160603",
                resourceAttributes[ExpectedSemanticConventions.AttributeContainerId]);
            Assert.DoesNotContain(ExpectedSemanticConventions.AttributeEcsTaskArn, resourceAttributes.Keys);
        }
    }

    [Fact]
    public async Task TestEcsMetadataV4IgnoresNonStringDockerId()
    {
        const string ContainerArn = "arn:aws:ecs:us-west-2:111122223333:container/05966557-f16c-49cb-9352-24b3a0dcd0e1";
        await using var metadataEndpoint = new MockEcsMetadataEndpoint(
            "ecs_metadata/metadatav4-response-container-fargate.json",
            "ecs_metadata/metadatav4-response-task-fargate.json");
        metadataEndpoint.SetContainerJson($$"""{"DockerId":123,"ContainerARN":"{{ContainerArn}}"}""");
        using var cgroupFile = new TempFile("0::/");

        using (EnvironmentVariableScope.Create(AWSECSMetadataURLV4Key, metadataEndpoint.Address.ToString()))
        {
            var ecsResourceDetector = new AWSECSDetector(
                new OpenTelemetry.AWS.AWSSemanticConventions(SemanticConventionVersion.Latest),
                cgroupFile.FilePath);

            var resourceAttributes = ecsResourceDetector.Detect().Attributes.ToDictionary(x => x.Key, x => x.Value);

            Assert.DoesNotContain(ExpectedSemanticConventions.AttributeContainerId, resourceAttributes.Keys);
            Assert.Equal(ContainerArn, resourceAttributes[ExpectedSemanticConventions.AttributeEcsContainerArn]);
        }
    }

    [Fact]
    public async Task TestResponseBodyIsBeyondSizeLimit()
    {
        var source = new CancellationTokenSource();
        var token = source.Token;

        await using var metadataEndpoint = new MockEcsMetadataEndpoint(
            "ecs_metadata/metadatav4-response-container-fargate.json",
            "ecs_metadata/metadatav4-response-task-fargate.json");

        const int ResponseSize = 10 * 1024 * 1024; // 10 MB

        metadataEndpoint.SetContainerJson(new string('a', ResponseSize));
        metadataEndpoint.SetTaskJson(new string('b', ResponseSize));

        using (EnvironmentVariableScope.Create(AWSECSMetadataURLV4Key, metadataEndpoint.Address.ToString()))
        {
            var ecsResourceDetector = new AWSECSDetector(
                new OpenTelemetry.AWS.AWSSemanticConventions(
                    SemanticConventionVersion.Latest));

            var resource = ecsResourceDetector.Detect();

            Assert.NotNull(resource);
            Assert.StartsWith("https://opentelemetry.io/schemas/", resource.SchemaUrl);

            var resourceAttributes = resource.Attributes.ToDictionary(x => x.Key, x => x.Value);

            Assert.Equal(2, resourceAttributes.Count);
            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeCloudProvider], "aws");
            Assert.Equal(resourceAttributes[ExpectedSemanticConventions.AttributeCloudPlatform], "aws_ecs");
        }
    }

    internal class MockEcsMetadataEndpoint : IAsyncDisposable
    {
        public readonly Uri Address;
        private readonly IHost host;

        private string? containerJson;
        private string? taskJson;

        public MockEcsMetadataEndpoint(string containerJsonPath, string taskJsonPath)
        {
            this.host = new HostBuilder()
                .ConfigureWebHost(builder => builder
                .UseKestrel()
                .UseUrls("http://127.0.0.1:0") // Use random localhost port
                .Configure(app =>
            {
                app.Run(async context =>
                {
                    if (context.Request.Method == HttpMethods.Get && context.Request.Path == "/")
                    {
                        this.containerJson ??= await File.ReadAllTextAsync(Path.Combine(Environment.CurrentDirectory, containerJsonPath));

                        var data = Encoding.UTF8.GetBytes(this.containerJson);
                        context.Response.ContentType = "application/json";
                        await context.Response.Body.WriteAsync(data);
                    }
                    else if (context.Request.Method == HttpMethods.Get && context.Request.Path == "/task")
                    {
                        this.taskJson ??= await File.ReadAllTextAsync(Path.Combine(Environment.CurrentDirectory, taskJsonPath));

                        var data = Encoding.UTF8.GetBytes(this.taskJson);
                        context.Response.ContentType = "application/json";
                        await context.Response.Body.WriteAsync(data);
                    }
                    else
                    {
                        context.Response.StatusCode = StatusCodes.Status404NotFound;
                        await context.Response.WriteAsync("Not found");
                    }
                });
            })).Build();
            this.host.Start();

            var server = this.host.Services.GetRequiredService<IServer>();
            this.Address = new Uri(server.Features.Get<IServerAddressesFeature>()!.Addresses.First());
        }

        public void SetContainerJson(string containerJson) => this.containerJson = containerJson;

        public void SetTaskJson(string taskJson) => this.taskJson = taskJson;

        public async ValueTask DisposeAsync() =>
            await this.DisposeAsyncCore();

        protected virtual async ValueTask DisposeAsyncCore() =>
            await this.host.StopAsync();
    }

    private static class ExpectedSemanticConventions
    {
        public const string AttributeCloudProvider = "cloud.provider";
        public const string AttributeCloudPlatform = "cloud.platform";
        public const string AttributeCloudAccountID = "cloud.account.id";
        public const string AttributeCloudAvailabilityZone = "cloud.availability_zone";
        public const string AttributeCloudRegion = "cloud.region";
        public const string AttributeCloudResourceId = "cloud.resource_id";
        public const string AttributeContainerId = "container.id";
        public const string AttributeEcsClusterArn = "aws.ecs.cluster.arn";
        public const string AttributeEcsContainerArn = "aws.ecs.container.arn";
        public const string AttributeEcsLaunchtype = "aws.ecs.launchtype";
        public const string AttributeEcsTaskArn = "aws.ecs.task.arn";
        public const string AttributeEcsTaskFamily = "aws.ecs.task.family";
        public const string AttributeEcsTaskRevision = "aws.ecs.task.revision";
        public const string AttributeLogGroupArns = "aws.log.group.arns";
        public const string AttributeLogGroupNames = "aws.log.group.names";
        public const string AttributeLogStreamArns = "aws.log.stream.arns";
        public const string AttributeLogStreamNames = "aws.log.stream.names";
    }

    private sealed class TempFile : IDisposable
    {
        public TempFile(string contents)
        {
            this.FilePath = Path.GetTempFileName();
            File.WriteAllText(this.FilePath, contents);
        }

        public string FilePath { get; }

        public void Dispose() => File.Delete(this.FilePath);
    }
}
#endif

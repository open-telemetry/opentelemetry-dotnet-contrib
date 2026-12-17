// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.Tracing;
using Google.Api.Gax;
using OpenTelemetry.Tests;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Resources.Gcp.Tests;

public class GcpResourceDetectorTests
{
    private const string ExecutionEnvVar = "CLOUD_RUN_EXECUTION";
    private const string TaskIndexEnvVar = "CLOUD_RUN_TASK_INDEX";

    [Fact]
    public void GcpResourceDetectorHandlesFailure()
    {
        var resource = ResourceBuilder.CreateEmpty()
            .AddGcpDetector()
            .Build();

        Assert.NotNull(resource);
        Assert.Null(resource.SchemaUrl);
    }

    [Fact]
    public void TestExtractGkeResourceAttributes()
    {
        var details = new GkePlatformDetails(
            metadataJson: "json",
            projectId: "projectId",
            clusterName: "clusterName",
            location: "europe-west1-b",
            hostName: "hostName",
            instanceId: "instanceId",
            zone: "projects/12345/zones/europe-west1-b",
            namespaceId: "namespaceId",
            podId: "podId",
            containerName: "containerName",
            clusterLocation: "us-central1-c");
        var platform = new Platform(details);
        var attrs = GcpResourceDetector.ExtractGkeResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);
        Assert.NotNull(attrs);
        Assert.Equal(10, attrs.Count);
        Assert.Equal("//container.googleapis.com/projects/projectId/locations/us-central1-c/clusters/clusterName", attrs[ResourceSemanticConventions.AttributeCloudResourceId]);
        Assert.Equal(ResourceAttributeConstants.GcpCloudProviderValue, attrs[ResourceSemanticConventions.AttributeCloudProvider]);
        Assert.Equal("projectId", attrs[ResourceSemanticConventions.AttributeCloudAccount]);
        Assert.Equal(ResourceAttributeConstants.GcpGkePlatformValue, attrs[ResourceSemanticConventions.AttributeCloudPlatform]);
        Assert.Equal("us-central1-c", attrs[ResourceSemanticConventions.AttributeCloudAvailabilityZone]);
        Assert.Equal("us-central1", attrs[ResourceSemanticConventions.AttributeCloudRegion]);
        Assert.Equal("instanceId", attrs[ResourceSemanticConventions.AttributeHostId]);
        Assert.Equal("clusterName", attrs[ResourceSemanticConventions.AttributeK8sCluster]);
        Assert.Equal("namespaceId", attrs[ResourceSemanticConventions.AttributeK8sNamespace]);
        Assert.Equal("hostName", attrs[ResourceSemanticConventions.AttributeK8sPod]);
    }

    [Theory]
    [InlineData("us-central1-c", "us-central1")]
    [InlineData("europe-west3-c", "europe-west3")]
    [InlineData("northamerica-northeast2-b", "northamerica-northeast2")]
    [InlineData("us-west4-ai2b", "us-west4")]
    public void TestExtractGkeResourceAttributesZonalCluster(string clusterLocation, string expectedRegion)
    {
        var details = new GkePlatformDetails(
            metadataJson: "json",
            projectId: "projectId",
            clusterName: "clusterName",
            location: "europe-west1-b",
            hostName: "hostName",
            instanceId: "instanceId",
            zone: "projects/12345/zones/europe-west1-b",
            namespaceId: "namespaceId",
            podId: "podId",
            containerName: "containerName",
            clusterLocation: clusterLocation);
        var platform = new Platform(details);

        var attrs = GcpResourceDetector.ExtractGkeResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal(10, attrs.Count);
        Assert.Equal($"//container.googleapis.com/projects/projectId/locations/{clusterLocation}/clusters/clusterName", attrs[ResourceSemanticConventions.AttributeCloudResourceId]);
        Assert.Equal(clusterLocation, attrs[ResourceSemanticConventions.AttributeCloudAvailabilityZone]);
        Assert.Equal(expectedRegion, attrs[ResourceSemanticConventions.AttributeCloudRegion]);
        Assert.Equal("namespaceId", attrs[ResourceSemanticConventions.AttributeK8sNamespace]);
        Assert.Equal("hostName", attrs[ResourceSemanticConventions.AttributeK8sPod]);
    }

    [Theory]
    [InlineData("us-central1")]
    [InlineData("europe-west3")]
    [InlineData("northamerica-northeast2")]
    public void TestExtractGkeResourceAttributesRegionalCluster(string clusterLocation)
    {
        var details = new GkePlatformDetails(
            metadataJson: "json",
            projectId: "projectId",
            clusterName: "clusterName",
            location: "europe-west1-b",
            hostName: "hostName",
            instanceId: "instanceId",
            zone: "projects/12345/zones/europe-west1-b",
            namespaceId: "namespaceId",
            podId: "podId",
            containerName: "containerName",
            clusterLocation: clusterLocation);
        var platform = new Platform(details);

        var attrs = GcpResourceDetector.ExtractGkeResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal(9, attrs.Count);
        Assert.Equal($"//container.googleapis.com/projects/projectId/locations/{clusterLocation}/clusters/clusterName", attrs[ResourceSemanticConventions.AttributeCloudResourceId]);
        Assert.Equal(clusterLocation, attrs[ResourceSemanticConventions.AttributeCloudRegion]);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeCloudAvailabilityZone, attrs.Keys);
        Assert.Equal("namespaceId", attrs[ResourceSemanticConventions.AttributeK8sNamespace]);
        Assert.Equal("hostName", attrs[ResourceSemanticConventions.AttributeK8sPod]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("us")]
    [InlineData("uscentral1c")]
    [InlineData("-")]
    [InlineData("-central1")]
    [InlineData("us-")]
    [InlineData("-central1-c")]
    [InlineData("us-central1-")]
    [InlineData("us--c")]
    [InlineData("us--central1-c")]
    [InlineData("us-central1-c-extra")]
    [InlineData("projects/12345/zones/us-central1-a")]
    [InlineData("us-central1 ")]
    [InlineData(" us-central1")]
    [InlineData("us-central1!")]
    [InlineData("us-central1-?")]
    [InlineData("US-CENTRAL1")]
    public void TestExtractGkeResourceAttributesMalformedClusterLocation(string clusterLocation)
    {
        var details = new GkePlatformDetails(
            metadataJson: "json",
            projectId: "projectId",
            clusterName: "clusterName",
            location: "europe-west1-b",
            hostName: "hostName",
            instanceId: "instanceId",
            zone: "projects/12345/zones/europe-west1-b",
            namespaceId: "namespaceId",
            podId: "podId",
            containerName: "containerName",
            clusterLocation: clusterLocation);
        var platform = new Platform(details);

        var attrs = GcpResourceDetector.ExtractGkeResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal(7, attrs.Count);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeCloudResourceId, attrs.Keys);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeCloudAvailabilityZone, attrs.Keys);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeCloudRegion, attrs.Keys);
        Assert.Equal("instanceId", attrs[ResourceSemanticConventions.AttributeHostId]);
        Assert.Equal("clusterName", attrs[ResourceSemanticConventions.AttributeK8sCluster]);
        Assert.Equal("namespaceId", attrs[ResourceSemanticConventions.AttributeK8sNamespace]);
        Assert.Equal("hostName", attrs[ResourceSemanticConventions.AttributeK8sPod]);
    }

    [Theory]
    [InlineData("us-central1", null, "us-central1")]
    [InlineData("us-central1-c", "us-central1-c", "us-central1")]
    [InlineData("us-west4-ai2b", "us-west4-ai2b", "us-west4")]
    public void DetectGkePlatformFromMetadataJsonSetsClusterLocationAttributes(
        string clusterLocation,
        string? expectedZone,
        string expectedRegion)
    {
        var metadataJson = $$"""
            {
                "project": { "projectId": "my-project" },
                "instance": {
                    "id": "1472385723456792345",
                    "zone": "projects/1234567890/zones/europe-west1-b",
                    "attributes": {
                        "cluster-name": "my-cluster",
                        "cluster-location": "{{clusterLocation}}"
                    }
                }
            }
            """;
        var kubernetesData = new GkePlatformDetails.KubernetesData
        {
            PodName = "my-pod",
            NamespaceName = "my-namespace",
        };
        var details = GkePlatformDetails.TryLoad(metadataJson, kubernetesData);
        Assert.NotNull(details);

        var resource = GcpResourceDetector.Detect(new Platform(details));

        Assert.NotNull(resource);
        Assert.NotNull(resource.SchemaUrl);

        var actual = resource.Attributes.ToDictionary(x => x.Key, x => x.Value);
        Assert.Equal(expectedZone != null ? 10 : 9, actual.Count);
        Assert.Equal($"//container.googleapis.com/projects/my-project/locations/{clusterLocation}/clusters/my-cluster", actual[ResourceSemanticConventions.AttributeCloudResourceId]);
        Assert.Equal(ResourceAttributeConstants.GcpCloudProviderValue, actual[ResourceSemanticConventions.AttributeCloudProvider]);
        Assert.Equal("my-project", actual[ResourceSemanticConventions.AttributeCloudAccount]);
        Assert.Equal(ResourceAttributeConstants.GcpGkePlatformValue, actual[ResourceSemanticConventions.AttributeCloudPlatform]);
        Assert.Equal(expectedRegion, actual[ResourceSemanticConventions.AttributeCloudRegion]);
        if (expectedZone != null)
        {
            Assert.Equal(expectedZone, actual[ResourceSemanticConventions.AttributeCloudAvailabilityZone]);
        }
        else
        {
            Assert.DoesNotContain(ResourceSemanticConventions.AttributeCloudAvailabilityZone, actual.Keys);
        }

        Assert.Equal("1472385723456792345", actual[ResourceSemanticConventions.AttributeHostId]);
        Assert.Equal("my-cluster", actual[ResourceSemanticConventions.AttributeK8sCluster]);
        Assert.Equal("my-namespace", actual[ResourceSemanticConventions.AttributeK8sNamespace]);
        Assert.Equal("my-pod", actual[ResourceSemanticConventions.AttributeK8sPod]);
    }

    [Fact]
    public void TestExtractGkeResourceAttributesWithoutGkeDetails()
    {
        var platform = new Platform(new CloudRunJobPlatformDetails("{}", "projectId", "us-central1-a", "jobName"));
        Assert.Null(platform.GkeDetails);

        var actual = GcpResourceDetector.ExtractGkeResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal(3, actual.Count);
        Assert.Equal(ResourceAttributeConstants.GcpCloudProviderValue, actual[ResourceSemanticConventions.AttributeCloudProvider]);
        Assert.Equal("projectId", actual[ResourceSemanticConventions.AttributeCloudAccount]);
        Assert.Equal(ResourceAttributeConstants.GcpGkePlatformValue, actual[ResourceSemanticConventions.AttributeCloudPlatform]);
    }

    [Fact]
    public void TestExtractCloudRunResourceAttributes()
    {
        var details = new CloudRunPlatformDetails(
            metadataJson: "json",
            projectId: "projectId",
            zone: "us-central1-a",
            serviceName: "serviceName",
            revisionName: "revisionName",
            configurationName: "configurationName");
        var platform = new Platform(details);
        var attrs = GcpResourceDetector.ExtractCloudRunResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);
        Assert.NotNull(attrs);
        Assert.Equal(8, attrs.Count);
        Assert.Equal(ResourceAttributeConstants.GcpCloudProviderValue, attrs[ResourceSemanticConventions.AttributeCloudProvider]);
        Assert.Equal("projectId", attrs[ResourceSemanticConventions.AttributeCloudAccount]);
        Assert.Equal("us-central1-a", attrs[ResourceSemanticConventions.AttributeCloudAvailabilityZone]);
        Assert.Equal(ResourceAttributeConstants.GcpCloudRunPlatformValue, attrs[ResourceSemanticConventions.AttributeCloudPlatform]);
        Assert.Equal("us-central1", attrs[ResourceSemanticConventions.AttributeCloudRegion]);
        Assert.Equal(
            "//run.googleapis.com/projects/projectId/locations/us-central1/services/serviceName",
            attrs[ResourceSemanticConventions.AttributeCloudResourceId]);
        Assert.Equal("serviceName", attrs[ResourceSemanticConventions.AttributeFaasName]);
        Assert.Equal("revisionName", attrs[ResourceSemanticConventions.AttributeFaasVersion]);
    }

    [Fact]
    public void DetectCloudRunPlatformSetsCloudResourceId()
    {
        var details = new CloudRunPlatformDetails(
            metadataJson: "json",
            projectId: "projectId",
            zone: "us-central1-a",
            serviceName: "serviceName",
            revisionName: "revisionName",
            configurationName: "configurationName");
        var platform = new Platform(details);

        var resource = GcpResourceDetector.Detect(platform);

        Assert.NotNull(resource);
        Assert.NotNull(resource.SchemaUrl);

        var actual = resource.Attributes.ToDictionary(x => x.Key, x => x.Value);
        Assert.Equal(ResourceAttributeConstants.GcpCloudRunPlatformValue, actual[ResourceSemanticConventions.AttributeCloudPlatform]);
        Assert.Equal(
            "//run.googleapis.com/projects/projectId/locations/us-central1/services/serviceName",
            actual[ResourceSemanticConventions.AttributeCloudResourceId]);
    }

    [Theory]
    [InlineData("", "us-central1-a", "serviceName")]
    [InlineData("projectId", "", "serviceName")]
    [InlineData("projectId", "us-central1-a", "")]
    public void TestExtractCloudRunResourceAttributesOmitsCloudResourceIdWhenComponentMissing(
        string projectId,
        string zone,
        string serviceName)
    {
        var details = new CloudRunPlatformDetails(
            metadataJson: "json",
            projectId: projectId,
            zone: zone,
            serviceName: serviceName,
            revisionName: "revisionName",
            configurationName: "configurationName");
        var platform = new Platform(details);

        var attrs = GcpResourceDetector.ExtractCloudRunResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal(7, attrs.Count);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeCloudResourceId, attrs.Keys);
    }

    [Fact]
    public void TestExtractCloudRunResourceAttributesWithInstanceId()
    {
        var cloudRunDetails = new CloudRunPlatformDetails(
            metadataJson: "json",
            projectId: "projectId",
            zone: "us-central1-a",
            serviceName: "serviceName",
            revisionName: "revisionName",
            configurationName: "configurationName");
        var platform = new Platform(cloudRunDetails);
        var gceDetails = new GcePlatformDetails(
            metadataJson: "json",
            projectId: "projectId",
            instanceId: "test-instance-id",
            zoneName: "us-central1-a");
        var attrs = CreateSampleCloudRunResourceAttributes(platform, gceDetails).ToDictionary(x => x.Key, x => x.Value);
        Assert.NotNull(attrs);
        Assert.Equal(8, attrs.Count);
        Assert.Equal("test-instance-id", attrs[ResourceSemanticConventions.AttributeFaasInstanceId]);
    }

    [Fact]
    public void TestExtractGaeResourceAttributes()
    {
        var details = new GaePlatformDetails(
            gcloudProject: "gcloudProject",
            gaeInstance: "gaeInstance",
            gaeService: "gaeService",
            gaeVersion: "gaeVersion");
        var platform = new Platform(details);
        var attrs = GcpResourceDetector.ExtractGaeResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);
        Assert.NotNull(attrs);
        Assert.Equal(4, attrs.Count);
        Assert.Equal(ResourceAttributeConstants.GcpCloudProviderValue, attrs[ResourceSemanticConventions.AttributeCloudProvider]);
        Assert.Equal("gcloudProject", attrs[ResourceSemanticConventions.AttributeCloudAccount]);
        Assert.Equal(ResourceAttributeConstants.GcpGaePlatformValue, attrs[ResourceSemanticConventions.AttributeCloudPlatform]);
        Assert.Equal("//appengine.googleapis.com/apps/gcloudProject/services/gaeService/versions/gaeVersion", attrs[ResourceSemanticConventions.AttributeCloudResourceId]);
    }

    [Theory]
    [InlineData("", "gaeService", "gaeVersion")]
    [InlineData("gcloudProject", "", "gaeVersion")]
    [InlineData("gcloudProject", "gaeService", "")]
    public void TestExtractGaeResourceAttributesOmitsCloudResourceIdWhenComponentMissing(string project, string service, string version)
    {
        var details = new GaePlatformDetails(
            gcloudProject: project,
            gaeInstance: "gaeInstance",
            gaeService: service,
            gaeVersion: version);
        var platform = new Platform(details);
        var attrs = GcpResourceDetector.ExtractGaeResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);

        Assert.DoesNotContain(ResourceSemanticConventions.AttributeCloudResourceId, attrs.Keys);
    }

    [Fact]
    public void TestExtractGceResourceAttributes()
    {
        var details = new GcePlatformDetails(
            metadataJson: "json",
            projectId: "projectId",
            instanceId: "instanceId",
            zoneName: "projects/12345/zones/us-central1-a");
        var platform = new Platform(details);
        var attrs = GcpResourceDetector.ExtractGceResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);
        Assert.NotNull(attrs);
        Assert.Equal(5, attrs.Count);
        Assert.Equal(ResourceAttributeConstants.GcpCloudProviderValue, attrs[ResourceSemanticConventions.AttributeCloudProvider]);
        Assert.Equal("projectId", attrs[ResourceSemanticConventions.AttributeCloudAccount]);
        Assert.Equal(ResourceAttributeConstants.GcpGcePlatformValue, attrs[ResourceSemanticConventions.AttributeCloudPlatform]);
        Assert.Equal("instanceId", attrs[ResourceSemanticConventions.AttributeHostId]);
    }

    [Fact]
    public void TestExtractGceResourceAttributesWithMachineTypeAndImage()
    {
        var details = new GcePlatformDetails(
            metadataJson: """{"instance":{"machineType":"projects/12345/machineTypes/n1-standard-1","image":"projects/12345/global/images/imageName","name":"instanceName"}}""",
            projectId: "projectId",
            instanceId: "instanceId",
            zoneName: "projects/12345/zones/us-central1-a");
        var platform = new Platform(details);
        var attrs = GcpResourceDetector.ExtractGceResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);
        Assert.NotNull(attrs);
        Assert.Equal(9, attrs.Count);
        Assert.Equal("projects/12345/machineTypes/n1-standard-1", attrs[ResourceSemanticConventions.AttributeHostType]);
        Assert.Equal("imageName", attrs[ResourceSemanticConventions.AttributeHostImageName]);
        Assert.Equal("instanceName", attrs[ResourceAttributeConstants.AttributeGcpGceInstanceName]);
        Assert.Equal("//compute.googleapis.com/projects/projectId/zones/us-central1-a/instances/instanceName", attrs[ResourceSemanticConventions.AttributeCloudResourceId]);
    }

    [Fact]
    public void TestExtractGceResourceAttributesWithMachineTypeOnly()
    {
        var details = new GcePlatformDetails(
            metadataJson: """{"instance":{"machineType":"projects/12345/machineTypes/n1-standard-1"}}""",
            projectId: "projectId",
            instanceId: "instanceId",
            zoneName: "projects/12345/zones/us-central1-a");
        var platform = new Platform(details);
        var attrs = GcpResourceDetector.ExtractGceResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);
        Assert.NotNull(attrs);
        Assert.Equal(6, attrs.Count);
        Assert.Equal("projects/12345/machineTypes/n1-standard-1", attrs[ResourceSemanticConventions.AttributeHostType]);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeHostImageName, attrs.Keys);
    }

    [Fact]
    public void TestExtractGceResourceAttributesWithImageOnly()
    {
        var details = new GcePlatformDetails(
            metadataJson: """{"instance":{"image":"projects/12345/global/images/imageName"}}""",
            projectId: "projectId",
            instanceId: "instanceId",
            zoneName: "projects/12345/zones/us-central1-a");
        var platform = new Platform(details);
        var attrs = GcpResourceDetector.ExtractGceResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);
        Assert.NotNull(attrs);
        Assert.Equal(6, attrs.Count);
        Assert.Equal("imageName", attrs[ResourceSemanticConventions.AttributeHostImageName]);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeHostType, attrs.Keys);
    }

    [Fact]
    public void TestExtractGceResourceAttributesWithNameOnly()
    {
        var details = new GcePlatformDetails(
            metadataJson: """{"instance":{"name":"instanceName"}}""",
            projectId: "projectId",
            instanceId: "instanceId",
            zoneName: "projects/12345/zones/us-central1-a");
        var platform = new Platform(details);
        var attrs = GcpResourceDetector.ExtractGceResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);
        Assert.NotNull(attrs);
        Assert.Equal(7, attrs.Count);
        Assert.Equal("instanceName", attrs[ResourceAttributeConstants.AttributeGcpGceInstanceName]);
        Assert.Equal("//compute.googleapis.com/projects/projectId/zones/us-central1-a/instances/instanceName", attrs[ResourceSemanticConventions.AttributeCloudResourceId]);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeHostType, attrs.Keys);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeHostImageName, attrs.Keys);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"instance":"instance"}""")]
    [InlineData("""{"instance":{}}""")]
    [InlineData("""{"instance":{"machineType":null,"image":null,"name":null}}""")]
    [InlineData("""{"instance":{"machineType":"","image":"","name":""}}""")]
    [InlineData("""{"instance":{"machineType":1,"image":1,"name":1}}""")]
    public void TestExtractGceResourceAttributesWithoutMachineTypeImageAndName(string metadataJson)
    {
        var details = new GcePlatformDetails(
            metadataJson: metadataJson,
            projectId: "projectId",
            instanceId: "instanceId",
            zoneName: "projects/12345/zones/us-central1-a");
        var platform = new Platform(details);
        var attrs = GcpResourceDetector.ExtractGceResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);
        Assert.NotNull(attrs);
        Assert.Equal(5, attrs.Count);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeHostType, attrs.Keys);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeHostImageName, attrs.Keys);
        Assert.DoesNotContain(ResourceAttributeConstants.AttributeGcpGceInstanceName, attrs.Keys);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeCloudResourceId, attrs.Keys);
    }

    [Fact]
    public void TestExtractGceResourceAttributesLogsMalformedMetadata()
    {
        using var listener = new InMemoryEventListener(GcpResourcesEventSource.Log);

        var details = new GcePlatformDetails(
            metadataJson: "json",
            projectId: "projectId",
            instanceId: "instanceId",
            zoneName: "projects/12345/zones/us-central1-a");
        var platform = new Platform(details);
        var attrs = GcpResourceDetector.ExtractGceResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);
        Assert.NotNull(attrs);
        Assert.Equal(5, attrs.Count);

        var failed = Assert.Single(listener.Events, e => e.EventName == nameof(GcpResourcesEventSource.FailedToExtractResourceAttributes));

        Assert.Equal(EventLevel.Warning, failed.Level);
        Assert.Contains(nameof(GcpResourceDetector), failed.Payload!);
    }

    [Fact]
    public void DetectCloudRunJobPlatformDoesNotThrow()
    {
        var platform = new Platform(new CloudRunJobPlatformDetails("{}", "projectId", "us-central1-a", "jobName"));
        Assert.Null(platform.GceDetails);

        var resource = GcpResourceDetector.Detect(platform);

        Assert.NotNull(resource);
        Assert.NotNull(resource.SchemaUrl);

        var actual = resource.Attributes.ToDictionary(x => x.Key, x => x.Value);
        Assert.Equal(ResourceAttributeConstants.GcpCloudRunPlatformValue, actual[ResourceSemanticConventions.AttributeCloudPlatform]);
        Assert.Equal(
            "//run.googleapis.com/projects/projectId/locations/us-central1/jobs/jobName",
            actual[ResourceSemanticConventions.AttributeCloudResourceId]);
    }

    [Fact]
    public void TestExtractCloudRunJobResourceAttributes()
    {
        using var scope = EnvironmentVariableScope.Create(
            (ExecutionEnvVar, "jobName-abcde"),
            (TaskIndexEnvVar, "3"));

        var platform = new Platform(new CloudRunJobPlatformDetails("{}", "projectId", "us-central1-a", "jobName"));

        var actual = GcpResourceDetector.ExtractCloudRunJobResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal(9, actual.Count);
        Assert.Equal(ResourceAttributeConstants.GcpCloudProviderValue, actual[ResourceSemanticConventions.AttributeCloudProvider]);
        Assert.Equal("projectId", actual[ResourceSemanticConventions.AttributeCloudAccount]);
        Assert.Equal(ResourceAttributeConstants.GcpCloudRunPlatformValue, actual[ResourceSemanticConventions.AttributeCloudPlatform]);
        Assert.Equal("us-central1-a", actual[ResourceSemanticConventions.AttributeCloudAvailabilityZone]);
        Assert.Equal("us-central1", actual[ResourceSemanticConventions.AttributeCloudRegion]);
        Assert.Equal(
            "//run.googleapis.com/projects/projectId/locations/us-central1/jobs/jobName",
            actual[ResourceSemanticConventions.AttributeCloudResourceId]);
        Assert.Equal("jobName", actual[ResourceSemanticConventions.AttributeFaasName]);
        Assert.Equal("jobName-abcde", actual[ResourceAttributeConstants.AttributeGcpCloudRunJobExecution]);
        Assert.Equal(3, actual[ResourceAttributeConstants.AttributeGcpCloudRunJobTaskIndex]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-number")]
    public void TestExtractCloudRunJobResourceAttributesWithoutJobEnvironment(string? taskIndex)
    {
        using var scope = EnvironmentVariableScope.Create(
            (ExecutionEnvVar, null),
            (TaskIndexEnvVar, taskIndex));

        var platform = new Platform(new CloudRunJobPlatformDetails("{}", "projectId", "us-central1-a", "jobName"));

        var actual = GcpResourceDetector.ExtractCloudRunJobResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal(7, actual.Count);
        Assert.Equal(
            "//run.googleapis.com/projects/projectId/locations/us-central1/jobs/jobName",
            actual[ResourceSemanticConventions.AttributeCloudResourceId]);
        Assert.DoesNotContain(ResourceAttributeConstants.AttributeGcpCloudRunJobExecution, actual.Keys);
        Assert.DoesNotContain(ResourceAttributeConstants.AttributeGcpCloudRunJobTaskIndex, actual.Keys);
    }

    [Theory]
    [InlineData("", "us-central1-a", "jobName")]
    [InlineData("projectId", "", "jobName")]
    [InlineData("projectId", "us-central1-a", "")]
    public void TestExtractCloudRunJobResourceAttributesOmitsCloudResourceIdWhenComponentMissing(
        string projectId,
        string zone,
        string jobName)
    {
        using var scope = EnvironmentVariableScope.Create(
            (ExecutionEnvVar, null),
            (TaskIndexEnvVar, null));

        var platform = new Platform(new CloudRunJobPlatformDetails("{}", projectId, zone, jobName));

        var actual = GcpResourceDetector.ExtractCloudRunJobResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);

        Assert.DoesNotContain(ResourceSemanticConventions.AttributeCloudResourceId, actual.Keys);
    }

    [Fact]
    public void TestExtractGceResourceAttributesWithoutGceDetails()
    {
        var platform = new Platform(new CloudRunJobPlatformDetails("{}", "projectId", "us-central1-a", "jobName"));
        Assert.Null(platform.GceDetails);

        var actual = GcpResourceDetector.ExtractGceResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal(2, actual.Count);
        Assert.Equal(ResourceAttributeConstants.GcpCloudProviderValue, actual[ResourceSemanticConventions.AttributeCloudProvider]);
        Assert.Equal("projectId", actual[ResourceSemanticConventions.AttributeCloudAccount]);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeCloudPlatform, actual.Keys);
    }

    [Fact]
    public void DetectReturnsEmptyResourceForNullPlatform()
        => Assert.Equal(Resource.Empty, GcpResourceDetector.Detect(null));

    [Fact]
    public void TestExtractGceResourceAttributesDoesNotLogForValidMetadata()
    {
        using var listener = new InMemoryEventListener(GcpResourcesEventSource.Log);

        var details = new GcePlatformDetails(
            metadataJson: "{}",
            projectId: "projectId",
            instanceId: "instanceId",
            zoneName: "projects/12345/zones/us-central1-a");
        var platform = new Platform(details);
        var attrs = GcpResourceDetector.ExtractGceResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);
        Assert.NotNull(attrs);
        Assert.Equal(5, attrs.Count);

        Assert.DoesNotContain(listener.Events, e => e.EventName == nameof(GcpResourcesEventSource.FailedToExtractResourceAttributes));
    }

    // Test method to extract Cloud Run resource attributes with sample GCE details
    private static List<KeyValuePair<string, object>> CreateSampleCloudRunResourceAttributes(Platform platform, GcePlatformDetails gceDetails)
    {
        var attributeList = new List<KeyValuePair<string, object>>
        {
            new(ResourceSemanticConventions.AttributeCloudProvider, ResourceAttributeConstants.GcpCloudProviderValue),
            new(ResourceSemanticConventions.AttributeCloudAccount, platform.ProjectId),
            new(ResourceSemanticConventions.AttributeCloudAvailabilityZone, platform.CloudRunDetails.Zone),
            new(ResourceSemanticConventions.AttributeCloudPlatform, ResourceAttributeConstants.GcpCloudRunPlatformValue),
            new(ResourceSemanticConventions.AttributeCloudRegion, platform.CloudRunDetails.Region),
            new(ResourceSemanticConventions.AttributeFaasName, platform.CloudRunDetails.ServiceName),
            new(ResourceSemanticConventions.AttributeFaasVersion, platform.CloudRunDetails.RevisionName),
        };

        // For faas.instance.id, use the GCE instance ID from the metadata service
        if (gceDetails != null && !string.IsNullOrEmpty(gceDetails.InstanceId))
        {
            attributeList.Add(new(ResourceSemanticConventions.AttributeFaasInstanceId, gceDetails.InstanceId));
        }

        return attributeList;
    }
}

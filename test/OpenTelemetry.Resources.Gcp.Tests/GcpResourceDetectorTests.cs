// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.Tracing;
using Google.Api.Gax;
using OpenTelemetry.Tests;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Resources.Gcp.Tests;

public class GcpResourceDetectorTests
{
    private const string CloudRunServiceEnvVar = "K_SERVICE";
    private const string CloudRunRevisionEnvVar = "K_REVISION";
    private const string CloudRunConfigurationEnvVar = "K_CONFIGURATION";
    private const string CloudRunJobEnvVar = "CLOUD_RUN_JOB";
    private const string ExecutionEnvVar = "CLOUD_RUN_EXECUTION";
    private const string TaskIndexEnvVar = "CLOUD_RUN_TASK_INDEX";
    private const string CloudRunWorkerPoolEnvVar = "CLOUD_RUN_WORKER_POOL";
    private const string CloudRunWorkerPoolRevisionEnvVar = "CLOUD_RUN_REVISION";
    private const string CloudRunInstanceEnvVar = "CLOUD_RUN_INSTANCE";
    private const string CloudFunctionsTargetEnvVar = "FUNCTION_TARGET";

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
        Assert.Equal(9, attrs.Count);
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

        Assert.Equal(9, attrs.Count);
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

        Assert.Equal(8, attrs.Count);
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
        Assert.Equal(expectedZone != null ? 9 : 8, actual.Count);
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
    public void TestExtractCloudRunResourceAttributesWithMetadataJson()
    {
        var metadataJson = """
            {
                "project": { "projectId": "projectId" },
                "instance": {
                    "id": "00bf4bf02da2388a1234567890abcdef",
                    "region": "projects/1234567890/regions/europe-west4",
                    "zone": "projects/1234567890/zones/us-central1-a"
                }
            }
            """;
        var cloudRunDetails = new CloudRunPlatformDetails(
            metadataJson: metadataJson,
            projectId: "projectId",
            zone: "us-central1-a",
            serviceName: "serviceName",
            revisionName: "revisionName",
            configurationName: "configurationName");
        var platform = new Platform(cloudRunDetails);

        // Google.Api.Gax only populates the details of the detected platform.
        Assert.Null(platform.GceDetails);

        var attrs = GcpResourceDetector.ExtractCloudRunResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal(9, attrs.Count);
        Assert.Equal(ResourceAttributeConstants.GcpCloudProviderValue, attrs[ResourceSemanticConventions.AttributeCloudProvider]);
        Assert.Equal("projectId", attrs[ResourceSemanticConventions.AttributeCloudAccount]);
        Assert.Equal(ResourceAttributeConstants.GcpCloudRunPlatformValue, attrs[ResourceSemanticConventions.AttributeCloudPlatform]);
        Assert.Equal("us-central1-a", attrs[ResourceSemanticConventions.AttributeCloudAvailabilityZone]);
        Assert.Equal("europe-west4", attrs[ResourceSemanticConventions.AttributeCloudRegion]);
        Assert.Equal(
            "//run.googleapis.com/projects/projectId/locations/europe-west4/services/serviceName",
            attrs[ResourceSemanticConventions.AttributeCloudResourceId]);
        Assert.Equal("serviceName", attrs[ResourceSemanticConventions.AttributeFaasName]);
        Assert.Equal("revisionName", attrs[ResourceSemanticConventions.AttributeFaasVersion]);
        Assert.Equal("00bf4bf02da2388a1234567890abcdef", attrs[ResourceSemanticConventions.AttributeFaasInstanceId]);
        Assert.DoesNotContain("faas.instance", attrs.Keys);
    }

    [Theory]
    [InlineData("projects/1234567890/regions/us-east1", "us-east1")]
    [InlineData("/projects/1234567890/regions/northamerica-northeast2", "northamerica-northeast2")]
    [InlineData("asia-northeast1", "asia-northeast1")]
    [InlineData(@" projects/1234567890/regions/us-west2 \n", "us-west2")]
    public void TestExtractCloudRunResourceAttributesWithRegionFormats(string metadataRegion, string expectedRegion)
    {
        var metadataJson = $$"""
            {
                "instance": {
                    "id": " 00bf4bf02da238 \n",
                    "region": "{{metadataRegion}}"
                }
            }
            """;
        var details = new CloudRunPlatformDetails(
            metadataJson: metadataJson,
            projectId: "projectId",
            zone: "us-central1-a",
            serviceName: "serviceName",
            revisionName: "revisionName",
            configurationName: "configurationName");
        var platform = new Platform(details);

        var attrs = GcpResourceDetector.ExtractCloudRunResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal(9, attrs.Count);
        Assert.Equal("00bf4bf02da238", attrs[ResourceSemanticConventions.AttributeFaasInstanceId]);
        Assert.Equal(expectedRegion, attrs[ResourceSemanticConventions.AttributeCloudRegion]);
        Assert.Equal("us-central1-a", attrs[ResourceSemanticConventions.AttributeCloudAvailabilityZone]);
        Assert.Equal(
            $"//run.googleapis.com/projects/projectId/locations/{expectedRegion}/services/serviceName",
            attrs[ResourceSemanticConventions.AttributeCloudResourceId]);
    }

    [Fact]
    public void TestExtractCloudRunResourceAttributesWithNumericInstanceId()
    {
        var details = new CloudRunPlatformDetails(
            metadataJson: """{"instance":{"id":1472385723456792345}}""",
            projectId: "projectId",
            zone: "us-central1-a",
            serviceName: "serviceName",
            revisionName: "revisionName",
            configurationName: "configurationName");
        var platform = new Platform(details);

        var attrs = GcpResourceDetector.ExtractCloudRunResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal(9, attrs.Count);
        Assert.Equal("1472385723456792345", attrs[ResourceSemanticConventions.AttributeFaasInstanceId]);
        Assert.Equal("us-central1", attrs[ResourceSemanticConventions.AttributeCloudRegion]);
    }

    [Fact]
    public void TestExtractCloudRunResourceAttributesMetadataRegionOverridesEmptyZone()
    {
        var details = new CloudRunPlatformDetails(
            metadataJson: """{"instance":{"region":"projects/12345/regions/us-west1"}}""",
            projectId: "projectId",
            zone: string.Empty,
            serviceName: "serviceName",
            revisionName: "revisionName",
            configurationName: "configurationName");
        var platform = new Platform(details);

        var attrs = GcpResourceDetector.ExtractCloudRunResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal(8, attrs.Count);
        Assert.Equal("us-west1", attrs[ResourceSemanticConventions.AttributeCloudRegion]);
        Assert.Equal(
            "//run.googleapis.com/projects/projectId/locations/us-west1/services/serviceName",
            attrs[ResourceSemanticConventions.AttributeCloudResourceId]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"instance":"instance"}""")]
    [InlineData("""{"project":{"projectId":"projectId"}}""")]
    [InlineData("""{"instance":{"name":"name"}}""")]
    [InlineData("""{"instance":{}}""")]
    [InlineData("""{"instance":{"id":null,"region":null}}""")]
    [InlineData("""{"instance":{"id":"","region":""}}""")]
    [InlineData("""{"instance":{"id":"   ","region":"   "}}""")]
    [InlineData("""{"instance":{"id":true,"region":123}}""")]
    [InlineData("""{"instance":{"id":-1,"region":"projects/12345/regions/"}}""")]
    [InlineData("""{"instance":{"id":1.5,"region":"projects/12345/regions/   "}}""")]
    [InlineData("""{"instance":{"id":"","region":"projects/12345/regions"}}""")]
    [InlineData("""{"instance":{"id":"","region":"projects/12345/regions/us-west1/extra"}}""")]
    [InlineData("""{"instance":{"id":"","region":"projects/12345/zones/us-west1-a"}}""")]
    [InlineData("""{"instance":{"id":"","region":"projects//regions/us-west1"}}""")]
    [InlineData("""{"instance":{"id":"","region":"//projects/12345/regions/us-west1"}}""")]
    [InlineData("""{"instance":{"id":"","region":"organizations/12345/regions/us-west1"}}""")]
    public void TestExtractCloudRunResourceAttributesFallsBackWhenMetadataFieldsMissingOrInvalid(string metadataJson)
    {
        using var listener = new InMemoryEventListener(GcpResourcesEventSource.Log);

        var details = new CloudRunPlatformDetails(
            metadataJson: metadataJson,
            projectId: "projectId",
            zone: "us-central1-a",
            serviceName: "serviceName",
            revisionName: "revisionName",
            configurationName: "configurationName");
        var platform = new Platform(details);

        var attrs = GcpResourceDetector.ExtractCloudRunResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal(8, attrs.Count);
        Assert.Equal("us-central1", attrs[ResourceSemanticConventions.AttributeCloudRegion]);
        Assert.Equal("us-central1-a", attrs[ResourceSemanticConventions.AttributeCloudAvailabilityZone]);
        Assert.Equal(
            "//run.googleapis.com/projects/projectId/locations/us-central1/services/serviceName",
            attrs[ResourceSemanticConventions.AttributeCloudResourceId]);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeFaasInstanceId, attrs.Keys);
        Assert.DoesNotContain("faas.instance", attrs.Keys);
        Assert.DoesNotContain(listener.Events, e => e.EventName == nameof(GcpResourcesEventSource.FailedToExtractResourceAttributes));
    }

    [Fact]
    public void TestExtractCloudRunResourceAttributesLogsMalformedMetadata()
    {
        using var listener = new InMemoryEventListener(GcpResourcesEventSource.Log);

        var details = new CloudRunPlatformDetails(
            metadataJson: "json",
            projectId: "projectId",
            zone: "us-central1-a",
            serviceName: "serviceName",
            revisionName: "revisionName",
            configurationName: "configurationName");
        var platform = new Platform(details);

        var attrs = GcpResourceDetector.ExtractCloudRunResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal(8, attrs.Count);
        Assert.Equal("us-central1", attrs[ResourceSemanticConventions.AttributeCloudRegion]);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeFaasInstanceId, attrs.Keys);

        var failed = Assert.Single(listener.Events, e => e.EventName == nameof(GcpResourcesEventSource.FailedToExtractResourceAttributes));
        Assert.Equal(EventLevel.Warning, failed.Level);
        Assert.Contains(nameof(GcpResourceDetector), failed.Payload!);
    }

    [Fact]
    public void TestExtractCloudRunResourceAttributesWithoutCloudRunDetails()
    {
        var platform = new Platform(new CloudRunJobPlatformDetails("{}", "projectId", "us-central1-a", "jobName"));
        Assert.Null(platform.CloudRunDetails);

        var actual = GcpResourceDetector.ExtractCloudRunResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal(3, actual.Count);
        Assert.Equal(ResourceAttributeConstants.GcpCloudProviderValue, actual[ResourceSemanticConventions.AttributeCloudProvider]);
        Assert.Equal("projectId", actual[ResourceSemanticConventions.AttributeCloudAccount]);
        Assert.Equal(ResourceAttributeConstants.GcpCloudRunPlatformValue, actual[ResourceSemanticConventions.AttributeCloudPlatform]);
    }

    [Fact]
    public void DetectCloudRunPlatformFromMetadataJsonSetsInstanceAndRegion()
    {
        using var scope = EnvironmentVariableScope.Create(
            (CloudRunServiceEnvVar, "my-service"),
            (CloudRunRevisionEnvVar, "my-service-00001-abc"),
            (CloudRunConfigurationEnvVar, "my-service"));

        var metadataJson = """
            {
                "project": { "projectId": "my-project" },
                "instance": {
                    "id": "00bf4bf02da2388a1234567890abcdef",
                    "region": "projects/1234567890/regions/europe-west4",
                    "zone": "projects/1234567890/zones/us-central1-1"
                }
            }
            """;
        var details = CloudRunPlatformDetails.TryLoad(metadataJson);
        Assert.NotNull(details);

        var resource = GcpResourceDetector.Detect(new Platform(details));

        Assert.NotNull(resource);
        Assert.NotNull(resource.SchemaUrl);

        var actual = resource.Attributes.ToDictionary(x => x.Key, x => x.Value);
        Assert.Equal(9, actual.Count);
        Assert.Equal(ResourceAttributeConstants.GcpCloudProviderValue, actual[ResourceSemanticConventions.AttributeCloudProvider]);
        Assert.Equal("my-project", actual[ResourceSemanticConventions.AttributeCloudAccount]);
        Assert.Equal(ResourceAttributeConstants.GcpCloudRunPlatformValue, actual[ResourceSemanticConventions.AttributeCloudPlatform]);
        Assert.Equal("us-central1-1", actual[ResourceSemanticConventions.AttributeCloudAvailabilityZone]);
        Assert.Equal("europe-west4", actual[ResourceSemanticConventions.AttributeCloudRegion]);
        Assert.Equal(
            "//run.googleapis.com/projects/my-project/locations/europe-west4/services/my-service",
            actual[ResourceSemanticConventions.AttributeCloudResourceId]);
        Assert.Equal("my-service", actual[ResourceSemanticConventions.AttributeFaasName]);
        Assert.Equal("my-service-00001-abc", actual[ResourceSemanticConventions.AttributeFaasVersion]);
        Assert.Equal("00bf4bf02da2388a1234567890abcdef", actual[ResourceSemanticConventions.AttributeFaasInstanceId]);
        Assert.DoesNotContain("faas.instance", actual.Keys);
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
    public void TestExtractCloudRunJobResourceAttributesWithMetadataJson()
    {
        using var scope = EnvironmentVariableScope.Create(
            (ExecutionEnvVar, "jobName-abcde"),
            (TaskIndexEnvVar, "3"));

        var metadataJson = """
            {
                "project": { "projectId": "projectId" },
                "instance": {
                    "id": "00bf4bf02da2388a1234567890abcdef",
                    "region": "projects/1234567890/regions/europe-west4",
                    "zone": "projects/1234567890/zones/us-central1-1"
                }
            }
            """;
        var platform = new Platform(new CloudRunJobPlatformDetails(metadataJson, "projectId", "us-central1-1", "jobName"));

        var actual = GcpResourceDetector.ExtractCloudRunJobResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal(10, actual.Count);
        Assert.Equal(ResourceAttributeConstants.GcpCloudProviderValue, actual[ResourceSemanticConventions.AttributeCloudProvider]);
        Assert.Equal("projectId", actual[ResourceSemanticConventions.AttributeCloudAccount]);
        Assert.Equal(ResourceAttributeConstants.GcpCloudRunPlatformValue, actual[ResourceSemanticConventions.AttributeCloudPlatform]);
        Assert.Equal("us-central1-1", actual[ResourceSemanticConventions.AttributeCloudAvailabilityZone]);
        Assert.Equal("europe-west4", actual[ResourceSemanticConventions.AttributeCloudRegion]);
        Assert.Equal(
            "//run.googleapis.com/projects/projectId/locations/europe-west4/jobs/jobName",
            actual[ResourceSemanticConventions.AttributeCloudResourceId]);
        Assert.Equal("jobName", actual[ResourceSemanticConventions.AttributeFaasName]);
        Assert.Equal("00bf4bf02da2388a1234567890abcdef", actual[ResourceSemanticConventions.AttributeFaasInstanceId]);
        Assert.DoesNotContain("faas.instance", actual.Keys);
        Assert.Equal("jobName-abcde", actual[ResourceAttributeConstants.AttributeGcpCloudRunJobExecution]);
        Assert.Equal(3, actual[ResourceAttributeConstants.AttributeGcpCloudRunJobTaskIndex]);
    }

    [Fact]
    public void TestExtractCloudRunJobResourceAttributesWithNumericInstanceId()
    {
        using var scope = EnvironmentVariableScope.Create(
            (ExecutionEnvVar, null),
            (TaskIndexEnvVar, null));

        var platform = new Platform(new CloudRunJobPlatformDetails(
            """{"instance":{"id":1472385723456792345}}""",
            "projectId",
            "us-central1-a",
            "jobName"));

        var actual = GcpResourceDetector.ExtractCloudRunJobResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal(8, actual.Count);
        Assert.Equal("1472385723456792345", actual[ResourceSemanticConventions.AttributeFaasInstanceId]);
        Assert.Equal("us-central1", actual[ResourceSemanticConventions.AttributeCloudRegion]);
    }

    [Fact]
    public void TestExtractCloudRunJobResourceAttributesMetadataRegionOverridesEmptyZone()
    {
        using var scope = EnvironmentVariableScope.Create(
            (ExecutionEnvVar, null),
            (TaskIndexEnvVar, null));

        var platform = new Platform(new CloudRunJobPlatformDetails(
            """{"instance":{"region":"projects/12345/regions/us-west1"}}""",
            "projectId",
            string.Empty,
            "jobName"));

        var actual = GcpResourceDetector.ExtractCloudRunJobResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal(6, actual.Count);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeCloudAvailabilityZone, actual.Keys);
        Assert.Equal("us-west1", actual[ResourceSemanticConventions.AttributeCloudRegion]);
        Assert.Equal(
            "//run.googleapis.com/projects/projectId/locations/us-west1/jobs/jobName",
            actual[ResourceSemanticConventions.AttributeCloudResourceId]);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"instance":{"id":null,"region":null}}""")]
    [InlineData("""{"instance":{"id":"","region":""}}""")]
    [InlineData("""{"instance":{"id":"   ","region":"projects/12345/regions/"}}""")]
    [InlineData("""{"instance":{"id":false,"region":42}}""")]
    [InlineData("""{"instance":{"id":"","region":"projects/12345/regions"}}""")]
    [InlineData("""{"instance":{"id":"","region":"projects/12345/regions/us-west1/extra"}}""")]
    [InlineData("""{"instance":{"id":"","region":"projects/12345/zones/us-west1-a"}}""")]
    [InlineData("""{"instance":{"id":"","region":"projects//regions/us-west1"}}""")]
    [InlineData("""{"instance":{"id":"","region":"organizations/12345/regions/us-west1"}}""")]
    public void TestExtractCloudRunJobResourceAttributesFallsBackWhenMetadataFieldsMissingOrInvalid(string metadataJson)
    {
        using var scope = EnvironmentVariableScope.Create(
            (ExecutionEnvVar, null),
            (TaskIndexEnvVar, null));

        var platform = new Platform(new CloudRunJobPlatformDetails(metadataJson, "projectId", "us-central1-a", "jobName"));

        var actual = GcpResourceDetector.ExtractCloudRunJobResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal(7, actual.Count);
        Assert.Equal("us-central1", actual[ResourceSemanticConventions.AttributeCloudRegion]);
        Assert.Equal(
            "//run.googleapis.com/projects/projectId/locations/us-central1/jobs/jobName",
            actual[ResourceSemanticConventions.AttributeCloudResourceId]);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeFaasInstanceId, actual.Keys);
        Assert.DoesNotContain("faas.instance", actual.Keys);
    }

    [Fact]
    public void TestExtractCloudRunJobResourceAttributesLogsMalformedMetadata()
    {
        using var listener = new InMemoryEventListener(GcpResourcesEventSource.Log);
        using var scope = EnvironmentVariableScope.Create(
            (ExecutionEnvVar, null),
            (TaskIndexEnvVar, null));

        var platform = new Platform(new CloudRunJobPlatformDetails("json", "projectId", "us-central1-a", "jobName"));

        var actual = GcpResourceDetector.ExtractCloudRunJobResourceAttributes(platform).ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal(7, actual.Count);
        Assert.Equal("us-central1", actual[ResourceSemanticConventions.AttributeCloudRegion]);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeFaasInstanceId, actual.Keys);
        Assert.DoesNotContain("faas.instance", actual.Keys);

        var failed = Assert.Single(listener.Events, e => e.EventName == nameof(GcpResourcesEventSource.FailedToExtractResourceAttributes));
        Assert.Equal(EventLevel.Warning, failed.Level);
        Assert.Contains(nameof(GcpResourceDetector), failed.Payload!);
    }

    [Fact]
    public void DetectCloudRunJobPlatformFromMetadataJsonSetsInstanceAndRegion()
    {
        using var scope = EnvironmentVariableScope.Create(
            (CloudRunJobEnvVar, "my-job"),
            (ExecutionEnvVar, "my-job-abcde"),
            (TaskIndexEnvVar, "2"));

        var metadataJson = """
            {
                "project": { "projectId": "my-project" },
                "instance": {
                    "id": "00bf4bf02da2388a1234567890abcdef",
                    "region": "/projects/1234567890/regions/northamerica-northeast2",
                    "zone": "projects/1234567890/zones/us-central1-1"
                }
            }
            """;
        var details = CloudRunJobPlatformDetails.TryLoad(metadataJson);
        Assert.NotNull(details);

        var resource = GcpResourceDetector.Detect(new Platform(details));

        Assert.NotNull(resource);
        Assert.NotNull(resource.SchemaUrl);

        var actual = resource.Attributes.ToDictionary(x => x.Key, x => x.Value);
        Assert.Equal(10, actual.Count);
        Assert.Equal(ResourceAttributeConstants.GcpCloudProviderValue, actual[ResourceSemanticConventions.AttributeCloudProvider]);
        Assert.Equal("my-project", actual[ResourceSemanticConventions.AttributeCloudAccount]);
        Assert.Equal(ResourceAttributeConstants.GcpCloudRunPlatformValue, actual[ResourceSemanticConventions.AttributeCloudPlatform]);
        Assert.Equal("us-central1-1", actual[ResourceSemanticConventions.AttributeCloudAvailabilityZone]);
        Assert.Equal("northamerica-northeast2", actual[ResourceSemanticConventions.AttributeCloudRegion]);
        Assert.Equal(
            "//run.googleapis.com/projects/my-project/locations/northamerica-northeast2/jobs/my-job",
            actual[ResourceSemanticConventions.AttributeCloudResourceId]);
        Assert.Equal("my-job", actual[ResourceSemanticConventions.AttributeFaasName]);
        Assert.Equal("00bf4bf02da2388a1234567890abcdef", actual[ResourceSemanticConventions.AttributeFaasInstanceId]);
        Assert.DoesNotContain("faas.instance", actual.Keys);
        Assert.Equal("my-job-abcde", actual[ResourceAttributeConstants.AttributeGcpCloudRunJobExecution]);
        Assert.Equal(2L, actual[ResourceAttributeConstants.AttributeGcpCloudRunJobTaskIndex]);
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

    [Fact]
    public void DetectCloudRunWorkerPoolFromGceDetailsSetsAttributes()
    {
        using var scope = EnvironmentVariableScope.Create(
            (CloudRunConfigurationEnvVar, null),
            (CloudFunctionsTargetEnvVar, null),
            (CloudRunWorkerPoolEnvVar, "my-worker-pool"),
            (CloudRunWorkerPoolRevisionEnvVar, "my-worker-pool-00001-abc"),
            (CloudRunInstanceEnvVar, null));

        var metadataJson = """
            {
                "project": { "projectId": "my-project" },
                "instance": {
                    "id": "00bf4bf02da2388a1234567890abcdef",
                    "region": "projects/1234567890/regions/europe-west4",
                    "zone": "projects/1234567890/zones/us-central1-1"
                }
            }
            """;
        var details = GcePlatformDetails.TryLoad(metadataJson);
        Assert.NotNull(details);

        var resource = GcpResourceDetector.Detect(new Platform(details));

        Assert.NotNull(resource);
        Assert.Equal("https://opentelemetry.io/schemas/1.46.0", resource.SchemaUrl);

        var actual = resource.Attributes.ToDictionary(x => x.Key, x => x.Value);
        Assert.Equal(8, actual.Count);
        Assert.Equal(ResourceAttributeConstants.GcpCloudProviderValue, actual[ResourceSemanticConventions.AttributeCloudProvider]);
        Assert.Equal("my-project", actual[ResourceSemanticConventions.AttributeCloudAccount]);
        Assert.Equal(ResourceAttributeConstants.GcpCloudRunPlatformValue, actual[ResourceSemanticConventions.AttributeCloudPlatform]);
        Assert.Equal("europe-west4", actual[ResourceSemanticConventions.AttributeCloudRegion]);
        Assert.Equal(
            "//run.googleapis.com/projects/my-project/locations/europe-west4/workerPools/my-worker-pool",
            actual[ResourceSemanticConventions.AttributeCloudResourceId]);
        Assert.Equal("my-worker-pool", actual[ResourceSemanticConventions.AttributeFaasName]);
        Assert.Equal("my-worker-pool-00001-abc", actual[ResourceSemanticConventions.AttributeFaasVersion]);
        Assert.Equal("00bf4bf02da2388a1234567890abcdef", actual[ResourceSemanticConventions.AttributeFaasInstanceId]);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeCloudAvailabilityZone, actual.Keys);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeHostId, actual.Keys);
    }

    [Fact]
    public void DetectCloudRunWorkerPoolWithoutRevisionAndMetadataRegionFallsBackToZone()
    {
        using var scope = EnvironmentVariableScope.Create(
            (CloudRunConfigurationEnvVar, null),
            (CloudFunctionsTargetEnvVar, null),
            (CloudRunWorkerPoolEnvVar, "my-worker-pool"),
            (CloudRunWorkerPoolRevisionEnvVar, null),
            (CloudRunInstanceEnvVar, null));

        var details = new GcePlatformDetails(
            metadataJson: "{}",
            projectId: "my-project",
            instanceId: "inst-123",
            zoneName: "projects/1234567890/zones/northamerica-northeast2-1");

        var resource = GcpResourceDetector.Detect(new Platform(details));
        var actual = resource.Attributes.ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal(7, actual.Count);
        Assert.Equal(ResourceAttributeConstants.GcpCloudRunPlatformValue, actual[ResourceSemanticConventions.AttributeCloudPlatform]);
        Assert.Equal("northamerica-northeast2", actual[ResourceSemanticConventions.AttributeCloudRegion]);
        Assert.Equal(
            "//run.googleapis.com/projects/my-project/locations/northamerica-northeast2/workerPools/my-worker-pool",
            actual[ResourceSemanticConventions.AttributeCloudResourceId]);
        Assert.Equal("my-worker-pool", actual[ResourceSemanticConventions.AttributeFaasName]);
        Assert.Equal("inst-123", actual[ResourceSemanticConventions.AttributeFaasInstanceId]);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeFaasVersion, actual.Keys);
    }

    [Fact]
    public void DetectCloudRunInstanceFromGceDetailsSetsAttributes()
    {
        using var scope = EnvironmentVariableScope.Create(
            (CloudRunConfigurationEnvVar, null),
            (CloudFunctionsTargetEnvVar, null),
            (CloudRunWorkerPoolEnvVar, null),
            (CloudRunWorkerPoolRevisionEnvVar, "should-be-ignored"),
            (CloudRunRevisionEnvVar, "also-ignored"),
            (CloudRunInstanceEnvVar, "my-instance"));

        var metadataJson = """
            {
                "project": { "projectId": "my-project" },
                "instance": {
                    "id": "00bf4bf02da2388a1234567890abcdef",
                    "region": "/projects/1234567890/regions/us-central1",
                    "zone": "projects/1234567890/zones/us-central1-1"
                }
            }
            """;
        var details = GcePlatformDetails.TryLoad(metadataJson);
        Assert.NotNull(details);

        var resource = GcpResourceDetector.Detect(new Platform(details));

        Assert.NotNull(resource);
        Assert.Equal("https://opentelemetry.io/schemas/1.46.0", resource.SchemaUrl);

        var actual = resource.Attributes.ToDictionary(x => x.Key, x => x.Value);
        Assert.Equal(7, actual.Count);
        Assert.Equal(ResourceAttributeConstants.GcpCloudProviderValue, actual[ResourceSemanticConventions.AttributeCloudProvider]);
        Assert.Equal("my-project", actual[ResourceSemanticConventions.AttributeCloudAccount]);
        Assert.Equal(ResourceAttributeConstants.GcpCloudRunPlatformValue, actual[ResourceSemanticConventions.AttributeCloudPlatform]);
        Assert.Equal("us-central1", actual[ResourceSemanticConventions.AttributeCloudRegion]);
        Assert.Equal(
            "//run.googleapis.com/projects/my-project/locations/us-central1/instances/my-instance",
            actual[ResourceSemanticConventions.AttributeCloudResourceId]);
        Assert.Equal("my-instance", actual[ResourceSemanticConventions.AttributeFaasName]);
        Assert.Equal("00bf4bf02da2388a1234567890abcdef", actual[ResourceSemanticConventions.AttributeFaasInstanceId]);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeFaasVersion, actual.Keys);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeCloudAvailabilityZone, actual.Keys);
    }

    [Fact]
    public void DetectCloudFunctionsFirstGenFromGceDetailsSetsAttributes()
    {
        using var scope = EnvironmentVariableScope.Create(
            (CloudRunConfigurationEnvVar, null),
            (CloudFunctionsTargetEnvVar, "HelloWorld"),
            (CloudRunServiceEnvVar, "my-function"),
            (CloudRunRevisionEnvVar, "3"),
            (CloudRunWorkerPoolEnvVar, null),
            (CloudRunInstanceEnvVar, null));

        var metadataJson = """
            {
                "project": { "projectId": "my-project" },
                "instance": {
                    "id": "00bf4bf02da2388a1234567890abcdef",
                    "region": "projects/1234567890/regions/us-east1",
                    "zone": "projects/1234567890/zones/us-east1-1"
                }
            }
            """;
        var details = GcePlatformDetails.TryLoad(metadataJson);
        Assert.NotNull(details);

        var resource = GcpResourceDetector.Detect(new Platform(details));

        Assert.NotNull(resource);
        Assert.Equal("https://opentelemetry.io/schemas/1.46.0", resource.SchemaUrl);

        var actual = resource.Attributes.ToDictionary(x => x.Key, x => x.Value);
        Assert.Equal(8, actual.Count);
        Assert.Equal(ResourceAttributeConstants.GcpCloudProviderValue, actual[ResourceSemanticConventions.AttributeCloudProvider]);
        Assert.Equal("my-project", actual[ResourceSemanticConventions.AttributeCloudAccount]);
        Assert.Equal(ResourceAttributeConstants.GcpCloudFunctionsPlatformValue, actual[ResourceSemanticConventions.AttributeCloudPlatform]);
        Assert.Equal("us-east1", actual[ResourceSemanticConventions.AttributeCloudRegion]);
        Assert.Equal(
            "//cloudfunctions.googleapis.com/projects/my-project/locations/us-east1/functions/my-function",
            actual[ResourceSemanticConventions.AttributeCloudResourceId]);
        Assert.Equal("my-function", actual[ResourceSemanticConventions.AttributeFaasName]);
        Assert.Equal("3", actual[ResourceSemanticConventions.AttributeFaasVersion]);
        Assert.Equal("00bf4bf02da2388a1234567890abcdef", actual[ResourceSemanticConventions.AttributeFaasInstanceId]);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeCloudAvailabilityZone, actual.Keys);
    }

    [Fact]
    public void DetectCloudFunctionsFirstGenWithoutServiceNameOmitsFaasNameAndResourceId()
    {
        using var scope = EnvironmentVariableScope.Create(
            (CloudRunConfigurationEnvVar, null),
            (CloudFunctionsTargetEnvVar, "HelloWorld"),
            (CloudRunServiceEnvVar, null),
            (CloudRunRevisionEnvVar, null),
            (CloudRunWorkerPoolEnvVar, null),
            (CloudRunInstanceEnvVar, null));

        var details = new GcePlatformDetails(
            metadataJson: """{"instance":{"id":"inst-1","region":"projects/12345/regions/us-east1"}}""",
            projectId: "my-project",
            instanceId: "inst-1",
            zoneName: "projects/12345/zones/us-east1-1");

        var resource = GcpResourceDetector.Detect(new Platform(details));
        var actual = resource.Attributes.ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal(5, actual.Count);
        Assert.Equal(ResourceAttributeConstants.GcpCloudFunctionsPlatformValue, actual[ResourceSemanticConventions.AttributeCloudPlatform]);
        Assert.Equal("us-east1", actual[ResourceSemanticConventions.AttributeCloudRegion]);
        Assert.Equal("inst-1", actual[ResourceSemanticConventions.AttributeFaasInstanceId]);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeFaasName, actual.Keys);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeFaasVersion, actual.Keys);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeCloudResourceId, actual.Keys);
    }

    [Fact]
    public void DetectChecksKConfigurationBeforeFunctionTargetForCloudRunFunctionsSecondGen()
    {
        using var scope = EnvironmentVariableScope.Create(
            (CloudRunConfigurationEnvVar, "my-fn-config"),
            (CloudFunctionsTargetEnvVar, "HelloWorld"),
            (CloudRunServiceEnvVar, "my-fn"),
            (CloudRunRevisionEnvVar, "my-fn-00001-abc"),
            (CloudRunWorkerPoolEnvVar, null),
            (CloudRunInstanceEnvVar, null));

        var metadataJson = """
            {
                "project": { "projectId": "my-project" },
                "instance": {
                    "id": "00bf4bf02da2388a1234567890abcdef",
                    "region": "projects/1234567890/regions/us-central1",
                    "zone": "projects/1234567890/zones/us-central1-1"
                }
            }
            """;
        var details = GcePlatformDetails.TryLoad(metadataJson);
        Assert.NotNull(details);

        var resource = GcpResourceDetector.Detect(new Platform(details));
        var actual = resource.Attributes.ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal(8, actual.Count);
        Assert.Equal(ResourceAttributeConstants.GcpCloudRunPlatformValue, actual[ResourceSemanticConventions.AttributeCloudPlatform]);
        Assert.Equal("us-central1", actual[ResourceSemanticConventions.AttributeCloudRegion]);
        Assert.Equal(
            "//run.googleapis.com/projects/my-project/locations/us-central1/services/my-fn",
            actual[ResourceSemanticConventions.AttributeCloudResourceId]);
        Assert.Equal("my-fn", actual[ResourceSemanticConventions.AttributeFaasName]);
        Assert.Equal("my-fn-00001-abc", actual[ResourceSemanticConventions.AttributeFaasVersion]);
        Assert.Equal("00bf4bf02da2388a1234567890abcdef", actual[ResourceSemanticConventions.AttributeFaasInstanceId]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("projects/12345/zones/invalid")]
    [InlineData("projects/12345/zones/us-central1")]
    [InlineData("projects/12345/regions/us-central1")]
    [InlineData("not-a-zone")]
    public void DetectServerlessWithMalformedZoneAndNoMetadataRegionOmitsRegionAndResourceId(string zoneName)
    {
        using var scope = EnvironmentVariableScope.Create(
            (CloudRunConfigurationEnvVar, null),
            (CloudFunctionsTargetEnvVar, null),
            (CloudRunWorkerPoolEnvVar, "my-worker-pool"),
            (CloudRunWorkerPoolRevisionEnvVar, null),
            (CloudRunInstanceEnvVar, null));

        var details = new GcePlatformDetails(
            metadataJson: "{}",
            projectId: "my-project",
            instanceId: string.Empty,
            zoneName: zoneName);

        var resource = GcpResourceDetector.Detect(new Platform(details));
        var actual = resource.Attributes.ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal(4, actual.Count);
        Assert.Equal(ResourceAttributeConstants.GcpCloudRunPlatformValue, actual[ResourceSemanticConventions.AttributeCloudPlatform]);
        Assert.Equal("my-worker-pool", actual[ResourceSemanticConventions.AttributeFaasName]);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeCloudRegion, actual.Keys);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeCloudResourceId, actual.Keys);
        Assert.DoesNotContain(ResourceSemanticConventions.AttributeFaasInstanceId, actual.Keys);
    }

    [Fact]
    public void DetectServerlessLogsMalformedMetadataAndFallsBackToGceDetails()
    {
        using var listener = new InMemoryEventListener(GcpResourcesEventSource.Log);
        using var scope = EnvironmentVariableScope.Create(
            (CloudRunConfigurationEnvVar, null),
            (CloudFunctionsTargetEnvVar, null),
            (CloudRunWorkerPoolEnvVar, null),
            (CloudRunInstanceEnvVar, "my-instance"));

        var details = new GcePlatformDetails(
            metadataJson: "json",
            projectId: "my-project",
            instanceId: "inst-fallback",
            zoneName: "projects/12345/zones/us-west4-ai2b");

        var resource = GcpResourceDetector.Detect(new Platform(details));
        var actual = resource.Attributes.ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal(7, actual.Count);
        Assert.Equal(ResourceAttributeConstants.GcpCloudRunPlatformValue, actual[ResourceSemanticConventions.AttributeCloudPlatform]);
        Assert.Equal("us-west4", actual[ResourceSemanticConventions.AttributeCloudRegion]);
        Assert.Equal(
            "//run.googleapis.com/projects/my-project/locations/us-west4/instances/my-instance",
            actual[ResourceSemanticConventions.AttributeCloudResourceId]);
        Assert.Equal("my-instance", actual[ResourceSemanticConventions.AttributeFaasName]);
        Assert.Equal("inst-fallback", actual[ResourceSemanticConventions.AttributeFaasInstanceId]);

        var failed = Assert.Single(listener.Events, e => e.EventName == nameof(GcpResourcesEventSource.FailedToExtractResourceAttributes));
        Assert.Equal(EventLevel.Warning, failed.Level);
        Assert.Contains(nameof(GcpResourceDetector), failed.Payload!);
    }

    [Fact]
    public void DetectGceWhenServerlessEnvVarsAreEmpty()
    {
        using var scope = EnvironmentVariableScope.Create(
            (CloudRunConfigurationEnvVar, string.Empty),
            (CloudFunctionsTargetEnvVar, string.Empty),
            (CloudRunWorkerPoolEnvVar, string.Empty),
            (CloudRunInstanceEnvVar, string.Empty));

        var details = new GcePlatformDetails(
            metadataJson: "{}",
            projectId: "my-project",
            instanceId: "instanceId",
            zoneName: "projects/12345/zones/us-central1-a");

        var resource = GcpResourceDetector.Detect(new Platform(details));
        var actual = resource.Attributes.ToDictionary(x => x.Key, x => x.Value);

        Assert.Equal(5, actual.Count);
        Assert.Equal(ResourceAttributeConstants.GcpGcePlatformValue, actual[ResourceSemanticConventions.AttributeCloudPlatform]);
        Assert.Equal("instanceId", actual[ResourceSemanticConventions.AttributeHostId]);
        Assert.Equal("us-central1-a", actual[ResourceSemanticConventions.AttributeCloudAvailabilityZone]);
    }
}

// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using Google.Api.Gax;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Resources.Gcp;

/// <summary>
/// Resource detector for Google Cloud Platform (GCP).
/// </summary>
internal sealed class GcpResourceDetector : IResourceDetector
{
    private static readonly Version SemanticConventionsVersion = new(1, 46, 0);

    /// <inheritdoc/>
    public Resource Detect()
    {
        try
        {
            return Detect(Platform.Instance());
        }
        catch (Exception ex)
        {
            GcpResourcesEventSource.Log.ResourceAttributesExtractException(nameof(GcpResourceDetector), ex);
            return Resource.Empty;
        }
    }

    internal static Resource Detect(Platform? platform)
    {
        if (platform == null || platform.ProjectId == null)
        {
            return Resource.Empty;
        }

        var attributeList = platform.Type switch
        {
            PlatformType.Gke => ExtractGkeResourceAttributes(platform),
            PlatformType.CloudRun => ExtractCloudRunResourceAttributes(platform),
            PlatformType.CloudRunJob => ExtractCloudRunJobResourceAttributes(platform),
            PlatformType.Gae => ExtractGaeResourceAttributes(platform),
            PlatformType.Gce => ExtractGceResourceAttributes(platform),
            PlatformType.Unknown => ExtractGceResourceAttributes(platform),
            _ => ExtractGceResourceAttributes(platform),
        };

        return new Resource(attributeList, Internal.SchemaUrls.Get(SemanticConventionsVersion));
    }

    internal static List<KeyValuePair<string, object>> ExtractGkeResourceAttributes(Platform platform)
    {
        List<KeyValuePair<string, object>> attributeList =
        [
            new(ResourceSemanticConventions.AttributeCloudProvider, ResourceAttributeConstants.GcpCloudProviderValue),
            new(ResourceSemanticConventions.AttributeCloudAccount, platform.ProjectId),
            new(ResourceSemanticConventions.AttributeCloudPlatform, ResourceAttributeConstants.GcpGkePlatformValue),
        ];

        if (platform.GkeDetails is { } details)
        {
            AddGkeClusterLocation(attributeList, details.ClusterLocation);
            attributeList.Add(new(ResourceSemanticConventions.AttributeHostId, details.InstanceId));
            attributeList.Add(new(ResourceSemanticConventions.AttributeK8sCluster, details.ClusterName));
            attributeList.Add(new(ResourceSemanticConventions.AttributeK8sNamespace, details.NamespaceId));
            attributeList.Add(new(ResourceSemanticConventions.AttributeK8sPod, details.HostName));
        }

        return attributeList;
    }

    internal static List<KeyValuePair<string, object>> ExtractCloudRunResourceAttributes(Platform platform)
    {
        List<KeyValuePair<string, object>> attributeList =
        [
            new(ResourceSemanticConventions.AttributeCloudProvider, ResourceAttributeConstants.GcpCloudProviderValue),
            new(ResourceSemanticConventions.AttributeCloudAccount, platform.ProjectId),
            new(ResourceSemanticConventions.AttributeCloudPlatform, ResourceAttributeConstants.GcpCloudRunPlatformValue),
        ];

        if (platform.CloudRunDetails is { } details)
        {
            var (instanceId, metadataRegion) = ExtractCloudRunInstanceMetadata(details.MetadataJson);
            var region = metadataRegion ?? details.Region;

            attributeList.Add(new(ResourceSemanticConventions.AttributeCloudAvailabilityZone, details.Zone));
            attributeList.Add(new(ResourceSemanticConventions.AttributeCloudRegion, region));
            attributeList.Add(new(ResourceSemanticConventions.AttributeFaasName, details.ServiceName));
            attributeList.Add(new(ResourceSemanticConventions.AttributeFaasVersion, details.RevisionName));

            if (instanceId is { Length: > 0 })
            {
                attributeList.Add(new(ResourceSemanticConventions.AttributeFaasInstanceId, instanceId));
            }

            AddCloudResourceId(
                attributeList,
                platform.ProjectId,
                region,
                "services",
                details.ServiceName);
        }

        return attributeList;
    }

    internal static List<KeyValuePair<string, object>> ExtractCloudRunJobResourceAttributes(Platform platform)
    {
        List<KeyValuePair<string, object>> attributeList =
        [
            new(ResourceSemanticConventions.AttributeCloudAccount, platform.ProjectId),
            new(ResourceSemanticConventions.AttributeCloudPlatform, ResourceAttributeConstants.GcpCloudRunPlatformValue),
            new(ResourceSemanticConventions.AttributeCloudProvider, ResourceAttributeConstants.GcpCloudProviderValue),
        ];

        // Google.Api.Gax reports CloudRunJobDetails for this platform type; GceDetails is null.
        if (platform.CloudRunJobDetails is { } details)
        {
            var (instanceId, metadataRegion) = ExtractCloudRunInstanceMetadata(details.MetadataJson);
            var region = metadataRegion ?? details.Region;

            if (details.Zone is { Length: > 0 } zone)
            {
                attributeList.Add(new(ResourceSemanticConventions.AttributeCloudAvailabilityZone, zone));
            }

            if (region is { Length: > 0 })
            {
                attributeList.Add(new(ResourceSemanticConventions.AttributeCloudRegion, region));
            }

            if (details.JobName is { Length: > 0 } jobName)
            {
                attributeList.Add(new(ResourceSemanticConventions.AttributeFaasName, jobName));
            }

            if (instanceId is { Length: > 0 })
            {
                attributeList.Add(new(ResourceSemanticConventions.AttributeFaasInstanceId, instanceId));
            }

            AddCloudResourceId(
                attributeList,
                platform.ProjectId,
                region,
                "jobs",
                details.JobName);
        }

        // https://github.com/open-telemetry/semantic-conventions/blob/v1.46.0/docs/resource/cloud-provider/gcp/cloud-run.md
        if (Environment.GetEnvironmentVariable(ResourceAttributeConstants.CloudRunExecutionEnvVar) is { Length: > 0 } execution)
        {
            attributeList.Add(new(ResourceAttributeConstants.AttributeGcpCloudRunJobExecution, execution));
        }

        if (Environment.GetEnvironmentVariable(ResourceAttributeConstants.CloudRunTaskIndexEnvVar) is { Length: > 0 } taskIndex &&
            int.TryParse(taskIndex, NumberStyles.Integer, CultureInfo.InvariantCulture, out var taskIndexValue))
        {
            attributeList.Add(new(ResourceAttributeConstants.AttributeGcpCloudRunJobTaskIndex, taskIndexValue));
        }

        return attributeList;
    }

    internal static List<KeyValuePair<string, object>> ExtractGaeResourceAttributes(Platform platform)
    {
        List<KeyValuePair<string, object>> attributeList =
        [
            new(ResourceSemanticConventions.AttributeCloudProvider, ResourceAttributeConstants.GcpCloudProviderValue),
            new(ResourceSemanticConventions.AttributeCloudAccount, platform.ProjectId),
            new(ResourceSemanticConventions.AttributeCloudPlatform, ResourceAttributeConstants.GcpGaePlatformValue),
        ];

        if (platform.GaeDetails is { } details)
        {
            // The resource is the service version that the instance belongs to,
            // e.g. //appengine.googleapis.com/apps/{project}/services/{service}/versions/{version}.
            AddFullResourceName(
                attributeList,
                "appengine.googleapis.com",
                $"apps/{platform.ProjectId}/services/{details.ServiceId}/versions/{details.VersionId}",
                platform.ProjectId,
                details.ServiceId,
                details.VersionId);
        }

        return attributeList;
    }

    internal static List<KeyValuePair<string, object>> ExtractGceResourceAttributes(Platform platform)
    {
        List<KeyValuePair<string, object>> attributeList =
        [
            new(ResourceSemanticConventions.AttributeCloudProvider, ResourceAttributeConstants.GcpCloudProviderValue),
            new(ResourceSemanticConventions.AttributeCloudAccount, platform.ProjectId),
        ];

        if (platform.GceDetails is { } details)
        {
            attributeList.Add(new(ResourceSemanticConventions.AttributeCloudPlatform, ResourceAttributeConstants.GcpGcePlatformValue));
            attributeList.Add(new(ResourceSemanticConventions.AttributeHostId, details.InstanceId));
            attributeList.Add(new(ResourceSemanticConventions.AttributeCloudAvailabilityZone, details.Location));

            AddGceInstanceAttributes(attributeList, details.MetadataJson, platform.ProjectId, details.Location);
        }

        return attributeList;
    }

    private static void AddGkeClusterLocation(
        List<KeyValuePair<string, object>> attributeList,
        string? clusterLocation)
    {
        if (clusterLocation is not { Length: > 0 })
        {
            return;
        }

        // https://github.com/open-telemetry/semantic-conventions/blob/v1.46.0/docs/resource/cloud.md
        // GKE's instance/attributes/cluster-location metadata is either a region
        // (e.g. "us-central1", 1 hyphen) or a zone (e.g. "us-central1-c" or
        // "us-west4-ai2b", 2 hyphens).
        var hyphenCount = 0;
        var firstHyphen = -1;
        var secondHyphen = -1;

        for (var i = 0; i < clusterLocation.Length; i++)
        {
            var ch = clusterLocation[i];
            if (ch == '-')
            {
                hyphenCount++;
                if (hyphenCount == 1)
                {
                    firstHyphen = i;
                }
                else if (hyphenCount == 2)
                {
                    secondHyphen = i;
                }
                else
                {
                    return;
                }
            }
            else if (ch is not ((>= 'a' and <= 'z') or (>= '0' and <= '9')))
            {
                return;
            }
        }

        if (hyphenCount == 1)
        {
            if (firstHyphen > 0 && firstHyphen < clusterLocation.Length - 1)
            {
                attributeList.Add(new(ResourceSemanticConventions.AttributeCloudRegion, clusterLocation));
            }
        }
        else if (hyphenCount == 2)
        {
            if (firstHyphen > 0
                && secondHyphen > firstHyphen + 1
                && secondHyphen < clusterLocation.Length - 1)
            {
                attributeList.Add(new(
                    ResourceSemanticConventions.AttributeCloudAvailabilityZone,
                    clusterLocation));
                attributeList.Add(new(
                    ResourceSemanticConventions.AttributeCloudRegion,
                    clusterLocation.Substring(0, secondHyphen)));
            }
        }
    }

    private static (string? InstanceId, string? Region) ExtractCloudRunInstanceMetadata(string? metadataJson)
    {
        if (metadataJson is not { Length: > 0 })
        {
            return (null, null);
        }

        try
        {
            using var metadata = JsonDocument.Parse(metadataJson);
            if (metadata.RootElement.ValueKind != JsonValueKind.Object
                || !metadata.RootElement.TryGetProperty("instance", out var instance)
                || instance.ValueKind != JsonValueKind.Object)
            {
                return (null, null);
            }

            string? instanceId = null;
            if (instance.TryGetProperty("id", out var idElement))
            {
                if (idElement.ValueKind == JsonValueKind.String
                    && idElement.GetString()?.Trim() is { Length: > 0 } stringId)
                {
                    instanceId = stringId;
                }
                else if (idElement.ValueKind == JsonValueKind.Number
                    && idElement.TryGetUInt64(out var numericId))
                {
                    instanceId = numericId.ToString(CultureInfo.InvariantCulture);
                }
            }

            string? region = null;
            if (instance.TryGetProperty("region", out var regionElement)
                && regionElement.ValueKind == JsonValueKind.String
                && regionElement.GetString() is { Length: > 0 } rawRegion)
            {
                region = ParseRegionFromMetadata(rawRegion);
            }

            return (instanceId, region);
        }
        catch (JsonException ex)
        {
            GcpResourcesEventSource.Log.ResourceAttributesExtractException(nameof(GcpResourceDetector), ex);
            return (null, null);
        }
    }

    private static string? ParseRegionFromMetadata(string rawRegion)
    {
        // Cloud Run metadata server returns instance/region as
        // "projects/<project-number>/regions/<region>" (or with a leading "/").
        // https://cloud.google.com/run/docs/container-contract#metadata-server
        var trimmed = rawRegion.Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

#if NET
        var slashIndex = trimmed.IndexOf('/', StringComparison.Ordinal);
#else
        var slashIndex = trimmed.IndexOf('/');
#endif
        if (slashIndex < 0)
        {
            return trimmed;
        }

        var path = slashIndex == 0 ? trimmed.Substring(1) : trimmed;
        var segments = path.Split('/');
        if (segments.Length == 4
            && string.Equals(segments[0], "projects", StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(segments[1])
            && string.Equals(segments[2], "regions", StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(segments[3]))
        {
            var region = segments[3].Trim();
            return region.Length > 0 ? region : null;
        }

        return null;
    }

    private static void AddCloudResourceId(
        List<KeyValuePair<string, object>> attributeList,
        string? projectId,
        string? region,
        string resourceCollection,
        string? resourceName)
    {
        // https://github.com/open-telemetry/semantic-conventions/blob/v1.46.0/docs/resource/cloud.md
        if (projectId is { Length: > 0 } && region is { Length: > 0 } && resourceName is { Length: > 0 })
        {
            attributeList.Add(new(
                ResourceSemanticConventions.AttributeCloudResourceId,
                $"//run.googleapis.com/projects/{projectId}/locations/{region}/{resourceCollection}/{resourceName}"));
        }
    }

    private static void AddFullResourceName(
        List<KeyValuePair<string, object>> attributeList,
        string service,
        string path,
        params string?[] requiredParts)
    {
        // https://github.com/open-telemetry/semantic-conventions/blob/v1.46.0/docs/resource/cloud.md
        // https://docs.cloud.google.com/asset-inventory/docs/asset-names
        // Only emit the full resource name if every part used to build it is known.
        foreach (var part in requiredParts)
        {
            if (part is not { Length: > 0 })
            {
                return;
            }
        }

        attributeList.Add(new(ResourceSemanticConventions.AttributeCloudResourceId, $"//{service}/{path}"));
    }

    private static void AddGceInstanceAttributes(List<KeyValuePair<string, object>> attributeList, string? metadataJson, string? projectId, string? zone)
    {
        if (metadataJson is not { Length: > 0 })
        {
            return;
        }

        try
        {
            using var metadata = JsonDocument.Parse(metadataJson);
            if (metadata.RootElement.ValueKind != JsonValueKind.Object
                || !metadata.RootElement.TryGetProperty("instance", out var instance)
                || instance.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (instance.TryGetProperty("machineType", out var machineTypeElement)
                && machineTypeElement.ValueKind == JsonValueKind.String
                && machineTypeElement.GetString() is { Length: > 0 } machineType)
            {
                attributeList.Add(new(ResourceSemanticConventions.AttributeHostType, machineType));
            }

            // The image is a resource path such as "projects/debian-cloud/global/images/debian-12-bookworm-v20240110".
            if (instance.TryGetProperty("image", out var imageElement)
                && imageElement.ValueKind == JsonValueKind.String
                && imageElement.GetString() is { Length: > 0 } image)
            {
#if NET11_0_OR_GREATER
                var imageName = image.Substring(image.LastIndexOf('/', StringComparison.Ordinal) + 1);
#else
                var imageName = image.Substring(image.LastIndexOf('/') + 1);
#endif
                if (imageName.Length > 0)
                {
                    attributeList.Add(new(ResourceSemanticConventions.AttributeHostImageName, imageName));
                }
            }

            // The name of the instance, which is the identifying attribute of the gcp.gce.instance entity.
            // https://github.com/open-telemetry/semantic-conventions/blob/v1.46.0/docs/resource/cloud-provider/gcp/gce.md
            if (instance.TryGetProperty("name", out var nameElement)
                && nameElement.ValueKind == JsonValueKind.String
                && nameElement.GetString() is { Length: > 0 } name)
            {
                attributeList.Add(new(ResourceAttributeConstants.AttributeGcpGceInstanceName, name));

                // The resource is the instance, e.g. //compute.googleapis.com/projects/{project}/zones/{zone}/instances/{name}.
                AddFullResourceName(
                    attributeList,
                    "compute.googleapis.com",
                    $"projects/{projectId}/zones/{zone}/instances/{name}",
                    projectId,
                    zone,
                    name);
            }
        }
        catch (JsonException ex)
        {
            GcpResourcesEventSource.Log.ResourceAttributesExtractException(nameof(GcpResourceDetector), ex);
        }
    }
}

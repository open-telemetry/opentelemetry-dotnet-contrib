// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

#if NET
using System.Runtime.InteropServices;
using System.Text;
using OpenTelemetry.AWS;
using OpenTelemetry.Resources.AWS.Models;

namespace OpenTelemetry.Resources.AWS;

/// <summary>
/// Resource detector for application running in AWS EKS.
/// </summary>
internal sealed class AWSEKSDetector : IResourceDetector
{
    private const string AWSEKSMetadataFilePath = "/proc/self/cgroup";
    private const string ContainerSandboxMountPointKey = "CONTAINER_SANDBOX_MOUNT_POINT";
    private const string AWSClusterInfoUrl = "https://kubernetes.default.svc/api/v1/namespaces/amazon-cloudwatch/configmaps/cluster-info";
    private const string AWSAuthUrl = "https://kubernetes.default.svc/api/v1/namespaces/kube-system/configmaps/aws-auth";

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    private readonly AWSSemanticConventions semanticConventionBuilder;

    public AWSEKSDetector(AWSSemanticConventions semanticConventionBuilder)
    {
        this.semanticConventionBuilder = semanticConventionBuilder;
    }

    /// <summary>
    /// Detector the required and optional resource attributes from AWS EKS.
    /// </summary>
    /// <returns>Resource with key-value pairs of resource attributes.</returns>
    public Resource Detect()
    {
        var isWindows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        var serviceAccountDirectory = GetServiceAccountDirectory(
            isWindows,
            Environment.GetEnvironmentVariable(ContainerSandboxMountPointKey));
        var separator = isWindows ? '\\' : '/';

        var credentials = GetEKSCredentials($"{serviceAccountDirectory}{separator}token");
        using var httpClientHandler = ServerCertificateValidationHandler.Create(
            $"{serviceAccountDirectory}{separator}ca.crt",
            AWSResourcesEventSource.Log);

        // Windows containers have no cgroup file to read the container id from.
        var containerId = isWindows ? null : GetEKSContainerId(AWSEKSMetadataFilePath);

        return credentials == null || !IsEKSProcess(credentials, httpClientHandler)
            ? Resource.Empty
            : new Resource(
                this.ExtractResourceAttributes(
                    GetEKSClusterName(credentials, httpClientHandler),
                    containerId),
                Internal.SchemaUrls.Get(this.semanticConventionBuilder.Version));
    }

    internal static string GetServiceAccountDirectory(bool isWindows, string? containerSandboxMountPoint)
    {
        if (!isWindows)
        {
            return "/var/run/secrets/kubernetes.io/serviceaccount";
        }

        // On Windows nodes the service account volume is mounted at the equivalent
        // path under C:\. HostProcess containers instead expose it under the
        // container sandbox mount point. See
        // https://kubernetes.io/docs/tasks/configure-pod-container/create-hostprocess-pod/.
        return string.IsNullOrEmpty(containerSandboxMountPoint)
            ? @"C:\var\run\secrets\kubernetes.io\serviceaccount"
            : $@"{containerSandboxMountPoint.TrimEnd('\\')}\var\run\secrets\kubernetes.io\serviceaccount";
    }

    internal static string? GetEKSCredentials(string path)
    {
        try
        {
            var stringBuilder = new StringBuilder("Bearer ");

            using (var streamReader = ResourceDetectorUtils.GetStreamReader(path))
            {
                stringBuilder.Append(streamReader.ReadToEnd().Trim());
            }

            return stringBuilder.ToString();
        }
        catch (Exception ex)
        {
            AWSResourcesEventSource.Log.ResourceAttributesExtractException($"{nameof(AWSEKSDetector)} : Failed to load client token", ex);
        }

        return null;
    }

    internal static string? GetEKSContainerId(string path)
    {
        try
        {
            using var streamReader = ResourceDetectorUtils.GetStreamReader(path);

            string? line = null;

            while ((line = streamReader.ReadLine()) is not null)
            {
                var containerId = CgroupContainerIdParser.GetContainerId(line.Trim());
                if (containerId != null)
                {
                    return containerId;
                }
            }
        }
        catch (Exception ex)
        {
            AWSResourcesEventSource.Log.ResourceAttributesExtractException($"{nameof(AWSEKSDetector)} : Failed to get Container Id", ex);
        }

        return null;
    }

    internal static AWSEKSClusterInformationModel? DeserializeResponse(string response) =>
#if NET
        ResourceDetectorUtils.DeserializeFromString(response, SourceGenerationContext.Default.AWSEKSClusterInformationModel);
#else
        ResourceDetectorUtils.DeserializeFromString<AWSEKSClusterInformationModel>(response);
#endif

    internal List<KeyValuePair<string, object>> ExtractResourceAttributes(string? clusterName, string? containerId)
    {
        var resourceAttributes =
            this.semanticConventionBuilder
                .AttributeBuilder
                .AddAttributeCloudProviderIsAWS()
                .AddAttributeCloudPlatformIsAwsEks()
                .AddAttributeK8SClusterName(clusterName)
                .AddAttributeContainerId(containerId)
                .Build();

        return resourceAttributes;
    }

    private static string? GetEKSClusterName(string credentials, HttpClientHandler? httpClientHandler)
    {
        try
        {
            var clusterInfo = GetEKSClusterInfo(credentials, httpClientHandler);
            return DeserializeResponse(clusterInfo)?.Data?.ClusterName;
        }
        catch (Exception ex)
        {
            AWSResourcesEventSource.Log.ResourceAttributesExtractException($"{nameof(AWSEKSDetector)} : Failed to get cluster information", ex);
        }

        return null;
    }

    private static bool IsEKSProcess(string credentials, HttpClientHandler? httpClientHandler)
    {
        string? awsAuth = null;
        try
        {
            using var scope = SuppressInstrumentationScope.Begin();
            awsAuth = ResourceDetectorUtils.SendOutRequest(AWSAuthUrl, HttpMethod.Get, new KeyValuePair<string, string>("Authorization", credentials), RequestTimeout, httpClientHandler);
        }
        catch (Exception ex)
        {
            AWSResourcesEventSource.Log.ResourceAttributesExtractException($"{nameof(AWSEKSDetector)} : Failed to get EKS information", ex);
        }

        return !string.IsNullOrEmpty(awsAuth);
    }

    private static string GetEKSClusterInfo(string credentials, HttpClientHandler? httpClientHandler)
    {
        using var scope = SuppressInstrumentationScope.Begin();
        return ResourceDetectorUtils.SendOutRequest(AWSClusterInfoUrl, HttpMethod.Get, new KeyValuePair<string, string>("Authorization", credentials), RequestTimeout, httpClientHandler);
    }
}
#endif

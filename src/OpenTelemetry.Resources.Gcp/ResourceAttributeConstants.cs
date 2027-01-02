// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

namespace OpenTelemetry.Resources.Gcp;

internal sealed class ResourceAttributeConstants
{
    // GCP resource attributes constant values
    internal const string GcpCloudProviderValue = "gcp";
    internal const string GcpGcePlatformValue = "gcp_compute_engine";
    internal const string GcpGaePlatformValue = "gcp_app_engine";
    internal const string GcpCloudRunPlatformValue = "gcp_cloud_run";
    internal const string GcpCloudFunctionsPlatformValue = "gcp_cloud_functions";
    internal const string GcpGkePlatformValue = "gcp_kubernetes_engine";

    // GCP-specific resource attribute names
    // https://github.com/open-telemetry/semantic-conventions/blob/v1.46.0/docs/resource/cloud-provider/gcp/cloud-run.md
    internal const string AttributeGcpCloudRunJobExecution = "gcp.cloud_run.job.execution";
    internal const string AttributeGcpCloudRunJobTaskIndex = "gcp.cloud_run.job.task_index";

    // https://github.com/open-telemetry/semantic-conventions/blob/v1.46.0/docs/resource/cloud-provider/gcp/gce.md
    internal const string AttributeGcpGceInstanceName = "gcp.gce.instance.name";

    // Environment variables set by Cloud Run and Cloud Functions
    // https://cloud.google.com/run/docs/container-contract#services-env-vars
    // https://cloud.google.com/run/docs/container-contract#jobs-env-vars
    // https://cloud.google.com/run/docs/container-contract#worker-pools-env-vars
    // https://cloud.google.com/run/docs/instances/create-and-manage-instances
    // https://cloud.google.com/functions/docs/configuring/env-var#newer_runtimes
    internal const string CloudRunConfigurationEnvVar = "K_CONFIGURATION";
    internal const string CloudRunServiceEnvVar = "K_SERVICE";
    internal const string CloudRunRevisionEnvVar = "K_REVISION";
    internal const string CloudRunExecutionEnvVar = "CLOUD_RUN_EXECUTION";
    internal const string CloudRunTaskIndexEnvVar = "CLOUD_RUN_TASK_INDEX";
    internal const string CloudRunWorkerPoolEnvVar = "CLOUD_RUN_WORKER_POOL";
    internal const string CloudRunWorkerPoolRevisionEnvVar = "CLOUD_RUN_REVISION";
    internal const string CloudRunInstanceEnvVar = "CLOUD_RUN_INSTANCE";
    internal const string CloudFunctionsTargetEnvVar = "FUNCTION_TARGET";
}

# Changelog

## Unreleased

## 1.22.0-beta.1

Released 2026-Dec-18

* Updated OpenTelemetry core component version(s) to `1.22.0`.
  ([#6228](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6228))

* The Azure VM detector no longer emits an empty `cloud.resource_id` resource
  attribute when the instance metadata does not contain a resource ID.
  ([#6258](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6258))

## 1.21.0-beta.2

Released 2026-Dec-11

* Raised the minimum `System.Text.Json` version to `10.0.16` to address
  [CVE-2026-128145](https://github.com/advisories/GHSA-jhxf-6qff-p2jg).
  ([#6220](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6220))

## 1.21.0-beta.1

Released 2026-Nov-11

* **Breaking Change** Dropped support for `net8.0` and `net9.0`.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

* Add support for .NET 11.0.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

* Updated OpenTelemetry core component version(s) to `1.21.0`.
  ([#5969](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5969))

## 1.20.2-beta.1

Released 2026-Nov-05

* Updated Semantic Conventions version to `1.45.0`.
  ([#5833](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5833))

* The Azure VM resource detector no longer follows HTTP redirects returned by
  the Azure Instance Metadata Service endpoint. A redirect response is now
  treated as a failed detection.
  ([#5843](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5843))

## 1.20.1-beta.1

Released 2026-Oct-21

* Updated OpenTelemetry core component version(s) to `1.20.1`.
  ([#5651](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5651))

## 1.20.0-beta.1

Released 2026-Oct-15

* Fixed the Azure VM resource detector's two second timeout not applying to
  reading the body of the response from the Azure Instance Metadata Service.
  ([#5453](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5453))

* A failure of the Azure VM resource detector is now only remembered for one
  minute instead of for the lifetime of the process, so that a transient
  failure no longer prevents providers built later from detecting the Azure VM
  resource attributes.
  ([#5453](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5453))

* Updated OpenTelemetry core component version(s) to `1.20.0`.
  ([#5541](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5541))

## 1.19.1-beta.2

Released 2026-Sep-24

* Add `cloud.account.id` and `azure.resource_group.name` attributes to the Azure
  VM resource detector.
  ([#5195](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5195))

## 1.19.1-beta.1

Released 2026-Sep-21

* Updated OpenTelemetry core component version(s) to `1.19.1`.
  ([#5329](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5329))

## 1.19.0-beta.1

Released 2026-Sep-18

* Updated OpenTelemetry core component version(s) to `1.19.0`.
  ([#5240](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5240))

## 1.18.0-beta.2

Released 2026-Sep-10

* Add `cloud.account.id` and `azure.resource_group.name` attributes to the Azure
  App Service resource detector.
  ([#5138](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5138))

* Updated the following values for the `cloud.platform` attribute to
  comply with v1.43.0 of the OpenTelemetry Semantic Conventions:
  * `azure_app_service` to `azure.app_service`
  * `azure_container_apps` to `azure.container_apps`
  * `azure_vm` to `azure.vm`
  ([#5143](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5143))

* Log an event when a resource detector does not detect any attributes because
  none of the environment variables that identify the platform are set.
  ([#5169](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5169))

* Skip Azure VM resource detection on Azure App Service to prevent unnecessary
  requests to the Azure Instance Metadata Service.
  ([#5167](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5167))

* Add `host.image.id`, `host.image.name` and `host.image.version` attributes to
  the Azure VM resource detector.
  ([#5194](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5194))

* Updated semantic conventions to
  [v1.44.0](https://github.com/open-telemetry/semantic-conventions/blob/v1.44.0/docs/resource/host.md).
  ([#5194](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5194))

## 1.18.0-beta.1

Released 2026-Aug-21

* Updated OpenTelemetry core component version(s) to `1.18.0`.
  ([#5022](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5022))

## 1.17.0-beta.1

Released 2026-Jul-22

* Updated OpenTelemetry core component version(s) to `1.17.0`.
  ([#4773](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4773))

* Add schema URL to resource detectors.
  ([#4775](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4775))

* Fix `os.type` not being normalized to lowercase for Azure VMs.
  ([#4775](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4775))

* Add event source to log exceptions during resource detection.
  ([#4775](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4775))

## 1.16.0-beta.1

Released 2026-Jul-10

* Update `System.Text.Json` for `netstandard2.0` to `8.0.5`.
  ([#4154](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4154))

* Updated OpenTelemetry core component version(s) to `1.16.0`.
  ([#4487](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4487))

* Assemblies are now digitally signed using cosign.
  ([#4637](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4637))

## 1.15.1-beta.1

Released 2026-Apr-21

* Limit how much of the response body is consumed from metadata service HTTP responses
  to resolve [GHSA-vc24-j8c5-2vw4](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/security/advisories/GHSA-vc24-j8c5-2vw4).
  ([#4121](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4121))

* Updated OpenTelemetry core component version(s) to `1.15.3`.
  ([#4166](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4166))

## 1.15.0-beta.1

Released 2026-Jan-21

* Updated OpenTelemetry core component version(s) to `1.15.0`.
  ([#3721](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3721))

## 1.14.0-beta.1

Released 2025-Nov-13

* Renamed `deployment.environment` attribute to `deployment.environment.name`
  in Azure App Service Resource Detector.
  ([#3366](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3366))

* Add support for .NET 10.0.
  ([#2822](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2822))

* Update .NET 10.0 NuGet package versions from `10.0.0-rc.2.25502.107` to `10.0.0`.
  ([#3403](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3403))

* Updated OpenTelemetry core component version(s) to `1.14.0`.
  ([#3403](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3403))

## 1.13.0-beta.1

Released 2025-Oct-22

* Removed azure.vm.sku attribute from Azure VM resource detector.
  ([#2979](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2979))

* Updated OpenTelemetry core component version(s) to `1.13.1`.
  ([#3218](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3218))

## 1.12.0-beta.1

Released 2025-May-06

* Updated OpenTelemetry core component version(s) to `1.12.0`.
  ([#2725](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2725))

## 1.11.0-beta.2

Released 2025-Mar-05

* Updated OpenTelemetry core component version(s) to `1.11.2`.
  ([#2582](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2582))

## 1.11.0-beta.1

Released 2025-Jan-27

* Updated OpenTelemetry core component version(s) to `1.11.1`.
  ([#2477](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2477))

## 1.10.0-beta.1

Released 2024-Dec-09

* Drop support for .NET 6 as this target is no longer supported and add .NET 8 target.
  ([#2165](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2165))

* Added direct reference to `System.Text.Json` for the `net8.0` target with
  minimum version of `8.0.5` in response to
  [CVE-2024-43485](https://msrc.microsoft.com/update-guide/vulnerability/CVE-2024-43485).
  ([#2198](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2198))

* Updated OpenTelemetry core component version(s) to `1.10.0`.
  ([#2317](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2317))

## 1.0.0-beta.9

Released 2024-Sep-24

* Added support for [Azure Container Apps jobs](https://learn.microsoft.com/en-us/azure/container-apps/jobs?tabs=azure-cli).
  ([#2064](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2064))

* Added direct reference to `System.Text.Encodings.Web` with minimum version of
  `4.7.2` in response to [CVE-2021-26701](https://github.com/dotnet/runtime/issues/49377).
  ([#2056](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2056))

## 1.0.0-beta.8

Released 2024-Jun-18

* **Breaking Change**: Renamed method from `AddAppServiceDetector`
  to `AddAzureAppServiceDetector`.
  ([#1883](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1883))

* Updated OpenTelemetry core component version(s) to `1.9.0`.
  ([#1888](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1888))

## 1.0.0-beta.7

Released 2024-Jun-04

* **Breaking Change**: Renamed package from `OpenTelemetry.ResourceDetectors.Azure`
  to `OpenTelemetry.Resources.Azure`.
  ([#1840](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1840))

* **Breaking Change**: `AppServiceResourceDetector` type is now internal, use `ResourceBuilder`
  extension method `AddAppServiceDetector` to enable the detector.
  ([#1840](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1840))

* **Breaking Change**: `AzureVMResourceDetector` type is now internal, use `ResourceBuilder`
  extension method `AddAzureVMResourceDetector` to enable the detector.
  ([#1840](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1840))

* **Breaking Change**: `AzureContainerAppsResourceDetector` type is now
  internal, use `ResourceBuilder` extension method `AddAzureContainerAppsResourceDetector`
  to enable the detector.
  ([#1840](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1840))

* Update OpenTelemetry SDK version to `1.8.1`.
  ([#1668](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1668))

## 1.0.0-beta.6

Released 2024-Apr-05

* Update OpenTelemetry SDK version to `1.8.0`.
  ([#1635](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1635))

## 1.0.0-beta.5

Released 2024-Feb-05

* Added Azure Container Apps Resource Detector to generate attributes:
  `service.name`, `service.version`, `service.instance.id`, `cloud.provider` and
  `cloud.platform`.
  ([#1565](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1565))

## 1.0.0-beta.4

Released 2024-Jan-03

* Added NET6 target framework to support Trimming.
  ([#1405](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1405))

* Update OpenTelemetry SDK version to `1.7.0`.
  ([#1486](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1486))

## 1.0.0-beta.3

Released 2023-Sep-19

* Configured the `HttpClient` used for making the call to metadata service to
  use a `Timeout` to `2` seconds. This is to improve the start-up time of
  applications not running on Azure VMs.
  ([#1358](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1358))

* Updates to 1.6.0 of OpenTelemetry SDK.
  ([#1344](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1344))

* Suppress instrumentation for outgoing http call made to metadata service
  during `Detect()`.
  ([#1297](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1297))

## 1.0.0-beta.2

Released 2023-Jul-26

* Downgraded minimum required version for `System.Text.Json` to `4.7.2`.
  ([#1279](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1279))

## 1.0.0-beta.1

Released 2023-Jul-24

* For Azure VM Resource Detector:
  ([#1272](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1272/files))
  * **Updated attributes**: `azInst_vmId` to `host.id`, `azInst_location` to
    `cloud.region`, `azInst_name` to `host.name`, `azInst_osType` to `os.type`,
    `azInst_resourceId` to `cloud.resource_id`, `azInst_sku` to `azure.vm.sku`,
    `azInst_version` to `os.version`, `azInst_vmSize` to `host.type`,
    `azInst_vmScaleSetName` to `azure.vm.scaleset.name`.
  * **Added attributes**: `cloud.provider` and `cloud.platform`.
  * **Removed attributes**: `azInst_resourceGroupName`, `azInst_subscriptionId`.

* For Azure App Service:
 ([#1272](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1272/files))
  * **Updated attributes**: `appSrv_wsHost` to `host.id`, `appSrv_SlotName` to
    `deployment.environment`, `appSrv_wsStamp` to `azure.app.service.stamp`.
  * **Added attributes**: `cloud.resource_id`, `cloud.provider`,
    `cloud.platform`, `cloud.region`.
  * **Removed attribute**: `appSrv_ResourceGroup`.

* Updates to 1.5.0 of OpenTelemetry SDK.
  ([#1220](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1220))

* Added Azure VM resource detector.
  ([#1182](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1182))

## 1.0.0-alpha.1

Released 2023-Apr-19

* Add AppService resource detector.
  ([#989](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/989))

For more details, please refer to the [README](README.md).

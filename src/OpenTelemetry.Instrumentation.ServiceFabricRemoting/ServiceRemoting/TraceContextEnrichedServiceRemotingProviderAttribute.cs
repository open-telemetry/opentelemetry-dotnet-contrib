// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Fabric;
using Microsoft.ServiceFabric.Services.Remoting;
using Microsoft.ServiceFabric.Services.Remoting.FabricTransport;
using Microsoft.ServiceFabric.Services.Remoting.FabricTransport.Runtime;
using Microsoft.ServiceFabric.Services.Remoting.Runtime;
using Microsoft.ServiceFabric.Services.Remoting.V2;
using Microsoft.ServiceFabric.Services.Remoting.V2.Client;
using Microsoft.ServiceFabric.Services.Remoting.V2.FabricTransport.Client;
using Microsoft.ServiceFabric.Services.Remoting.V2.FabricTransport.Runtime;
using Microsoft.ServiceFabric.Services.Remoting.V2.Runtime;
using ClientExceptionConvertor = Microsoft.ServiceFabric.Services.Remoting.V2.Client.IExceptionConvertor;
using RuntimeExceptionConvertor = Microsoft.ServiceFabric.Services.Remoting.V2.Runtime.IExceptionConvertor;

namespace OpenTelemetry.Instrumentation.ServiceFabricRemoting;

/// <summary>
/// This attributes allows to set Fabric TCP transport as the default service remoting transport provider in the assembly and customization of it.
/// </summary>
/// <remarks>
/// This type is not sealed so that applications can derive from it to register custom exception convertors by
/// overriding <see cref="GetServiceExceptionConvertors"/> and <see cref="GetClientExceptionConvertors"/>, and to
/// customize the transport settings by overriding <see cref="ConfigureListenerSettings"/> and <see cref="ConfigureClientSettings"/>.
/// </remarks>
[AttributeUsage(AttributeTargets.Assembly)]
[SuppressMessage("Performance", "CA1813:Avoid unsealed attributes", Justification = "The attribute is designed to be derived from, so that applications can register custom exception convertors and customize the transport settings.")]
public class TraceContextEnrichedServiceRemotingProviderAttribute : FabricTransportServiceRemotingProviderAttribute
{
    private const string DefaultV2listenerName = "V2Listener";
    private const string DefaultWrappedMessageListenerName = "V2_1Listener";

    /// <summary>
    /// Initializes a new instance of the <see cref="TraceContextEnrichedServiceRemotingProviderAttribute"/> class.
    /// </summary>
    public TraceContextEnrichedServiceRemotingProviderAttribute()
    {
        this.RemotingClientVersion = RemotingClientVersion.V2;
        this.RemotingListenerVersion = RemotingListenerVersion.V2;
    }

    /// <summary>
    /// Gets or sets the maximum number of levels of inner exceptions that are serialized when a remoting call fails.
    /// When set to a value greater than zero it overrides the Service Fabric default.
    /// </summary>
    public int RemotingExceptionDepth { get; set; }

    internal static Func<FabricTransportRemotingSettings?> RemotingSettingsLoader { get; set; } = LoadRemotingSettings;

    internal static Func<FabricTransportRemotingListenerSettings?> ListenerSettingsLoader { get; set; } = LoadListenerSettings;

    /// <summary>
    /// Creates a V2 service remoting listener for remoting the service interface.
    /// </summary>
    /// <returns>
    ///  A Microsoft.ServiceFabric.Services.Remoting.V2.FabricTransport.Runtime.FabricTransportServiceRemotingListener
    ///  as Microsoft.ServiceFabric.Services.Remoting.Runtime.IServiceRemotingListener for the specified service implementation.
    /// </returns>
    public override Dictionary<string, Func<ServiceContext, IService, IServiceRemotingListener>> CreateServiceRemotingListeners()
    {
        var dictionary = new Dictionary<string, Func<ServiceContext, IService, IServiceRemotingListener>>();

        if ((this.RemotingListenerVersion & RemotingListenerVersion.V2) != 0)
        {
            dictionary[DefaultV2listenerName] = (serviceContext, serviceImplementation) =>
            {
                var listenerSettings = this.GetListenerSettings();
                var serviceRemotingMessageDispatcher = new ServiceRemotingMessageDispatcher(serviceContext, serviceImplementation);
                var dispatcherAdapter = new ServiceRemotingMessageDispatcherAdapter(serviceRemotingMessageDispatcher);

                return new FabricTransportServiceRemotingListener(
                    serviceContext,
                    dispatcherAdapter,
                    listenerSettings,
                    serializationProvider: null,
                    exceptionConvertors: this.GetServiceExceptionConvertors());
            };
        }

        if ((this.RemotingListenerVersion & RemotingListenerVersion.V2_1) != 0)
        {
            dictionary[DefaultWrappedMessageListenerName] = (serviceContext, serviceImplementation) =>
            {
                var listenerSettings = this.GetListenerSettings(useWrappedMessage: true);
                var serializationProvider = listenerSettings.UseWrappedMessage ? new WrappingServiceRemotingDataContractSerializationProvider() : null;
                var dispatcher = new ServiceRemotingMessageDispatcher(serviceContext, serviceImplementation, serializationProvider?.CreateMessageBodyFactory());

                return new FabricTransportServiceRemotingListener(
                    serviceContext,
                    new ServiceRemotingMessageDispatcherAdapter(dispatcher),
                    listenerSettings,
                    serializationProvider,
                    this.GetServiceExceptionConvertors());
            };
        }

        return dictionary;
    }

    /// <summary>
    /// Creates a V2 service remoting client factory for connecting to the service over remoted service interfaces.
    /// </summary>
    /// <param name="callbackMessageHandler"> The client implementation where the callbacks should be dispatched.</param>
    /// <returns>
    /// A Microsoft.ServiceFabric.Services.Remoting.V2.FabricTransport.Client.FabricTransportServiceRemotingClientFactory
    /// as Microsoft.ServiceFabric.Services.Remoting.V2.Client.IServiceRemotingClientFactory
    /// that can be used with Microsoft.ServiceFabric.Services.Remoting.Client.ServiceProxyFactory
    /// to generate service proxy to talk to a stateless or stateful service over remoted actor interface.
    /// </returns>
    public override IServiceRemotingClientFactory CreateServiceRemotingClientFactoryV2(IServiceRemotingCallbackMessageHandler? callbackMessageHandler)
    {
        var fabricTransportRemotingSettings = this.GetRemotingSettings();
        var fabricTransportServiceRemotingClientFactory = new FabricTransportServiceRemotingClientFactory(
            fabricTransportRemotingSettings,
            callbackMessageHandler,
            servicePartitionResolver: null,
            exceptionHandlers: null,
            traceId: null,
            serializationProvider: null,
            exceptionConvertors: this.GetClientExceptionConvertors());

        return new TraceContextEnrichedServiceRemotingClientFactoryAdapter(fabricTransportServiceRemotingClientFactory);
    }

    internal FabricTransportRemotingListenerSettings GetListenerSettings(bool useWrappedMessage = false)
    {
        var settings = ListenerSettingsLoader() ?? new FabricTransportRemotingListenerSettings();

        settings.MaxMessageSize = this.GetAndValidateMaxMessageSize(settings.MaxMessageSize);
        settings.OperationTimeout = this.GetAndValidateOperationTimeout(settings.OperationTimeout);
        settings.KeepAliveTimeout = this.GetAndValidateKeepAliveTimeout(settings.KeepAliveTimeout);
        settings.RemotingExceptionDepth = this.GetRemotingExceptionDepth(settings.RemotingExceptionDepth);

        if (useWrappedMessage)
        {
            settings.UseWrappedMessage = true;
        }

        this.ConfigureListenerSettings(settings);

        return settings;
    }

    internal FabricTransportRemotingSettings GetRemotingSettings()
    {
        var settings = RemotingSettingsLoader() ?? new FabricTransportRemotingSettings();

        settings.MaxMessageSize = this.GetAndValidateMaxMessageSize(settings.MaxMessageSize);
        settings.OperationTimeout = this.GetAndValidateOperationTimeout(settings.OperationTimeout);
        settings.KeepAliveTimeout = this.GetAndValidateKeepAliveTimeout(settings.KeepAliveTimeout);
        settings.ConnectTimeout = this.GetConnectTimeout(settings.ConnectTimeout);

        if (this.RemotingClientVersion == RemotingClientVersion.V2_1)
        {
            settings.UseWrappedMessage = true;
        }

        this.ConfigureClientSettings(settings);

        return settings;
    }

    /// <summary>
    /// Configures the settings of the remoting listener. Override this method to change settings that are not exposed
    /// by the attribute, such as <see cref="FabricTransportRemotingListenerSettings.ExceptionSerializationTechnique"/>.
    /// </summary>
    /// <remarks>
    /// This method is called after the settings have been loaded from the <c>TransportSettings</c> configuration section
    /// and the values set on the attribute have been applied, so any value set here takes precedence.
    /// </remarks>
    /// <param name="settings">The settings that will be used to create the listener.</param>
    protected virtual void ConfigureListenerSettings(FabricTransportRemotingListenerSettings settings)
    {
    }

    /// <summary>
    /// Configures the settings of the remoting client factory. Override this method to change settings that are not
    /// exposed by the attribute, such as <see cref="FabricTransportRemotingSettings.ExceptionDeserializationTechnique"/>.
    /// </summary>
    /// <remarks>
    /// This method is called after the settings have been loaded from the <c>TransportSettings</c> configuration section
    /// and the values set on the attribute have been applied, so any value set here takes precedence.
    /// </remarks>
    /// <param name="settings">The settings that will be used to create the client factory.</param>
    protected virtual void ConfigureClientSettings(FabricTransportRemotingSettings settings)
    {
    }

    /// <summary>
    /// Gets the exception convertors that the remoting listener uses to convert the exceptions thrown by the service
    /// implementation into a serializable form. Override this method to support custom exception types.
    /// </summary>
    /// <remarks>
    /// Service Fabric always appends its built-in convertors, so only convertors for custom exception types need to be returned here.
    /// </remarks>
    /// <returns>The exception convertors to register with the listener, or <see langword="null"/> to register none.</returns>
    protected virtual IEnumerable<RuntimeExceptionConvertor>? GetServiceExceptionConvertors() => null;

    /// <summary>
    /// Gets the exception convertors that the remoting client uses to reconstruct the exceptions thrown by the service
    /// implementation. Override this method to support custom exception types.
    /// </summary>
    /// <remarks>
    /// Service Fabric always appends its built-in convertors, so only convertors for custom exception types need to be returned here.
    /// </remarks>
    /// <returns>The exception convertors to register with the client factory, or <see langword="null"/> to register none.</returns>
    protected virtual IEnumerable<ClientExceptionConvertor>? GetClientExceptionConvertors() => null;

    private static FabricTransportRemotingSettings? LoadRemotingSettings() =>
        ServiceFabricRemotingUtils.TryLoadTransportSettings(() =>
            FabricTransportRemotingSettings.TryLoadFrom(ServiceFabricRemotingUtils.DefaultTransportSettingsSectionName, out var settings, filepath: null, configPackageName: null)
                ? settings
                : null);

    private static FabricTransportRemotingListenerSettings? LoadListenerSettings() =>
        ServiceFabricRemotingUtils.TryLoadTransportSettings(() =>
            FabricTransportRemotingListenerSettings.TryLoadFrom(ServiceFabricRemotingUtils.DefaultTransportSettingsSectionName, out var settings, configPackageName: null)
                ? settings
                : null);

    private long GetAndValidateMaxMessageSize(long maxMessageSizeDefault)
        => (this.MaxMessageSize > 0) ? this.MaxMessageSize : maxMessageSizeDefault;

    private TimeSpan GetAndValidateOperationTimeout(TimeSpan operationTimeoutDefault)
        => (this.OperationTimeoutInSeconds > 0) ? TimeSpan.FromSeconds(this.OperationTimeoutInSeconds) : operationTimeoutDefault;

    private TimeSpan GetAndValidateKeepAliveTimeout(TimeSpan keepAliveTimeoutDefault)
        => (this.KeepAliveTimeoutInSeconds > 0) ? TimeSpan.FromSeconds(this.KeepAliveTimeoutInSeconds) : keepAliveTimeoutDefault;

    private TimeSpan GetConnectTimeout(TimeSpan connectTimeoutDefault)
        => (this.ConnectTimeoutInMilliseconds > 0) ? TimeSpan.FromMilliseconds(this.ConnectTimeoutInMilliseconds) : connectTimeoutDefault;

    private int GetRemotingExceptionDepth(int remotingExceptionDepthDefault)
        => (this.RemotingExceptionDepth > 0) ? this.RemotingExceptionDepth : remotingExceptionDepthDefault;
}

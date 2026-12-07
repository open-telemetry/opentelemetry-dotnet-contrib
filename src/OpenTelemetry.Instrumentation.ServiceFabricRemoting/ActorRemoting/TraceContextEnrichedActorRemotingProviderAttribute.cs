// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using Microsoft.ServiceFabric.Actors.Generator;
using Microsoft.ServiceFabric.Actors.Remoting.FabricTransport;
using Microsoft.ServiceFabric.Actors.Remoting.V2;
using Microsoft.ServiceFabric.Actors.Remoting.V2.FabricTransport.Client;
using Microsoft.ServiceFabric.Actors.Remoting.V2.FabricTransport.Runtime;
using Microsoft.ServiceFabric.Actors.Remoting.V2.Runtime;
using Microsoft.ServiceFabric.Actors.Runtime;
using Microsoft.ServiceFabric.Services.Remoting;
using Microsoft.ServiceFabric.Services.Remoting.FabricTransport;
using Microsoft.ServiceFabric.Services.Remoting.FabricTransport.Runtime;
using Microsoft.ServiceFabric.Services.Remoting.Runtime;
using Microsoft.ServiceFabric.Services.Remoting.V2.Client;
using ClientExceptionConvertor = Microsoft.ServiceFabric.Services.Remoting.V2.Client.IExceptionConvertor;
using RuntimeExceptionConvertor = Microsoft.ServiceFabric.Services.Remoting.V2.Runtime.IExceptionConvertor;

namespace OpenTelemetry.Instrumentation.ServiceFabricRemoting;

/// <summary>
/// Sets fabric TCP transport as the default remoting provider for the actors.
/// </summary>
/// <remarks>
/// This type is not sealed so that applications can derive from it to register custom exception convertors by
/// overriding <see cref="GetServiceExceptionConvertors"/> and <see cref="GetClientExceptionConvertors"/>, and to
/// customize the transport settings by overriding <see cref="ConfigureListenerSettings"/> and <see cref="ConfigureClientSettings"/>.
/// </remarks>
[AttributeUsage(AttributeTargets.Assembly)]
[SuppressMessage("Performance", "CA1813:Avoid unsealed attributes", Justification = "The attribute is designed to be derived from, so that applications can register custom exception convertors and customize the transport settings.")]
public class TraceContextEnrichedActorRemotingProviderAttribute : FabricTransportActorRemotingProviderAttribute
{
    private const string DefaultV2listenerName = "V2Listener";
    private const string DefaultWrappedMessageListenerName = "V2_1Listener";

    /// <summary>
    /// Initializes a new instance of the <see cref="TraceContextEnrichedActorRemotingProviderAttribute"/> class.
    /// </summary>
    public TraceContextEnrichedActorRemotingProviderAttribute()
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

    internal static Func<string, FabricTransportRemotingListenerSettings?> ListenerSettingsLoader { get; set; } = LoadListenerSettings;

    /// <summary>
    ///     Creates a service remoting listener for remoting the actor interfaces.
    /// </summary>.
    /// <returns>
    ///     A <see cref="FabricTransportActorServiceRemotingListener"/> as <see cref="IServiceRemotingListener"/> for the specified actor service.
    /// </returns>
    public override Dictionary<string, Func<ActorService, IServiceRemotingListener>> CreateServiceRemotingListeners()
    {
        var dictionary = new Dictionary<string, Func<ActorService, IServiceRemotingListener>>();

        if ((this.RemotingListenerVersion & RemotingListenerVersion.V2) != 0)
        {
            dictionary[DefaultV2listenerName] = (actorService) =>
            {
                var actorServiceRemotingDispatcher = new ActorServiceRemotingDispatcher(actorService, serviceRemotingRequestMessageBodyFactory: null);
                var dispatcherAdapter = new ServiceRemotingMessageDispatcherAdapter(actorServiceRemotingDispatcher);
                var listenerSettings = this.GetListenerSettings(actorService.ActorTypeInformation.ImplementationType);

                return new FabricTransportActorServiceRemotingListener(
                    actorService,
                    dispatcherAdapter,
                    listenerSettings,
                    serializationProvider: null,
                    exceptionConvertors: this.GetServiceExceptionConvertors());
            };
        }

        if ((this.RemotingListenerVersion & RemotingListenerVersion.V2_1) != 0)
        {
            dictionary[DefaultWrappedMessageListenerName] = actorService =>
            {
                var listenerSettings = this.GetListenerSettings(actorService.ActorTypeInformation.ImplementationType, useWrappedMessage: true);
                var serializationProvider = listenerSettings.UseWrappedMessage ? new ActorRemotingWrappingDataContractSerializationProvider() : null;
                var dispatcher = new ActorServiceRemotingDispatcher(actorService, serializationProvider?.CreateMessageBodyFactory());

                return new FabricTransportActorServiceRemotingListener(
                    actorService,
                    new ServiceRemotingMessageDispatcherAdapter(dispatcher),
                    listenerSettings,
                    serializationProvider,
                    this.GetServiceExceptionConvertors());
            };
        }

        return dictionary;
    }

    /// <summary>
    ///  Creates a service remoting client factory that can be used by the Microsoft.ServiceFabric.Services.Remoting.V2.Client.ServiceProxyFactory
    ///  to create a proxy for the remoted interface of the service.
    /// </summary>
    /// <param name="callbackMessageHandler">Client implementation where the callbacks should be dispatched.</param>
    /// <returns> An <see cref="IServiceRemotingClientFactory"/>.</returns>
    public override IServiceRemotingClientFactory CreateServiceRemotingClientFactory(IServiceRemotingCallbackMessageHandler? callbackMessageHandler)
    {
        var settings = this.GetRemotingSettings();
        var fabricTransportActorRemotingClientFactory = new FabricTransportActorRemotingClientFactory(
            settings,
            callbackMessageHandler,
            servicePartitionResolver: null,
            exceptionHandlers: null,
            traceId: null,
            serializationProvider: null,
            exceptionConvertors: this.GetClientExceptionConvertors());

        return new TraceContextEnrichedServiceRemotingClientFactoryAdapter(fabricTransportActorRemotingClientFactory);
    }

    internal FabricTransportRemotingListenerSettings GetListenerSettings(Type actorImplementationType, bool useWrappedMessage = false)
    {
        // Mirror Service Fabric's own FabricTransportActorRemotingProviderAttribute: use the actor-specific section if it
        // exists, then the shared TransportSettings section, and only then the defaults, so that the transport security
        // credentials configured for the application are never silently dropped.
        var sectionName = ActorNameFormat.GetFabricServiceTransportSettingsSectionName(actorImplementationType);

        var settings =
            ListenerSettingsLoader(sectionName) ??
            ListenerSettingsLoader(ServiceFabricRemotingUtils.DefaultTransportSettingsSectionName) ??
            new FabricTransportRemotingListenerSettings();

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
        // Like Service Fabric's own provider, the client uses the shared TransportSettings section when it exists.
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
    /// Configures the settings of the actor remoting listener. Override this method to change settings that are not
    /// exposed by the attribute, such as <see cref="FabricTransportRemotingListenerSettings.ExceptionSerializationTechnique"/>.
    /// </summary>
    /// <remarks>
    /// This method is called after the settings have been loaded from the actor-specific or <c>TransportSettings</c>
    /// configuration section and the values set on the attribute have been applied, so any value set here takes precedence.
    /// </remarks>
    /// <param name="settings">The settings that will be used to create the listener.</param>
    protected virtual void ConfigureListenerSettings(FabricTransportRemotingListenerSettings settings)
    {
    }

    /// <summary>
    /// Configures the settings of the actor remoting client factory. Override this method to change settings that are
    /// not exposed by the attribute, such as <see cref="FabricTransportRemotingSettings.ExceptionDeserializationTechnique"/>.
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
    /// Gets the exception convertors that the remoting listener uses to convert the exceptions thrown by the actor
    /// implementation into a serializable form. Override this method to support custom exception types.
    /// </summary>
    /// <remarks>
    /// Service Fabric always appends its built-in convertors, so only convertors for custom exception types need to be returned here.
    /// </remarks>
    /// <returns>The exception convertors to register with the listener, or <see langword="null"/> to register none.</returns>
    protected virtual IEnumerable<RuntimeExceptionConvertor>? GetServiceExceptionConvertors() => null;

    /// <summary>
    /// Gets the exception convertors that the remoting client uses to reconstruct the exceptions thrown by the actor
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

    private static FabricTransportRemotingListenerSettings? LoadListenerSettings(string sectionName) =>
        ServiceFabricRemotingUtils.TryLoadTransportSettings(() =>
            FabricTransportRemotingListenerSettings.TryLoadFrom(sectionName, out var settings, configPackageName: null)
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

// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

#if NET
using System.Fabric;
#endif
using System.Runtime.InteropServices;
using Microsoft.ServiceFabric.Services.Remoting;
using Microsoft.ServiceFabric.Services.Remoting.FabricTransport;
using Microsoft.ServiceFabric.Services.Remoting.FabricTransport.Runtime;
using ServiceFabric.Mocks;

namespace OpenTelemetry.Instrumentation.ServiceFabricRemoting.Tests;

[Collection(ServiceFabricRemotingCollectionDefinition.Name)]
public class RemotingProviderAttributeTests
{
    private const string NativeRuntimeRequiredMessage = "Creating a Service Fabric remoting listener requires the native Service Fabric runtime, which is only available on Windows and is not installed.";

    private static readonly Lazy<bool> IsNativeRuntimeInstalled = new(GetIsNativeRuntimeInstalled);

    [Fact]
    public void ServiceRemotingProvider_CreatesAV2Listener()
    {
        var provider = new TraceContextEnrichedServiceRemotingProviderAttribute();

        var listeners = provider.CreateServiceRemotingListeners();

        Assert.Equal("V2Listener", Assert.Single(listeners).Key);
    }

    [Fact]
    public void ServiceRemotingProvider_CreatesAV2_1Listener()
    {
        var provider = new TraceContextEnrichedServiceRemotingProviderAttribute { RemotingListenerVersion = RemotingListenerVersion.V2_1 };

        var listeners = provider.CreateServiceRemotingListeners();

        Assert.Equal("V2_1Listener", Assert.Single(listeners).Key);
    }

    [Fact]
    public void ServiceRemotingProvider_CreatesBothListenersWhenConfigured()
    {
        var provider = new TraceContextEnrichedServiceRemotingProviderAttribute { RemotingListenerVersion = RemotingListenerVersion.V2 | RemotingListenerVersion.V2_1 };

        var listeners = provider.CreateServiceRemotingListeners();

        Assert.Equal(2, listeners.Count);
        Assert.Contains("V2Listener", listeners.Keys);
        Assert.Contains("V2_1Listener", listeners.Keys);
    }

    [Fact]
    public void ServiceRemotingProvider_ConfiguresEachListenerForItsWireFormat()
    {
        Assert.SkipUnless(IsNativeRuntimeInstalled.Value, NativeRuntimeRequiredMessage);
        var provider = new ServiceSettingsCaptureAttribute { RemotingListenerVersion = RemotingListenerVersion.V2 | RemotingListenerVersion.V2_1 };
        var context = MockStatefulServiceContextFactory.Default;
        var service = new MyTestStatefulService(context, new MockReliableStateManager());
        var listeners = provider.CreateServiceRemotingListeners();

        listeners["V2Listener"](context, service);
        listeners["V2_1Listener"](context, service);

        Assert.Equal(2, provider.Settings.Count);
        Assert.NotSame(provider.Settings[0], provider.Settings[1]);
        Assert.False(provider.Settings[0].UseWrappedMessage);
        Assert.True(provider.Settings[1].UseWrappedMessage);
        Assert.False(provider.WrappedMessageValuesSeenByHook[0]);
        Assert.True(provider.WrappedMessageValuesSeenByHook[1]);
    }

    [Fact]
    public void ServiceRemotingProvider_ListenerFactoryCreatesAListener()
    {
        Assert.SkipUnless(IsNativeRuntimeInstalled.Value, NativeRuntimeRequiredMessage);

        var provider = new TraceContextEnrichedServiceRemotingProviderAttribute();
        var serviceContext = MockStatefulServiceContextFactory.Default;
        var reliableStateManager = new MockReliableStateManager();
        var service = new MyTestStatefulService(serviceContext, reliableStateManager);
        var listenerFactory = Assert.Single(provider.CreateServiceRemotingListeners()).Value;

        var listener = listenerFactory(serviceContext, service);

        Assert.NotNull(listener);
    }

    [Fact]
    public void ServiceRemotingProvider_CreatesAnInstrumentedClientFactory()
    {
        var provider = new TraceContextEnrichedServiceRemotingProviderAttribute();

        var clientFactory = provider.CreateServiceRemotingClientFactoryV2(callbackMessageHandler: null);

        Assert.IsType<TraceContextEnrichedServiceRemotingClientFactoryAdapter>(clientFactory);
    }

    [Fact]
    public void ServiceRemotingProvider_V2_1ClientUsesWrappedMessages()
    {
        var provider = new ServiceSettingsCaptureAttribute { RemotingClientVersion = RemotingClientVersion.V2_1 };
        var factory = provider.CreateServiceRemotingClientFactoryV2(callbackMessageHandler: null);
        var value = new object();

        var body = factory.GetRemotingMessageBodyFactory().CreateRequest("ITest", "Test", 1, value);

        Assert.Same(value, Assert.IsType<WrappedMessage>(body, exactMatch: false).Value);
        Assert.True(provider.WrappedMessageSeenByClientHook);
    }

    [Fact]
    public void ServiceRemotingProvider_DefaultClientUsesUnwrappedMessages()
    {
        var provider = new TraceContextEnrichedServiceRemotingProviderAttribute();
        var factory = provider.CreateServiceRemotingClientFactoryV2(callbackMessageHandler: null);
        var body = factory.GetRemotingMessageBodyFactory().CreateRequest("ITest", "Test", 1, null);
        var value = new object();

        body.SetParameter(0, "value", value);

        Assert.Same(value, body.GetParameter(0, "value", typeof(object)));
    }

    [Fact]
    public void ActorRemotingProvider_CreatesAV2Listener()
    {
        var provider = new TraceContextEnrichedActorRemotingProviderAttribute();

        var listeners = provider.CreateServiceRemotingListeners();

        Assert.Equal("V2Listener", Assert.Single(listeners).Key);
    }

    [Fact]
    public void ActorRemotingProvider_CreatesAV2_1Listener()
    {
        var provider = new TraceContextEnrichedActorRemotingProviderAttribute { RemotingListenerVersion = RemotingListenerVersion.V2_1 };

        var listeners = provider.CreateServiceRemotingListeners();

        Assert.Equal("V2_1Listener", Assert.Single(listeners).Key);
    }

    [Fact]
    public void ActorRemotingProvider_CreatesBothListenersWhenConfigured()
    {
        var provider = new TraceContextEnrichedActorRemotingProviderAttribute { RemotingListenerVersion = RemotingListenerVersion.V2 | RemotingListenerVersion.V2_1 };

        var listeners = provider.CreateServiceRemotingListeners();

        Assert.Equal(2, listeners.Count);
        Assert.Contains("V2Listener", listeners.Keys);
        Assert.Contains("V2_1Listener", listeners.Keys);
    }

    [Fact]
    public void ActorRemotingProvider_ConfiguresEachListenerForItsWireFormat()
    {
        Assert.SkipUnless(IsNativeRuntimeInstalled.Value, NativeRuntimeRequiredMessage);
        var provider = new ActorSettingsCaptureAttribute { RemotingListenerVersion = RemotingListenerVersion.V2 | RemotingListenerVersion.V2_1 };
        var actorService = MockActorServiceFactory.CreateActorServiceForActor<MyTestActor>();
        var listeners = provider.CreateServiceRemotingListeners();

        listeners["V2Listener"](actorService);
        listeners["V2_1Listener"](actorService);

        Assert.Equal(2, provider.Settings.Count);
        Assert.NotSame(provider.Settings[0], provider.Settings[1]);
        Assert.False(provider.Settings[0].UseWrappedMessage);
        Assert.True(provider.Settings[1].UseWrappedMessage);
        Assert.False(provider.WrappedMessageValuesSeenByHook[0]);
        Assert.True(provider.WrappedMessageValuesSeenByHook[1]);
    }

    [Fact]
    public void ActorRemotingProvider_ListenerFactoryCreatesAListener()
    {
        Assert.SkipUnless(IsNativeRuntimeInstalled.Value, NativeRuntimeRequiredMessage);

        var provider = new TraceContextEnrichedActorRemotingProviderAttribute();
        var actorService = MockActorServiceFactory.CreateActorServiceForActor<MyTestActor>();
        var listenerFactory = Assert.Single(provider.CreateServiceRemotingListeners()).Value;

        var listener = listenerFactory(actorService);

        Assert.NotNull(listener);
    }

    [Fact]
    public void ActorRemotingProvider_CreatesAnInstrumentedClientFactory()
    {
        var provider = new TraceContextEnrichedActorRemotingProviderAttribute();

        var clientFactory = provider.CreateServiceRemotingClientFactory(callbackMessageHandler: null);

        Assert.IsType<TraceContextEnrichedServiceRemotingClientFactoryAdapter>(clientFactory);
    }

    [Fact]
    public void ActorRemotingProvider_V2_1ClientUsesWrappedMessages()
    {
        var provider = new ActorSettingsCaptureAttribute { RemotingClientVersion = RemotingClientVersion.V2_1 };
        var factory = provider.CreateServiceRemotingClientFactory(callbackMessageHandler: null);
        var value = new object();

        var body = factory.GetRemotingMessageBodyFactory().CreateRequest("ITest", "Test", 1, value);

        Assert.Same(value, Assert.IsType<WrappedMessage>(body, exactMatch: false).Value);
        Assert.True(provider.WrappedMessageSeenByClientHook);
    }

    [Fact]
    public void ActorRemotingProvider_DefaultClientUsesUnwrappedMessages()
    {
        var provider = new TraceContextEnrichedActorRemotingProviderAttribute();
        var factory = provider.CreateServiceRemotingClientFactory(callbackMessageHandler: null);
        var body = factory.GetRemotingMessageBodyFactory().CreateRequest("ITest", "Test", 1, null);
        var value = new object();

        body.SetParameter(0, "value", value);

        Assert.Same(value, body.GetParameter(0, "value", typeof(object)));
    }

    private static bool GetIsNativeRuntimeInstalled()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return false;
        }

        // The Service Fabric runtime installs FabricCommon.dll and adds its directory to the PATH,
        // so try to load it the same way the System.Fabric P/Invokes will.
        const string LibraryName = "FabricCommon.dll";

#if NET
        if (NativeLibrary.TryLoad(LibraryName, typeof(FabricClient).Assembly, searchPath: null, out var handle))
        {
            NativeLibrary.Free(handle);
            return true;
        }

        return false;
#else
        var handle = Kernel32.LoadLibrary(LibraryName);

        if (handle != IntPtr.Zero)
        {
            Kernel32.FreeLibrary(handle);
            return true;
        }

        return false;
#endif
    }

#if !NET
    private static class Kernel32
    {
#pragma warning disable CA5392 // Use DefaultDllImportSearchPaths attribute for P/Invokes
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "LoadLibraryW", SetLastError = true)]
        internal static extern IntPtr LoadLibrary(string lpLibFileName);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool FreeLibrary(IntPtr hLibModule);
#pragma warning restore CA5392 // Use DefaultDllImportSearchPaths attribute for P/Invokes
    }
#endif

    private sealed class ServiceSettingsCaptureAttribute : TraceContextEnrichedServiceRemotingProviderAttribute
    {
        public List<FabricTransportRemotingListenerSettings> Settings { get; } = [];

        public List<bool> WrappedMessageValuesSeenByHook { get; } = [];

        public bool WrappedMessageSeenByClientHook { get; private set; }

        protected override void ConfigureListenerSettings(FabricTransportRemotingListenerSettings settings)
        {
            this.Settings.Add(settings);
            this.WrappedMessageValuesSeenByHook.Add(settings.UseWrappedMessage);
        }

        protected override void ConfigureClientSettings(FabricTransportRemotingSettings settings) => this.WrappedMessageSeenByClientHook = settings.UseWrappedMessage;
    }

    private sealed class ActorSettingsCaptureAttribute : TraceContextEnrichedActorRemotingProviderAttribute
    {
        public List<FabricTransportRemotingListenerSettings> Settings { get; } = [];

        public List<bool> WrappedMessageValuesSeenByHook { get; } = [];

        public bool WrappedMessageSeenByClientHook { get; private set; }

        protected override void ConfigureListenerSettings(FabricTransportRemotingListenerSettings settings)
        {
            this.Settings.Add(settings);
            this.WrappedMessageValuesSeenByHook.Add(settings.UseWrappedMessage);
        }

        protected override void ConfigureClientSettings(FabricTransportRemotingSettings settings) => this.WrappedMessageSeenByClientHook = settings.UseWrappedMessage;
    }
}

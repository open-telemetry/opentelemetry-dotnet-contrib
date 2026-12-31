// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.ServiceModel;
using System.ServiceModel.Channels;
using System.ServiceModel.Description;
using System.ServiceModel.Dispatcher;
#if NETFRAMEWORK
using OpenTelemetry.Instrumentation.Wcf.Implementation;
using OpenTelemetry.Tests;
#endif

namespace OpenTelemetry.Instrumentation.Wcf.Tests;

public class TelemetryEndpointBehaviorTests
{
    [Fact]
    public void ApplyClientBehaviorToClientRuntime_WithNullActionOperation_DoesNotThrow()
    {
        // Arrange
        var contract = ContractDescription.GetContract(typeof(IServiceContract));
        var endpoint = new ServiceEndpoint(contract, new BasicHttpBinding(), new EndpointAddress("http://localhost/dummy"));

        endpoint.EndpointBehaviors.Add(new InjectNullActionOperationBehavior());
        endpoint.EndpointBehaviors.Add(new TelemetryEndpointBehavior());

        var factory = new ChannelFactory<IServiceContract>(endpoint);

        try
        {
            var exception = Record.Exception(factory.Open);
            Assert.Null(exception);
        }
        finally
        {
            factory.Abort();
        }
    }

#if NETFRAMEWORK
    [Fact]
    public void AddTracingErrorHandler_WithNullChannelDispatcher_ThrowsArgumentNullException()
    {
        var exception = Assert.Throws<ArgumentNullException>(() => TelemetryEndpointBehavior.AddTracingErrorHandler(null!));

        Assert.Equal("channelDispatcher", exception.ParamName);
    }

    [Fact]
    public void ApplyDispatchBehavior_OverlappingBehaviorsAddSingleTracingErrorHandler()
    {
        var address = new Uri($"net.tcp://localhost:{TcpPortProvider.GetOpenPort()}/");
        using var host = new ServiceHost(new Service(), address);
        var endpoint = host.AddServiceEndpoint(typeof(IServiceContract), new NetTcpBinding(), "/Service");
        host.Description.Behaviors.Add(new TelemetryServiceBehavior());
        endpoint.Behaviors.Add(new TelemetryEndpointBehavior());
        endpoint.Contract.Behaviors.Add(new TelemetryContractBehaviorAttribute());

        try
        {
            host.Open();

            var channelDispatcher = Assert.IsType<ChannelDispatcher>(Assert.Single(host.ChannelDispatchers));
            var endpointDispatcher = Assert.Single(channelDispatcher.Endpoints);
            var userErrorHandler = new UserErrorHandler();
            channelDispatcher.ErrorHandlers.Add(userErrorHandler);
            new TelemetryEndpointBehavior().ApplyDispatchBehavior(endpoint, endpointDispatcher);
            new TelemetryContractBehaviorAttribute().ApplyDispatchBehavior(endpoint.Contract, endpoint, endpointDispatcher.DispatchRuntime);
            Assert.Same(userErrorHandler, channelDispatcher.ErrorHandlers[1]);
            Assert.Single(channelDispatcher.ErrorHandlers.OfType<TracingErrorHandler>());
            Assert.Equal(2, channelDispatcher.ErrorHandlers.Count);
        }
        finally
        {
            host.Abort();
        }
    }

    [Fact]
    public void ApplyDispatchBehaviorToEndpoint_WithNullActionOperation_DoesNotThrow()
    {
        // Arrange
        var endpointDispatcher = new EndpointDispatcher(
            new EndpointAddress("http://localhost/something"),
            contractName: "Service",
            contractNamespace: "http://opentelemetry.io/");

        var runtime = endpointDispatcher.DispatchRuntime;
        var operation = new DispatchOperation(runtime, name: "NullActionOperation", action: null);
        runtime.Operations.Add(operation);

        // Act
        var exception = Record.Exception(() => TelemetryEndpointBehavior.ApplyDispatchBehaviorToEndpoint(endpointDispatcher));
        TelemetryEndpointBehavior.ApplyDispatchBehaviorToEndpoint(endpointDispatcher);

        // Assert
        Assert.Null(exception);
        var inspector = Assert.Single(runtime.MessageInspectors);
        Assert.Same(inspector, Assert.Single(operation.CallContextInitializers));
        Assert.Same(inspector, Assert.Single(runtime.UnhandledDispatchOperation.CallContextInitializers));
    }

    private sealed class UserErrorHandler : IErrorHandler
    {
        public bool HandleError(Exception error) => false;

        public void ProvideFault(Exception error, MessageVersion version, ref Message fault)
        {
        }
    }
#endif

    private sealed class InjectNullActionOperationBehavior : IEndpointBehavior
    {
        public void AddBindingParameters(ServiceEndpoint endpoint, BindingParameterCollection bindingParameters)
        {
            // No-op
        }

        public void ApplyClientBehavior(ServiceEndpoint endpoint, ClientRuntime clientRuntime)
        {
            var nullActionOp = new ClientOperation(clientRuntime, "NullActionOperation", null);
            clientRuntime.ClientOperations.Add(nullActionOp);
        }

        public void ApplyDispatchBehavior(ServiceEndpoint endpoint, EndpointDispatcher endpointDispatcher)
        {
            // No-op
        }

        public void Validate(ServiceEndpoint endpoint)
        {
            // No-op
        }
    }
}

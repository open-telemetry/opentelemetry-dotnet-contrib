// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.ServiceModel;
using System.ServiceModel.Channels;
using System.ServiceModel.Description;
using System.ServiceModel.Dispatcher;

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

// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using OpenTelemetry.Instrumentation.Wcf.Implementation;

namespace OpenTelemetry.Instrumentation.Wcf.Tests;

public class WcfRpcTagHelperTests
{
    [Theory]
    [InlineData(false, false, false, 0)]
    [InlineData(true, false, false, 3)]
    [InlineData(false, true, false, 2)]
    [InlineData(true, true, false, 4)]
    [InlineData(false, false, true, 2)]
    [InlineData(true, false, true, 7)]
    [InlineData(false, true, true, 8)]
    [InlineData(true, true, true, 12)]
    public void GetClientTagCountReturnsExpectedCount(
        bool emitOldRpcAttributes,
        bool emitNewRpcAttributes,
        bool hasRemoteAddress,
        int expectedCount)
    {
        var options = new WcfInstrumentationOptions
        {
            EmitOldRpcAttributes = emitOldRpcAttributes,
            EmitNewRpcAttributes = emitNewRpcAttributes,
        };

        Assert.Equal(expectedCount, WcfRpcTagHelper.GetClientTagCount(options, hasRemoteAddress));
    }

    [Theory]
    [InlineData(false, false, false, 0)]
    [InlineData(true, false, false, 3)]
    [InlineData(false, true, false, 4)]
    [InlineData(true, true, false, 6)]
    [InlineData(false, false, true, 2)]
    [InlineData(true, false, true, 7)]
    [InlineData(false, true, true, 8)]
    [InlineData(true, true, true, 12)]
    public void GetServerTagCountReturnsExpectedCount(
        bool emitOldRpcAttributes,
        bool emitNewRpcAttributes,
        bool hasLocalAddress,
        int expectedCount)
    {
        var options = new WcfInstrumentationOptions
        {
            EmitOldRpcAttributes = emitOldRpcAttributes,
            EmitNewRpcAttributes = emitNewRpcAttributes,
        };

        Assert.Equal(expectedCount, WcfRpcTagHelper.GetServerTagCount(options, hasLocalAddress));
    }

    [Fact]
    public void ActionMetadataCachesQualifiedRpcMethod()
    {
        var metadata = new ActionMetadata("Example.Contract", "ExampleOperation");

        Assert.Equal("Example.Contract/ExampleOperation", metadata.RpcMethod);
    }
}

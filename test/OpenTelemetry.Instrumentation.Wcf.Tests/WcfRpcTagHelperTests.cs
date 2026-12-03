// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using OpenTelemetry.Instrumentation.Wcf.Implementation;

namespace OpenTelemetry.Instrumentation.Wcf.Tests;

public class WcfRpcTagHelperTests
{
    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(true, false, 3)]
    [InlineData(false, true, 2)]
    [InlineData(true, true, 4)]
    public void AddRpcTagsAddsExpectedTags(bool emitOld, bool emitNew, int expectedCount)
    {
        var options = new WcfInstrumentationOptions
        {
            EmitOldRpcAttributes = emitOld,
            EmitNewRpcAttributes = emitNew,
        };
        var tags = new List<KeyValuePair<string, object?>>();

        WcfRpcTagHelper.AddRpcTags(tags, options, new ActionMetadata("Example.Contract", "ExampleOperation"));

        Assert.Equal(expectedCount, tags.Count);
    }

    [Fact]
    public void ActionMetadataCachesQualifiedRpcMethod()
    {
        var metadata = new ActionMetadata("Example.Contract", "ExampleOperation");

        Assert.Equal("Example.Contract/ExampleOperation", metadata.RpcMethod);
    }
}

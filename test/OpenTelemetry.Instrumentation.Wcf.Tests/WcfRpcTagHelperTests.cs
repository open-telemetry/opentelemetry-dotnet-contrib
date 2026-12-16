// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using OpenTelemetry.Instrumentation.Wcf.Implementation;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.Wcf.Tests;

public class WcfRpcTagHelperTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void AddRpcTagsAddsExpectedTags(bool emitOld, bool emitNew)
    {
        var options = new WcfInstrumentationOptions
        {
            EmitOldRpcAttributes = emitOld,
            EmitNewRpcAttributes = emitNew,
        };
        var metadata = new ActionMetadata("Example.Contract", "ExampleOperation");
        var tags = new List<KeyValuePair<string, object?>>();

        WcfRpcTagHelper.AddRpcTags(tags, options, metadata);

        var expected = new List<KeyValuePair<string, object?>>();
        if (emitOld)
        {
            expected.Add(new(SemanticConventions.AttributeRpcSystem, WcfInstrumentationConstants.WcfSystemValue));
            expected.Add(new(SemanticConventions.AttributeRpcService, "Example.Contract"));

            if (!emitNew)
            {
                expected.Add(new(SemanticConventions.AttributeRpcMethod, "ExampleOperation"));
            }
        }

        if (emitNew)
        {
            expected.Add(new(SemanticConventions.AttributeRpcMethod, "Example.Contract/ExampleOperation"));
            expected.Add(new(SemanticConventions.AttributeRpcSystemName, WcfInstrumentationConstants.WcfSystemValue));
        }

        Assert.Equal(expected, tags);
    }

    [Fact]
    public void ActionMetadataCachesQualifiedRpcMethod()
    {
        var metadata = new ActionMetadata("Example.Contract", "ExampleOperation");

        Assert.Equal("Example.Contract/ExampleOperation", metadata.RpcMethod);
    }
}

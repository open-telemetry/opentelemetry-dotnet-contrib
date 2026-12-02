// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.Wcf.Tests;

internal static class WcfSamplerTestHelpers
{
    public static void AssertOutgoingRequestSamplingTags(
        bool emitOldAttributes,
        bool emitNewAttributes,
        IEnumerable<KeyValuePair<string, object?>> tags,
        Uri serviceBaseUri,
        bool emptyOrNullAction)
    {
        var tagArray = tags.ToArray();
        var expectedRpcMethod = emptyOrNullAction ? "ExecuteWithEmptyActionName" : "Execute";
        if (emitNewAttributes)
        {
            expectedRpcMethod = "http://opentelemetry.io/Service/" + expectedRpcMethod;
        }

        Assert.Equal(expectedRpcMethod, tagArray.FirstOrDefault(t => t.Key == SemanticConventions.AttributeRpcMethod).Value);
        Assert.Contains(tagArray, t => t.Key == SemanticConventions.AttributeRpcMethod);
        AssertTag(tagArray, WcfInstrumentationConstants.AttributeWcfChannelScheme, serviceBaseUri.Scheme);
        AssertTag(tagArray, WcfInstrumentationConstants.AttributeWcfChannelPath, "/Service");

        if (emitOldAttributes)
        {
            AssertOldAttributes(tagArray, serviceBaseUri);
        }
        else
        {
            AssertNoOldAttributes(tagArray);
        }

        if (emitNewAttributes)
        {
            AssertNewAttributes(tagArray, serviceBaseUri);
        }
        else
        {
            AssertNoNewAttributes(tagArray);
        }
    }

    private static void AssertOldAttributes(IEnumerable<KeyValuePair<string, object?>> tags, Uri serviceBaseUri)
    {
        AssertTag(tags, SemanticConventions.AttributeRpcSystem, WcfInstrumentationConstants.WcfSystemValue);
        AssertTag(tags, SemanticConventions.AttributeRpcService, "http://opentelemetry.io/Service");
        AssertTag(tags, SemanticConventions.AttributeNetPeerName, serviceBaseUri.Host);
        AssertTag(tags, SemanticConventions.AttributeNetPeerPort, serviceBaseUri.Port);
    }

    private static void AssertNoOldAttributes(IEnumerable<KeyValuePair<string, object?>> tags)
    {
        AssertNoTag(tags, SemanticConventions.AttributeRpcSystem);
        AssertNoTag(tags, SemanticConventions.AttributeRpcService);
        AssertNoTag(tags, SemanticConventions.AttributeNetPeerName);
        AssertNoTag(tags, SemanticConventions.AttributeNetPeerPort);
    }

    private static void AssertNewAttributes(IEnumerable<KeyValuePair<string, object?>> tags, Uri serviceBaseUri)
    {
        AssertTag(tags, SemanticConventions.AttributeRpcSystemName, WcfInstrumentationConstants.WcfSystemValue);
        AssertTag(tags, SemanticConventions.AttributeServerAddress, serviceBaseUri.Host);
        AssertTag(tags, SemanticConventions.AttributeServerPort, serviceBaseUri.Port);
    }

    private static void AssertNoNewAttributes(IEnumerable<KeyValuePair<string, object?>> tags)
    {
        AssertNoTag(tags, SemanticConventions.AttributeRpcSystemName);
        AssertNoTag(tags, SemanticConventions.AttributeServerAddress);
        AssertNoTag(tags, SemanticConventions.AttributeServerPort);
    }

    private static void AssertTag(IEnumerable<KeyValuePair<string, object?>> tags, string key, object? value)
    {
        Assert.Contains(tags, tag => tag.Key == key && Equals(tag.Value, value));
    }

    private static void AssertNoTag(IEnumerable<KeyValuePair<string, object?>> tags, string key)
    {
        Assert.DoesNotContain(tags, tag => tag.Key == key);
    }
}

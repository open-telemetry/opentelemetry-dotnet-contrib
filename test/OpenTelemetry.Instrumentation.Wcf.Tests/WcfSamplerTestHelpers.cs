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

        AssertCommonTags(tagArray, emitOldAttributes, emitNewAttributes, serviceBaseUri, emptyOrNullAction);

        if (emitOldAttributes)
        {
            AssertTag(tagArray, SemanticConventions.AttributeNetPeerName, serviceBaseUri.Host);
            AssertTag(tagArray, SemanticConventions.AttributeNetPeerPort, serviceBaseUri.Port);
        }
        else
        {
            AssertNoTag(tagArray, SemanticConventions.AttributeNetPeerName);
            AssertNoTag(tagArray, SemanticConventions.AttributeNetPeerPort);
        }
    }

    public static void AssertIncomingRequestSamplingTags(
        bool emitOldAttributes,
        bool emitNewAttributes,
        IEnumerable<KeyValuePair<string, object?>> tags,
        Uri serviceBaseUri,
        bool emptyOrNullAction)
    {
        var tagArray = tags.ToArray();

        AssertCommonTags(tagArray, emitOldAttributes, emitNewAttributes, serviceBaseUri, emptyOrNullAction);

        if (emitOldAttributes)
        {
            AssertTag(tagArray, SemanticConventions.AttributeNetHostName, serviceBaseUri.Host);
            AssertTag(tagArray, SemanticConventions.AttributeNetHostPort, serviceBaseUri.Port);
        }
        else
        {
            AssertNoTag(tagArray, SemanticConventions.AttributeNetHostName);
            AssertNoTag(tagArray, SemanticConventions.AttributeNetHostPort);
        }

        if (emitNewAttributes)
        {
            // network.peer.* describes the remote client (loopback, ephemeral port), so only presence is asserted.
            Assert.Contains(tagArray, t => t.Key == SemanticConventions.AttributeNetworkPeerAddress);
            Assert.Contains(tagArray, t => t.Key == SemanticConventions.AttributeNetworkPeerPort);
        }
        else
        {
            AssertNoTag(tagArray, SemanticConventions.AttributeNetworkPeerAddress);
            AssertNoTag(tagArray, SemanticConventions.AttributeNetworkPeerPort);
        }
    }

    private static void AssertCommonTags(
        KeyValuePair<string, object?>[] tags,
        bool emitOldAttributes,
        bool emitNewAttributes,
        Uri serviceBaseUri,
        bool emptyOrNullAction)
    {
        var expectedRpcMethod = emptyOrNullAction ? "ExecuteWithEmptyActionName" : "Execute";
        if (emitNewAttributes)
        {
            expectedRpcMethod = "http://opentelemetry.io/Service/" + expectedRpcMethod;
        }

        var rpcMethod = Assert.Single(tags, t => t.Key == SemanticConventions.AttributeRpcMethod);
        Assert.Equal(expectedRpcMethod, rpcMethod.Value);
        AssertTag(tags, WcfInstrumentationConstants.AttributeWcfChannelScheme, serviceBaseUri.Scheme);
        AssertTag(tags, WcfInstrumentationConstants.AttributeWcfChannelPath, "/Service");

        if (emitOldAttributes)
        {
            AssertTag(tags, SemanticConventions.AttributeRpcSystem, WcfInstrumentationConstants.WcfSystemValue);
            AssertTag(tags, SemanticConventions.AttributeRpcService, "http://opentelemetry.io/Service");
        }
        else
        {
            AssertNoTag(tags, SemanticConventions.AttributeRpcSystem);
            AssertNoTag(tags, SemanticConventions.AttributeRpcService);
        }

        if (emitNewAttributes)
        {
            AssertTag(tags, SemanticConventions.AttributeRpcSystemName, WcfInstrumentationConstants.WcfSystemValue);
            AssertTag(tags, SemanticConventions.AttributeServerAddress, serviceBaseUri.Host);
            AssertTag(tags, SemanticConventions.AttributeServerPort, serviceBaseUri.Port);
        }
        else
        {
            AssertNoTag(tags, SemanticConventions.AttributeRpcSystemName);
            AssertNoTag(tags, SemanticConventions.AttributeServerAddress);
            AssertNoTag(tags, SemanticConventions.AttributeServerPort);
        }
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

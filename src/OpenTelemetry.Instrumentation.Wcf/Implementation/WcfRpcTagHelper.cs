// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.Wcf.Implementation;

internal static class WcfRpcTagHelper
{
    public static int GetClientTagCount(WcfInstrumentationOptions? options, bool hasRemoteAddress)
    {
        var tagCount = GetRpcTagCount(options);
        if (hasRemoteAddress)
        {
            tagCount += 2;

            if (options?.EmitOldRpcAttributes is true)
            {
                tagCount += 2;
            }

            if (options?.EmitNewRpcAttributes is true)
            {
                // Includes network.peer.* when the target host is an IP literal.
                tagCount += 4;
            }
        }

        return tagCount;
    }

    public static int GetServerTagCount(WcfInstrumentationOptions options, bool hasLocalAddress)
    {
        var tagCount = GetRpcTagCount(options);
        if (hasLocalAddress)
        {
            tagCount += 2;

            if (options.EmitOldRpcAttributes)
            {
                tagCount += 2;
            }

            if (options.EmitNewRpcAttributes)
            {
                tagCount += 2;
            }
        }

        if (options.EmitNewRpcAttributes)
        {
            // network.peer.* is added when the transport exposes the remote endpoint.
            tagCount += 2;
        }

        return tagCount;
    }

    public static int GetRpcTagCount(WcfInstrumentationOptions? options)
    {
        var tagCount = 0;

        if (options?.EmitOldRpcAttributes is true)
        {
            tagCount += 2;

            if (options.EmitNewRpcAttributes is not true)
            {
                tagCount++;
            }
        }

        if (options?.EmitNewRpcAttributes is true)
        {
            tagCount += 2;
        }

        return tagCount;
    }

    public static void AddRpcTags(
        List<KeyValuePair<string, object?>> tags,
        WcfInstrumentationOptions? options,
        ActionMetadata actionMetadata)
    {
        if (options?.EmitOldRpcAttributes is true)
        {
            tags.Add(new(SemanticConventions.AttributeRpcSystem, WcfInstrumentationConstants.WcfSystemValue));
            tags.Add(new(SemanticConventions.AttributeRpcService, actionMetadata.ContractName));

            if (options.EmitNewRpcAttributes is not true)
            {
                tags.Add(new(SemanticConventions.AttributeRpcMethod, actionMetadata.OperationName));
            }
        }

        if (options?.EmitNewRpcAttributes is true)
        {
            tags.Add(new(SemanticConventions.AttributeRpcMethod, actionMetadata.RpcMethod));
            tags.Add(new(SemanticConventions.AttributeRpcSystemName, WcfInstrumentationConstants.WcfSystemValue));
        }
    }
}

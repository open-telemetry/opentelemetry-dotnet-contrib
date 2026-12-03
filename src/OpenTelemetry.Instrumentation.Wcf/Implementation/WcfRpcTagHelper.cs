// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.Wcf.Implementation;

internal static class WcfRpcTagHelper
{
    // Upper bound of tags emitted per span today (rpc + network/server attributes).
    // A slight over-allocation is cheaper than computing the exact count.
    public const int DefaultTagCapacity = 12;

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

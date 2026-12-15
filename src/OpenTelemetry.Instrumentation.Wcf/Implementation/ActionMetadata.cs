// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

namespace OpenTelemetry.Instrumentation.Wcf;

internal sealed class ActionMetadata(string? contractName, string operationName, bool isOneWay = false)
{
    public string? ContractName { get; } = contractName;

    public string OperationName { get; } = operationName;

    public string RpcMethod { get; } = WcfInstrumentationConstants.GetRpcMethod(contractName, operationName);

    public bool IsOneWay { get; } = isOneWay;
}

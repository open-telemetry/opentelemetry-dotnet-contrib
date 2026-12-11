// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

namespace OpenTelemetry.Exporter.Geneva.Transports;

internal interface IDataTransport
{
    bool IsEnabled();

    // The caller can reuse data as soon as Send returns.
    void Send(byte[] data, int size);
}

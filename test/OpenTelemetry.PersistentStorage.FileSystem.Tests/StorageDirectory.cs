// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using OpenTelemetry.Tests;

namespace OpenTelemetry.PersistentStorage.FileSystem.Tests;

/// <summary>
/// A temporary directory for storing blobs, which can be deleted even if blobs in it were leased.
/// </summary>
/// <remarks>
/// A process holds a lock on a file in every directory it leases blobs in, which stops the directory being
/// deleted on Windows, so the lock is released first.
/// </remarks>
internal sealed class StorageDirectory : IDisposable
{
    private readonly TemporaryDirectory directory = new();

    internal string Path => this.directory.Path;

    public void Dispose()
    {
        PersistentStorageHelper.ReleaseProcessFile(this.Path);

        this.directory.Dispose();
    }
}

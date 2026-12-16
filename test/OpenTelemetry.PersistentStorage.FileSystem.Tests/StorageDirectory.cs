// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using OpenTelemetry.Tests;

namespace OpenTelemetry.PersistentStorage.FileSystem.Tests;

/// <summary>
/// A temporary directory for storing blobs, which can be deleted even if blobs in it were leased.
/// </summary>
/// <remarks>
/// A process holds a lock on the owner file of every blob it leases until the blob is deleted, which stops the
/// directory being deleted on Windows, so the locks are released first.
/// </remarks>
internal sealed class StorageDirectory : IDisposable
{
    private readonly TemporaryDirectory directory = new();

    internal string Path => this.directory.Path;

    public void Dispose()
    {
        foreach (var owner in Directory.GetFiles(this.Path, "*.owner"))
        {
            PersistentStorageHelper.ReleaseOwnership(owner.Substring(0, owner.Length - ".owner".Length), deleteOwnerFile: false);
        }

        this.directory.Dispose();
    }
}

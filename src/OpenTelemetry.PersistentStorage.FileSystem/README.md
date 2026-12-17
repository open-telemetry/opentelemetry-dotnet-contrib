# Persistent Storage file based implementation

| Status | |
| ------ | --- |
| Stability | [Stable](../../README.md#stable) |
| Code Owners | [@rajkumar-rangaraj](https://github.com/rajkumar-rangaraj/) |

[![NuGet version badge](https://img.shields.io/nuget/v/OpenTelemetry.PersistentStorage.FileSystem)](https://www.nuget.org/packages/OpenTelemetry.PersistentStorage.FileSystem)
[![NuGet download count badge](https://img.shields.io/nuget/dt/OpenTelemetry.PersistentStorage.FileSystem)](https://www.nuget.org/packages/OpenTelemetry.PersistentStorage.FileSystem)
[![codecov.io](https://codecov.io/gh/open-telemetry/opentelemetry-dotnet-contrib/branch/main/graphs/badge.svg?flag=unittests-PersistentStorage)](https://app.codecov.io/gh/open-telemetry/opentelemetry-dotnet-contrib?flags[0]=unittests-PersistentStorage)

This package provides an implementation of
[persistent-storage-abstractions](../OpenTelemetry.PersistentStorage.Abstractions/README.md#Persistent-Storage-Abstractions)
based on local file system. This component can be used by OpenTelemetry
exporters to improve the reliability of data delivery.

## Installation

```shell
dotnet add package OpenTelemetry.PersistentStorage.FileSystem
```

## Usage

### Setup FileBlobProvider

```csharp
using var persistentBlobProvider = new FileBlobProvider(@"C:\temp");
```

#### Configuration

Following is the complete list of parameters that `FileBlobProvider` constructor
accepts to control its configuration:

##### path

Sets directory location where blobs are stored. `Required`.

##### checkPermissions

Whether to verify that the directory is private to the current user. This
setting applies to the `net10.0` and `net11.0` assemblies on non-Windows
platforms. `Optional`. Default if not specified:
`true`. Only available using the `FileBlobProvider(string path, bool
checkPermissions)` constructor, which uses the defaults for all other
parameters.
See [Directory permissions](#directory-permissions) for more information.

##### maxSizeInBytes

Maximum allowed folder size. `Optional`. Default if not specified: `52428800`
bytes.

New blobs are dropped after the folder size reaches maximum limit. A log message
is written if blobs cannot be written. See [Troubleshooting](#troubleshooting)
for more information.

##### maintenancePeriodInMilliseconds

Maintenance event runs at specified interval. `Optional`. Default if not
specified: `120000`ms.

During this event, the following tasks are performed:

* Remove `*.blob` files for which the retention period has expired.
* Remove `*.tmp` files for which the write timeout period has expired.
* Update `*.lock` files to `*.blob` for which the lease period has expired.
* Update available folder space.

For more details on file extensions(.blob, .tmp, .lock) see [File
naming](#file-naming) section below.

##### retentionPeriodInMilliseconds

File retention period in milliseconds for the blob. `Optional`. Default if not
specified: `172800000`ms.

##### writeTimeoutInMilliseconds

Controls the timeout when writing a buffer to blob. `Optional`. Default if not
specified: `60000`ms.

### Blob Operations

#### CreateBlob

`TryCreateBlob(byte[] buffer, out PersistentBlob blob)` or `TryCreateBlob(byte[]
buffer, int leasePeriodMilliseconds = 0, out PersistentBlob blob)` can be used
to create a blob (single file). The file stored will have `.blob`
extension. If acquiring lease, the file will have `.lock` extension.

```csharp
// Try create blob without acquiring lease
persistentBlobProvider.TryCreateBlob(data, out var blob);

// Try create blob and acquire lease
persistentBlobProvider.TryCreateBlob(data, 1000, out var blob);
```

#### GetBlob and GetBlobs

`TryGetBlob` can be used to read single blob or `GetBlobs` can be used to get list
of all blobs stored on disk. The result will only include files with `.blob`
extension.

```csharp
// Get single blob from storage.
persistentBlobProvider.GetBlob(out var blob);

// List all blobs.
foreach (var blobItem in persistentBlobProvider.GetBlobs())
{
    Console.WriteLine(((FileBlob)blobItem).FullPath);
}
```

#### Lease

When reading data back from disk, `TryLease(int leasePeriodMilliseconds)` method
should be used first to acquire lease on blob. This prevents it to be read
concurrently, until the lease period expires. Leasing a blob changes the file
extension to `.lock`.

A lease also ends when the process that took it exits or is terminated, so a
blob that was being processed when its process stopped can be read by the next
process without waiting for the lease period to expire. This is done by each
process holding a lock on a `.process` file in the directory, named with a
token that is unique to the process, for as long as it runs, which the
operating system releases when the process ends. Each lease that a process takes
has an empty `.owner` file, whose name is that of the lease followed by the
token of the process. A lease whose processes have all exited is released the
next time blobs are read. A lease without a `.owner` file, such as one taken by
an earlier version, is only released when its lease period expires. The files
are removed once they are no longer needed. A process is only taken to have
exited by processes on the same machine, as a directory that is shared between
machines may not show each machine the locks of the others, so leases that are
taken by processes of other machines are only released when they expire, and
the `.process` file of a process of another machine that did not exit normally
is not removed by this one. Machines are told apart by their names, which on
Linux and macOS is only the part of the host name before the first dot, so
machines that share a directory must have different names in that sense.

```csharp
blob.TryLease(1000);
```

#### Read

Once the lease is acquired on the blob, the data can be read using
`TryRead(out var data)` method.

```csharp
blob.TryRead(out var data);
```

#### Delete

`TryDelete` method can be used to delete the blob.

```csharp
blob.TryDelete();
```

### Example

```csharp
using var persistentBlobProvider = new FileBlobProvider(@"C:\temp");

var data = Encoding.UTF8.GetBytes("Hello, World!");

// Create blob.
persistentBlobProvider.TryCreateBlob(data, out var createdBlob);

// List all blobs.
foreach (var blobItem in persistentBlobProvider.GetBlobs())
{
    Console.WriteLine(((FileBlob)blobItem).FullPath);
}

// Get single blob.
if (persistentBlobProvider.TryGetBlob(out var blob))
{
    // Lease before reading
    if (blob.TryLease(1000))
    {
        // Read
        if (blob.TryRead(out var outputData))
        {
            Console.WriteLine(Encoding.UTF8.GetString(outputData));
        }

        // Delete
        if (blob.TryDelete())
        {
            Console.WriteLine("Successfully deleted the blob");
        }
    }
}
```

## File Details

### File naming

Each call to [CreateBlob](#createblob) methods create a single file(blob) at the
configured [directory path](#path). Each file that is created has unique name in
the format `datetimestamp(ISO 8601)-GUID` with current datetime. The file
extension depends on the operation. When creating a blob, the file is stored
with the `.blob` extension. If a lease is acquired on an existing file or on the
file being created, the file extension is changed to `.lock`, along with the
lease expiration time appended to its name in the format `@datetimestamp(ISO
8601)`. The `.tmp` extension is used for files while data writing is in process.

Example file names:

* `2024-05-15T174825.3027972Z-40386ee02b8a47f1b04afc281f33d712.blob`
* `2024-05-15T174825.3027972Z-40386ee02b8a47f1b04afc281f33d712.blob@2024-05-15T203551.2932278Z.lock`
* `2024-05-15T175941.2228167Z-6649ff8ce55144b88a99c440a0b9feea.blob.tmp`
* `2024-05-15T174825.3027972Z-40386ee02b8a47f1b04afc281f33d712.blob@2024-05-15T203551.2932278Z.lock.c1d8f1a0e0c64d7f9a6e7d0c2b8f3a11.owner`
* `c1d8f1a0e0c64d7f9a6e7d0c2b8f3a11.process`

### Data format and security

The data contained within the file(blob) is unencrypted and stored in its
original, unprocessed format provided in the byte array. If there is a privacy
concern, application owners SHOULD review and restrict the collection of private
data. If specific security requirements need to be met, application owners
SHOULD configure the [directory](#path) to restrict access (ensuring that the
process running your application has write access to this directory), thus
preventing unauthorized users from reading its contents.

### Directory permissions

Stored blobs are replayed using the credentials of the application, and cannot
authenticate themselves, so the [directory](#path) is the security boundary.
With the `net10.0` or `net11.0` assembly on a non-Windows platform, the
`FileBlobProvider` constructor throws an `UnauthorizedAccessException` if the
directory could be changed by another user:

* The directory must be owned by the current user, and must not be writable by
  its group or by other users.
* Each directory and symbolic link in the path of the directory must be owned
  by the current user or by root. Each of those directories must not be
  writable by its group or by other users, even if it has the sticky bit set
  (such as `/tmp`).
* The owner of each directory and symbolic link in the path must be able to be
  determined.

The provider verifies the directory again before it lists, creates, reads,
leases, writes or removes blobs. With either assembly on non-Windows platforms,
leasing and claiming blobs for deletion check for an existing destination before
renaming the file in the same directory. The rename avoids the copy fallback on
permission errors.

A directory that does not exist, and any directory in its path that does not
exist, is created so that it can only be accessed by the current user. The
provider creates those directories one at a time after the parent passes the
checks. Existing directories retain their permissions. A relative path is
resolved when the `FileBlobProvider` is created.

The verification can be disabled by passing `checkPermissions: false` to the
`FileBlobProvider(string path, bool checkPermissions)` constructor. This may be
needed where the directory is on a volume whose permissions cannot satisfy the
requirements, such as a volume that is shared with other users or that does not
support Unix permissions. Only disable the verification if the directory is
otherwise protected from other users, as a warning is logged and any user that
can change the directory could cause data of their choosing to be sent using the
application's credentials.

```csharp
using var persistentBlobProvider = new FileBlobProvider("/data/otel", checkPermissions: false);
```

### Data retention

A blob stored on disk persists until it is explicitly deleted using the
[TryDelete](#delete) operation or is removed during the [maintenance
job](#maintenanceperiodinmilliseconds) upon the expiration of its
[retention](#retentionperiodinmilliseconds) period.

## Troubleshooting

This component uses an
[EventSource](https://docs.microsoft.com/dotnet/api/system.diagnostics.tracing.eventsource)
with the name "OpenTelemetry-PersistentStorage-FileSystem" for its internal
logging. Please follow the [troubleshooting guide for OpenTelemetry
.NET](https://github.com/open-telemetry/opentelemetry-dotnet/tree/main/src/OpenTelemetry#troubleshooting)
for instructions on how to capture the logs.

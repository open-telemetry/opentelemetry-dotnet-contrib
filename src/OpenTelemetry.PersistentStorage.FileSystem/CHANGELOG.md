# Changelog - OpenTelemetry.PersistentStorage.FileSystem

## Unreleased

* A lease on a blob, including one taken to delay a retry, is now also released
  when the process that took it exits or is terminated, rather than only when
  the lease period expires. This needs a file system that enforces file locks,
  only applies to processes on the same machine, and uses `.process` and
  `.owner` files in the storage directory.
  ([#6242](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6242))

## 1.3.0

Released 2026-Dec-07

* Hardened `FileBlobProvider`.
  * **Breaking:** When running on .NET on non-Windows platforms, a directory in
    the path of the storage directory which is writable by its group or by
    other users is no longer accepted even if it has the sticky bit set (such
    as `/tmp`), and a directory or symbolic link whose owner cannot be
    determined is no longer accepted. Use a directory which only the
    application's user can write to, or disable the checks by using the
    `FileBlobProvider(string path, bool checkPermissions)` constructor with
    `checkPermissions` set to `false`.
  * When running on .NET on non-Windows platforms, the storage directory and
    any directory in its path that does not exist are now created accessible
    to the current user only, instead of the missing parent directories being
    created with the default permissions. This could also cause creating the
    `FileBlobProvider` to fail when the umask of the process left them
    writable by other users. Directories that already exist are not changed,
    so those created by earlier versions need their permissions restricted
    manually.
  * When running on .NET on non-Windows platforms, the directories in the path
    of the storage directory are now created one at a time, once the directory
    above has passed the checks, instead of before the directory they are
    created in is checked.
  ([#6162](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6162))

* The `net10.0` and `net11.0` assemblies on non-Windows platforms now verify
  the storage directory before reading, leasing, writing or removing a blob.
  Leasing or claiming a blob checks for an existing destination before
  renaming and avoids the copy fallback on permission errors.
  ([#6186](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6186))

* On Linux, the `net10.0` and `net11.0` assemblies check whether the current
  user can set a directory's last access time to its existing value when the
  current user's UID can also be reported for another owner. The provider
  verifies the containing directory before following a symbolic link, then
  verifies the resolved path. A directory is rejected if the required
  timestamp check fails, including on a read-only file system.
  ([#6187](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6187))

## 1.2.0

Released 2026-Nov-11

* Hardened `FileBlobProvider`.
  * **Breaking:** When running on .NET on non-Windows platforms, creating a
    `FileBlobProvider` now throws an `UnauthorizedAccessException` if its
    storage directory could be changed by another user. The directory must be
    owned by the current user and must not be writable by its group or by
    other users. Each directory and symbolic link in its path must be owned by
    the current user or by root, and those directories must not be writable
    by their group or by other users unless they have the sticky bit set (such
    as `/tmp`). The directory is verified again before blobs are listed,
    created or removed, and no blobs are returned or read from it if it can
    no longer be trusted. These checks can be disabled by using the new
    `FileBlobProvider(string path, bool checkPermissions)` constructor with
    `checkPermissions` set to `false`.
  * A relative storage path is now resolved when the `FileBlobProvider` is
    created, so that the directory that is verified is always the directory
    that is used, even if the current directory of the process is changed.
  * Blobs that are empty or that are larger than the maximum size of the
    storage are no longer read. When running on .NET, blobs that are symbolic
    links are also no longer read.
  * Fixed a blob write being accepted when it would cause the storage to exceed
    its maximum size.
  * Writing content that is larger than the maximum size of the storage to a
    `FileBlob` is now rejected, instead of replacing its existing content with
    content that cannot be read.
  ([#5949](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5949))

* **Breaking Change** Dropped support for `net8.0` and `net9.0`.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

* Add support for .NET 11.0.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

## 1.1.3

Released 2026-Oct-21

## 1.1.2

Released 2026-Oct-16

* Fixed `FileBlobProvider` deleting or renaming files with a `.blob`, `.tmp`
  or `.lock` extension that it did not create when its storage directory is
  shared with other files. Only files named the way `FileBlobProvider` names
  its blobs, and the temporary and lease files derived from them, are now
  removed or renamed when the storage is maintained, and only blobs named that
  way are now returned by `GetBlobs()` and `TryGetBlob()`.
  ([#5451](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5451))

* Hardened `FileBlobProvider`.
  * When running on .NET on non-Windows platforms, the storage directory and
    the blob files within it are now created accessible to the current user
    only, including when the directory is recreated after being deleted.
  * Directory size accounting no longer follows subdirectories, avoiding
    a symbolic-link/junction walk.
  * Expired lease-file cleanup now correctly locates the lease timestamp
    delimiter within the file name rather than the whole path.
  * Timestamps in blob and lease file names are now always written using the
    Gregorian calendar. Previously, when the current culture used a different
    calendar, files were given timestamps that caused  them never to be
    removed or released when the storage was maintained.
  * Temporary files left behind by a failed write to a leased blob are now
    removed once the lease has expired for longer than the write timeout.
  * Writing to a `FileBlob` that has already been written now replaces its
    content. Previously, writing without a lease failed, and writing with a
    lease left the existing blob in place and created a second copy of the
    blob with a nested lease.
  ([#5451](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5451))

## 1.1.1

Released 2026-Jul-17

* Assemblies are now digitally signed using cosign.
  ([#4637](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4637))

## 1.1.0

Released 2026-May-05

* Add `net8.0` and `net10.0` target frameworks.
  ([#4128](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4128))

* Add support for `ReadOnlySpan<byte>` as buffers.
  Obsoletes `byte[]` buffers in the API.
  ([#4128](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4128))

## 1.0.3

Released 2026-Apr-21

* Fixed an issue in persistent storage cleanup where malformed `.blob`, `.tmp`,
  or `.lock` filenames could throw and interrupt maintenance.
  [#4159](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4159)

## 1.0.2

Released 2025-Nov-13

## 1.0.1

Released 2025-Feb-14

* Fix `System.FormatException` thrown by `PersistentStorageEventSource`.
  [#1613](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1613)

* Switch to deterministic builds.
  ([#1397](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1397))

## 1.0.0

Released 2023-Aug-28

## 1.0.0-beta.2

Released 2023-Apr-17

* Fix a bug affecting the directory size when multiple `FileBlobProvider`s
  were in a single process. [(#1133)](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1133)

* `FileBlobProvider` will now use the path provided during initialization as is
  for storing blobs, without adding additional hash of current user and process.
([#1110](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1110))

* Going forward the NuGet package will be
  [`OpenTelemetry.PersistentStorage.FileSystem`](https://www.nuget.org/packages/OpenTelemetry.PersistentStorage.FileSystem).
  Older versions will remain at
  [`OpenTelemetry.Extensions.PersistentStorage`](https://www.nuget.org/packages/OpenTelemetry.Extensions.PersistentStorage)
  [(#1079)](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1079)

  Migration:

  * In code update namespaces (e.g. `using
    OpenTelemetry.Extensions.PersistentStorage` -> `using
    OpenTelemetry.Extensions.FileSystem`)

## 1.0.0-beta.1

* Invalid path or permissions issues will now result in `FileBlobProvider`
  initialization failure by throwing exception.
  ([#578](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/578))

## 1.0.0-alpha.4

* Update implementation to use
  Opentelemetry.Extensions.PersistentStorage.Abstractions.
  [363](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/363)

## 1.0.0-alpha.3

* Going forward the NuGet package will be
  [`OpenTelemetry.Extensions.PersistentStorage`](https://www.nuget.org/packages/OpenTelemetry.Extensions.PersistentStorage).
  Older versions will remain at
  [`OpenTelemetry.Contrib.Extensions.PersistentStorage`](https://www.nuget.org/packages/OpenTelemetry.Contrib.Extensions.PersistentStorage)
  [(#258)](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/258)

  Migration:

  * In code update namespaces (eg `using
    OpenTelemetry.Contrib.Extensions.PersistentStorage` -> `using
    OpenTelemetry.Extensions.PersistentStorage`)

## 1.0.0-alpha2

This is the first release for the
`OpenTelemetry.Contrib.Extensions.PersistentStorage` project.

For more details, please refer to the [README](README.md)

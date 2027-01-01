// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

#if NET
using System.Formats.Tar;
#endif
using System.Globalization;
using System.Runtime.CompilerServices;
#if !NETFRAMEWORK
using System.Runtime.InteropServices;
#endif
#if NET
using System.Runtime.Versioning;
#endif

namespace OpenTelemetry.PersistentStorage.FileSystem;

internal static class PersistentStorageHelper
{
    // The component only creates files with these lowercase extensions, so they are compared ordinally so that
    // files that only differ by case, which are distinct files on case-sensitive file systems, are left alone.
    private const string BlobExtension = ".blob";
    private const string LeaseExtension = ".lock";
    private const string OwnerExtension = ".owner";
    private const string ProcessExtension = ".process";
    private const string TemporaryExtension = ".tmp";
    private const string TimestampFormat = "yyyy-MM-ddTHHmmss.fffffffZ";
    private const int GuidLength = 32;
    private const int TokenLength = GuidLength;
    private const int MachineKeyLength = 16;
    private const int MaxLeasesReleasedPerScan = 256;

#if NET
    private const int MaximumSymbolicLinks = 40;
    private const int MaximumEntryArchiveLength = 64 * 1024;
    private const int RootUserId = 0;
    private const UnixFileMode GroupOrOtherWrite = UnixFileMode.GroupWrite | UnixFileMode.OtherWrite;
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    // U+FFFD, which replaces each byte of a path that could not be decoded
    private const char ReplacementCharacter = (char)0xFFFD;

    // The layout of a tar header block (see TarHeader in System.Formats.Tar)
    private const int TarBlockLength = 512;
    private const int TarHeaderUserIdOffset = 108;
    private const int TarHeaderSizeOffset = 124;
    private const int TarHeaderSizeLength = 12;
    private const int TarHeaderTypeFlagOffset = 156;
#endif

    private static readonly Dictionary<string, ProcessFile> ProcessFiles = new(StringComparer.Ordinal);
    private static readonly List<ProcessFile> ReplacedProcessFiles = [];
    private static readonly string MachineKey = GetMachineKey();
    private static readonly Dictionary<string, bool> LockSupport = new(StringComparer.Ordinal);
    private static readonly TimeSpan ProcessFileGracePeriod = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ForeignProcessFilePeriod = TimeSpan.FromHours(1);
    private static readonly object ProcessFilesSync = new();
    private static readonly TimeSpan MaximumPastTimestampOffset = TimeSpan.FromDays(100 * 365);
    private static readonly TimeSpan MaximumFutureTimestampOffset = TimeSpan.FromDays(365);

    private static Timer? retirementTimer;

#if NET
    /// <summary>
    /// The user IDs that are also reported as the owners of entries that are owned by other users.
    /// </summary>
    [Flags]
    internal enum OwnerVerificationFlags
    {
        /// <summary>No user ID is ambiguous.</summary>
        None = 0,

        /// <summary>The user ID of the current user is ambiguous.</summary>
        CurrentUser = 1,

        /// <summary>The user ID of root is ambiguous.</summary>
        Root = 2,
    }
#endif

    internal static void RemoveExpiredBlob(DateTime retentionDeadline, string filePath)
    {
        if (filePath.EndsWith(BlobExtension, StringComparison.Ordinal) && IsBlobFileName(Path.GetFileName(filePath)))
        {
            var fileDateTime = GetBlobCreationTime(filePath);
            if (fileDateTime < retentionDeadline)
            {
                try
                {
                    File.Delete(filePath);
                    PersistentStorageEventSource.Log.PersistentStorageInformation(nameof(PersistentStorageHelper), "Removing blob as retention deadline expired");
                }
                catch (Exception ex)
                {
                    PersistentStorageEventSource.Log.CouldNotRemoveExpiredBlob(filePath, ex);
                }
            }
        }
    }

    internal static bool RemoveExpiredLease(
        DateTime leaseDeadline,
        string filePath,
        Dictionary<string, List<string>>? ownerFiles = null)
    {
        var success = false;

        if (filePath.EndsWith(LeaseExtension, StringComparison.Ordinal) && IsLeaseFileName(Path.GetFileName(filePath)))
        {
            var fileDateTime = GetDateTimeFromLeaseName(filePath);

            // A lease can be held for at most int.MaxValue milliseconds (just under 25 days), so a lease that expires
            // further in the future than a legacy timestamp, such as because the clock has since been changed, has been
            // abandoned. Leases with legacy timestamps in the past have already expired.
            if (fileDateTime < leaseDeadline || IsFarFutureTimestamp(fileDateTime))
            {
                var directory = Path.GetDirectoryName(filePath);
                var fileName = Path.GetFileName(filePath);

#if NET11_0_OR_GREATER
                var atSignIndex = fileName.LastIndexOf('@', StringComparison.Ordinal);
#else
                var atSignIndex = fileName.LastIndexOf('@');
#endif

                if (atSignIndex == -1)
                {
                    return false;
                }

                var newFileName = fileName.Substring(0, atSignIndex);
                var newFilePath = string.IsNullOrEmpty(directory)
                    ? newFileName
                    : Path.Combine(directory, newFileName);

                try
                {
                    File.Move(filePath, newFilePath);
                    success = true;
                    RemoveOwnerFiles(filePath, ownerFiles);
                }
                catch (Exception ex)
                {
                    PersistentStorageEventSource.Log.CouldNotRemoveExpiredLease(filePath, newFilePath, ex);
                }
            }
        }

        return success;
    }

    internal static bool RemoveTimedOutTmpFiles(DateTime timeoutDeadline, string filePath)
    {
        var success = false;

        if (filePath.EndsWith(TemporaryExtension, StringComparison.Ordinal) && IsTemporaryFileName(Path.GetFileName(filePath)))
        {
            var fileDateTime = GetDateTimeFromTemporaryFileName(filePath);
            if (fileDateTime < timeoutDeadline)
            {
                try
                {
                    File.Delete(filePath);
                    success = true;
                    PersistentStorageEventSource.Log.PersistentStorageInformation(nameof(PersistentStorageHelper), "File write exceeded timeout. Dropping telemetry");
                }
                catch (Exception ex)
                {
                    PersistentStorageEventSource.Log.CouldNotRemoveTimedOutTmpFile(filePath, ex);
                }
            }
        }

        return success;
    }

    internal static void RemoveExpiredBlobs(string directoryPath, long retentionPeriodInMilliseconds, long writeTimeoutInMilliseconds)
    {
        var currentUtcDateTime = DateTime.UtcNow;

        var leaseDeadline = currentUtcDateTime;
        var retentionDeadline = currentUtcDateTime - TimeSpan.FromMilliseconds(retentionPeriodInMilliseconds);
        var timeoutDeadline = currentUtcDateTime - TimeSpan.FromMilliseconds(writeTimeoutInMilliseconds);

        var files = Directory.EnumerateFiles(directoryPath).OrderByDescending(filename => filename).ToList();

        // The owner files are found once, rather than for each lease that expires, which would look at every file for each
        var ownerFiles = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var info in new DirectoryInfo(directoryPath).EnumerateFiles("*" + OwnerExtension))
        {
            if (IsOwnerFile(info, out var leaseName, out _))
            {
                if (!ownerFiles.TryGetValue(leaseName, out var owners))
                {
                    ownerFiles[leaseName] = owners = [];
                }

                owners.Add(info.FullName);
            }
        }

        foreach (var file in files)
        {
            var success = RemoveTimedOutTmpFiles(timeoutDeadline, file);

            if (success)
            {
                continue;
            }

            success = RemoveExpiredLease(leaseDeadline, file, ownerFiles);

            if (!success)
            {
                RemoveExpiredBlob(retentionDeadline, file);
            }
        }

        RemoveOrphanedOwnerFiles(directoryPath);
    }

    internal static void WriteAllBytes(string path, ReadOnlySpan<byte> buffer)
    {
#if NET
        var options = new FileStreamOptions
        {
            Access = FileAccess.Write,
            Mode = FileMode.Create,
            Share = FileShare.None,
        };

        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using var stream = new FileStream(path, options);
        stream.Write(buffer);
#else
        File.WriteAllBytes(path, buffer.ToArray());
#endif
    }

    /// <summary>
    /// Reads the contents of a blob.
    /// </summary>
    /// <remarks>
    /// The storage directory only ever contains regular files written by this component, and no blob is ever larger than
    /// the maximum size of the storage or empty. Anything else, such as a symbolic link to a file elsewhere, or a device
    /// or named pipe that may never stop being read from, or block when opened, is not read.
    /// </remarks>
    /// <param name="path">The path of the blob.</param>
    /// <param name="maxLength">The maximum length of the blob.</param>
    /// <returns>The contents of the blob.</returns>
    /// <exception cref="IOException">The blob is not a regular file, is empty or is larger than <paramref name="maxLength"/>.</exception>
    internal static byte[] ReadAllBytes(string path, long maxLength)
    {
        var file = new FileInfo(path);

#if NET
        // FileAttributes.ReparsePoint is not used, as it is also set for files that are not links, such as OneDrive files
        if (file.LinkTarget != null)
        {
            throw new IOException($"The blob '{path}' is a link.");
        }
#endif

        if (file.Length <= 0 || file.Length > maxLength)
        {
            throw new IOException($"The blob '{path}' has an invalid length of {file.Length} bytes.");
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);

        var length = stream.Length;

        if (length <= 0 || length > maxLength)
        {
            throw new IOException($"The blob '{path}' has an invalid length of {length} bytes.");
        }

        var buffer = new byte[length];
        var offset = 0;

        while (offset < buffer.Length)
        {
            var read = stream.Read(buffer, offset, buffer.Length - offset);

            if (read == 0)
            {
                throw new EndOfStreamException($"The blob '{path}' was truncated while it was being read.");
            }

            offset += read;
        }

        return buffer;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void RemoveFile(string fileName, out long fileSize)
    {
        var fileInfo = new FileInfo(fileName);
        fileSize = fileInfo.Length;
        fileInfo.Delete();
    }

    /// <summary>
    /// Claims the file of a blob so that it can no longer be leased, released or removed by anything else.
    /// </summary>
    /// <remarks>
    /// The file is claimed by atomically moving it to a new name. Otherwise the storage maintenance could release its
    /// lease, or another reader could lease it, between it being found and acted upon. The new name is that of a
    /// temporary file, so if the claimed file is not removed or restored, the storage maintenance will remove it later.
    /// </remarks>
    /// <param name="filePath">The path of the file to claim.</param>
    /// <returns>The path of the claimed file.</returns>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    internal static string ClaimFile(string filePath)
    {
        var claimedPath = GetUniqueFilePath(filePath, ".blob.tmp");

        RenameFile(filePath, claimedPath);

        return claimedPath;
    }

    /// <summary>
    /// Renames a file to a new name in the same directory that is not used by any other file.
    /// </summary>
    /// <remarks>
    /// On .NET on non-Windows platforms, <see cref="File.Move(string, string)"/> copies the file if it can neither be
    /// renamed nor hard linked, such as when it belongs to another user in a directory that has the sticky bit set. The
    /// copy follows symbolic links, so the content of the file that a link refers to could be copied. The overwrite
    /// overload skips that fallback for permission errors. Check for an existing destination before using that overload
    /// because lease names with the same expiry can collide. As with the non-overwriting overload on Unix, the check
    /// and the rename are separate file system operations.
    /// </remarks>
    /// <param name="filePath">The path of the file to rename.</param>
    /// <param name="newFilePath">The new path of the file, which must be in the same directory and must not exist.</param>
    internal static void RenameFile(string filePath, string newFilePath)
    {
#if NET
        if (!OperatingSystem.IsWindows())
        {
            if (Path.Exists(newFilePath)
                && !string.Equals(Path.GetFullPath(filePath), Path.GetFullPath(newFilePath), StringComparison.Ordinal))
            {
                throw new IOException($"The destination '{newFilePath}' already exists.");
            }

            File.Move(filePath, newFilePath, overwrite: true);
            return;
        }
#endif

        File.Move(filePath, newFilePath);
    }

    /// <summary>
    /// Removes a file that was claimed using <see cref="ClaimFile"/>.
    /// </summary>
    /// <remarks>
    /// The file is measured and removed after it is claimed. As removing a file that does not exist succeeds, a file that
    /// was not claimed first could be reported as removed while still being left behind with its lease released.
    /// </remarks>
    /// <param name="claimedPath">The path of the claimed file to remove.</param>
    /// <returns>The size of the file that was removed, or zero if it could not be removed.</returns>
    internal static long RemoveClaimedFile(string claimedPath)
    {
        try
        {
            RemoveFile(claimedPath, out var fileSize);
            return fileSize;
        }
        catch (Exception ex)
        {
            PersistentStorageEventSource.Log.CouldNotDeleteFileBlob(claimedPath, ex);
            return 0;
        }
    }

    /// <summary>
    /// Creates a token that identifies a process, which starts with a value that is the same for the processes of a machine.
    /// </summary>
    /// <remarks>
    /// A storage directory may be shared by machines, which do not necessarily see each other's locks, so a process is
    /// only taken to have exited if it is one of this machine.
    /// </remarks>
    /// <returns>The token.</returns>
    internal static string CreateToken()
        => MachineKey + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture).Remove(0, MachineKey.Length);

    internal static string GetMachineKey(string name)
    {
        // FNV-1a, as the value must be the same for every process, which the hash codes of strings are not
        var hash = 14695981039346656037;

        foreach (var c in name.ToUpperInvariant())
        {
            hash = (hash ^ c) * 1099511628211;
        }

        return hash.ToString("x16", CultureInfo.InvariantCulture);
    }

    internal static bool IsOwnershipFileName(string fileName)
        => TryParseOwnerFileName(fileName, out _, out _) || TryParseProcessFileName(fileName, out _);

    /// <summary>
    /// Determines whether a file is one that is created to record which process owns leases.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <returns>
    /// <see langword="true"/> if it is named like one, and is empty, as they are created;
    /// otherwise <see langword="false"/>.
    /// </returns>
    internal static bool IsOwnershipFile(FileInfo file)
        => IsOwnershipFileName(file.Name) && file.Length == 0;

    /// <summary>
    /// Takes ownership of a lease, for as long as the process is running, while it is being published.
    /// </summary>
    /// <remarks>
    /// The expiry of a lease is a time in the future that is recorded in the name of the file, so it outlives the
    /// process that took the lease. To let other processes tell that the process that took a lease has exited, each
    /// process holds an exclusive lock on a file in the storage directory that is named with a token that is unique to
    /// the process. The operating system releases the lock when the process exits or is terminated. Each lease that the
    /// process takes has an owner file, which is empty and has the token of the process in its name after that of the
    /// lease, which is when other processes may release the lease.
    /// <para/>
    /// As each lease has an owner file for each process that took it, a lease that is taken by a process that does not
    /// create owner files, such as an earlier version, has none and is only released when it expires. The owner file is
    /// created before the lease is published, so that a process that is terminated while it is publishing a lease
    /// cannot leave a lease that has no owner, and is only removed here if it was created here and the lease could not
    /// be published. Nothing is read from the files, so they cannot be used to make the process do anything but what
    /// their names say.
    /// </remarks>
    /// <param name="leasePath">The path that the blob is to be given, which includes its lease.</param>
    /// <param name="publish">The action that gives the blob the path.</param>
    /// <exception cref="IOException">Another attempt to take the same lease is in progress.</exception>
    internal static void PublishLease(string leasePath, Action publish)
    {
        var ownerPath = TryCreateOwnerFile(leasePath);

        try
        {
            publish();
        }
        catch (Exception)
        {
            if (ownerPath != null)
            {
                RemoveOwnerFile(ownerPath);
            }

            throw;
        }
    }

    /// <summary>
    /// Removes the owner file that this process has for a lease that no longer exists.
    /// </summary>
    /// <param name="leasePath">The path of the lease.</param>
    internal static void ReleaseOwnership(string leasePath)
    {
        // The owner file is kept if the lease was replaced by one with the same name
        if (!leasePath.EndsWith(LeaseExtension, StringComparison.Ordinal) || File.Exists(leasePath))
        {
            return;
        }

        var directory = GetDirectory(leasePath);

        lock (ProcessFilesSync)
        {
            if (ProcessFiles.TryGetValue(directory, out var process))
            {
                RemoveOwnerFile(GetOwnerPath(leasePath, process.Token));
            }
        }
    }

    /// <summary>
    /// Releases the lock that the process holds on a storage directory, and on any directory in it, such as when the
    /// directory is to be removed.
    /// </summary>
    /// <remarks>
    /// The leases of the process in the directory are no longer owned by it, so may be released by other processes.
    /// </remarks>
    /// <param name="directoryPath">The path of the storage directory.</param>
    internal static void ReleaseProcessFile(string directoryPath)
    {
        var directory = GetFullDirectory(directoryPath);

        lock (ProcessFilesSync)
        {
            foreach (var key in ProcessFiles.Keys.ToList())
            {
                if (string.Equals(key, directory, StringComparison.Ordinal)
                    || key.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                {
                    ProcessFiles[key].Stream.Dispose();
                    ProcessFiles.Remove(key);
                }
            }

            foreach (var replaced in ReplacedProcessFiles.ToList())
            {
                var path = Path.GetDirectoryName(replaced.FilePath) ?? string.Empty;

                if (string.Equals(path, directory, StringComparison.Ordinal)
                    || path.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                {
                    replaced.Stream.Dispose();
                    ReplacedProcessFiles.Remove(replaced);
                }
            }
        }
    }

    /// <summary>
    /// Releases the leases of blobs that are owned by processes that are no longer running, and removes the files of
    /// the processes.
    /// </summary>
    /// <param name="directoryPath">The path of the storage directory.</param>
    /// <param name="boundary">
    /// The name of the blob of the newest lease that was not considered, if any, so that blobs that are older are not
    /// returned until the lease could be released.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if more leases remain that could be released, which a further call releases;
    /// otherwise <see langword="false"/>.
    /// </returns>
    internal static bool ReleaseAbandonedLeases(string directoryPath, out string? boundary)
    {
        boundary = null;

        // A process cannot be told to have exited if locks do not show that it is running
        if (!AreLocksEnforced(GetFullDirectory(directoryPath)))
        {
            return false;
        }

        var leases = new List<string>();
        var processes = new List<string>();
        var ownerFiles = new List<string>();
        var owners = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var info in new DirectoryInfo(directoryPath).EnumerateFiles())
        {
            var file = info.FullName;
            var fileName = info.Name;

            if (IsOwnerFile(info, out var leaseName, out var token))
            {
                if (!owners.TryGetValue(leaseName, out var tokens))
                {
                    owners[leaseName] = tokens = [];
                }

                tokens.Add(token);
                ownerFiles.Add(file);
            }
            else if (TryParseProcessFileName(fileName, out _))
            {
                processes.Add(file);
            }
            else if (fileName.EndsWith(LeaseExtension, StringComparison.Ordinal) && IsLeaseFileName(fileName))
            {
                leases.Add(file);
            }
        }

        // A process that owns many leases is only looked at once, rather than for each of them
        var running = new HashSet<string>(StringComparer.Ordinal);
        var released = 0;
        var more = false;

        // The newest are released first, as blobs are replayed from the newest, so those are the first to be available
        leases.Sort((x, y) => string.CompareOrdinal(Path.GetFileName(y), Path.GetFileName(x)));

        for (var i = 0; i < leases.Count; i++)
        {
            if (!owners.TryGetValue(Path.GetFileName(leases[i]), out var tokens) ||
                !TryReleaseAbandonedLease(leases[i], tokens, running))
            {
                continue;
            }

            if (++released < MaxLeasesReleasedPerScan)
            {
                continue;
            }

            // Each lease that is released is checked against the files that are in the directory when it is, so
            // the time taken before any are available is bounded for a large backlog, the rest of which is
            // released by further calls. Blobs older than the next lease with an owner are held back until then.
            for (var next = i + 1; next < leases.Count; next++)
            {
                if (owners.ContainsKey(Path.GetFileName(leases[next])))
                {
                    boundary = Path.GetFileName(RemoveLeases(leases[next]));
                    more = true;
                    break;
                }
            }

            break;
        }

        // The files that are left behind are not left until the storage is maintained, as that may never happen in
        // processes that do not run for long, such as command line tools that are run repeatedly
        var leaseNames = new HashSet<string>(leases.Select(Path.GetFileName)!, StringComparer.Ordinal);

        foreach (var ownerFile in ownerFiles)
        {
            if (TryParseOwnerFileName(Path.GetFileName(ownerFile), out var lease, out var token) &&
                !leaseNames.Contains(lease))
            {
                RemoveOrphanedOwnerFile(ownerFile, Path.Combine(GetDirectory(ownerFile), lease), token, out _, running);
            }
        }

        // The files of processes of other machines cannot be told to be in use, so they are only removed once
        // nothing refers to them, and they have been there for much longer than it takes to take a lease
        var referenced = new HashSet<string>(owners.Values.SelectMany(tokens => tokens), StringComparer.Ordinal);

        foreach (var process in processes)
        {
            RemoveExitedProcessFile(process, referenced);
        }

        return more;
    }

    internal static bool TryReleaseAbandonedLease(
        string leasePath,
        IReadOnlyCollection<string> tokens,
        HashSet<string>? running = null)
    {
        try
        {
            // The files of the processes are locked while the lease is released, so that it is only released by one process.
            // A lease is only abandoned if every process that took it has exited, as more than one may have tried to.
            return WhileExited(
                tokens,
                GetDirectory(leasePath),
                () =>
                {
                    // The owners were listed before the files of the processes were locked, so the lease may have been
                    // released by another process since, and taken again with the same name, or another process may
                    // have since started to take it, which the owner files that were listed would not show, so the
                    // owners are listed again, and the lease is only released if they are the same
                    var current = GetOwnerTokens(leasePath);

                    if (current.Count != tokens.Count || !tokens.All(current.Contains))
                    {
                        return false;
                    }

                    RenameFile(leasePath, RemoveLeases(leasePath));

                    foreach (var token in tokens)
                    {
                        TryDeleteFile(GetOwnerPath(leasePath, token));
                    }

                    return true;
                },
                running);
        }
        catch (Exception ex)
        {
            PersistentStorageEventSource.Log.CouldNotRemoveExpiredLease(leasePath, RemoveLeases(leasePath), ex);
            return false;
        }
    }

    /// <summary>
    /// Removes the owner files of leases that no longer exist, and the files of processes that are no longer running.
    /// </summary>
    /// <param name="directoryPath">The path of the storage directory.</param>
    internal static void RemoveOrphanedOwnerFiles(string directoryPath)
    {
        var directory = GetFullDirectory(directoryPath);

        // A process cannot be told to have exited if locks do not show that it is running
        if (!AreLocksEnforced(directory))
        {
            return;
        }

        ProcessFile? own;
        long changes;

        lock (ProcessFilesSync)
        {
            ProcessFiles.TryGetValue(directory, out own);
            changes = own?.Changes ?? 0;
        }

        var ownFiles = 0;
        var ownRemoved = 0;

        foreach (var info in new DirectoryInfo(directoryPath).EnumerateFiles())
        {
            var file = info.FullName;
            var fileName = info.Name;

            if (IsOwnerFile(info, out var leaseName, out var token))
            {
                var removed = RemoveOrphanedOwnerFile(
                    file,
                    Path.Combine(GetDirectory(file), leaseName),
                    token,
                    out var counted);

                if (counted)
                {
                    // The count of the process was changed by it, which is not a change to what was listed
                    ownRemoved++;
                }
                else if (!removed && own != null && string.Equals(token, own.Token, StringComparison.Ordinal))
                {
                    ownFiles++;
                }
            }
            else if (TryParseProcessFileName(fileName, out _))
            {
                RemoveExitedProcessFile(file);
            }
        }

        if (own == null)
        {
            return;
        }

        lock (ProcessFilesSync)
        {
            // The owner files of the process are removed by other processes when its leases expire, which it does not
            // see, so the number it has is corrected, unless it has since created or removed any, other than those
            // removed here, which may not have been listed, or may have been counted. The file that is locked is
            // released if it has none, as it would otherwise stop the directory being removed.
            if (ProcessFiles.TryGetValue(directory, out var current) &&
                ReferenceEquals(current, own) &&
                own.Changes == changes + ownRemoved)
            {
                // The path may refer to another directory than the one the leases were taken in, such as if it is a
                // link that has since been changed, in which case none of their owner files would be seen, so the lock
                // is kept for as long as any lease that was taken is still active
                if (ownFiles > 0 || !HasActiveLeases(own, DateTime.UtcNow))
                {
                    own.Leases = ownFiles;

                    if (ownFiles == 0)
                    {
                        ReleaseProcessFile(directory, own);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Stops locking the files that are kept locked for leases of this process that have all expired, which is
    /// known from the leases that it took, and so does not depend on the directories they were taken in, which may
    /// since have been replaced or removed.
    /// </summary>
    internal static void RetireExpiredLeases()
        => RetireExpiredLeases(DateTime.UtcNow);

    /// <summary>
    /// Stops locking the files that are kept locked for leases of this process that have all expired at the specified
    /// time.
    /// </summary>
    /// <remarks>
    /// Nothing is removed, as the directories may not be those that the leases were taken in. The leases and the files
    /// that record them are released and removed by the storage when it is read or maintained, which treats the
    /// process as no longer running as its file is no longer locked, which it no longer needs to be.
    /// </remarks>
    /// <param name="now">The time to retire the leases that have expired at.</param>
    internal static void RetireExpiredLeases(DateTime now)
    {
        lock (ProcessFilesSync)
        {
            foreach (var pair in ProcessFiles.ToList())
            {
                if (ExpireLeases(pair.Value, now))
                {
                    pair.Value.Stream.Dispose();
                    ProcessFiles.Remove(pair.Key);
                }
            }

            foreach (var replaced in ReplacedProcessFiles.ToList())
            {
                if (ExpireLeases(replaced, now))
                {
                    replaced.Stream.Dispose();
                    ReplacedProcessFiles.Remove(replaced);
                }
            }

            // Nothing is left to do once the process has no files that are locked
            if (ProcessFiles.Count == 0 && ReplacedProcessFiles.Count == 0)
            {
                retirementTimer?.Dispose();
                retirementTimer = null;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string GetUniqueFileName(string extension)
        => $"{FormatTimestamp(DateTime.UtcNow)}-{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}{extension}";

    /// <summary>
    /// Gets a path for a new file in the same directory as the specified file that is named the way temporary files are.
    /// </summary>
    /// <param name="filePath">The path of a file in the directory.</param>
    /// <param name="extension">The extension of the new file.</param>
    /// <returns>The path of the new file.</returns>
    internal static string GetUniqueFilePath(string filePath, string extension)
        => Path.Combine(Path.GetDirectoryName(filePath) ?? string.Empty, GetUniqueFileName(extension));

    /// <summary>
    /// Formats a timestamp for use in the name of a file created by <see cref="FileBlobProvider"/>.
    /// </summary>
    /// <param name="timestamp">The UTC timestamp to format.</param>
    /// <returns>The formatted timestamp.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string FormatTimestamp(DateTime timestamp)
        => timestamp.ToString(TimestampFormat, CultureInfo.InvariantCulture);

    /// <summary>
    /// Determines whether a file name is the name of a blob created by <see cref="FileBlobProvider"/>.
    /// </summary>
    /// <remarks>
    /// The storage directory can be shared with files that were not created by this component. Only files with the names
    /// this component gives its blobs (<c>{timestamp}-{guid}.blob</c>), and the temporary and lease files derived from them,
    /// may be removed or renamed when the storage is maintained.
    /// </remarks>
    /// <param name="fileName">The file name, without any directory.</param>
    /// <returns><see langword="true"/> if the file name is the name of a blob; otherwise <see langword="false"/>.</returns>
    internal static bool IsBlobFileName(string fileName)
    {
        if (!fileName.EndsWith(BlobExtension, StringComparison.Ordinal))
        {
            return false;
        }

        var name = fileName.Substring(0, fileName.Length - BlobExtension.Length);

#if NET11_0_OR_GREATER
        var dashIndex = name.LastIndexOf('-', StringComparison.Ordinal);
#else
        var dashIndex = name.LastIndexOf('-');
#endif

        // Guid.TryParseExact() ignores leading and trailing whitespace and accepts uppercase hexadecimal digits,
        // so the GUID is matched exactly against the lowercase format that GetUniqueFileName() uses instead.
        return dashIndex > 0
            && name.Length - dashIndex - 1 == GuidLength
            && IsLowercaseHexadecimal(name, dashIndex + 1)
            && IsTimestamp(name.Substring(0, dashIndex));
    }

    internal static string CreateSubdirectory(string path, bool checkPermissions, DirectoryOwnershipChecks? ownershipChecks = null)
    {
        try
        {
#if NET
            // The storage directory holds serialized telemetry that is later replayed by the exporter
            // with its own credentials. Restrict it to the current user so other local users cannot
            // read the stored telemetry or plant blobs that would be sent on the application's behalf.
            // The mode is applied atomically when the directory is created, and the permissions of a
            // directory that already exists (for example one an operator has deliberately configured
            // and shared) are left unchanged. The same applies to every directory in its path that does
            // not exist, as the names of the directories below the retry directory are derived from the
            // exporter's options. On Windows the created directory inherits the parent ACL.
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(path);
            }
            else
            {
                CreatePrivateDirectory(path, checkPermissions, ownershipChecks);

                // A directory that already exists may have been created by another user before the
                // application first started, so nothing is created in it until it has been verified,
                // and it is only used if no other user can change its contents.
                if (checkPermissions)
                {
                    EnsureDirectoryIsPrivate(path, ownershipChecks);
                }
                else
                {
                    PersistentStorageEventSource.Log.PersistentStorageWarning(
                        nameof(PersistentStorageHelper),
                        $"The permissions of directory {path} were not checked.");
                }
            }
#else
            Directory.CreateDirectory(path);
#endif
        }
        catch (Exception ex)
        {
            PersistentStorageEventSource.Log.PersistentStorageException(nameof(PersistentStorageHelper), $"Could not create directory {path}", ex);
            throw;
        }

        return path;
    }

    /// <summary>
    /// Verifies that a directory that was created by <see cref="CreateSubdirectory"/> can still be used, without creating it.
    /// </summary>
    /// <param name="path">The path of the directory.</param>
    /// <param name="checkPermissions">Whether the permissions of the directory are checked.</param>
    /// <param name="ownershipChecks">The inputs used to verify directory ownership, if provided.</param>
    /// <exception cref="UnauthorizedAccessException">The directory could be changed by another user.</exception>
    internal static void VerifyDirectory(string path, bool checkPermissions, DirectoryOwnershipChecks? ownershipChecks = null)
    {
#if NET
        if (checkPermissions && !OperatingSystem.IsWindows())
        {
            EnsureDirectoryIsPrivate(path, ownershipChecks);
        }
#endif
    }

#if NET
    /// <summary>
    /// Gets whether the user ID field of the header of the first entry of a tar archive holds a value.
    /// </summary>
    /// <param name="archive">The archive.</param>
    /// <returns><see langword="true"/> if the field holds a value; otherwise <see langword="false"/>.</returns>
    internal static bool IsUserIdRecorded(ReadOnlySpan<byte> archive)
    {
        long offset = 0;

        while (offset + TarBlockLength <= archive.Length)
        {
            var header = archive.Slice((int)offset, TarBlockLength);

            // The extended headers of the PAX format precede the header of the entry they apply to,
            // and are each followed by their data, which is padded to a whole number of blocks
            if (header[TarHeaderTypeFlagOffset] is not ((byte)'x' or (byte)'g'))
            {
                // The field holds the user ID as octal digits, and is left empty when the user ID is not recorded
                return header[TarHeaderUserIdOffset] is >= (byte)'0' and <= (byte)'7';
            }

            var size = ParseOctal(header.Slice(TarHeaderSizeOffset, TarHeaderSizeLength));

            offset += TarBlockLength + ((size + TarBlockLength - 1) / TarBlockLength * TarBlockLength);
        }

        return false;
    }

    /// <summary>
    /// Determines whether a user ID is also reported as the owner of file system entries that are owned by other users.
    /// </summary>
    /// <remarks>
    /// In a Linux user namespace, such as the one of a container that uses one, the owner of an entry is reported as the
    /// overflow user ID (65534 by default) if it is any user that is not mapped into the namespace, such as another user
    /// of the host that shares a volume with the container. A process that has that user ID cannot tell its own entries
    /// from those of such users by comparing user IDs.
    /// </remarks>
    /// <param name="userId">The user ID of the current user.</param>
    /// <param name="overflowUserId">The overflow user ID, if it could be determined.</param>
    /// <param name="userIdMap">The contents of the <c>uid_map</c> file of the process, if it could be read.</param>
    /// <returns>
    /// <see langword="true"/> if the user ID is, or might be, the overflow user ID and the user ID map might not map
    /// every user ID to itself; otherwise <see langword="false"/>.
    /// </returns>
    internal static bool IsUserIdAmbiguous(int userId, int? overflowUserId, string? userIdMap)
        => (overflowUserId is null || userId == overflowUserId) && (userIdMap is null || !IsIdentityUserIdMap(userIdMap));

    /// <summary>
    /// Determines whether the user ID map of a Linux user namespace maps every user ID to itself.
    /// </summary>
    /// <remarks>
    /// Only the initial user namespace has such a map. Any other map leaves out users, which are all reported as the
    /// overflow user ID.
    /// </remarks>
    /// <param name="map">The contents of the <c>uid_map</c> file of a process.</param>
    /// <returns><see langword="true"/> if every user ID is mapped to itself; otherwise <see langword="false"/>.</returns>
    internal static bool IsIdentityUserIdMap(string map)
    {
        // Each line is formatted as "{first ID in the namespace} {first ID outside the namespace} {count}"
        var values = map.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        return values.Length == 3 && values[0] == "0" && values[1] == "0" && values[2] == "4294967295";
    }

    /// <summary>
    /// Determines whether the current user can change the timestamps of a directory, which is only permitted to its owner.
    /// </summary>
    /// <remarks>
    /// The operating system decides that using the actual owner of the directory, and not the user ID that is reported
    /// for it. The time the directory was last accessed is set to the value it already has, so that the directory is
    /// otherwise left as it is. The permissions are not used, as setting them can change them, such as by clearing the
    /// set-group-ID bit of a directory that belongs to a group that the current user is not a member of.
    /// </remarks>
    /// <param name="path">The path of the directory, which must not be a symbolic link.</param>
    /// <returns><see langword="true"/> if the timestamps could be changed; otherwise <see langword="false"/>.</returns>
    internal static bool CanChangeTimestamps(string path)
    {
        try
        {
            Directory.SetLastAccessTimeUtc(path, Directory.GetLastAccessTimeUtc(path));
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Determines which user IDs are also reported as the owners of file system entries that are owned by other users.
    /// </summary>
    /// <remarks>
    /// Root is trusted unless its user ID is also the overflow user ID, which it is not by default. If the overflow user ID
    /// is not known, root is only treated as ambiguous if the user ID map is known to leave users out, as otherwise
    /// nothing is known about the user namespace (such as when the proc file system is not available) and every path would
    /// be rejected.
    /// </remarks>
    /// <param name="userId">The user ID of the current user.</param>
    /// <param name="overflowUserId">The overflow user ID, if it could be determined.</param>
    /// <param name="userIdMap">The contents of the <c>uid_map</c> file of the process, if it could be read.</param>
    /// <returns>The user IDs whose owners cannot be told apart by comparing user IDs.</returns>
    internal static OwnerVerificationFlags GetOwnerVerification(int userId, int? overflowUserId, string? userIdMap)
    {
        var result = OwnerVerificationFlags.None;

        if (IsUserIdAmbiguous(userId, overflowUserId, userIdMap))
        {
            result |= OwnerVerificationFlags.CurrentUser;
        }

        if (IsUserIdAmbiguous(RootUserId, overflowUserId, userIdMap) && (overflowUserId is not null || userIdMap is not null))
        {
            result |= OwnerVerificationFlags.Root;
        }

        return result;
    }

    /// <summary>
    /// Verifies that a file system entry that is in the path of a directory is owned by the current user or by root, and
    /// that it cannot be used to replace the directory.
    /// </summary>
    /// <param name="path">The path of the entry.</param>
    /// <param name="entry">The entry.</param>
    /// <param name="userId">The user ID of the current user.</param>
    /// <param name="verify">The user IDs that cannot be told apart from those of other users by comparing them.</param>
    /// <param name="ownershipChecks">The inputs used to verify directory ownership, if provided.</param>
    /// <exception cref="UnauthorizedAccessException">The entry could be changed by another user.</exception>
    internal static void VerifyAncestor(
        string path,
        PosixTarEntry entry,
        int userId,
        OwnerVerificationFlags verify,
        DirectoryOwnershipChecks? ownershipChecks = null)
    {
        // Root is trusted, unless its user ID is also reported for the users that are not mapped into a user namespace
        var isTrustedRoot = entry.Uid == RootUserId && !verify.HasFlag(OwnerVerificationFlags.Root);

        if (!isTrustedRoot && !IsOwnedByCurrentUser(path, entry, userId, verify.HasFlag(OwnerVerificationFlags.CurrentUser), ownershipChecks))
        {
            throw new UnauthorizedAccessException($"The path '{path}' is owned by another user.");
        }

        if (entry.EntryType == TarEntryType.SymbolicLink)
        {
            // The permissions of a symbolic link are not used, and only the owner of the directory that
            // contains it can replace it.
            return;
        }

        if (entry.EntryType != TarEntryType.Directory)
        {
            throw new IOException($"The path '{path}' is not a directory.");
        }

        // The sticky bit (such as on /tmp) does not make a directory safe to traverse. Another user can still replace
        // an entry they own in it, and the entry is read before its owner is known (see GetFileSystemEntry).
        if ((entry.Mode & GroupOrOtherWrite) != 0)
        {
            throw new UnauthorizedAccessException($"The directory '{path}' can be written to by other users.");
        }
    }

    /// <summary>
    /// Determines whether a file system entry is owned by the current user.
    /// </summary>
    /// <param name="path">The path of the entry.</param>
    /// <param name="entry">The entry.</param>
    /// <param name="userId">The user ID of the current user.</param>
    /// <param name="verifyOwner">
    /// Whether the user ID of the current user is also reported for other users (see <see cref="IsUserIdAmbiguous"/>),
    /// so that the current user must also be able to change the timestamps of the entry (see <see cref="CanChangeTimestamps"/>).
    /// </param>
    /// <param name="ownershipChecks">The inputs used to verify directory ownership, if provided.</param>
    /// <returns><see langword="true"/> if the entry is owned by the current user; otherwise <see langword="false"/>.</returns>
    internal static bool IsOwnedByCurrentUser(
        string path,
        PosixTarEntry entry,
        int userId,
        bool verifyOwner,
        DirectoryOwnershipChecks? ownershipChecks = null)
    {
        if (entry.Uid != userId)
        {
            return false;
        }

        // A symbolic link is not verified any further. Only the owner of the directory that contains it can replace it,
        // and that directory is verified before the link is, so it is not one that another user can change.
        return !verifyOwner
            || entry.EntryType == TarEntryType.SymbolicLink
            || (ownershipChecks is null ? CanChangeTimestamps(path) : ownershipChecks.CanChangeTimestamps(path));
    }
#endif

    internal static DateTime GetDateTimeFromBlobName(string filePath)
    {
        var fileName = GetFileNameWithoutExtension(filePath);

#if NET11_0_OR_GREATER
        var dashIndex = fileName.LastIndexOf('-', StringComparison.Ordinal);
#else
        var dashIndex = fileName.LastIndexOf('-');
#endif

        if (dashIndex == -1)
        {
            return DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);
        }

        var timestamp = fileName.Substring(0, dashIndex);

        return Parse(timestamp);
    }

    /// <summary>
    /// Gets when a blob was created.
    /// </summary>
    /// <remarks>
    /// The creation time is determined from the blob's name, unless the name contains a legacy timestamp, in which
    /// case the time that the blob was last written to is used instead.
    /// </remarks>
    /// <param name="filePath">The path of the blob.</param>
    /// <returns>The UTC time that the blob was created.</returns>
    internal static DateTime GetBlobCreationTime(string filePath)
        => GetLastWriteTimeIfLegacy(filePath, GetDateTimeFromBlobName(filePath));

    /// <summary>
    /// Removes any leases from the name of a blob.
    /// </summary>
    /// <param name="filePath">The path of the blob, which may be leased.</param>
    /// <returns>The path of the blob without any leases.</returns>
    internal static string RemoveLeases(string filePath)
    {
        var fileName = Path.GetFileName(filePath);
        var name = fileName;

        while (TryRemoveLease(name, out var withoutLease))
        {
            name = withoutLease;
        }

        if (string.Equals(name, fileName, StringComparison.Ordinal))
        {
            return filePath;
        }

        var directory = Path.GetDirectoryName(filePath);

        return string.IsNullOrEmpty(directory) ? name : Path.Combine(directory, name);
    }

    /// <summary>
    /// Gets the paths that a leased blob would have as each of its leases are released, from the last lease to the first.
    /// </summary>
    /// <param name="filePath">The path of the blob, which may be leased.</param>
    /// <returns>The paths of the blob with one or more of its leases removed, ending with its path without any leases.</returns>
    internal static List<string> GetReleasedPaths(string filePath)
    {
        var paths = new List<string>();
        var directory = Path.GetDirectoryName(filePath);
        var name = Path.GetFileName(filePath);

        while (TryRemoveLease(name, out var withoutLease))
        {
            name = withoutLease;
            paths.Add(string.IsNullOrEmpty(directory) ? name : Path.Combine(directory, name));
        }

        return paths;
    }

    internal static DateTime GetDateTimeFromLeaseName(string filePath)
    {
        var fileName = GetFileNameWithoutExtension(filePath);

        var startIndex =
#if NET11_0_OR_GREATER
            fileName.LastIndexOf('@', StringComparison.Ordinal)
#else
            fileName.LastIndexOf('@')
#endif
             + 1;

        var timestamp = fileName.Substring(startIndex);

        return Parse(timestamp);
    }

    private static DateTime GetDateTimeFromTemporaryFileName(string filePath)
    {
        // Temporary files are given a new name with the time they were created, but previous versions named them after
        // the blob ({blob}.tmp), or after its lease ({blob}@{timestamp}.lock.tmp) when a leased blob was written to. The
        // write to a leased blob may still be in progress while the lease is held, so those temporary files are timed
        // out relative to when the lease expires rather than when the blob was created.
        var fileName = GetFileNameWithoutExtension(filePath);

        var timestamp = fileName.EndsWith(LeaseExtension, StringComparison.Ordinal)
            ? GetDateTimeFromLeaseName(fileName)
            : GetDateTimeFromBlobName(fileName);

        return GetLastWriteTimeIfLegacy(filePath, timestamp);
    }

    private static DateTime GetLastWriteTimeIfLegacy(string filePath, DateTime timestamp)
    {
        // DateTime.MinValue indicates that the name does not contain a timestamp at all
        if (timestamp == DateTime.MinValue || !IsLegacyTimestamp(timestamp))
        {
            return timestamp;
        }

        try
        {
            return File.GetLastWriteTimeUtc(filePath);
        }
        catch (Exception)
        {
            return timestamp;
        }
    }

    private static bool IsLegacyTimestamp(DateTime timestamp)
        => IsFarPastTimestamp(timestamp) || IsFarFutureTimestamp(timestamp);

    private static bool IsFarPastTimestamp(DateTime timestamp)
    {
        var now = DateTime.UtcNow;
        return now.Ticks > MaximumPastTimestampOffset.Ticks && timestamp < now - MaximumPastTimestampOffset;
    }

    private static bool IsFarFutureTimestamp(DateTime timestamp)
    {
        var now = DateTime.UtcNow;
        return now < DateTime.MaxValue - MaximumFutureTimestampOffset && timestamp > now + MaximumFutureTimestampOffset;
    }

    private static bool IsTemporaryFileName(string fileName)
    {
        if (!fileName.EndsWith(TemporaryExtension, StringComparison.Ordinal))
        {
            return false;
        }

        var name = fileName.Substring(0, fileName.Length - TemporaryExtension.Length);

        return IsBlobFileName(name) || IsLeaseFileName(name);
    }

    private static bool IsLeaseFileName(string fileName)
    {
        // Lease files are named {blob}@{timestamp}.lock. Writing to a blob that is already leased with
        // a new lease appends a further lease to its name, such as {blob}@{timestamp}.lock@{timestamp}.lock,
        // so every lease is validated back to the name of the blob that the leases were derived from.
        var name = fileName;
        var leases = 0;

        while (TryRemoveLease(name, out var withoutLease))
        {
            name = withoutLease;
            leases++;
        }

        return leases > 0 && IsBlobFileName(name);
    }

    private static bool TryRemoveLease(string fileName, out string withoutLease)
    {
        withoutLease = fileName;

        if (!fileName.EndsWith(LeaseExtension, StringComparison.Ordinal))
        {
            return false;
        }

        var name = fileName.Substring(0, fileName.Length - LeaseExtension.Length);

#if NET11_0_OR_GREATER
        var atSignIndex = name.LastIndexOf('@', StringComparison.Ordinal);
#else
        var atSignIndex = name.LastIndexOf('@');
#endif

        if (atSignIndex <= 0 || !IsTimestamp(name.Substring(atSignIndex + 1)))
        {
            return false;
        }

        withoutLease = name.Substring(0, atSignIndex);
        return true;
    }

    private static bool IsLowercaseHexadecimal(string value, int startIndex)
    {
        for (var i = startIndex; i < value.Length; i++)
        {
            if (!char.IsAsciiHexDigitLower(value[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static string GetFileNameWithoutExtension(string filePath)
    {
        var fileName = Path.GetFileNameWithoutExtension(filePath);

#if !NETFRAMEWORK
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            // Non-Windows platforms will treat the entire path as the file name if it contains Windows
            // path separators, so we need to extract the file name manually from after the last \ character.
#if NET11_0_OR_GREATER
            var startIndex = fileName.LastIndexOf('\\', StringComparison.Ordinal);
#else
            var startIndex = fileName.LastIndexOf('\\');
#endif
            if (startIndex > -1)
            {
                fileName = fileName.Substring(startIndex + 1);
            }
        }
#endif

        return fileName;
    }

    private static bool TryParseTimestamp(string timestamp, out DateTime dateTime)
        => DateTime.TryParseExact(timestamp, TimestampFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dateTime);

    private static bool IsTimestamp(string timestamp)
        => TryParseTimestamp(timestamp, out _);

    private static DateTime Parse(string timestamp)
    {
        if (TryParseTimestamp(timestamp, out var dateTime))
        {
            return dateTime.ToUniversalTime();
        }

        // In case of failure, return DateTime.MinValue so that the lease file can be removed as expired
        return DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);
    }

    private static string GetDirectory(string path)
        => Path.GetDirectoryName(Path.GetFullPath(path))!;

    private static string GetFullDirectory(string directoryPath)
        => GetDirectory(Path.Combine(directoryPath, "x"));

    private static string GetOwnerPath(string leasePath, string token)
        => leasePath + "." + token + OwnerExtension;

    private static bool IsToken(string value)
        => value.Length == TokenLength && IsLowercaseHexadecimal(value, 0);

    private static bool IsThisMachine(string token)
        => token.StartsWith(MachineKey, StringComparison.Ordinal);

    private static string GetMachineKey()
    {
        string name;

        try
        {
            name = Environment.MachineName;
        }
        catch (InvalidOperationException)
        {
            name = string.Empty;
        }

        if (string.IsNullOrEmpty(name))
        {
            // Nothing is known that processes could have in common, so none is taken to be of the same machine as another
            return Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture).Remove(MachineKeyLength);
        }

        return GetMachineKey(name);
    }

    private static bool TryParseProcessFileName(string fileName, out string token)
    {
        token = string.Empty;

        if (!fileName.EndsWith(ProcessExtension, StringComparison.Ordinal))
        {
            return false;
        }

        var value = fileName.Substring(0, fileName.Length - ProcessExtension.Length);

        if (!IsToken(value))
        {
            return false;
        }

        token = value;
        return true;
    }

    private static bool TryParseOwnerFileName(string fileName, out string leaseName, out string token)
    {
        leaseName = string.Empty;
        token = string.Empty;

        if (!fileName.EndsWith(OwnerExtension, StringComparison.Ordinal))
        {
            return false;
        }

        // The name is that of the lease, then a dot, then the token of the process, then the extension
        var withoutExtension = fileName.Substring(0, fileName.Length - OwnerExtension.Length);
        var tokenStart = withoutExtension.Length - TokenLength;

        if (tokenStart < 2 || withoutExtension[tokenStart - 1] != '.')
        {
            return false;
        }

        var tokenValue = withoutExtension.Substring(tokenStart);
        var leaseValue = withoutExtension.Substring(0, tokenStart - 1);

        if (!IsToken(tokenValue) ||
            !leaseValue.EndsWith(LeaseExtension, StringComparison.Ordinal) ||
            !IsLeaseFileName(leaseValue))
        {
            return false;
        }

        leaseName = leaseValue;
        token = tokenValue;
        return true;
    }

    private static ProcessFile? GetProcessFile(string directory)
    {
        if (!AreLocksEnforced(directory))
        {
            return null;
        }

        if (ProcessFiles.TryGetValue(directory, out var existing))
        {
            if (IsLocked(existing.FilePath))
            {
                return existing;
            }

            // The file was removed, or replaced by another one, such as by the directory being replaced by a copy of it,
            // so the lock is no longer of any use for new leases as nothing that looks at the file would see that the
            // process is running. The path may now refer to another directory, so the lock is kept for as long as any
            // lease that was taken with it is active, as the directory it was taken in may still be in use.
            if (HasActiveLeases(existing, DateTime.UtcNow))
            {
                ReplacedProcessFiles.Add(existing);
                StartRetirementTimer();
            }
            else
            {
                existing.Stream.Dispose();
            }

            ProcessFiles.Remove(directory);
        }

        // The file could be removed as that of a process that has exited between it being created and locked, if the process
        // was suspended for long enough, which is not possible once it is locked, so it is checked for once it has been
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var token = CreateToken();
            var path = Path.Combine(directory, token + ProcessExtension);
            FileStream? stream = null;

            try
            {
                // The file is created, and not opened, so that an existing file or link is never used
                stream = OpenFile(path, FileMode.CreateNew, FileAccess.ReadWrite);

                if (!File.Exists(path))
                {
                    continue;
                }

                var created = new ProcessFile(token, path, stream);

                ProcessFiles.Add(directory, created);
                stream = null;

                StartRetirementTimer();

                return created;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                PersistentStorageEventSource.Log.PersistentStorageException(
                    nameof(PersistentStorageHelper),
                    $"Could not create the process file {path}",
                    ex);
                return null;
            }
            finally
            {
                stream?.Dispose();
            }
        }

        return null;
    }

    /// <summary>
    /// Determines whether a file that is locked cannot be opened by the process that locked it, which is not the case
    /// when locks are not supported by the file system, or have been turned off, so that a file that can be opened
    /// cannot be taken to mean that the process that created it has exited.
    /// </summary>
    /// <param name="directory">The path of the storage directory.</param>
    /// <returns><see langword="true"/> if locks are enforced; otherwise <see langword="false"/>.</returns>
    private static bool AreLocksEnforced(string directory)
    {
        lock (ProcessFilesSync)
        {
            if (LockSupport.TryGetValue(directory, out var enforced))
            {
                return enforced;
            }

            // The file is named so that it is removed as a temporary file if this process is terminated before it is
            var path = Path.Combine(directory, GetUniqueFileName(".blob.tmp"));
            var tested = false;
            FileStream? stream = null;

            try
            {
                stream = OpenFile(path, FileMode.CreateNew, FileAccess.ReadWrite);
                enforced = IsLocked(path);

                if (!enforced && !File.Exists(path))
                {
                    // The file was removed, such as by the storage being maintained, which does not show that files
                    // cannot be locked, so nothing is concluded, and it is tried again
                    return false;
                }

                if (enforced)
                {
                    // The file could have failed to be opened for another reason, such as there being no more files
                    // that can be opened, which it would not be possible to open another file for either
                    var control = Path.Combine(directory, GetUniqueFileName(".blob.tmp"));

                    try
                    {
                        using var other = OpenFile(control, FileMode.CreateNew, FileAccess.ReadWrite);
                    }
                    finally
                    {
                        TryDeleteFile(control);
                    }
                }

                tested = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Nothing can be said about a directory that cannot be written to, such as because it was removed or
                // the disk is full, so leases are left to expire for now, and it is tried again as that may not last
                return false;
            }
            finally
            {
                stream?.Dispose();
                TryDeleteFile(path);
            }

            if (!tested)
            {
                return false;
            }

            if (!enforced)
            {
                PersistentStorageEventSource.Log.PersistentStorageInformation(
                    nameof(PersistentStorageHelper),
                    $"Files cannot be locked in {directory}, so leases are only released when they expire");
            }

            LockSupport[directory] = enforced;

            return enforced;
        }
    }

    private static bool IsLocked(string path)
    {
        try
        {
            // The file can only be opened if it is not the one that is locked
            using var probe = OpenFile(path, FileMode.Open, FileAccess.ReadWrite);
            return false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static string? TryCreateOwnerFile(string leasePath)
    {
        if (!IsLeaseFileName(Path.GetFileName(leasePath)))
        {
            // Nothing could find the owner file of a lease that is not one that is created for a blob of the provider
            return null;
        }

        var directory = GetDirectory(leasePath);

        lock (ProcessFilesSync)
        {
            // The lease expires by time alone if its owner cannot be recorded
            var process = GetProcessFile(directory);

            if (process == null)
            {
                return null;
            }

            var ownerPath = GetOwnerPath(leasePath, process.Token);

            try
            {
                // The file is created, and not opened, so that an existing file or link is never written to
                using var stream = OpenFile(ownerPath, FileMode.CreateNew, FileAccess.Write);
            }
            catch (IOException) when (File.Exists(ownerPath) || Directory.Exists(ownerPath))
            {
                ReleaseUnusedProcessFile(directory, process);

                if (File.Exists(leasePath))
                {
                    // The lease is replaced by one with the same name, such as when a blob is written to again before the
                    // time has changed, so the owner file stays as it is, and is not removed if it cannot be replaced
                    return null;
                }

                // Something else is taking the lease, so it is left to do so, as the owner file would not be its own
                throw new IOException($"The lease '{leasePath}' is already being taken.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                PersistentStorageEventSource.Log.PersistentStorageException(
                    nameof(PersistentStorageHelper),
                    $"Could not create the owner file {ownerPath}",
                    ex);
                ReleaseUnusedProcessFile(directory, process);
                return null;
            }

            process.Leases++;
            process.Changes++;
            process.Deadlines[ownerPath] = GetDateTimeFromLeaseName(leasePath);

            return ownerPath;
        }
    }

    private static bool RemoveOwnerFile(string ownerPath)
    {
        lock (ProcessFilesSync)
        {
            // Only a file that is empty, as they are created, is one of them, and not another that is named like one
            var info = new FileInfo(ownerPath);

            if (!info.Exists || !IsEmpty(info))
            {
                return false;
            }

            TryDeleteFile(ownerPath);

            // The lease is still owned if the file could not be removed, as it is then removed when the storage is maintained
            if (File.Exists(ownerPath))
            {
                return false;
            }

            if (!TryParseOwnerFileName(Path.GetFileName(ownerPath), out _, out var token)
                || !ProcessFiles.TryGetValue(GetDirectory(ownerPath), out var process)
                || !string.Equals(process.Token, token, StringComparison.Ordinal))
            {
                return false;
            }

            // The file that is locked is no longer of any use once the last lease that it was for has gone, and
            // would otherwise stop the directory being removed, or be left behind, for each directory that is used
            process.Changes++;
            process.Deadlines.Remove(ownerPath);

            if (--process.Leases <= 0)
            {
                ReleaseProcessFile(GetDirectory(ownerPath), process);
            }

            return true;
        }
    }

    private static void ReleaseUnusedProcessFile(string directory, ProcessFile process)
    {
        // Nothing would otherwise close a file that was created for an owner file that could not be, which would
        // stop the directory being removed, as there is no owner file for the process that could be removed
        if (process.Leases <= 0)
        {
            ReleaseProcessFile(directory, process);
        }
    }

    private static void StartRetirementTimer()
    {
        // The files are no longer locked once the leases they are for expire even if the storage is no longer being
        // maintained, such as because it has been disposed, as they would otherwise stay locked for as long as the
        // process runs
        retirementTimer ??= new Timer(
            _ => RetireExpiredLeases(),
            null,
            ProcessFileGracePeriod,
            ProcessFileGracePeriod);
    }

    private static bool HasActiveLeases(ProcessFile process, DateTime now)
        => process.Deadlines.Values.Any(deadline => deadline > now);

    private static bool ExpireLeases(ProcessFile process, DateTime now)
    {
        var expired = process.Deadlines.Where(lease => lease.Value <= now).Select(lease => lease.Key).ToList();

        foreach (var ownerPath in expired)
        {
            process.Deadlines.Remove(ownerPath);
        }

        return !HasActiveLeases(process, now);
    }

    private static void ReleaseProcessFile(string directory, ProcessFile process)
    {
        process.Stream.Dispose();
        ProcessFiles.Remove(directory);
        TryDeleteFile(process.FilePath);
    }

    private static bool IsProcessFile(FileInfo file)
    {
        // The files are created empty, so anything else is not one, nor is a link to something else
        return !IsLink(file) && file.Length == 0;
    }

    private static bool IsLink(FileInfo file)
    {
#if NET
        // FileAttributes.ReparsePoint is not used, as it is also set for files that are not links,
        // such as OneDrive files
        return file.LinkTarget != null;
#else
        return (file.Attributes & FileAttributes.ReparsePoint) != 0;
#endif
    }

    private static HashSet<string> GetOwnerTokens(string leasePath)
    {
        var leaseName = Path.GetFileName(leasePath);
        var tokens = new HashSet<string>(StringComparer.Ordinal);

        var directory = new DirectoryInfo(GetDirectory(leasePath));

        foreach (var file in directory.EnumerateFiles(leaseName + ".*" + OwnerExtension))
        {
            if (IsOwnerFile(file, out var name, out var token) &&
                string.Equals(name, leaseName, StringComparison.Ordinal))
            {
                tokens.Add(token);
            }
        }

        return tokens;
    }

    private static bool IsEmpty(FileInfo file)
    {
        try
        {
            return file.Length == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The file was removed, such as by another process, since it was listed
            return false;
        }
    }

    private static bool IsOwnerFile(FileInfo file, out string leaseName, out string token)
    {
        // The files are created empty, so anything else is not one that was created for a lease
        if (TryParseOwnerFileName(file.Name, out leaseName, out token) && IsEmpty(file))
        {
            return true;
        }

        leaseName = string.Empty;
        token = string.Empty;
        return false;
    }

    private static void RemoveOwnerFiles(string leasePath, Dictionary<string, List<string>>? known)
    {
        var leaseName = Path.GetFileName(leasePath);

        if (!IsLeaseFileName(leaseName))
        {
            return;
        }

        if (known != null)
        {
            if (known.TryGetValue(leaseName, out var owners))
            {
                foreach (var owner in owners)
                {
                    RemoveOwnerFile(owner);
                }
            }

            return;
        }

        foreach (var file in Directory.EnumerateFiles(GetDirectory(leasePath), leaseName + ".*" + OwnerExtension))
        {
            if (TryParseOwnerFileName(Path.GetFileName(file), out var name, out _) &&
                string.Equals(name, leaseName, StringComparison.Ordinal))
            {
                RemoveOwnerFile(file);
            }
        }
    }

    private static FileStream OpenFile(string path, FileMode mode, FileAccess access)
    {
        // The files are not shared, which is what locks the file on Unix. Write access is also requested
        // for the file that is locked, as file systems that emulate locks only support them for writers.
#if NET
        var options = new FileStreamOptions
        {
            Access = access,
            Mode = mode,
            Share = FileShare.None,
        };

        if (!OperatingSystem.IsWindows() && mode == FileMode.CreateNew)
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        return new FileStream(path, options);
#else
        return new FileStream(path, mode, access, FileShare.None);
#endif
    }

    /// <summary>
    /// Runs an action if the processes that have tokens have exited.
    /// </summary>
    /// <remarks>
    /// The files of the processes stay locked while the action runs, if they still exist, so that nothing else can find
    /// that the processes have exited until it is done.
    /// </remarks>
    /// <param name="tokens">The tokens of the processes.</param>
    /// <param name="directory">The path of the storage directory.</param>
    /// <param name="action">The action to run, which returns whether it did what it is for.</param>
    /// <param name="running">The tokens of processes that have been found to be running, which is added to.</param>
    /// <returns>
    /// <see langword="true"/> if every process has exited and the action did what it is for;
    /// otherwise <see langword="false"/>.
    /// </returns>
    private static bool WhileExited(
        IEnumerable<string> tokens,
        string directory,
        Func<bool> action,
        HashSet<string>? running = null)
    {
        var processFiles = new List<FileStream>();

        try
        {
            foreach (var token in tokens)
            {
                if (running != null && running.Contains(token))
                {
                    // The process was found to be running already, which is not looked at again for each of its leases
                    return false;
                }

                if (!IsThisMachine(token))
                {
                    // Whether the process is running cannot be told, as locks are not necessarily seen by other machines
                    running?.Add(token);
                    return false;
                }

                var path = Path.Combine(directory, token + ProcessExtension);
                FileStream? processFile = null;

                try
                {
                    // Only a file that is found not to exist shows that the process has exited, and not one that could not be
                    // looked at, so the file is opened before it is looked at, which tells the two apart
                    processFile = OpenFile(path, FileMode.Open, FileAccess.ReadWrite);

                    if (processFile.Length != 0 || IsLink(new FileInfo(path)))
                    {
                        // The file is not one that was created by a process
                        running?.Add(token);
                        return false;
                    }

                    processFiles.Add(processFile);
                    processFile = null;
                }
                catch (FileNotFoundException)
                {
                    // The file is removed once its process has exited
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // The file is locked by the process that created it
                    running?.Add(token);
                    return false;
                }
                finally
                {
                    processFile?.Dispose();
                }
            }

            return action();
        }
        finally
        {
            foreach (var processFile in processFiles)
            {
                processFile.Dispose();
            }
        }
    }

    private static bool RemoveOrphanedOwnerFile(
        string ownerPath,
        string leasePath,
        string token,
        out bool counted,
        HashSet<string>? running = null)
    {
        counted = false;

        if (File.Exists(leasePath))
        {
            return false;
        }

        // The lease could be about to be published, which does not take long, so the file is only in use for a short
        // while after it is created. Once it has been there for longer, it is of no use whether or not its process is
        // still running, and would otherwise stay for as long as it does if it could not be removed when it was no
        // longer needed, such as because it was in use at the time.
        if (File.GetLastWriteTimeUtc(ownerPath) < DateTime.UtcNow - ProcessFileGracePeriod)
        {
            counted = RemoveOwnerFile(ownerPath);
            return !File.Exists(ownerPath);
        }

        // A process that has exited cannot publish a lease, but could have done so just before, so the lease is checked for again
        var removed = false;

        var gone = WhileExited(
            [token],
            GetDirectory(ownerPath),
            () =>
            {
                if (File.Exists(leasePath))
                {
                    return false;
                }

                removed = RemoveOwnerFile(ownerPath);

                return true;
            },
            running);

        counted = removed;
        return gone;
    }

    private static void RemoveExitedProcessFile(string processPath, HashSet<string>? referenced = null)
    {
        if (!TryParseProcessFileName(Path.GetFileName(processPath), out var token))
        {
            return;
        }

        var info = new FileInfo(processPath);
        var period = ProcessFileGracePeriod;

        if (!IsThisMachine(token))
        {
            // Whether the process of another machine is running cannot be told, as locks are not necessarily seen by
            // this machine, so its file is only removed once nothing refers to it, and for much longer than it takes
            // to take a lease. It is also only removed if it can be locked, as a lock that is seen shows it is in use.
            if (referenced == null || referenced.Contains(token))
            {
                return;
            }

            period = ForeignProcessFilePeriod;
        }

        // A file that was only just created may not be locked yet, so is left until it is certain that it is not in use
        if (!info.Exists || !IsProcessFile(info) || info.LastWriteTimeUtc > DateTime.UtcNow - period)
        {
            return;
        }

        var exited = false;
        FileStream? processFile = null;

        try
        {
            // The file can only be opened if the process that created it has exited
            processFile = OpenFile(processPath, FileMode.Open, FileAccess.ReadWrite);
            exited = true;

            if (Path.DirectorySeparatorChar != '\\')
            {
                // The file is removed while it is locked, so that a process that is only just starting cannot lock it
                // between the lock being released and the file being removed, which would leave it with a file that is
                // not there. An open file cannot be removed on Windows, where such a process cannot lock the file
                // before it is created.
                TryDeleteFile(processPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The file is locked by the process that created it
        }
        finally
        {
            processFile?.Dispose();
        }

        if (exited && File.Exists(processPath))
        {
            // The leases of the process are also released if the file does not exist, so nothing depends on it
            TryDeleteFile(processPath);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It is removed when the storage is maintained if it is still in use now
        }
    }

#if NET
    /// <summary>
    /// Creates a directory, and every directory in its path that does not exist, accessible to the current user only.
    /// </summary>
    /// <remarks>
    /// <see cref="Directory.CreateDirectory(string, UnixFileMode)"/> only applies the mode to the last directory of the
    /// path, and creates any missing parent directories with the default permissions, which leave them accessible to
    /// whichever other users the umask of the process allows. Each directory that does not exist is therefore created
    /// on its own, starting with the first one that is missing. The permissions of directories that already exist are
    /// left unchanged.<para/> The part of the path that already exists may contain directories or symbolic links that
    /// were created by another user. When the permissions are checked, each directory is therefore only created once
    /// the directory it is created in has been verified in the same way as the path of the storage directory, so that
    /// nothing is created in, or through a symbolic link in, a directory that another user could change. Another user
    /// that creates one of the directories first is detected when the next one is verified.
    /// </remarks>
    /// <param name="path">The path of the directory.</param>
    /// <param name="checkPermissions">Whether the directory each directory is created in is verified first.</param>
    /// <param name="ownershipChecks">The inputs used to verify directory ownership, if provided.</param>
    /// <exception cref="UnauthorizedAccessException">A directory could be changed by another user.</exception>
    [UnsupportedOSPlatform("windows")]
    private static void CreatePrivateDirectory(string path, bool checkPermissions, DirectoryOwnershipChecks? ownershipChecks)
    {
        var missing = new Stack<string>();

        // The path is normalized the same way that the file system APIs normalize it before they use it
        var existing = Path.GetFullPath(path);

        // When the permissions are checked, a symbolic link that cannot be followed is not missing, as nothing can be
        // created in its place. It is left to be refused when the path that contains it is verified. Otherwise, it is
        // left to be refused when it is created, as Directory.CreateDirectory() does for a path that cannot be created.
        while (!Directory.Exists(existing)
            && (!checkPermissions || new DirectoryInfo(existing).LinkTarget == null)
            && Path.GetDirectoryName(existing) is { Length: > 0 } parent)
        {
            missing.Push(existing);
            existing = parent;
        }

        if (missing.Count == 0)
        {
            return;
        }

        var userId = checkPermissions ? GetCurrentUserId() : RootUserId;
        var verify = checkPermissions ? ReadOwnerVerification(userId, ownershipChecks) : OwnerVerificationFlags.None;

        foreach (var directory in missing)
        {
            if (checkPermissions)
            {
                var links = 0;

                ResolveDirectory(Path.GetDirectoryName(directory)!, userId, verify, ownershipChecks, ref links);
            }

            Directory.CreateDirectory(directory, OwnerOnly);
        }
    }

    /// <summary>
    /// Ensures that no user other than the current user (or root) can change the contents of a directory.
    /// </summary>
    /// <remarks>
    /// Every blob in the storage directory is sent with the exporter's credentials, and blobs cannot authenticate
    /// themselves, so the directory has to be the boundary. It must be owned by the current user and must not be
    /// writable by other users. Every directory and symbolic link that is traversed to reach it must also be owned by
    /// the current user or root, and must not be writable by other users, so that no other user can replace the
    /// directory, or any directory it is in, after it has been verified, or replace any of them while it is being
    /// read.<para/> Owners are compared by user ID, which is not enough to identify the current user where the user ID
    /// of the current user is also reported for the owners that are not mapped into a Linux user namespace (see
    /// <see cref="IsUserIdAmbiguous"/>). There, the current user must also be able to do something to each directory
    /// that only its owner is permitted to do (see <see cref="CanChangeTimestamps"/>).
    /// </remarks>
    /// <param name="path">The path of the directory.</param>
    /// <param name="ownershipChecks">The inputs used to verify directory ownership, if provided.</param>
    /// <exception cref="UnauthorizedAccessException">The directory could be changed by another user.</exception>
    private static void EnsureDirectoryIsPrivate(string path, DirectoryOwnershipChecks? ownershipChecks)
    {
        var userId = GetCurrentUserId();
        var verify = ReadOwnerVerification(userId, ownershipChecks);
        var links = 0;

        // The path is normalized the same way that the file system APIs normalize it before they use it
        var directory = ResolveDirectory(Path.GetFullPath(path), userId, verify, ownershipChecks, ref links);
        var entry = GetFileSystemEntry(directory);

        if (!IsOwnedByCurrentUser(directory, entry, userId, verify.HasFlag(OwnerVerificationFlags.CurrentUser), ownershipChecks))
        {
            throw new UnauthorizedAccessException($"The directory '{path}' is not owned by the current user.");
        }

        if ((entry.Mode & GroupOrOtherWrite) != 0)
        {
            throw new UnauthorizedAccessException($"The directory '{path}' can be written to by other users.");
        }
    }

    private static string ResolveDirectory(
        string path,
        int userId,
        OwnerVerificationFlags verify,
        DirectoryOwnershipChecks? ownershipChecks,
        ref int links)
    {
        var current = Path.GetPathRoot(path)!;

        VerifyAncestor(current, GetFileSystemEntry(current), userId, verify, ownershipChecks);

        foreach (var name in path.Substring(current.Length).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            if (name == ".")
            {
                continue;
            }

            if (name == "..")
            {
                // Only the target of a symbolic link can still contain '..', which the operating system resolves relative to
                // the directory it has resolved so far. The current directory has no symbolic links in its path, so its
                // parent is the directory that '..' refers to.
                current = Path.GetDirectoryName(current) ?? current;
                continue;
            }

            var candidate = Path.Combine(current, name);
            var entry = GetFileSystemEntry(candidate);

            VerifyAncestor(candidate, entry, userId, verify, ownershipChecks);

            if (entry.EntryType == TarEntryType.SymbolicLink)
            {
                if (++links > MaximumSymbolicLinks)
                {
                    throw new IOException($"Too many levels of symbolic links were found resolving '{path}'.");
                }

                // The target of the link is verified instead of the link, so it must be the path the operating system
                // resolves the link to, which it is not if it could not be decoded
                if (entry.LinkName.Contains(ReplacementCharacter, StringComparison.Ordinal))
                {
                    throw new IOException($"The target of the symbolic link '{candidate}' could not be read.");
                }

                // A relative link target is relative to the directory that contains the link
                current = ResolveDirectory(Path.Combine(current, entry.LinkName), userId, verify, ownershipChecks, ref links);
            }
            else
            {
                current = candidate;
            }
        }

        return current;
    }

    private static OwnerVerificationFlags ReadOwnerVerification(int userId, DirectoryOwnershipChecks? ownershipChecks)
    {
        if (!OperatingSystem.IsLinux())
        {
            return OwnerVerificationFlags.None;
        }

        var readProcFile = ownershipChecks?.ReadProcFile ?? File.ReadAllText;
        int? overflowUserId = null;

        try
        {
            // A user ID is unsigned, and is held the same way as the owner of an entry (see GetFileSystemEntry)
            if (uint.TryParse(readProcFile("/proc/sys/kernel/overflowuid").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value))
            {
                overflowUserId = unchecked((int)value);
            }
        }
        catch (Exception)
        {
            // The proc file system is not available
        }

        // Only the overflow user ID, which is not known if it is not found, can be ambiguous, so nothing else needs to be read
        if (overflowUserId is not null && userId != overflowUserId && overflowUserId != RootUserId)
        {
            return OwnerVerificationFlags.None;
        }

        string? userIdMap = null;

        try
        {
            userIdMap = readProcFile("/proc/self/uid_map");
        }
        catch (Exception)
        {
            // The proc file system is not available, so users that are not mapped cannot be ruled out
        }

        return GetOwnerVerification(userId, overflowUserId, userIdMap);
    }

    private static int GetCurrentUserId()
    {
        if (Environment.IsPrivilegedProcess)
        {
            return RootUserId;
        }

        // .NET has no API that returns the user ID of the process. On Linux, it is read from the process' status.
        if (TryGetUserIdFromProcFileSystem(out var userId))
        {
            return userId;
        }

        // Otherwise, a directory is created for the purpose and its owner is used. The directory is created with a unique
        // name in the current user's temporary directory, so no other user can replace it before its owner is read.
        var directory = Directory.CreateTempSubdirectory("otel-");

        try
        {
            return GetFileSystemEntry(directory.FullName).Uid;
        }
        finally
        {
            directory.Delete();
        }
    }

    private static bool TryGetUserIdFromProcFileSystem(out int userId)
    {
        userId = default;

        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        try
        {
            // The line is formatted as "Uid:\t{real}\t{effective}\t{saved}\t{file system}"
            foreach (var line in File.ReadLines("/proc/self/status"))
            {
                if (line.StartsWith("Uid:", StringComparison.Ordinal))
                {
                    var values = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

                    // A user ID is unsigned, and is held the same way as the owner of an entry (see GetFileSystemEntry)
                    if (values.Length > 2
                        && uint.TryParse(values[2], NumberStyles.None, CultureInfo.InvariantCulture, out var value))
                    {
                        userId = unchecked((int)value);
                        return true;
                    }

                    return false;
                }
            }
        }
        catch (Exception)
        {
            // The proc file system is not available
        }

        return false;
    }

    private static PosixTarEntry GetFileSystemEntry(string path)
    {
        // Only directories and symbolic links are expected, so the entry is not read if it is anything else. Otherwise,
        // the contents of a regular file would be copied into the archive below.
        var attributes = File.GetAttributes(path);

        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0)
        {
            throw new IOException($"The path '{path}' is not a directory.");
        }

        // .NET has no API that returns the owner of a file system entry, but tar archives record the owner, permissions
        // and type of each entry they contain, and TarWriter reads them from the file system without following symbolic
        // links. The entry is written to an in-memory archive and then read back. The PAX format is used so that user IDs
        // which do not fit in the header can be represented. The path could be replaced by a regular file after its
        // attributes were read above, whose contents would then be copied into the archive, so the size of the archive is
        // bounded. An entry for a directory or a symbolic link is a few kilobytes at most (the target of a link can be up
        // to 4 KiB long). The path could also be replaced by something which blocks when it is opened, such as a named
        // pipe, which is why no entry is read in a directory that other users can write to (see VerifyAncestor).
        using var stream = new BoundedMemoryStream(MaximumEntryArchiveLength);

        using (var writer = new TarWriter(stream, TarEntryFormat.Pax, leaveOpen: true))
        {
            writer.WriteEntry(path, entryName: "entry");
        }

        stream.Position = 0;

        using var reader = new TarReader(stream);

        var entry = reader.GetNextEntry() as PosixTarEntry
            ?? throw new IOException($"The owner of '{path}' could not be determined.");

        // Some versions of .NET do not record a user ID of 2^31 or more in the archive at all, which is then read back as
        // the user ID of root. The owner of an entry is held as a signed integer, so such a user ID is held as a negative
        // number, which is only ever compared for equality.
        if (entry.Uid == RootUserId && !IsUserIdRecorded(stream.GetBuffer().AsSpan(0, (int)stream.Length)))
        {
            throw new IOException($"The owner of '{path}' could not be determined.");
        }

        return entry;
    }

    private static long ParseOctal(ReadOnlySpan<byte> field)
    {
        long value = 0;

        foreach (var digit in field)
        {
            if (digit is < (byte)'0' or > (byte)'7')
            {
                break;
            }

            value = (value * 8) + (digit - '0');
        }

        return value;
    }
#endif

    internal sealed class DirectoryOwnershipChecks(Func<string, string> readProcFile, Func<string, bool> canChangeTimestamps)
    {
        internal Func<string, string> ReadProcFile { get; } = readProcFile;

        internal Func<string, bool> CanChangeTimestamps { get; } = canChangeTimestamps;
    }

    private sealed class ProcessFile(string token, string path, FileStream stream)
    {
        public string Token { get; } = token;

        public string FilePath { get; } = path;

        public FileStream Stream { get; } = stream;

        /// <summary>
        /// Gets or sets the number of owner files that the process has created in the directory that still exist.
        /// Access is synchronized using <see cref="ProcessFilesSync"/>.
        /// </summary>
        public int Leases { get; set; }

        /// <summary>
        /// Gets or sets the number of times that the process has created or removed an owner file in the directory.
        /// Access is synchronized using <see cref="ProcessFilesSync"/>.
        /// </summary>
        public long Changes { get; set; }

        /// <summary>
        /// Gets the time that each lease that the process has taken expires, by the path of its owner file, which is
        /// known without looking at the directory, whose path may since have come to refer to another one.
        /// Access is synchronized using <see cref="ProcessFilesSync"/>.
        /// </summary>
        public Dictionary<string, DateTime> Deadlines { get; } = new(StringComparer.Ordinal);
    }
}

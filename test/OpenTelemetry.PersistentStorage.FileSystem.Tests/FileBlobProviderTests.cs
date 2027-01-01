// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using System.Text;
#if NET
using System.Formats.Tar;
using System.Globalization;
using System.Runtime.Versioning;
#endif
using OpenTelemetry.Tests;

namespace OpenTelemetry.PersistentStorage.FileSystem.Tests;

public class FileBlobProviderTests
{
#if NET
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

#endif
    [Fact]
    public void FileBlobProvider_CreatesSubDirectory()
    {
        using var temp = new StorageDirectory();
        var testDirectory = new DirectoryInfo(Path.Combine(temp.Path, "storage"));

        using var blobProvider = new FileBlobProvider(testDirectory.FullName);

        Assert.Equal(testDirectory.FullName, blobProvider.DirectoryPath);
        Assert.True(Directory.Exists(testDirectory.FullName));
    }

    [Fact]
    public void FileBlobProvider_E2E_Test()
    {
        using var temp = new StorageDirectory();
        var testDirectory = new DirectoryInfo(Path.Combine(temp.Path, "storage"));
        using var blobProvider = new FileBlobProvider(testDirectory.FullName);

        var data = Encoding.UTF8.GetBytes("Hello, World!");

        // Create blob.
        Assert.True(blobProvider.TryCreateBlob(data.AsSpan(), out var blob1));

        // Get blob.
        Assert.True(blobProvider.TryGetBlob(out var blob2));

        Assert.Single(blobProvider.GetBlobs());

        // Verify file name from both create blob and get blob are same.
        Assert.Equal(((FileBlob)blob1).FullPath, ((FileBlob)blob2).FullPath);

        // Validate if content in the blob is same as buffer data passed to create blob.
        Assert.True(blob1.TryRead(out var blobContent));
        Assert.Equal(data, blobContent);
    }

    [Fact]
    public void FileBlobProvider_CreateBlobReturnsNullIfBlobProviderIsFull()
    {
        using var temp = new StorageDirectory();
        var testDirectory = new DirectoryInfo(Path.Combine(temp.Path, "storage"));
        using var blobProvider = new FileBlobProvider(testDirectory.FullName, 100);

        // write a file to fill up the configured max space.
        Assert.True(blobProvider.TryCreateBlob(new byte[100].AsSpan(), out _));

        var data = Encoding.UTF8.GetBytes("Hello, World!");

        Assert.False(blobProvider.TryCreateBlob(data.AsSpan(), out var blob));
        Assert.Null(blob);
    }

    [Fact]
    [Obsolete("Validates obsolete byte[] overload compatibility.")]
    public void FileBlobProvider_CreateBlobReturnsFalseForNullByteArray()
    {
        using var temp = new StorageDirectory();
        var testDirectory = new DirectoryInfo(Path.Combine(temp.Path, "storage"));
        using var blobProvider = new FileBlobProvider(testDirectory.FullName);
        byte[] buffer = null!;

        Assert.False(blobProvider.TryCreateBlob(buffer, out var blob));
        Assert.False(blobProvider.TryCreateBlob(buffer, 1000, out var leasedBlob));

        Assert.Null(blob);
        Assert.Null(leasedBlob);
        Assert.Empty(Directory.EnumerateFiles(blobProvider.DirectoryPath));
    }

    [Fact]
    public void FileBlobProvider_TestRetentionPeriod()
    {
        using var temp = new StorageDirectory();
        var testDirectory = new DirectoryInfo(Path.Combine(temp.Path, "storage"));
        long maxSizeInBytes = 100000;
        var maintenancePeriodInMilliseconds = 3000;
        var retentionPeriodInMilliseconds = 1000;
        var writeTimeOutInMilliseconds = 1000;
        using var blobProvider = new FileBlobProvider(
            testDirectory.FullName,
            maxSizeInBytes,
            maintenancePeriodInMilliseconds,
            retentionPeriodInMilliseconds,
            writeTimeOutInMilliseconds);

        var data = Encoding.UTF8.GetBytes("Hello, World!");
        Assert.True(blobProvider.TryCreateBlob(data.AsSpan(), out var blob));

        // Wait for retention deadline to expire
        Thread.Sleep(2000);
        var retentionDeadline = DateTime.UtcNow - TimeSpan.FromMilliseconds(retentionPeriodInMilliseconds);
        PersistentStorageHelper.RemoveExpiredBlob(retentionDeadline, ((FileBlob)blob).FullPath);

        // Blob will be deleted as retention period is 1 sec
        Assert.False(File.Exists(((FileBlob)blob).FullPath));
    }

    [Fact]
    public void FileBlobProvider_TestWriteTimeoutPeriod()
    {
        using var temp = new StorageDirectory();
        var testDirectory = new DirectoryInfo(Path.Combine(temp.Path, "storage"));
        long maxSizeInBytes = 100000;
        var maintenancePeriodInMilliseconds = 3000;
        var retentionPeriodInMilliseconds = 2000;
        var writeTimeOutInMilliseconds = 1000;
        using var blobProvider = new FileBlobProvider(
            testDirectory.FullName,
            maxSizeInBytes,
            maintenancePeriodInMilliseconds,
            retentionPeriodInMilliseconds,
            writeTimeOutInMilliseconds);

        var data = Encoding.UTF8.GetBytes("Hello, World!");

        Assert.True(blobProvider.TryCreateBlob(data.AsSpan(), out var blob));

        // Mock write
        File.Move(((FileBlob)blob).FullPath, ((FileBlob)blob).FullPath + ".tmp");

        // validate file moved successfully
        Assert.True(File.Exists(((FileBlob)blob).FullPath + ".tmp"));

        // wait for timeout period
        Thread.Sleep(2000);
        var timeoutDeadline = DateTime.UtcNow - TimeSpan.FromMilliseconds(writeTimeOutInMilliseconds);
        PersistentStorageHelper.RemoveTimedOutTmpFiles(timeoutDeadline, ((FileBlob)blob).FullPath + ".tmp");

        // tmp file will be deleted as write timeout period is 1 sec
        Assert.False(File.Exists(((FileBlob)blob).FullPath + ".tmp"));
        Assert.False(File.Exists(((FileBlob)blob).FullPath));
    }

    [Fact]
    public void FileBlobProviderTests_TestLeaseExpiration()
    {
        using var temp = new StorageDirectory();
        var testDirectory = new DirectoryInfo(Path.Combine(temp.Path, "storage"));
        long maxSizeInBytes = 100000;
        var maintenancePeriodInMilliseconds = 3000;
        var retentionPeriodInMilliseconds = 2000;
        var writeTimeOutInMilliseconds = 1000;
        using var blobProvider = new FileBlobProvider(
            testDirectory.FullName,
            maxSizeInBytes,
            maintenancePeriodInMilliseconds,
            retentionPeriodInMilliseconds,
            writeTimeOutInMilliseconds);

        var data = Encoding.UTF8.GetBytes("Hello, World!");

        Assert.True(blobProvider.TryCreateBlob(data.AsSpan(), out var blob));
        var blobPath = ((FileBlob)blob).FullPath;

        blob.TryLease(1000);
        var leasePath = ((FileBlob)blob).FullPath;
        Assert.True(File.Exists(leasePath));

        // Wait for lease to expire
        Thread.Sleep(2000);
        PersistentStorageHelper.RemoveExpiredLease(DateTime.UtcNow, leasePath);

        // File name will be change to .blob
        Assert.True(File.Exists(blobPath));
        Assert.False(File.Exists(leasePath));
    }

    [Fact]
    public void TryCreateBlob_WhenWriteExceedsEmptyStorageLimit_RejectsWithoutPersisting()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path, maxSizeInBytes: 3);

        Assert.False(provider.TryCreateBlob(new byte[4].AsSpan(), out var blob));
        Assert.Null(blob);
        Assert.Empty(Directory.EnumerateFiles(temp.Path, "*.blob"));
    }

    [Fact]
    public void TryCreateBlob_WhenWriteWouldExceedExistingStorage_RejectsWithoutPersisting()
    {
        using var temp = new StorageDirectory();

        File.WriteAllBytes(Path.Combine(temp.Path, "existing.bin"), new byte[3]);
        using var provider = new FileBlobProvider(temp.Path, maxSizeInBytes: 5);

        Assert.False(provider.TryCreateBlob(new byte[3].AsSpan(), out var blob));
        Assert.Null(blob);
        Assert.Empty(Directory.EnumerateFiles(temp.Path, "*.blob"));
    }

    [Fact]
    public void TryCreateBlob_WhenWriteExactlyFillsStorageLimit_Accepts()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path, maxSizeInBytes: 4);

        Assert.True(provider.TryCreateBlob(new byte[4].AsSpan(), out var blob));
        Assert.NotNull(blob);
        Assert.Single(Directory.EnumerateFiles(temp.Path, "*.blob"));
        Assert.True(blob.TryDelete());
    }

    [Fact]
    public void TryCreateBlob_IgnoresFilesInSubdirectoriesForStorageLimit()
    {
        using var temp = new StorageDirectory();

        var nested = Path.Combine(temp.Path, "nested");
        Directory.CreateDirectory(nested);
        File.WriteAllBytes(Path.Combine(nested, "large.bin"), new byte[1024]);

        using var provider = new FileBlobProvider(temp.Path, maxSizeInBytes: 4);

        Assert.True(provider.TryCreateBlob(new byte[4].AsSpan(), out var blob));
        Assert.NotNull(blob);
        Assert.Single(Directory.EnumerateFiles(temp.Path, "*.blob"));
        Assert.True(blob.TryDelete());
    }

    [Fact]
    public async Task MaintenanceEvent_DoesNotRemoveFilesItDidNotCreate()
    {
        using var temp = new StorageDirectory();

        var foreignBlob = PersistentStorageHelperTests.CreateFile(temp.Path, "someones-database.blob");
        var expiredBlob = PersistentStorageHelperTests.CreateFile(
            temp.Path,
            PersistentStorageHelperTests.BlobName(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)));

        using var provider = new FileBlobProvider(
            temp.Path,
            maintenancePeriodInMilliseconds: 100,
            retentionPeriodInMilliseconds: PersistentStorageHelperTests.DefaultRetentionMilliseconds,
            writeTimeoutInMilliseconds: (int)PersistentStorageHelperTests.DefaultWriteTimeoutMilliseconds);

        // The removal of the provider's own expired blob shows that the maintenance timer has run.
        var timeout = TimeSpan.FromSeconds(30);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        while (File.Exists(expiredBlob) && stopwatch.Elapsed < timeout)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        Assert.False(File.Exists(expiredBlob), "The maintenance timer did not run.");
        Assert.True(File.Exists(foreignBlob), "The maintenance timer removed a file it did not create.");
    }

    [Fact]
    public void GetBlobs_DoesNotReturnFilesItDidNotCreate()
    {
        using var temp = new StorageDirectory();

        var timestamp = PersistentStorageHelperTests.FormatTimestamp(DateTime.UtcNow);

        PersistentStorageHelperTests.CreateFile(temp.Path, $"{timestamp}-report.blob");
        PersistentStorageHelperTests.CreateFile(temp.Path, $"{timestamp}-0123456789ABCDEF0123456789ABCDEF.blob");
        PersistentStorageHelperTests.CreateFile(temp.Path, $"{timestamp}- 0123456789abcdef0123456789abcdef.blob");
        PersistentStorageHelperTests.CreateFile(temp.Path, $"{timestamp}-00112233445566778899aabbccddeeff.BLOB");

        var ownBlob = PersistentStorageHelperTests.CreateFile(temp.Path, $"{timestamp}-fedcba9876543210fedcba9876543210.blob");

        using var provider = new FileBlobProvider(temp.Path);

        var blob = Assert.Single(provider.GetBlobs());
        Assert.Equal(ownBlob, ((FileBlob)blob).FullPath);
    }

    [Fact]
    public void GetBlobs_DoesNotReturnFilesWithDifferentlyCasedExtensionItDidNotCreate()
    {
        // On Windows, enumerating *.blob also matches files with differently cased extensions
        using var temp = new StorageDirectory();

        PersistentStorageHelperTests.CreateFile(temp.Path, $"{PersistentStorageHelperTests.FormatTimestamp(DateTime.UtcNow)}-0123456789abcdef0123456789abcdef.BLOB");

        using var provider = new FileBlobProvider(temp.Path);

        Assert.Empty(provider.GetBlobs());
    }

    [Fact]
    public void TryCreateBlob_WithLease_UsesInvariantCalendar()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        using (CultureSwitcher.UseCulture("th-TH"))
        {
            var before = DateTime.UtcNow;
            Assert.True(provider.TryCreateBlob([1, 2, 3], 60_000, out var blob));
            var after = DateTime.UtcNow;

            var leasePath = ((FileBlob)blob).FullPath;
            Assert.InRange(PersistentStorageHelper.GetDateTimeFromLeaseName(leasePath), before.AddMinutes(1), after.AddMinutes(1));

            before = DateTime.UtcNow;
            Assert.True(blob.TryLease(120_000));
            after = DateTime.UtcNow;

            leasePath = ((FileBlob)blob).FullPath;
            Assert.InRange(PersistentStorageHelper.GetDateTimeFromLeaseName(leasePath), before.AddMinutes(2), after.AddMinutes(2));

            // The lease is recognized as one created by the exporter, so is released once expired.
            Assert.True(PersistentStorageHelper.RemoveExpiredLease(DateTime.UtcNow.AddHours(1), leasePath));
        }
    }

    [Fact]
    public void TryWrite_LeasedBlobWithLease_ReplacesLease()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], 60_000, out var blob));
        var leasePath = ((FileBlob)blob).FullPath;

#if NET11_0_OR_GREATER
        var index = leasePath.LastIndexOf('@', StringComparison.Ordinal);
#else
        var index = leasePath.LastIndexOf('@');
#endif

        var blobPath = leasePath.Substring(0, index);

        Assert.True(blob.TryWrite([4, 5, 6], 60_000));
        var newLeasePath = ((FileBlob)blob).FullPath;

        // The blob is leased again from its original name, rather than the previous lease being extended,
        // and the previous lease is replaced rather than left alongside the newly written blob.
        Assert.StartsWith(blobPath + "@", newLeasePath, StringComparison.Ordinal);
        Assert.DoesNotContain(".lock@", newLeasePath, StringComparison.Ordinal);
        Assert.Equal([newLeasePath], GetFilesWithoutOwners(temp.Path));
        Assert.Equal([4, 5, 6], File.ReadAllBytes(newLeasePath));

        // The lease is kept while it is held, and released to the original name once it has expired.
        var utcNow = DateTime.UtcNow;
        Assert.False(PersistentStorageHelper.RemoveExpiredLease(utcNow, newLeasePath));
        Assert.True(PersistentStorageHelper.RemoveExpiredLease(utcNow.AddMinutes(5), newLeasePath));

        Assert.Equal([blobPath], GetFilesWithoutOwners(temp.Path));
        Assert.Equal([4, 5, 6], File.ReadAllBytes(blobPath));
    }

    [Fact]
    public void TryWrite_LeasedBlobWithoutLease_ReleasesLease()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], 60_000, out var blob));
        var leasePath = ((FileBlob)blob).FullPath;

#if NET11_0_OR_GREATER
        var index = leasePath.LastIndexOf('@', StringComparison.Ordinal);
#else
        var index = leasePath.LastIndexOf('@');
#endif

        var blobPath = leasePath.Substring(0, index);

        Assert.True(blob.TryWrite([4, 5, 6]));

        Assert.Equal(blobPath, ((FileBlob)blob).FullPath);
        Assert.Equal([blobPath], GetFilesWithoutOwners(temp.Path));
        Assert.Equal([4, 5, 6], File.ReadAllBytes(blobPath));
    }

    [Fact]
    public void TryWrite_BlobWithoutLease_ReplacesBlob()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out var blob));
        var blobPath = ((FileBlob)blob).FullPath;

        Assert.True(blob.TryWrite([4, 5, 6]));

        Assert.Equal(blobPath, ((FileBlob)blob).FullPath);
        Assert.Equal([blobPath], GetFilesWithoutOwners(temp.Path));
        Assert.Equal([4, 5, 6], File.ReadAllBytes(blobPath));
    }

    [Fact]
    public void TryWrite_BlobWithLease_ReplacesBlob()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out var blob));
        var blobPath = ((FileBlob)blob).FullPath;

        Assert.True(blob.TryWrite([4, 5, 6], 60_000));
        var leasePath = ((FileBlob)blob).FullPath;

        Assert.StartsWith(blobPath + "@", leasePath, StringComparison.Ordinal);
        Assert.Equal([leasePath], GetFilesWithoutOwners(temp.Path));
        Assert.Equal([4, 5, 6], File.ReadAllBytes(leasePath));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(60_000)]
    public void TryWrite_BlobWhoseLeaseWasReleased_ReplacesBlob(int leasePeriodMilliseconds)
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path, maxSizeInBytes: 10);

        Assert.True(provider.TryCreateBlob([1, 2, 3, 4], 60_000, out var blob));
        var leasePath = ((FileBlob)blob).FullPath;

#if NET11_0_OR_GREATER
        var index = leasePath.LastIndexOf('@', StringComparison.Ordinal);
#else
        var index = leasePath.LastIndexOf('@');
#endif

        var blobPath = leasePath.Substring(0, index);

        // The lease expires and is released by the storage maintenance before the blob is written to again.
        Assert.True(PersistentStorageHelper.RemoveExpiredLease(DateTime.UtcNow.AddMinutes(5), leasePath));
        Assert.Equal([blobPath], GetFilesWithoutOwners(temp.Path));

        Assert.True(blob.TryWrite([5, 6, 7, 8], leasePeriodMilliseconds));

        var path = ((FileBlob)blob).FullPath;

        if (leasePeriodMilliseconds > 0)
        {
            Assert.StartsWith(blobPath + "@", path, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(blobPath, path);
        }

        Assert.Equal([path], GetFilesWithoutOwners(temp.Path));
        Assert.Equal([5, 6, 7, 8], File.ReadAllBytes(path));
        Assert.False(File.Exists(leasePath + ".tmp"));

        // Only the 4 bytes of the blob's current content are stored, so there is still space for another blob.
        Assert.True(provider.TryCreateBlob([9, 10, 11, 12], out _));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(60_000)]
    public void TryWrite_BlobWhoseNestedLeaseWasPartiallyReleased_ReplacesBlob(int leasePeriodMilliseconds)
    {
        using var temp = new StorageDirectory();

        var blobPath = Path.Combine(temp.Path, PersistentStorageHelperTests.BlobName(DateTime.UtcNow));
        var partiallyReleasedPath = PersistentStorageHelperTests.CreateFile(temp.Path, $"{Path.GetFileName(blobPath)}@2020-01-01T000000.0000000Z.lock");
        var nestedLeasePath = $"{partiallyReleasedPath}@2020-01-01T000500.0000000Z.lock";

        var blob = new FileBlob(nestedLeasePath);

        Assert.True(blob.TryWrite([5, 6, 7, 8], leasePeriodMilliseconds));

        var path = blob.FullPath;

        Assert.Equal([path], GetFilesWithoutOwners(temp.Path));
        Assert.Equal([5, 6, 7, 8], File.ReadAllBytes(path));
    }

    [Fact]
    public void TryWrite_NewBlob_DoesNotLeaveTemporaryFile()
    {
        using var temp = new StorageDirectory();

        var blobPath = Path.Combine(temp.Path, PersistentStorageHelperTests.BlobName(DateTime.UtcNow));
        var blob = new FileBlob(blobPath);

        Assert.True(blob.TryWrite([1, 2, 3]));

        Assert.Equal([blobPath], GetFilesWithoutOwners(temp.Path));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(blobPath));
    }

    [Fact]
    public void TryWrite_ExistingBlob_DoesNotCountReplacedContentTowardsStorageLimit()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path, maxSizeInBytes: 10);

        Assert.True(provider.TryCreateBlob([1, 2, 3, 4], 60_000, out var blob));
        Assert.True(blob.TryWrite([5, 6, 7, 8], 60_000));
        Assert.True(blob.TryWrite([9, 10, 11, 12], 60_000));

        // Only the 4 bytes of the blob's current content are stored, so there is still space for another blob.
        Assert.True(provider.TryCreateBlob([13, 14, 15, 16], out _));
    }

    [Fact]
    public void TryWrite_ExistingBlobWithContentLargerThanStorageLimit_RejectsWithoutReplacingExistingContent()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path, maxSizeInBytes: 4);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out var blob));
        Assert.False(blob.TryWrite([1, 2, 3, 4, 5]));
        Assert.False(blob.TryWrite([1, 2, 3, 4, 5], 60_000));

        // The existing content is still stored, is not leased, and is still readable
        Assert.Single(Directory.EnumerateFiles(temp.Path));
        Assert.Single(Directory.EnumerateFiles(temp.Path, "*.blob"));
        Assert.True(blob.TryRead(out var content));
        Assert.Equal<byte>([1, 2, 3], content);
    }

    [Fact]
    public void TryWrite_BlobWhoseFileWasRemoved_UsesTemporaryFileThatIsNotTimedOutImmediately()
    {
        using var temp = new StorageDirectory();

        // A blob created a long time ago whose file has since been removed, such as by the retention period
        var blobPath = Path.Combine(temp.Path, PersistentStorageHelperTests.BlobName(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
        var blob = new FileBlob(blobPath);

        // Make moving the temporary file into place fail so that it is left behind to be inspected
        Directory.CreateDirectory(blobPath);

        Assert.False(blob.TryWrite([4, 5, 6]));

        var temporaryFile = Assert.Single(Directory.GetFiles(temp.Path, "*.tmp"));

        // The temporary file is not timed out until the write timeout has elapsed since it was written,
        // regardless of when the blob was created, so that it is not removed while the write is in progress.
        var utcNow = DateTime.UtcNow;
        var timeoutDeadline = utcNow - TimeSpan.FromMilliseconds(PersistentStorageHelperTests.DefaultWriteTimeoutMilliseconds);
        Assert.False(PersistentStorageHelper.RemoveTimedOutTmpFiles(timeoutDeadline, temporaryFile));
        Assert.True(File.Exists(temporaryFile));

        Assert.True(PersistentStorageHelper.RemoveTimedOutTmpFiles(utcNow.AddMinutes(5), temporaryFile));
        Assert.False(File.Exists(temporaryFile));
    }

    [Fact]
    public void TryWrite_FailedWriteToExistingBlob_LeavesTemporaryFileThatIsTimedOutLater()
    {
        using var temp = new StorageDirectory();

        // A blob created a long time ago, whose lease has also long since expired
        var blobPath = Path.Combine(temp.Path, PersistentStorageHelperTests.BlobName(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
        var leasePath = PersistentStorageHelperTests.CreateFile(temp.Path, $"{Path.GetFileName(blobPath)}@2020-01-01T000500.0000000Z.lock");

        var blob = new FileBlob(leasePath);

        // Writing to the leased blob without a lease moves it back to its original name. If a file with that name
        // has since been created, the move fails, so the temporary file is left behind.
        File.WriteAllBytes(blobPath, [7, 8, 9]);
        Assert.False(blob.TryWrite([4, 5, 6]));

        var temporaryFile = Assert.Single(Directory.GetFiles(temp.Path, "*.tmp"));

        // The temporary file is not timed out until the write timeout has elapsed since it was written, regardless of
        // when the blob was created or its lease expired, so that it is not removed while the write is in progress...
        var utcNow = DateTime.UtcNow;
        var timeoutDeadline = utcNow - TimeSpan.FromMilliseconds(PersistentStorageHelperTests.DefaultWriteTimeoutMilliseconds);
        Assert.False(PersistentStorageHelper.RemoveTimedOutTmpFiles(timeoutDeadline, temporaryFile));
        Assert.True(File.Exists(temporaryFile));

        // ...and it is removed once it has.
        Assert.True(PersistentStorageHelper.RemoveTimedOutTmpFiles(utcNow.AddMinutes(5), temporaryFile));
        Assert.False(File.Exists(temporaryFile));

        Assert.Equal("data", File.ReadAllText(leasePath));
        Assert.Equal([7, 8, 9], File.ReadAllBytes(blobPath));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(60_000)]
    public void TryWrite_ExistingBlobThatCannotBeClaimed_DoesNotMoveNewContentIntoPlace(int leasePeriodMilliseconds)
    {
        // The existing file of a blob is claimed before its new content is moved into place, rather than being removed
        // afterwards, as by then the new content could have been released to the name the existing file was found at.
        // An open file can only be prevented from being moved on Windows, so the order is only observable there.
        Assert.SkipUnless(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), "Open files can only be prevented from being moved on Windows.");

        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], 60_000, out var blob));
        var leasePath = ((FileBlob)blob).FullPath;

        using (new FileStream(leasePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.False(blob.TryWrite([4, 5, 6], leasePeriodMilliseconds));
        }

        // The new content is left in a temporary file for the storage maintenance to remove, and the existing blob is unchanged.
        var temporaryFile = Assert.Single(Directory.GetFiles(temp.Path, "*.tmp"));

        Assert.Equal(leasePath, ((FileBlob)blob).FullPath);
        Assert.Equal(
            [leasePath, temporaryFile],
            GetFilesWithoutOwners(temp.Path).OrderBy(path => path.EndsWith(".tmp", StringComparison.Ordinal)));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(leasePath));
        Assert.Equal([4, 5, 6], File.ReadAllBytes(temporaryFile));
    }

    [Fact]
    public void TryWrite_ExistingBlobWhoseNewContentCannotBeMovedIntoPlace_RestoresExistingBlob()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], 60_000, out var blob));
        var leasePath = ((FileBlob)blob).FullPath;

#if NET11_0_OR_GREATER
        var index = leasePath.LastIndexOf('@', StringComparison.Ordinal);
#else
        var index = leasePath.LastIndexOf('@');
#endif

        var blobPath = leasePath.Substring(0, index);

        // Make moving the new content into place fail after the existing file has been claimed
        Directory.CreateDirectory(blobPath);

        Assert.False(blob.TryWrite([4, 5, 6]));

        // The claimed file is restored, so the blob's existing content is not lost and only the new content is left behind.
        var temporaryFile = Assert.Single(Directory.GetFiles(temp.Path, "*.tmp"));

        Assert.Equal(leasePath, ((FileBlob)blob).FullPath);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(leasePath));
        Assert.Equal([4, 5, 6], File.ReadAllBytes(temporaryFile));
    }

    [Fact]
    public void TryDelete_RemovesBlobWithoutLeavingFilesBehind()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path, maxSizeInBytes: 10);

        Assert.True(provider.TryCreateBlob([1, 2, 3, 4, 5, 6, 7, 8], 60_000, out var blob));
        Assert.True(blob.TryDelete());

        Assert.Empty(GetFilesWithoutOwners(temp.Path));

        // The removed blob is no longer counted towards the storage limit.
        Assert.True(provider.TryCreateBlob([1, 2, 3, 4, 5, 6, 7, 8], out _));
    }

    [Fact]
    public void TryDelete_BlobWhoseLeaseWasReleased_DoesNotRemoveIt()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], 60_000, out var blob));
        var leasePath = ((FileBlob)blob).FullPath;

#if NET11_0_OR_GREATER
        var index = leasePath.LastIndexOf('@', StringComparison.Ordinal);
#else
        var index = leasePath.LastIndexOf('@');
#endif

        var blobPath = leasePath.Substring(0, index);

        // Once released, the blob may be leased by another reader, so it is no longer removed.
        Assert.True(PersistentStorageHelper.RemoveExpiredLease(DateTime.UtcNow.AddMinutes(5), leasePath));
        Assert.False(blob.TryDelete());

        Assert.Equal([blobPath], GetFilesWithoutOwners(temp.Path));
    }

    [Fact]
    public void TryRead_EmptyBlob_DoesNotReadIt()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        File.WriteAllBytes(Path.Combine(temp.Path, PersistentStorageHelper.GetUniqueFileName(".blob")), []);

        Assert.True(provider.TryGetBlob(out var blob));
        Assert.False(blob.TryRead(out var data));
        Assert.Null(data);
    }

    [Fact]
    public void TryRead_BlobLargerThanStorageLimit_DoesNotReadIt()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path, maxSizeInBytes: 4);

        File.WriteAllBytes(Path.Combine(temp.Path, PersistentStorageHelper.GetUniqueFileName(".blob")), [1, 2, 3, 4, 5]);

        Assert.True(provider.TryGetBlob(out var blob));
        Assert.False(blob.TryRead(out var data));
        Assert.Null(data);
    }

    [Fact]
    public void TryRead_BlobWithinStorageLimit_ReadsIt()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path, maxSizeInBytes: 4);

        Assert.True(provider.TryCreateBlob([1, 2, 3, 4], out var blob));
        Assert.True(blob.TryRead(out var data));
        Assert.Equal([1, 2, 3, 4], data);
    }

#if NET
    [Fact]
    public void Constructor_RelativePath_UsesAbsolutePath()
    {
        using var root = new StorageDirectory();

        // The directory that is verified must be the one that is used, even if the current directory changes later
        var relativePath = Path.Combine(Path.GetRelativePath(Directory.GetCurrentDirectory(), root.Path), "traces");

        if (Path.IsPathRooted(relativePath))
        {
            Assert.Skip("The temporary directory cannot be expressed as a relative path.");
            return;
        }

        using var provider = new FileBlobProvider(relativePath);

        Assert.True(Path.IsPathRooted(provider.DirectoryPath));
        Assert.Equal(Path.GetFullPath(relativePath), provider.DirectoryPath);
        Assert.True(provider.TryCreateBlob([1, 2, 3], out var blob));
        Assert.Equal(provider.DirectoryPath, Path.GetDirectoryName(Assert.IsType<FileBlob>(blob).FullPath));
    }

    [Fact]
    public void BoundedMemoryStream_FileReplacedAfterAttributesWereRead_DoesNotBufferTheFile()
    {
        using var root = new StorageDirectory();

        // If a path is replaced by a regular file after it was checked to be a directory, archiving it
        // would copy its contents into memory, so the size of the archive must be bounded
        var path = Path.Combine(root.Path, "large");
        File.WriteAllBytes(path, new byte[1024 * 1024]);

        using var stream = new BoundedMemoryStream(64 * 1024);
        using var writer = new TarWriter(stream, TarEntryFormat.Pax, leaveOpen: true);

        Assert.Throws<IOException>(() => writer.WriteEntry(path, entryName: "entry"));
        Assert.True(stream.Length <= 64 * 1024);
    }

    [Fact]
    public void BoundedMemoryStream_WritesUpToTheMaximumLength()
    {
        using var stream = new BoundedMemoryStream(4);

        stream.Write([1, 2], 0, 2);
        stream.WriteByte(3);
        stream.Write(new ReadOnlySpan<byte>([4]));

        Assert.Equal([1, 2, 3, 4], stream.ToArray());
        Assert.Throws<IOException>(() => stream.WriteByte(5));
        Assert.Throws<IOException>(() => stream.Write([5], 0, 1));
        Assert.Throws<IOException>(() => stream.Write(new ReadOnlySpan<byte>([5])));
    }

    [Fact]
    public void BoundedMemoryStream_SetLengthOrCapacityBeyondTheMaximumLength_Throws()
    {
        using var stream = new BoundedMemoryStream(4);

        // Neither can be used to allocate more memory than the stream is allowed to hold
        Assert.Throws<IOException>(() => stream.SetLength(5));
        Assert.Equal(0, stream.Length);

        stream.Capacity = 1024;

        Assert.Equal(4, stream.Capacity);

        stream.SetLength(4);

        Assert.Equal(4, stream.Length);
    }

    [Fact]
    public void BoundedMemoryStream_GrowthDoesNotExceedTheMaximumLength()
    {
        // The stream doubles its capacity as it grows, from a minimum of 256 bytes
        using var stream = new BoundedMemoryStream(300);

        stream.Write(new byte[200], 0, 200);
        stream.Write(new byte[100], 0, 100);

        Assert.Equal(300, stream.Length);
        Assert.Equal(300, stream.Capacity);
        Assert.Throws<IOException>(() => stream.WriteByte(0));
    }

    [Fact]
    public void TryGetBlob_DirectoryReplacedByDirectoryWritableByOtherUsers_DoesNotReturnForeignBlobs()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes do not apply on Windows.");
            return;
        }

        using var root = new StorageDirectory();

        var path = Path.Combine(root.Path, "traces");
        using var provider = new FileBlobProvider(path);

        // Another user recreates the directory after it was verified, for example after it was cleaned up
        Directory.Delete(path, recursive: true);
        CreateDirectory(path, OwnerOnly | UnixFileMode.OtherWrite);

        var blobPath = Path.Combine(path, PersistentStorageHelper.GetUniqueFileName(".blob"));
        File.WriteAllBytes(blobPath, [1, 2, 3]);

        Assert.False(provider.TryGetBlob(out _));
        Assert.False(provider.TryCreateBlob([4, 5, 6], out _));
        Assert.Equal([blobPath], Directory.GetFiles(path));
    }

    [Fact]
    public void TryRead_DirectoryReplacedByDirectoryWritableByOtherUsersAfterBlobWasListed_DoesNotReturnForeignContent()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes do not apply on Windows.");
            return;
        }

        using var root = new StorageDirectory();

        var path = Path.Combine(root.Path, "traces");
        using var provider = new FileBlobProvider(path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out _));
        Assert.True(provider.TryGetBlob(out var blob));

        var blobPath = Assert.IsType<FileBlob>(blob).FullPath;

        // Another user replaces the directory after the blob was listed, and before its content is read
        Directory.Delete(path, recursive: true);
        CreateDirectory(path, OwnerOnly | UnixFileMode.OtherWrite);
        File.WriteAllBytes(blobPath, [4, 5, 6]);

        Assert.False(blob.TryRead(out var data));
        Assert.Null(data);
    }

    [Fact]
    public void TryRead_BlobRemovedWhileItsContentIsRead_DoesNotReturnContent()
    {
        using var temp = new StorageDirectory();

        var blobPath = Path.Combine(temp.Path, PersistentStorageHelper.GetUniqueFileName(".blob"));
        File.WriteAllBytes(blobPath, [1, 2, 3]);

        // The directory is trusted when it is checked before the content is read, and the blob is gone, as if it had been in
        // a directory that was replaced, by the time it is checked again, when the path of the directory is trusted again.
        var checks = 0;
        var blob = new FileBlob(
            blobPath,
            directorySizeTracker: null,
            isDirectoryTrusted: () =>
            {
                if (++checks == 2)
                {
                    File.Delete(blobPath);
                }

                return true;
            });

        Assert.False(blob.TryRead(out var data));
        Assert.Null(data);
        Assert.Equal(2, checks);
    }

    [Fact]
    public void TryLease_DirectoryReplacedByDirectoryWritableByOtherUsersAfterBlobWasListed_DoesNotLeaseForeignFile()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes do not apply on Windows.");
            return;
        }

        using var root = new StorageDirectory();

        var path = Path.Combine(root.Path, "traces");
        using var provider = new FileBlobProvider(path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out _));
        Assert.True(provider.TryGetBlob(out var blob));

        var blobPath = Assert.IsType<FileBlob>(blob).FullPath;

        // Another user replaces the directory after the blob was listed, and before it is leased
        Directory.Delete(path, recursive: true);
        CreateDirectory(path, OwnerOnly | UnixFileMode.OtherWrite);
        File.WriteAllBytes(blobPath, [4, 5, 6]);

        Assert.False(blob.TryLease(1000));
        Assert.Equal([blobPath], Directory.GetFiles(path));
    }

    [Fact]
    public void TryDelete_DirectoryReplacedByDirectoryWritableByOtherUsersAfterBlobWasListed_DoesNotRemoveForeignFile()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes do not apply on Windows.");
            return;
        }

        using var root = new StorageDirectory();

        var path = Path.Combine(root.Path, "traces");
        using var provider = new FileBlobProvider(path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out _));
        Assert.True(provider.TryGetBlob(out var blob));

        var blobPath = Assert.IsType<FileBlob>(blob).FullPath;

        // Another user replaces the directory after the blob was listed, and before it is removed
        Directory.Delete(path, recursive: true);
        CreateDirectory(path, OwnerOnly | UnixFileMode.OtherWrite);
        File.WriteAllBytes(blobPath, [4, 5, 6]);

        Assert.False(blob.TryDelete());
        Assert.Equal([blobPath], Directory.GetFiles(path));
    }

    [Fact]
    public void TryWrite_DirectoryReplacedByDirectoryWritableByOtherUsersAfterBlobWasListed_DoesNotReplaceForeignFile()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes do not apply on Windows.");
            return;
        }

        using var root = new StorageDirectory();

        var path = Path.Combine(root.Path, "traces");
        using var provider = new FileBlobProvider(path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out _));
        Assert.True(provider.TryGetBlob(out var blob));

        var blobPath = Assert.IsType<FileBlob>(blob).FullPath;

        // Another user replaces the directory after the blob was listed, and before it is written to
        Directory.Delete(path, recursive: true);
        CreateDirectory(path, OwnerOnly | UnixFileMode.OtherWrite);
        File.WriteAllBytes(blobPath, [4, 5, 6]);

        Assert.False(blob.TryWrite([7, 8, 9]));
        Assert.Equal([blobPath], Directory.GetFiles(path));
        Assert.Equal([4, 5, 6], File.ReadAllBytes(blobPath));
    }

    [Fact]
    public void TryGetBlob_DirectoryReplacedByDirectoryWritableByOtherUsersWithoutPermissionChecks_ReturnsBlobs()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes do not apply on Windows.");
            return;
        }

        using var root = new StorageDirectory();

        var path = Path.Combine(root.Path, "traces");
        using var provider = new FileBlobProvider(path, checkPermissions: false);

        Directory.Delete(path, recursive: true);
        CreateDirectory(path, OwnerOnly | UnixFileMode.OtherWrite);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out _));
        Assert.True(provider.TryGetBlob(out _));
    }

    [Fact]
    public async Task MaintenanceEvent_DirectoryReplacedByDirectoryWritableByOtherUsers_DoesNotRemoveFiles()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes do not apply on Windows.");
            return;
        }

        using var root = new StorageDirectory();

        var path = Path.Combine(root.Path, "traces");
        using var provider = new FileBlobProvider(path, maintenancePeriodInMilliseconds: 50, retentionPeriodInMilliseconds: 1);

        Directory.Delete(path, recursive: true);
        CreateDirectory(path, OwnerOnly | UnixFileMode.OtherWrite);

        // The blob has expired, so it would be removed by maintenance if the directory was trusted
        var blobPath = Path.Combine(path, PersistentStorageHelper.GetUniqueFileName(".blob"));
        File.WriteAllBytes(blobPath, [1, 2, 3]);

        await Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);

        Assert.True(File.Exists(blobPath));
    }

    [Fact]
    public async Task MaintenanceEvent_RecreatesDeletedDirectoryWithOwnerOnlyPermissions()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes do not apply on Windows.");
            return;
        }

        const UnixFileMode GroupAndOther =
            UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

        using var root = new StorageDirectory();

        var signal = Path.Combine(root.Path, "traces");
        var path = Path.Combine(signal, "destination");
        using var provider = new FileBlobProvider(path, maintenancePeriodInMilliseconds: 50);

        // Move the directories aside rather than deleting them, as the maintenance timer is already
        // running and could recreate a deleted child while its parent is still being deleted
        Directory.Move(signal, Path.Combine(root.Path, "moved"));

        var timeout = TimeSpan.FromSeconds(30);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        while (!Directory.Exists(path) && stopwatch.Elapsed < timeout)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        Assert.True(Directory.Exists(path), "The storage directory was not recreated.");
        Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(signal) & GroupAndOther);
        Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(path) & GroupAndOther);
    }

    [Fact]
    public void TryCreateBlob_RestrictsStoragePermissionsToOwner()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes do not apply on Windows.");
            return;
        }

        const UnixFileMode GroupAndOther =
            UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

        using var root = new StorageDirectory();

        var retry = Path.Combine(root.Path, "retry");
        var signal = Path.Combine(retry, "traces");
        var path = Path.Combine(signal, "destination");
        using var provider = new FileBlobProvider(path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out var blob));

        var blobPath = Assert.IsType<FileBlob>(blob).FullPath;

        Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(retry) & GroupAndOther);
        Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(signal) & GroupAndOther);
        Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(path) & GroupAndOther);
        Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(blobPath) & GroupAndOther);
    }

    [Fact]
    public void Constructor_DoesNotChangePermissionsOfExistingParentDirectories()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes do not apply on Windows.");
            return;
        }

        const UnixFileMode GroupAndOther =
            UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

        const UnixFileMode Shared = OwnerOnly | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

        using var root = new StorageDirectory();

        var retry = Path.Combine(root.Path, "retry");
        CreateDirectory(retry, Shared);

        var signal = Path.Combine(retry, "traces");
        var path = Path.Combine(signal, "destination");

        using var provider = new FileBlobProvider(path);

        Assert.Equal(Shared, File.GetUnixFileMode(retry));
        Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(signal) & GroupAndOther);
        Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(path) & GroupAndOther);
    }

    [Theory]
    [InlineData(UnixFileMode.GroupWrite)]
    [InlineData(UnixFileMode.OtherWrite)]
    [InlineData(UnixFileMode.OtherWrite | UnixFileMode.StickyBit)]
    public void Constructor_ExistingDirectoryWritableByOtherUsers_Throws(UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes do not apply on Windows.");
            return;
        }

        using var root = new StorageDirectory();

        // Another user could plant blobs in the directory that would be sent with the exporter's credentials
        var path = Path.Combine(root.Path, "traces");
        CreateDirectory(path, OwnerOnly | mode);

        Assert.Throws<UnauthorizedAccessException>(() => new FileBlobProvider(path));
    }

    [Theory]
    [InlineData(UnixFileMode.GroupWrite)]
    [InlineData(UnixFileMode.OtherWrite)]
    [InlineData(UnixFileMode.OtherWrite | UnixFileMode.StickyBit)]
    public void Constructor_ExistingDirectoryWritableByOtherUsersWithoutPermissionChecks_DoesNotThrow(UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes do not apply on Windows.");
            return;
        }

        using var root = new StorageDirectory();

        var path = Path.Combine(root.Path, "traces");
        CreateDirectory(path, OwnerOnly | mode);

        using var provider = new FileBlobProvider(path, checkPermissions: false);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out _));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void Constructor_SymbolicLinkThatDoesNotLeadToDirectory_Throws(bool checkPermissions, bool targetIsFile)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes do not apply on Windows.");
            return;
        }

        using var root = new StorageDirectory();

        var target = Path.Combine(root.Path, "target");

        if (targetIsFile)
        {
            File.WriteAllText(target, string.Empty);
        }

        var path = Path.Combine(root.Path, "traces");
        File.CreateSymbolicLink(path, target);

        Assert.ThrowsAny<IOException>(() => new FileBlobProvider(path, checkPermissions: checkPermissions));
        Assert.False(Directory.Exists(target));
    }

    [Theory]
    [InlineData(UnixFileMode.GroupWrite)]
    [InlineData(UnixFileMode.OtherWrite)]
    [InlineData(UnixFileMode.GroupWrite | UnixFileMode.OtherWrite | UnixFileMode.StickyBit)]
    public void Constructor_DirectoryInDirectoryWritableByOtherUsers_Throws(UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes do not apply on Windows.");
            return;
        }

        using var root = new StorageDirectory();

        // Another user could replace the directory with one of their own after it has been verified, or (if the
        // directory has the sticky bit set, like /tmp) replace an entry they own in it while it is being read
        var parent = Path.Combine(root.Path, "retry");
        CreateDirectory(parent, OwnerOnly | mode);

        var path = Path.Combine(parent, "traces");

        Assert.Throws<UnauthorizedAccessException>(() => new FileBlobProvider(path));
    }

    [Fact]
    public void VerifyDirectory_PathInStickyDirectoryReplacedWhileItIsVerified_DoesNotBlock()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes do not apply on Windows.");
            return;
        }

        using var root = new StorageDirectory();

        // Another user can replace an entry they own in a directory with the sticky bit set (such as /tmp) while it
        // is being verified. If the entry were read, a regular file could be found and then opened, by which time it
        // could be a named pipe, which blocks until it is opened for writing by someone else.
        var parent = Path.Combine(root.Path, "retry");
        CreateDirectory(parent, OwnerOnly | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite | UnixFileMode.StickyBit);

        var path = Path.Combine(parent, "traces");
        string[] spares = [Path.Combine(parent, "a"), Path.Combine(parent, "b"), Path.Combine(parent, "c")];

        File.CreateSymbolicLink(path, "target");
        File.WriteAllBytes(spares[0], []);

        using (var mkfifo = System.Diagnostics.Process.Start("mkfifo", [spares[1]]))
        {
            mkfifo.WaitForExit();
            Assert.Equal(0, mkfifo.ExitCode);
        }

        var stop = false;
        var trusted = 0;

        // Each replacement atomically moves the next spare to the path and keeps what was there as the spare after
        // it, so the path holds a symbolic link, a regular file and a named pipe in turn
        var swapping = new Thread(() =>
        {
            for (var i = 0; !Volatile.Read(ref stop); i = (i + 1) % spares.Length)
            {
                File.Replace(spares[i], path, spares[(i + 2) % spares.Length]);
            }
        });

        var verifying = new Thread(() =>
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();

            while (stopwatch.Elapsed < TimeSpan.FromSeconds(2))
            {
                if (Record.Exception(() => PersistentStorageHelper.VerifyDirectory(path, checkPermissions: true)) is null)
                {
                    Interlocked.Increment(ref trusted);
                }
            }
        })
        {
            // The thread cannot be stopped if it blocks
            IsBackground = true,
        };

        swapping.Start();

        try
        {
            verifying.Start();

            Assert.True(verifying.Join(TimeSpan.FromSeconds(30)), "Verifying the directory blocked.");
        }
        finally
        {
            Volatile.Write(ref stop, true);
            swapping.Join();
        }

        // The path is never a directory that only the current user can write to, so it is never trusted
        Assert.Equal(0, Volatile.Read(ref trusted));
    }

    [Fact]
    public void Constructor_SymbolicLinkWithTargetThatCouldNotBeDecoded_Throws()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes do not apply on Windows.");
            return;
        }

        using var root = new StorageDirectory();

        // The target of a link that is not valid UTF-8 is decoded with replacement characters, so the path that would
        // be verified is not the path the operating system resolves the link to. A link to a path that contains the
        // replacement character is indistinguishable from it.
        var target = Path.Combine(root.Path, "target\uFFFD");
        CreateDirectory(target, OwnerOnly);

        var path = Path.Combine(root.Path, "traces");
        Directory.CreateSymbolicLink(path, "target\uFFFD");

        Assert.ThrowsAny<IOException>(() => new FileBlobProvider(path));
    }

    [Fact]
    public void TryGetBlob_AmbiguousStorageOwnerFailsVerification_RejectsDirectory()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("Linux UID maps are required.");
            return;
        }

        using var root = new StorageDirectory();
        var canChangeTimestamps = true;
        var storageName = Path.GetFileName(root.Path);
        var ownershipChecks = CreateOwnershipChecks(root.Path, path =>
            !string.Equals(Path.GetFileName(path), storageName, StringComparison.Ordinal) || canChangeTimestamps);

        using var provider = CreateProvider(root.Path, ownershipChecks);
        Assert.True(provider.TryCreateBlob([1, 2, 3], out _));
        Assert.True(provider.TryGetBlob(out _));

        canChangeTimestamps = false;

        Assert.False(provider.TryGetBlob(out _));
        Assert.False(provider.TryCreateBlob([4, 5, 6], out _));
        Assert.Single(Directory.EnumerateFiles(root.Path));
        Assert.Throws<UnauthorizedAccessException>(() =>
        {
            using var rejected = CreateProvider(root.Path, ownershipChecks);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Constructor_AmbiguousAncestorFailsVerification_DoesNotCreateChild(bool verifyImmediateParent)
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("Linux UID maps are required.");
            return;
        }

        using var root = new StorageDirectory();
        var parent = Path.Combine(root.Path, "parent-" + Guid.NewGuid().ToString("N"));
        CreateDirectory(parent, OwnerOnly);

        var child = Path.Combine(parent, "storage");
        var ancestorName = Path.GetFileName(verifyImmediateParent ? parent : root.Path);
        var canChangeTimestamps = false;
        var ownershipChecks = CreateOwnershipChecks(root.Path, path =>
            !string.Equals(Path.GetFileName(path), ancestorName, StringComparison.Ordinal) || canChangeTimestamps);

        Assert.Throws<UnauthorizedAccessException>(() =>
        {
            using var rejected = CreateProvider(child, ownershipChecks);
        });
        Assert.False(Directory.Exists(child));

        canChangeTimestamps = true;

        using var provider = CreateProvider(child, ownershipChecks);
        Assert.True(Directory.Exists(child));
        Assert.True(provider.TryCreateBlob([1, 2, 3], out _));
    }

    [Fact]
    public void Constructor_ExistingDirectoryOwnedByAnotherUser_Throws()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes do not apply on Windows.");
            return;
        }

        if (Environment.IsPrivilegedProcess)
        {
            Assert.Skip("The root directory is owned by the current user.");
            return;
        }

        // The root directory is owned by root and is not writable by other users
        var path = Path.GetPathRoot(Path.GetTempPath())!;

        Assert.Throws<UnauthorizedAccessException>(() => new FileBlobProvider(path));
    }

    [Fact]
    public void Constructor_SymbolicLinkToPrivateDirectory_DoesNotThrow()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes do not apply on Windows.");
            return;
        }

        using var root = new StorageDirectory();

        var target = Path.Combine(root.Path, "target");
        CreateDirectory(target, OwnerOnly);

        var path = Path.Combine(root.Path, "traces");
        Directory.CreateSymbolicLink(path, "target");

        using var provider = new FileBlobProvider(path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out _));
        Assert.Single(Directory.GetFiles(target));
    }

    [Fact]
    public void Constructor_SymbolicLinkToDirectoryWritableByOtherUsers_Throws()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes do not apply on Windows.");
            return;
        }

        using var root = new StorageDirectory();

        var target = Path.Combine(root.Path, "shared");
        CreateDirectory(target, OwnerOnly | UnixFileMode.OtherWrite);

        var path = Path.Combine(root.Path, "traces");
        Directory.CreateSymbolicLink(path, target);

        Assert.Throws<UnauthorizedAccessException>(() => new FileBlobProvider(path));
    }

    [Fact]
    public void Constructor_SymbolicLinkWithParentSegmentAfterSymbolicLink_VerifiesDirectoryTheOperatingSystemUses()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes do not apply on Windows.");
            return;
        }

        using var root = new StorageDirectory();

        var shared = Path.Combine(root.Path, "shared");
        var target = Path.Combine(shared, "target");

        CreateDirectory(shared, OwnerOnly | UnixFileMode.OtherWrite);
        CreateDirectory(target, OwnerOnly);
        Directory.CreateSymbolicLink(Path.Combine(root.Path, "link"), target);

        // The operating system resolves "link/.." in the target of a link to the shared directory, not to the root directory
        Directory.CreateSymbolicLink(Path.Combine(root.Path, "retry"), "link/..");

        var path = Path.Combine(root.Path, "retry", "traces");

        Assert.Throws<UnauthorizedAccessException>(() => new FileBlobProvider(path));

        // The directory is refused before it is created, in either directory that "link/.." could refer to
        Assert.False(Directory.Exists(Path.Combine(shared, "traces")));
        Assert.False(Directory.Exists(Path.Combine(root.Path, "traces")));
    }

    [Theory]
    [InlineData(UnixFileMode.GroupWrite)]
    [InlineData(UnixFileMode.OtherWrite)]
    public void Constructor_SymbolicLinkInDirectoryWritableByOtherUsers_DoesNotCreateDirectoriesThroughLink(UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes do not apply on Windows.");
            return;
        }

        using var root = new StorageDirectory();

        var target = Path.Combine(root.Path, "target");
        CreateDirectory(target, OwnerOnly);

        // Other users could have placed the link in the directory, to a directory only the current user can write to
        var retry = Path.Combine(root.Path, "retry");
        CreateDirectory(retry, OwnerOnly | mode);
        Directory.CreateSymbolicLink(Path.Combine(retry, "traces"), target);

        var path = Path.Combine(retry, "traces", "destination");

        Assert.Throws<UnauthorizedAccessException>(() => new FileBlobProvider(path));
        Assert.Empty(Directory.GetFileSystemEntries(target));
    }

    [Fact]
    public void Constructor_SymbolicLinkAboveMissingDirectories_DoesNotCreateDirectoriesThroughLink()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes do not apply on Windows.");
            return;
        }

        using var root = new StorageDirectory();

        var target = Path.Combine(root.Path, "target");
        CreateDirectory(target, OwnerOnly);

        // The link is in a directory that other users can write to, so every directory below it is missing
        var shared = Path.Combine(root.Path, "shared");
        CreateDirectory(shared, OwnerOnly | UnixFileMode.OtherWrite);
        Directory.CreateSymbolicLink(Path.Combine(shared, "otel"), target);

        var path = Path.Combine(shared, "otel", "retry", "traces", "destination");

        Assert.Throws<UnauthorizedAccessException>(() => new FileBlobProvider(path));
        Assert.Empty(Directory.GetFileSystemEntries(target));
    }

    [Fact]
    public void Constructor_ParentSegment_VerifiesDirectoryTheFileSystemApisUse()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes do not apply on Windows.");
            return;
        }

        using var root = new StorageDirectory();

        var shared = Path.Combine(root.Path, "shared");
        var target = Path.Combine(shared, "target");

        CreateDirectory(shared, OwnerOnly | UnixFileMode.OtherWrite);
        CreateDirectory(target, OwnerOnly);
        Directory.CreateSymbolicLink(Path.Combine(root.Path, "link"), target);

        // .NET removes "link/.." from a path before using it, unlike the operating system
        var path = Path.Combine(root.Path, "link", "..", "traces");
        using var provider = new FileBlobProvider(path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out _));
        Assert.Single(Directory.GetFiles(Path.Combine(root.Path, "traces")));
        Assert.False(Directory.Exists(Path.Combine(shared, "traces")));
    }

    [Fact]
    public void Constructor_SymbolicLinkLoop_Throws()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes do not apply on Windows.");
            return;
        }

        using var root = new StorageDirectory();

        Directory.CreateSymbolicLink(Path.Combine(root.Path, "a"), "b");
        Directory.CreateSymbolicLink(Path.Combine(root.Path, "b"), "a");

        Assert.ThrowsAny<IOException>(() => new FileBlobProvider(Path.Combine(root.Path, "a", "traces")));
    }

    [Fact]
    public void TryRead_BlobThatIsSymbolicLink_DoesNotReadIt()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Creating symbolic links on Windows requires elevation.");
            return;
        }

        using var root = new StorageDirectory();

        var secret = Path.Combine(root.Path, "secret.key");
        File.WriteAllBytes(secret, [1, 2, 3]);

        var path = Path.Combine(root.Path, "traces");
        using var provider = new FileBlobProvider(path);

        File.CreateSymbolicLink(Path.Combine(path, PersistentStorageHelper.GetUniqueFileName(".blob")), secret);

        Assert.True(provider.TryGetBlob(out var blob));
        Assert.False(blob.TryRead(out var data));
        Assert.Null(data);
    }
#endif

    [Fact]
    public void GetBlobs_LeaseOfExitedProcess_ReleasesLease()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out var created));
        var blobPath = ((FileBlob)created).FullPath;
        var leasePath = LeaseAsAnotherProcess(blobPath, holdProcess: false, out _);

        Assert.True(File.Exists(leasePath));

        // The lease has not expired, but there is nothing holding it
        Assert.True(provider.TryGetBlob(out var blob));

        Assert.Equal(blobPath, ((FileBlob)blob).FullPath);
        Assert.True(blob.TryRead(out var content));
        Assert.Equal([1, 2, 3], content);
        Assert.Equal([blobPath], GetFilesWithoutOwners(temp.Path));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.owner"));
    }

    [Fact]
    public void GetBlobs_LeaseOfExitedProcessWhoseFileWasRemoved_ReleasesLease()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out var created));
        var blobPath = ((FileBlob)created).FullPath;
        LeaseAsAnotherProcess(blobPath, holdProcess: false, out _);

        // The files of processes that have exited are removed when the storage is maintained
        PersistentStorageHelper.RemoveExpiredBlobs(temp.Path, 172800000, 60000);
        Assert.Empty(Directory.GetFiles(temp.Path, "*.process"));

        Assert.True(provider.TryGetBlob(out var blob));
        Assert.Equal(blobPath, ((FileBlob)blob).FullPath);
    }

    [Fact]
    public void GetBlobs_LeaseOfRunningProcess_DoesNotReleaseLease()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out var created));
        var blobPath = ((FileBlob)created).FullPath;
        var leasePath = LeaseAsAnotherProcess(blobPath, holdProcess: true, out var process);

        using (process)
        {
            Assert.False(provider.TryGetBlob(out _));
            Assert.True(File.Exists(leasePath));
            Assert.False(File.Exists(blobPath));
        }

        // Once the process exits, the lease can be released
        Assert.True(provider.TryGetBlob(out var blob));
        Assert.Equal(blobPath, ((FileBlob)blob).FullPath);
    }

    [Fact]
    public void GetBlobs_LeaseOfThisProcess_DoesNotReleaseLease()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out var blob));
        Assert.True(blob.TryLease(60_000));
        var leasePath = ((FileBlob)blob).FullPath;

        Assert.False(provider.TryGetBlob(out _));
        Assert.Equal([leasePath], GetFilesWithoutOwners(temp.Path));

        // The lease is still held after the blob has been garbage collected
        blob = null;
        GC.Collect();
        GC.WaitForPendingFinalizers();

        using var other = new FileBlobProvider(temp.Path);
        Assert.False(other.TryGetBlob(out _));
        Assert.Equal([leasePath], GetFilesWithoutOwners(temp.Path));

        // Clean up
        Assert.True(new FileBlob(leasePath).TryDelete());
        Assert.Empty(GetFilesWithoutOwners(temp.Path));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.owner"));
    }

    [Fact]
    public void GetBlobs_LeaseWithoutOwner_DoesNotReleaseLeaseBeforeItExpires()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        // Leases taken by earlier versions have no owner file
        Assert.True(provider.TryCreateBlob([1, 2, 3], out var created));
        var blobPath = ((FileBlob)created).FullPath;
        var leasePath = blobPath +
            "@" +
            PersistentStorageHelper.FormatTimestamp(DateTime.UtcNow.AddMinutes(5)) +
            ".lock";
        File.Move(blobPath, leasePath);

        Assert.False(provider.TryGetBlob(out _));
        Assert.Equal([leasePath], GetFilesWithoutOwners(temp.Path));
    }

    [Fact]
    public void GetBlobs_LeaseWithNestedLeases_ReleasesAllLeases()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out var created));
        var blobPath = ((FileBlob)created).FullPath;
        var nested = blobPath + "@" + PersistentStorageHelper.FormatTimestamp(DateTime.UtcNow.AddMinutes(5)) + ".lock";
        nested += "@" + PersistentStorageHelper.FormatTimestamp(DateTime.UtcNow.AddMinutes(6)) + ".lock";
        LeaseAsAnotherProcess(blobPath, holdProcess: false, out _, nested);

        Assert.True(provider.TryGetBlob(out var blob));
        Assert.Equal(blobPath, ((FileBlob)blob).FullPath);
        Assert.Equal([blobPath], GetFilesWithoutOwners(temp.Path));
    }

    [Theory]
    [InlineData(".owner")]
    [InlineData(".not-a-token.owner")]
    [InlineData(".0123456789abcdef0123456789ABCDEF.owner")]
    [InlineData(".0123456789abcdef0123456789abcde.owner")]
    public void GetBlobs_FileIsNotNamedLikeOwnerFile_IsNotTreatedAsOwnerFile(string suffix)
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out var created));
        var blobPath = ((FileBlob)created).FullPath;
        var leasePath = blobPath +
            "@" +
            PersistentStorageHelper.FormatTimestamp(DateTime.UtcNow.AddMinutes(5)) +
            ".lock";
        File.Move(blobPath, leasePath);

        // Only the files that are named like those that are created for leases are acted upon, and none is ever read
        var unrelated = leasePath + suffix;
        File.WriteAllText(unrelated, "unrelated");

        Assert.False(provider.TryGetBlob(out _));
        PersistentStorageHelper.RemoveExpiredBlobs(temp.Path, 172800000, 60000);

        Assert.True(File.Exists(unrelated));
        Assert.True(File.Exists(leasePath));
    }

    [Fact]
    public void GetBlobs_LeaseWithOwnerFilesOfSeveralProcesses_IsOnlyReleasedOnceAllHaveExited()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out var created));
        var blobPath = ((FileBlob)created).FullPath;

        // Two processes tried to take the lease, and one of them has since exited
        var leasePath = LeaseAsAnotherProcess(blobPath, holdProcess: false, out _);
        AddProcess(leasePath, holdProcess: true, out var running);

        using (running)
        {
            Assert.False(provider.TryGetBlob(out _));
            Assert.Equal([leasePath], GetFilesWithoutOwners(temp.Path));
            Assert.Equal(2, GetOwnerFiles(temp.Path, leasePath).Length);
        }

        Assert.True(provider.TryGetBlob(out var blob));
        Assert.Equal(blobPath, ((FileBlob)blob).FullPath);
        Assert.Empty(Directory.GetFiles(temp.Path, "*.owner"));
    }

    [Fact]
    public void GetBlobs_ProcessFileOfExitedProcess_IsRemoved()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out var created));
        LeaseAsAnotherProcess(((FileBlob)created).FullPath, holdProcess: false, out _);
        AddProcess(Directory.GetFiles(temp.Path, "*.lock").Single(), holdProcess: true, out var running);

        using (running)
        {
            // The files are not left until the storage is maintained, which may never happen in a short-lived process
            Assert.False(provider.TryGetBlob(out _));

            Assert.Single(Directory.GetFiles(temp.Path, "*.process"));
        }
    }

    [Fact]
    public void CalculateFolderSize_FilesNamedLikeOwnershipFilesButNotCreatedForLeases_AreCounted()
    {
        using var temp = new StorageDirectory();

        File.WriteAllBytes(Path.Combine(temp.Path, "database.owner"), new byte[100]);
        File.WriteAllBytes(Path.Combine(temp.Path, "database.process"), new byte[10]);

        // Files that are named like the ones that are created for leases are only left out if they are empty, as those are
        File.WriteAllBytes(Path.Combine(temp.Path, Guid.NewGuid().ToString("N") + ".process"), new byte[1000]);
        File.WriteAllBytes(Path.Combine(temp.Path, Guid.NewGuid().ToString("N") + ".process"), []);

        Assert.Equal(1110, DirectorySizeTracker.CalculateFolderSize(temp.Path));
        Assert.False(PersistentStorageHelper.IsOwnershipFileName("database.owner"));
        Assert.False(PersistentStorageHelper.IsOwnershipFileName("database.process"));
    }

    [Fact]
    public void TryDelete_RemovesOwnerFile()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], 60_000, out var blob));
        Assert.Single(Directory.GetFiles(temp.Path, "*.owner"));

        Assert.True(blob.TryDelete());
        Assert.Empty(GetFilesWithoutOwners(temp.Path));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.owner"));
    }

    [Fact]
    public void TryCreateBlob_Leased_OwnershipFilesAreNotCountedInStorage()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], 60_000, out var blob));
        Assert.Single(Directory.GetFiles(temp.Path, "*.owner"));
        Assert.Single(Directory.GetFiles(temp.Path, "*.process"));

        // Only the blob is counted, as only the blob is added to and removed from the size that is tracked
        Assert.Equal(3, DirectorySizeTracker.CalculateFolderSize(temp.Path));

        Assert.True(blob.TryDelete());
        Assert.Equal(0, DirectorySizeTracker.CalculateFolderSize(temp.Path));
    }

    [Fact]
    public void Maintenance_BlobThatNoLongerExists_RemovesUnusedOwnerFile()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out var created));
        var blobPath = ((FileBlob)created).FullPath;
        var leasePath = LeaseAsAnotherProcess(blobPath, holdProcess: false, out _);
        File.Delete(leasePath);

        Assert.Single(Directory.GetFiles(temp.Path, "*.owner"));

        PersistentStorageHelper.RemoveExpiredBlobs(temp.Path, 172800000, 60000);

        // The file of the process that has exited is also removed
        Assert.Empty(Directory.GetFiles(temp.Path));
    }

    [Fact]
    public void Maintenance_BlobThatNoLongerExists_DoesNotRemoveOwnerFileInUse()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out var created));
        var blobPath = ((FileBlob)created).FullPath;
        var leasePath = LeaseAsAnotherProcess(blobPath, holdProcess: true, out var process);

        using (process)
        {
            File.Delete(leasePath);

            PersistentStorageHelper.RemoveExpiredBlobs(temp.Path, 172800000, 60000);

            Assert.Single(Directory.GetFiles(temp.Path, "*.owner"));
            Assert.Single(Directory.GetFiles(temp.Path, "*.process"));
        }
    }

    [Fact]
    public void Maintenance_LeaseThatExistsOfProcessThatExited_DoesNotRemoveOwnerFile()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        // The lease may have been published just before the process exited, after the files were listed
        Assert.True(provider.TryCreateBlob([1, 2, 3], out var created));
        var blobPath = ((FileBlob)created).FullPath;
        var leasePath = LeaseAsAnotherProcess(blobPath, holdProcess: false, out _);

        PersistentStorageHelper.RemoveExpiredBlobs(temp.Path, 172800000, 60000);

        Assert.Equal([leasePath], GetFilesWithoutOwners(temp.Path));
        Assert.Single(Directory.GetFiles(temp.Path, "*.owner"));
        Assert.True(provider.TryGetBlob(out _));
    }

    [Fact]
    public void GetBlobs_LeaseThatWasReleasedAndLeasedAgainByProcessThatDoesNotOwnLeases_DoesNotReleaseLease()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        // A process exits without releasing its lease. A process of an earlier version then releases that lease once it
        // has expired and leases the blob again, which does not give the new lease an owner file, or remove the old one.
        Assert.True(provider.TryCreateBlob([1, 2, 3], out var created));
        var blobPath = ((FileBlob)created).FullPath;
        LeaseAsAnotherProcess(blobPath, holdProcess: false, out _);

        File.Delete(Directory.GetFiles(temp.Path, "*.lock").Single());
        var newLeasePath = blobPath +
            "@" +
            PersistentStorageHelper.FormatTimestamp(DateTime.UtcNow.AddMinutes(10)) +
            ".lock";
        File.WriteAllBytes(newLeasePath, [1, 2, 3]);

        // The owner file is for a lease that no longer exists, so does not show that the lease that does is abandoned
        Assert.False(provider.TryGetBlob(out _));
        Assert.Equal([newLeasePath], GetFilesWithoutOwners(temp.Path));
    }

    [Fact]
    public void TryLease_BlobDoesNotExist_DoesNotLeaveOwnerFile()
    {
        using var temp = new StorageDirectory();

        var blob = new FileBlob(Path.Combine(temp.Path, PersistentStorageHelper.GetUniqueFileName(".blob")));

        Assert.False(blob.TryLease(60_000));
        Assert.Empty(GetFilesWithoutOwners(temp.Path));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.owner"));
    }

    [Fact]
    public void TryLease_AlreadyLeased_KeepsOwnership()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);
        using var other = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], 60_000, out var blob));
        var firstLeasePath = ((FileBlob)blob).FullPath;

        Assert.True(blob.TryLease(120_000));
        var secondLeasePath = ((FileBlob)blob).FullPath;

        // The owner file of the lease that was replaced is replaced with one for the new lease
        Assert.NotEqual(firstLeasePath, secondLeasePath);
        Assert.Equal([secondLeasePath], GetFilesWithoutOwners(temp.Path));
        Assert.Single(GetOwnerFiles(temp.Path, secondLeasePath));
        Assert.Single(Directory.GetFiles(temp.Path, "*.owner"));

        // The lease is owned by this process, and is only released when it is no longer
        Assert.False(other.TryGetBlob(out _));
        Assert.Equal([secondLeasePath], GetFilesWithoutOwners(temp.Path));

        Assert.True(blob.TryDelete());
        Assert.Empty(GetFilesWithoutOwners(temp.Path));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.owner"));
    }

    [Fact]
    public void TryWrite_LeasedBlobWrittenWithLease_ReplacesOwnerFile()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], 60_000, out var blob));
        var firstLeasePath = ((FileBlob)blob).FullPath;

        Assert.True(blob.TryWrite([4, 5, 6, 7], 120_000));
        var secondLeasePath = ((FileBlob)blob).FullPath;

        Assert.NotEqual(firstLeasePath, secondLeasePath);
        Assert.Equal([secondLeasePath], GetFilesWithoutOwners(temp.Path));
        Assert.Single(GetOwnerFiles(temp.Path, secondLeasePath));
        Assert.Single(Directory.GetFiles(temp.Path, "*.owner"));

        // Writing without a lease removes the owner file of the lease that was replaced
        Assert.True(blob.TryWrite([8]));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.owner"));
    }

    [Fact]
    public void TryLease_LeaseCannotBePublished_KeepsOwnershipOfExistingLease()
    {
        // An open file can only be prevented from being moved on Windows
        Assert.SkipUnless(
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows),
            "Open files can only be prevented from being moved on Windows.");

        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], 60_000, out var blob));
        var leasePath = ((FileBlob)blob).FullPath;

        using (new FileStream(leasePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.False(blob.TryLease(120_000));
        }

        // The owner file that was created for the lease that could not be published is removed
        Assert.Equal(leasePath, ((FileBlob)blob).FullPath);
        Assert.Equal([leasePath], GetFilesWithoutOwners(temp.Path));
        Assert.Single(GetOwnerFiles(temp.Path, leasePath));
        Assert.Single(Directory.GetFiles(temp.Path, "*.owner"));

        // The lease that was already owned still is
        using var other = new FileBlobProvider(temp.Path);
        Assert.False(other.TryGetBlob(out _));
        Assert.True(File.Exists(leasePath));

        Assert.True(blob.TryDelete());
        Assert.Empty(GetFilesWithoutOwners(temp.Path));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.owner"));
    }

    [Fact]
    public void TryDelete_BlobCannotBeClaimed_KeepsOwnership()
    {
        // An open file can only be prevented from being moved on Windows
        Assert.SkipUnless(
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows),
            "Open files can only be prevented from being moved on Windows.");

        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);
        using var other = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], 60_000, out var blob));
        var leasePath = ((FileBlob)blob).FullPath;

        using (new FileStream(leasePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.False(blob.TryDelete());
        }

        // The blob is still leased, so is still owned
        Assert.True(File.Exists(leasePath));
        Assert.Single(Directory.GetFiles(temp.Path, "*.owner"));
        Assert.False(other.TryGetBlob(out _));
        Assert.True(File.Exists(leasePath));

        Assert.True(blob.TryDelete());
        Assert.Empty(GetFilesWithoutOwners(temp.Path));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.owner"));
    }

    [Fact]
    public void TryDelete_LeaseWasReleasedByAnotherProcess_DoesNotRemoveOwnerFileOfNewLease()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);
        using var other = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], 60_000, out var created));
        var blob = (FileBlob)created;
        var blobPath = PersistentStorageHelper.RemoveLeases(blob.FullPath);

        // Another process released the lease once it had expired, and leased the blob itself
        File.Move(blob.FullPath, blobPath);
        foreach (var owner in GetOwnerFiles(temp.Path, blob.FullPath))
        {
            File.Delete(owner);
        }

        var other1 = Assert.IsType<FileBlob>(other.GetBlobs().Single());
        Assert.True(other1.TryLease(120_000));

        // The blob that no longer has a lease does not remove what belongs to the lease that replaced it
        Assert.False(blob.TryDelete());
        Assert.True(File.Exists(other1.FullPath));
        Assert.Single(GetOwnerFiles(temp.Path, other1.FullPath));
        Assert.Single(Directory.GetFiles(temp.Path, "*.owner"));

        Assert.True(other1.TryDelete());
        Assert.Empty(GetFilesWithoutOwners(temp.Path));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.owner"));
    }

    [Fact]
    public void PublishLease_LeaseIsAlreadyBeingTaken_DoesNotPublishIt()
    {
        using var temp = new StorageDirectory();

        var leasePath = CreateLeasePath(temp.Path);

        // The first attempt has not published the lease yet
        var published = false;
        PersistentStorageHelper.PublishLease(
            leasePath,
            () =>
            {
                // Another attempt to take the lease cannot publish it under the owner file of the first one, or remove the file
                Assert.Throws<IOException>(
                    () => PersistentStorageHelper.PublishLease(leasePath, () => published = true));
                File.WriteAllBytes(leasePath, [1]);
            });

        Assert.False(published);
        Assert.Single(GetOwnerFiles(temp.Path, leasePath));
    }

    [Fact]
    public void PublishLease_LeaseOfThisProcessIsReplacedByOneWithTheSameName_KeepsOwnerFile()
    {
        using var temp = new StorageDirectory();

        var leasePath = CreateLeasePath(temp.Path);

        PersistentStorageHelper.PublishLease(leasePath, () => File.WriteAllBytes(leasePath, [1]));
        var owner = Assert.Single(GetOwnerFiles(temp.Path, leasePath));

        // The same name is given when a blob is written to again before the time has changed
        PersistentStorageHelper.PublishLease(leasePath, () => File.WriteAllBytes(leasePath, [2]));

        Assert.Equal([owner], GetOwnerFiles(temp.Path, leasePath));

        // The owner file is not removed if the lease then cannot be published, as it is still that of the existing lease
        Assert.Throws<InvalidOperationException>(
            () => PersistentStorageHelper.PublishLease(leasePath, () => throw new InvalidOperationException()));

        Assert.Equal([owner], GetOwnerFiles(temp.Path, leasePath));
    }

    [Fact]
    public void TryWrite_LeasedBlobWrittenAgainWithSameLeaseName_KeepsOwnership()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);
        using var other = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], 60_000, out var blob));

        // Writes in quick succession can be given the same lease name by clocks that are not very precise
        for (var i = 0; i < 20; i++)
        {
            Assert.True(blob.TryWrite([4, 5, 6], 60_000));
        }

        Assert.Single(GetFilesWithoutOwners(temp.Path));
        Assert.Single(Directory.GetFiles(temp.Path, "*.owner"));
        Assert.False(other.TryGetBlob(out _));
    }

    [Fact]
    public void PublishLease_LeaseCannotBePublished_RemovesOwnerFileThatWasCreated()
    {
        using var temp = new StorageDirectory();

        var published = CreateLeasePath(temp.Path);
        var failed = CreateLeasePath(temp.Path);

        PersistentStorageHelper.PublishLease(
            published,
            () =>
            {
                // The file is created before the lease is published
                Assert.Single(GetOwnerFiles(temp.Path, published));
                File.WriteAllBytes(published, [1]);
            });

        Assert.Throws<InvalidOperationException>(
            () => PersistentStorageHelper.PublishLease(failed, () => throw new InvalidOperationException()));

        // The file of the lease that could not be published is removed, and not that of the one that was
        Assert.Empty(GetOwnerFiles(temp.Path, failed));
        Assert.Single(GetOwnerFiles(temp.Path, published));
    }

    [Fact]
    public void ReleaseOwnership_LeaseStillExists_KeepsOwnerFile()
    {
        using var temp = new StorageDirectory();

        var leasePath = CreateLeasePath(temp.Path);

        PersistentStorageHelper.PublishLease(leasePath, () => File.WriteAllBytes(leasePath, [1]));

        // The lease may have been replaced by one with the same name
        PersistentStorageHelper.ReleaseOwnership(leasePath);

        Assert.Single(GetOwnerFiles(temp.Path, leasePath));

        File.Delete(leasePath);
        PersistentStorageHelper.ReleaseOwnership(leasePath);

        Assert.Empty(Directory.GetFiles(temp.Path, "*.owner"));
    }

    [Fact]
    public void ReleaseOwnership_LastLeaseOfDirectoryReleased_ReleasesProcessFile()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], 60_000, out var first));
        Assert.True(provider.TryCreateBlob([4, 5, 6], 60_000, out var second));
        Assert.Single(Directory.GetFiles(temp.Path, "*.process"));

        // The file that is locked is used for every lease of the process, so is kept for as long as one exists
        Assert.True(first.TryDelete());
        Assert.Single(Directory.GetFiles(temp.Path, "*.process"));

        Assert.True(second.TryDelete());
        Assert.Empty(Directory.GetFiles(temp.Path, "*.process"));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.owner"));

        // A file is created again for a new lease
        Assert.True(provider.TryCreateBlob([7], 60_000, out var third));
        Assert.Single(Directory.GetFiles(temp.Path, "*.process"));
        Assert.True(third.TryDelete());
    }

    [Fact]
    public void ReleaseProcessFile_LeasedInSubdirectory_ReleasesLocks()
    {
        using var temp = new StorageDirectory();

        var storage = Path.Combine(temp.Path, "storage");
        using var provider = new FileBlobProvider(storage);

        Assert.True(provider.TryCreateBlob([1, 2, 3], 60_000, out _));

        PersistentStorageHelper.ReleaseProcessFile(temp.Path);

        // This cannot be done on Windows while the file is locked
        Directory.Delete(storage, recursive: true);
    }

    [Fact]
    public void TryLease_DirectoryWasReplacedByCopy_DoesNotUseCopyOfProcessFile()
    {
        Assert.SkipWhen(
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows),
            "A directory with a locked file can only be moved on Unix.");

        using var temp = new StorageDirectory();

        var storage = Path.Combine(temp.Path, "storage");
        var moved = Path.Combine(temp.Path, "moved");

        using (var provider = new FileBlobProvider(storage))
        {
            Assert.True(provider.TryCreateBlob([1, 2, 3], 60_000, out _));
        }

        // The directory is moved aside and a copy of it is put back, which still has the file that is locked,
        // but as another file, so the lock does not show that the process is running for any lease taken from then on
        Directory.Move(storage, moved);
        Directory.CreateDirectory(storage);

        foreach (var file in Directory.GetFiles(moved))
        {
            var copy = Path.Combine(storage, Path.GetFileName(file));

            if (file.EndsWith(".process", StringComparison.Ordinal))
            {
                // The file that is locked cannot be read, but a copy of it is not locked
                File.WriteAllBytes(copy, []);
            }
            else
            {
                File.Copy(file, copy);
            }
        }

        using var current = new FileBlobProvider(storage);
        using var other = new FileBlobProvider(storage);

        Assert.True(current.TryCreateBlob([4, 5, 6], 60_000, out var blob));
        Assert.True(File.Exists(((FileBlob)blob).FullPath));

        // The lease of the blob is still held, even though the file that was copied is not
        var released = other.GetBlobs().Cast<FileBlob>().Select(candidate => candidate.FullPath).ToList();

        Assert.DoesNotContain(PersistentStorageHelper.RemoveLeases(((FileBlob)blob).FullPath), released);

        // The file that is locked in the directory that was moved is kept so for as long as the lease taken there is
        Assert.Throws<IOException>(() => OpenProcessFile(moved));
        Assert.True(File.Exists(((FileBlob)blob).FullPath));
    }

#if NET
    [Fact]
    public void PublishLease_OwnerFileIsSymbolicLink_DoesNotChangeTarget()
    {
        Assert.SkipWhen(
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows),
            "Creating symbolic links requires elevation on Windows.");

        using var temp = new StorageDirectory();

        // The first lease creates the file that is locked by the process, which has the token that the owner files have
        var first = CreateLeasePath(temp.Path);
        PersistentStorageHelper.PublishLease(first, () => File.WriteAllBytes(first, [1]));

        var leasePath = CreateLeasePath(temp.Path);
        var token = Path.GetFileNameWithoutExtension(Assert.Single(Directory.GetFiles(temp.Path, "*.process")));
        var ownerPath = leasePath + "." + token + ".owner";
        var target = Path.Combine(temp.Path, "target.txt");

        File.WriteAllText(target, "unrelated");
        File.CreateSymbolicLink(ownerPath, target);

        Assert.Throws<IOException>(
            () => PersistentStorageHelper.PublishLease(leasePath, () => File.WriteAllBytes(leasePath, [1])));

        Assert.Equal("unrelated", File.ReadAllText(target));
        Assert.False(File.Exists(leasePath));
    }
#endif

    [Fact]
    public void Maintenance_OwnerFilesRemovedByAnotherProcess_ReleasesProcessFile()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], 1, out var blob));
        var leasePath = ((FileBlob)blob).FullPath;

        // Another process expires the lease, and removes the blob once it has processed it, which this process does not see
        Thread.Sleep(50);
        File.Delete(leasePath);
        File.Delete(Assert.Single(GetOwnerFiles(temp.Path, leasePath)));

        Assert.Single(Directory.GetFiles(temp.Path, "*.process"));

        // The file that is locked is not kept for leases that no longer exist, as it would stop the directory being removed
        PersistentStorageHelper.RemoveExpiredBlobs(temp.Path, 172800000, 60000);

        Assert.Empty(Directory.GetFiles(temp.Path, "*.process"));
    }

    [Fact]
    public void Maintenance_LeaseOfThisProcessExists_KeepsProcessFile()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], 60_000, out var blob));

        PersistentStorageHelper.RemoveExpiredBlobs(temp.Path, 172800000, 60000);

        Assert.Single(Directory.GetFiles(temp.Path, "*.process"));
        Assert.Single(Directory.GetFiles(temp.Path, "*.owner"));
        Assert.True(blob.TryDelete());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GetBlobs_ProcessFileThatIsNotOneOfAnExitedProcess_IsNotRemoved(bool recent)
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        var path = Path.Combine(temp.Path, PersistentStorageHelper.CreateToken() + ".process");

        // The file is not locked, but is either not empty, so is not one that was created for a process, or is too new
        File.WriteAllBytes(path, recent ? [] : [1, 2, 3]);
        File.SetLastWriteTimeUtc(path, recent ? DateTime.UtcNow : DateTime.UtcNow.AddMinutes(-10));

        Assert.False(provider.TryGetBlob(out _));
        PersistentStorageHelper.RemoveExpiredBlobs(temp.Path, 172800000, 60000);

        Assert.True(File.Exists(path));
    }

    [Fact]
    public void GetBlobs_LeaseOfProcessWhoseFileIsNotOne_DoesNotReleaseLease()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out var created));
        var leasePath = LeaseAsAnotherProcess(((FileBlob)created).FullPath, holdProcess: false, out _);

        // The file of the process was replaced by something else, so does not show that the process has exited
        var processPath = Directory.GetFiles(temp.Path, "*.process").Single();
        File.WriteAllBytes(processPath, [1, 2, 3]);

        Assert.False(provider.TryGetBlob(out _));
        Assert.Equal([leasePath], GetFilesWithoutOwners(temp.Path));
    }

    [Fact]
    public void TryReleaseAbandonedLease_OwnerFilesWereRemovedSinceTheyWereListed_DoesNotReleaseLease()
    {
        using var temp = new StorageDirectory();

        var leasePath = CreateLeasePath(temp.Path);
        File.WriteAllBytes(leasePath, [1]);
        AddProcess(leasePath, holdProcess: false, out _);

        var owner = Assert.Single(GetOwnerFiles(temp.Path, leasePath));
        var parts = Path.GetFileName(owner).Split('.');
        var token = parts[parts.Length - 2];

        // Another process released the lease, which removed the file, and took it again with the same name
        File.Delete(owner);

        Assert.False(PersistentStorageHelper.TryReleaseAbandonedLease(leasePath, [token]));
        Assert.True(File.Exists(leasePath));
    }

    [Fact]
    public void TryReleaseAbandonedLease_AnotherProcessStartedToTakeTheLeaseSinceItWasListed_DoesNotReleaseLease()
    {
        using var temp = new StorageDirectory();

        var leasePath = CreateLeasePath(temp.Path);
        File.WriteAllBytes(leasePath, [1]);
        AddProcess(leasePath, holdProcess: false, out _);

        var owner = Assert.Single(GetOwnerFiles(temp.Path, leasePath));
        var parts = Path.GetFileName(owner).Split('.');
        var token = parts[parts.Length - 2];

        // Another process took the lease, which would not have been listed
        AddProcess(leasePath, holdProcess: true, out var running);

        using (running)
        {
            Assert.False(PersistentStorageHelper.TryReleaseAbandonedLease(leasePath, [token]));
        }

        Assert.True(File.Exists(leasePath));
        Assert.Equal(2, GetOwnerFiles(temp.Path, leasePath).Length);
    }

    [Fact]
    public void GetBlobs_OwnerFileIsNotEmpty_IsNotTreatedAsOwnerFile()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out var created));
        var leasePath = LeaseAsAnotherProcess(((FileBlob)created).FullPath, holdProcess: false, out _);

        // A file that is named like an owner file, but has content, is not one that was created for a lease
        var owner = Assert.Single(GetOwnerFiles(temp.Path, leasePath));
        File.WriteAllBytes(owner, [1, 2, 3]);

        var other = CreateLeasePath(temp.Path) + "." + PersistentStorageHelper.CreateToken() + ".owner";
        File.WriteAllBytes(other, [1, 2, 3]);
        File.SetLastWriteTimeUtc(other, DateTime.UtcNow.AddMinutes(-10));

        Assert.False(provider.TryGetBlob(out _));
        PersistentStorageHelper.RemoveExpiredBlobs(temp.Path, 172800000, 60000);

        Assert.True(File.Exists(leasePath));
        Assert.True(File.Exists(owner));
        Assert.True(File.Exists(other));
    }

    [Fact]
    public void GetBlobs_ManyLeasesOfProcessThatExited_ReturnsAllOfThemAndReleasesThemInBatches()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        // The process of the leases has exited, which is shown by its file not being locked
        var token = PersistentStorageHelper.CreateToken();
        var processPath = Path.Combine(temp.Path, token + ".process");
        File.WriteAllBytes(processPath, []);
        File.SetLastWriteTimeUtc(processPath, DateTime.UtcNow.AddMinutes(-10));

        const int Count = 300;

        for (var i = 0; i < Count; i++)
        {
            var leasePath = CreateLeasePath(temp.Path);
            File.WriteAllBytes(leasePath, [1]);
            File.WriteAllBytes(leasePath + "." + token + ".owner", []);
        }

        // The work done before the first blobs are returned is bounded, so not all of them are released by then
        using var blobs = provider.GetBlobs().GetEnumerator();

        Assert.True(blobs.MoveNext());
        Assert.InRange(Directory.GetFiles(temp.Path, "*.lock").Length, 1, Count - 1);

        // Reading all of them carries on until the rest have been released, so none are left out of the result
        var paths = new List<string> { ((FileBlob)blobs.Current).FullPath };

        while (blobs.MoveNext())
        {
            paths.Add(((FileBlob)blobs.Current).FullPath);
        }

        Assert.Equal(Count, paths.Count);
        Assert.Equal(Count, paths.Distinct().Count());

        // The newest of them are the first to be released, and so the first to be returned
        var newest = paths.OrderByDescending(path => Path.GetFileName(path), StringComparer.Ordinal).Take(256);
        Assert.Equal(
            newest.OrderBy(path => path, StringComparer.Ordinal),
            paths.Take(256).OrderBy(path => path, StringComparer.Ordinal));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.lock"));
    }

    [Theory]
    [InlineData(120, false, false)]
    [InlineData(10, false, true)]
    [InlineData(120, true, true)]
    public void GetBlobs_ProcessFileOfAnotherMachine_IsOnlyRemovedOnceNothingRefersToItForLong(
        int ageInMinutes,
        bool referenced,
        bool expectedToExist)
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        // The process cannot be told to be running, as the directory is shared with another machine
        var thisMachine = PersistentStorageHelper.CreateToken().Substring(0, 16);
        var foreignMachine = thisMachine == "0000000000000000" ? "1111111111111111" : "0000000000000000";
        var foreign = foreignMachine + Guid.NewGuid().ToString("N").Remove(0, 16);
        var processPath = Path.Combine(temp.Path, foreign + ".process");

        File.WriteAllBytes(processPath, []);
        File.SetLastWriteTimeUtc(processPath, DateTime.UtcNow.AddMinutes(-ageInMinutes));

        if (referenced)
        {
            var leasePath = CreateLeasePath(temp.Path);
            File.WriteAllBytes(leasePath, [1]);
            File.WriteAllBytes(leasePath + "." + foreign + ".owner", []);
        }

        Assert.False(provider.TryGetBlob(out _));

        Assert.Equal(expectedToExist, File.Exists(processPath));
    }

    [Fact]
    public void GetBlobs_ProcessFileOfAnotherMachineIsLocked_IsNotRemoved()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        var thisMachine = PersistentStorageHelper.CreateToken().Substring(0, 16);
        var foreignMachine = thisMachine == "0000000000000000" ? "1111111111111111" : "0000000000000000";
        var foreign = foreignMachine + Guid.NewGuid().ToString("N").Remove(0, 16);
        var processPath = Path.Combine(temp.Path, foreign + ".process");

        File.WriteAllBytes(processPath, []);
        File.SetLastWriteTimeUtc(processPath, DateTime.UtcNow.AddHours(-2));

        // A lock that is seen shows that the process is running, even if nothing refers to its file
        using var locked = new FileStream(processPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Assert.False(provider.TryGetBlob(out _));

        Assert.True(File.Exists(processPath));
    }

    [Fact]
    public void RetireExpiredLeases_LeasesHaveExpiredAndProviderWasDisposed_StopsLockingProcessFile()
    {
        using var temp = new StorageDirectory();

        using (var provider = new FileBlobProvider(temp.Path))
        {
            Assert.True(provider.TryCreateBlob([1, 2, 3], 60_000, out _));
        }

        // The lease has not expired, so the file stays locked
        PersistentStorageHelper.RetireExpiredLeases(DateTime.UtcNow);
        Assert.Throws<IOException>(() => OpenProcessFile(temp.Path));

        PersistentStorageHelper.RetireExpiredLeases(DateTime.UtcNow.AddMinutes(2));

        // The file that was locked no longer is, so that the directory can be removed, but nothing is removed, as
        // the files are what lets the storage release the lease that was taken
        OpenProcessFile(temp.Path).Dispose();
        Assert.Single(Directory.GetFiles(temp.Path, "*.owner"));
        Directory.Delete(temp.Path, recursive: true);
    }

    [Fact]
    public void RetireExpiredLeases_LeaseHasExpiredAndProviderWasDisposed_LeaseCanBeReadByNewProvider()
    {
        using var temp = new StorageDirectory();

        using (var provider = new FileBlobProvider(temp.Path))
        {
            Assert.True(provider.TryCreateBlob([1, 2, 3], 1, out _));
        }

        Thread.Sleep(50);
        PersistentStorageHelper.RetireExpiredLeases(DateTime.UtcNow);

        // The lease is released by the storage, which needs the files that record it
        using var other = new FileBlobProvider(temp.Path);

        Assert.True(other.TryGetBlob(out var blob));
        Assert.True(blob.TryRead(out var content));
        Assert.Equal([1, 2, 3], content);
    }

    [Fact]
    public void RetireExpiredLeases_OneLeaseHasNotExpired_KeepsProcessFile()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], 1, out _));
        Assert.True(provider.TryCreateBlob([4, 5, 6], 60 * 60 * 1000, out _));

        PersistentStorageHelper.RetireExpiredLeases(DateTime.UtcNow.AddMinutes(2));

        Assert.Single(Directory.GetFiles(temp.Path, "*.process"));
    }

    [Fact]
    public void Maintenance_NoOwnerFilesAreSeenForLeaseThatIsActive_KeepsProcessFile()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], 60 * 60 * 1000, out var blob));
        var leasePath = ((FileBlob)blob).FullPath;

        // The path refers to a directory that does not have the owner files of the leases that were taken, such as if a
        // link to the directory was changed, which does not show that the leases have ended
        File.Delete(Assert.Single(GetOwnerFiles(temp.Path, leasePath)));

        PersistentStorageHelper.RemoveExpiredBlobs(temp.Path, 172800000, 60000);

        Assert.Single(Directory.GetFiles(temp.Path, "*.process"));
    }

    [Fact]
    public void GetBlobs_ManyLeasesNewerThanBlob_ReturnsNewestFirst()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        var token = PersistentStorageHelper.CreateToken();
        var processPath = Path.Combine(temp.Path, token + ".process");
        File.WriteAllBytes(processPath, []);
        File.SetLastWriteTimeUtc(processPath, DateTime.UtcNow.AddMinutes(-10));

        // A blob that is not leased, which is older than all of the blobs that are
        var olderName = PersistentStorageHelper.FormatTimestamp(DateTime.UtcNow.AddMinutes(-5)) +
            "-" + Guid.NewGuid().ToString("N") + ".blob";
        var older = Path.Combine(temp.Path, olderName);
        File.WriteAllBytes(older, [1]);

        const int Count = 257;

        for (var i = 0; i < Count; i++)
        {
            var leasePath = CreateLeasePath(temp.Path);
            File.WriteAllBytes(leasePath, [1]);
            File.WriteAllBytes(leasePath + "." + token + ".owner", []);
        }

        var paths = provider.GetBlobs().Select(blob => ((FileBlob)blob).FullPath).ToList();

        // The blob is not returned before the last of the leases that are newer, even though it is
        // available before the last of them can be released
        Assert.Equal(Count + 1, paths.Count);
        Assert.Equal(paths.OrderByDescending(path => Path.GetFileName(path), StringComparer.Ordinal), paths);
        Assert.Equal(older, paths[paths.Count - 1]);
    }

    [Fact]
    public void GetBlobs_DirectoryIsRemovedBetweenBatches_EndsWithoutThrowing()
    {
        using var temp = new StorageDirectory();
        var storage = Path.Combine(temp.Path, "storage");
        using var provider = new FileBlobProvider(storage);

        var token = PersistentStorageHelper.CreateToken();
        var processPath = Path.Combine(storage, token + ".process");
        File.WriteAllBytes(processPath, []);
        File.SetLastWriteTimeUtc(processPath, DateTime.UtcNow.AddMinutes(-10));

        for (var i = 0; i < 300; i++)
        {
            var leasePath = CreateLeasePath(storage);
            File.WriteAllBytes(leasePath, [1]);
            File.WriteAllBytes(leasePath + "." + token + ".owner", []);
        }

        using var blobs = provider.GetBlobs().GetEnumerator();

        Assert.True(blobs.MoveNext());

        // The directory is removed before the rest of the leases are released, which is not an error for the blobs read
        Directory.Delete(storage, recursive: true);

        var count = 1;

        while (blobs.MoveNext())
        {
            count++;
        }

        Assert.InRange(count, 1, 300);
    }

    [Fact]
    public void GetMachineKey_NamesWhoseHashesOf32BitsCollide_AreDifferent()
    {
        // These two names have the same 32-bit FNV-1a hash
        Assert.NotEqual(
            PersistentStorageHelper.GetMachineKey("HOST-139599"),
            PersistentStorageHelper.GetMachineKey("HOST-322382"));
        Assert.Equal(PersistentStorageHelper.GetMachineKey("host-1"), PersistentStorageHelper.GetMachineKey("HOST-1"));
        Assert.Equal(16, PersistentStorageHelper.GetMachineKey("host").Length);
    }

    [Fact]
    public void PublishLease_LeaseIsNotNamedLikeALeaseOfTheProvider_DoesNotCreateFiles()
    {
        using var temp = new StorageDirectory();

        // Nothing could find the owner file of such a lease, nor remove it, so it would be left behind
        var leasePath = Path.Combine(
            temp.Path,
            "payload.blob@" + PersistentStorageHelper.FormatTimestamp(DateTime.UtcNow.AddMinutes(5)) + ".lock");

        PersistentStorageHelper.PublishLease(leasePath, () => File.WriteAllBytes(leasePath, [1]));

        Assert.Equal([leasePath], Directory.GetFiles(temp.Path));
    }

    [Fact]
    public void GetBlobs_OwnerFileOfLeaseThatWasNeverPublished_IsRemoved()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        // A process was terminated after it created the file, but before it gave the blob its lease
        var leasePath = CreateLeasePath(temp.Path);
        AddProcess(leasePath, holdProcess: false, out _);

        Assert.Single(Directory.GetFiles(temp.Path, "*.owner"));

        // Processes that do not run for long do not get to maintain the storage
        Assert.False(provider.TryGetBlob(out _));

        Assert.Empty(Directory.GetFiles(temp.Path, "*.owner"));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.process"));
    }

    [Fact]
    public void TryDelete_OwnerFileCannotBeRemoved_KeepsProcessFile()
    {
        // An open file can only be prevented from being removed on Windows
        Assert.SkipUnless(
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows),
            "Open files can only be prevented from being removed on Windows.");

        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], 60_000, out var blob));
        var owner = Assert.Single(Directory.GetFiles(temp.Path, "*.owner"));

        using (new FileStream(owner, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.True(blob.TryDelete());
        }

        // The file is still there, so the process still has an owner file that its lock is for
        Assert.True(File.Exists(owner));
        Assert.Single(Directory.GetFiles(temp.Path, "*.process"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Maintenance_OwnerFileOfLeaseThatNoLongerExistsOfRunningProcess_IsOnlyRemovedOnceItIsOld(bool old)
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], 60_000, out var blob));
        var leasePath = ((FileBlob)blob).FullPath;
        var owner = Assert.Single(GetOwnerFiles(temp.Path, leasePath));

        // The lease is gone, but the file could not be removed with it, such as because it was in use at the time
        File.Delete(leasePath);
        File.SetLastWriteTimeUtc(owner, old ? DateTime.UtcNow.AddMinutes(-10) : DateTime.UtcNow);

        PersistentStorageHelper.RemoveExpiredBlobs(temp.Path, 172800000, 60000);

        // A file that is new may be for a lease that is about to be published
        Assert.Equal(!old, File.Exists(owner));
        Assert.Equal(!old, Directory.GetFiles(temp.Path, "*.process").Length == 1);
    }

    [Fact]
    public void Maintenance_OwnerFilesRemovedByAnotherProcessAndByThisOne_ReleasesProcessFile()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], 1, out var first));
        Assert.True(provider.TryCreateBlob([4, 5, 6], 1, out var second));
        Thread.Sleep(50);
        var firstPath = ((FileBlob)first).FullPath;
        var secondPath = ((FileBlob)second).FullPath;

        // Another process expires the lease of the first, and removes its owner file, which this process does not see
        File.Delete(firstPath);
        File.Delete(Assert.Single(GetOwnerFiles(temp.Path, firstPath)));

        // The owner file of the second is one that is removed by this process, as its lease is gone, and it is old
        var owner = Assert.Single(GetOwnerFiles(temp.Path, secondPath));
        File.Delete(secondPath);
        File.SetLastWriteTimeUtc(owner, DateTime.UtcNow.AddMinutes(-10));

        PersistentStorageHelper.RemoveExpiredBlobs(temp.Path, 172800000, 60000);

        // The number of owner files that it has is corrected, even though it removed one itself
        Assert.Empty(GetFilesWithoutOwners(temp.Path));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.process"));
    }

    [Fact]
    public void PublishLease_DirectoryDidNotExistWhenFirstUsed_OwnsLeasesOnceItDoes()
    {
        using var temp = new StorageDirectory();

        var storage = Path.Combine(temp.Path, "storage");
        var missing = CreateLeasePath(storage);

        // Whether files in the directory can be locked cannot be told while it cannot be written to, which is not permanent
        PersistentStorageHelper.PublishLease(missing, () => { });
        Assert.False(Directory.Exists(storage));

        Directory.CreateDirectory(storage);
        var leasePath = CreateLeasePath(storage);

        PersistentStorageHelper.PublishLease(leasePath, () => File.WriteAllBytes(leasePath, [1]));

        Assert.Single(GetOwnerFiles(storage, leasePath));
        Assert.Single(Directory.GetFiles(storage, "*.process"));
    }

    [Fact]
    public void GetBlobs_LeaseOfProcessOfAnotherMachine_DoesNotReleaseLease()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out var created));
        var leasePath = LeaseAsAnotherProcess(((FileBlob)created).FullPath, holdProcess: false, out _);

        // The directory is shared with another machine, whose locks are not necessarily seen by this one, so the process
        // of the lease cannot be told to have exited, whether or not its file is locked here
        var thisMachine = PersistentStorageHelper.CreateToken().Substring(0, 16);
        var foreignMachine = thisMachine == "0000000000000000" ? "1111111111111111" : "0000000000000000";
        var foreign = foreignMachine + Guid.NewGuid().ToString("N").Remove(0, 16);
        var processPath = Path.Combine(temp.Path, foreign + ".process");

        File.WriteAllBytes(processPath, []);
        File.SetLastWriteTimeUtc(processPath, DateTime.UtcNow.AddMinutes(-10));
        File.Move(Assert.Single(GetOwnerFiles(temp.Path, leasePath)), leasePath + "." + foreign + ".owner");

        foreach (var local in Directory.GetFiles(temp.Path, "*.process").Where(path => path != processPath))
        {
            File.Delete(local);
        }

        Assert.False(provider.TryGetBlob(out _));
        PersistentStorageHelper.RemoveExpiredBlobs(temp.Path, 172800000, 60000);

        Assert.Equal([leasePath], GetFilesWithoutOwners(temp.Path));
        Assert.True(File.Exists(processPath));
    }

    [Fact]
    public void Maintenance_SeveralLeasesHaveExpired_ReleasesThemAndRemovesTheirOwnerFiles()
    {
        using var temp = new StorageDirectory();
        using var provider = new FileBlobProvider(temp.Path);

        var blobs = new List<string>();

        for (var i = 0; i < 5; i++)
        {
            Assert.True(provider.TryCreateBlob([1, 2, 3], out var created));
            var blobPath = ((FileBlob)created).FullPath;
            var expired = blobPath +
                "@" +
                PersistentStorageHelper.FormatTimestamp(DateTime.UtcNow.AddMinutes(-5)) +
                ".lock";

            LeaseAsAnotherProcess(blobPath, holdProcess: true, out var process, expired);
            process!.Dispose();

            blobs.Add(blobPath);
        }

        Assert.Equal(5, Directory.GetFiles(temp.Path, "*.owner").Length);

        PersistentStorageHelper.RemoveExpiredBlobs(temp.Path, 172800000, 60000);

        Assert.Equal(
            blobs.OrderBy(path => path, StringComparer.Ordinal),
            GetFilesWithoutOwners(temp.Path).OrderBy(path => path, StringComparer.Ordinal));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.owner"));
    }

    private static FileStream OpenProcessFile(string directory)
    {
        var path = Directory.GetFiles(directory, "*.process").Single();
        return new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    private static string CreateLeasePath(string directory)
        => Path.Combine(directory, PersistentStorageHelper.GetUniqueFileName(".blob")) +
            "@" +
            PersistentStorageHelper.FormatTimestamp(DateTime.UtcNow.AddMinutes(5)) +
            ".lock";

    private static string[] GetOwnerFiles(string directory, string leasePath)
        => Directory.GetFiles(directory, Path.GetFileName(leasePath) + ".*.owner");

    private static void AddProcess(string leasePath, bool holdProcess, out FileStream? process)
    {
        // The other process records that it took the lease, and holds the lock on its file until it exits
        var token = PersistentStorageHelper.CreateToken();

        var processPath = Path.Combine(Path.GetDirectoryName(leasePath)!, token + ".process");

        // The files of processes are only removed once they have been there for a while
        File.WriteAllBytes(processPath, []);
        File.SetLastWriteTimeUtc(processPath, DateTime.UtcNow.AddMinutes(-10));

        process = new FileStream(processPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        File.WriteAllBytes(leasePath + "." + token + ".owner", []);

        if (!holdProcess)
        {
            // The process has exited, so the operating system has released the lock
            process.Dispose();
            process = null;
        }
    }

    private static string LeaseAsAnotherProcess(
        string blobPath,
        bool holdProcess,
        out FileStream? process,
        string? leasePath = null)
    {
        leasePath ??= blobPath + "@" + PersistentStorageHelper.FormatTimestamp(DateTime.UtcNow.AddMinutes(5)) + ".lock";
        File.Move(blobPath, leasePath);

        AddProcess(leasePath, holdProcess, out process);

        return leasePath;
    }

    private static string[] GetFilesWithoutOwners(string path)
    {
        var files = Directory.GetFiles(path);
        return [.. files.Where(file => !PersistentStorageHelper.IsOwnershipFileName(Path.GetFileName(file)))];
    }

#if NET
    private static FileBlobProvider CreateProvider(string path, PersistentStorageHelper.DirectoryOwnershipChecks ownershipChecks)
        => new(
            path,
            checkPermissions: true,
            maxSizeInBytes: 1024,
            maintenancePeriodInMilliseconds: int.MaxValue,
            retentionPeriodInMilliseconds: 172800000,
            writeTimeoutInMilliseconds: 60000,
            ownershipChecks);

    private static PersistentStorageHelper.DirectoryOwnershipChecks CreateOwnershipChecks(string ownedDirectory, Func<string, bool> canChangeTimestamps)
    {
        using var archive = new MemoryStream();
        using (var writer = new TarWriter(archive, TarEntryFormat.Pax, leaveOpen: true))
        {
            writer.WriteEntry(ownedDirectory, entryName: "directory");
        }

        archive.Position = 0;
        using var reader = new TarReader(archive);
        var entry = Assert.IsType<PaxTarEntry>(reader.GetNextEntry());
        var uid = unchecked((uint)entry.Uid).ToString(CultureInfo.InvariantCulture);

        // Only the reported namespace and the timestamp probe are simulated. The provider walks real, private directories.
        return new(
            path => path switch
            {
                "/proc/sys/kernel/overflowuid" => uid,
                "/proc/self/uid_map" => $"{uid} {uid} 1",
                _ => throw new InvalidOperationException($"Unexpected proc file '{path}'."),
            },
            canChangeTimestamps);
    }

    [UnsupportedOSPlatform("windows")]
    private static void CreateDirectory(string path, UnixFileMode mode)
    {
        // The mode is set after the directory is created, as the mode it is created with is restricted by the umask
        Directory.CreateDirectory(path);
        File.SetUnixFileMode(path, mode);
    }
#endif
}

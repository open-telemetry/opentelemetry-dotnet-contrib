// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace OpenTelemetry.PersistentStorage.FileSystem.Tests;

/// <summary>
/// Tests that a lease is released when the process that took it ends, using a real child process.
/// </summary>
/// <remarks>
/// The child process is another run of the test application that only runs <see cref="LeaseChild"/>.
/// </remarks>
public class ChildProcessLeaseTests
{
    private const string ChildDirectoryVariable = "OTEL_PERSISTENT_STORAGE_TESTS_LEASE_CHILD_DIRECTORY";
    private const string ReaderDirectoryVariable = "OTEL_PERSISTENT_STORAGE_TESTS_READER_CHILD_DIRECTORY";
    private const string LeaseChildMethod = nameof(LeaseChild);
    private const string ReaderChildMethod = nameof(ReaderChild);
    private const string ReadyFileName = "child.ready";
    private const string ResultFileName = "reader.result";
    private const string ExitFileName = "child.exit";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    [Fact]
    public void Lease_ProcessExits_LeaseIsReleased()
    {
        using var directory = new StorageDirectory();
        using var provider = new FileBlobProvider(directory.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out var created));
        var blobPath = ((FileBlob)created).FullPath;

        using var child = StartChild(directory.Path);

        WaitFor(() => File.Exists(Path.Combine(directory.Path, ReadyFileName)), child);

        // The lease has not expired and is not released while the process that took it is running
        Assert.False(provider.TryGetBlob(out _));
        Assert.Single(Directory.GetFiles(directory.Path, "*.lock"));

        // The process is allowed to finish normally
        File.WriteAllText(Path.Combine(directory.Path, ExitFileName), string.Empty);
        WaitForExit(child);

        AssertLeaseIsReleased(provider, blobPath);
    }

    [Fact]
    public void Lease_ProcessIsKilled_LeaseIsReleased()
    {
        using var directory = new StorageDirectory();
        using var provider = new FileBlobProvider(directory.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out var created));
        var blobPath = ((FileBlob)created).FullPath;

        using var child = StartChild(directory.Path);

        WaitFor(() => File.Exists(Path.Combine(directory.Path, ReadyFileName)), child);

        Assert.False(provider.TryGetBlob(out _));
        Assert.Single(Directory.GetFiles(directory.Path, "*.lock"));

        // The process does not get the chance to release anything
        child.Process.Kill();
        WaitForExit(child);

        AssertLeaseIsReleased(provider, blobPath);
    }

    [Fact]
    public void Lease_ReaderCannotTellThatLocksAreEnforced_DoesNotReleaseLease()
    {
        Assert.SkipWhen(
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows),
            "Locking files can only be turned off on Unix.");

        using var directory = new StorageDirectory();
        using var provider = new FileBlobProvider(directory.Path);

        Assert.True(provider.TryCreateBlob([1, 2, 3], out _));

        using var owner = StartChild(directory.Path, LeaseChildMethod, ChildDirectoryVariable);

        WaitFor(() => File.Exists(Path.Combine(directory.Path, ReadyFileName)), owner);

        // A process that does not lock files cannot tell that the file of the process that took the lease is locked
        using var reader = StartChild(
            directory.Path,
            ReaderChildMethod,
            ReaderDirectoryVariable,
            ("DOTNET_SYSTEM_IO_DISABLEFILELOCKING", "1"));

        WaitForExit(reader);

        Assert.Equal("False", File.ReadAllText(Path.Combine(directory.Path, ResultFileName)));
        Assert.Single(Directory.GetFiles(directory.Path, "*.lock"));

        File.WriteAllText(Path.Combine(directory.Path, ExitFileName), string.Empty);
        WaitForExit(owner);
    }

    /// <summary>
    /// Looks for a blob in the directory when run by <see cref="StartChild"/>, and does nothing otherwise.
    /// </summary>
    [Fact]
    public void ReaderChild()
    {
        var directory = Environment.GetEnvironmentVariable(ReaderDirectoryVariable);

        if (string.IsNullOrEmpty(directory))
        {
            return;
        }

        using var provider = new FileBlobProvider(directory);

        var found = provider.TryGetBlob(out _);

        File.WriteAllText(Path.Combine(directory, ResultFileName), found.ToString());
    }

    /// <summary>
    /// Takes a lease on the blob in the directory when run by <see cref="StartChild"/>, and does nothing otherwise.
    /// </summary>
    [Fact]
    public void LeaseChild()
    {
        var directory = Environment.GetEnvironmentVariable(ChildDirectoryVariable);

        if (string.IsNullOrEmpty(directory))
        {
            return;
        }

        using var provider = new FileBlobProvider(directory);

        Assert.True(provider.TryGetBlob(out var blob));
        Assert.True(blob.TryLease(60 * 60 * 1000));

        File.WriteAllText(Path.Combine(directory, ReadyFileName), string.Empty);

        // The lease is held until the process is told to finish or is killed
        var exitFile = Path.Combine(directory, ExitFileName);
        var deadline = DateTime.UtcNow + Timeout;

        while (!File.Exists(exitFile) && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(50);
        }

        GC.KeepAlive(blob);
    }

    private static void AssertLeaseIsReleased(FileBlobProvider provider, string blobPath)
    {
        // The lease was for an hour, so it has not expired
        Assert.True(provider.TryGetBlob(out var blob));
        Assert.Equal(blobPath, ((FileBlob)blob).FullPath);
        Assert.True(blob.TryRead(out var content));
        Assert.Equal([1, 2, 3], content);
    }

    private static ChildProcess StartChild(
        string directory,
        string childMethod = LeaseChildMethod,
        string directoryVariable = ChildDirectoryVariable,
        params (string Name, string Value)[] variables)
    {
#if NET
        var processPath = Environment.ProcessPath!;
#else
        using var current = Process.GetCurrentProcess();
        var processPath = current.MainModule!.FileName;
#endif
        var entryAssembly = Assembly.GetEntryAssembly()!.Location;
        var method = $"{typeof(ChildProcessLeaseTests).FullName}.{childMethod}";
        var arguments = $"-noLogo -method \"{method}\"";

        // The test application is run by the dotnet host when it is not an executable
        if (string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            arguments = $"\"{entryAssembly}\" {arguments}";
        }

        var startInfo = new ProcessStartInfo(processPath, arguments)
        {
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };

        startInfo.EnvironmentVariables[directoryVariable] = directory;

        foreach (var (name, value) in variables)
        {
            startInfo.EnvironmentVariables[name] = value;
        }

        var child = new ChildProcess(startInfo);
        var process = child.Process;

        try
        {
            // The output is discarded, but must be read so that the process cannot be blocked writing it
            process.OutputDataReceived += (_, _) => { };
            process.ErrorDataReceived += (_, _) => { };

            Assert.True(process.Start());
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            return child;
        }
        catch
        {
            // The process does not outlive the test if it could not be set up
            child.Dispose();
            throw;
        }
    }

    private static void WaitFor(Func<bool> condition, ChildProcess childProcess)
    {
        var child = childProcess.Process;
        var deadline = DateTime.UtcNow + Timeout;

        while (!condition())
        {
            if (child.HasExited)
            {
                Assert.Fail($"The child process exited with code {child.ExitCode} before it took the lease.");
            }

            Assert.True(DateTime.UtcNow < deadline, "The child process did not take the lease in time.");
            Thread.Sleep(50);
        }
    }

    private static void WaitForExit(ChildProcess childProcess)
    {
        var child = childProcess.Process;
        Assert.True(child.WaitForExit((int)Timeout.TotalMilliseconds), "The child process did not exit in time.");
        child.WaitForExit();
    }

    /// <summary>
    /// A child process that is ended when it is disposed, so that it does not keep holding files if a test fails.
    /// </summary>
    private sealed class ChildProcess(ProcessStartInfo startInfo) : IDisposable
    {
        public Process Process { get; } = new Process { StartInfo = startInfo };

        public void Dispose()
        {
            try
            {
                if (!this.Process.HasExited)
                {
                    this.Process.Kill();
                    this.Process.WaitForExit((int)Timeout.TotalMilliseconds);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // The process was never started, or has already exited
            }
            finally
            {
                this.Process.Dispose();
            }
        }
    }
}

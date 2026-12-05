// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Exporter.Geneva.MsgPack;
using OpenTelemetry.Logs;
using OpenTelemetry.Resources;

namespace OpenTelemetry.Exporter.Geneva.Tests;

public class MsgPackLogExporterTests : IDisposable
{
    private readonly Socket? server;
    private readonly string path = string.Empty;
    private readonly string connectionString = string.Empty;

    public MsgPackLogExporterTests()
    {
        this.server = null;
        this.path = string.Empty;

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            this.connectionString = "EtwSession=OpenTelemetry";
        }
        else
        {
            this.path = GenerateTempFilePath();
            this.connectionString = "Endpoint=unix:" + this.path;
            var endpoint = new UnixDomainSocketEndPoint(this.path);
            this.server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.IP);
            this.server.Bind(endpoint);
            this.server.Listen(1);
        }
    }

    public void Dispose()
    {
        this.server?.Dispose();
        try
        {
            File.Delete(this.path);
        }
        catch
        {
        }
    }

    [Fact]
    public void StringSizeLimit_Default_Success()
    {
        var exporterOptions = new GenevaExporterOptions
        {
            ConnectionString = this.connectionString,
        };
        using var exporter = new MsgPackLogExporter(exporterOptions, () => Resource.Empty);
    }

    [Fact]
    public void StringSizeLimit_Valid_Success()
    {
        var exporterOptions = new GenevaExporterOptions
        {
            ConnectionString = this.connectionString + ";PrivatePreviewLogMessagePackStringSizeLimit=65360",
        };
        using var exporter = new MsgPackLogExporter(exporterOptions, () => Resource.Empty);
    }

    [Fact]
    public void RentBuffer_AfterDispose_ThrowsObjectDisposedException()
    {
        var exporter = new MsgPackLogExporter(new() { ConnectionString = this.connectionString }, () => Resource.Empty);
        exporter.RentBuffer().Return();
        exporter.Dispose();

        Assert.Throws<ObjectDisposedException>(() => exporter.RentBuffer());
    }

    [Fact]
    public void RentBuffer_ReusesDistinctOverflowLeasesWhilePrimarySlotsAreBusy()
    {
        using var exporter = new MsgPackLogExporter(new() { ConnectionString = this.connectionString }, () => Resource.Empty);

        // The primary slot count is twice the processor count rounded up to a power of two.
        // Keep those leases active across both bursts so only overflow buffers can be reused.
        var held = Enumerable.Range(0, 4 * Environment.ProcessorCount).Select(_ => exporter.RentBuffer()).ToArray();
        const int burstSize = MsgPackLogExporter.MaxIdleOverflowBuffers + 1;
        var first = Enumerable.Range(0, burstSize).Select(_ => exporter.RentBuffer()).ToArray();
        foreach (var buffer in first)
        {
            buffer.Return();
        }

        var second = Enumerable.Range(0, burstSize).Select(_ => exporter.RentBuffer()).ToArray();
        Assert.Equal(burstSize, second.Distinct().Count());
        Assert.Empty(held.Intersect(second));
        Assert.Equal(MsgPackLogExporter.MaxIdleOverflowBuffers, first.Intersect(second).Count());
        foreach (var buffer in second.Concat(held))
        {
            buffer.Return();
        }
    }

    [Fact]
    public void Export_RejectsOnlyRecordsOverThePayloadLimit()
    {
        var options = new GenevaExporterOptions
        {
            ConnectionString = this.connectionString + ";PrivatePreviewLogMessagePackStringSizeLimit=65360",
        };
        using var exporter = new MsgPackLogExporter(options, () => Resource.Empty);
        using var receiver = this.server?.Accept();
        List<LogRecord> records = [];
        using var factory = LoggerFactory.Create(builder => builder.AddOpenTelemetry(o => o.AddInMemoryExporter(records)));
        var logger = factory.CreateLogger("SizeLimit");
        List<ArraySegment<byte>> sent = [];
        exporter.DataTransportListener = sent.Add;
        var logPadding = LoggerMessage.Define<string>(LogLevel.Information, default, "{Padding}");
        logPadding(logger, "x", null);
        using var sample = new Batch<LogRecord>([records[0]], 1);
        Assert.Equal(ExportResult.Success, exporter.Export(sample));
        var overhead = Assert.Single(sent).Count - 1;
        sent.Clear();

        var padding = new string('x', MsgPackLogExporter.BUFFER_SIZE - overhead);
        logPadding(logger, padding + "x", null);
        logPadding(logger, padding, null);
        using var batch = new Batch<LogRecord>([records[1], records[2]], 2);
        Assert.Equal(ExportResult.Failure, exporter.Export(batch));
        Assert.Equal(MsgPackLogExporter.BUFFER_SIZE, Assert.Single(sent).Count);
    }

    [Fact]
    public async Task FirstExportDoesNotBlockAnotherExportFromResourceCallback()
    {
        List<LogRecord> records = [];
        using var factory = LoggerFactory.Create(builder => builder.AddOpenTelemetry(o => o.AddInMemoryExporter(records)));
        LoggerMessage.Define(LogLevel.Information, default, "test")(factory.CreateLogger("Reentrant"), null);
        using var outer = new Batch<LogRecord>([records[0]], 1);
        using var inner = new Batch<LogRecord>([records[0]], 1);
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workerReady = new ManualResetEventSlim();
        using var startNested = new ManualResetEventSlim();
        using var completed = new ManualResetEventSlim();
        var completedInsideCallback = false;
        var callbacks = 0;
        Resource GetResource()
        {
            if (Interlocked.Increment(ref callbacks) == 1)
            {
                startNested.Set();
                completedInsideCallback = completed.Wait(TimeSpan.FromSeconds(5), cancellationToken);
            }

            return Resource.Empty;
        }

        using var exporter = new MsgPackLogExporter(new() { ConnectionString = this.connectionString }, GetResource);
        using var receiver = this.server?.Accept();
        var nested = Task.Factory.StartNew(
            () =>
            {
                workerReady.Set();
                startNested.Wait(cancellationToken);
                try
                {
                    return exporter.Export(inner);
                }
                finally
                {
                    completed.Set();
                }
            },
            cancellationToken,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        ExportResult nestedResult;
        try
        {
            workerReady.Wait(cancellationToken);
            Assert.Equal(ExportResult.Success, exporter.Export(outer));
        }
        finally
        {
            startNested.Set();
            nestedResult = await nested;
        }

        Assert.Equal(ExportResult.Success, nestedResult);
        Assert.True(completedInsideCallback, "Nested export could not finish until resource initialization returned.");
    }

    private static string GenerateTempFilePath()
    {
        while (true)
        {
            var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            if (!File.Exists(path))
            {
                return path;
            }
        }
    }
}

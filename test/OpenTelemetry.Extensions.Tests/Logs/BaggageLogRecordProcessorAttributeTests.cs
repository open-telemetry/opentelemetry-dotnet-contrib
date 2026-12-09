// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections;
using System.Globalization;
using System.Net;
#if NETFRAMEWORK
using System.Net.Http;
#endif
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;

namespace OpenTelemetry.Extensions.Tests.Logs;

public class BaggageLogRecordProcessorAttributeTests
{
    private const string EmitLogEventAttributesKey = "OTEL_DOTNET_EXPERIMENTAL_OTLP_EMIT_EVENT_LOG_ATTRIBUTES";

    [Fact]
    public void ApplicationAttributeTakesPrecedenceOverBaggageEntryWithTheSameKey()
    {
        var logRecord = LogWithBaggage(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["UserId"] = "FROM-BAGGAGE",
                ["tenant"] = "contoso",
            },
            options => options.AddBaggageProcessor());

        Assert.NotNull(logRecord.Attributes);

        var userId = Assert.Single(logRecord.Attributes, kv => kv.Key == "UserId");
        Assert.Equal("LEGIT-USER", userId.Value);
        Assert.Contains(logRecord.Attributes, kv => kv.Key == "tenant" && (string?)kv.Value == "contoso");
    }

    [Fact]
    public void BaggageEntriesAreAppendedAfterTheRecordAttributes()
    {
        var logRecord = LogWithBaggage(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["tenant"] = "contoso",
            },
            options => options.AddBaggageProcessor());

        Assert.NotNull(logRecord.Attributes);
        Assert.Equal(["UserId", "tenant"], logRecord.Attributes.Select(kv => kv.Key));
    }

    [Fact]
    public void RejectAllPredicateCopiesNoBaggage()
    {
        var logRecord = LogWithBaggage(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["UserId"] = "FROM-BAGGAGE",
                ["session-token"] = "secret",
            },
            options => options.AddBaggageProcessor(_ => false));

        var attributes = logRecord.Attributes ?? [];

        Assert.DoesNotContain(attributes, kv => kv.Key == "session-token");
        Assert.Equal(["LEGIT-USER"], attributes.Where(kv => kv.Key == "UserId").Select(kv => (string?)kv.Value));
    }

    [Fact]
    public void ScopeValueTakesPrecedenceOverBaggageEntryWithTheSameKey()
    {
        var logRecord = LogWithBaggage(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["enduser.id"] = "FROM-BAGGAGE",
                ["tenant"] = "contoso",
            },
            options =>
            {
                options.IncludeScopes = true;
                options.AddBaggageProcessor();
            },
            scope: new Dictionary<string, object>(StringComparer.Ordinal) { ["enduser.id"] = "LEGIT-USER" });

        Assert.NotNull(logRecord.Attributes);
        Assert.Equal(["UserId", "tenant"], logRecord.Attributes.Select(kv => kv.Key));
    }

    [Fact]
    public void DeferredScopeIsLeftForDownstreamReaders()
    {
        var scope = new DeferredScope();
        var logRecord = LogWithBaggage(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["baggage.workspace"] = "workbench" },
            options =>
            {
                options.IncludeScopes = true;
                options.AddBaggageProcessor();
            },
            scope);

        Assert.Equal(0, scope.EnumerationCount);

        var scopeValues = new List<KeyValuePair<string, object?>>();
        logRecord.ForEachScope(
            static (recordScope, values) =>
            {
                foreach (var item in recordScope)
                {
                    values.Add(item);
                }
            },
            scopeValues);
        Assert.Equal(new("app.workspace", "studio"), Assert.Single(scopeValues));
        Assert.Equal(1, scope.EnumerationCount);
        Assert.NotNull(logRecord.Attributes);
        Assert.Equal(["UserId"], logRecord.Attributes.Select(kv => kv.Key));
    }

    [Fact]
    public void ScalarScopesDoNotUseAnOtlpAttributeSlot()
    {
        var logRecord = LogWithBaggage(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["baggage.workspace"] = "workbench" },
            options =>
            {
                options.IncludeScopes = true;
                options.AddBaggageProcessor();
            },
            scope: "workspace operation",
            configuration: new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["OTEL_LOGRECORD_ATTRIBUTE_COUNT_LIMIT"] = "2",
            });

        Assert.NotNull(logRecord.Attributes);
        Assert.Equal(["UserId", "baggage.workspace"], logRecord.Attributes.Select(kv => kv.Key));
    }

    [Fact]
    public void LogRecordIsPassedOnWithoutBaggageWhenReadingTheScopesThrows()
    {
        var logRecord = LogWithBaggage(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["tenant"] = "contoso",
            },
            options =>
            {
                options.IncludeScopes = true;
                options.AddBaggageProcessor();
            },
            scope: new ThrowingScope());

        Assert.NotNull(logRecord.Attributes);
        Assert.Equal(["UserId"], logRecord.Attributes.Select(kv => kv.Key));
    }

    [Theory]
    [InlineData(null, null, 128)]
    [InlineData("16", null, 16)]
    [InlineData(null, "32", 32)]
    [InlineData("16", "32", 16)]
    [InlineData("invalid", "32", 32)]
    public void BaggageEntriesDoNotPushScopeValuesOverTheAttributeCountLimit(
        string? logRecordAttributeCountLimit,
        string? attributeCountLimit,
        int expectedAttributeCountLimit)
    {
        var scope = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["enduser.id"] = "LEGIT-USER",
            ["tenant"] = "contoso",
        };

        var logRecord = LogWithBaggage(
            Enumerable.Range(0, 180).ToDictionary(i => $"allow{i}", _ => "1", StringComparer.Ordinal),
            options =>
            {
                options.IncludeScopes = true;
                options.AddBaggageProcessor();
            },
            scope,
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["OTEL_LOGRECORD_ATTRIBUTE_COUNT_LIMIT"] = logRecordAttributeCountLimit,
                ["OTEL_ATTRIBUTE_COUNT_LIMIT"] = attributeCountLimit,
            });

        Assert.NotNull(logRecord.Attributes);
        Assert.Equal("UserId", logRecord.Attributes[0].Key);

        // Exporters write the scope values after the attributes
        Assert.Equal(expectedAttributeCountLimit - scope.Count, logRecord.Attributes.Count);
    }

    [Fact]
    public void BaggageEntriesAreNotAddedWhenTheLogRecordIsAtTheAttributeCountLimit()
    {
        var logRecord = LogWithBaggage(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["tenant"] = "contoso",
            },
            options =>
            {
                options.IncludeScopes = true;
                options.AddBaggageProcessor();
            },
            new Dictionary<string, object>(StringComparer.Ordinal) { ["enduser.id"] = "LEGIT-USER" },
            new Dictionary<string, string?>(StringComparer.Ordinal) { ["OTEL_LOGRECORD_ATTRIBUTE_COUNT_LIMIT"] = "2" });

        Assert.NotNull(logRecord.Attributes);
        Assert.Equal(["UserId"], logRecord.Attributes.Select(kv => kv.Key));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BaggageEntriesLeaveRoomForTheExceptionAndConfiguredEventIdAttributes(bool emitEventId)
    {
        var logRecord = LogWithBaggage(
            Enumerable.Range(0, 180).ToDictionary(i => $"allow{i}", _ => "1", StringComparer.Ordinal),
            options => options.AddBaggageProcessor(),
            configuration: new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                [EmitLogEventAttributesKey] = emitEventId ? "true" : "false",
            },
            eventId: new EventId(1),
            exception: new InvalidOperationException());

        Assert.NotNull(logRecord.Attributes);
        Assert.Equal(128 - 3 - (emitEventId ? 1 : 0), logRecord.Attributes.Count);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void OtlpExportKeepsBaggageThatFitsAlongsideRecordAndScopeAttributes(bool emitEventId, bool includeFormattedMessage)
    {
        using var handler = new CapturingOtlpHandler();
        using var client = new HttpClient(handler, disposeHandler: false);

        var attributeCountLimit = 3 + (emitEventId ? 1 : 0) + (includeFormattedMessage ? 1 : 0);
        LogWithBaggage(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["baggage.workspace"] = "workbench" },
            options =>
            {
                options.IncludeScopes = true;
                options.IncludeFormattedMessage = includeFormattedMessage;
                options.AddBaggageProcessor();
                options.AddOtlpExporter((exporterOptions, processorOptions) =>
                {
                    exporterOptions.Protocol = OtlpExportProtocol.HttpProtobuf;
                    exporterOptions.HttpClientFactory = () => client;
                    processorOptions.ExportProcessorType = ExportProcessorType.Simple;
                });
            },
            scope: new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["app.workspace"] = "studio",
                ["{OriginalFormat}"] = "workspace scope",
            },
            configuration: new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["OTEL_LOGRECORD_ATTRIBUTE_COUNT_LIMIT"] = attributeCountLimit.ToString(CultureInfo.InvariantCulture),
                [EmitLogEventAttributesKey] = emitEventId ? "true" : "false",
            },
            eventId: new EventId(4),
            attributes: [new("app.area", "planning"), new("{OriginalFormat}", "workspace record")]);

        // Each asserted key is unique in this protobuf payload.
        var payload = Encoding.UTF8.GetString(Assert.IsType<byte[]>(handler.RequestPayload));
        Assert.Contains("app.area", payload, StringComparison.Ordinal);
        Assert.Contains("app.workspace", payload, StringComparison.Ordinal);
        Assert.Contains("baggage.workspace", payload, StringComparison.Ordinal);
        Assert.Equal(emitEventId, payload.Contains("logrecord.event.id"));
        Assert.Equal(includeFormattedMessage, payload.Contains("{OriginalFormat}"));
    }

    private static LogRecord LogWithBaggage(
        Dictionary<string, string> baggage,
        Action<OpenTelemetryLoggerOptions> configure,
        object? scope = null,
        Dictionary<string, string?>? configuration = null,
        EventId eventId = default,
        Exception? exception = null,
        IReadOnlyList<KeyValuePair<string, object?>>? attributes = null)
    {
        var previousBaggage = Baggage.Current;

        try
        {
            Baggage.Current = Baggage.Create(baggage);

            var logRecords = new List<LogRecord>();
            using (var loggerFactory = LoggerFactory.Create(builder =>
            {
                if (configuration != null)
                {
                    builder.Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(configuration).Build());
                }

                builder
                    .AddOpenTelemetry(options =>
                    {
                        configure(options);
                        options.AddInMemoryExporter(logRecords);
                    })
                    .AddFilter("*", LogLevel.Trace);
            }))
            {
                var logger = loggerFactory.CreateLogger(nameof(BaggageLogRecordProcessorAttributeTests));
                var state = attributes ?? [new("UserId", "LEGIT-USER")];

                using (scope != null ? logger.BeginScope(scope) : null)
                {
                    logger.Log(LogLevel.Information, eventId, state, exception, (_, _) => "user performed an action");
                }
            }

            return Assert.Single(logRecords);
        }
        finally
        {
            Baggage.Current = previousBaggage;
        }
    }

    private sealed class DeferredScope : IEnumerable<KeyValuePair<string, object?>>
    {
        public int EnumerationCount { get; private set; }

        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator()
        {
            this.EnumerationCount++;
            yield return new("app.workspace", "studio");
        }

        IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();
    }

    private sealed class ThrowingScope : IReadOnlyList<KeyValuePair<string, object?>>
    {
        public int Count => 1;

        public KeyValuePair<string, object?> this[int index]
            => throw new InvalidOperationException("The scope cannot be read.");

        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator()
            => throw new InvalidOperationException("The scope cannot be read.");

        IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();
    }

    private sealed class CapturingOtlpHandler : HttpMessageHandler
    {
        public byte[]? RequestPayload { get; private set; }

#if NET
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
            => this.SendAsync(request, cancellationToken).GetAwaiter().GetResult();
#endif

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content is { } content)
            {
#if NET
                this.RequestPayload = await content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
#else
                cancellationToken.ThrowIfCancellationRequested();
                this.RequestPayload = await content.ReadAsByteArrayAsync().ConfigureAwait(false);
#endif
            }

            return new(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
        }
    }
}

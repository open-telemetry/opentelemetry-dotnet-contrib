// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Logs;

namespace OpenTelemetry.Extensions.Tests.Logs;

public class BaggageLogRecordProcessorAttributeTests
{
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

    [Fact]
    public void BaggageEntriesLeaveRoomForTheExceptionAndEventIdAttributes()
    {
        var logRecord = LogWithBaggage(
            Enumerable.Range(0, 180).ToDictionary(i => $"allow{i}", _ => "1", StringComparer.Ordinal),
            options => options.AddBaggageProcessor(),
            eventId: new EventId(1),
            exception: new InvalidOperationException());

        Assert.NotNull(logRecord.Attributes);

        // Exporters add exception.type, exception.message, exception.stacktrace and logrecord.event.id
        Assert.Equal(128 - 4, logRecord.Attributes.Count);
    }

    private static LogRecord LogWithBaggage(
        Dictionary<string, string> baggage,
        Action<OpenTelemetryLoggerOptions> configure,
        object? scope = null,
        Dictionary<string, string?>? configuration = null,
        EventId eventId = default,
        Exception? exception = null)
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
                var state = new List<KeyValuePair<string, object?>> { new("UserId", "LEGIT-USER") };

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
}

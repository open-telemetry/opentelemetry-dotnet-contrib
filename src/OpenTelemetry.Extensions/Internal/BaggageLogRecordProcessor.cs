// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using OpenTelemetry.Logs;

namespace OpenTelemetry.Extensions.Internal;

internal sealed class BaggageLogRecordProcessor : BaseProcessor<LogRecord>
{
    // The default of OTEL_LOGRECORD_ATTRIBUTE_COUNT_LIMIT
    public const int DefaultAttributeCountLimit = 128;

    // The attributes which exporters add ahead of those of the log record:
    // exception.type, exception.message and exception.stacktrace for its
    // exception, and logrecord.event.id for its event ID
    private const int ExceptionAttributeCount = 3;
    private const int EventIdAttributeCount = 1;

    private const string OriginalFormatKey = "{OriginalFormat}";

    private readonly Predicate<string> baggageKeyPredicate;
    private readonly int attributeCountLimit;
    private readonly bool emitLogEventAttributes;

    public BaggageLogRecordProcessor(
        Predicate<string> baggageKeyPredicate,
        int attributeCountLimit,
        bool emitLogEventAttributes)
    {
        this.baggageKeyPredicate = baggageKeyPredicate ?? throw new ArgumentNullException(nameof(baggageKeyPredicate));
        this.attributeCountLimit = attributeCountLimit;
        this.emitLogEventAttributes = emitLogEventAttributes;
    }

    public static Predicate<string> AllowAllBaggageKeys => static (_) => true;

    public override void OnEnd(LogRecord data)
    {
        var baggage = Baggage.Current;

        if (data != null && baggage.Count > 0)
        {
            this.AddBaggage(data, baggage);
        }
    }

    private static int CountRecordAttributes(LogRecord data, IReadOnlyList<KeyValuePair<string, object?>>? attributes)
    {
        var count = attributes?.Count ?? 0;
        if (attributes != null && data.FormattedMessage == null)
        {
            // OTLP uses the original message template as the body when the record has no formatted message.
            for (var i = 0; i < attributes.Count; i++)
            {
                var attribute = attributes[i];
                if (attribute.Value is string && string.Equals(attribute.Key, OriginalFormatKey, StringComparison.Ordinal))
                {
                    count--;
                }
            }
        }

        return count;
    }

    private static bool ContainsKey(IReadOnlyList<KeyValuePair<string, object?>>? attributes, string key)
    {
        if (attributes != null)
        {
            for (var i = 0; i < attributes.Count; i++)
            {
                if (string.Equals(attributes[i].Key, key, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private void AddBaggage(LogRecord data, Baggage baggage)
    {
        // OTLP writes scope attributes after record attributes. Reserve their
        // slots so that adding baggage cannot displace them.
        var recordAttributes = data.Attributes;
        var room = Math.Max(0, this.attributeCountLimit - CountRecordAttributes(data, recordAttributes))
            - (data.Exception != null ? ExceptionAttributeCount : 0)
            - (this.emitLogEventAttributes && data.EventId.Id != 0 ? EventIdAttributeCount : 0);
        if (room <= 0)
        {
            return;
        }

        var scopeBudget = new ScopeAttributeBudget(room);
        try
        {
            data.ForEachScope(static (scope, budget) => budget.Reserve(scope), scopeBudget);
        }
#pragma warning disable CA1031 // Do not catch general exception types
        catch (Exception ex)
#pragma warning restore CA1031 // Do not catch general exception types
        {
            // Leave the record for downstream processors if a scope cannot be read.
            OpenTelemetryExtensionsEventSource.Log.BaggageLogRecordScopeException(ex);
            return;
        }

        room = scopeBudget.Remaining;
        if (room == 0)
        {
            return;
        }

        List<KeyValuePair<string, object?>>? attributes = null;
        foreach (var entry in baggage)
        {
            if (!this.baggageKeyPredicate(entry.Key)
                || ContainsKey(recordAttributes, entry.Key)
                || scopeBudget.ContainsKey(entry.Key))
            {
                continue;
            }

            if (attributes == null)
            {
                attributes = new((recordAttributes?.Count ?? 0) + Math.Min(room, baggage.Count));
                if (recordAttributes != null)
                {
                    attributes.AddRange(recordAttributes);
                }
            }

            attributes.Add(new(entry.Key, entry.Value));
            if (--room == 0)
            {
                break;
            }
        }

        if (attributes != null)
        {
            data.Attributes = attributes;
        }
    }

    private sealed class ScopeAttributeBudget(int remaining)
    {
        private HashSet<string>? keys;

        public int Remaining { get; private set; } = remaining;

        public bool ContainsKey(string key) => this.keys?.Contains(key) == true;

        public void Reserve(LogRecordScope scope)
        {
            if (this.Remaining == 0)
            {
                return;
            }

            if (scope.Scope is IReadOnlyList<KeyValuePair<string, object?>> list)
            {
                // Like the SDK, read structured list scopes through the indexer.
                for (var i = 0; this.Remaining > 0 && i < list.Count; i++)
                {
                    this.ReserveKey(list[i].Key);
                }
            }
            else if (scope.Scope is IReadOnlyDictionary<string, object?> dictionary)
            {
                foreach (var key in dictionary.Keys)
                {
                    this.ReserveKey(key);
                    if (this.Remaining == 0)
                    {
                        break;
                    }
                }
            }
            else if (scope.Scope is IEnumerable<KeyValuePair<string, object?>>)
            {
                // A deferred scope may only be readable once. Leave it for export
                // and skip baggage because its keys and attribute count are unknown.
                this.Remaining = 0;
            }

            // OTLP skips scalar scopes.
        }

        private void ReserveKey(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return;
            }

            (this.keys ??= new(StringComparer.Ordinal)).Add(key);

            // OTLP does not write the scope's message template as an attribute.
            if (!string.Equals(key, OriginalFormatKey, StringComparison.Ordinal))
            {
                this.Remaining--;
            }
        }
    }
}

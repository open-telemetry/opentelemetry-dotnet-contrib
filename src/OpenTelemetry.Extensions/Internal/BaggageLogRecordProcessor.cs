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

    private static readonly Action<LogRecordScope, List<string>> CollectScopeKeys = static (scope, keys) =>
    {
        foreach (var item in scope)
        {
            keys.Add(item.Key);
        }
    };

    private readonly Predicate<string> baggageKeyPredicate;
    private readonly int attributeCountLimit;

    public BaggageLogRecordProcessor(Predicate<string> baggageKeyPredicate, int attributeCountLimit = DefaultAttributeCountLimit)
    {
        this.baggageKeyPredicate = baggageKeyPredicate ?? throw new ArgumentNullException(nameof(baggageKeyPredicate));
        this.attributeCountLimit = attributeCountLimit;
    }

    public static Predicate<string> AllowAllBaggageKeys => static (_) => true;

    public override void OnEnd(LogRecord data)
    {
        var baggage = Baggage.Current;

        if (data != null && baggage.Count > 0)
        {
            var recordAttributes = data.Attributes;
            var recordAttributeCount = recordAttributes?.Count ?? 0;
            var scopeKeys = new List<string>();

            try
            {
                data.ForEachScope(CollectScopeKeys, scopeKeys);
            }
#pragma warning disable CA1031 // Do not catch general exception types
            catch (Exception ex)
#pragma warning restore CA1031 // Do not catch general exception types
            {
                // The scopes cannot be read, so it is not known which keys baggage
                // must not shadow. Leave the log record as it is and let it flow on.
                OpenTelemetryExtensionsEventSource.Log.BaggageLogRecordScopeException(ex);
                base.OnEnd(data);
                return;
            }

            // Baggage can be set by callers, and exporters write the values of the
            // scopes of the log record behind its attributes. Baggage is therefore
            // only given the room which the log record's own attributes, its scope
            // values and the attributes exporters add for its exception and event
            // ID leave below the attribute count limit. This stops it from
            // displacing them when an exporter applies that limit.
            var room = this.attributeCountLimit
                - recordAttributeCount
                - scopeKeys.Count
                - (data.Exception != null ? ExceptionAttributeCount : 0)
                - (data.EventId.Id != 0 ? EventIdAttributeCount : 0);

            var capacity = recordAttributeCount + Math.Max(0, Math.Min(room, baggage.Count));
            var attributes = new List<KeyValuePair<string, object?>>(capacity);

            if (recordAttributes != null)
            {
                attributes.AddRange(recordAttributes);
            }

            foreach (var entry in baggage)
            {
                if (room <= 0)
                {
                    break;
                }

                // Avoid overwriting existing attributes and scope values of the log record with baggage values
                if (this.baggageKeyPredicate(entry.Key) && !ContainsKey(recordAttributes, entry.Key) && !scopeKeys.Contains(entry.Key))
                {
                    attributes.Add(new(entry.Key, entry.Value));
                    room--;
                }
            }

            data.Attributes = attributes;
        }

        base.OnEnd(data!);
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
}

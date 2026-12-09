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
            this.AddBaggage(data, baggage);
        }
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
        var room = Math.Max(0, this.attributeCountLimit - (recordAttributes?.Count ?? 0))
            - (data.Exception != null ? ExceptionAttributeCount : 0)
            - (data.EventId.Id != 0 ? EventIdAttributeCount : 0);
        if (room <= 0)
        {
            return;
        }

        var scopeKeys = new List<string>();
        try
        {
            data.ForEachScope(CollectScopeKeys, scopeKeys);
        }
#pragma warning disable CA1031 // Do not catch general exception types
        catch (Exception ex)
#pragma warning restore CA1031 // Do not catch general exception types
        {
            // Leave the record for downstream processors if a scope cannot be read.
            OpenTelemetryExtensionsEventSource.Log.BaggageLogRecordScopeException(ex);
            return;
        }

        room -= scopeKeys.Count;
        if (room <= 0)
        {
            return;
        }

        List<KeyValuePair<string, object?>>? attributes = null;
        foreach (var entry in baggage)
        {
            if (!this.baggageKeyPredicate(entry.Key)
                || ContainsKey(recordAttributes, entry.Key)
                || scopeKeys.Contains(entry.Key))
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
}

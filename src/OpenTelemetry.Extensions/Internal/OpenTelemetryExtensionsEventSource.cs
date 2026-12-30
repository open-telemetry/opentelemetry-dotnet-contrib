// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.Tracing;
using Microsoft.Extensions.Configuration;
using OpenTelemetry.Internal;

namespace OpenTelemetry;

/// <summary>
/// EventSource implementation for OpenTelemetry SDK extensions implementation.
/// </summary>
[EventSource(Name = "OpenTelemetry-Extensions")]
internal sealed class OpenTelemetryExtensionsEventSource : EventSource, IConfigurationExtensionsLogger
{
    public static OpenTelemetryExtensionsEventSource Log = new OpenTelemetryExtensionsEventSource();

    [NonEvent]
    public void LogProcessorException(string @event, Exception ex)
    {
        if (this.IsEnabled(EventLevel.Error, (EventKeywords)(-1)))
        {
            this.LogProcessorException(@event, ex.ToInvariantString());
        }
    }

    [Event(1, Message = "Unknown error in LogProcessor event '{0}': '{1}'.", Level = EventLevel.Error)]
    public void LogProcessorException(string @event, string exception) => this.WriteEvent(1, @event, exception);

    [NonEvent]
    public void LogRecordFilterException(string? categoryName, Exception ex)
    {
        if (this.IsEnabled(EventLevel.Warning, (EventKeywords)(-1)))
        {
            this.LogRecordFilterException(categoryName, ex.ToInvariantString());
        }
    }

    [Event(2, Message = "Filter threw an exception, log record will not be attached to an activity, the log record would flow to its pipeline unaffected. CategoryName: '{0}', Exception: {1}.", Level = EventLevel.Warning)]
    public void LogRecordFilterException(string? categoryName, string exception)
        => this.WriteEvent(2, categoryName, exception);

    [Event(3, Message = "Baggage key predicate threw exception when trying to add baggage entry with key '{0}'. Baggage entry will not be added to the activity. Exception: '{1}'", Level = EventLevel.Warning)]
    public void BaggageKeyActivityPredicateException(string baggageKey, string exception)
        => this.WriteEvent(3, baggageKey, exception);

    [Event(4, Message = "Baggage key predicate threw exception when trying to add baggage entry with key '{0}'. Baggage entry will not be added to the log record. Exception: '{1}'", Level = EventLevel.Warning)]
    public void BaggageKeyLogRecordPredicateException(string baggageKey, string exception)
        => this.WriteEvent(4, baggageKey, exception);

    [Event(5, Message = "Sampler '{0}' presumed the TraceID to be random for a context where the W3C trace random flag is not set. Sampling decisions may be inconsistent with other participants in the trace until every SDK in the system implements the W3C Trace Context Level 2 randomness requirements. This warning is reported once per sampler.", Level = EventLevel.Warning)]
    public void PresumedTraceIdRandomness(string sampler)
        => this.WriteEvent(5, sampler);

    [Event(6, Message = "Sampler '{0}' could not add its sampling threshold to the OpenTelemetry tracestate because the ot value would exceed 256 characters. Existing OpenTelemetry tracestate values were preserved and the outgoing sampling probability is unknown. This warning is reported once per sampler.", Level = EventLevel.Warning)]
    public void TraceStateSizeLimitExceeded(string sampler)
        => this.WriteEvent(6, sampler);

    [Event(7, Message = "AutoFlushActivityProcessor called ForceFlush on the TracerProvider, but the call did not complete within the {0} millisecond timeout.", Level = EventLevel.Warning)]
    public void AutoFlushActivityProcessorForceFlushFailed(int timeoutMilliseconds)
        => this.WriteEvent(7, timeoutMilliseconds);

    [Event(8, Message = "The limit of {0} events was reached for activity '{1}'. Further log records written while the activity is running will not be attached to it.", Level = EventLevel.Warning)]
    public void ActivityEventLimitExceeded(int limit, string activityName)
        => this.WriteEvent(8, limit, activityName);

    [NonEvent]
    public void BaggageLogRecordScopeException(Exception ex)
    {
        if (this.IsEnabled(EventLevel.Warning, (EventKeywords)(-1)))
        {
            this.BaggageLogRecordScopeException(ex.ToInvariantString());
        }
    }

    [Event(10, Message = "Reading the scopes of a log record threw an exception. Baggage entries will not be added to the log record. Exception: '{0}'", Level = EventLevel.Warning)]
    public void BaggageLogRecordScopeException(string exception)
        => this.WriteEvent(10, exception);

    [Event(9, Message = "Configuration key '{0}' has an invalid value: '{1}'", Level = EventLevel.Warning)]
    public void InvalidConfigurationValue(string key, string value)
        => this.WriteEvent(9, key, value);

    void IConfigurationExtensionsLogger.LogInvalidConfigurationValue(string key, string value)
        => this.InvalidConfigurationValue(key, value);
}

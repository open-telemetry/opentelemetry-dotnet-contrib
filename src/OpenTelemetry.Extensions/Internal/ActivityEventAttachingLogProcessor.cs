// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using OpenTelemetry.Internal;

namespace OpenTelemetry.Logs;

internal sealed class ActivityEventAttachingLogProcessor : BaseProcessor<LogRecord>
{
    /// <summary>
    /// The maximum number of events attached to a single <see cref="Activity"/>.
    /// The number of log records written while an activity is running can be controlled
    /// by a caller, e.g. one record for each rejected item of a request, so the events are
    /// capped to stop them growing the activity without bound until it is exported.
    /// This matches the default span event count limit of the OpenTelemetry specification.
    /// </summary>
    internal const int MaxEventsPerActivity = 128;

    private const string AttachedEventCounterPropertyName = "OpenTelemetry.Extensions.ActivityEventAttachingLogProcessor.AttachedEventCounter";

    private static readonly Lock AttachedEventCounterLock = new();

    private static readonly Action<LogRecordScope, State> ProcessScope = (scope, state) =>
    {
        try
        {
            state.Processor.options.ScopeConverter?.Invoke(state.Tags, state.Depth++, scope);
        }
        catch (Exception ex)
        {
            OpenTelemetryExtensionsEventSource.Log.LogProcessorException($"Processing scope of type [{scope.GetType().FullName}]", ex);
        }
    };

    private readonly LogToActivityEventConversionOptions options;

    public ActivityEventAttachingLogProcessor(LogToActivityEventConversionOptions options)
    {
        Guard.ThrowIfNull(options);

        this.options = options;
    }

    public override void OnEnd(LogRecord data)
    {
        var activity = Activity.Current;

        if (activity is { IsAllDataRequested: true, IsStopped: false })
        {
            try
            {
                if (this.options.Filter?.Invoke(data) == false)
                {
                    return;
                }
            }
#pragma warning disable CA1031 // Do not catch general exception types
            catch (Exception ex)
#pragma warning restore CA1031 // Do not catch general exception types
            {
                OpenTelemetryExtensionsEventSource.Log.LogRecordFilterException(data.CategoryName, ex);
                return;
            }

            if (!TryReserveEvent(activity))
            {
                return;
            }

            var tags = new ActivityTagsCollection
            {
                { nameof(data.CategoryName), data.CategoryName },
#pragma warning disable CS0618 // Type or member is obsolete
                { nameof(data.LogLevel), data.LogLevel },
#pragma warning restore CS0618 // Type or member is obsolete
            };

            if (data.EventId != 0)
            {
                tags[nameof(data.EventId)] = data.EventId;
            }

            data.ForEachScope(ProcessScope, new State(tags, this));

            if (data.Attributes != null)
            {
                try
                {
                    this.options.StateConverter?.Invoke(tags, data.Attributes);
                }
#pragma warning disable CA1031 // Do not catch general exception types
                catch (Exception ex)
#pragma warning restore CA1031 // Do not catch general exception types
                {
                    OpenTelemetryExtensionsEventSource.Log.LogProcessorException($"Processing attributes for LogRecord with CategoryName [{data.CategoryName}]", ex);
                }
            }

            if (!string.IsNullOrEmpty(data.FormattedMessage))
            {
                tags[nameof(data.FormattedMessage)] = data.FormattedMessage;
            }

            // The activity can stop while a conversion callback is running.
            if (activity.IsStopped)
            {
                return;
            }

            activity.AddEvent(new ActivityEvent("log", data.Timestamp, tags));

            if (data.Exception != null && TryReserveEvent(activity) && !activity.IsStopped)
            {
                activity.AddException(data.Exception);
            }
        }
    }

    /// <summary>
    /// Atomically reserves one of the events allowed for the activity.
    /// </summary>
    /// <param name="activity">The activity to attach an event to.</param>
    /// <returns>Returns <c>true</c> if an event may be attached.</returns>
    private static bool TryReserveEvent(Activity activity)
    {
        if (activity.IsStopped)
        {
            return false;
        }

        var counter = GetAttachedEventCounter(activity);

        if (counter.TryReserve())
        {
            return true;
        }

        // Only log once per activity so a caller cannot also flood the log.
        if (counter.TryMarkLimitLogged())
        {
            OpenTelemetryExtensionsEventSource.Log.ActivityEventLimitExceeded(MaxEventsPerActivity, activity.DisplayName);
        }

        return false;
    }

    private static AttachedEventCounter GetAttachedEventCounter(Activity activity)
    {
        if (activity.GetCustomProperty(AttachedEventCounterPropertyName) is not AttachedEventCounter counter)
        {
            // Log records can be written concurrently while the same activity is
            // current, so make sure they all end up sharing a single counter.
            lock (AttachedEventCounterLock)
            {
                if (activity.GetCustomProperty(AttachedEventCounterPropertyName) is AttachedEventCounter existing)
                {
                    return existing;
                }

                counter = new AttachedEventCounter();
                activity.SetCustomProperty(AttachedEventCounterPropertyName, counter);
            }
        }

        return counter;
    }

    private sealed class AttachedEventCounter
    {
        private int count;
        private int limitLogged;

        public bool TryReserve()
        {
            var current = Volatile.Read(ref this.count);

            while (current < MaxEventsPerActivity)
            {
                var observed = Interlocked.CompareExchange(ref this.count, current + 1, current);
                if (observed == current)
                {
                    return true;
                }

                current = observed;
            }

            return false;
        }

        public bool TryMarkLimitLogged()
            => Interlocked.Exchange(ref this.limitLogged, 1) == 0;
    }

    private sealed class State
    {
        public State(ActivityTagsCollection tags, ActivityEventAttachingLogProcessor processor)
        {
            this.Tags = tags;
            this.Processor = processor;
        }

        public ActivityTagsCollection Tags { get; }

        public ActivityEventAttachingLogProcessor Processor { get; }

        public int Depth { get; set; }
    }
}

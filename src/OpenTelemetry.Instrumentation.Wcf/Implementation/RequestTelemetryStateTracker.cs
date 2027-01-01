// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.ServiceModel;
using System.ServiceModel.Channels;

namespace OpenTelemetry.Instrumentation.Wcf.Implementation;

internal static class RequestTelemetryStateTracker
{
    // Largest due time Timer.Change accepts (uint.MaxValue - 1 ms, about 49 days). A request can expire
    // later than that (e.g. an infinite WCF timeout); the timer then fires early and OnTimer re-arms it.
    private const long MaxTimerDueIn = 0xFFFFFFFE;

    private static readonly Dictionary<CorrelationKey, Entry> OutstandingRequestStates = [];
    private static readonly SortedSet<EntryTimeoutProperties> TimeoutQueue = [];
    private static readonly Dictionary<object, HashSet<CorrelationKey>> RequestsByOwner = [];
    private static readonly Lock Sync = new();
    private static readonly Timer Timer = CreateTimer(OnTimer);
    private static long currentTimerDueAt = Timeout.Infinite;
    private static long nextRegistrationOrder;

    public static bool TryPushTelemetryState(Message request, RequestTelemetryState telemetryState, TimeSpan timeout, Action<RequestTelemetryState> timeoutCallback)
    {
        var messageId = request?.Headers.MessageId?.ToString();
        if (messageId == null)
        {
            return false;
        }

        var key = new CorrelationKey(telemetryState.ReplyCorrelationScope, messageId);
        var expiresAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + (long)timeout.TotalMilliseconds;
        lock (Sync)
        {
            // Keep the first request's correlation, even if it has no recorded activity.
            if (OutstandingRequestStates.ContainsKey(key))
            {
                return false;
            }

            telemetryState.MessageId = messageId;
            var timeoutProps = new EntryTimeoutProperties(key, expiresAt, nextRegistrationOrder++, timeoutCallback);
            var entry = new Entry(telemetryState, timeoutProps);
            OutstandingRequestStates.Add(key, entry);
            TimeoutQueue.Add(timeoutProps);
            AddToOwnerIndex(key, telemetryState.Owner);
            SetTimerEarlierIfNeeded(expiresAt);
        }

        return true;
    }

    public static RequestTelemetryState? PopTelemetryState(Message reply, object replyCorrelationScope)
    {
        string? relatesTo;
        try
        {
            relatesTo = reply?.Headers.RelatesTo?.ToString();
        }
        catch (MessageHeaderException)
        {
            // Let WCF handle an invalid or ambiguous reply header.
            return null;
        }

        return relatesTo == null ? null : PopTelemetryState(new CorrelationKey(replyCorrelationScope, relatesTo));
    }

    public static List<RequestTelemetryState> RemoveTelemetryStates(object owner)
    {
        var removed = new List<RequestTelemetryState>();

        lock (Sync)
        {
            // Only the requests of this owner are visited, regardless of how many are outstanding overall.
            if (RequestsByOwner.TryGetValue(owner, out var keys))
            {
                RequestsByOwner.Remove(owner);

                foreach (var key in keys)
                {
                    var entry = OutstandingRequestStates[key];

                    OutstandingRequestStates.Remove(key);
                    TimeoutQueue.Remove(entry.TimeoutProperties);
                    removed.Add(entry.State);
                }
            }
        }

        return removed;
    }

    public static void RemoveTelemetryState(RequestTelemetryState telemetryState)
    {
        if (telemetryState.MessageId is not { } messageId)
        {
            return;
        }

        var key = new CorrelationKey(telemetryState.ReplyCorrelationScope, messageId);
        lock (Sync)
        {
            // A reply may have removed the entry already, and a later request could reuse the ID.
            if (OutstandingRequestStates.TryGetValue(key, out var entry)
                && ReferenceEquals(entry.State, telemetryState))
            {
                RemoveEntry(key, entry);
            }
        }
    }

    internal static Timer CreateTimer(TimerCallback callback)
    {
        // A Timer captures ExecutionContext when it is constructed. Static initialization can occur
        // while the first request's activity and instrumentation suppression are current.
        if (ExecutionContext.IsFlowSuppressed())
        {
            return new Timer(callback);
        }

        using var flowControl = ExecutionContext.SuppressFlow();
        return new Timer(callback);
    }

    private static RequestTelemetryState? PopTelemetryState(CorrelationKey key)
    {
        lock (Sync)
        {
            if (OutstandingRequestStates.TryGetValue(key, out var entry))
            {
                RemoveEntry(key, entry);
                return entry.State;
            }

            return null;
        }
    }

    private static void OnTimer(object? state)
    {
        try
        {
            OnTimerCore();
        }
        catch (Exception ex)
        {
            WcfInstrumentationEventSource.Log.TelemetryTimeoutException(ex);
        }
    }

    private static void OnTimerCore()
    {
        List<Tuple<EntryTimeoutProperties, Entry>>? timedOutEntries = null;
        lock (Sync)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            EntryTimeoutProperties? nextToExpire = null;
            foreach (var entryTimeoutProps in TimeoutQueue)
            {
                if (entryTimeoutProps.ExpiresAt <= now)
                {
                    timedOutEntries ??= [];

                    timedOutEntries.Add(new(entryTimeoutProps, OutstandingRequestStates[entryTimeoutProps.Key]));
                }
                else
                {
                    nextToExpire = entryTimeoutProps;
                    break;
                }
            }

            foreach (var entry in timedOutEntries ?? Enumerable.Empty<Tuple<EntryTimeoutProperties, Entry>>())
            {
                RemoveEntry(entry.Item1.Key, entry.Item2);
            }

            // when there's no more outstanding requests we set time timer to infinite, effectively disabling it until another request arrives
            var nextExpiry = nextToExpire?.ExpiresAt ?? Timeout.Infinite;
            SetTimer(nextExpiry);
        }

        if (timedOutEntries != null)
        {
            foreach (var entry in timedOutEntries)
            {
                try
                {
                    entry.Item1.TimeoutCallback(entry.Item2.State);
                }
                catch (Exception ex)
                {
                    // A failing callback must not prevent the remaining requests from being completed.
                    WcfInstrumentationEventSource.Log.TelemetryTimeoutException(ex);
                }
            }
        }
    }

    private static void AddToOwnerIndex(CorrelationKey key, object? owner)
    {
        if (owner == null)
        {
            return;
        }

        if (!RequestsByOwner.TryGetValue(owner, out var keys))
        {
            RequestsByOwner[owner] = keys = [];
        }

        keys.Add(key);
    }

    private static void RemoveEntry(CorrelationKey key, Entry entry)
    {
        OutstandingRequestStates.Remove(key);
        TimeoutQueue.Remove(entry.TimeoutProperties);

        var owner = entry.State.Owner;
        if (owner != null && RequestsByOwner.TryGetValue(owner, out var keys))
        {
            keys.Remove(key);
            if (keys.Count == 0)
            {
                RequestsByOwner.Remove(owner);
            }
        }
    }

    private static void SetTimerEarlierIfNeeded(long dueAt)
    {
        if (currentTimerDueAt == Timeout.Infinite || currentTimerDueAt > dueAt)
        {
            SetTimer(dueAt);
        }
    }

    private static void SetTimer(long dueAt)
    {
        long dueIn;
        if (dueAt == Timeout.Infinite)
        {
            dueIn = Timeout.Infinite;
        }
        else
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            dueIn = Math.Max(0, dueAt - now) + 50; // add 50ms here because the timer is not precise and often fires just a bit early
            dueIn = Math.Min(dueIn, MaxTimerDueIn);
        }

        Timer.Change(dueIn, Timeout.Infinite);
        currentTimerDueAt = dueAt;
    }

    private readonly struct CorrelationKey(object? scope, string messageId) : IEquatable<CorrelationKey>
    {
        private readonly (object? Scope, string MessageId) value = (scope, messageId);

        public bool Equals(CorrelationKey other) => this.value.Equals(other.value);

        public override bool Equals(object? obj) => obj is CorrelationKey other && this.Equals(other);

        public override int GetHashCode() => this.value.GetHashCode();
    }

    private class Entry
    {
        public readonly RequestTelemetryState State;
        public readonly EntryTimeoutProperties TimeoutProperties;

        public Entry(RequestTelemetryState state, EntryTimeoutProperties timeoutProperties)
        {
            this.State = state;
            this.TimeoutProperties = timeoutProperties;
        }
    }

    private class EntryTimeoutProperties : IComparable
    {
        public readonly CorrelationKey Key;
        public readonly long ExpiresAt;
        public readonly Action<RequestTelemetryState> TimeoutCallback;

        private readonly long registrationOrder;

        public EntryTimeoutProperties(CorrelationKey key, long expiresAt, long registrationOrder, Action<RequestTelemetryState> timeoutCallback)
        {
            this.Key = key;
            this.ExpiresAt = expiresAt;
            this.registrationOrder = registrationOrder;
            this.TimeoutCallback = timeoutCallback;
        }

        public int CompareTo(object? obj)
        {
            if (obj is not EntryTimeoutProperties other)
            {
                return 1;
            }

            // Different scopes can have the same message ID and expiry.
            var result = this.ExpiresAt.CompareTo(other.ExpiresAt);
            return result != 0 ? result : this.registrationOrder.CompareTo(other.registrationOrder);
        }
    }
}

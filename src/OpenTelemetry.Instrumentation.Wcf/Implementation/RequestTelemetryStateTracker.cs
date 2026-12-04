// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.ServiceModel.Channels;

namespace OpenTelemetry.Instrumentation.Wcf.Implementation;

internal static class RequestTelemetryStateTracker
{
    // Largest due time Timer.Change accepts (uint.MaxValue - 1 ms, about 49 days). A request can expire
    // later than that (e.g. an infinite WCF timeout); the timer then fires early and OnTimer re-arms it.
    private const long MaxTimerDueIn = 0xFFFFFFFE;

    private static readonly Dictionary<(object? Owner, string MessageId), Queue<Entry>> OutstandingRequestStates = [];
    private static readonly SortedSet<EntryTimeoutProperties> TimeoutQueue = [];
    private static readonly Dictionary<object, HashSet<Entry>> RequestsByOwner = [];
    private static readonly Lock Sync = new();
    private static readonly Timer Timer = new(OnTimer);
    private static long currentTimerDueAt = Timeout.Infinite;
    private static long nextTimeoutSequence;

    public static bool PushTelemetryState(Message request, RequestTelemetryState telemetryState, TimeSpan timeout, Action<RequestTelemetryState> timeoutCallback)
    {
        var messageId = request.Headers.MessageId?.ToString();
        if (messageId == null)
        {
            return false;
        }

        telemetryState.MessageId = messageId;
        var expiresAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + (long)timeout.TotalMilliseconds;
        var timeoutProps = new EntryTimeoutProperties(expiresAt, Interlocked.Increment(ref nextTimeoutSequence), timeoutCallback);
        var entry = new Entry(telemetryState, timeoutProps);
        timeoutProps.Entry = entry;
        lock (Sync)
        {
            var key = (telemetryState.Owner, messageId);
            if (!OutstandingRequestStates.TryGetValue(key, out var entries))
            {
                OutstandingRequestStates[key] = entries = new Queue<Entry>();
            }

            entries.Enqueue(entry);
            TimeoutQueue.Add(timeoutProps);
            AddToOwnerIndex(telemetryState.Owner, entry);
            SetTimerEarlierIfNeeded(expiresAt);
        }

        return true;
    }

    public static RequestTelemetryState? PopTelemetryState(object owner, Message? reply)
    {
        var relatesTo = reply?.Headers.RelatesTo?.ToString();
        return relatesTo == null ? null : PopTelemetryState(owner, relatesTo);
    }

    public static List<RequestTelemetryState> RemoveTelemetryStates(object owner)
    {
        var removed = new List<RequestTelemetryState>();

        lock (Sync)
        {
            // Only the requests of this owner are visited, regardless of how many are outstanding overall.
            if (RequestsByOwner.TryGetValue(owner, out var entries))
            {
                RequestsByOwner.Remove(owner);

                foreach (var entry in entries)
                {
                    RemoveEntry(entry);
                    removed.Add(entry.State);
                }
            }
        }

        return removed;
    }

    public static void RemoveTelemetryState(RequestTelemetryState? telemetryState)
    {
        if (telemetryState?.MessageId is null)
        {
            return;
        }

        lock (Sync)
        {
            // Only remove the entry if it still belongs to this state: a reply may have popped it
            // already, and a later request could reuse the id.
            var key = (telemetryState.Owner, telemetryState.MessageId);
            if (OutstandingRequestStates.TryGetValue(key, out var outstanding))
            {
                var entry = outstanding.FirstOrDefault(candidate => ReferenceEquals(candidate.State, telemetryState));
                if (entry != null)
                {
                    RemoveEntry(entry);
                }
            }
        }
    }

    private static RequestTelemetryState? PopTelemetryState(object owner, string messageId)
    {
        lock (Sync)
        {
            var key = (owner, messageId);
            if (OutstandingRequestStates.TryGetValue(key, out var entries) && entries.Count > 0)
            {
                var entry = entries.Peek();
                entries.Dequeue();
                if (entries.Count == 0)
                {
                    OutstandingRequestStates.Remove(key);
                }

                RemoveEntryFromIndexes(entry);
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

                    timedOutEntries.Add(new(entryTimeoutProps, entryTimeoutProps.Entry));
                }
                else
                {
                    nextToExpire = entryTimeoutProps;
                    break;
                }
            }

            foreach (var entry in timedOutEntries ?? Enumerable.Empty<Tuple<EntryTimeoutProperties, Entry>>())
            {
                RemoveEntry(entry.Item2);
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

    private static void AddToOwnerIndex(object? owner, Entry entry)
    {
        if (owner == null)
        {
            return;
        }

        if (!RequestsByOwner.TryGetValue(owner, out var messageIds))
        {
            RequestsByOwner[owner] = messageIds = [];
        }

        messageIds.Add(entry);
    }

    private static void RemoveEntry(Entry entry)
    {
        var messageId = entry.State.MessageId!;
        var key = (entry.State.Owner, messageId);
        if (OutstandingRequestStates.TryGetValue(key, out var entries))
        {
            // Head removals are common (replies and timeouts); only rebuild when removing a later
            // duplicate after a send failure or channel-wide cleanup.
            if (ReferenceEquals(entries.Peek(), entry))
            {
                entries.Dequeue();
            }
            else
            {
                var remaining = entries.Where(candidate => !ReferenceEquals(candidate, entry)).ToArray();
                entries.Clear();
                foreach (var candidate in remaining)
                {
                    entries.Enqueue(candidate);
                }
            }

            if (entries.Count == 0)
            {
                OutstandingRequestStates.Remove(key);
            }
        }

        RemoveEntryFromIndexes(entry);
    }

    private static void RemoveEntryFromIndexes(Entry entry)
    {
        TimeoutQueue.Remove(entry.TimeoutProperties);
        var owner = entry.State.Owner;
        if (owner != null && RequestsByOwner.TryGetValue(owner, out var messageIds))
        {
            messageIds.Remove(entry);
            if (messageIds.Count == 0)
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
        public readonly long ExpiresAt;
        public readonly long Sequence;
        public readonly Action<RequestTelemetryState> TimeoutCallback;
        public Entry Entry = null!;

        public EntryTimeoutProperties(long expiresAt, long sequence, Action<RequestTelemetryState> timeoutCallback)
        {
            this.ExpiresAt = expiresAt;
            this.Sequence = sequence;
            this.TimeoutCallback = timeoutCallback;
        }

        public int CompareTo(object? obj)
        {
            if (obj is not EntryTimeoutProperties other)
            {
                return 1;
            }

            var result = this.ExpiresAt.CompareTo(other.ExpiresAt);
            if (result == 0)
            {
                result = this.Sequence.CompareTo(other.Sequence);
            }

            return result;
        }
    }
}

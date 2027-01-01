// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

namespace OpenTelemetry.Instrumentation.ConfluentKafka;

internal sealed class KafkaProducerMetricsRegistration : IDisposable
{
    private static readonly State DisposedState = new(null);

    private readonly KafkaProducerStatisticsProcessor processor;
    private State state = new(null);

    public KafkaProducerMetricsRegistration()
    {
        this.processor = new KafkaProducerStatisticsProcessor(this.Update);
        KafkaProducerMetrics.Register(this);
    }

    public KafkaProducerStatistics? Snapshot => Volatile.Read(ref this.state).Snapshot;

    public Task Completion => this.processor.Completion;

    public void Enqueue(string json) => this.processor.TryEnqueue(json);

    public void Update(string json)
    {
        var snapshot = KafkaProducerStatisticsParser.Parse(json);
        var previous = Volatile.Read(ref this.state);
        if (ReferenceEquals(previous, DisposedState)
            || (snapshot.Timestamp.HasValue && previous.Snapshot?.Timestamp is { } timestamp && snapshot.Timestamp.Value <= timestamp))
        {
            return;
        }

        // Only the channel reader updates the snapshot. Disposal swaps in DisposedState without waiting.
        var next = new State(snapshot);
        Interlocked.CompareExchange(ref this.state, next, previous);
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref this.state, DisposedState);
        this.processor.Dispose();
        KafkaProducerMetrics.Unregister(this);
    }

    private sealed class State
    {
        public State(KafkaProducerStatistics? snapshot)
        {
            this.Snapshot = snapshot;
        }

        public KafkaProducerStatistics? Snapshot { get; }
    }
}

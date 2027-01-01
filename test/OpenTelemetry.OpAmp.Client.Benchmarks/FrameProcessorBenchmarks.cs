// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using BenchmarkDotNet.Attributes;
using Google.Protobuf;
using OpAmp.Proto.V1;
using OpenTelemetry.OpAmp.Client.Internal;
using OpenTelemetry.OpAmp.Client.Internal.Messages;
using OpenTelemetry.OpAmp.Client.Listeners;

namespace OpenTelemetry.OpAmp.Client.Benchmarks;

[MemoryDiagnoser]
public class FrameProcessorBenchmarks
{
    private readonly ReadOnlySequence<byte> frame = new(new ServerToAgent { Flags = 1 }.ToByteArray());
    private readonly Listener transientListener = new();
    private readonly FrameProcessor processor = new();

    [Params(0, 1, 4, 16)]
    public int ListenerCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        for (var i = 0; i < this.ListenerCount; i++)
        {
            this.processor.Subscribe(new Listener());
        }
    }

    [Benchmark]
    public void Dispatch() => this.processor.OnServerFrame(this.frame);

    [Benchmark]
    public void SubscribeAndUnsubscribe()
    {
        this.processor.Subscribe(this.transientListener);
        this.processor.Unsubscribe(this.transientListener);
    }

    private sealed class Listener : IOpAmpListener<ServerToAgentMessage>
    {
        public void HandleMessage(ServerToAgentMessage message)
        {
        }
    }
}

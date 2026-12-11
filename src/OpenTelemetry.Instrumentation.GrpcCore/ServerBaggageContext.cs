// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using OpenTelemetry.Context;

namespace OpenTelemetry.Instrumentation.GrpcCore;

// Project the SDK's ThreadLocal baggage onto the execution context of an incoming RPC.
// The normal AsyncLocal carrier already flows and needs no bridge.
internal sealed class ServerBaggageContext
{
    internal const string SlotName = "otel.baggage";

    private static readonly AsyncLocal<ServerBaggageContext?> Current = new(static _ => SynchronizeCurrent());

    [ThreadStatic]
    private static object? workerBaggage;

    [ThreadStatic]
    private static object? installedBaggage;

    [ThreadStatic]
    private static ServerBaggageContext? installedRequest;

    // Zero until the actual slot is checked, 1 for ThreadLocal and -1 for a flowing carrier.
    private static int carrier;

    private readonly object gate = new();
    private object? baggage;
    private bool closed;

    public static Scope Enter()
    {
        if (!IsThreadLocalCarrier())
        {
            return default;
        }

        var previous = Current.Value;
        var request = new ServerBaggageContext();
        Current.Value = request;
        return new Scope(request, previous);
    }

    public static void Publish()
    {
        if (Current.Value is { } request)
        {
            installedBaggage = RuntimeContext.GetValue(SlotName);
            request.Save(installedBaggage);
        }
    }

    public static void SynchronizeCurrent()
    {
        // Other AsyncLocal callbacks can enter an RPC before this one is notified.
        // Reconcile the actual thread state, not the notification's previous value.
        var request = Current.Value;
        if (ReferenceEquals(installedRequest, request))
        {
            return;
        }

        var baggage = RuntimeContext.GetValue(SlotName);
        if (installedRequest is { } previous)
        {
            // An unchanged copy on one worker must not overwrite a newer holder
            // published by another continuation of the same RPC.
            if (!ReferenceEquals(baggage, installedBaggage))
            {
                previous.Save(baggage);
            }
        }
        else
        {
            // Each worker can already have its own baggage unrelated to this request.
            workerBaggage = baggage;
        }

        installedRequest = request;
        if (request is not null)
        {
            installedBaggage = request.Load();
            RuntimeContext.SetValue(SlotName, installedBaggage);
        }
        else
        {
            RuntimeContext.SetValue(SlotName, workerBaggage);
            workerBaggage = null;
            installedBaggage = null;
        }
    }

    private static bool IsThreadLocalCarrier()
    {
        var known = Volatile.Read(ref carrier);
        if (known != 0)
        {
            return known > 0;
        }

        var checkpoint = ExecutionContext.Capture();
        if (checkpoint is null)
        {
            // Explicitly suppressing execution-context flow also prevents it from carrying
            // an RPC scope. Leave detection to an invocation with flowing context.
            return false;
        }

        // ContextSlotType only describes future registrations. Probe the slot that
        // Baggage already registered and restore its opaque value after the check.
        var savedBaggage = RuntimeContext.GetValue(SlotName);
        try
        {
            RuntimeContext.SetValue(SlotName, null);
            Baggage.Current = default(Baggage).SetBaggage("otel.grpc.probe", "1");
            var probe = RuntimeContext.GetValue(SlotName);
            var threadLocal = false;
            ExecutionContext.Run(checkpoint, _ => threadLocal = ReferenceEquals(probe, RuntimeContext.GetValue(SlotName)), null);
            Volatile.Write(ref carrier, threadLocal ? 1 : -1);
            return threadLocal;
        }
        finally
        {
            RuntimeContext.SetValue(SlotName, savedBaggage);
        }
    }

    private void Save(object? value)
    {
        lock (this.gate)
        {
            if (!this.closed)
            {
                this.baggage = value;
            }
        }
    }

    private object? Load()
    {
        lock (this.gate)
        {
            return this.baggage;
        }
    }

    private void Close()
    {
        lock (this.gate)
        {
            this.baggage = null;
            this.closed = true;
        }
    }

    internal readonly struct Scope(ServerBaggageContext request, ServerBaggageContext? previous) : IDisposable
    {
        public void Dispose()
        {
            if (request is not null)
            {
                request.Close();
                Current.Value = previous;
            }
        }
    }
}

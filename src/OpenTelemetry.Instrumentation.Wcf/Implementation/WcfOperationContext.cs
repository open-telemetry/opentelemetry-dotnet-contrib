// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

#if NETFRAMEWORK
using System.Diagnostics;
using System.ServiceModel;
using OpenTelemetry.Context;

namespace OpenTelemetry.Instrumentation.Wcf.Implementation;

internal sealed class WcfOperationContext : IExtension<OperationContext>
{
    private const string BaggageSlotName = "otel.baggage";
    private readonly object? baggageSlot;

    public WcfOperationContext(Activity? activity, object? baggageSlot)
    {
        this.Activity = activity;
        this.baggageSlot = baggageSlot;
    }

    public Activity? Activity { get; }

    internal static object? CurrentBaggageSlot
    {
        get
        {
            // Reading Baggage.Current ensures that the runtime context slot is registered.
            _ = Baggage.Current;
            return RuntimeContext.GetValue(BaggageSlotName);
        }

        set => RuntimeContext.SetValue(BaggageSlotName, value);
    }

    public void Attach(OperationContext owner)
    {
    }

    public void Detach(OperationContext owner)
    {
    }

    internal Scope Enter(bool completing = false)
    {
        var previousActivity = Activity.Current;
        var previousBaggageSlot = CurrentBaggageSlot;
        var alreadyCurrent = ReferenceEquals(previousActivity, this.Activity);

        if (!alreadyCurrent)
        {
            CurrentBaggageSlot = this.baggageSlot;
            Activity.Current = this.Activity;
        }

        // The asynchronous reply callback may have captured the request context. Release
        // that context when completing the request, while preserving any unrelated context.
        var requestBaggageIsCurrent = alreadyCurrent || ReferenceEquals(previousBaggageSlot, this.baggageSlot);
        return new Scope(
            completing && alreadyCurrent ? null : previousActivity,
            completing && requestBaggageIsCurrent ? null : previousBaggageSlot);
    }

    internal readonly struct Scope(Activity? activity, object? baggageSlot) : IDisposable
    {
        public void Dispose()
        {
            CurrentBaggageSlot = baggageSlot;
            Activity.Current = activity is { IsStopped: false } ? activity : null;
        }
    }
}
#endif

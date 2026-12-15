// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Runtime.CompilerServices;

namespace OpenTelemetry.Instrumentation.EntityFrameworkCore.Implementation;

internal static class EntityFrameworkLoadContext
{
    private static readonly Action Unloading = static () => { };

    private static Action? unloadCleanup;

    static EntityFrameworkLoadContext()
    {
        IsCollectible = TryRegisterUnloadCallback();
    }

    internal static bool IsCollectible { get; }

    internal static bool IsUnloading => ReferenceEquals(Volatile.Read(ref unloadCleanup), Unloading);

    // Run the static constructor before the entry point reaches any dependent code.
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void EnsureRegistered()
    {
    }

    internal static void RegisterCleanup(Action cleanup)
    {
        // The diagnostics holder registers before it publishes any subscriptions.
        // The sentinel remains installed when unloading wins this race.
        _ = Interlocked.CompareExchange(ref unloadCleanup, cleanup, null);
    }

    private static bool TryRegisterUnloadCallback()
    {
        // Discover the runtime type directly so registration cannot wait for the loader facade to bind.
        if (typeof(object).Assembly.GetType("System.Runtime.Loader.AssemblyLoadContext") is not { } contextType
            || contextType.GetMethod("GetLoadContext", [typeof(Assembly)])?.Invoke(null, [typeof(EntityFrameworkLoadContext).Assembly]) is not { } loadContext
            || contextType.GetProperty("IsCollectible")?.GetValue(loadContext) is not true
            || contextType.GetEvent("Unloading") is not { } unloading
            || unloading.EventHandlerType is not { } handlerType)
        {
            return false;
        }

        Action<object> onUnload = OnLoadContextUnloading;
        unloading.AddEventHandler(loadContext, onUnload.Method.CreateDelegate(handlerType));
        return true;
    }

    private static void OnLoadContextUnloading(object loadContext) =>
        Interlocked.Exchange(ref unloadCleanup, Unloading)?.Invoke();
}

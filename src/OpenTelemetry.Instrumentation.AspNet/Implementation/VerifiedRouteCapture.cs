// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Web;
using System.Web.Routing;

namespace OpenTelemetry.Instrumentation.AspNet.Implementation;

/// <summary>
/// Carries framework-verified route names to the end of their System.Web request.
/// </summary>
internal static class VerifiedRouteCapture
{
    private static readonly object ContextKey = new();
    private static readonly object Pending = new();
    private static readonly Lazy<bool> MvcRegistration = new(() => TryRegister("MVC", MvcRouteSelection.TryRegister));
    private static readonly Lazy<bool> WebApiRegistration = new(() => TryRegister("Web API", WebApiRouteSelection.TryRegister));

    public static void RegisterAtStartup()
    {
        RegisterMvcAtStartup();
        _ = WebApiRegistration.Value;
    }

    public static void RegisterMvcAtStartup()
    {
        // MVC reads the filter provider collection without a lock. Only add the observer
        // while the module holds its first-request startup gate.
        _ = MvcRegistration.Value;
    }

    public static void Enable(HttpContextBase context)
        => context.Items[ContextKey] ??= Pending;

    public static bool IsEnabled(HttpContextBase context)
        => ReferenceEquals(context.Items[ContextKey], Pending);

    public static void Record(HttpContextBase context, RouteData? routeData, string? controller, string? action)
    {
        if (routeData != null &&
            (!string.IsNullOrWhiteSpace(controller) || !string.IsNullOrWhiteSpace(action)) &&
            IsEnabled(context) &&
            ReferenceEquals(context.Request.RequestContext?.RouteData, routeData))
        {
            context.Items[ContextKey] = new Selection(routeData, controller, action);
        }
    }

    public static Selection? GetSelection(HttpContextBase? context, RouteData routeData)
        => context?.Items[ContextKey] is Selection selection && ReferenceEquals(selection.RouteData, routeData) ? selection : null;

    internal static Type? FindType(string assemblyName, string typeName)
    {
        // Use the version already bound by the application, including older MVC/Web API
        // installations. Avoid loading either optional framework into other applications.
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (string.Equals(assembly.GetName().Name, assemblyName, StringComparison.Ordinal))
            {
                return assembly.GetType(typeName);
            }
        }

        return null;
    }

    private static bool TryRegister(string framework, Func<bool> register)
    {
        try
        {
            return register();
        }
        catch (Exception ex)
        {
            AspNetInstrumentationEventSource.Log.EnrichmentException(framework + " action selection registration", ex);
            return false;
        }
    }

    internal sealed class Selection(RouteData routeData, string? controller, string? action)
    {
        public RouteData RouteData { get; } = routeData;

        public string? Controller { get; } = controller;

        public string? Action { get; } = action;
    }
}

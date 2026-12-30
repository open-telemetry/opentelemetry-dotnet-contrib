// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections;
using System.Collections.ObjectModel;
using System.Reflection;
using System.Reflection.Emit;
using System.Web;
using System.Web.Routing;

namespace OpenTelemetry.Instrumentation.AspNet.Implementation;

/// <summary>
/// Observes the action selected by classic ASP.NET MVC when it is present.
/// </summary>
internal static class MvcRouteSelection
{
    private static readonly PropertyFetcher<HttpContextBase> Context = new("HttpContext");
    private static readonly PropertyFetcher<RouteData> Route = new("RouteData");
    private static readonly PropertyFetcher<bool> IsChildAction = new("IsChildAction");
    private static readonly PropertyFetcher<object> ControllerDescriptor = new("ControllerDescriptor");
    private static readonly PropertyFetcher<Type> ControllerType = new("ControllerType");
    private static readonly PropertyFetcher<MethodInfo> ActionMethod = new("MethodInfo");
    private static readonly PropertyFetcher<MethodInfo> TaskActionMethod = new("TaskMethodInfo");
    private static readonly PropertyFetcher<MethodInfo> LegacyAsyncActionMethod = new("AsyncMethodInfo");

    internal static bool TryRegister()
    {
        var registry = VerifiedRouteCapture.FindType("System.Web.Mvc", "System.Web.Mvc.FilterProviders");
        return TryRegister(registry?.GetProperty("Providers", BindingFlags.Public | BindingFlags.Static)?.GetValue(null));
    }

    internal static bool TryRegister(object? collection)
    {
        if (collection is not IList providers)
        {
            return false;
        }

        var collectionType = providers.GetType();
        var mvc = collectionType.Assembly;
        if (collectionType != mvc.GetType("System.Web.Mvc.FilterProviderCollection"))
        {
            return false;
        }

        var provider = mvc.GetType("System.Web.Mvc.IFilterProvider");
        var filter = mvc.GetType("System.Web.Mvc.Filter");
        var getFilters = provider?.GetMethod("GetFilters");
        if (provider == null || filter == null || getFilters == null)
        {
            return false;
        }

        var reflectedController = mvc.GetType("System.Web.Mvc.ReflectedControllerDescriptor");
        var asyncController = mvc.GetType("System.Web.Mvc.Async.ReflectedAsyncControllerDescriptor");
        var reflectedDescriptor = mvc.GetType("System.Web.Mvc.ReflectedActionDescriptor");
        var taskDescriptor = mvc.GetType("System.Web.Mvc.Async.TaskAsyncActionDescriptor");
        var legacyAsyncDescriptor = mvc.GetType("System.Web.Mvc.Async.ReflectedAsyncActionDescriptor");
        var aliasType = mvc.GetType("System.Web.Mvc.ActionNameAttribute");
        var aliasName = aliasType?.GetProperty("Name");

        // MVC calls filter providers after selecting the action. This observer supplies
        // no filters, and never invokes the action selector or application callbacks.
        return TryAddProvider(providers, collectionType, provider, CreateProvider(provider, getFilters, filter, ObserveSelection));

        void ObserveSelection(object controllerContext, object actionDescriptor)
        {
            try
            {
                if (!Context.TryFetch(controllerContext, out var context) ||
                    !VerifiedRouteCapture.IsEnabled(context) ||
                    !IsChildAction.TryFetch(controllerContext, out var isChildAction) ||
                    isChildAction ||
                    !Route.TryFetch(controllerContext, out var routeData))
                {
                    return;
                }

                // Only consume method metadata from exact stock MVC descriptors. Older MVC
                // versions expose each async entry method through its specialized property.
                var descriptorType = actionDescriptor.GetType();
                var actionMethodFetcher = descriptorType switch
                {
                    _ when descriptorType == reflectedDescriptor => ActionMethod,
                    _ when descriptorType == taskDescriptor => TaskActionMethod,
                    _ when descriptorType == legacyAsyncDescriptor => LegacyAsyncActionMethod,
                    _ => null,
                };

                if (actionMethodFetcher == null || !actionMethodFetcher.TryFetch(actionDescriptor, out var method) ||
                    !ControllerDescriptor.TryFetch(actionDescriptor, out var descriptor) ||
                    (descriptor.GetType() != reflectedController && descriptor.GetType() != asyncController) ||
                    !ControllerType.TryFetch(descriptor, out var controllerType) ||
                    controllerType.Assembly.IsDynamic ||
                    method.Module.Assembly.IsDynamic ||
                    method.DeclaringType?.IsAssignableFrom(controllerType) != true)
                {
                    return;
                }

                const string ControllerSuffix = "Controller";
                const string LegacyAsyncSuffix = "Async";
                var controller = controllerType.Name;
                if (controller.Length <= ControllerSuffix.Length || !controller.EndsWith(ControllerSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                controller = controller.Substring(0, controller.Length - ControllerSuffix.Length);

                // MVC's ActionDescriptor.ActionName can contain the caller's spelling.
                // Method names and the sealed ActionNameAttribute come from app code.
                var action = method.Name;
                if (descriptorType == legacyAsyncDescriptor &&
                    action.EndsWith(LegacyAsyncSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    action = action.Substring(0, action.Length - LegacyAsyncSuffix.Length);
                }

                if (aliasType != null && aliasName != null)
                {
                    var aliases = method.GetCustomAttributes(aliasType, inherit: true);
                    if (aliases.Length == 1 && aliasName.GetValue(aliases[0]) is string declaredName)
                    {
                        action = declaredName;
                    }
                }

                VerifiedRouteCapture.Record(context, routeData, controller, action);
            }
            catch (Exception ex)
            {
                AspNetInstrumentationEventSource.Log.EnrichmentException("MVC action selection", ex);
            }
        }
    }

    private static bool TryAddProvider(IList providers, Type collectionType, Type providerContract, object observer)
    {
        const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var collectionBaseType = typeof(Collection<>).MakeGenericType(providerContract);
        var items = collectionBaseType.GetField("items", PrivateInstance);
        var combinedItems = collectionType.GetField("_combinedItems", PrivateInstance);
        if (collectionType.BaseType != collectionBaseType ||
            items == null || items.FieldType != typeof(IList<>).MakeGenericType(providerContract) ||
            combinedItems == null || combinedItems.FieldType != providerContract.MakeArrayType() ||
            items.GetValue(providers) is not IList existing ||
            Activator.CreateInstance(collectionType) is not IList replacement ||
            items.GetValue(replacement) is not IList replacementItems)
        {
            return false;
        }

        foreach (var provider in existing)
        {
            replacement.Add(provider);
        }

        replacement.Add(observer);

        // MVC or application code may already be enumerating the old list. Publish
        // a complete copy before clearing MVC's cached array of providers.
        items.SetValue(providers, replacementItems);
        combinedItems.SetValue(providers, null);
        return true;
    }

    private static object CreateProvider(Type contract, MethodInfo contractMethod, Type filter, Action<object, object> observe)
    {
        // Emit a provider type in a separate in-memory assembly. It implements IFilterProvider
        // from the application's MVC assembly. The emitted method copies the reflected
        // signature, and DefineMethodOverride binds it to the interface slot.
        // After creating the type, initialize the static fields with the observer delegate
        // and an empty array of the application's Filter type. Each call reuses both.
        var assembly = AppDomain.CurrentDomain.DefineDynamicAssembly(
            new AssemblyName("OpenTelemetry.Instrumentation.AspNet.MvcObserver"),
            AssemblyBuilderAccess.Run);
        var module = assembly.DefineDynamicModule("MvcObserver");
        var provider = module.DefineType("MvcObserver", TypeAttributes.Public | TypeAttributes.Sealed);
        provider.AddInterfaceImplementation(contract);
        var callback = provider.DefineField("callback", observe.GetType(), FieldAttributes.Private | FieldAttributes.Static);
        var emptyFilters = provider.DefineField("emptyFilters", contractMethod.ReturnType, FieldAttributes.Private | FieldAttributes.Static);

        var parameters = contractMethod.GetParameters();
        var getFilters = provider.DefineMethod(
            contractMethod.Name,
            MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.HideBySig | MethodAttributes.NewSlot,
            contractMethod.ReturnType,
            [parameters[0].ParameterType, parameters[1].ParameterType]);

        // The generated GetFilters body is equivalent to these C# statements.
        //
        //     callback(controllerContext, actionDescriptor);
        //     return emptyFilters;
        //
        // Argument 0 is the provider instance. Push the static delegate and arguments 1
        // and 2 for Invoke. The call consumes all three stack entries and returns void.
        // Push the empty array for Ret so MVC receives an empty sequence of filters.
        var il = getFilters.GetILGenerator();
        il.Emit(OpCodes.Ldsfld, callback);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Callvirt, typeof(Action<object, object>).GetMethod(nameof(Action<object, object>.Invoke))!);
        il.Emit(OpCodes.Ldsfld, emptyFilters);
        il.Emit(OpCodes.Ret);
        provider.DefineMethodOverride(getFilters, contractMethod);

        var type = provider.CreateType();
        type.GetField(callback.Name, BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, observe);
        type.GetField(emptyFilters.Name, BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, Array.CreateInstance(filter, 0));
        return Activator.CreateInstance(type)!;
    }
}

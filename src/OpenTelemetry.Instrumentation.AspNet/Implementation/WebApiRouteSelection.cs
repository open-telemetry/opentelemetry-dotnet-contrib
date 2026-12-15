// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using System.Web;

namespace OpenTelemetry.Instrumentation.AspNet.Implementation;

internal static class WebApiRouteSelection
{
    private const string ControllerSuffix = "Controller";
    private const MethodAttributes InterfaceMethod = MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.HideBySig | MethodAttributes.NewSlot;

    private static readonly Lazy<object?> Filter = new(CreateFilter);

    internal static bool TryRegister()
    {
        var globalConfigurationType = VerifiedRouteCapture.FindType("System.Web.Http.WebHost", "System.Web.Http.GlobalConfiguration");
        var serverType = VerifiedRouteCapture.FindType("System.Web.Http", "System.Web.Http.HttpServer");
        var server = globalConfigurationType?.GetProperty("DefaultServer")?.GetValue(null);
        var innerHandler = serverType?.GetProperty("InnerHandler");
        if (serverType == null || server?.GetType() != serverType || innerHandler == null)
        {
            return false;
        }

        // If the default server is already serving requests, leave the filter collection
        // alone. The module calls this from its first-request gate before normal dispatch.
        var initializationLock = serverType.GetField("_initializationLock", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(server);
        if (initializationLock == null)
        {
            return false;
        }

        var lockTaken = false;
        try
        {
            Monitor.TryEnter(initializationLock, ref lockTaken);
            if (!lockTaken || innerHandler.GetValue(server) != null)
            {
                return false;
            }

            var configuration = serverType.GetProperty("Configuration")?.GetValue(server);
            return configuration != null && TryRegister(configuration);
        }
        finally
        {
            if (lockTaken)
            {
                Monitor.Exit(initializationLock);
            }
        }
    }

    internal static bool TryRegister(object configuration)
    {
        var configurationType = VerifiedRouteCapture.FindType("System.Web.Http", "System.Web.Http.HttpConfiguration");
        var webApi = configurationType?.Assembly;
        var filterType = webApi?.GetType("System.Web.Http.Filters.IFilter");
        var filterInfoType = webApi?.GetType("System.Web.Http.Filters.FilterInfo");
        var collectionType = webApi?.GetType("System.Web.Http.Filters.HttpFilterCollection");
        if (configurationType?.IsInstanceOfType(configuration) != true ||
            filterType == null || filterInfoType == null || collectionType == null ||
            configurationType.GetProperty("Filters")?.GetValue(configuration) is not { } filters ||
            filters.GetType() != collectionType ||
            collectionType.GetMethod("Contains", [filterType]) is not { } contains ||
            collectionType.GetMethod("Add", [filterType]) is not { } add ||
            Filter.Value is not { } filter)
        {
            return false;
        }

        if (contains.Invoke(filters, [filter]) is true)
        {
            return true;
        }

        var backingField = collectionType.GetField("_filters", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        if (backingField == null || backingField.FieldType != typeof(List<>).MakeGenericType(filterInfoType) ||
            backingField.GetValue(filters) is not IList entries ||
            Activator.CreateInstance(collectionType) is not { } replacement ||
            backingField.GetValue(replacement) is not IList updated)
        {
            return false;
        }

        // Web API treats the configuration as immutable once it starts dispatching.
        // A second server may already be enumerating these entries. Keep its snapshot
        // intact and publish the fully populated list on the same collection object.
        foreach (var entry in entries)
        {
            updated.Add(entry);
        }

        add.Invoke(replacement, [filter]);
        Thread.MemoryBarrier();
        backingField.SetValue(filters, updated);
        return true;
    }

    private static object? CreateFilter()
    {
        var actionFilter = VerifiedRouteCapture.FindType("System.Web.Http", "System.Web.Http.Filters.IActionFilter");
        var webApi = actionFilter?.Assembly;
        var execute = actionFilter?.GetMethod("ExecuteActionFilterAsync");
        var allowMultiple = webApi?.GetType("System.Web.Http.Filters.IFilter")?.GetProperty("AllowMultiple")?.GetMethod;
        var parameters = execute?.GetParameters();
        if (actionFilter == null || execute == null || allowMultiple == null || parameters?.Length != 3 ||
            parameters[2].ParameterType.GetMethod("Invoke") is not { } invoke)
        {
            return null;
        }

        var actionContextType = parameters[0].ParameterType;
        var requestProperty = actionContextType.GetProperty("Request");
        var requestType = requestProperty?.PropertyType;
        var requestProperties = requestType?.GetProperty("Properties");
        var requestUri = requestType?.GetProperty("RequestUri");
        var requestMethod = requestType?.GetProperty("Method");
        var methodName = requestMethod?.PropertyType.GetProperty("Method");
        var selectedAction = actionContextType.GetProperty("ActionDescriptor");

        var descriptorType = webApi?.GetType("System.Web.Http.Controllers.ReflectedHttpActionDescriptor");
        var controllerDescriptorType = webApi?.GetType("System.Web.Http.Controllers.HttpControllerDescriptor");
        var hostedRouteType = VerifiedRouteCapture.FindType("System.Web.Http.WebHost", "System.Web.Http.WebHost.Routing.HostedHttpRouteData");
        var routeDataContract = webApi?.GetType("System.Web.Http.Routing.IHttpRouteData");
        var routeValues = routeDataContract?.GetProperty("Values");
        var actionName = descriptorType?.GetProperty("ActionName");
        var actionMethod = descriptorType?.GetProperty("MethodInfo");
        var controllerDescriptor = descriptorType?.GetProperty("ControllerDescriptor");
        var controllerType = controllerDescriptorType?.GetProperty("ControllerType");

        if (requestProperty == null || requestProperties == null || requestUri == null || requestMethod == null ||
            methodName == null || selectedAction == null || descriptorType == null || controllerDescriptorType == null ||
            hostedRouteType == null || actionName == null || actionMethod == null || controllerDescriptor == null ||
            controllerType == null || routeValues == null || routeDataContract?.IsAssignableFrom(hostedRouteType) != true)
        {
            return null;
        }

        // Bind the framework getters once so each selected request can read them
        // without late-bound invocation or inspecting application subclass properties.
        var getRequest = CreateGetter(requestProperty);
        var getRequestProperties = CreateGetter(requestProperties);
        var getRequestUri = CreateGetter(requestUri);
        var getRequestMethod = CreateGetter(requestMethod);
        var getMethodName = CreateGetter(methodName);
        var getSelectedAction = CreateGetter(selectedAction);
        var getActionName = CreateGetter(actionName);
        var getActionMethod = CreateGetter(actionMethod);
        var getControllerDescriptor = CreateGetter(controllerDescriptor);
        var getControllerType = CreateGetter(controllerType);
        var getRouteValues = CreateGetter(routeValues);

        return CreateFilterAdapter(actionFilter, execute, allowMultiple, parameters, invoke, ObserveSelection);

        void ObserveSelection(object actionContext)
        {
            try
            {
                var request = getRequest(actionContext);
                if (request == null ||
                    getRequestProperties(request) is not IDictionary<string, object> properties ||
                    properties.ContainsKey("MS_BatchRequest") ||
                    !properties.TryGetValue("MS_HttpContext", out var hostContext) || hostContext is not HttpContextBase context ||
                    !VerifiedRouteCapture.IsEnabled(context) ||
                    !properties.TryGetValue("MS_HttpActionDescriptor", out var descriptor) || descriptor?.GetType() != descriptorType ||
                    !ReferenceEquals(descriptor, getSelectedAction(actionContext)) ||
                    !properties.TryGetValue("MS_HttpRouteData", out var route) || route?.GetType() != hostedRouteType)
                {
                    return;
                }

                // Only use the descriptor from this hosted request. Subrequests and replaced
                // route data may share the same System.Web context.
                // The exact hosted wrapper returns its System.Web route's Values dictionary.
                // Each RouteData owns that dictionary, so reference equality identifies the route.
                var hostRequest = context.Request;
                var method = getRequestMethod(request);
                if (!Equals(hostRequest.Url, getRequestUri(request)) || method == null ||
                    !string.Equals(hostRequest.HttpMethod, getMethodName(method) as string, StringComparison.OrdinalIgnoreCase) ||
                    hostRequest.RequestContext?.RouteData is not { } routeData ||
                    !ReferenceEquals(routeData.Values, getRouteValues(route)))
                {
                    return;
                }

                var selectedController = getControllerDescriptor(descriptor);
                if (selectedController?.GetType() != controllerDescriptorType ||
                    getControllerType(selectedController) is not Type selectedControllerType ||
                    selectedControllerType.Assembly.IsDynamic ||
                    getActionMethod(descriptor) is not MethodInfo { DeclaringType: { } declaringType } ||
                    declaringType.Assembly.IsDynamic ||
                    !declaringType.IsAssignableFrom(selectedControllerType))
                {
                    return;
                }

                // The reflected action name is declared in method metadata or an
                // ActionName attribute. The controller name comes from the actual type.
                var controller = selectedControllerType.Name;
                if (controller.Length <= ControllerSuffix.Length || !controller.EndsWith(ControllerSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                VerifiedRouteCapture.Record(context, routeData, controller.Substring(0, controller.Length - ControllerSuffix.Length), getActionName(descriptor) as string);
            }
            catch (Exception ex)
            {
                AspNetInstrumentationEventSource.Log.EnrichmentException("Web API action selection", ex);
            }
        }
    }

    private static Func<object, object?> CreateGetter(PropertyInfo property)
    {
        if (property.GetMethod is not { IsPublic: true, IsStatic: false, ReturnType.IsValueType: false } getter)
        {
            throw new InvalidOperationException("The Web API observer requires a public instance getter that returns a reference.");
        }

        // Adapt the reflected instance getter to Func<object, object?>. The dynamic method
        // has one explicit argument. Cast it to the declaring type so Callvirt can invoke
        // the getter, then return its reference directly as object.
        var method = new DynamicMethod("Read" + property.Name, typeof(object), [typeof(object)]);
        var il = method.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Castclass, getter.DeclaringType!);
        il.Emit(OpCodes.Callvirt, getter);
        il.Emit(OpCodes.Ret);
        return (Func<object, object?>)method.CreateDelegate(typeof(Func<object, object?>));
    }

    private static object CreateFilterAdapter(
        Type contract,
        MethodInfo execute,
        MethodInfo allowMultiple,
        ParameterInfo[] parameters,
        MethodInfo invoke,
        Action<object> observe)
    {
        // Generate a filter using the application's loaded IActionFilter contract.
        // Match the interface signatures and bind each implementation with DefineMethodOverride.
        // This lets the adapter use Web API's exact argument and return types without a
        // compile-time reference to Web API or System.Net.Http. After creating the type,
        // store the observer delegate in its static field so the emitted method can call it.
        var assembly = AppDomain.CurrentDomain.DefineDynamicAssembly(
            new AssemblyName("OpenTelemetry.Instrumentation.AspNet.WebApiObserver"),
            AssemblyBuilderAccess.Run);
        var module = assembly.DefineDynamicModule("WebApiObserver");
        var filter = module.DefineType("WebApiObserver", TypeAttributes.Public | TypeAttributes.Sealed);
        filter.AddInterfaceImplementation(contract);
        var callback = filter.DefineField("callback", observe.GetType(), FieldAttributes.Private | FieldAttributes.Static);

        // The inherited IFilter.AllowMultiple getter pushes false and returns it.
        var allowMultipleImplementation = filter.DefineMethod(allowMultiple.Name, InterfaceMethod | MethodAttributes.SpecialName, typeof(bool), Type.EmptyTypes);
        var il = allowMultipleImplementation.GetILGenerator();
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);
        filter.DefineMethodOverride(allowMultipleImplementation, allowMultiple);

        var executeImplementation = filter.DefineMethod(
            execute.Name,
            InterfaceMethod,
            execute.ReturnType,
            [parameters[0].ParameterType, parameters[1].ParameterType, parameters[2].ParameterType]);

        // The generated ExecuteActionFilterAsync body is equivalent to these C# statements.
        //
        //     callback(actionContext);
        //     return continuation();
        //
        // Argument 0 is the filter instance. Argument 1 is the action context for the
        // observer, argument 2 is the cancellation token, and argument 3 is the continuation.
        // The first Invoke consumes the observer and its context. The continuation takes
        // no arguments and leaves its task on the stack for Ret. Returning that task
        // directly preserves Web API's cancellation and exception behavior.
        il = executeImplementation.GetILGenerator();
        il.Emit(OpCodes.Ldsfld, callback);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, typeof(Action<object>).GetMethod(nameof(Action<object>.Invoke))!);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Callvirt, invoke);
        il.Emit(OpCodes.Ret);
        filter.DefineMethodOverride(executeImplementation, execute);

        var type = filter.CreateType();
        type.GetField(callback.Name, BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, observe);
        return Activator.CreateInstance(type)!;
    }
}

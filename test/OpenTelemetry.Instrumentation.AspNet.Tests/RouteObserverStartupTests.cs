// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Web;
using System.Web.Http;
using System.Web.Http.Dispatcher;
using System.Web.Http.Routing;
using System.Web.Http.WebHost;
using System.Web.Routing;
using OpenTelemetry.Trace;
using Mvc = System.Web.Mvc;

namespace OpenTelemetry.Instrumentation.AspNet.Tests;

public class RouteObserverStartupTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void BeginRequestRegistersRouteObserversOnce(bool enableAfterFirstRequest, bool webApiAlreadyDispatching)
    {
        // The module's first-request gate and the framework registries are AppDomain-wide.
        var domain = AppDomain.CreateDomain(nameof(RouteObserverStartupTests), null, AppDomain.CurrentDomain.SetupInformation);
        try
        {
            var probeType = typeof(StartupProbe);
            var probe = (StartupProbe)domain.CreateInstanceAndUnwrap(probeType.Assembly.FullName, probeType.FullName);
            probe.Verify(enableAfterFirstRequest, webApiAlreadyDispatching);
        }
        finally
        {
            AppDomain.Unload(domain);
        }
    }

    private sealed class StartupProbe : MarshalByRefObject
    {
        private const string MvcTemplate = "{controller}/{action}/{id}";
        private const string WebApiTemplate = "api/{controller}/{action}/{id}";
        private const string WebApiRouteName = "StartupVerification";

        private static readonly FieldInfo ApplicationContext = typeof(HttpApplication).GetField("_context", BindingFlags.Instance | BindingFlags.NonPublic)!;
        private static readonly MethodInfo BeginRequest = typeof(TelemetryHttpModule).GetMethod("Application_BeginRequest", BindingFlags.Instance | BindingFlags.NonPublic)!;
        private static readonly MethodInfo EndRequest = typeof(TelemetryHttpModule).GetMethod("Application_EndRequest", BindingFlags.Instance | BindingFlags.NonPublic)!;

        public void Verify(bool enableAfterFirstRequest, bool webApiAlreadyDispatching)
        {
            var module = new TelemetryHttpModule();
            var mvcProviders = Mvc.FilterProviders.Providers;
            var mvcProviderCount = mvcProviders.Count;
            var configuration = GlobalConfiguration.Configuration;
            var webApiFilters = configuration.Filters;
            var webApiFilterCount = webApiFilters.Count;
            configuration.Services.Replace(typeof(IAssembliesResolver), new TestAssembliesResolver());
            configuration.Routes.MapHttpRoute(WebApiRouteName, WebApiTemplate);

            if (enableAfterFirstRequest)
            {
                _ = RunRequest(module, webApi: false);
            }

            if (webApiAlreadyDispatching)
            {
                DispatchWebApi(CreateContext(webApi: true)).GetAwaiter().GetResult();
            }

            using var provider = Sdk.CreateTracerProviderBuilder().AddAspNetInstrumentation().Build();

            // Count entries into the hook installed by AddAspNetInstrumentation. Every
            // invocation still runs the original hook and real framework registration.
            var hook = typeof(TelemetryHttpModule).GetProperty("InitializeBeforeFirstRequest", BindingFlags.Static | BindingFlags.NonPublic)!;
            var initialize = Assert.IsType<Action>(hook.GetValue(null));
            var initializationCalls = 0;
            Action initializeAndCount = () =>
            {
                Interlocked.Increment(ref initializationCalls);
                initialize();
            };
            hook.SetValue(null, initializeAndCount);

            var expectedMvcRoute = enableAfterFirstRequest ? MvcTemplate : "Startup/Details/{id}";
            var webApiUsesTemplate = enableAfterFirstRequest || webApiAlreadyDispatching;
            var expectedWebApiRoute = webApiUsesTemplate ? WebApiTemplate : "api/VerifiedSelection/Details/{id}";
            using var start = new Barrier(2);
            Parallel.Invoke(
                () => VerifyConcurrentRequest(webApi: false, expectedMvcRoute),
                () => VerifyConcurrentRequest(webApi: true, expectedWebApiRoute));

            Assert.Equal(expectedMvcRoute, RunRequest(module, webApi: false));
            Assert.Equal(expectedWebApiRoute, RunRequest(module, webApi: true));
            Assert.Equal(enableAfterFirstRequest ? 0 : 1, initializationCalls);
            Assert.Equal(mvcProviderCount + (enableAfterFirstRequest ? 0 : 1), mvcProviders.Count);
            Assert.Equal(webApiFilterCount + (webApiUsesTemplate ? 0 : 1), webApiFilters.Count);

            void VerifyConcurrentRequest(bool webApi, string expectedRoute)
            {
                Assert.True(start.SignalAndWait(TimeSpan.FromSeconds(10)));
                Assert.Equal(expectedRoute, RunRequest(module, webApi));
            }
        }

        private static string? RunRequest(TelemetryHttpModule module, bool webApi)
        {
            var context = CreateContext(webApi);
            using var application = new HttpApplication();
            ApplicationContext.SetValue(application, context);
            var previous = HttpContext.Current;
            HttpContext.Current = context;
            try
            {
                BeginRequest.Invoke(module, [application, EventArgs.Empty]);
                var activity = Activity.Current;
                try
                {
                    if (webApi)
                    {
                        DispatchWebApi(context).GetAwaiter().GetResult();
                    }
                    else
                    {
                        using var controller = new StartupController { ValidateRequest = false };
                        var wrapper = new HttpContextWrapper(context);
                        var controllerContext = new Mvc.ControllerContext(wrapper, context.Request.RequestContext.RouteData, controller);
                        controller.ControllerContext = controllerContext;
                        Assert.True(new Mvc.ControllerActionInvoker().InvokeAction(controllerContext, "dETAILS"));
                    }
                }
                finally
                {
                    EndRequest.Invoke(module, [application, EventArgs.Empty]);
                }

                return activity?.GetTagItem("http.route") as string;
            }
            finally
            {
                HttpContext.Current = previous;
            }
        }

        private static HttpContext CreateContext(bool webApi)
        {
            if (!webApi)
            {
                return RouteTestHelper.BuildHttpContext("http://localhost/sTARTUP/dETAILS/42", 1, MvcTemplate, "GET");
            }

            var context = RouteTestHelper.BuildHttpContext("http://localhost/api/vERIFIEDsELECTION/dETAILS/42", 3, WebApiTemplate, "GET");
            var route = RouteTable.Routes[WebApiRouteName];
            var routeData = context.Request.RequestContext.RouteData;
            routeData.Route = route;
            routeData.RouteHandler = HttpControllerRouteHandler.Instance;
            return context;
        }

        private static async Task DispatchWebApi(HttpContext context)
        {
            var hostedRouteDataType = typeof(HttpControllerHandler).Assembly.GetType("System.Web.Http.WebHost.Routing.HostedHttpRouteData", throwOnError: true)!;
            var hostedRouteData = (IHttpRouteData)Activator.CreateInstance(hostedRouteDataType, context.Request.RequestContext.RouteData)!;
            using var invoker = new HttpMessageInvoker(GlobalConfiguration.DefaultServer, disposeHandler: false);
            using var request = new HttpRequestMessage(HttpMethod.Get, context.Request.Url);
            request.Properties["MS_HttpContext"] = new HttpContextWrapper(context);
            request.SetRouteData(hostedRouteData);
            using var response = await invoker.SendAsync(request, CancellationToken.None).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        private sealed class StartupController : Mvc.Controller
        {
            [Mvc.HttpGet]
            public Mvc.EmptyResult Details() => new();
        }

        private sealed class TestAssembliesResolver : IAssembliesResolver
        {
            public ICollection<Assembly> GetAssemblies() => [typeof(VerifiedSelectionController).Assembly];
        }
    }
}

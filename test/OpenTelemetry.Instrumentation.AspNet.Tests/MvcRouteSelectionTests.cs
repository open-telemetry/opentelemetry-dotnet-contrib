// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Web;
using System.Web.Mvc;
using System.Web.Mvc.Async;
using OpenTelemetry.Instrumentation.AspNet.Implementation;

namespace OpenTelemetry.Instrumentation.AspNet.Tests;

public class MvcRouteSelectionTests
{
    [Theory]
    [InlineData("today", false, true, "Weather/Today/{id}")]
    [InlineData("weather-today", false, true, "Weather/Weather-Today/{id}")]
    [InlineData("unknown", false, false, "{controller}/{action}/{id}")]
    [InlineData("today", true, true, "{controller}/{action}/{id}")]
    public void UsesCanonicalNamesOnlyWhenMvcSelectsTheOuterAction(
        string requestedAction,
        bool childAction,
        bool selected,
        string expectedRoute)
    {
        var context = CreateContext(requestedAction);
        var routeData = context.Request.RequestContext.RouteData;
        if (childAction)
        {
            routeData.DataTokens["ParentActionViewContext"] = new object();
        }

        using var controller = new WeatherController { ValidateRequest = false };
        var controllerContext = new ControllerContext(context, routeData, controller);
        controller.ControllerContext = controllerContext;

        // Use the application's stock invoker and global provider collection; the
        // instrumentation must register its observer without app configuration.
        var invoker = new ControllerActionInvoker();
        VerifiedRouteCapture.RegisterMvcAtStartup();
        VerifiedRouteCapture.Enable(context);
        Assert.Equal(selected, invoker.InvokeAction(controllerContext, requestedAction));
        Assert.Equal(expectedRoute, new HttpRequestRouteHelper().GetRouteTemplate(context.Request, context));
    }

    [Fact]
    public void UsesDefaultMvcActionInvokerForTaskAction()
    {
        const string RequestedAction = "task-weather";
        var context = CreateContext(RequestedAction);
        using var controller = new WeatherController { ValidateRequest = false };
        var controllerContext = new ControllerContext(context, context.Request.RequestContext.RouteData, controller);
        controller.ControllerContext = controllerContext;

        var invoker = Assert.IsType<IAsyncActionInvoker>(controller.ActionInvoker, exactMatch: false);
        VerifiedRouteCapture.RegisterMvcAtStartup();
        VerifiedRouteCapture.Enable(context);
        var result = invoker.BeginInvokeAction(controllerContext, RequestedAction, null, null);
        Assert.True(invoker.EndInvokeAction(result));
        Assert.Equal("Weather/Task-Weather/{id}", new HttpRequestRouteHelper().GetRouteTemplate(context.Request, context));
    }

    [Theory]
    [InlineData("forecast", "LegacyWeather/Forecast/{id}")]
    [InlineData("weekly-weather-async", "LegacyWeather/Weekly-Weather-Async/{id}")]
    public void UsesCanonicalNamesForLegacyAsyncActions(string requestedAction, string expectedRoute)
    {
        var context = CreateContext(requestedAction, "legacyweather");
        using var controller = new LegacyWeatherController();
        var controllerContext = new ControllerContext(context, context.Request.RequestContext.RouteData, controller);
        controller.ControllerContext = controllerContext;

        var controllerDescriptor = new ReflectedAsyncControllerDescriptor(typeof(LegacyWeatherController));
        var actionDescriptor = Assert.IsType<ReflectedAsyncActionDescriptor>(controllerDescriptor.FindAction(controllerContext, requestedAction));
        var providers = new FilterProviderCollection();
        Assert.True(MvcRouteSelection.TryRegister(providers));
        VerifiedRouteCapture.Enable(context);

        _ = providers.GetFilters(controllerContext, actionDescriptor);

        Assert.Equal(expectedRoute, new HttpRequestRouteHelper().GetRouteTemplate(context.Request, context));
    }

    [Fact]
    public void RegistrationPreservesExistingProviderIteratorAndRefreshesMvcCache()
    {
        var context = CreateContext("today");
        using var controller = new WeatherController { ValidateRequest = false };
        var controllerContext = new ControllerContext(context, context.Request.RequestContext.RouteData, controller);
        controller.ControllerContext = controllerContext;
        var controllerDescriptor = new ReflectedControllerDescriptor(typeof(WeatherController));
        var actionDescriptor = Assert.IsType<ReflectedActionDescriptor>(controllerDescriptor.FindAction(controllerContext, "today"));
        var first = new FilterAttributeFilterProvider();
        var second = new ControllerInstanceFilterProvider();
        var providers = new FilterProviderCollection { first, second };

        // Prime MVC's provider cache and start enumerating the existing list.
        _ = providers.GetFilters(controllerContext, actionDescriptor);
        using var activeIterator = providers.GetEnumerator();
        Assert.True(activeIterator.MoveNext());
        Assert.Same(first, activeIterator.Current);

        Assert.True(MvcRouteSelection.TryRegister(providers));

        Assert.True(activeIterator.MoveNext());
        Assert.Same(second, activeIterator.Current);
        Assert.False(activeIterator.MoveNext());
        Assert.Equal(3, providers.Count);
        Assert.Same(first, providers[0]);
        Assert.Same(second, providers[1]);

        VerifiedRouteCapture.Enable(context);
        _ = providers.GetFilters(controllerContext, actionDescriptor);
        Assert.Equal("Weather/Today/{id}", new HttpRequestRouteHelper().GetRouteTemplate(context.Request, context));
    }

    private static HttpContextWrapper CreateContext(string requestedAction, string requestedController = "weather")
        => new(RouteTestHelper.BuildHttpContext(
            $"http://localhost/{requestedController}/{requestedAction}/10",
            1,
            "{controller}/{action}/{id}",
            "GET"));

    private sealed class WeatherController : Controller
    {
        [HttpGet]
        public EmptyResult Today() => new();

        [HttpGet]
        [ActionName("Weather-Today")]
        public EmptyResult AlternateName() => new();

        [HttpGet]
        [ActionName("Task-Weather")]
        public Task<EmptyResult> GetForecast() => Task.FromResult(new EmptyResult());
    }

    private sealed class LegacyWeatherController : AsyncController
    {
        [HttpGet]
        public void ForecastAsync()
        {
        }

        [HttpGet]
        public EmptyResult ForecastCompleted() => new();

        [HttpGet]
        [ActionName("Weekly-Weather-Async")]
        public void WeeklyForecastAsync()
        {
        }

        [HttpGet]
        public EmptyResult WeeklyForecastCompleted() => new();
    }
}

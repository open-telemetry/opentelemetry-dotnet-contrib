// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Web;
using System.Web.Routing;
using OpenTelemetry.Instrumentation.AspNet.Implementation;

namespace OpenTelemetry.Instrumentation.AspNet.Tests;

public class HttpRequestRouteHelperTests
{
    [Fact]
    public void GetRouteTemplate_DoesNotThrow_WhenRouteDefaultsAreNull()
    {
        var routeData = new RouteData { Route = new Route("custom/{value}", routeHandler: null) };
        var request = CreateRequest(routeData, "http://localhost/custom/value");

        Assert.Equal("custom/{value}", new HttpRequestRouteHelper().GetRouteTemplate(request));
    }

    [Fact]
    public void GetRouteTemplate_DoesNotThrow_WhenControllerAndActionAreMissing()
    {
        var routeData = new RouteData { Route = new Route("custom/{controller}/{action}/{value}", routeHandler: null) };
        var request = CreateRequest(routeData, "http://localhost/custom/value");

        Assert.Equal("custom/{controller}/{action}/{value}", new HttpRequestRouteHelper().GetRouteTemplate(request));
    }

    [Fact]
    public void GetRouteTemplate_DoesNotTrustControllerAndActionRouteValues()
    {
        var routeHelper = new HttpRequestRouteHelper();

        // A handler can complete a request before a controller or action is selected.
        Assert.Equal(
            "{controller}/{action}/{id}",
            routeHelper.GetRouteTemplate(CreateConventionalRequest("Unverified", "Action", "1")));
        Assert.Equal(
            "{controller}/{action}/{id}",
            routeHelper.GetRouteTemplate(CreateConventionalRequest("Orders", "Details", "2")));
    }

    [Fact]
    public void GetRouteTemplate_UsesConfiguredControllerAndActionDefaults()
    {
        var routeHelper = new HttpRequestRouteHelper();

        Assert.Equal(
            "Home/Index/{id}",
            routeHelper.GetRouteTemplate(CreateConventionalRequest("home", "INDEX", "1")));

        // A value that differs from the configured default is still unverified.
        Assert.Equal(
            "Home/{action}/{id}",
            routeHelper.GetRouteTemplate(CreateConventionalRequest("Home", "Unknown", "1")));
    }

    [Fact]
    public void GetRouteTemplate_UsesSelectionOnlyForTheOriginalRouteAndBoundValues()
    {
        const string Template = "{controller}/{action}/{id}";
        var context = new HttpContextWrapper(RouteTestHelper.BuildHttpContext("http://localhost/orders/DETAILS/1", 1, Template, "GET"));
        var routeHelper = new HttpRequestRouteHelper();
        var request = context.Request;
        var routeData = request.RequestContext.RouteData;
        VerifiedRouteCapture.Enable(context);

        VerifiedRouteCapture.Record(context, routeData, "Orders", "Details");
        Assert.Equal("Orders/Details/{id}", routeHelper.GetRouteTemplate(request, context));

        routeData.Values["action"] = "Unhandled";
        Assert.Equal("Orders/{action}/{id}", routeHelper.GetRouteTemplate(request, context));

        var unrelatedContext = new HttpContextWrapper(RouteTestHelper.BuildHttpContext("http://localhost/orders/DETAILS/1", 1, Template, "GET"));
        Assert.Equal(Template, routeHelper.GetRouteTemplate(unrelatedContext.Request, unrelatedContext));

        // A transfer can replace the route within the same System.Web request.
        request.RequestContext.RouteData = unrelatedContext.Request.RequestContext.RouteData;
        Assert.Equal(Template, routeHelper.GetRouteTemplate(request, context));
    }

    [Fact]
    public void GetRouteTemplate_DoesNotSubstituteEmptyDefaults()
    {
        const string Template = "Products/{action}";
        var route = new Route(Template, new RouteValueDictionary { ["action"] = string.Empty }, routeHandler: null);
        var routeData = new RouteData { Route = route };
        routeData.Values["action"] = string.Empty;

        Assert.Equal(Template, new HttpRequestRouteHelper().GetRouteTemplate(CreateRequest(routeData)));
    }

    [Theory]
    [InlineData("items/{id}", null)]
    [InlineData("orders/{id}", "orders/{id}")]
    public void GetRouteTemplate_RequiresMatchingWebApiAttributeSubrouteTemplates(string secondTemplate, string? expectedTemplate)
    {
        var routeData = new RouteData();
        routeData.Values["MS_SubRoutes"] = new[]
        {
            new { Route = new { RouteTemplate = "orders/{id}" } },
            new { Route = new { RouteTemplate = secondTemplate } },
        };

        Assert.Equal(expectedTemplate, new HttpRequestRouteHelper().GetRouteTemplate(CreateRequest(routeData)));
    }

    [Fact]
    public void GetRouteTemplate_UsesOneRouteForManyControllerAndActionValues()
    {
        var routeHelper = new HttpRequestRouteHelper();

        for (var i = 0; i < 2001; i++)
        {
            var request = CreateConventionalRequest($"c{i}", $"a{i}", "1");
            Assert.Equal("{controller}/{action}/{id}", routeHelper.GetRouteTemplate(request));
        }
    }

    [Fact]
    public void GetRouteTemplate_OmitsUnusedDefaultParameters()
    {
        var routeHelper = new HttpRequestRouteHelper();

        Assert.Equal(
            "{controller}/{action}",
            routeHelper.GetRouteTemplate(CreateConventionalRequest("Orders", "Details", id: null)));
    }

    [Fact]
    public void GetRouteTemplate_NormalizesTrailingSlashes()
    {
        var routeData = new RouteData { Route = new Route("custom/{value}/", routeHandler: null) };
        var request = CreateRequest(routeData, "http://localhost/custom/value");

        Assert.Equal("custom/{value}", new HttpRequestRouteHelper().GetRouteTemplate(request));
    }

    private static HttpRequestWrapper CreateConventionalRequest(string controller, string action, string? id)
    {
        // Equivalent of routes.MapRoute("Default", "{controller}/{action}/{id}", new { controller = "Home", action = "Index", id = UrlParameter.Optional })
        var route = new Route(
            "{controller}/{action}/{id}",
            new RouteValueDictionary
            {
                ["controller"] = "Home",
                ["action"] = "Index",
                ["id"] = new { }, // Marks the parameter as optional, like UrlParameter.Optional.
            },
            routeHandler: null);

        var routeData = new RouteData { Route = route };
        routeData.Values["controller"] = controller;
        routeData.Values["action"] = action;
        if (id is not null)
        {
            routeData.Values["id"] = id;
        }

        return CreateRequest(routeData, $"http://localhost/{controller}/{action}/{id}");
    }

    private static HttpRequestWrapper CreateRequest(RouteData routeData, string url = "http://localhost/orders/1")
    {
        var request = new HttpRequest(string.Empty, url, string.Empty)
        {
            RequestContext = new RequestContext { RouteData = routeData },
        };

        return new HttpRequestWrapper(request);
    }
}

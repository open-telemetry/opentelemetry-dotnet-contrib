// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Web;
using System.Web.Http;
using System.Web.Http.Dispatcher;
using System.Web.Http.Filters;
using System.Web.Http.Routing;
using System.Web.Http.WebHost;
using System.Web.Routing;
using OpenTelemetry.Instrumentation.AspNet.Implementation;

namespace OpenTelemetry.Instrumentation.AspNet.Tests;

public class WebApiRouteSelectionTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public Task RecordsOnlyTheSelectedActionForTheOuterHostedRequest(bool earlyResponse, bool isBatchRequest)
        => VerifySelection(earlyResponse, isBatchRequest, shareConfiguration: false);

    [Fact]
    public Task RecordsTheSelectedActionOnBothServersWithASharedConfiguration()
        => VerifySelection(earlyResponse: false, isBatchRequest: false, shareConfiguration: true);

    [Fact]
    public Task IgnoresHostedRouteDataWithEqualValuesInADifferentDictionary()
        => VerifySelection(
            earlyResponse: false,
            isBatchRequest: false,
            shareConfiguration: false,
            replaceWebApiRouteData: (hostedRouteData, hostRouteData) =>
            {
                var otherRouteData = new RouteData(hostRouteData.Route, hostRouteData.RouteHandler);
                foreach (var value in hostRouteData.Values)
                {
                    otherRouteData.Values.Add(value.Key, value.Value);
                }

                return (IHttpRouteData)Activator.CreateInstance(hostedRouteData.GetType(), otherRouteData)!;
            });

    [Fact]
    public Task IgnoresCustomRouteDataWithTheOuterRequestsValues()
        => VerifySelection(
            earlyResponse: false,
            isBatchRequest: false,
            shareConfiguration: false,
            replaceWebApiRouteData: (hostedRouteData, hostRouteData) => new CustomRouteData(hostedRouteData.Route, hostRouteData.Values));

    [Fact]
    public void RegistrationPreservesExistingFilterEnumerators()
    {
        _ = typeof(HttpControllerHandler).Assembly;
        using var configuration = new HttpConfiguration();
        var filters = configuration.Filters;
        var applicationFilter = new AuthorizeAttribute();
        filters.Add(applicationFilter);
        using var enumeration = filters.GetEnumerator();
        Assert.True(enumeration.MoveNext());
        var existingEntry = enumeration.Current;

        Assert.True(WebApiRouteSelection.TryRegister(configuration));
        Assert.False(enumeration.MoveNext());
        Assert.Same(filters, configuration.Filters);
        Assert.Collection(
            filters,
            entry => Assert.Same(existingEntry, entry),
            entry => Assert.IsType<IActionFilter>(entry.Instance, exactMatch: false));

        Assert.True(WebApiRouteSelection.TryRegister(configuration));
        Assert.Equal(2, filters.Count);
    }

    private static async Task VerifySelection(
        bool earlyResponse,
        bool isBatchRequest,
        bool shareConfiguration,
        Func<IHttpRouteData, RouteData, IHttpRouteData>? replaceWebApiRouteData = null)
    {
        using var configuration = new HttpConfiguration();
        configuration.Services.Replace(typeof(IAssembliesResolver), new TestAssembliesResolver());
        if (earlyResponse)
        {
            configuration.MessageHandlers.Add(new EarlyResponseHandler());
        }

        const string RouteTemplate = "api/{controller}/{action}/{id}";
        var webApiRoute = configuration.Routes.MapHttpRoute("Test", RouteTemplate);
        var webHostAssembly = typeof(HttpControllerHandler).Assembly;
        var hostRouteType = webHostAssembly.GetType("System.Web.Http.WebHost.Routing.HttpWebRoute", throwOnError: true)!;
        var hostRoute = (Route)Activator.CreateInstance(
            hostRouteType,
            RouteTemplate,
            new RouteValueDictionary(),
            new RouteValueDictionary(),
            new RouteValueDictionary(),
            HttpControllerRouteHandler.Instance,
            webApiRoute)!;
        var hostedRouteDataType = webHostAssembly.GetType("System.Web.Http.WebHost.Routing.HostedHttpRouteData", throwOnError: true)!;
        var uri = new Uri("http://localhost/api/vERIFIEDsELECTION/dETAILS/42");

        Assert.True(WebApiRouteSelection.TryRegister(configuration));
        using var server = new HttpServer(configuration);
        using var otherServer = shareConfiguration ? new HttpServer(configuration) : null;
        await VerifyRequest(server);
        if (otherServer != null)
        {
            await VerifyRequest(otherServer);
        }

        async Task VerifyRequest(HttpServer currentServer)
        {
            var hostRouteData = new RouteData(hostRoute, HttpControllerRouteHandler.Instance);
            hostRouteData.Values["controller"] = "vERIFIEDsELECTION";
            hostRouteData.Values["action"] = "dETAILS";
            hostRouteData.Values["id"] = "42";
            var webApiRouteData = (IHttpRouteData)Activator.CreateInstance(hostedRouteDataType, hostRouteData)!;
            if (replaceWebApiRouteData != null)
            {
                webApiRouteData = replaceWebApiRouteData(webApiRouteData, hostRouteData);
            }

            var context = new TestContext(uri, hostRouteData);
            VerifiedRouteCapture.Enable(context);
            using var invoker = new HttpMessageInvoker(currentServer, disposeHandler: false);
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Properties["MS_HttpContext"] = context;
            request.SetRouteData(webApiRouteData);
            if (isBatchRequest)
            {
                request.Properties["MS_BatchRequest"] = true;
            }

            using var response = await invoker.SendAsync(request, Xunit.TestContext.Current.CancellationToken);
            Assert.Equal(earlyResponse ? HttpStatusCode.NoContent : HttpStatusCode.OK, response.StatusCode);

            var selection = VerifiedRouteCapture.GetSelection(context, hostRouteData);
            if (earlyResponse || isBatchRequest || replaceWebApiRouteData != null)
            {
                Assert.Null(selection);
            }
            else
            {
                Assert.NotNull(selection);
                Assert.Equal("VerifiedSelection", selection.Controller);
                Assert.Equal("Details", selection.Action);
            }
        }
    }

    private sealed class CustomRouteData(IHttpRoute route, RouteValueDictionary values) : IHttpRouteData
    {
        public IHttpRoute Route { get; } = route;

        public IDictionary<string, object> Values { get; } = values;
    }

    private sealed class TestAssembliesResolver : IAssembliesResolver
    {
        public ICollection<Assembly> GetAssemblies() => [typeof(VerifiedSelectionController).Assembly];
    }

    private sealed class EarlyResponseHandler : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
    }

    private sealed class TestContext : HttpContextBase
    {
        public TestContext(Uri uri, RouteData routeData)
        {
            this.Request = new TestRequest(uri, new RequestContext(this, routeData));
        }

        public override IDictionary Items { get; } = new Hashtable();

        public override HttpRequestBase Request { get; }
    }

    private sealed class TestRequest(Uri uri, RequestContext requestContext) : HttpRequestBase
    {
        public override Uri Url => uri;

        public override string HttpMethod => "GET";

        public override RequestContext RequestContext { get; set; } = requestContext;
    }
}

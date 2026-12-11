// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Web;
using System.Web.Routing;

namespace OpenTelemetry.Instrumentation.AspNet.Implementation;

/// <summary>
/// Helper class for processing http requests.
/// </summary>
internal sealed class HttpRequestRouteHelper
{
    private readonly PropertyFetcher<object> routeFetcher = new("Route");
    private readonly PropertyFetcher<string> routeTemplateFetcher = new("RouteTemplate");

    /// <summary>
    /// Extracts the route template from the <see cref="HttpRequest"/>.
    /// </summary>
    /// <remarks>
    /// The <c>controller</c> and <c>action</c> route values of a conventional route can come
    /// from the URL before a controller or action has been selected. Only substitute a
    /// framework-verified name or a configured default that matches the bound route value.
    /// </remarks>
    /// <param name="request">The <see cref="HttpRequest"/> being processed.</param>
    /// <param name="context">The context that can contain the framework's action selection.</param>
    /// <returns>The route template or <see langword="null"/>.</returns>
    internal string? GetRouteTemplate(HttpRequestBase request, HttpContextBase? context = null)
    {
        var routeData = request.RequestContext?.RouteData;
        if (routeData == null)
        {
            return null;
        }

        string? template = null;
        if (routeData.Values.TryGetValue("MS_SubRoutes", out var msSubRoutes))
        {
            // WebAPI attribute routing flows here. Use reflection to not take a dependency on microsoft.aspnet.webapi.core\[version]\lib\[framework]\System.Web.Http.

            if (msSubRoutes is Array { Length: >= 1 } attributeRouting)
            {
                // The selected action is not available here. Only use the route if every
                // candidate has the same template, regardless of its HTTP method.
                for (var index = 0; index < attributeRouting.Length; index++)
                {
                    var subRouteData = attributeRouting.GetValue(index);
                    _ = this.routeFetcher.TryFetch(subRouteData, out var route);
                    if (!this.routeTemplateFetcher.TryFetch(route, out var candidate) || candidate == null)
                    {
                        return null;
                    }

                    if (index > 0 && !string.Equals(template, candidate, StringComparison.Ordinal))
                    {
                        return null;
                    }

                    template = candidate;
                }
            }
        }
        else if (routeData.Route is Route route)
        {
            // MVC + WebAPI traditional routing & MVC attribute routing flow here.
            template = BuildRouteTemplate(route, routeData, VerifiedRouteCapture.GetSelection(context, routeData));
        }

        return template;
    }

    private static string BuildRouteTemplate(Route route, RouteData routeData, VerifiedRouteCapture.Selection? selection)
    {
        var template = route.Url;
        if (string.IsNullOrEmpty(template))
        {
            return template;
        }

        var sb = new StringBuilder(template.Length);

        var i = 0;
        while (i < template.Length)
        {
            if (template[i] == '{')
            {
                var end = template.IndexOf('}', i + 1);
                if (end != -1)
                {
                    var defaults = route.Defaults;
                    var values = routeData.Values;
                    var token = template.Substring(i + 1, end - i - 1);

                    if (defaults != null && defaults.ContainsKey(token) && !values.ContainsKey(token))
                    {
                        // Ignore defaults with no values.
                    }
                    else if (GetTrustedName(token, defaults, values, selection) is { } name)
                    {
                        sb.Append(name);
                    }
                    else
                    {
                        sb.Append('{').Append(token).Append('}');
                    }

                    i = end + 1;
                    continue;
                }
            }

            sb.Append(template[i]);
            i++;
        }

        // Normalizes endings by removing trailing slashes.
        var len = sb.Length;
        while (len > 0 && sb[len - 1] == '/')
        {
            len--;
        }

        return sb.ToString(0, len);
    }

    private static string? GetTrustedName(
        string token,
        RouteValueDictionary? defaults,
        RouteValueDictionary values,
        VerifiedRouteCapture.Selection? selection)
    {
        var isController = string.Equals(token, "controller", StringComparison.OrdinalIgnoreCase);
        if (!isController && !string.Equals(token, "action", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var boundName = values[token] as string;
        var configuredName = defaults?[token] as string;
        if (!string.IsNullOrWhiteSpace(configuredName) &&
            string.Equals(configuredName, boundName, StringComparison.OrdinalIgnoreCase))
        {
            return configuredName;
        }

        var verifiedName = isController ? selection?.Controller : selection?.Action;
        if (!string.IsNullOrWhiteSpace(verifiedName) &&
            string.Equals(verifiedName, boundName, StringComparison.OrdinalIgnoreCase))
        {
            return verifiedName;
        }

        return null;
    }
}

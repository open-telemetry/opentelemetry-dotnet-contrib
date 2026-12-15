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

        if (!routeData.Values.TryGetValue("MS_SubRoutes", out var subRoutes))
        {
            return routeData.Route is Route route
                ? BuildRouteTemplate(route, routeData, VerifiedRouteCapture.GetSelection(context, routeData))
                : null;
        }

        if (subRoutes is not Array { Length: > 0 } attributeRoutes)
        {
            return null;
        }

        // Read Web API attribute routes without a dependency on System.Web.Http.
        // Use the template only when every candidate agrees.
        string? template = null;
        for (var index = 0; index < attributeRoutes.Length; index++)
        {
            _ = this.routeFetcher.TryFetch(attributeRoutes.GetValue(index), out var route);
            if (!this.routeTemplateFetcher.TryFetch(route, out var candidate) || candidate == null ||
                (template != null && !string.Equals(template, candidate, StringComparison.Ordinal)))
            {
                return null;
            }

            template = candidate;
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
        var defaults = route.Defaults;
        var values = routeData.Values;

        for (var index = 0; index < template.Length; index++)
        {
            if (template[index] != '{')
            {
                sb.Append(template[index]);
                continue;
            }

            var end = template.IndexOf('}', index + 1);
            if (end < 0)
            {
                sb.Append(template, index, template.Length - index);
                break;
            }

            var token = template.Substring(index + 1, end - index - 1);

            // Omit defaulted tokens with no bound value.
            if (defaults == null || !defaults.ContainsKey(token) || values.ContainsKey(token))
            {
                if (GetTrustedName(token, defaults, values, selection) is { } name)
                {
                    sb.Append(name);
                }
                else
                {
                    sb.Append(template, index, end - index + 1);
                }
            }

            index = end;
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

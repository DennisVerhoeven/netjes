using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.Routing.Template;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Netjes.Routing;

/// <summary>
/// Which endpoints answer a path, for the locale redirects and the unprefixed default locale, without running routing:
/// <see cref="Matches"/> asks whether a localized page answers it (a page endpoint, a page file's, a loader's or a page
/// action's, whose route starts with the locale parameter), and <see cref="IsTakenByAnother"/> whether an endpoint
/// that answers <c>GET</c> and is no localized page does, from every endpoint data source. A route's constraints are
/// checked (a page's catch-all takes at least one segment), its HTTP methods for <see cref="IsTakenByAnother"/> only:
/// the request goes on to routing with the path, which checks both. The matchers are built on first use and again after
/// the endpoints change (a page added in development).
/// </summary>
internal sealed class LocalizedPageMatcher(EndpointDataSource endpoints, IInlineConstraintResolver constraints, IOptions<NetjesLocalizationOptions> options)
{
    private readonly Lock _gate = new();
    private volatile Matchers? _matchers;
    private IDisposable? _watch;

    private sealed record Route(TemplateMatcher Template, IReadOnlyList<(string Name, IRouteConstraint Constraint)> Constraints);

    private sealed record Matchers(Route[] Localized, Route[] Others);

    /// <summary>Whether a localized page answers the path.</summary>
    public bool Matches(string path) => Any(Current().Localized, path, onError: false);

    /// <summary>
    /// Whether an endpoint that answers <c>GET</c> and is no localized page answers the path: a page outside the locale
    /// parameter or an endpoint of the app's. The not-found fallbacks, which take every path, are left out.
    /// </summary>
    public bool IsTakenByAnother(string path) => Any(Current().Others, path, onError: true);

    /// <summary>Whether the route's first segment is the locale parameter alone: <c>/{lang}/about</c>.</summary>
    public static bool StartsWithLocale(RoutePattern pattern, string parameter) =>
        pattern.PathSegments is [{ IsSimple: true, Parts: [RoutePatternParameterPart { IsCatchAll: false } first] }, ..]
        && string.Equals(first.Name, parameter, StringComparison.OrdinalIgnoreCase);

    private static bool Any(Route[] routes, string path, bool onError)
    {
        var values = new RouteValueDictionary();
        foreach (var route in routes)
        {
            values.Clear();
            if (route.Template.TryMatch(path, values) && Fits(route, values, onError))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether the values meet the route's constraints; <paramref name="onError"/> for a constraint that throws without a request.</summary>
    private static bool Fits(Route route, RouteValueDictionary values, bool onError)
    {
        foreach (var (name, constraint) in route.Constraints)
        {
            try
            {
                if (!constraint.Match(httpContext: null, route: null, name, values, RouteDirection.IncomingRequest))
                {
                    return false;
                }
            }
            catch (Exception)
            {
                return onError;
            }
        }

        return true;
    }

    private Matchers Current()
    {
        if (_matchers is { } matchers)
        {
            return matchers;
        }

        lock (_gate)
        {
            if (_matchers is { } built)
            {
                return built;
            }

            // Watched before the endpoints are read, so a change while they are read builds them again.
            _watch ??= ChangeToken.OnChange(endpoints.GetChangeToken, () =>
            {
                lock (_gate)
                {
                    _matchers = null;
                }
            });
            var parameter = options.Value.RouteParameter;
            var routes = endpoints.Endpoints
                .OfType<RouteEndpoint>()
                .Where(e => e.Metadata.GetMetadata<ISuppressMatchingMetadata>()?.SuppressMatching != true)
                .ToList();
            var localized = routes
                .Where(e => e.Metadata.GetMetadata<PageEndpointMetadata>() is { Pattern: not null } && StartsWithLocale(e.RoutePattern, parameter))
                .Select(e => e.RoutePattern);
            var others = routes
                .Where(e => e.Metadata.GetMetadata<PageEndpointMetadata>() switch
                {
                    { Pattern: null } => false,
                    { } => !StartsWithLocale(e.RoutePattern, parameter),
                    null => true,
                })
                .Where(e => e.Order != int.MaxValue
                    && (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods is not { Count: > 0 } methods
                        || methods.Contains(HttpMethods.Get, StringComparer.OrdinalIgnoreCase)))
                .Select(e => e.RoutePattern);
            built = new Matchers([.. localized.DistinctBy(p => p.RawText).Select(RouteOf)], [.. others.DistinctBy(p => p.RawText).Select(RouteOf)]);
            _matchers = built;
            return built;
        }
    }

    private Route RouteOf(RoutePattern pattern)
    {
        var list = new List<(string, IRouteConstraint)>();
        foreach (var (name, policies) in pattern.ParameterPolicies)
        {
            foreach (var policy in policies)
            {
                var constraint = policy.ParameterPolicy as IRouteConstraint
                    ?? (policy.Content is { } content ? constraints.ResolveConstraint(content) : null);
                if (constraint is not null)
                {
                    list.Add((name, constraint));
                }
            }
        }

        return new Route(new TemplateMatcher(new RouteTemplate(pattern), new RouteValueDictionary(pattern.Defaults)), list);
    }
}

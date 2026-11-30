using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.Routing.Template;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Netjes.Routing;

/// <summary>
/// Whether a path is one a localized page answers: a page endpoint (a page file's, a loader's or a page action's) whose
/// route starts with the locale parameter, from every endpoint data source. The locale redirects and the unprefixed
/// default locale ask it for the path with a locale in front. Route constraints and HTTP methods are not checked: the
/// request goes on to routing with that path, which checks both. The matchers are built on first use and again after
/// the endpoints change (a page added in development).
/// </summary>
internal sealed class LocalizedPageMatcher(EndpointDataSource endpoints, IOptions<NetjesLocalizationOptions> options)
{
    private readonly Lock _gate = new();
    private volatile TemplateMatcher[]? _matchers;
    private IDisposable? _watch;

    public bool Matches(string path)
    {
        var values = new RouteValueDictionary();
        foreach (var matcher in Matchers())
        {
            values.Clear();
            if (matcher.TryMatch(path, values))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether the route's first segment is the locale parameter alone: <c>/{lang}/about</c>.</summary>
    public static bool StartsWithLocale(RoutePattern pattern, string parameter) =>
        pattern.PathSegments is [{ IsSimple: true, Parts: [RoutePatternParameterPart { IsCatchAll: false } first] }, ..]
        && string.Equals(first.Name, parameter, StringComparison.OrdinalIgnoreCase);

    private TemplateMatcher[] Matchers()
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
            built = [.. endpoints.Endpoints
                .OfType<RouteEndpoint>()
                .Where(e => e.Metadata.GetMetadata<PageEndpointMetadata>() is { Pattern: not null } && StartsWithLocale(e.RoutePattern, parameter))
                .Select(e => e.RoutePattern)
                .DistinctBy(p => p.RawText)
                .Select(p => new TemplateMatcher(new RouteTemplate(p), new RouteValueDictionary(p.Defaults)))];
            _matchers = built;
            return built;
        }
    }
}

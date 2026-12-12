using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace Netjes.Routing;

/// <summary>Follows Netjes's canonical redirects without running any destination endpoint or writing a response.</summary>
internal sealed class CanonicalRedirects(RouteProbe routes, LocaleRouting? locales, OtherSpellings? spellings)
{
    private const int MaxHops = 8;

    public ValueTask<bool> CanFollowAsync(HttpContext http, Uri source, Uri target) =>
        CanFollowAsync(http, source, target, MaxHops);

    private async ValueTask<bool> CanFollowAsync(HttpContext http, Uri source, Uri target, int hopsLeft)
    {
        // Fragments do not reach the server. Keep escaped route values and query strings distinct.
        if (hopsLeft == 0 || (source.AbsolutePath == target.AbsolutePath
            && source.GetComponents(UriComponents.Query, UriFormat.UriEscaped) == target.GetComponents(UriComponents.Query, UriFormat.UriEscaped)))
        {
            return false;
        }

        if (locales is null && spellings is null)
        {
            return true;
        }

        PathString path;
        try
        {
            path = PathString.FromUriComponent(target.AbsolutePath);
        }
        catch (InvalidOperationException)
        {
            // The server rejects the path before routing.
            return true;
        }

        var pathBase = PathString.Empty;
        if (http.Request.PathBase.HasValue && !path.StartsWithSegments(http.Request.PathBase, out pathBase, out path))
        {
            // The location is outside this app's base path.
            return true;
        }

        HashSet<string>? followed = null;
        foreach (var language in ProbeLanguages(http))
        {
            if (await NextLocationAsync(http, target, pathBase, path, language) is { } location
                && (followed ??= new(StringComparer.Ordinal)).Add(location)
                && (!Uri.TryCreate(target, location, out var next) || !await CanFollowAsync(http, source, next, hopsLeft - 1)))
            {
                return false;
            }
        }

        return true;
    }

    private IEnumerable<StringValues> ProbeLanguages(HttpContext http)
    {
        var original = http.Request.Headers.AcceptLanguage;
        yield return original;
        if (locales?.NegotiatedCultures is not { Count: > 0 } cultures)
        {
            yield break;
        }

        // The destination may see another preference. With no cookie, an explicit language selects each
        // possible locale in turn. No language at all exercises the default.
        if (original.Count > 0)
        {
            yield return StringValues.Empty;
        }

        foreach (var culture in cultures)
        {
            if (!StringValues.Equals(original, culture))
            {
                yield return culture;
            }
        }
    }

    private async ValueTask<string?> NextLocationAsync(HttpContext http, Uri target, PathString pathBase, PathString path, StringValues language)
    {
        // A fresh request for routing, without the source endpoint, route values or unprefixed locale.
        // A cookie scoped to the source path may not reach the destination.
        var probe = new DefaultHttpContext
        {
            RequestServices = http.RequestServices,
            RequestAborted = http.RequestAborted,
            User = http.User,
        };
        probe.Request.Method = http.Request.Method;
        probe.Request.Scheme = http.Request.Scheme;
        probe.Request.PathBase = pathBase;
        probe.Request.Path = path;
        probe.Request.QueryString = new QueryString(target.Query);
        foreach (var header in http.Request.Headers)
        {
            if (!string.Equals(header.Key, HeaderNames.Cookie, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(header.Key, HeaderNames.AcceptLanguage, StringComparison.OrdinalIgnoreCase))
            {
                probe.Request.Headers[header.Key] = header.Value;
            }
        }

        probe.Request.Headers.AcceptLanguage = language;
        probe.Features.GetRequiredFeature<IHttpRequestFeature>().RawTarget = target.PathAndQuery;
        if (await routes.MatchAsync(probe, path.Value ?? "", matchShortCircuits: true) is not { Ambiguous: false } match
            || ShortCircuitRoutes.IsShortCircuit(match.Endpoint))
        {
            return null;
        }

        probe.SetEndpoint(match.Endpoint);
        probe.Request.RouteValues = match.Values;
        if (locales is not null && await locales.RedirectForAsync(probe) is { } locale)
        {
            return locale.Location;
        }

        return spellings?.RedirectLocation(probe, out _)
            ?? probe.GetEndpoint()?.Metadata.GetMetadata<LocaleRedirectMetadata>()?.RedirectLocation(probe);
    }
}

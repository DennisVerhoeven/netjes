using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Netjes.Routing;

/// <summary>Follows Netjes's canonical redirects without running any destination endpoint or writing a response.</summary>
internal sealed class CanonicalRedirects(RouteProbe routes, LocaleRouting? locales, OtherSpellings? spellings)
{
    private const int MaxHops = 8;

    public async ValueTask<bool> CanFollowAsync(HttpContext http, Uri source, Uri target)
    {
        for (var hop = 0; hop < MaxHops; hop++)
        {
            // Fragments do not reach the server. Keep escaped route values and query strings distinct.
            if (source.AbsolutePath == target.AbsolutePath
                && source.GetComponents(UriComponents.Query, UriFormat.UriEscaped) == target.GetComponents(UriComponents.Query, UriFormat.UriEscaped))
            {
                return false;
            }

            if (await NextLocationAsync(http, target) is not { } location)
            {
                return true;
            }

            if (!Uri.TryCreate(target, location, out var next))
            {
                return false;
            }

            target = next;
        }

        return false;
    }

    private async ValueTask<string?> NextLocationAsync(HttpContext http, Uri target)
    {
        if (locales is null && spellings is null)
        {
            return null;
        }

        PathString path;
        try
        {
            path = PathString.FromUriComponent(target.AbsolutePath);
        }
        catch (InvalidOperationException)
        {
            // The server rejects the path before routing.
            return null;
        }

        var pathBase = PathString.Empty;
        if (http.Request.PathBase.HasValue && !path.StartsWithSegments(http.Request.PathBase, out pathBase, out path))
        {
            // The location is outside this app's base path.
            return null;
        }

        // A fresh request for routing, with the method, host and headers a same-origin redirect carries.
        // In particular, do not carry the source endpoint, route values or unprefixed locale into the match.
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
            probe.Request.Headers[header.Key] = header.Value;
        }

        probe.Features.GetRequiredFeature<IHttpRequestFeature>().RawTarget = target.PathAndQuery;
        if (await routes.MatchAsync(probe, path.Value ?? "", matchShortCircuits: true) is not { } match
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

using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Netjes.Rendering;

namespace Netjes.Routing;

/// <summary>
/// On a request without a locale that the endpoint of its path with the default locale in front answers
/// (<see cref="NetjesLocalizationOptions.PrefixDefaultLocale"/> false): the path the visitor sent, which stays the
/// request's path, and the one routing matched, which Netjes's own pattern matching after routing reads
/// (<see cref="LocaleRouting.RoutedPath"/>).
/// </summary>
internal sealed class UnprefixedLocaleFeature(PathString visitorPath, PathString routedPath)
{
    public PathString VisitorPath { get; } = visitorPath;

    public PathString RoutedPath { get; } = routedPath;
}

/// <summary>The locale a visitor gets where the URL names none: the locale cookie, then <c>Accept-Language</c>, then the default.</summary>
internal static class LocaleNegotiation
{
    public static string Negotiate(HttpContext http, NetjesLocalizationOptions options)
    {
        var supported = options.SupportedCultures;
        // The cookie holds a choice the app wrote, a supported culture's name: nothing else in it is followed.
        if (options.LocaleCookie is { Length: > 0 } name && http.Request.Cookies[name] is { Length: > 0 } chosen
            && supported.FirstOrDefault(culture => string.Equals(culture, chosen, StringComparison.OrdinalIgnoreCase)) is { } fromCookie)
        {
            return fromCookie;
        }

        return http.Request.GetTypedHeaders().AcceptLanguage
            .OrderByDescending(language => language.Quality ?? 1)
            .Select(language => Match(supported, language.Value.Value ?? ""))
            .FirstOrDefault(culture => culture is not null)
            ?? supported[0];
    }

    /// <summary>The headers the answer depends on: <c>Accept-Language</c>, and the cookie when there is one.</summary>
    public static void Vary(HttpContext http, NetjesLocalizationOptions options)
    {
        http.Response.Headers.Append(HeaderNames.Vary, HeaderNames.AcceptLanguage);
        if (options.LocaleCookie is { Length: > 0 })
        {
            http.Response.Headers.Append(HeaderNames.Vary, HeaderNames.Cookie);
        }
    }

    /// <summary>
    /// The supported culture a name asks for: the same name in any case, else its language (<c>nl-BE</c> asks for
    /// <c>nl</c>). The same name wins over a language that comes first in the list.
    /// </summary>
    private static string? Match(string[] supported, string name) =>
        supported.FirstOrDefault(culture => string.Equals(culture, name, StringComparison.OrdinalIgnoreCase))
        ?? supported.FirstOrDefault(culture => string.Equals(culture, name.Split('-')[0], StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Right after routing in <c>UseNetjes</c>, with <c>AddNetjesLocalization</c>: the locale redirects and the unprefixed
/// default locale. Both act only on a path routing gave to no endpoint of the app's own: nothing, the not-found
/// fallback, a rejection such as a 405, or a localized page whose locale value is no supported culture (<c>/about</c>
/// on <c>app/[lang]/page.tsx</c>); and only when routing gives the path with a locale in front, for the request's own
/// method and host, to a localized endpoint. Paths below <c>/_netjes/</c> are left alone. Routing is asked by running
/// it for the other path inside the request (<see cref="RouteAsync"/>), so its order, precedence, constraints, methods,
/// hosts and fallbacks decide, as for any request.
/// <list type="bullet">
/// <item>Prefix mode, with <c>MapLocaleRedirect</c>: a <c>GET</c> or <c>HEAD</c> without a file extension that a
/// localized page answers with the visitor's locale in front gets a 307 there.</item>
/// <item>Unprefixed mode: the endpoint routing chose for the path with the default locale in front answers the request
/// (a localized page's own endpoints, its loader, its actions, their authorization and conventions, or an endpoint
/// mapped through a page package's mount below the locale), with its route values, and the request keeps the
/// visitor's path. With <c>MapLocaleRedirect</c>, a visitor of a page whose locale is another culture gets a 307 there
/// instead, where routing gives that culture's URL to the same page. A <c>GET</c> or <c>HEAD</c> for a localized page
/// with the default culture in the URL, as sent, gets a permanent redirect to the URL without it, where that URL would
/// be routed back to the same page.</item>
/// </list>
/// Every location is built from the path the server read, escaped to read the same again, and checked to stay on the
/// site (<see cref="SafeLocation"/>).
/// </summary>
internal sealed class LocaleRouting(NetjesLocalizationOptions options, LocalizationMarker marker, ShortCircuitRoutes shortCircuits, ReExecute reExecute)
{
    private readonly string _default = options.SupportedCultures[0];

    /// <summary>
    /// Set while routing runs for another path inside the request: <see cref="InvokeAsync"/>, right after routing, keeps
    /// what it chose and ends the run there.
    /// </summary>
    private sealed class Probe
    {
        public Endpoint? Endpoint { get; set; }

        public RouteValueDictionary Values { get; set; } = [];

        public bool Done { get; set; }
    }

    /// <summary>The path routing matched: the one with the default locale in front for an unprefixed URL, else the request's.</summary>
    public static PathString RoutedPath(HttpContext http) =>
        http.Features.Get<UnprefixedLocaleFeature>() is { } rewritten ? rewritten.RoutedPath : http.Request.Path;

    /// <summary>Whether the route's first segment is the locale parameter alone: <c>/{lang}/about</c>.</summary>
    public static bool StartsWithLocale(RoutePattern pattern, string parameter) =>
        pattern.PathSegments is [{ IsSimple: true, Parts: [RoutePatternParameterPart { IsCatchAll: false } first] }, ..]
        && string.Equals(first.Name, parameter, StringComparison.OrdinalIgnoreCase);

    public Task InvokeAsync(HttpContext http, RequestDelegate next)
    {
        if (http.Features.Get<Probe>() is { Done: false } probe)
        {
            probe.Endpoint = http.GetEndpoint();
            probe.Values = new RouteValueDictionary(http.Request.RouteValues);
            probe.Done = true;
            return Task.CompletedTask;
        }

        // From an earlier run of the pipeline in this request: something ran it again for another path (a status code
        // page, an exception handler), which is decided anew.
        http.Features.Set<UnprefixedLocaleFeature>(null);
        var path = http.Request.Path.HasValue ? http.Request.Path.Value! : "/";
        var first = FirstSegment(path);
        if (IsReserved(first))
        {
            return next(http);
        }

        var locale = Locale(first);
        return options.PrefixDefaultLocale
            ? PrefixedAsync(http, next, path, locale)
            : UnprefixedAsync(http, next, path, first, locale);
    }

    private async Task PrefixedAsync(HttpContext http, RequestDelegate next, string path, string? locale)
    {
        if (!marker.Redirects || locale is not null || !IsRead(http) || IsRunAgain(http) || HasExtension(path) || !IsLeftOver(http.GetEndpoint()))
        {
            await next(http);
            return;
        }

        var culture = LocaleNegotiation.Negotiate(http, options);
        if (!IsLocalizedPage((await RouteAsync(http, WithLocale(culture, path))).Endpoint)
            || LocationWithLocale(http, culture, path) is not { } location)
        {
            await next(http);
            return;
        }

        LocaleNegotiation.Vary(http, options);
        await Renderer(http).RedirectToAsync(http, location, permanent: false);
    }

    private async Task UnprefixedAsync(HttpContext http, RequestDelegate next, string path, string first, string? locale)
    {
        if (locale is not null)
        {
            if (string.Equals(locale, _default, StringComparison.Ordinal) && IsRead(http) && !IsRunAgain(http)
                && http.GetEndpoint() is { } page && IsLocalizedPage(page)
                && await WithoutTheDefaultLocaleAsync(http, page, path[(1 + first.Length)..]) is { } location)
            {
                // The default culture's prefix, as the visitor typed it: one URL per page, so a permanent redirect.
                await Renderer(http).RedirectToAsync(http, location, permanent: true);
                return;
            }

            await next(http);
            return;
        }

        var routed = WithLocale(_default, path);
        if (!IsLeftOver(http.GetEndpoint()) || await RouteAsync(http, routed) is not { Endpoint: { } endpoint } target || !IsLocalized(endpoint))
        {
            await next(http);
            return;
        }

        // The endpoint of the page's own URL answers, with its route values; the request keeps the visitor's path.
        http.Features.Set(new UnprefixedLocaleFeature(http.Request.Path, new PathString(routed)));
        http.SetEndpoint(endpoint);
        http.Request.RouteValues = target.Values;
        if (marker.Redirects && IsRead(http) && !IsRunAgain(http) && IsLocalizedPage(endpoint))
        {
            // Rendered or redirected, the answer depends on the visitor's locale.
            LocaleNegotiation.Vary(http, options);
            var culture = LocaleNegotiation.Negotiate(http, options);
            // Only to the same page in that locale, never to another page or an endpoint of the app's that has that URL.
            if (!string.Equals(culture, _default, StringComparison.Ordinal) && LocationWithLocale(http, culture, path) is { } location
                && (await RouteAsync(http, WithLocale(culture, path))).Endpoint is { } alternate && IsLocalizedPage(alternate)
                && IsSamePage(alternate, endpoint.Metadata.GetMetadata<PageEndpointMetadata>()!.Pattern!))
            {
                await Renderer(http).RedirectToAsync(http, location, permanent: false);
                return;
            }
        }

        await next(http);
    }

    /// <summary>
    /// The location without the default culture's prefix, or null where that URL would not be routed back to
    /// <paramref name="page"/>: it starts with another locale (<c>/en/nl</c>, the page for the slug <c>nl</c>, is not
    /// <c>/nl</c>, the Dutch home) or with <c>_netjes</c>, or routing gives it to an endpoint of the app's own, or the
    /// path with the default locale in front, as Netjes routes the URL without it, to another page or endpoint than the
    /// one the visitor's spelling reached, or the location could lead off the site.
    /// </summary>
    private async Task<string?> WithoutTheDefaultLocaleAsync(HttpContext http, Endpoint page, string rest)
    {
        rest = rest.Length == 0 ? "/" : rest;
        var location = SafeLocation.Escape(http.Request.PathBase.Value + rest) + http.Request.QueryString.Value;
        var first = FirstSegment(rest);
        // And the URL without the prefix is routed back here: routing gives it to no endpoint of the app's own, and the
        // path with the prefix, asked as that request would ask it, to this page.
        return SafeLocation.StaysOnTheSite(location) && !IsLocale(first) && !IsReserved(first)
            && await ResolvesWithoutLocaleAsync(http, rest, page.Metadata.GetMetadata<PageEndpointMetadata>()!.Pattern!, allowRootRedirect: false)
            ? location
            : null;
    }

    /// <summary>Whether a not-found redirect would send this unprefixed page to the default locale and straight back.</summary>
    public async Task<bool> RedirectsBackToUnprefixedPathAsync(HttpContext http, Uri source, string target)
    {
        if (http.Features.Get<UnprefixedLocaleFeature>() is null)
        {
            return false;
        }

        PathString path;
        try
        {
            path = PathString.FromUriComponent(target);
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        var pathBase = http.Request.PathBase;
        if ((pathBase.HasValue && !path.StartsWithSegments(pathBase, out path)) || !path.HasValue)
        {
            return false;
        }

        var first = FirstSegment(path.Value!);
        var rest = path.Value![(1 + first.Length)..];
        var unprefixed = rest.Length == 0 ? "/" : rest;
        return string.Equals(Locale(first), _default, StringComparison.Ordinal)
            && (string.Equals(unprefixed, http.Request.Path.Value, StringComparison.Ordinal)
                || OtherSpellings.RedirectsBack(http, source, SafeLocation.Escape(pathBase.Value + unprefixed)))
            && await RouteAsync(http, path.Value!) is { Failed: false, Endpoint: { } page }
            && IsLocalizedPage(page)
            && await WithoutTheDefaultLocaleAsync(http, page, rest) is not null;
    }

    /// <summary>Whether a query-free GET reaches this page, including locale routing for a bare path.</summary>
    public async Task<bool> CanUsePagePathAsync(HttpContext http, string path, string pattern, bool bare = false)
    {
        if (!SafeLocation.StaysOnTheSite(path))
        {
            return false;
        }

        var (method, query) = (http.Request.Method, http.Request.QueryString);
        http.Request.Method = HttpMethods.Get;
        http.Request.QueryString = QueryString.Empty;
        try
        {
            var decoded = PathString.FromUriComponent(path).Value!;
            return bare
                ? await ResolvesWithoutLocaleAsync(http, decoded, pattern, allowRootRedirect: options.PrefixDefaultLocale)
                : await RouteAsync(http, decoded) is { Failed: false } target && IsSamePage(target.Endpoint, pattern);
        }
        finally
        {
            http.Request.Method = method;
            http.Request.QueryString = query;
        }
    }

    private async Task<bool> ResolvesWithoutLocaleAsync(HttpContext http, string path, string pattern, bool allowRootRedirect) =>
        await RouteAsync(http, path) is { Failed: false } target
        && (IsLeftOver(target.Endpoint) || (allowRootRedirect && target.Endpoint?.Metadata.GetMetadata<LocaleRedirectMetadata>() is not null))
        && await RouteAsync(http, WithLocale(_default, path)) is { Failed: false, Endpoint: { } endpoint }
        && IsLocalizedPage(endpoint)
        && IsSamePage(endpoint, pattern);

    /// <summary>What routing chose for a path, with the request's method, host and headers.</summary>
    private sealed record Routed(Endpoint? Endpoint, RouteValueDictionary Values, bool Failed);

    /// <summary>
    /// Runs routing for another path inside the request, from the position it has in the pipeline, and puts the request
    /// back as it was. A short-circuit endpoint (<c>.ShortCircuit()</c>) runs inside routing itself, so a path one may
    /// answer is not asked about: it counts as failed, as does a route routing cannot choose between.
    /// </summary>
    private async Task<Routed> RouteAsync(HttpContext http, string path)
    {
        // As the server read it: a path is decoded once, so the text goes in as it is (%41 stays %41, not A), for the
        // short-circuit check and routing alike.
        var asked = new PathString(path);
        if (shortCircuits.MayAnswer(asked, http.Request))
        {
            return new Routed(null, [], Failed: true);
        }

        var (savedPath, savedEndpoint, savedValues) = (http.Request.Path, http.GetEndpoint(), new RouteValueDictionary(http.Request.RouteValues));
        var probe = new Probe();
        http.Features.Set(probe);
        http.Request.Path = asked;
        http.SetEndpoint(null);
        http.Request.RouteValues = [];
        try
        {
            await reExecute.Next(http);
            return new Routed(probe.Endpoint, probe.Values, Failed: !probe.Done);
        }
        catch (Exception ex) when (IsRoutingsTie(ex))
        {
            // Two endpoints tie for the path, which the request for it would answer with 500.
            return new Routed(null, [], Failed: true);
        }
        finally
        {
            http.Features.Set<Probe>(null);
            http.Request.Path = savedPath;
            http.SetEndpoint(savedEndpoint);
            http.Request.RouteValues = savedValues;
        }
    }

    /// <summary>
    /// Whether routing gave the path to none of the app's own endpoints: to nothing, the not-found fallback (of the app
    /// or of a mount), a rejection such as a 405 (which is no route endpoint), or a localized page, whose locale value
    /// the caller has found to be no supported culture.
    /// </summary>
    private bool IsLeftOver(Endpoint? endpoint) => endpoint switch
    {
        null => true,
        RouteEndpoint route => route.Metadata.GetMetadata<PageEndpointMetadata>() switch
        {
            { Pattern: null } => route.Metadata.GetMetadata<ServerActionMetadata>() is null,
            { } => StartsWithLocale(route.RoutePattern, options.RouteParameter),
            null => false,
        },
        _ => true,
    };

    /// <summary>
    /// Routing's own error for two endpoints that tie (internal to ASP.NET Core), told by its full name and assembly, so
    /// an app's exception of the same name is not taken for it.
    /// </summary>
    private static bool IsRoutingsTie(Exception ex) =>
        ex.GetType() is { FullName: "Microsoft.AspNetCore.Routing.Matching.AmbiguousMatchException" } type
        && type.Assembly == typeof(MatcherPolicy).Assembly;

    /// <summary>Whether routing chose the page with this pattern, through its file, loader or action endpoint.</summary>
    private static bool IsSamePage(Endpoint? endpoint, string pattern) =>
        string.Equals(endpoint?.Metadata.GetMetadata<PageEndpointMetadata>()?.Pattern, pattern, StringComparison.Ordinal);

    /// <summary>A localized page's endpoint: a page file's, a loader's or a page action's whose route starts with the locale.</summary>
    private bool IsLocalizedPage(Endpoint? endpoint) =>
        endpoint is RouteEndpoint route && route.Metadata.GetMetadata<PageEndpointMetadata>() is { Pattern: not null }
        && StartsWithLocale(route.RoutePattern, options.RouteParameter);

    /// <summary>
    /// An endpoint a URL without the default locale may reach: a localized page's, or one mapped through a page package's
    /// mount below the locale, which the package's pages call at the mount's URL without it.
    /// </summary>
    private bool IsLocalized(Endpoint? endpoint) =>
        IsLocalizedPage(endpoint)
        || (endpoint is RouteEndpoint route && route.Metadata.GetMetadata<PagePackageEndpointMetadata>() is not null
            && route.Metadata.GetMetadata<PageEndpointMetadata>() is not { Pattern: null }
            && StartsWithLocale(route.RoutePattern, options.RouteParameter));

    private static bool IsReserved(string segment) => string.Equals(segment, "_netjes", StringComparison.OrdinalIgnoreCase);

    /// <summary>The supported culture a segment names, in any case, as configured.</summary>
    private string? Locale(string segment) =>
        options.SupportedCultures.FirstOrDefault(c => string.Equals(c, segment, StringComparison.OrdinalIgnoreCase));

    private bool IsLocale(string segment) => Locale(segment) is not null;

    private static string WithLocale(string culture, string path) => path == "/" ? "/" + culture : "/" + culture + path;

    private static string? LocationWithLocale(HttpContext http, string culture, string path)
    {
        var location = SafeLocation.Escape(http.Request.PathBase.Value + WithLocale(culture, path)) + http.Request.QueryString.Value;
        return SafeLocation.StaysOnTheSite(location) ? location : null;
    }

    private static string FirstSegment(string path)
    {
        var end = path.IndexOf('/', 1);
        return end < 0 ? path[1..] : path[1..end];
    }

    private static bool HasExtension(string path) => Path.HasExtension(path[(path.LastIndexOf('/') + 1)..]);

    private static bool IsRead(HttpContext http) => HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method);

    /// <summary>A page run again for another URL (a failed form post, a status code page, an exception handler) answers the request that was sent.</summary>
    private static bool IsRunAgain(HttpContext http) =>
        ReExecute.IsReExecution(http)
        || http.Features.Get<IStatusCodeReExecuteFeature>() is not null
        || http.Features.Get<IExceptionHandlerFeature>() is not null;

    private static PageRenderer Renderer(HttpContext http) => http.RequestServices.GetRequiredService<PageRenderer>();
}

/// <summary>
/// Without the default locale's prefix, a localized page answers its URL without the locale too, unless a page outside
/// the locale parameter has that URL: routing gives it to that page. Startup refuses such a pair, once every page is
/// mapped, a page package's mounted ones included (<c>MapPagePackage</c> runs after <c>UseNetjes</c>).
/// </summary>
internal sealed class UnprefixedLocaleCheck(IRouteTableProvider routes, IOptions<NetjesLocalizationOptions> options) : IHostedLifecycleService
{
    public Task StartingAsync(CancellationToken cancellationToken)
    {
        if (options.Value is not { PrefixDefaultLocale: false } localization)
        {
            return Task.CompletedTask;
        }

        var collisions = RouteDiagnostics.UnprefixedCollisions(routes.Current, localization.RouteParameter)
            .Select(c => $"{c.Page.File} answers {c.Page.Pattern}, where {c.Localized.File} renders the default locale")
            .ToList();
        if (collisions.Count > 0)
        {
            throw new RouteConflictException(
                "With NetjesLocalizationOptions.PrefixDefaultLocale = false, a localized page answers its URL without the locale, " +
                $"and a page outside the locale folder takes it: {string.Join("; ", collisions)}. " +
                "Move or rename one of each pair, or keep the default locale's prefix (PrefixDefaultLocale = true).");
        }

        return Task.CompletedTask;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

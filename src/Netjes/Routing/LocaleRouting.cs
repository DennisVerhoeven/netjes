using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Netjes.Rendering;

namespace Netjes.Routing;

/// <summary>
/// On a request whose path routing saw with the default locale in front (<see cref="NetjesLocalizationOptions.PrefixDefaultLocale"/>
/// false): the path the visitor sent, which everything after routing sees as the request's path, and the one routing
/// matched, which Netjes's own pattern matching after routing reads (<see cref="LocaleRouting.RoutedPath"/>).
/// </summary>
internal sealed class UnprefixedLocaleFeature(PathString visitorPath, PathString routedPath)
{
    public PathString VisitorPath { get; } = visitorPath;

    public PathString RoutedPath { get; } = routedPath;

    /// <summary>Routing has run for <see cref="RoutedPath"/>, and the request's path is the visitor's again.</summary>
    public bool Restored { get; set; }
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
/// fallback, a 405, or a localized page whose locale value is no supported culture (<c>/about</c> on
/// <c>app/[lang]/page.tsx</c>); and only when a localized page answers the path with a locale in front
/// (<see cref="LocalizedPageMatcher"/>). Paths below <c>/_netjes/</c> are left alone.
/// <list type="bullet">
/// <item>Prefix mode, with <c>MapLocaleRedirect</c>: a <c>GET</c> or <c>HEAD</c> without a file extension gets a 307 to
/// the visitor's locale in front of it.</item>
/// <item>Unprefixed mode: routing runs again for the path with the default locale in front, so the page's own
/// endpoints answer it (its loader, its actions, their authorization and conventions); the request's path is the
/// visitor's again before anything after routing runs. With <c>MapLocaleRedirect</c>, a visitor whose locale is another
/// culture gets a 307 there instead. A <c>GET</c> or <c>HEAD</c> for a localized page with the default culture in the
/// URL, as sent, gets a permanent redirect to the URL without it.</item>
/// </list>
/// Every location is built from the path the server read, escaped to read the same again, and checked to stay on the
/// site (<see cref="SafeLocation"/>).
/// </summary>
internal sealed class LocaleRouting(NetjesLocalizationOptions options, LocalizationMarker marker, LocalizedPageMatcher matcher, ReExecute reExecute)
{
    private readonly string _default = options.SupportedCultures[0];

    /// <summary>The path routing matched: the one with the default locale in front for an unprefixed URL, else the request's.</summary>
    public static PathString RoutedPath(HttpContext http) =>
        http.Features.Get<UnprefixedLocaleFeature>() is { } rewritten ? rewritten.RoutedPath : http.Request.Path;

    public Task InvokeAsync(HttpContext http, RequestDelegate next)
    {
        if (http.Features.Get<UnprefixedLocaleFeature>() is { } rewritten)
        {
            if (!rewritten.Restored)
            {
                return RestoreAsync(http, rewritten, next);
            }

            // Routing ran again after the request went on: something ran the pipeline again for another path (a status
            // code page, an exception handler). That path is decided anew.
            http.Features.Set<UnprefixedLocaleFeature>(null);
        }

        var path = http.Request.Path.HasValue ? http.Request.Path.Value! : "/";
        var first = FirstSegment(path);
        if (string.Equals(first, "_netjes", StringComparison.OrdinalIgnoreCase))
        {
            return next(http);
        }

        var locale = Locale(first);
        return options.PrefixDefaultLocale
            ? PrefixedAsync(http, next, path, locale)
            : UnprefixedAsync(http, next, path, first, locale);
    }

    private Task PrefixedAsync(HttpContext http, RequestDelegate next, string path, string? locale)
    {
        if (!marker.Redirects || locale is not null || !IsRead(http) || IsRunAgain(http) || HasExtension(path) || !IsLeftOver(http))
        {
            return next(http);
        }

        var culture = LocaleNegotiation.Negotiate(http, options);
        if (!matcher.Matches(WithLocale(culture, path)) || LocationWithLocale(http, culture, path) is not { } location)
        {
            return next(http);
        }

        LocaleNegotiation.Vary(http, options);
        return Renderer(http).RedirectToAsync(http, location, permanent: false);
    }

    private Task UnprefixedAsync(HttpContext http, RequestDelegate next, string path, string first, string? locale)
    {
        if (locale is not null)
        {
            // The default culture's prefix, as the visitor typed it: one URL per page, so a permanent redirect.
            if (string.Equals(locale, _default, StringComparison.Ordinal) && IsRead(http) && !IsRunAgain(http)
                && http.GetEndpoint() is RouteEndpoint endpoint
                && endpoint.Metadata.GetMetadata<PageEndpointMetadata>() is { Pattern: not null }
                && LocalizedPageMatcher.StartsWithLocale(endpoint.RoutePattern, options.RouteParameter))
            {
                var rest = path[(1 + first.Length)..];
                rest = rest.Length == 0 ? "/" : rest;
                var location = SafeLocation.Escape(http.Request.PathBase.Value + rest) + http.Request.QueryString.Value;
                // Only where the URL without the prefix leads back to this page: not when it starts with a locale
                // (/en/nl, the page for the slug "nl", is not /nl, the Dutch home), nor when another endpoint takes it.
                if (SafeLocation.StaysOnTheSite(location) && !IsLocale(FirstSegment(rest)) && !matcher.IsTakenByAnother(rest))
                {
                    return Renderer(http).RedirectToAsync(http, location, permanent: true);
                }
            }

            return next(http);
        }

        var routed = WithLocale(_default, path);
        if (!IsLeftOver(http) || !matcher.Matches(routed))
        {
            return next(http);
        }

        // Routing runs again for the page's own URL, and the request goes on from there (RestoreAsync).
        http.Features.Set(new UnprefixedLocaleFeature(http.Request.Path, routed));
        http.Request.Path = routed;
        http.Request.RouteValues.Clear();
        http.SetEndpoint(null);
        return reExecute.Next(http);
    }

    private Task RestoreAsync(HttpContext http, UnprefixedLocaleFeature rewritten, RequestDelegate next)
    {
        rewritten.Restored = true;
        http.Request.Path = rewritten.VisitorPath;
        if (marker.Redirects && IsRead(http) && !IsRunAgain(http))
        {
            // Rendered or redirected, the answer depends on the visitor's locale.
            LocaleNegotiation.Vary(http, options);
            var culture = LocaleNegotiation.Negotiate(http, options);
            var path = rewritten.VisitorPath.HasValue ? rewritten.VisitorPath.Value! : "/";
            if (!string.Equals(culture, _default, StringComparison.Ordinal) && LocationWithLocale(http, culture, path) is { } location)
            {
                return Renderer(http).RedirectToAsync(http, location, permanent: false);
            }
        }

        return next(http);
    }

    /// <summary>
    /// Whether routing gave the path to none of the app's own endpoints: to nothing, the not-found fallback (of the app
    /// or of a mount), a rejection such as a 405 (which is no route endpoint), or a localized page, whose locale value
    /// the caller has found to be no supported culture.
    /// </summary>
    private bool IsLeftOver(HttpContext http) => http.GetEndpoint() switch
    {
        null => true,
        RouteEndpoint endpoint => endpoint.Metadata.GetMetadata<PageEndpointMetadata>() switch
        {
            { Pattern: null } => endpoint.Metadata.GetMetadata<ServerActionMetadata>() is null,
            { } => LocalizedPageMatcher.StartsWithLocale(endpoint.RoutePattern, options.RouteParameter),
            null => false,
        },
        _ => true,
    };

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

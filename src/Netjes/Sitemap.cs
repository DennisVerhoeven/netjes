using System.Text;
using System.Xml;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Netjes.Export;
using Netjes.Routing;

namespace Netjes;

internal sealed class ExcludeFromSitemapMetadata;

/// <summary>On <c>MapSitemap</c> and <c>MapRobotsTxt</c>: the site URL their links start with, which the export checks.</summary>
internal sealed record SiteUrlMetadata(Uri SiteUrl);

internal sealed record SitemapEntry(string Path, IReadOnlyDictionary<string, string>? Group = null);

/// <summary>
/// What <c>MapSitemap</c> keeps between requests: the page paths (so <c>StaticParams</c> runs once per lifetime) and the
/// XML built from them for a few base paths. A client can choose the base path through <c>X-Forwarded-Prefix</c>, so
/// the XML is stored for at most <see cref="MaxBasePaths"/> of them; any other base path gets its XML built from the
/// stored paths on each request. A base path longer than <see cref="MaxBasePathLength"/> gets none.
/// </summary>
internal sealed class SitemapCache(string root, TimeSpan lifetime)
{
    internal const int MaxBasePaths = 8;

    /// <summary>
    /// The longest base path, as the XML carries it (<see cref="LengthInXml"/>), that a sitemap is built for. The XML
    /// repeats it in every URL, so a client that chose a longer one would get, for one small request, a large answer
    /// built anew each time.
    /// </summary>
    internal const int MaxBasePathLength = 256;

    /// <summary>
    /// The length of a percent-encoded base path in the XML: a URL path may hold <c>&amp;</c> as it is, and the XML
    /// writes each one as <c>&amp;amp;</c>. Percent-encoding leaves no other character the XML escapes.
    /// </summary>
    internal static int LengthInXml(string basePath) => basePath.Length + 4 * basePath.Count(c => c == '&');

    private sealed record Snapshot(List<SitemapEntry> Entries, DateTimeOffset At)
    {
        public Dictionary<string, byte[]> Xml { get; } = new(StringComparer.Ordinal);
    }

    private readonly object gate = new();
    private Snapshot? current;

    /// <summary>How many base paths have their XML stored.</summary>
    internal int Count
    {
        get
        {
            lock (gate)
            {
                return current?.Xml.Count ?? 0;
            }
        }
    }

    /// <summary>The XML for <paramref name="basePath"/>, or null, without building anything, for one too long.</summary>
    public async Task<byte[]?> GetAsync(string basePath, DateTimeOffset now, Func<Task<List<SitemapEntry>>> buildEntries)
    {
        if (LengthInXml(basePath) > MaxBasePathLength)
        {
            return null;
        }

        Snapshot? snapshot;
        lock (gate)
        {
            snapshot = current is { } s && now - s.At < lifetime ? s : null;
        }

        if (snapshot is null)
        {
            var fresh = new Snapshot(await buildEntries(), now);
            lock (gate)
            {
                snapshot = current is { } s && now - s.At < lifetime ? s : current = fresh;
            }
        }

        lock (gate)
        {
            if (snapshot.Xml.TryGetValue(basePath, out var xml))
            {
                return xml;
            }
        }

        var built = SitemapEndpointRouteBuilderExtensions.Xml(root + basePath, snapshot.Entries);
        lock (gate)
        {
            if (snapshot.Xml.Count < MaxBasePaths)
            {
                snapshot.Xml.TryAdd(basePath, built);
            }
        }

        return built;
    }
}

/// <summary>
/// <c>sitemap.xml</c> and <c>robots.txt</c> from the route table, like Next.js's <c>app/sitemap.ts</c> and
/// <c>app/robots.ts</c>: every public page, with supported locales and other route values from <c>.StaticParams(...)</c>.
/// </summary>
public static class SitemapEndpointRouteBuilderExtensions
{
    /// <summary>Leaves the page out of <c>MapSitemap</c>'s sitemap.xml.</summary>
    public static TBuilder ExcludeFromSitemap<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder
    {
        builder.Add(endpoint => endpoint.Metadata.Add(new ExcludeFromSitemapMetadata()));
        return builder;
    }

    /// <summary>
    /// Answers GET and HEAD for <c>/sitemap.xml</c> with absolute page URLs under <paramref name="siteUrl"/> (and
    /// <c>UsePathBase</c>'s base path). Locale parameters expand over the supported cultures, with alternate-language
    /// links; other parameters need <c>.StaticParams(...)</c>.
    /// Pages that require authorization (their own, or the fallback policy's unless they are <c>.AllowAnonymous()</c>) or
    /// call <c>.ExcludeFromSitemap()</c> are left out. The result is kept for <paramref name="cacheFor"/> (default an
    /// hour), so <c>StaticParams</c> does not run on every request, and browsers and CDNs may keep it as long. Under a
    /// base path longer than 256 characters as the XML writes it (percent-encoded, with <c>&amp;</c> as
    /// <c>&amp;amp;</c>), it is not found: each URL repeats the base path, which a client can choose through an
    /// <c>X-Forwarded-Prefix</c> the app accepts. Another case of the path, or a trailing slash under
    /// <see cref="TrailingSlash.Never"/>, answers 308 to <c>/sitemap.xml</c>
    /// (<see cref="NetjesOptions.RedirectLiteralCase"/>). <c>netjes export</c> writes it as <c>sitemap.xml</c>
    /// (<c>.IncludeInExport()</c>), listing the pages it writes, unless the call is <c>.ExcludeFromExport()</c>.
    /// </summary>
    public static IEndpointConventionBuilder MapSitemap(this IEndpointRouteBuilder endpoints, Uri siteUrl, TimeSpan? cacheFor = null)
    {
        var root = siteUrl.GetLeftPart(UriPartial.Path).TrimEnd('/');
        var lifetime = cacheFor ?? TimeSpan.FromHours(1);
        var cache = new SitemapCache(root, lifetime);
        var logger = endpoints.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Netjes.Sitemap");
        // HEAD too, which crawlers and link checkers send: with GET alone, a HEAD would go to whatever else matches the
        // URL, such as a [lang] page. The handler runs as for a GET, and the server sends no body.
        return endpoints.MapMethods("/sitemap.xml", [HttpMethods.Get, HttpMethods.Head], async (HttpContext http, IRouteTableProvider routes, EndpointDataSource all, TimeProvider time) =>
            {
                var basePath = http.Request.PathBase.ToUriComponent();
                var xml = await cache.GetAsync(basePath, time.GetUtcNow(), () => PublicEntriesAsync(http.RequestServices, routes, all, siteUrl));
                if (xml is null)
                {
                    logger.LogDebug(
                        "Not serving sitemap.xml under a base path of {Length} characters, over the {Limit} its URLs may carry",
                        SitemapCache.LengthInXml(basePath), SitemapCache.MaxBasePathLength);
                    // A CDN in front does not key its cache by the forwarded prefix: it must not keep this for everyone.
                    http.Response.Headers.CacheControl = "no-store";
                    return Results.NotFound();
                }

                http.Response.Headers.CacheControl = $"public, max-age={(long)lifetime.TotalSeconds}";
                return Results.Bytes(xml, "application/xml; charset=utf-8");
            })
            .AllowAnonymous()
            // Another case of it, or a trailing slash under TrailingSlash.Never, is redirected here, as for a page.
            .WithMetadata(new OneSpellingMetadata(), new SiteUrlMetadata(siteUrl))
            .IncludeInExport()
            .WithDisplayName("Netjes sitemap.xml")
            .ExcludeFromDescription();
    }

    /// <summary>
    /// <see cref="MapSitemap(IEndpointRouteBuilder, Uri, TimeSpan?)"/> under <see cref="NetjesOptions.SiteUrl"/>
    /// (<c>Netjes:SiteUrl</c>). Throws as the app starts when no site URL is set: Netjes never takes it from the request.
    /// </summary>
    public static IEndpointConventionBuilder MapSitemap(this IEndpointRouteBuilder endpoints, TimeSpan? cacheFor = null) =>
        endpoints.MapSitemap(SiteUrlOf(endpoints, nameof(MapSitemap)), cacheFor);

    /// <summary>
    /// <see cref="MapRobotsTxt(IEndpointRouteBuilder, Uri, IReadOnlyList{string}?)"/> under
    /// <see cref="NetjesOptions.SiteUrl"/> (<c>Netjes:SiteUrl</c>). Throws as the app starts when no site URL is set.
    /// </summary>
    public static IEndpointConventionBuilder MapRobotsTxt(this IEndpointRouteBuilder endpoints, IReadOnlyList<string>? disallow = null) =>
        endpoints.MapRobotsTxt(SiteUrlOf(endpoints, nameof(MapRobotsTxt)), disallow);

    private static Uri SiteUrlOf(IEndpointRouteBuilder endpoints, string method) =>
        endpoints.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<NetjesOptions>>().Value.SiteUrl
        ?? throw new InvalidOperationException(
            $"{method}() without a URL uses NetjesOptions.SiteUrl, and none is set. Set Netjes:SiteUrl in configuration to the site's public URL, " +
            $"such as https://example.com, or pass the URL to {method}.");

    private static async Task<List<SitemapEntry>> PublicEntriesAsync(
        IServiceProvider services, IRouteTableProvider routes, EndpointDataSource all, Uri siteUrl)
    {
        var pages = all.Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<PageEndpointMetadata>()?.Pattern is not null)
            .Where(e => e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains(HttpMethods.Get) ?? true)
            .GroupBy(e => e.Metadata.GetMetadata<PageEndpointMetadata>()!.Pattern!)
            .ToDictionary(g => g.Key, g => g.First());
        // In netjes export, the pages it writes: a static host has no file for a page it leaves out, and it fails on a
        // page that requires authorization.
        var localization = LocaleRouteValues.Options(services);
        if (services.GetService<ExportPlan>()?.Pages is { } exported)
        {
            return SitemapEntries(exported
                .Where(page => !pages.TryGetValue(page.Pattern, out var endpoint) || endpoint.Metadata.GetMetadata<ExcludeFromSitemapMetadata>() is null),
                localization, export: true);
        }

        // A fallback policy protects every endpoint without authorization metadata of its own.
        var fallback = services.GetService<IAuthorizationPolicyProvider>() is { } policies
            ? await policies.GetFallbackPolicyAsync()
            : null;
        var entries = new List<LocaleRouteEntry>();
        foreach (var page in routes.Current.Pages)
        {
            if (!pages.TryGetValue(page.Pattern, out var endpoint)
                || endpoint.Metadata.GetMetadata<ExcludeFromSitemapMetadata>() is not null
                || (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null
                    && (ConventionAuthorization.AsksForAuthorization(endpoint.Metadata) || fallback is not null)))
            {
                continue;
            }

            var localeValues = new LocaleRouteValues(page, localization);
            if (page.Parameters.Count == 0)
            {
                entries.Add(new LocaleRouteEntry(page.Pattern, page.Pattern));
            }
            else if (endpoint.Metadata.GetMetadata<StaticParamsMetadata>() is { } staticParams)
            {
                foreach (var values in staticParams.Parameters(services))
                {
                    entries.AddRange(localeValues.Expand(new RouteValueDictionary(values), row => LocaleRouteValues.PathFor(page, row, localeValues.HasLocale)));
                }
            }
            else if (!localeValues.NeedsStaticParams)
            {
                entries.AddRange(localeValues.Expand([], row => LocaleRouteValues.PathFor(page, row, localeValues.HasLocale)));
            }
        }

        if (localization is not null)
        {
            // The snapshot is shared by every request and lists URLs on siteUrl.
            var probe = new DefaultHttpContext
            {
                RequestServices = services,
                Request = { Scheme = siteUrl.Scheme, Host = new HostString(siteUrl.Authority) },
            };
            entries = await LocaleRouteValues.SelectPathsAsync(entries, probe, localization, export: false);
        }

        return SitemapEntries(entries, localization, export: false);
    }

    private static List<SitemapEntry> SitemapEntries(
        IEnumerable<LocaleRouteEntry> entries, NetjesLocalizationOptions? localization, bool export)
    {
        var distinct = entries.DistinctBy(entry => entry.Path, StringComparer.Ordinal).ToList();
        if (localization is not { Alternates: true })
        {
            return [.. distinct.Select(entry => new SitemapEntry(entry.Path))];
        }

        var groups = distinct.Where(entry => entry.Group.HasValue)
            .GroupBy(entry => entry.Group!.Value)
            .ToDictionary(group => group.Key, group => LocaleRouteValues.Alternates(group, localization, export));
        return [.. distinct.Select(entry => new SitemapEntry(entry.Path, entry.Group is { } group ? groups[group] : null))];
    }

    /// <summary>
    /// Answers GET and HEAD for <c>/robots.txt</c>: allow everything except <paramref name="disallow"/>, and point at the
    /// sitemap, under <paramref name="siteUrl"/> and <c>UsePathBase</c>'s base path like <see cref="MapSitemap(IEndpointRouteBuilder, Uri, TimeSpan?)"/>. Another
    /// case of the path, or a trailing slash under <see cref="TrailingSlash.Never"/>, answers 308 to <c>/robots.txt</c>
    /// (<see cref="NetjesOptions.RedirectLiteralCase"/>). <c>netjes export</c> writes it as <c>robots.txt</c>
    /// (<c>.IncludeInExport()</c>), unless the call is <c>.ExcludeFromExport()</c>.
    /// </summary>
    public static IEndpointConventionBuilder MapRobotsTxt(this IEndpointRouteBuilder endpoints, Uri siteUrl, IReadOnlyList<string>? disallow = null)
    {
        var text = new StringBuilder("User-agent: *\n");
        foreach (var path in disallow ?? [])
        {
            text.Append("Disallow: ").Append(path).Append('\n');
        }

        if (disallow is not { Count: > 0 })
        {
            text.Append("Allow: /\n");
        }

        var head = text.ToString();
        var root = siteUrl.GetLeftPart(UriPartial.Path).TrimEnd('/');
        // The sitemap's URL is built per request from the base path, as MapSitemap does for its pages. ToUriComponent keeps
        // a base path from a forwarded header from adding lines to this line-based file. HEAD too, as for the sitemap.
        return endpoints.MapMethods("/robots.txt", [HttpMethods.Get, HttpMethods.Head], (HttpContext http) =>
                Results.Text($"{head}\nSitemap: {root}{http.Request.PathBase.ToUriComponent()}/sitemap.xml\n", "text/plain", Encoding.UTF8))
            .AllowAnonymous()
            .WithMetadata(new OneSpellingMetadata(), new SiteUrlMetadata(siteUrl))
            .IncludeInExport()
            .WithDisplayName("Netjes robots.txt")
            .ExcludeFromDescription();
    }

    internal static byte[] Xml(string root, IReadOnlyList<SitemapEntry> entries)
    {
        // Through a UTF-8 stream, so the declaration says utf-8 (a StringBuilder would make it utf-16).
        using var output = new MemoryStream();
        using (var writer = XmlWriter.Create(output, new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false) }))
        {
            writer.WriteStartElement("urlset", "http://www.sitemaps.org/schemas/sitemap/0.9");
            const string xhtml = "http://www.w3.org/1999/xhtml";
            if (entries.Any(entry => entry.Group is { Count: > 0 }))
            {
                writer.WriteAttributeString("xmlns", "xhtml", null, xhtml);
            }

            foreach (var entry in entries)
            {
                writer.WriteStartElement("url");
                writer.WriteElementString("loc", root + entry.Path);
                if (entry.Group is { } group)
                {
                    foreach (var (locale, path) in group)
                    {
                        writer.WriteStartElement("xhtml", "link", xhtml);
                        writer.WriteAttributeString("rel", "alternate");
                        writer.WriteAttributeString("hreflang", locale);
                        writer.WriteAttributeString("href", root + path);
                        writer.WriteEndElement();
                    }
                }

                writer.WriteEndElement();
            }

            writer.WriteEndElement();
        }

        return output.ToArray();
    }
}

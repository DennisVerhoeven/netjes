using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using Netjes.Routing;
using Netjes.Sidecar;

namespace Netjes.Rendering;

internal sealed class GeneratedSocialImages(
    NetjesContext context, IRouteTableProvider routes, ISsrRenderer ssr, LayoutLoaderRegistry layouts,
    IOptions<JsonOptions> json, IHostEnvironment environment, ILogger<GeneratedSocialImages> logger) : IDisposable
{
    private readonly ConditionalWeakTable<RouteTable, Generator[]> _perTable = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<MetadataImageInfo?>>> _info = new(StringComparer.Ordinal);
    private readonly HashSet<string> _mapped = new(StringComparer.Ordinal);
    private readonly Lazy<Inventory?> _inventory = new(() => ReadInventory(context));
    private readonly ConcurrencyLimiter _slots = new(new ConcurrencyLimiterOptions
    {
        PermitLimit = context.Mode == NetjesMode.Development ? 1 : Math.Max(1, context.Options.SidecarProcesses),
        QueueLimit = 8,
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
    });

    internal string? BuildVersion => context.ScansPageFiles ? null : _inventory.Value?.Version;
    internal IReadOnlyList<Generator> Current => _perTable.GetValue(routes.Current, Discover);

    internal IEnumerable<ImageRoute> RoutesFor(Generator image) =>
        routes.Current.Pages.Where(page => page.IsFromTheApp && image.AppliesTo(page)).Select(image.At)
            .DistinctBy(route => route.Template, StringComparer.Ordinal);

    internal Generator Require(string pattern)
    {
        var matches = Current.Where(image => image.Pattern == pattern).ToArray();
        return matches switch
        {
            [var image] => image,
            [] => throw new InvalidOperationException($"No generated social image matches '{pattern}'. Add an opengraph-image.tsx or twitter-image.tsx in an app route folder."),
            _ => throw new InvalidOperationException($"More than one generated social image matches '{pattern}'. Use its folder path, including any route group."),
        };
    }

    internal bool IsMapped(Generator image) => _mapped.Contains(image.File);

    internal void Register(Generator image)
    {
        if (!_mapped.Add(image.File))
        {
            throw new InvalidOperationException($"A metadata image loader for '{image.File}' is already mapped.");
        }
    }

    private Generator[] Discover(RouteTable table)
    {
        var buildFiles = context.ScansPageFiles ? null : _inventory.Value?.Files.ToHashSet(StringComparer.Ordinal);
        if (!context.ScansPageFiles && buildFiles is null or { Count: 0 })
        {
            return [];
        }

        var ownerByFolder = table.Pages.Where(r => r.IsFromTheApp)
            .SelectMany(page => SocialImageFiles.FoldersFor(page).Select(folder => (folder, page)))
            .GroupBy(pair => pair.folder, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(pair => pair.page).ToArray(), StringComparer.Ordinal);

        var generated = new List<Generator>();
        foreach (var (folder, pages) in ownerByFolder)
        {
            if (folder.Split('/').Any(part => part.StartsWith("[...", StringComparison.Ordinal) || part.StartsWith("[[...", StringComparison.Ordinal)))
            {
                continue;
            }

            foreach (var kind in new[] { "opengraph-image", "twitter-image" })
            {
                var prefix = folder.Length == 0 ? kind : $"{folder}/{kind}";
                var sources = new[] { prefix + ".tsx", prefix + ".jsx" }.Where(relative =>
                    context.ScansPageFiles
                        ? File.Exists(Path.Combine(MetadataFiles.AppRoot(context), relative))
                        : buildFiles?.Contains(relative) == true).ToArray();
                if (sources is [])
                {
                    continue;
                }

                if (sources.Length > 1)
                {
                    throw new NetjesStartupException($"Keep only one generator for {context.AppDirectory}/{prefix}: both .tsx and .jsx exist.");
                }

                var parts = prefix.Split('/');
                var route = parts[..^1].Where(part => !(part.Length > 2 && part.StartsWith('(') && part.EndsWith(')'))).ToArray();
                var parameters = route.Where(p => p.StartsWith('[')).Select(p => p[1..^1]).ToArray();
                var suffix = "-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(folder)))[..12];
                generated.Add(new($"{context.AppDirectory}/{sources[0]}", "/" + prefix, kind, folder, suffix,
                    route.Length != parts.Length - 1 || parameters.Length > 0, parameters,
                    pages[0].Segments.Where(s => AtOrAbove(s.Id, folder)).Select(s => s.Id).ToArray()));
            }
        }

        return [.. generated];

        bool AtOrAbove(string segment, string folder) =>
            segment == context.AppDirectory || segment.StartsWith(context.AppDirectory + "/", StringComparison.Ordinal)
            && (segment[(context.AppDirectory.Length + 1)..] == folder || folder.StartsWith(segment[(context.AppDirectory.Length + 1)..] + "/", StringComparison.Ordinal));
    }

    private static Inventory? ReadInventory(NetjesContext context)
    {
        var file = Path.Combine(context.ServerDist, "metadata-images.json");
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<Inventory>(File.ReadAllText(file), MetadataImageProtocol.Json)
                is { Version.Length: > 0, Files: not null } inventory
                ? inventory
                : throw new JsonException("Missing image inventory.");
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            throw new NetjesStartupException("Could not read the generated social image inventory. Rebuild the app's SSR assets.", ex);
        }
    }

    internal void AddConventions(ImageRoute route, EndpointBuilder builder, IEnumerable<Action<EndpointBuilder>> pageConventions)
    {
        var firstInherited = builder.Metadata.Count;
        foreach (var loader in route.Image.Segments.Select(layouts.Find).OfType<LayoutLoader>())
        {
            loader.Conventions.ForEach(convention => convention(builder));
            loader.FinallyConventions.ForEach(convention => convention(builder));
        }

        foreach (var convention in pageConventions)
        {
            convention(builder);
        }

        // The page's real endpoint supplies inherited authorization in its own routing context.
        for (var i = builder.Metadata.Count - 1; i >= firstInherited; i--)
        {
            if (builder.Metadata[i] is IAuthorizeData or AuthorizationPolicy or IAuthorizationRequirementData or IAllowAnonymous)
            {
                builder.Metadata.RemoveAt(i);
            }
        }

        builder.Metadata.Add(route);
        builder.Metadata.Add(route.Image);
        builder.Metadata.Add(NetjesEndpointMetadata.Instance);
    }

    // The fallback authorization policy is evaluated on the page, not again on the image URL. A policy explicitly
    // added to the image's own loader is still enforced by the app's authorization middleware.
    internal static void UsePageFallbackPolicy(EndpointBuilder builder)
    {
        builder.Metadata.Remove(PageFallbackChecked.Instance);
        if (!ConventionAuthorization.AsksForAuthorization(builder.Metadata))
        {
            builder.Metadata.Add(PageFallbackChecked.Instance);
        }
    }

    private sealed class PageFallbackChecked : IAllowAnonymous
    {
        public static readonly PageFallbackChecked Instance = new();
    }

    internal async ValueTask<(IReadOnlyList<FileMetadataPayload>? Files, bool Complete)> ForPageAsync(PageRoute page, HttpContext http,
        IReadOnlyDictionary<string, object?> values, IReadOnlyList<FileMetadataPayload>? files, bool cachedOnly)
    {
        if (Current.Count == 0 || !page.IsFromTheApp || ssr is not IMetadataImageRenderer renderer)
        {
            return (files, true);
        }

        var complete = true;

        var bySegment = (files ?? []).ToDictionary(entry => entry.Segment, StringComparer.Ordinal);
        foreach (var image in Current)
        {
            if (!image.AppliesTo(page) || image.At(page).Url(values) is not { } address)
            {
                continue;
            }

            var segment = image.Folder.Length == 0 ? context.AppDirectory : $"{context.AppDirectory}/{image.Folder}";
            var existing = bySegment.GetValueOrDefault(segment) ?? new FileMetadataPayload(segment, null, null);
            var openGraph = image.Kind == "opengraph-image";
            if ((openGraph ? existing.OpenGraph : existing.Twitter) is not null)
            {
                continue;
            }

            if (await LinkAsync(renderer, image, http, address, cachedOnly) is { } link)
            {
                bySegment[segment] = openGraph ? existing with { OpenGraph = link } : existing with { Twitter = link };
            }
            else
            {
                complete = false;
            }
        }

        return (bySegment.Count == 0 ? null : [.. bySegment.Values.OrderBy(entry => entry.Segment.Count(c => c == '/'))], complete);
    }

    private async ValueTask<FileMetadataImage?> LinkAsync(IMetadataImageRenderer renderer, Generator image, HttpContext http,
        string address, bool cachedOnly)
    {
        try
        {
            var info = cachedOnly
                ? CachedInfo(image.File)
                : context.ScansPageFiles
                    ? await renderer.ImageInfoAsync(image.File, http.RequestAborted)
                    : await BuildInfoAsync(renderer, image.File, http.RequestAborted);
            if (!ValidInfo(info))
            {
                return null;
            }

            return new(http.Request.PathBase.ToUriComponent() + address, info!.ContentType, info.Width, info.Height, info.Alt);
        }
        catch (Exception ex) when (IsRenderFailure(ex, http))
        {
            logger.LogWarning(ex, "Could not read metadata for {Image}", image.File);
            return null;
        }

    }

    private static bool ValidInfo(MetadataImageInfo? info) =>
        info is { Width: > 0 and <= 4096, Height: > 0 and <= 4096, ContentType: MetadataImageProtocol.Png }
        && (long)info.Width * info.Height <= 4_194_304;

    private MetadataImageInfo? CachedInfo(string file) =>
        _info.TryGetValue(file, out var lazy) && lazy.IsValueCreated && lazy.Value is { IsCompletedSuccessfully: true } ready
            ? ready.GetAwaiter().GetResult()
            : null;

    private async Task<MetadataImageInfo?> BuildInfoAsync(IMetadataImageRenderer renderer, string file, CancellationToken cancellationToken)
    {
        var loading = _info.GetOrAdd(file, key => new Lazy<Task<MetadataImageInfo?>>(
            () => renderer.ImageInfoAsync(key, CancellationToken.None)));
        try
        {
            var result = await loading.Value.WaitAsync(cancellationToken);
            if (!ValidInfo(result))
            {
                _info.TryRemove(new(file, loading));
            }

            return result;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            _info.TryRemove(new(file, loading));
            throw;
        }
    }

    internal IEnumerable<(string Url, string Type)> ForExport(PageRoute page, LocaleRouteEntry entry)
    {
        if (!page.IsFromTheApp)
        {
            yield break;
        }

        var path = PathString.FromUriComponent(entry.Path).Value!.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (entry.Locale is { } locale && entry.Group?.UnprefixedPath == entry.Path)
        {
            path = [locale, .. path];
        }

        if (SlotPattern.ParamsFor(page.Pattern.Split('/', StringSplitOptions.RemoveEmptyEntries), path) is not { } values)
        {
            yield break;
        }

        foreach (var image in Current)
        {
            if (image.AppliesTo(page) && image.At(page).Url(values) is { } url)
            {
                yield return (url, MetadataImageProtocol.Png);
            }
        }
    }

    internal bool IsServedAt(string url) => Current.SelectMany(RoutesFor).Any(route =>
        route.PagePathFor(PathString.FromUriComponent(url)) is not null);

    // Before output caching, so neither an alternative spelling nor a request that failed authorization can get a hit.
    internal static async Task PrepareAsync(HttpContext http, RequestDelegate next, RouteProbe routing)
    {
        if (http.GetEndpoint() is not { } endpoint || endpoint.Metadata.GetMetadata<ImageRoute>() is not { } image)
        {
            await next(http);
            return;
        }

        if (http.Request.QueryString.HasValue || image.PagePathBelowImage(http.Request.Path) is not { } pagePath
            || !MetadataFiles.IsPlainRequest(http, pagePath.TrimEnd('/') + "/" + image.Name))
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            NoStore.Force(http, "private, no-store");
            return;
        }

        var (status, privatePage) = await CheckPageAsync(http, routing, pagePath, image);
        if (status != StatusCodes.Status200OK)
        {
            http.Response.StatusCode = status;
            NoStore.Force(http, "private, no-store");
            return;
        }

        if (privatePage || ConventionAuthorization.AsksForAuthorization(endpoint.Metadata))
        {
            http.Items[PrivateImage] = true;
        }

        if (IsPrivate(http))
        {
            NoStore.Force(http, "private, no-store");
        }

        http.Response.OnStarting(() =>
        {
            if (IsPrivate(http) || http.Response.Headers.ContainsKey(HeaderNames.SetCookie))
            {
                NoStore.Force(http, "private, no-store");
            }

            return Task.CompletedTask;
        });
        await next(http);
    }

    // Use real routing (including app endpoints, host and constraints) and real loader binding and filters. Keep
    // the same request scope for authentication and scoped services, but discard the probe's response and items.
    private static async Task<(int Status, bool Private)> CheckPageAsync(
        HttpContext http, RouteProbe routing, string pagePath, ImageRoute image)
    {
        var features = http.Features;
        var request = features.GetRequiredFeature<IHttpRequestFeature>();
        var (method, path, rawTarget, headers, endpoint, values, items, user) =
            (request.Method, request.Path, request.RawTarget, request.Headers, http.GetEndpoint(), http.Request.RouteValues, http.Items, http.User);
        var response = features.Get<IHttpResponseFeature>();
        var body = features.Get<IHttpResponseBodyFeature>();
        var outputCache = features.Get<IOutputCacheFeature>();
        var pass = features.Get<NotFoundHandlers.Pass>();
        var locale = features.Get<UnprefixedLocaleFeature>();
        var culture = features.Get<IRequestCultureFeature>();
        var probeResponse = new HttpResponseFeature();
        request.Method = HttpMethods.Get;
        request.Path = PathString.FromUriComponent(pagePath).Value!;
        request.RawTarget = http.Request.PathBase.ToUriComponent() + pagePath;
        request.Headers = new HeaderDictionary(new Dictionary<string, StringValues>(headers, StringComparer.OrdinalIgnoreCase));
        request.Headers.Remove(NetjesHeaders.Data);
        request.Headers.Remove(NetjesHeaders.Segments);
        // ASP.NET Core's items dictionary returns null for a missing key, unlike Dictionary's indexer.
        http.Items = new ItemsFeature().Items;
        foreach (var (key, value) in items)
        {
            http.Items[key] = value;
        }
        features.Set<IHttpResponseFeature>(probeResponse);
        features.Set<IHttpResponseBodyFeature>(new StreamResponseBodyFeature(Stream.Null));
        features.Set<IOutputCacheFeature>(null);
        features.Set<NotFoundHandlers.Pass>(null);
        features.Set<UnprefixedLocaleFeature>(null);
        try
        {
            if (await routing.MatchAsync(http, request.Path, matchShortCircuits: true) is not { Endpoint: { } page } match
                || page.Metadata.GetMetadata<PageRouteMetadata>()?.Pattern is not { } pattern || page.RequestDelegate is null
                || http.RequestServices.GetRequiredService<IRouteTableProvider>().Current.Find(pattern) is not { IsFromTheApp: true } owner
                || !image.Image.AppliesTo(owner)
                || image.Image.At(owner).PagePathFor(new PathString(path)) != pagePath)
            {
                return (StatusCodes.Status404NotFound, true);
            }

            http.SetEndpoint(page);
            http.Request.RouteValues = match.Values;
            if (http.RequestServices.GetService<LocalizationMarker>()?.Routing is { } localization)
            {
                if (!await UsePageLocaleAsync(http, routing, localization, page))
                {
                    return (StatusCodes.Status404NotFound, true);
                }

                var services = http.RequestServices;
                (int Status, bool Private) result = (StatusCodes.Status404NotFound, true);
                await new RequestLocalizationMiddleware(
                    async context => result = await AuthorizeAndLoadPageAsync(context, page, pattern),
                    services.GetRequiredService<IOptions<RequestLocalizationOptions>>(),
                    services.GetRequiredService<ILoggerFactory>()).Invoke(http);
                return result;
            }

            return await AuthorizeAndLoadPageAsync(http, page, pattern);
        }
        finally
        {
            (request.Method, request.Path, request.RawTarget, request.Headers) = (method, path, rawTarget, headers);
            http.SetEndpoint(endpoint);
            http.Request.RouteValues = values;
            http.Items = items;
            http.User = user;
            features.Set(response);
            features.Set(body);
            features.Set(outputCache);
            features.Set(pass);
            features.Set(locale);
            features.Set(culture);
            features.Set<PageCheck>(null);
        }
    }

    private static async Task<bool> UsePageLocaleAsync(HttpContext http, RouteProbe routing, LocaleRouting localization, Endpoint page)
    {
        // Images retain their locale segment, but the default locale's page may actually answer the unprefixed URL.
        if (await localization.RedirectForAsync(http) is { } redirect)
        {
            if (!redirect.Permanent)
            {
                return false;
            }

            var canonical = PathString.FromUriComponent(redirect.Location);
            if (http.Request.PathBase.HasValue && !canonical.StartsWithSegments(http.Request.PathBase, out canonical))
            {
                return false;
            }

            http.Request.Path = canonical;
            http.Features.GetRequiredFeature<IHttpRequestFeature>().RawTarget = redirect.Location;
            if (await routing.MatchAsync(http, canonical.Value!, matchShortCircuits: true) is not { } match)
            {
                return false;
            }

            http.SetEndpoint(match.Endpoint);
            http.Request.RouteValues = match.Values;
            if (await localization.RedirectForAsync(http) is not null)
            {
                return false;
            }
        }

        if (http.GetEndpoint() != page)
        {
            return false;
        }

        var options = http.RequestServices.GetRequiredService<IOptions<NetjesLocalizationOptions>>().Value;
        if (http.Request.RouteValues.TryGetValue(options.RouteParameter, out var value) && value is string locale)
        {
            var configured = options.SupportedCultures.FirstOrDefault(c => string.Equals(c, locale, StringComparison.OrdinalIgnoreCase));
            if (configured is null)
            {
                return false;
            }

            http.Request.RouteValues[options.RouteParameter] = configured;
        }

        return true;
    }

    private static async Task<(int Status, bool Private)> AuthorizeAndLoadPageAsync(HttpContext http, Endpoint page, string pattern)
    {
        if (http.RequestServices.GetService<IAuthenticationSchemeProvider>() is { } schemes
            && await schemes.GetDefaultAuthenticateSchemeAsync() is { } scheme
            && await http.AuthenticateAsync(scheme.Name) is { Succeeded: true, Principal: ClaimsPrincipal principal })
        {
            http.User = principal;
        }

        var fallback = http.RequestServices.GetService<IAuthorizationPolicyProvider>() is { } provider
            && await provider.GetFallbackPolicyAsync() is not null;
        var protectedPage = page.Metadata.GetMetadata<IAllowAnonymous>() is null
            && (fallback || ConventionAuthorization.AsksForAuthorization(page.Metadata));
        if (protectedPage && !await ConventionAuthorization.AuthorizesAsync(http, page.Metadata, restoreUser: false))
        {
            return (http.User.Identities.Any(identity => identity.IsAuthenticated)
                ? StatusCodes.Status403Forbidden : StatusCodes.Status401Unauthorized, true);
        }

        var probe = new PageCheck(pattern);
        http.Features.Set(probe);
        await page.RequestDelegate!(http);
        http.RequestAborted.ThrowIfCancellationRequested();
        return (probe.Exists && http.Response.StatusCode == StatusCodes.Status200OK
                ? StatusCodes.Status200OK : StatusCodes.Status404NotFound,
            protectedPage || IsPrivate(http) || http.Response.Headers.ContainsKey(HeaderNames.SetCookie));
    }

    internal sealed class PageCheck(string pattern)
    {
        public bool Exists { get; private set; }

        public async Task RecordAsync(HttpContext http, PageResult result, string? renderedPattern)
        {
            if ((renderedPattern is null || renderedPattern == pattern) && result.ResultKind == PageResult.Kind.Props
                && result.StatusCode is null or StatusCodes.Status200OK)
            {
                Exists = await http.RequestServices.GetRequiredService<PageRenderer>().ImagePageExistsAsync(http, pattern);
            }
        }
    }

    private static readonly object PrivateImage = new();

    internal static bool IsPrivate(HttpContext http) => http.Items.ContainsKey(PrivateImage)
        || http.Request.Headers.ContainsKey(HeaderNames.Cookie) || http.Request.Headers.ContainsKey(HeaderNames.Authorization)
        || http.User.Identities.Any(identity => identity.IsAuthenticated);

    internal async Task ExecuteAsync(HttpContext http, Generator image, PageResult result)
    {
        NoStore.Force(http, "private, no-store");
        if (result.ResultKind != PageResult.Kind.Props || result.StatusCode is { } status && status != StatusCodes.Status200OK)
        {
            http.Response.StatusCode = result.ResultKind switch
            {
                PageResult.Kind.NotFound => StatusCodes.Status404NotFound,
                PageResult.Kind.Status or PageResult.Kind.Props => result.StatusCode ?? StatusCodes.Status404NotFound,
                _ => StatusCodes.Status404NotFound,
            };
            return;
        }

        if (ssr is not IMetadataImageRenderer renderer)
        {
            http.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        MetadataImageResponse rendered;
        try
        {
            using var slot = await _slots.AcquireAsync(1, http.RequestAborted);
            rendered = slot.IsAcquired
                ? await renderer.RenderImageAsync(new(image.File, Values(http, image), result.ResultProps ?? new { }),
                    image.Kind == "twitter-image" ? 5 * 1024 * 1024 : 8 * 1024 * 1024, json.Value.SerializerOptions, http.RequestAborted)
                : new(StatusCodes.Status503ServiceUnavailable, null);
        }
        catch (Exception ex) when (IsRenderFailure(ex, http))
        {
            logger.LogWarning(ex, "Could not render {Image}", image.File);
            http.Response.StatusCode = StatusCodes.Status502BadGateway;
            return;
        }

        if (rendered.Bytes is not { } bytes)
        {
            http.Response.StatusCode = rendered.Status;
            if (rendered.Status == StatusCodes.Status503ServiceUnavailable)
            {
                http.Response.Headers.RetryAfter = "1";
            }

            return;
        }

        result.AddCacheTags(http);
        var duration = http.GetEndpoint()?.Metadata.GetMetadata<CachedPageMetadata>()?.Duration;
        var publicImage = !IsPrivate(http) && !environment.IsDevelopment()
            && http.RequestServices.GetService<IDraftMode>()?.IsEnabled != true
            && PageCachePolicy.Applied(http) && !http.Response.Headers.ContainsKey(HeaderNames.SetCookie)
            && http.Features.Get<IOutputCacheFeature>() is { Context.AllowCacheStorage: true }
            && duration is { TotalSeconds: >= 1 };
        if (publicImage)
        {
            NoStore.Force(http, FormattableString.Invariant($"public, max-age={(long)duration!.Value.TotalSeconds}"));
            http.Response.Headers.Append(HeaderNames.Vary, "Cookie, Authorization");
        }

        http.Response.Headers.XContentTypeOptions = "nosniff";
        var tag = IsPrivate(http) ? null : new EntityTagHeaderValue($"\"{Convert.ToHexStringLower(SHA256.HashData(bytes))}\"");
        await Results.File(bytes, MetadataImageProtocol.Png, entityTag: tag).ExecuteAsync(http);
    }

    private static bool IsRenderFailure(Exception ex, HttpContext http) =>
        !http.RequestAborted.IsCancellationRequested && ex is SsrRenderException or HttpRequestException or IOException or JsonException or OperationCanceledException;

    private static Dictionary<string, object?> Values(HttpContext http, Generator image) =>
        image.Parameters.ToDictionary(key => key, key => http.Request.RouteValues[key], StringComparer.Ordinal);

    public void Dispose() => _slots.Dispose();

    internal sealed record Inventory(string Version, string[] Files);

    internal sealed record Generator(string File, string Pattern, string Kind, string Folder, string Suffix,
        bool NeedsSuffix, string[] Parameters, string[] Segments)
    {
        internal bool AppliesTo(PageRoute page) => Folder.Length == 0
            || page.Folder == Folder || page.Folder.StartsWith(Folder + "/", StringComparison.Ordinal);

        internal ImageRoute At(PageRoute page) => new(this, page,
            Kind + (NeedsSuffix || Folder != page.Folder ? Suffix : "") + ".png");
    }

    internal sealed record ImageRoute(Generator Image, PageRoute Page, string Name)
    {
        private readonly string[] _parts = Page.Pattern.Split('/', StringSplitOptions.RemoveEmptyEntries);

        private bool HasCatchAll => Page.Parameters.Any(p => p.Kind != RouteParameterKind.Single);

        // A constrained image catch-all must rank above a page's own constrained catch-all. The URL is checked
        // against the page that wins routing after the image filename is removed, not against this endpoint's page.
        internal int Order => HasCatchAll ? -1 : 0;

        // A catch-all has to stay last in an ASP.NET Core template. A suffix constraint selects just its image;
        // the page is then matched again without that filename, including the catch-all's own constraints.
        internal string Template => HasCatchAll
            ? Page.Template[..Page.Template.LastIndexOf('/')] + "/{**netjes-image-path:regex((^|/)" + Regex.Escape(Name) + "$)}"
            : Page.Template.TrimEnd('/') + "/" + Name;

        internal string? PagePathFor(PathString path)
        {
            var parts = (path.Value ?? "").Split('/');
            if (PagePathBelowImage(path) is not { } page
                || SlotPattern.ParamsFor(_parts, parts[1..^1]) is not { } values
                || Url(values) is not { } url || PathString.FromUriComponent(url).Value != path.Value)
            {
                return null;
            }

            return page;
        }

        internal string? PagePathBelowImage(PathString path)
        {
            var parts = (path.Value ?? "").Split('/');
            if (parts.Length < 2 || parts[^1] != Name || !parts[1..^1].All(SafePart))
            {
                return null;
            }

            var page = "/" + string.Join('/', parts[1..^1].Select(Uri.EscapeDataString));
            return page;
        }

        internal string? Url(IReadOnlyDictionary<string, object?> values)
        {
            var parts = new List<string>();
            foreach (var part in _parts)
            {
                if (!part.StartsWith('[') || !part.EndsWith(']'))
                {
                    parts.Add(part);
                }
                else if (!values.TryGetValue(part.Trim('[', ']').TrimStart('.'), out var value))
                {
                    return null;
                }
                else if (value is string text)
                {
                    parts.Add(text);
                }
                else if (value is string[] rest)
                {
                    parts.AddRange(rest);
                }
                else
                {
                    return null;
                }
            }

            return parts.All(SafePart)
                ? "/" + string.Join('/', parts.Select(Uri.EscapeDataString).Append(Name))
                : null;
        }

        private static bool SafePart(string part) =>
            part.Length != 0 && part is not ("." or "..") && part.IndexOfAny(['/', '\\', '%', '\0']) < 0;
    }
}

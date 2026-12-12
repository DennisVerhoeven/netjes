using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Netjes.Routing;
using Netjes.Sidecar;

namespace Netjes.Rendering;

internal sealed class GeneratedSocialImages(
    NetjesContext context, IRouteTableProvider routes, ISsrRenderer ssr,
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

    internal RouteProbe? Routing { get; set; }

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

        var folders = table.Pages.Where(r => r.IsFromTheApp)
            .SelectMany(SocialImageFiles.FoldersFor)
            .Distinct(StringComparer.Ordinal);

        var generated = new List<Generator>();
        foreach (var folder in folders)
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
                    route.Length != parts.Length - 1 || parameters.Length > 0, parameters));
            }
        }

        return [.. generated];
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

    internal sealed record PreparedRequest(Endpoint Endpoint, PathString PathBase, PathString Path, bool Private)
    {
        internal bool Loaded { get; set; }
        internal PageResult? Result { get; set; }
    }

    // Check address spelling before the app's auth and cache middleware. Authorization itself is left to the app.
    internal async Task PrepareAsync(HttpContext http, RequestDelegate next)
    {
        if (http.GetEndpoint() is not { } endpoint || endpoint.Metadata.GetMetadata<ImageRoute>() is not { } image)
        {
            await next(http);
            return;
        }

        if (http.Request.QueryString.HasValue || image.PagePathFor(http.Request.Path, out var values) is not { } pagePath
            || !MetadataFiles.IsPlainRequest(http, pagePath.TrimEnd('/') + "/" + image.Name)
            || endpoint.Metadata.GetMetadata<GeneratedImageEndpoints.Owner>() is not { } owner
            || !ReferenceEquals(owner.Page, await FindPageOwnerAsync(http, pagePath)))
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            NoStore.Force(http, "private, no-store");
            return;
        }

        if (image.HasCatchAll)
        {
            var name = image.Page.Parameters[^1].Name;
            http.Request.RouteValues.Remove("netjes-image-path");
            if (values![name] is string[] { Length: > 0 } segments)
            {
                http.Request.RouteValues[name] = string.Join('/', segments);
            }
        }

        var hasPolicy = ConventionAuthorization.AsksForAuthorization(endpoint.Metadata)
            || endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null
            && http.RequestServices.GetService<IAuthorizationPolicyProvider>() is { } provider
            && await provider.GetFallbackPolicyAsync() is not null;
        http.Features.Set(new PreparedRequest(endpoint, http.Request.PathBase, http.Request.Path, hasPolicy || HasCredentials(http)));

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

    private static bool IsPrepared(HttpContext http) =>
        http.Features.Get<PreparedRequest>() is { } prepared && prepared.Endpoint == http.GetEndpoint()
        && string.Equals(prepared.PathBase.Value, http.Request.PathBase.Value, StringComparison.Ordinal)
        && string.Equals(prepared.Path.Value, http.Request.Path.Value, StringComparison.Ordinal)
        && !http.Request.QueryString.HasValue;

    internal static bool CanUseSharedCache(HttpContext http) => IsPrepared(http) && !IsPrivate(http);

    internal static bool RequirePreparedRequest(HttpContext http)
    {
        if (IsPrepared(http))
        {
            return true;
        }

        http.Response.StatusCode = StatusCodes.Status404NotFound;
        NoStore.Force(http, "private, no-store");
        return false;
    }

    private static bool IsPrivate(HttpContext http) => http.Features.Get<PreparedRequest>()?.Private == true || HasCredentials(http);

    private static bool HasCredentials(HttpContext http) =>
        http.Request.Headers.ContainsKey(HeaderNames.Cookie) || http.Request.Headers.ContainsKey(HeaderNames.Authorization)
        || http.User.Identities.Any(identity => identity.IsAuthenticated);

    internal static bool CanRender(PageResult? result) =>
        result is { ResultKind: PageResult.Kind.Props, StatusCode: null or StatusCodes.Status200OK };

    internal async Task ExecuteAsync(HttpContext http, Generator image, PageResult result)
    {
        NoStore.Force(http, "private, no-store");
        if (!CanRender(result))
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
        var publicImage = CanUseSharedCache(http) && !environment.IsDevelopment()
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

    internal async Task<PageRouteMetadata?> FindPageOwnerAsync(HttpContext http, string pagePath)
    {
        if (Routing is null)
        {
            return null;
        }

        var decoded = PathString.FromUriComponent(pagePath).Value!;
        var match = http.RequestServices.GetService<LocalizationMarker>()?.Routing is { } locales
            ? await locales.MatchPageAsync(http, decoded)
            : await Routing.MatchAsync(http, decoded, matchShortCircuits: true);
        return match?.Endpoint?.Metadata.GetMetadata<PageRouteMetadata>();
    }

    internal sealed record Generator(string File, string Pattern, string Kind, string Folder, string Suffix,
        bool NeedsSuffix, string[] Parameters)
    {
        internal bool AppliesTo(PageRoute page) => Folder.Length == 0
            || page.Folder == Folder || page.Folder.StartsWith(Folder + "/", StringComparison.Ordinal);

        internal ImageRoute At(PageRoute page) => new(this, page,
            Kind + (NeedsSuffix || Folder != page.Folder ? Suffix : "") + ".png");
    }

    internal sealed record ImageRoute(Generator Image, PageRoute Page, string Name)
    {
        private readonly string[] _parts = Page.Pattern.Split('/', StringSplitOptions.RemoveEmptyEntries);

        internal bool HasCatchAll => Page.Parameters.Any(p => p.Kind != RouteParameterKind.Single);

        // A catch-all has to stay last in an ASP.NET Core template. A suffix constraint selects just its image;
        // PagePathFor checks the concrete path without that filename before the endpoint can answer.
        internal string Template => HasCatchAll
            ? Page.Template[..Page.Template.LastIndexOf('/')] + "/{**netjes-image-path:regex((^|/)" + Regex.Escape(Name) + "$)}"
            : Page.Template.TrimEnd('/') + "/" + Name;

        internal string? PagePathFor(PathString path, out Dictionary<string, object?>? values)
        {
            values = null;
            var parts = (path.Value ?? "").Split('/');
            if (PagePathBelowImage(path) is not { } page
                || (values = SlotPattern.ParamsFor(_parts, parts[1..^1])) is null
                || Url(values) is not { } url || PathString.FromUriComponent(url).Value != path.Value)
            {
                return null;
            }

            return page;
        }

        private string? PagePathBelowImage(PathString path)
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

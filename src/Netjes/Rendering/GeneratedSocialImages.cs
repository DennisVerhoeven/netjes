using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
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

            var own = pages.FirstOrDefault(page => page.Folder == folder);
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
                var groupHash = route.Length != parts.Length - 1
                    ? "-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(folder)))[..12]
                    : "";
                var name = kind + groupHash + ".png";
                var template = "/" + string.Join('/', pages[0].Template.Split('/', StringSplitOptions.RemoveEmptyEntries)
                    .Take(route.Length).Append(name));
                generated.Add(new($"{context.AppDirectory}/{sources[0]}", "/" + prefix, kind, folder, route, name, template,
                    parameters, own?.Pattern, pages[0].Segments.Where(s => AtOrAbove(s.Id, folder)).Select(s => s.Id).ToArray()));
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

    internal void AddConventions(Generator image, EndpointBuilder builder, IEnumerable<Action<EndpointBuilder>> pageConventions)
    {
        foreach (var loader in image.Segments.Select(layouts.Find).OfType<LayoutLoader>())
        {
            loader.Conventions.ForEach(convention => convention(builder));
            loader.FinallyConventions.ForEach(convention => convention(builder));
        }

        foreach (var convention in pageConventions)
        {
            convention(builder);
        }

        builder.Metadata.Add(image);
        builder.Metadata.Add(NetjesEndpointMetadata.Instance);
    }

    internal async ValueTask<IReadOnlyList<FileMetadataPayload>?> ForPageAsync(PageRoute page, HttpContext http,
        IReadOnlyDictionary<string, object?> values, IReadOnlyList<FileMetadataPayload>? files)
    {
        if (Current.Count == 0)
        {
            return files;
        }

        var bySegment = (files ?? []).ToDictionary(entry => entry.Segment, StringComparer.Ordinal);
        foreach (var image in Current)
        {
            if (!image.AppliesTo(page))
            {
                continue;
            }

            var segment = image.Folder.Length == 0 ? context.AppDirectory : $"{context.AppDirectory}/{image.Folder}";
            var existing = bySegment.GetValueOrDefault(segment) ?? new FileMetadataPayload(segment, null, null);
            if (image.Kind == "opengraph-image" && existing.OpenGraph is null && await LinkAsync(image, http, values) is { } openGraph)
            {
                bySegment[segment] = existing with { OpenGraph = openGraph };
            }
            else if (image.Kind == "twitter-image" && existing.Twitter is null && await LinkAsync(image, http, values) is { } twitter)
            {
                bySegment[segment] = existing with { Twitter = twitter };
            }
        }

        return bySegment.Count == 0 ? null : [.. bySegment.Values.OrderBy(entry => entry.Segment.Count(c => c == '/'))];
    }

    private async ValueTask<FileMetadataImage?> LinkAsync(Generator image, HttpContext http, IReadOnlyDictionary<string, object?> values)
    {
        if (ssr is not IMetadataImageRenderer renderer || image.Url(values) is not { } address)
        {
            return null;
        }

        try
        {
            var info = context.ScansPageFiles
                ? await renderer.ImageInfoAsync(image.File, http.RequestAborted)
                : await BuildInfoAsync(renderer, image.File, http.RequestAborted);
            if (info is not { Width: > 0 and <= 4096, Height: > 0 and <= 4096, ContentType: MetadataImageProtocol.Png }
                || (long)info.Width * info.Height > 4_194_304)
            {
                return null;
            }

            return Link(info);
        }
        catch (Exception ex) when (IsRenderFailure(ex, http))
        {
            logger.LogWarning(ex, "Could not read metadata for {Image}", image.File);
            return null;
        }

        FileMetadataImage Link(MetadataImageInfo info) => new(
            http.Request.PathBase.ToUriComponent() + address, info.ContentType, info.Width, info.Height, info.Alt);
    }

    private async Task<MetadataImageInfo?> BuildInfoAsync(IMetadataImageRenderer renderer, string file, CancellationToken cancellationToken)
    {
        var loading = _info.GetOrAdd(file, key => new Lazy<Task<MetadataImageInfo?>>(
            () => renderer.ImageInfoAsync(key, CancellationToken.None)));
        try
        {
            var result = await loading.Value.WaitAsync(cancellationToken);
            if (result is null)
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
            if (image.AppliesTo(page) && image.Url(values) is { } url)
            {
                yield return (url, MetadataImageProtocol.Png);
            }
        }
    }

    internal bool IsServedAt(string url) => Current.Any(image =>
    {
        var path = PathString.FromUriComponent(url).Value!.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return path.Length > 0 && path[^1] == image.Name
            && SlotPattern.ParamsFor(image.Parts, path[..^1]) is { } values
            && image.Url(values) == url;
    });

    // Before output caching, so neither an alternative spelling nor a request that failed authorization can get a hit.
    internal static async Task PrepareAsync(HttpContext http, RequestDelegate next)
    {
        if (http.GetEndpoint() is not { } endpoint || endpoint.Metadata.GetMetadata<Generator>() is not { } image)
        {
            await next(http);
            return;
        }

        var values = Values(http, image);
        if (image.Url(values) is not { } path
            || !string.Equals(PathString.FromUriComponent(path).Value, http.Request.Path.Value, StringComparison.Ordinal)
            || !MetadataFiles.IsPlainRequest(http, path) || http.Request.QueryString.HasValue)
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            NoStore.Force(http, "private, no-store");
            return;
        }

        var fallback = http.RequestServices.GetService<IAuthorizationPolicyProvider>() is { } provider
            ? await provider.GetFallbackPolicyAsync()
            : null;

        // A page loader can have stricter conventions than MapPages(). Its own generator never bypasses them.
        if (image.Owner is { } owner)
        {
            var page = http.RequestServices.GetRequiredService<EndpointDataSource>().Endpoints.FirstOrDefault(candidate =>
                candidate.Metadata.GetMetadata<PageRouteMetadata>()?.Pattern == owner
                && candidate.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains(HttpMethods.Get) == true);
            if (page is not null && page.Metadata.GetMetadata<IAllowAnonymous>() is null
                && (fallback is not null || ConventionAuthorization.AsksForAuthorization(page.Metadata)))
            {
                http.Items[PrivateImage] = true;
                if (!await ConventionAuthorization.AuthorizesAsync(http, page.Metadata))
                {
                    http.Response.StatusCode = http.User.Identity?.IsAuthenticated == true
                        ? StatusCodes.Status403Forbidden : StatusCodes.Status401Unauthorized;
                    NoStore.Force(http, "private, no-store");
                    return;
                }
            }
        }

        if (ConventionAuthorization.AsksForAuthorization(endpoint.Metadata) || fallback is not null)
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

    internal sealed record Generator(string File, string Pattern, string Kind, string Folder, string[] Parts,
        string Name, string Template, string[] Parameters, string? Owner, string[] Segments)
    {
        internal bool AppliesTo(PageRoute page) => Folder.Length == 0
            || page.Folder == Folder || page.Folder.StartsWith(Folder + "/", StringComparison.Ordinal);

        internal string? Url(IReadOnlyDictionary<string, object?> values)
        {
            var parts = new List<string>();
            foreach (var part in Parts)
            {
                if (!part.StartsWith('[') || !part.EndsWith(']'))
                {
                    parts.Add(part);
                }
                else if (values.TryGetValue(part[1..^1], out var value) && value is string text
                    && text.Length != 0 && text is not ("." or "..") && text.IndexOfAny(['/', '\\', '%', '\0']) < 0)
                {
                    parts.Add(text);
                }
                else
                {
                    return null;
                }
            }

            return "/" + string.Join('/', parts.Select(Uri.EscapeDataString).Append(Name));
        }
    }
}

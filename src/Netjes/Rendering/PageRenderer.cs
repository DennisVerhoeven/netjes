using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using Netjes.Export;
using Netjes.Routing;
using Netjes.Sidecar;

namespace Netjes.Rendering;

/// <summary>
/// Answers a page request: a JSON payload for the client router (<see cref="NetjesHeaders.Data"/> requests),
/// or a server-rendered HTML document with the same payload embedded for hydration.
/// </summary>
internal sealed partial class PageRenderer(
    NetjesContext context,
    IRouteTableProvider routes,
    IAssetResolver assets,
    ISsrRenderer ssr,
    IOptions<JsonOptions> jsonOptions,
    TimeProvider time,
    LayoutLoaderRegistry layoutLoaders,
    IConfiguration configuration,
    RouteSources sources,
    OfflinePages offline,
    MetadataFiles metadataFiles,
    GeneratedSocialImages generatedImages,
    ILogger<PageRenderer> logger)
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _warnedNonceCaching = new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _warnedUnkeyedCaching = new(StringComparer.Ordinal);
    // The Content-Security-Policies documents went out under, by their text without nonces (CspChecks.WithoutNonces).
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _checkedPolicies = new(StringComparer.Ordinal);
    private int _checkedPolicyCount;
    // An app can write another policy for each request; the rest are not checked.
    private const int MaxCheckedPolicies = 100;

    private static readonly IReadOnlyDictionary<string, object?> NoParams = new Dictionary<string, object?>();
    private static readonly IReadOnlyDictionary<string, object?> NoProps = new Dictionary<string, object?>();

    private readonly Lazy<System.Text.RegularExpressions.Regex> crawlers = new(() => new System.Text.RegularExpressions.Regex(
        context.Options.CrawlerUserAgents,
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(50)));

    // Set while a layout loader runs: if it throws, the error boundary has to sit above that segment.
    private const string FailedSegmentKey = "Netjes.FailedSegment";
    // Layout loader results of this request, so a boundary rendered after a failure does not run them twice.
    private const string LoadedSegmentsKey = "Netjes.LoadedSegments";
    // Set when a 404 renders on a page package's mount: the boundaries rendered after it, for a loader on that chain
    // that fails or stops, stay on the chain.
    private const string MountChainKey = "Netjes.MountChain";

    public static bool IsDataRequest(HttpContext http) => http.Request.Headers.ContainsKey(NetjesHeaders.Data);

    public async Task RenderRouteAsync(
        HttpContext http, string pattern, object? props, int status, IReadOnlyList<PageQuery>? queries = null, PageMetadata? metadata = null)
    {
        var route = routes.Current.Find(pattern)
            ?? throw new InvalidOperationException(
                $"No page file matches '{pattern}'. Expected {ExpectedFiles(pattern)}.");
        var loaded = await LoadSegmentsAsync(http, route.Segments, route);
        if (loaded.Stop is { } stop)
        {
            await StopAsync(http, stop, loaded.StoppedAt);
            return;
        }

        await RenderAsync(http, route.Pattern, route.File, null, loaded.Segments, props, status, ParamsFor(http, route), queries, metadata);
    }

    private sealed record LoadedSegments(List<SegmentPayload> Segments, PageResult? Stop, int StoppedAt);

    /// <summary>
    /// Runs the layout loaders of <paramref name="segments"/>, outermost first, stopping at the first that does not
    /// return props. Segments the client already holds (their keys are in the segments header) are marked reused.
    /// </summary>
    private async Task<LoadedSegments> LoadSegmentsAsync(HttpContext http, IReadOnlyList<RouteSegment> segments, PageRoute? route = null, bool send = false)
    {
        var reusable = ReusableKeys(http);
        if (http.Items[LoadedSegmentsKey] is not Dictionary<string, PageResult> results)
        {
            http.Items[LoadedSegmentsKey] = results = new Dictionary<string, PageResult>(StringComparer.Ordinal);
        }

        var loaded = new List<SegmentPayload>(segments.Count);
        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            var payload = SegmentPayload.From(segment, route);
            if (segment.Layout is not null)
            {
                payload = payload with { Depth = DepthOf(http, segment) };
            }

            if (route is not null && segment.Slots.Count > 0)
            {
                payload = payload with { SlotParams = SlotParamsFor(http, segment, route) };
            }

            if (layoutLoaders.Find(segment) is { } loader)
            {
                var key = layoutLoaders.KeyFor(segment, http, assets.Version);
                if (reusable.Contains(key))
                {
                    payload = payload with { Key = key, Reused = true };
                    CachedSegments.Reused(http, segment.Id);
                }
                else
                {
                    if (!results.TryGetValue(segment.Id, out var result))
                    {
                        http.Items[FailedSegmentKey] = i;
                        http.RequestAborted.ThrowIfCancellationRequested();
                        result = await loader.InvokeAsync(http);
                        if (send && await RetryWholeAsync(http)) return new LoadedSegments(loaded, null, -1);
                        http.Items.Remove(FailedSegmentKey);
                        results[segment.Id] = result;
                    }

                    if (result.ResultKind != PageResult.Kind.Props)
                    {
                        return new LoadedSegments(loaded, result, i);
                    }

                    result.AddCacheTags(http);
                    // Of a layout loader's metadata only the lang is used: the head's tags are the page's.
                    payload = payload with { Props = result.ResultProps ?? NoProps, Key = key, Lang = result.ResultMetadata?.Lang };
                }
            }

            loaded.Add(payload);
            if (send && payload.Props != null && route != null) await SendLayoutAsync(http, route, loaded);
        }

        return new LoadedSegments(loaded, null, -1);
    }

    /// <summary>The queries the layout loaders of these (freshly loaded, not reused) segments seeded.</summary>
    private static IEnumerable<PageQuery> LayoutQueries(HttpContext http, IReadOnlyList<SegmentPayload> segments) =>
        http.Items[LoadedSegmentsKey] is Dictionary<string, PageResult> results
            ? segments
                .Where(s => !s.Reused && s.Props is not null)
                .SelectMany(s => results.TryGetValue(s.Id, out var result) ? result.ResultQueries : [])
            : [];

    /// <summary>
    /// The client sends one 22-character key per layout segment of its current page; a header longer than about 85 of
    /// them is not from the client, and is not read.
    /// </summary>
    internal const int MaxSegmentsHeaderLength = 2048;

    internal static HashSet<string> ReusableKeys(HttpContext http)
    {
        // Only client navigations reuse segments; documents, form posts and refreshes load everything. So does a page a
        // service worker may store: its payload has to work after any page, not only after one that holds those segments.
        if (!IsDataRequest(http) || !(HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method))
            || OfflinePages.IsOptedIn(http))
        {
            return [];
        }

        var header = http.Request.Headers[NetjesHeaders.Segments];
        if (header.Sum(v => v?.Length ?? 0) > MaxSegmentsHeaderLength)
        {
            return [];
        }

        return [.. header.SelectMany(v => (v ?? "").Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))];
    }

    /// <summary>A layout loader at <paramref name="index"/> did not return props: render what it asked for above it.</summary>
    private Task StopAsync(HttpContext http, PageResult stop, int index) => stop.ResultKind switch
    {
        PageResult.Kind.NotFound => RenderBoundaryAsync(http, Boundary.NotFound, StatusCodes.Status404NotFound, null, index),
        PageResult.Kind.Status when stop.StatusCode is { } status => status switch
        {
            StatusCodes.Status403Forbidden => RenderBoundaryAsync(http, Boundary.Forbidden, status, ErrorPropsFor(status, null), index),
            StatusCodes.Status401Unauthorized => RenderBoundaryAsync(http, Boundary.Unauthorized, status, ErrorPropsFor(status, null), index),
            _ => RenderBoundaryAsync(http, Boundary.Error, status, ErrorPropsFor(status, null), index),
        },
        _ => stop.ExecuteAsync(http),
    };

    /// <summary>The nearest not-found boundary of the request's page, else the root one, else the built-in page.</summary>
    public async Task RenderNotFoundAsync(HttpContext http) =>
        await RenderBoundaryAsync(http, Boundary.NotFound, StatusCodes.Status404NotFound, props: null, await RefusedSegmentAsync(http));

    public async Task RenderErrorAsync(HttpContext http, Exception exception)
    {
        var status = exception is BadHttpRequestException bad ? bad.StatusCode : StatusCodes.Status500InternalServerError;
        await RenderBoundaryAsync(http, Boundary.Error, status, ErrorPropsFor(status, exception), await RefusedSegmentAsync(http));
    }

    /// <summary>
    /// Where a boundary on the request's page stops when the page's endpoint refuses the visitor, though nothing turned
    /// them away for it: the status or the exception came before the authorization middleware ran (a middleware ahead of
    /// it, a body over the size limit), or in place of its answer (a refusal an app answers with an empty 404). As for a
    /// refused visitor (<see cref="FirstDeniedSegmentAsync"/>), the first segment they may not see, and the boundary renders
    /// inside the layouts above it. Null when the endpoint lets them in, as the middleware would, and on an endpoint that
    /// serves no page, whose chain <see cref="RenderBoundaryAsync"/> authorizes itself.
    /// </summary>
    private async Task<int?> RefusedSegmentAsync(HttpContext http) =>
        RouteOf(http) is { } route && http.GetEndpoint() is { } endpoint && !await ConventionAuthorization.AuthorizesAsync(http, endpoint.Metadata)
            ? await FirstDeniedSegmentAsync(http, route.Segments)
            : null;

    /// <summary>
    /// Renders the page for a status some other component set without writing a body, or a loader asked for:
    /// the nearest not-found, forbidden or unauthorized boundary, or the error page.
    /// </summary>
    /// <param name="denied">
    /// The status came from authorization (an empty 401/403). The first section whose layout loader's authorization
    /// this user fails, or that holds a page package's files whose mount's conventions the user fails, is where the page
    /// stops: its loader never runs, and its own boundary (or the nearest above it) renders inside the layouts above the
    /// section.
    /// </param>
    public async Task RenderStatusAsync(HttpContext http, int status, bool denied = false)
    {
        var limit = denied ? await FirstDeniedSegmentAsync(http, RouteOf(http)?.Segments ?? []) : await RefusedSegmentAsync(http);
        var boundary = status switch
        {
            StatusCodes.Status404NotFound => Boundary.NotFound,
            StatusCodes.Status403Forbidden => Boundary.Forbidden,
            StatusCodes.Status401Unauthorized => Boundary.Unauthorized,
            _ => Boundary.Error,
        };
        var props = boundary == Boundary.NotFound ? null : ErrorPropsFor(status, null);
        await RenderBoundaryAsync(http, boundary, status, props, limit, includeLimit: denied && limit is not null);
    }

    /// <summary>
    /// The index of the first of <paramref name="segments"/> whose layout loader this user may not see, or that holds a
    /// file of a page package whose mount's conventions the user fails; null when none. A layout loader is judged as the
    /// authorization middleware judges the pages in its folder, on everything they carry at once: the conventions of the
    /// layout loaders down to it and those of the mount whose files the folder holds (a layout loader mapped through a
    /// mount carries only its own, and its props would otherwise reach a visitor the mount refuses), which every page
    /// there carries; and for a file page, <c>MapPages()</c>'s too, else the fallback policy. The visitor must pass both:
    /// a page with a loader carries none of <c>MapPages()</c>'s, so their <c>AllowAnonymous()</c> opens no page of that
    /// kind. So a loader runs here only for a visitor the pages below it let in, whichever endpoint's boundary this is:
    /// the not-found fallback, which carries none of them, another endpoint that serves no page, or a page whose own
    /// authorization refused the visitor or has not run.
    /// </summary>
    private async Task<int?> FirstDeniedSegmentAsync(HttpContext http, IReadOnlyList<RouteSegment> segments) =>
        (await JudgeSegmentsAsync(http, segments)).Denied;

    /// <summary>
    /// <see cref="FirstDeniedSegmentAsync"/> for the chain of an endpoint that serves no page (the not-found fallback, a
    /// server action, a minimal API) or a mount's chain, whose loaders no page endpoint has run for. Then, as the
    /// authorization middleware does for a page, it puts on the request the user that the policies of what the visitor
    /// passed authenticate, merged as there: the conventions of the layout loaders down to the first segment refused and of
    /// the mounts whose files those segments hold, and <c>MapPages()</c>'s once a layout loader was judged with them. So
    /// those loaders run, and the page renders, for the user a page there would have: a back office's own scheme signs its
    /// staff in for a package mounted inside its section as on its own pages. Where none of those policies names a scheme,
    /// the request's user stays.
    /// </summary>
    private async Task<int?> AuthorizeChainAsync(HttpContext http, IReadOnlyList<RouteSegment> segments)
    {
        var (denied, passed) = await JudgeSegmentsAsync(http, segments);
        if (passed.Count > 0)
        {
            await ConventionAuthorization.AuthenticateAsync(http, ConventionAuthorization.MetadataOf(http.RequestServices, passed));
        }

        return denied;
    }

    /// <summary>
    /// The index of the first of <paramref name="segments"/> the user may not see (<see cref="FirstDeniedSegmentAsync"/>),
    /// and the conventions of what they passed above it: each mount's once, each layout loader's, and <c>MapPages()</c>'s
    /// when a layout loader was judged with them.
    /// </summary>
    private async Task<(int? Denied, IReadOnlyList<Action<EndpointBuilder>> Passed)> JudgeSegmentsAsync(
        HttpContext http, IReadOnlyList<RouteSegment> segments)
    {
        var pages = http.RequestServices.GetService<PagesEndpointDataSource>()?.PageConventions ?? [];
        // The conventions of the layout loaders down to the segment, which every page below it carries.
        var above = new List<Action<EndpointBuilder>>();
        var passed = new List<Action<EndpointBuilder>>();
        var passedMounts = new HashSet<MountedPackage>();
        var withPages = false;
        IReadOnlyList<Action<EndpointBuilder>> Passed() => withPages ? [.. passed, .. pages] : passed;
        for (var i = 0; i < segments.Count; i++)
        {
            var mounts = PackagesOf(segments[i]).ToList();
            foreach (var mounted in mounts)
            {
                if (!await ConventionAuthorization.AuthorizesAsync(http, http.RequestServices, mounted.Mount.Conventions, mounted.Mount.FinallyConventions))
                {
                    return (i, Passed());
                }
            }

            var loader = layoutLoaders.Find(segments[i]);
            if (loader is not null)
            {
                above.AddRange(loader.Conventions.Concat(loader.FinallyConventions));
                // What every page in the segment's folder carries, a loader page (MapPageLoader) too, which gets none of
                // MapPages()'s: those must let the visitor in on their own, unless they ask for no authorization.
                var carried = above.Concat(mounts.SelectMany(m => m.Mount.Conventions.Concat(m.Mount.FinallyConventions))).ToList();
                // And a file page there, judged as the authorization middleware judges it, on all the conventions it
                // carries at once: an AllowAnonymous() on any of them lets every visitor in, as it does there, and with
                // none that asks for authorization, the fallback policy applies.
                if (!await ConventionAuthorization.AuthorizesAsync(http, http.RequestServices, carried, [])
                    || !await ConventionAuthorization.AuthorizesAsync(http, ConventionAuthorization.MetadataOf(http.RequestServices, carried.Concat(pages))))
                {
                    return (i, Passed());
                }
            }

            foreach (var mounted in mounts.Where(passedMounts.Add))
            {
                passed.AddRange(mounted.Mount.Conventions.Concat(mounted.Mount.FinallyConventions));
            }

            if (loader is not null)
            {
                passed.AddRange(loader.Conventions.Concat(loader.FinallyConventions));
                withPages = true;
            }
        }

        return (null, Passed());
    }

    /// <summary>The mounted page packages whose files <paramref name="segment"/> holds.</summary>
    private IEnumerable<MountedPackage> PackagesOf(RouteSegment segment) =>
        new[] { segment.Layout, segment.Template, segment.Loading, segment.Error, segment.NotFound, segment.Forbidden, segment.Unauthorized }
            .Select(sources.OwnerOf)
            .OfType<MountedPackage>()
            .Distinct();

    /// <summary><c>app/global-error.tsx</c>, without any layout: the last resort when an error page fails to render.</summary>
    public async Task<bool> TryRenderGlobalErrorAsync(HttpContext http, int status, Exception? exception)
    {
        if (routes.Current.GlobalError is not { } globalError)
        {
            return false;
        }

        await RenderAsync(http, RouteOf(http)?.Pattern, globalError.File, "error", [], ErrorPropsFor(status, exception), status, NoParams);
        return true;
    }

    private enum Boundary { NotFound, Error, Forbidden, Unauthorized }

    /// <summary>
    /// An exception's message and stack with error details, else the status's reason phrase, marked as withheld when it
    /// stands in for an exception's message. A status alone (a 403 from a loader) has only its reason phrase to show.
    /// </summary>
    private ErrorProps ErrorPropsFor(int status, Exception? exception) =>
        context.IncludeErrorDetails && exception is not null
            ? new ErrorProps(status, exception.Message, exception is SsrRenderException ssrError ? ssrError.JsStack : exception.ToString())
            : new ErrorProps(status, ReasonPhrases.GetReasonPhrase(status), null, Withheld: exception is not null);

    private PageRoute? RouteOf(HttpContext http) =>
        http.GetEndpoint()?.Metadata.GetMetadata<PageEndpointMetadata>()?.Pattern is { } pattern ? routes.Current.Find(pattern) : null;

    /// <param name="limit">Only segments before this index may render the boundary (a layout's own boundaries sit inside it), inside the layouts above it.</param>
    /// <param name="includeLimit">Also the limit segment's own boundary, still without its layout.</param>
    private async Task RenderBoundaryAsync(
        HttpContext http, Boundary boundary, int status, object? props, int? limit = null, bool includeLimit = false)
    {
        var table = routes.Current;
        var route = RouteOf(http);
        var parameters = route is null ? NoParams : ParamsFor(http, route);
        var segments = route?.Segments ?? [];
        // The page whose parallel route slots the segments show; on a mount's chain there is none, and they show their defaults.
        var slotsOf = route;
        var mount = http.Items[MountChainKey] as MountChain
            ?? (boundary == Boundary.NotFound && limit is null ? await MountChainAsync(http, table, route) : null);
        if (mount is not null)
        {
            (segments, parameters, slotsOf) = (mount.Segments, mount.Parameters, null);
            if (mount.Denied is { } denied && denied < (limit ?? int.MaxValue))
            {
                (limit, includeLimit) = (denied, false);
            }
        }

        var kind = boundary switch
        {
            Boundary.NotFound => "notFound",
            Boundary.Forbidden => "forbidden",
            Boundary.Unauthorized => "unauthorized",
            _ => "error",
        };
        var max = limit ?? int.MaxValue;
        if (boundary == Boundary.Error && http.Items[FailedSegmentKey] is int failed)
        {
            max = Math.Min(max, failed);
        }

        // The nearest folder with a matching file renders it in place of its children, inside the layouts above.
        var own = includeLimit && max < segments.Count;
        for (var i = own ? max : Math.Min(segments.Count, max) - 1; i >= 0; i--)
        {
            var file = boundary switch
            {
                Boundary.NotFound => segments[i].NotFound,
                Boundary.Forbidden => segments[i].Forbidden,
                Boundary.Unauthorized => segments[i].Unauthorized,
                _ => segments[i].Error,
            };
            if (file is null)
            {
                continue;
            }

            // The limit segment's own boundary renders in place of the whole segment, layout included.
            var loaded = await LoadSegmentsAsync(http, [.. segments.Take(i < max ? i + 1 : i)], slotsOf);
            if (loaded.Stop is { } stop)
            {
                await StopAsync(http, stop, loaded.StoppedAt);
                return;
            }

            var chain = loaded.Segments;
            if (boundary == Boundary.Error && i < max)
            {
                // An error boundary catches errors below its segment, so it is not wrapped in itself.
                chain[^1] = chain[^1] with { Error = null };
            }

            await RenderAsync(http, route?.Pattern, file, kind, chain, props, status, parameters);
            return;
        }

        if (boundary is Boundary.Forbidden or Boundary.Unauthorized)
        {
            await RenderBoundaryAsync(http, Boundary.Error, status, props, limit, includeLimit);
            return;
        }

        var special = boundary == Boundary.NotFound ? table.NotFound : table.Error;
        var specialSegments = (special?.Segments ?? table.RootSegments).Take(max).ToList();
        // An endpoint that serves no page (the not-found fallback, a server action, a minimal API) carries no layout
        // loader's conventions, so nothing has authorized the root's: as on a mount's chain, the page stops above the
        // first one this user fails, and renders inside the layouts above it with its own status, for the user a page
        // there would have. A page's endpoint carries those of every layout above it (its callers stop its chain when it
        // has not let the user in), and a mount's chain was authorized when it was found.
        if (route is null && mount is null && await AuthorizeChainAsync(http, specialSegments) is { } refused)
        {
            specialSegments = specialSegments[..refused];
        }

        var root = await LoadSegmentsAsync(http, specialSegments, slotsOf);
        if (root.Stop is { } rootStop)
        {
            await StopAsync(http, rootStop, root.StoppedAt);
            return;
        }

        await RenderAsync(http, route?.Pattern, special?.File, kind, root.Segments, props, status, parameters);
    }

    /// <summary>
    /// A 404 on a page package's mount: its segments, the route values of the payload, and the index of the first segment
    /// whose layout loader's authorization this user fails, from which down nothing loads or renders.
    /// </summary>
    private sealed record MountChain(IReadOnlyList<RouteSegment> Segments, IReadOnlyDictionary<string, object?> Parameters, int? Denied);

    /// <summary>
    /// The chain a 404 renders on when its URL is below a page package's mount that the request's page does not reach
    /// (the fallback took it, or an app catch-all returned <c>Page.NotFound()</c>): the folders down to the deepest such
    /// mount, from every source, so the package's not-found renders inside its layouts. The prefix's values go into the
    /// route values, for the layout loaders and the payload's mounts. The fallback endpoint carries no layout loader's
    /// authorization, no mount's conventions and none of <c>MapPages()</c>'s, so each loader on the chain (on the
    /// fallback under <c>MapPages()</c>'s authorization too), and each segment with a package's files under that
    /// package's mount's conventions, is authorized here before any of them runs, and those that run do for the user a
    /// page there would have (<see cref="AuthorizeChainAsync"/>). Null elsewhere, and below a mount with a placement whose
    /// not-found the app left as it is: with its pages at two addresses, the unknown URLs of both are the app's.
    /// </summary>
    private async Task<MountChain?> MountChainAsync(HttpContext http, RouteTable table, PageRoute? route)
    {
        var path = LocaleRouting.RoutedPath(http).Value ?? "";
        var (prefix, values) = sources.Mounts
            .Where(m => m.Mount.Placement is null || m.Mount.NotFound is not null)
            .SelectMany(m => m.Mount.Prefixes)
            .Select(p => (Prefix: p, Values: p.Match(path)))
            .Where(m => m.Values is not null)
            .OrderByDescending(m => PartsOf(m.Prefix.Pattern).Length)
            .ThenByDescending(m => m.Prefix.Segments.Count)
            .FirstOrDefault();
        if (prefix is null || values is null)
        {
            return null;
        }

        // A page inside the mount has every segment of the chain, and its own not-found is as near as the mount's or nearer.
        // So has a page of a package's outer prefix in the folder of its inner one, as segments of its own.
        var segments = table.SegmentsAt(prefix.Folder);
        var own = route?.Segments ?? [];
        if (segments.Count <= own.Count && segments.Zip(own).All(pair => pair.First.Folder == pair.Second.Folder))
        {
            return null;
        }

        // A page outside it keeps its own nearest not-found too when that one is at the mount's URL or below it
        // (app/(x)/help/not-found.tsx, or app/blog/not-found.tsx under a mount at /(site)). The root's is at the root
        // URL, so a mount there leaves unknown URLs to it.
        if ((route?.Segments ?? table.RootSegments).LastOrDefault(s => s.NotFound is not null) is { } nearest
            && prefix.Below(nearest.Pattern) is not null)
        {
            return null;
        }

        var parameters = route is null ? new Dictionary<string, object?>(StringComparer.Ordinal) : ParamsFor(http, route);
        foreach (var (name, value) in values)
        {
            http.Request.RouteValues[name] = value;
            parameters[name] = value;
        }

        var chain = new MountChain(segments, parameters, await AuthorizeChainAsync(http, segments));
        http.Items[MountChainKey] = chain;
        return chain;
    }

    public Task RedirectAsync(HttpContext http, string location, bool permanent) =>
        RedirectToAsync(http, UnderBasePath(http, location), permanent);

    /// <summary>
    /// Ends a page request whose visitor left (its loader, the render or a deferred value stopped on
    /// <c>RequestAborted</c>) without an error, and keeps what it sent out of the output cache. The output cache has
    /// identical requests wait for the render in progress and hands them its result, a failure included: an error here
    /// would fail every one of them, and a stored copy would be cut off where the visitor left. With neither, each
    /// renders the page for itself.
    /// </summary>
    internal void EndAborted(HttpContext http, OperationCanceledException exception)
    {
        if (http.Features.Get<IOutputCacheFeature>() is { } outputCache)
        {
            outputCache.Context.AllowCacheStorage = false;
        }

        logger.LogDebug(exception, "The request for {Path} was aborted before its page was sent", http.Request.Path);
    }

    /// <summary>
    /// <see cref="RedirectAsync"/> to a location that is complete as it is, its base path included: one built from the
    /// request target, whose base path may be spelled in a way <see cref="UnderBasePath(HttpContext, string)"/> does not
    /// recognise (<c>/b%61se</c> for <c>/base</c>).
    /// </summary>
    internal async Task RedirectToAsync(HttpContext http, string location, bool permanent)
    {
        if (SendingParts(http))
        {
            if (await RetryWholeAsync(http)) return;
            await WriteLineAsync(http, JsonSerializer.Serialize(new RedirectPayload(location, assets.Version), jsonOptions.Value.SerializerOptions));
            return;
        }

        http.Response.Headers.Append(HeaderNames.Vary, new StringValues([NetjesHeaders.Data, NetjesHeaders.Segments]));
        if (http.RequestServices.GetService<IDraftMode>()?.IsEnabled ?? false)
        {
            // Where a draft leads (an unpublished slug, say) is draft content too: kept nowhere, like a draft page.
            NoStore.Force(http, "no-store, private");
        }

        if (IsDataRequest(http))
        {
            KeepUnkeyedPagesOutOfTheOutputCache(http, StatusCodes.Status200OK);
            await WriteJsonAsync(http, StatusCodes.Status200OK, new RedirectPayload(location, assets.Version));
            return;
        }

        var isRead = HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method);
        http.Response.StatusCode = !isRead
            ? StatusCodes.Status303SeeOther
            : permanent ? StatusCodes.Status308PermanentRedirect : StatusCodes.Status307TemporaryRedirect;
        http.Response.Headers.Location = location;
        if (context.Command is { Name: "export" })
        {
            // Tells the export this redirect is the page's own (Page.Redirect), not a login or HTTPS redirect.
            http.Response.Headers[ExportRedirectHeader] = "1";
        }
    }

    internal const string ExportRedirectHeader = "X-Netjes-Export-Redirect";

    private async Task RenderAsync(
        HttpContext http,
        string? route,
        string? page,
        string? pageKind,
        IReadOnlyList<SegmentPayload> segments,
        object? props,
        int status,
        IReadOnlyDictionary<string, object?> parameters,
        IReadOnlyList<PageQuery>? queries = null,
        PageMetadata? metadata = null)
    {
        var isData = IsDataRequest(http);
        var clientRender = !isData && RendersInTheBrowser();
        using var telemetry = NetjesTelemetry.StartRender(http, route, page, sources.OwnerOf(page)?.Name, isData);
        var actionState = http.Items[ServerActionResult.StateKey] as ActionStatePayload;
        if (actionState is not null && status == StatusCodes.Status200OK)
        {
            // The page is rendered in place of a failed form post, with its errors: 422, or 429 after a rate limit.
            status = actionState.Status;
        }

        var renderedAt = time.GetUtcNow().ToUnixTimeMilliseconds();
        var draftMode = http.RequestServices.GetService<IDraftMode>()?.IsEnabled ?? false;
        // Never stored: a preview of unpublished content, a visitor's form errors and input, and a shell for the browser
        // to render (the output cache would go on serving it after the sidecars are back). Refused before the payload
        // is built, since whether the cache may store it decides what it carries (the antiforgery token).
        if ((draftMode || actionState is not null || clientRender) && http.Features.Get<IOutputCacheFeature>() is { } outputCache)
        {
            outputCache.Context.AllowCacheStorage = false;
        }

        KeepUnkeyedPagesOutOfTheOutputCache(http, status);

        // Before AntiforgeryFor (below): antiforgery adds X-Frame-Options: SAMEORIGIN when it stores a new cookie and
        // finds none, which would give a visitor's first document another framing header than the rest.
        var frameAncestors = isData ? null : SecurityHeaders(http, context, draftMode);
        // With AddNetjesLocalization, the request culture (from the [lang] segment) is the locale and the page's lang.
        var locale = http.RequestServices.GetService<LocalizationMarker>() is null ? null : System.Globalization.CultureInfo.CurrentUICulture.Name;
        IReadOnlyList<string> modules = [.. segments.SelectMany(s => s.Modules()), .. page is null ? Array.Empty<string>() : [page]];
        var documentAssets = isData ? null : UnderBasePath(http, assets.Resolve(modules));
        var errorPage = routes.Current.Error;
        var (fileMetadata, descriptionsComplete) = pageKind is null && route is not null && routes.Current.Find(route) is { } pageRoute
            ? await generatedImages.ForPageAsync(pageRoute, http, parameters,
                metadataFiles.SocialImages.ForPage(pageRoute, parameters, http.Request.PathBase.ToUriComponent()), cachedOnly: clientRender)
            : (null, true);
        if (!descriptionsComplete && !SendingParts(http))
        {
            if (http.Features.Get<IOutputCacheFeature>() is { } cache)
            {
                cache.Context.AllowCacheStorage = false;
            }

            NoStore.Force(http, "no-store");
        }

        var localization = documentAssets is null ? null : LocaleRouteValues.Options(http.RequestServices);
        var payload = new PagePayload(
            Route: route,
            Page: page,
            PageKind: pageKind,
            Segments: segments,
            Props: props ?? new Dictionary<string, object?>(),
            Params: parameters,
            Shared: context.Options.SharedProps is { } shared ? await shared(http) : null,
            Status: status,
            Url: http.Request.PathBase + http.Request.Path + http.Request.QueryString,
            Version: assets.Version,
            RenderedAt: renderedAt,
            Antiforgery: null,
            Queries: QueriesFor([.. LayoutQueries(http, segments), .. queries ?? []], renderedAt),
            ActionState: actionState,
            Metadata: metadata,
            FileMetadata: fileMetadata,
            Lang: metadata?.Lang,
            // Only client navigations can be intercepted; a document always shows the real page.
            Intercepts: isData && pageKind is null && route is not null && routes.Current.InterceptsFor(route) is { Count: > 0 } intercepts
                ? [.. intercepts.Select(i => new InterceptPayload(i.Segment, i.Slot, i.Page, ParamsOrNull(SlotPattern.ParamsFor(PartsOf(i.Pattern), UrlSegments(http)))))]
                : null,
            DraftMode: draftMode,
            BasePath: http.Request.PathBase.HasValue ? http.Request.PathBase.ToUriComponent() : null,
            Locale: locale,
            LocaleAlternates: status == StatusCodes.Status200OK && pageKind is null && route is not null
                ? await LocaleAlternatesForAsync(http, route)
                : null,
            Mounts: MountsFor(http),
            Placements: PlacementsFor(http),
            Document: documentAssets is null
                ? null
                : new DocumentPayload(
                    locale ?? context.Options.Lang,
                    documentAssets,
                    errorPage is null ? null : new SpecialPagePayload(errorPage.File, [.. errorPage.Segments.Select(s => SegmentPayload.From(s))]),
                    ImagesFor(http, context.Options.Images),
                    PublicConfig.From(configuration, jsonOptions.Value.SerializerOptions.PropertyNamingPolicy),
                    ContentSecurityPolicyFor(http, frameAncestors, documentAssets.Scripts),
                    context.Options.CollectWebVitals ? UnderBasePath(http, WebVitalsEndpoint.Path) : null,
                    clientRender,
                    metadataFiles.HeadFor(http),
                    context.Options.SiteUrl?.GetLeftPart(UriPartial.Path).TrimEnd('/'),
                    context.Options.InstantLoading ? null : false,
                    context.Options.InstantLoading ? MountFolders() : null,
                    context.Options.InstantLoading ? PlacementFolders() : null,
                    localization?.RouteParameter is { } parameter && parameter != "lang" ? parameter : null,
                    localization is { PrefixDefaultLocale: false } ? localization.SupportedCultures : null));
        // After the document part, which keeps a page with a CSP nonce out of the output cache. A static export has no
        // server to check tokens, and must not bake one into every visitor's HTML.
        var parts = http.Items[typeof(Parts)] as Parts;
        if (parts != null)
        {
            payload = payload with { Antiforgery = parts.Token };
        }
        else
        {
            payload = payload with { Antiforgery = context.Command is { Name: "export" } ? null : AntiforgeryFor(http) };

            http.Response.Headers.Append(HeaderNames.Vary, new StringValues([NetjesHeaders.Data, NetjesHeaders.Segments]));
            OfflinePages.MarkPageResponse(http);
            if (Storable(http, pageKind, status, draftMode, clientRender))
            {
                // The scope's callback (OfflinePages) takes it off again for a visitor whose scope is unknown.
                http.Response.Headers[NetjesHeaders.Offline] = "1";
            }

            if (draftMode)
            {
                // A preview of unpublished content: never kept anywhere (and not stored by the output cache, above).
                NoStore.Force(http, "no-store, private");
            }

            if (clientRender)
            {
                // A degraded page that no cache may go on serving after the sidecars are back (the output cache does not
                // store it, above), whatever the page's own headers allow.
                NoStore.Force(http, "no-store");
            }

            DefaultCacheControl(http, status);
        }

        var collector = new DeferredCollector();
        DeferredCollector.Current = collector;
        string json;
        try
        {
            json = JsonSerializer.Serialize(payload, jsonOptions.Value.SerializerOptions);
        }
        finally
        {
            DeferredCollector.Current = null;
        }

        if (isData)
        {
            if (parts != null && await RetryWholeAsync(http)) return;
            if (parts != null) telemetry.TerminalStatus = status;
            if (parts == null) http.Response.StatusCode = status;
            if (parts == null && collector.Values.Count == 0)
            {
                http.Response.ContentType = "application/json; charset=utf-8";
                await http.Response.WriteAsync(json, http.RequestAborted);
                return;
            }

            // The payload first, then each deferred value as a line of its own once it completes, for at most
            // StreamTimeout: what has not arrived by then is reported as failed, so no boundary waits forever.
            if (parts == null)
            {
                http.Response.ContentType = "application/x-ndjson; charset=utf-8";
                StreamedResponses.Unbuffered(http);
            }
            await WriteLineAsync(http, json);
            using var streamTimeout = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
            streamTimeout.CancelAfter(context.Options.StreamTimeout);
            await ResolveDeferredAsync(http, collector, streamTimeout.Token, (id, valueJson, error) =>
                WriteLineAsync(http, DeferredLine(id, valueJson, error)));
            return;
        }

        if (clientRender)
        {
            logger.LogWarning(
                "No Node sidecar was ready to render {Route} ({Path}); the page was sent for the browser to render.",
                route ?? "(no route)", http.Request.Path.Value);
            NetjesTelemetry.SidecarFallbacks.Add(1, NetjesTelemetry.RouteTags(route));
            await WriteClientShellAsync(http, status, payload.Document!, DocumentLang(payload), metadata, json, collector);
            return;
        }

        // A static export writes files, which gain nothing from streaming: a streamed file would keep the fallbacks,
        // with the deferred content hidden after them for an inline script to reveal, so it showed only with JavaScript.
        var waitForAll = !context.Options.StreamDocuments || context.Command is { Name: "export" } || IsCrawler(http);
        var renderId = collector.Values.Count > 0 ? Convert.ToHexString(RandomNumberGenerator.GetBytes(12)) : null;
        // Both deadlines run on the app's clock (TimeProvider), as the request's other times do.
        var limit = context.Options.StreamTimeout;
        using var stopAt = new CancellationTokenSource(DeferredDeadline(limit), time);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, stopAt.Token);
        // Deferred values go to the sidecar as they complete; it may need them before the shell (waitForAll). They are
        // sent until the document is done or the sidecar's own deadline passes: the failures for values that ran out of
        // time come after `stop`, and a sidecar that stops answering (a crash) must not hold the request open.
        using var deliveryEnds = new CancellationTokenSource(limit, time);
        using var delivery = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, deliveryEnds.Token);
        // The render is asked for first, so it has a sidecar process before any value is delivered (the sidecar keeps
        // values that arrive before the render reads them).
        var rendering = ssr.RenderStreamAsync(HtmlSafeJson.Escape(json), new SsrStreamOptions(waitForAll, renderId), http.RequestAborted);
        var resolving = renderId is null
            ? Task.CompletedTask
            : ResolveDeferredAsync(http, collector, stop.Token, (id, valueJson, error) => ssr.ResolveAsync(
                renderId, id, valueJson, error, delivery.Token));
        try
        {
            // Throws before anything is sent if the shell fails, so the error page can still take over.
            await using var html = await rendering;
            http.Response.StatusCode = status;
            http.Response.ContentType = "text/html; charset=utf-8";
            if (waitForAll)
            {
                // Complete before its first byte: nothing for a proxy to pass on early.
                http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
            }
            else
            {
                StreamedResponses.Unbuffered(http);
            }

            var buffer = new byte[16 * 1024];
            int read;
            while ((read = await html.ReadAsync(buffer, http.RequestAborted)) > 0)
            {
                await http.Response.Body.WriteAsync(buffer.AsMemory(0, read), http.RequestAborted);
                await http.Response.Body.FlushAsync(http.RequestAborted);
            }
        }
        finally
        {
            // The document is complete (or failed): values the page never read are not waited for, nor delivered.
            await stop.CancelAsync();
            await delivery.CancelAsync();
            try
            {
                await resolving;
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                // A sidecar that went away mid-delivery: the render has failed or finished already.
                logger.LogWarning(ex, "Delivering deferred values for {Path} failed: {Message}", http.Request.Path, ex.Message);
            }
        }
    }

    /// <summary>
    /// Whether a service worker may store this response (<see cref="NetjesHeaders.Offline"/>): the page of an endpoint
    /// marked <c>AvailableOffline()</c>, read with GET or HEAD and rendered with 200 (so not a failed form post's 422 or
    /// 429, nor a page action's response), and none of a draft, a boundary (an error, not-found, forbidden or
    /// unauthorized page) or a shell for the browser to render, which would go on showing after the sidecars are back.
    /// </summary>
    internal static bool Storable(HttpContext http, string? pageKind, int status, bool draftMode, bool clientRender) =>
        OfflinePages.IsOptedIn(http)
        && (HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method))
        && status == StatusCodes.Status200OK
        && pageKind is null
        && !draftMode
        && !clientRender;

    /// <summary>
    /// The <c>lang</c> of a document's <c>&lt;html&gt;</c>: the page loader's, else the innermost layout loader's, else
    /// the root's (the locale, or <see cref="NetjesOptions.Lang"/>). <c>documentLang</c> in the client
    /// (packages/netjes/src/lang.ts) reads the same from the payload, for the sidecar's render and after a navigation.
    /// A document runs every layout loader (no segment is reused), so each layout's lang is here.
    /// </summary>
    private static string DocumentLang(PagePayload payload) =>
        payload.Lang ?? payload.Segments.LastOrDefault(s => s.Lang is not null)?.Lang ?? payload.Document!.Lang;

    /// <summary>
    /// Whether this document goes to the browser to render: no sidecar process is ready at this moment (they have all
    /// exited, or stopped taking connections, and are restarting). A render that started on a process and fails after
    /// that keeps its error, as it may be the page that brought the process down. Production only: in development the
    /// sidecar also runs the Vite dev server the client loads from. Never for a command: an export writes what the
    /// server rendered, and must fail without it.
    /// </summary>
    private bool RendersInTheBrowser() =>
        context.Options.ClientRenderFallback
        && context.Mode == NetjesMode.Production
        && context.Command is null
        && ssr is SidecarPool { ReadyCount: 0 };

    /// <summary>
    /// The document without the page (<see cref="ClientRenderShell"/>), for the client entry to render. Deferred values
    /// follow it as the scripts a server-rendered document carries, each once it completes, for at most StreamTimeout,
    /// so the page shows its Suspense fallbacks at once, as it would if the sidecar had rendered it.
    /// </summary>
    private async Task WriteClientShellAsync(
        HttpContext http, int status, DocumentPayload document, string lang, PageMetadata? metadata, string json, DeferredCollector collector)
    {
        http.Response.StatusCode = status;
        http.Response.ContentType = "text/html; charset=utf-8";
        var shell = ClientRenderShell.Start(document, lang, metadata, HtmlSafeJson.Escape(json));
        if (collector.Values.Count == 0)
        {
            await http.Response.WriteAsync(shell + ClientRenderShell.End, http.RequestAborted);
            return;
        }

        StreamedResponses.Unbuffered(http);
        await WriteFlushedAsync(http, shell);
        using var streamTimeout = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
        streamTimeout.CancelAfter(context.Options.StreamTimeout);
        await ResolveDeferredAsync(http, collector, streamTimeout.Token, (id, valueJson, error) =>
            WriteFlushedAsync(http, ClientRenderShell.Value(id, valueJson, error, document.Nonce)));
        await http.Response.WriteAsync(ClientRenderShell.End, http.RequestAborted);
    }

    private static async Task WriteFlushedAsync(HttpContext http, string text)
    {
        await http.Response.WriteAsync(text, http.RequestAborted);
        await http.Response.Body.FlushAsync(http.RequestAborted);
    }

    /// <summary>
    /// The error sent for a deferred value whose message is withheld (no error details): empty, so the client can tell
    /// it from Netjes's own messages and put a stand-in marked as withheld in its place.
    /// </summary>
    private const string WithheldError = "";

    /// <summary>One NDJSON line: <c>{"id":"d0","value":...}</c>, the value already JSON, or <c>{"id":"d0","error":"..."}</c>.</summary>
    private static string DeferredLine(string id, string? valueJson, string? error) =>
        error is null
            ? $"{{\"id\":{JsonSerializer.Serialize(id)},\"value\":{valueJson ?? "null"}}}"
            : $"{{\"id\":{JsonSerializer.Serialize(id)},\"error\":{JsonSerializer.Serialize(error)}}}";

    private static async Task WriteLineAsync(HttpContext http, string json)
    {
        await http.Response.WriteAsync(json + "\n", http.RequestAborted);
        await http.Response.Body.FlushAsync(http.RequestAborted);
    }

    /// <summary>
    /// Starts each deferred value and hands it (as JSON) or its failure to <paramref name="deliver"/> in the order they
    /// complete. When <paramref name="cancellation"/> fires, what is still pending is reported as failed (the
    /// delivery itself may then fail too, if the request is gone).
    /// </summary>
    private async Task ResolveDeferredAsync(
        HttpContext http, DeferredCollector collector, CancellationToken cancellation, Func<string, string?, string?, Task> deliver)
    {
        var scopes = http.RequestServices.GetRequiredService<IServiceScopeFactory>();
        scopes = PageCacheTags.For(http)?.LinkScopes(scopes) ?? scopes;
        var logger = http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Netjes.Deferred");
        var pending = collector.Values.ToDictionary(v => v.Start(scopes), v => v.Id);
        try
        {
            while (pending.Count > 0)
            {
                var done = await Task.WhenAny(pending.Keys).WaitAsync(cancellation);
                var id = pending[done];
                pending.Remove(done);
                if (done.IsCompletedSuccessfully)
                {
                    string json;
                    try
                    {
                        json = JsonSerializer.Serialize(done.Result, jsonOptions.Value.SerializerOptions);
                    }
                    catch (Exception ex)
                    {
                        // A value that cannot be written (a cycle, a System.Type, a getter on a disposed DbContext, one
                        // that throws OperationCanceledException: serializing takes no token) fails its own boundary only.
                        logger.LogWarning(ex, "Deferred value {Id} for {Path} could not be serialized: {Message}", id, http.Request.Path, ex.Message);
                        await deliver(id, null, context.IncludeErrorDetails ? ex.Message : WithheldError);
                        continue;
                    }

                    await deliver(id, json, null);
                    continue;
                }

                if (done.IsCanceled)
                {
                    logger.LogWarning("Deferred value {Id} for {Path} was cancelled", id, http.Request.Path);
                    await deliver(id, null, "The value was cancelled");
                    continue;
                }

                var error = done.Exception?.GetBaseException();
                logger.LogWarning(error, "Deferred value {Id} for {Path} failed: {Message}", id, http.Request.Path, error?.Message);
                await deliver(id, null, context.IncludeErrorDetails && error is not null ? error.Message : WithheldError);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested && !http.RequestAborted.IsCancellationRequested)
        {
            foreach (var (task, id) in pending)
            {
                // Still observe them, so a late failure is logged rather than lost.
                _ = task.ContinueWith(
                    t => logger.LogWarning(t.Exception?.GetBaseException(), "Deferred value {Id} for {Path} failed after the response ended", id, http.Request.Path),
                    CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                try
                {
                    await deliver(id, null, "The value did not arrive in time");
                }
                catch (Exception) when (http.RequestAborted.IsCancellationRequested || cancellation.IsCancellationRequested)
                {
                    // The render already ended; nobody is waiting for it.
                }
            }
        }
    }

    private bool IsCrawler(HttpContext http)
    {
        var userAgent = http.Request.Headers.UserAgent.ToString();
        return userAgent.Length > 0 && crawlers.Value.IsMatch(userAgent);
    }

    private async Task WriteJsonAsync<T>(HttpContext http, int status, T payload)
    {
        var json = JsonSerializer.Serialize(payload, jsonOptions.Value.SerializerOptions);
        http.Response.StatusCode = status;
        http.Response.ContentType = "application/json; charset=utf-8";
        await http.Response.WriteAsync(json, http.RequestAborted);
    }

    /// <summary>
    /// When a document's deferred values that have not arrived are reported as failed: a little before the sidecar's
    /// own <see cref="NetjesOptions.StreamTimeout"/> ends the render (a tenth of it, at most a second), so the
    /// document shows those boundaries as failed instead of being cut off.
    /// </summary>
    internal static TimeSpan DeferredDeadline(TimeSpan streamTimeout) =>
        streamTimeout - TimeSpan.FromTicks(Math.Min(TimeSpan.TicksPerSecond, streamTimeout.Ticks / 10));

    /// <summary>
    /// nosniff, a referrer policy and framing headers on documents, each unless the app set it. Unless the app sent
    /// X-Frame-Options, framing follows the <c>frame-ancestors</c> in the policies that go out (the app's own header
    /// or, when it sent none, <see cref="NetjesOptions.ContentSecurityPolicy"/>): the X-Frame-Options they imply, and
    /// no <c>frame-ancestors</c> of Netjes's own. Without any, it is same-origin: X-Frame-Options SAMEORIGIN, and the
    /// sources this returns for Netjes's own Content-Security-Policy (null for none). Runs before the payload is built,
    /// and so before <c>AntiforgeryFor</c>: antiforgery adds its own X-Frame-Options when it stores a cookie, unless
    /// one is already there.
    /// </summary>
    internal static string? SecurityHeaders(HttpContext http, NetjesContext context, bool draftMode)
    {
        if (!context.Options.SecurityHeaders.Enabled)
        {
            return null;
        }

        var headers = http.Response.Headers;
        headers.TryAdd(HeaderNames.XContentTypeOptions, "nosniff");
        headers.TryAdd("Referrer-Policy", "strict-origin-when-cross-origin");
        if (headers.ContainsKey(HeaderNames.XFrameOptions))
        {
            // The app chose who may frame its pages. Netjes adds nothing that says otherwise: browsers obey
            // frame-ancestors over X-Frame-Options, so a 'self' would undo an app's DENY. Antiforgery's SAMEORIGIN, from
            // app code that stored a token before the render, is kept the same way.
            return null;
        }

        // The option's policy goes out only when the app sent none (ContentSecurityPolicyFor), so only then does it count.
        var ownPolicy = headers.ContainsKey(HeaderNames.ContentSecurityPolicy);
        if (XFrameOptionsFor(ownPolicy ? headers.ContentSecurityPolicy : context.Options.ContentSecurityPolicy) is { } implied)
        {
            // The app chose who may frame its pages (no one, say, or a partner site too). Browsers that know only
            // X-Frame-Options get the closest it can say, and antiforgery, which comes later, adds none of its own.
            headers.XFrameOptions = implied;
            return null;
        }

        // In draft mode too: next to the sites' frame-ancestors below, browsers obey those and ignore this (CSP 3,
        // the HTML standard), and it still holds if a later middleware rewrites the policy without them.
        headers.TryAdd(HeaderNames.XFrameOptions, "SAMEORIGIN");
        if (draftMode && context.DraftFrameAncestors is { } others && !ownPolicy)
        {
            // A CMS showing the preview in its frame: only frame-ancestors can name another site.
            var ancestors = $"'self' {others}";
            if (context.Options.ContentSecurityPolicy is null)
            {
                headers.ContentSecurityPolicy = $"frame-ancestors {ancestors}";
            }

            return ancestors;
        }

        return "'self'";
    }

    /// <summary>
    /// The X-Frame-Options that the <c>frame-ancestors</c> of these policies imply, null when none has the directive.
    /// Browsers enforce every policy, so the strictest decides. A list that could let the app's own pages frame it
    /// (<c>'self'</c>, <c>*</c> or a scheme source such as <c>https:</c>) gets SAMEORIGIN, the closest X-Frame-Options
    /// comes, since it cannot name other sites; any other list (<c>'none'</c>, an empty one, or other sites only) gets
    /// DENY. A host source never counts, even one naming the app's own origin: behind a proxy, the request's host is
    /// not always the one the browser sees.
    /// </summary>
    private static string? XFrameOptionsFor(StringValues policies)
    {
        string? implied = null;
        foreach (var policy in CspDirectives.Policies(policies))
        {
            if (CspDirectives.Sources(policy, "frame-ancestors") is not { } sources)
            {
                continue;
            }

            if (!sources.Any(MayMatchTheAppsOwnPages))
            {
                return "DENY";
            }

            implied = "SAMEORIGIN";
        }

        return implied;
    }

    private static bool MayMatchTheAppsOwnPages(string source) =>
        source == "*"
        || source.Equals("'self'", StringComparison.OrdinalIgnoreCase)
        // The scheme sources an http(s) page can match, as CspChecks counts them; data:, blob: and the rest match none.
        || source.Equals("http:", StringComparison.OrdinalIgnoreCase)
        || source.Equals("https:", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The nonce for this document: Netjes's own policy gets one (and its header) when it has a <c>{nonce}</c> for it,
    /// and so does any app that asked for <c>GetCspNonce()</c> to write its own policy. Either way the document is kept
    /// out of the output cache. A policy without <c>{nonce}</c> (hash-based, as cached pages need) gets none. The
    /// policy that goes out, as written, is checked against what the document needs (<see cref="WarnAboutThePolicy"/>).
    /// </summary>
    private string? ContentSecurityPolicyFor(HttpContext http, string? frameAncestors, IReadOnlyList<string> scripts)
    {
        var policy = context.Options.ContentSecurityPolicy;
        var nonce = policy?.Contains("{nonce}", StringComparison.Ordinal) == true ? http.GetCspNonce() : http.PeekCspNonce();
        if (policy is not null && !http.Response.Headers.ContainsKey(HeaderNames.ContentSecurityPolicy))
        {
            policy = policy.Replace("{nonce}", nonce, StringComparison.Ordinal);
            http.Response.Headers.ContentSecurityPolicy = frameAncestors is null ? policy : WithFrameAncestors(policy, frameAncestors);
        }

        if (nonce is not null)
        {
            KeepNonceOutOfTheOutputCache(http);
        }

        WarnAboutThePolicy(http, scripts, nonce);
        return nonce;
    }

    /// <summary>
    /// Warns about what the Content-Security-Policy on this document refuses of what it needs (<see cref="CspChecks"/>):
    /// the app's own header, or else the option's, against the document's scripts and <paramref name="nonce"/>. Netjes
    /// sends it as written, in Development too, and warns once per policy. A nonce changes with every document, so
    /// policies are told apart by their text with the document's nonce, and any other, each written as one value
    /// (<see cref="CspChecks.WithoutNonces"/>), and once there have been <see cref="MaxCheckedPolicies"/> of them, a new
    /// one is not checked. Not for a command: the static export writes files, which go out under the static host's
    /// policy.
    /// </summary>
    private void WarnAboutThePolicy(HttpContext http, IReadOnlyList<string> scripts, string? nonce)
    {
        var policies = http.Response.Headers.ContentSecurityPolicy;
        if (context.Command is not null || StringValues.IsNullOrEmpty(policies))
        {
            return;
        }

        var key = CspChecks.WithoutNonces(policies.ToString(), nonce);
        if (_checkedPolicies.ContainsKey(key) || Volatile.Read(ref _checkedPolicyCount) >= MaxCheckedPolicies || !_checkedPolicies.TryAdd(key, true))
        {
            return;
        }

        Interlocked.Increment(ref _checkedPolicyCount);
        var document = new CspDocument(scripts, http.Request.Scheme, http.Request.Host.Value ?? "", nonce, assets.DevServerOrigin, offline.AnyOptedIn);
        foreach (var finding in CspChecks.Check(policies, document))
        {
            CspChecks.Warn(logger, finding);
        }
    }

    /// <summary>The policy with a <c>frame-ancestors</c> directive added, unless it has one of its own.</summary>
    private static string WithFrameAncestors(string policy, string sources)
    {
        if (HasFrameAncestors(policy))
        {
            return policy;
        }

        var rest = policy.TrimEnd(';', ' ', '\t').Trim();
        return rest.Length == 0 ? $"frame-ancestors {sources}" : $"{rest}; frame-ancestors {sources}";
    }

    private static bool HasFrameAncestors(string policy) =>
        CspDirectives.Policies(policy).Any(p => CspDirectives.Sources(p, "frame-ancestors") is not null);

    /// <summary>
    /// A stored copy would hand every visitor the same nonce, which anyone can read and reuse: the nonce stops
    /// protecting anything. So a page with a nonce is never stored, and the app hears about it once per page.
    /// </summary>
    private void KeepNonceOutOfTheOutputCache(HttpContext http)
    {
        if (http.Features.Get<IOutputCacheFeature>() is not { Context.EnableOutputCaching: true } outputCache)
        {
            return;
        }

        outputCache.Context.AllowCacheStorage = false;
        var page = http.GetEndpoint()?.DisplayName ?? http.Request.Path.Value ?? "";
        if (_warnedNonceCaching.TryAdd(page, true))
        {
            logger.LogWarning(
                "{Page} is output-cached, but its documents carry a CSP nonce (from NetjesOptions.ContentSecurityPolicy or " +
                "GetCspNonce()), which a stored copy would give every visitor, so it is rendered each time instead. " +
                "For cached pages, use a hash-based Content-Security-Policy instead of a nonce.",
                page);
        }
    }

    /// <summary>
    /// A page the output cache would store under a key the page rules did not make (an endpoint that is no page, such
    /// as a minimal API returning <c>Page.Render</c>, cached by <c>CacheOutput</c> or a base policy) could be served
    /// for a document request when it is a payload, or the other way round. It is rendered each time instead, and the
    /// app hears about it once per endpoint: <c>CachePage</c> keys such an endpoint by the page rules. Only about a 200,
    /// the one status ASP.NET Core's default policy stores: a not-found page was never going to be kept. A query string
    /// outside the page's <c>CacheQueryKeys</c> has no key of the page rules either, as the page asked, so it is rendered
    /// each time without a warning.
    /// </summary>
    private void KeepUnkeyedPagesOutOfTheOutputCache(HttpContext http, int status)
    {
        if (http.Features.Get<IOutputCacheFeature>() is not { Context: { EnableOutputCaching: true, AllowCacheStorage: true } } outputCache)
        {
            return;
        }

        if (CachePaths.LeavesQueryUncached(http))
        {
            outputCache.Context.AllowCacheStorage = false;
            return;
        }

        if (PageCachePolicy.Applied(http))
        {
            return;
        }

        outputCache.Context.AllowCacheStorage = false;
        var endpoint = http.GetEndpoint()?.DisplayName ?? http.Request.Path.Value ?? "";
        if (status != StatusCodes.Status200OK || !_warnedUnkeyedCaching.TryAdd(endpoint, true))
        {
            return;
        }

        if (PageCachePolicy.RanBeforeRouting(http))
        {
            logger.LogWarning(
                "{Endpoint} renders a page and is output-cached, but the output cache runs before routing (UseOutputCache() " +
                "is called before UseNetjes()), so no policy of the endpoint applies and nothing would keep its documents " +
                "and client payloads apart in the cache. The page is not stored and renders each time. Call " +
                "UseOutputCache() after UseNetjes().",
                endpoint);
            return;
        }

        logger.LogWarning(
            "{Endpoint} renders a page and is output-cached, but not with CachePage, so nothing would keep its documents " +
            "and client payloads apart in the cache. The page is not stored and renders each time. Cache the endpoint " +
            "with .CachePage(duration) instead.",
            endpoint);
    }

    /// <summary>
    /// Pages carry per-user data (shared props, antiforgery tokens), so no cache keeps them, as Next.js sends its
    /// dynamic pages: browsers show a kept page again on back and forward without revalidating it, <c>no-cache</c> or
    /// not, so after signing out Back would show the signed-out user's page. A visitor's page is no exception: its
    /// document stays when the client router signs the visitor in, and then shows their pages (ADR 0014). Pages that
    /// chose their own header keep theirs, and so do responses the output cache stores. A render of an output-cached
    /// page that is not stored (a signed-in user, an Authorization header, a nonce, a query string outside its
    /// <c>CacheQueryKeys</c>) is one visitor's page, so it gets
    /// the default too, and so does an output-cached page in the Development environment, which renders for every
    /// request and is never stored (ADR 0023): a browser that kept it would show it from before an edit on Back.
    /// </summary>
    private static void DefaultCacheControl(HttpContext http, int status)
    {
        if (http.Response.Headers.ContainsKey(HeaderNames.CacheControl)
            || (IsStoredByOutputCache(http, status) && !PageCachePolicy.RendersEachTimeInDevelopment(http)))
        {
            return;
        }

        http.Response.Headers.CacheControl = "no-store, private";
    }

    /// <summary>
    /// The endpoint is output-cached and this response will be stored: storage is still allowed, and it is what
    /// ASP.NET Core's default policy keeps (a 200 without cookies).
    /// </summary>
    private static bool IsStoredByOutputCache(HttpContext http, int status)
    {
        var metadata = http.GetEndpoint()?.Metadata;
        return (metadata?.GetMetadata<IOutputCachePolicy>() is not null || metadata?.GetMetadata<OutputCacheAttribute>() is not null)
            && http.Features.Get<IOutputCacheFeature>() is { Context: { EnableOutputCaching: true, AllowCacheStorage: true } }
            && status == StatusCodes.Status200OK
            && StringValues.IsNullOrEmpty(http.Response.Headers.SetCookie);
    }

    private static ImageConfigPayload ImagesFor(HttpContext http, NetjesImageOptions images)
    {
        var aspects = images.Aspects.Where(a => a is not null && Images.ImageTransforms.TryParseAspect(a, out _)).Distinct().ToArray();
        return new(
            UnderBasePath(http, images.Path),
            [.. images.Widths.Where(w => w > 0).Distinct().Order()],
            Images.ImageEndpoint.QualitiesOf(images),
            http.Request.PathBase.HasValue ? http.Request.PathBase.Value : null,
            aspects.Length > 0 ? aspects : null,
            http.RequestServices.GetRequiredService<Images.IImageProcessor>().Cuts);
    }

    /// <summary>
    /// Root-relative URLs (<c>/x</c>, not <c>//host</c> or absolute ones) moved under <c>UsePathBase</c>'s base path,
    /// like Next.js's <c>basePath</c>: the app writes paths as if mounted at the root.
    /// </summary>
    internal static string UnderBasePath(HttpContext http, string url)
    {
        if (!http.Request.PathBase.HasValue || !url.StartsWith('/') || url.StartsWith("//", StringComparison.Ordinal)
            || url.StartsWith("/\\", StringComparison.Ordinal))
        {
            return url;
        }

        // Already under the base (built with LinkGenerator or Url.Content("~/...")): not prefixed twice.
        var basePath = http.Request.PathBase.Value!;
        var alreadyThere = url == basePath || (url.StartsWith(basePath, StringComparison.OrdinalIgnoreCase) && url.Length > basePath.Length
            && url[basePath.Length] is '/' or '?' or '#');
        return alreadyThere ? url : basePath + url;
    }

    private static DocumentAssets UnderBasePath(HttpContext http, DocumentAssets assets) =>
        http.Request.PathBase.HasValue
            ? new DocumentAssets(
                [.. assets.Stylesheets.Select(url => UnderBasePath(http, url))],
                [.. assets.ModulePreloads.Select(url => UnderBasePath(http, url))],
                [.. assets.Scripts.Select(url => UnderBasePath(http, url))])
            : assets;

    private static List<QueryPayload>? QueriesFor(IReadOnlyList<PageQuery>? queries, long updatedAt) =>
        queries is { Count: > 0 } ? [.. queries.Select(q => new QueryPayload(q.Key, q.Data, updatedAt))] : null;

    /// <summary>
    /// The visitor's antiforgery token, or none: not for <c>CachePage</c> pages, and not in a response the output cache
    /// may store (under any policy), which would hand the visitor's token to everyone it serves. Pages without one fetch
    /// a token before a post.
    /// </summary>
    private static AntiforgeryPayload? AntiforgeryFor(HttpContext http)
    {
        if (http.GetEndpoint()?.Metadata.GetMetadata<OmitAntiforgeryTokenMetadata>() is not null
            || http.Features.Get<IOutputCacheFeature>() is { Context: { EnableOutputCaching: true, AllowCacheStorage: true } }
            || http.RequestServices.GetService<IAntiforgery>() is not { } antiforgery)
        {
            return null;
        }

        // GetTokens has no side effects. Only a first visit needs the cookie stored (ASP.NET Core then sends that one
        // response its own no-cache, no-store); later pages reuse the browser's cookie and set none.
        var tokens = antiforgery.GetTokens(http);
        if (tokens.CookieToken is not null)
        {
            tokens = antiforgery.GetAndStoreTokens(http);
        }

        return new AntiforgeryPayload(tokens.FormFieldName, tokens.HeaderName, tokens.RequestToken);
    }

    /// <summary>The route values of each slot page by name, from its own pattern (parameter names can differ from the page's).</summary>
    private static Dictionary<string, IReadOnlyDictionary<string, object?>>? SlotParamsFor(HttpContext http, RouteSegment segment, PageRoute route)
    {
        var below = UrlSegments(http).Skip(DepthOf(http, segment)).ToList();
        var result = new SortedDictionary<string, IReadOnlyDictionary<string, object?>>(StringComparer.Ordinal);
        foreach (var slot in segment.Slots.Keys)
        {
            if (segment.SlotPageFor(slot, route).Pattern is { } pattern && ParamsOrNull(SlotPattern.ParamsFor(PartsOf(pattern), below)) is { } values)
            {
                result[slot] = values;
            }
        }

        return result.Count > 0 ? new Dictionary<string, IReadOnlyDictionary<string, object?>>(result, StringComparer.Ordinal) : null;
    }

    private JsonObject? MountFolders() => FoldersOf(sources.Mounts?.Select(m => (m.Name, m.Mount.Prefix)));

    private JsonObject? PlacementFolders() => FoldersOf(Placed()?.Select(m => (m.Name, m.Placement.Prefix)));

    private static JsonObject? FoldersOf(IEnumerable<(string Name, MountPrefix Prefix)>? prefixes)
    {
        JsonObject? folders = null;
        foreach (var (name, prefix) in prefixes ?? [])
        {
            folders ??= [];
            if (prefix.Parameters.Count > 0 || prefix.Pattern != "/" + prefix.Folder)
            {
                folders[name] = prefix.Folder;
            }
        }

        return folders;
    }

    /// <summary>The mounted packages that have some of their pages at a second prefix; null when there are none.</summary>
    private IEnumerable<(string Name, PagePackagePlacement Placement)>? Placed() =>
        sources.Mounts?.Where(m => m.Mount.Placement is not null).Select(m => (m.Name, m.Mount.Placement!));

    /// <summary>
    /// Each mounted page package's URL for this request, by npm name, which its links in the browser go below: null for
    /// a prefix whose value the request has none for (or an empty one, <c>.</c> or <c>..</c>). Null when nothing is
    /// mounted, which leaves the payload as it was.
    /// </summary>
    private JsonObject? MountsFor(HttpContext http)
    {
        if (sources.Mounts is not { Count: > 0 } mounts)
        {
            return null;
        }

        var result = new JsonObject();
        foreach (var mounted in mounts)
        {
            result[mounted.Name] = UrlOf(mounted.Mount.Prefix, http);
        }

        return result;
    }

    /// <summary>
    /// The second prefix of each package that has one, by npm name: its URL as in <see cref="MountsFor"/>, and which of
    /// the package's paths are below it. The client sends each link of the package to the prefix that has it.
    /// </summary>
    private JsonObject? PlacementsFor(HttpContext http)
    {
        JsonObject? result = null;
        foreach (var (name, placement) in Placed() ?? [])
        {
            (result ??= [])[name] = new JsonObject
            {
                ["url"] = UrlOf(placement.Prefix, http),
                ["paths"] = new JsonArray([.. placement.Paths.Select(p => JsonValue.Create(p))]),
                ["except"] = new JsonArray([.. placement.Except.Select(p => JsonValue.Create(p))]),
            };
        }

        return result;
    }

    private static string? UrlOf(MountPrefix prefix, HttpContext http)
    {
        var url = prefix.Url(http.Request.RouteValues, out _);
        var unprefixed = http.Features.Get<UnprefixedLocaleFeature>() is not null
            ? http.RequestServices.GetRequiredService<IOptions<NetjesLocalizationOptions>>().Value.RouteParameter
            : null;
        // On a URL without the default locale, a mount below the locale is at its URL without it too.
        if (unprefixed is not null && url is not null && prefix.Parameters is [var first, ..]
            && string.Equals(first, unprefixed, StringComparison.OrdinalIgnoreCase)
            && prefix.Pattern.StartsWith("/[" + first + "]", StringComparison.OrdinalIgnoreCase))
        {
            var below = url.IndexOf('/', 1);
            url = below < 0 ? "/" : url[below..];
        }

        return url;
    }

    private async Task<JsonObject?> LocaleAlternatesForAsync(HttpContext http, string pattern)
    {
        var services = http.RequestServices;
        if (LocaleRouteValues.Options(services) is not { Alternates: true } options || routes.Current.Find(pattern) is not { } route)
        {
            return null;
        }

        var localeValues = new LocaleRouteValues(route, options);
        if (!localeValues.HasLocale || http.Request.RouteValues[options.RouteParameter] is not string)
        {
            return null;
        }

        var values = new RouteValueDictionary(http.Request.RouteValues);
        values.Remove(options.RouteParameter);
        var candidates = localeValues.Expand(values, row => LocaleRouteValues.PathFor(route, row, escapeLiterals: true));
        var export = context.Command is { Name: "export" };
        var entries = export
            ? services.GetRequiredService<ExportPlan>().InGroup(candidates.FirstOrDefault()?.Group)
            : await LocaleRouteValues.SelectPathsAsync([.. candidates], http, options, export: false);
        var alternates = LocaleRouteValues.Alternates(entries, options, export);
        return alternates.Count == 0
            ? null
            : new JsonObject(alternates.Select(link => KeyValuePair.Create<string, JsonNode?>(link.Key, JsonValue.Create(link.Value))));
    }

    private static IReadOnlyDictionary<string, object?>? ParamsOrNull(Dictionary<string, object?>? values) => values is { Count: > 0 } ? values : null;

    private static string[] PartsOf(string pattern) => pattern.Split('/', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// The request's path segments below the base path, as routing sees them (with the default locale in front of an
    /// unprefixed URL): ASP.NET Core has already decoded the path, so decoding again would give slots different values
    /// than the page (and could put a slash in a segment).
    /// </summary>
    private static string[] UrlSegments(HttpContext http) => (LocaleRouting.RoutedPath(http).Value ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// How many URL segments a layout's folder covers for this request, what <c>useSelectedLayoutSegment(s)</c> count
    /// from: a catch-all counts the segments it matched.
    /// </summary>
    private static int DepthOf(HttpContext http, RouteSegment segment) =>
        segment.Pattern.Split('/', StringSplitOptions.RemoveEmptyEntries).Sum(part =>
            part.StartsWith("[...", StringComparison.Ordinal) || part.StartsWith("[[...", StringComparison.Ordinal)
                ? (http.Request.RouteValues.TryGetValue(part.Trim('[', ']')[3..], out var raw) ? raw?.ToString() ?? "" : "")
                    .Split('/', StringSplitOptions.RemoveEmptyEntries).Length
                : 1);

    private static Dictionary<string, object?> ParamsFor(HttpContext http, PageRoute route)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var parameter in route.Parameters)
        {
            var value = http.Request.RouteValues.TryGetValue(parameter.Name, out var raw) ? raw?.ToString() : null;
            result[parameter.Name] = parameter.Kind == RouteParameterKind.Single
                ? value
                : (value ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries);
        }

        return result;
    }

    internal static string ExpectedFile(NetjesContext context, string pattern)
    {
        var path = pattern.Trim('/');
        return path is "" ? $"{context.AppDirectory}/page.tsx" : $"{context.AppDirectory}/{path}/page.tsx";
    }

    /// <summary>
    /// The files that would serve <paramref name="pattern"/>: below a page package's mount, the deepest, the package's file
    /// and the app's; elsewhere the app's.
    /// </summary>
    private string ExpectedFiles(string pattern) =>
        sources.Mounts
            .SelectMany(mounted => mounted.Mount.Prefixes, (mounted, prefix) => (Mounted: mounted, Prefix: prefix, Below: prefix.Below(pattern)))
            .Where(m => m.Below is not null && m.Mounted.Mount.PrefixOf(m.Below) == m.Prefix)
            .OrderByDescending(m => m.Prefix.Segments.Count)
            .FirstOrDefault() is ({ } mounted, { } prefix, { } below)
            ? $"{ExpectedFile(mounted, below)}, the page of '{mounted.Name}' mounted at {prefix}, or {ExpectedFile(context, pattern)}"
            : ExpectedFile(context, pattern);

    /// <summary>The page package's file for <paramref name="below"/>, a URL pattern below its mount: <c>@acme/help-center/app/contact/page.tsx</c>.</summary>
    internal static string ExpectedFile(MountedPackage mounted, string below)
    {
        var path = below.Trim('/');
        return path is "" ? $"{mounted.Name}/{mounted.Install.Pages}/page.tsx" : $"{mounted.Name}/{mounted.Install.Pages}/{path}/page.tsx";
    }
}

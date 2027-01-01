using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Netjes.Rendering;

namespace Netjes.Routing;

/// <summary>
/// A warning about the app's routes, logged at startup and listed by <c>netjes routes</c>. <see cref="Template"/> is
/// an <see cref="ILogger"/> message template; <see cref="Arguments"/> fill its holes in order.
/// </summary>
/// <param name="Kind">
/// <c>query-binding</c>: a loader parameter binds from the query string next to an unbound route parameter, or a
/// layout loader's, named after a route parameter of a page below the layout.
/// <c>overlap</c>: two pages match the same URLs and route precedence picks one.
/// <c>ambiguous-endpoint</c>: an endpoint of the app ranks the same as a page or a page action for URLs both match, so
/// ASP.NET Core answers those requests with 500.
/// <c>form-input</c>: an action binds a <c>[FromForm]</c> positional record with a field a browser leaves out of a post.
/// <c>package-shell</c>: a page package that draws its own shell renders inside the app's root layout, and the app has no
/// route group layout below it for its own chrome.
/// <c>package-unmounted</c>: in production, the client build holds a page package that the app does not mount.
/// <c>package-nonce</c>: a page package's pages stream, and <c>NetjesOptions.ContentSecurityPolicy</c> refuses inline
/// scripts and has no nonce.
/// <c>metadata-file</c>: a file named like a metadata file (an icon or a web app manifest) in a folder below the app
/// directory's root, or in a page package, where it is neither served nor linked.
/// </param>
/// <param name="Files">
/// The files the warning is about: the loader's page or layout, the winning page and the other, the page an endpoint ties
/// with, a page action's page (none for a server action), or the app's root layout around a page package.
/// </param>
internal sealed partial record RouteWarning(string Kind, IReadOnlyList<string> Files, string Template, object?[] Arguments)
{
    public string Message
    {
        get
        {
            var index = 0;
            // {{ and }} are a brace, as in every message template.
            return HoleRegex().Replace(Template, hole => hole.Value switch
            {
                "{{" => "{",
                "}}" => "}",
                _ => Convert.ToString(Arguments[index++], System.Globalization.CultureInfo.InvariantCulture) ?? "",
            });
        }
    }

    [GeneratedRegex(@"\{\{|\}\}|\{[A-Za-z]+\}")]
    private static partial Regex HoleRegex();
}

/// <summary>
/// Checks what the matcher and minimal API binding would do quietly: a loader parameter that binds from the query
/// string while a route parameter of its pattern goes unbound, a layout loader parameter that binds from the query
/// string though a page below has a route parameter of its name, two pages that match the same URLs, where route
/// precedence picks one, an endpoint of the app that ties with a page, which fails each request both match, an
/// action's form input that form binding refuses when a checkbox is left unchecked, and page packages mounted where they
/// likely render wrong: inside the app's chrome, unmounted in a build, or streaming under a policy without a nonce.
/// </summary>
internal sealed class RouteDiagnostics(IServiceProvider services, ILogger<RouteDiagnostics> logger)
{
    // {Parameters} and {RouteParameters} are lists of quoted names: 'sort', 'page' and 'q'.
    private const string QueryBinding =
        "The loader of {File} binds {Parameters} from the query string, and route parameter '{RouteParameter}' of {Pattern} is bound by no parameter. " +
        "Name a C# parameter after the route parameter (or use [FromRoute]) to bind the route value, or use [FromQuery] where the query string is meant.";

    private const string QueryBindingRoutes =
        "The loader of {File} binds {Parameters} from the query string, and route parameters {RouteParameters} of {Pattern} are bound by no parameter. " +
        "Name C# parameters after the route parameters (or use [FromRoute]) to bind the route values, or use [FromQuery] where the query string is meant.";

    private const string QueryBindingNearName =
        "The loader of {File} binds '{Parameter}' from the query string, not route parameter '{RouteParameter}' of {Pattern}, which no parameter binds. " +
        "Rename the C# parameter to match the route parameter to bind the route value, or mark it [FromQuery] if the query string is meant.";

    private const string QueryBindingArray =
        "The loader of {File} binds the array '{Parameter}' from the query string, not route parameter '{RouteParameter}' of {Pattern}: route values bind to single values. " +
        "Take a string to bind the route value (a catch-all's segments joined by '/'), or mark it [FromQuery] if the query string is meant.";

    private const string QueryBindingBelow =
        "The loader of {File} binds '{Parameter}' from the query string, not route parameter '{RouteParameter}' of {Pattern} below it: a layout loader binds only the route values of its own URL, {Segment}. " +
        "Read the route value in the page's loader, or mark the parameter [FromQuery] if the query string is meant.";

    private const string Overlap =
        "{Winner} wins over {Loser} for URLs like {Url}: both match them, and ASP.NET Core's route precedence decides. " +
        "Rename or move one of the pages if the other should get them.";

    // {Endpoint} is the endpoint's HTTP methods and route; {Page} is "the page app/x/page.tsx" or "the action of app/x/page.tsx".
    private const string AmbiguousEndpoint =
        "{Endpoint} and {Page} both match URLs like {Url} with the same order and route precedence, so ASP.NET Core cannot choose between them and answers those requests with 500 (AmbiguousMatchException). " +
        "Give the endpoint .WithOrder(-1) if it should answer them, or change its route.";

    // {Fields} is a list of quoted constructor parameter names: 'Pinned' and 'Tags'.
    private const string FormInput =
        "{Action} binds {Type} from the form through its constructor, and form binding refuses a post without one of the constructor's fields with 400. " +
        "A browser leaves out {Fields} when nothing is checked or chosen. Give the type init properties instead, which a missing field leaves at its default.";

    // {GroupLayout} is a route group layout below the app's root, such as app/(site)/layout.tsx.
    private const string PackageShell =
        "'{Package}' draws its own shell, and its pages at {Pattern} render inside {Layout}, the app's root layout, which wraps every page. " +
        "Keep {Layout} to what every page needs, such as providers, and move the app's header and footer into a route group's layout, such as {GroupLayout}, with the app's own pages in that group.";

    private const string PackageUnmounted =
        "'{Package}' is in the client build, from netjes({{ packages }}) in vite.config.ts, but the app does not mount it: its pages ship in dist/client, and no URL serves them. " +
        "Mount it with app.MapPagePackage before app.MapPages(), or take it out of netjes({{ packages }}) and build again.";

    private const string PackageNonce =
        "The pages of '{Package}' at {Pattern} stream, and NetjesOptions.ContentSecurityPolicy has no {{nonce}}: no hash covers the scripts that deliver Page.Defer values and reveal Suspense boundaries, so browsers refuse them and those pages do not finish loading. " +
        "Use a nonce: 'nonce-{{nonce}}' in the policy's script-src.";

    // {Root} is the app directory with a slash: app/.
    private const string NestedMetadataFile =
        "{File} is named like a metadata file, but metadata files are read only at the root of {Root}: it is neither served nor linked. " +
        "Move it to {Target} to link it from every page, or rename it.";

    private const string SlotSocialImage =
        "{File} is in a parallel route slot, so it is neither served nor linked. Move it to the route folder outside the slot.";

    private const string PackageMetadataFile =
        "'{Package}' has {File}, named like a metadata file: an app's icons and web app manifest are its own, so a page package's are neither served nor linked. " +
        "Leave it out of the package; the app adds its own at the root of its app directory.";

    private const string PackageSocialImage =
        "'{Package}' has {File}, a social image file: these files are the app's own, so a page package's are neither served nor linked.";

    /// <summary>Every warning for the current routes; never throws (a failing check is logged and skipped).</summary>
    public IReadOnlyList<RouteWarning> Check()
    {
        try
        {
            var table = services.GetRequiredService<IRouteTableProvider>().Current;
            var sources = services.GetRequiredService<RouteSources>();
            var context = services.GetRequiredService<NetjesContext>();
            var all = services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
            var endpoints = PageEndpoints(all);
            var layouts = LayoutBindings();
            var boundBySegment = layouts.ToDictionary(
                l => l.Loader.Segment.Id,
                l => LoaderBinding.RouteParametersBound(l.Parameters, l.Loader.Segment.Parameters).ToList(),
                StringComparer.Ordinal);
            return
            [
                .. PageLoaderWarnings(table, sources, endpoints, boundBySegment),
                .. LayoutLoaderWarnings(table, sources, layouts, boundBySegment),
                .. OverlapWarnings(table, sources, endpoints),
                .. EndpointTieWarnings(table, all),
                .. FormInputWarnings(table, all),
                .. PackageShellWarnings(table, sources),
                .. PackageUnmountedWarnings(sources, context),
                .. PackageNonceWarnings(sources, context.Options.ContentSecurityPolicy),
                .. MetadataFileWarnings(sources, context),
            ];
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Netjes could not check the routes: {Message}", ex.Message);
            return [];
        }
    }

    /// <summary>
    /// Under <see cref="NetjesLocalizationOptions.PrefixDefaultLocale"/> false, the pages outside the locale parameter
    /// whose URLs have the shape of a localized page's URL without its locale, each with that localized page:
    /// <c>app/about/page.tsx</c> and <c>app/[lang]/about/page.tsx</c>, or <c>app/[id]/page.tsx</c> and
    /// <c>app/[lang]/[slug]/page.tsx</c>. Routing gives those URLs to the page outside, so the default culture's page
    /// would never answer them. Shapes are compared as routing matches: literals in any case, and any parameter's name.
    /// </summary>
    public static IEnumerable<(PageRoute Page, PageRoute Localized)> UnprefixedCollisions(RouteTable table, string parameter)
    {
        var localeSegment = "[" + parameter + "]";
        var outside = new Dictionary<string, PageRoute>(StringComparer.Ordinal);
        var localized = new List<(string Shape, PageRoute Page)>();
        foreach (var page in table.Pages)
        {
            var parts = page.Pattern.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts is [var first, ..] && string.Equals(first, localeSegment, StringComparison.OrdinalIgnoreCase))
            {
                localized.Add((Shape(parts.Skip(1)), page));
            }
            else
            {
                outside.TryAdd(Shape(parts), page);
            }
        }

        foreach (var (shape, page) in localized)
        {
            if (outside.TryGetValue(shape, out var other))
            {
                yield return (other, page);
            }
        }

        static string Shape(IEnumerable<string> parts) => "/" + string.Join('/', parts.Select(part =>
            part.StartsWith("[[...", StringComparison.Ordinal) ? "[[...]]"
            : part.StartsWith("[...", StringComparison.Ordinal) ? "[...]"
            : part.StartsWith('[') ? "[]"
            : part.ToLowerInvariant()));
    }

    // The template is one of the constants above, so log sinks keep the file, parameter and pattern as fields.
    public void Log(RouteWarning warning) => logger.LogWarning(warning.Template, warning.Arguments);

    /// <summary>The endpoint that answers GET for each page, by pattern: its loader's, or the file data source's.</summary>
    private static Dictionary<string, RouteEndpoint> PageEndpoints(IEnumerable<RouteEndpoint> endpoints)
    {
        var pages = new Dictionary<string, RouteEndpoint>(StringComparer.Ordinal);
        foreach (var endpoint in endpoints)
        {
            // The not-found fallback has no pattern.
            if (endpoint.Metadata.GetMetadata<PageEndpointMetadata>() is { Pattern: { } pattern }
                && (endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains(HttpMethods.Get) ?? false))
            {
                pages.TryAdd(pattern, endpoint);
            }
        }

        return pages;
    }

    /// <param name="boundBySegment">The route parameters each layout loader binds, by segment: bound for every page below.</param>
    private static IEnumerable<RouteWarning> PageLoaderWarnings(
        RouteTable table, RouteSources sources, Dictionary<string, RouteEndpoint> endpoints, Dictionary<string, List<string>> boundBySegment)
    {
        foreach (var page in table.Pages)
        {
            if (endpoints.GetValueOrDefault(page.Pattern) is not { } endpoint || endpoint.Metadata.GetMetadata<MethodInfo>() is null)
            {
                continue;
            }

            // A page mapped in a route group (app.MapGroup("/{tenant}")) has the group's route parameters too, and its
            // URL is named as mapped, with the group's prefix.
            var routeParameters = endpoint.RoutePattern.Parameters.Select(p => p.Name).ToList();
            var url = endpoint.RoutePattern.RawText is { } mapped && mapped != page.Template ? mapped : page.Pattern;
            var boundAbove = page.Segments.SelectMany(s => boundBySegment.GetValueOrDefault(s.Id) ?? [])
                .Concat(PrefixParameters(sources.PackageOf(page)));
            foreach (var warning in QueryBindings(page.File, url, endpoint.Metadata.GetMetadata<MethodInfo>()!,
                         endpoint.Metadata.OfType<IParameterBindingMetadata>(), routeParameters, boundAbove))
            {
                yield return warning;
            }
        }
    }

    /// <summary>A layout loader with the binding minimal APIs infer for it.</summary>
    private sealed record LayoutBinding(LayoutLoader Loader, MethodInfo Method, IReadOnlyList<IParameterBindingMetadata> Parameters);

    /// <summary>Each layout loader with the binding minimal APIs infer for it.</summary>
    private List<LayoutBinding> LayoutBindings()
    {
        var layouts = new List<LayoutBinding>();
        foreach (var loader in services.GetRequiredService<LayoutLoaderRegistry>().All)
        {
            try
            {
                var (method, parameters) = loader.InferParameterBindings();
                layouts.Add(new LayoutBinding(loader, method, parameters));
            }
            catch (Exception ex)
            {
                // MapLayoutLoader refuses a loader whose binding minimal APIs refuse; a check never stops the app.
                logger.LogDebug(ex, "Skipped the route check of the layout loader for {Segment}", loader.Segment.Id);
            }
        }

        return layouts;
    }

    private static IEnumerable<RouteWarning> LayoutLoaderWarnings(
        RouteTable table, RouteSources sources, List<LayoutBinding> layouts, Dictionary<string, List<string>> boundBySegment)
    {
        // A page package's layout under two prefixes has one loader, with the same parameters to warn about at each.
        foreach (var (loader, method, parameters) in layouts.DistinctBy(l => l.Loader.Segment.Layout))
        {
            var segment = loader.Segment;
            // A query parameter named after a route parameter below is meant for it, and for none of the layout's own.
            var meantForBelow = BindingsMeantForBelow(table, segment, method, parameters);
            foreach (var (parameter, route, pattern) in meantForBelow)
            {
                yield return new RouteWarning("query-binding", [segment.Layout!], QueryBindingBelow,
                    [segment.Layout!, parameter.Name, route, pattern, segment.Pattern]);
            }

            // Segments are folders (app/[team]/[project]), so the ones above are the prefixes ending at a slash.
            var boundAbove = boundBySegment.Where(s => segment.Folder.StartsWith(RouteTable.FolderOf(s.Key) + "/", StringComparison.Ordinal)).SelectMany(s => s.Value)
                .Concat(PrefixParameters(sources.OwnerOf(segment.Layout)));
            var others = parameters.Except(meantForBelow.Select(m => m.Parameter));
            foreach (var warning in QueryBindings(segment.Layout!, segment.Pattern, method, others, segment.Parameters, boundAbove))
            {
                yield return warning;
            }
        }
    }

    /// <summary>
    /// The layout loader's parameters that bind from the query string under the name, in any case, of a route parameter
    /// that a page below the layout has and the layout's URL does not, with that page's pattern (the first in order).
    /// </summary>
    private static List<(IParameterBindingMetadata Parameter, string Route, string Pattern)> BindingsMeantForBelow(
        RouteTable table, RouteSegment segment, MethodInfo loader, IReadOnlyList<IParameterBindingMetadata> parameters)
    {
        var below = new Dictionary<string, (string Route, string Pattern)>(StringComparer.OrdinalIgnoreCase);
        foreach (var page in table.Pages.Where(p => p.Segments.Any(s => s.Layout == segment.Layout)))
        {
            foreach (var route in page.Parameters.Where(r => !segment.Parameters.Contains(r.Name, StringComparer.OrdinalIgnoreCase)))
            {
                below.TryAdd(route.Name, (route.Name, page.Pattern));
            }
        }

        // [AsParameters] members are left out, as in the other warnings.
        return
        [
            .. parameters
                .Where(p => p.ParameterInfo.Member.Equals(loader) && LoaderBinding.SourceOf(p, segment.Parameters).Query)
                .Select(p => (Parameter: p, Below: below.GetValueOrDefault(p.Name)))
                .Where(b => b.Below.Route is not null)
                .Select(b => (b.Parameter, b.Below.Route, b.Below.Pattern)),
        ];
    }

    /// <summary>
    /// The parameters of the prefix a page package is mounted at, which its loaders need not bind: the package is written
    /// before anyone picks its prefix, so a value there is the app's to read. None for the app's own loaders.
    /// </summary>
    private static IReadOnlyList<string> PrefixParameters(MountedPackage? package) => [.. package?.Mount.Prefixes.SelectMany(prefix => prefix.Parameters) ?? []];

    /// <summary>
    /// Loader parameters that bind from the query string while a route parameter of the pattern is bound by none, nor
    /// by a layout loader above (<paramref name="boundAbove"/>). When some of them have a near name of such a route
    /// parameter (a case-only difference, or two edits or fewer), only those are named: the others are ordinary query
    /// parameters.
    /// </summary>
    private static IEnumerable<RouteWarning> QueryBindings(
        string file,
        string pattern,
        MethodInfo loader,
        IEnumerable<IParameterBindingMetadata> parameters,
        IReadOnlyList<string> routeParameters,
        IEnumerable<string> boundAbove)
    {
        var bindings = parameters.Select(p => (Parameter: p, Source: LoaderBinding.SourceOf(p, routeParameters))).ToList();
        var bound = bindings.Where(b => b.Source.Route is not null).Select(b => b.Source.Route!)
            .Concat(boundAbove)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unbound = routeParameters.Where(r => !bound.Contains(r)).ToList();
        // [AsParameters] members bind routes like parameters, but are left out of the warnings.
        var query = bindings.Where(b => b.Source.Query && b.Parameter.ParameterInfo.Member.Equals(loader)).Select(b => b.Parameter).ToList();
        if (unbound.Count == 0 || query.Count == 0)
        {
            yield break;
        }

        var near = query
            .Select(p => (Parameter: p, Route: unbound.MinBy(r => Distance(p.Name, r))!))
            .Where(n => Distance(n.Parameter.Name, n.Route) <= 2)
            .ToList();
        if (near.Count == 0)
        {
            // Any of them could be the one meant for the route: one warning names them all.
            var names = Quoted(query.Select(p => p.Name));
            yield return unbound.Count == 1
                ? new RouteWarning("query-binding", [file], QueryBinding, [file, names, unbound[0], pattern])
                : new RouteWarning("query-binding", [file], QueryBindingRoutes, [file, names, Quoted(unbound), pattern]);
            yield break;
        }

        foreach (var (parameter, route) in near)
        {
            var template = string.Equals(parameter.Name, route, StringComparison.OrdinalIgnoreCase) ? QueryBindingArray : QueryBindingNearName;
            yield return new RouteWarning("query-binding", [file], template, [file, parameter.Name, route, pattern]);
        }
    }

    /// <summary>
    /// Pairs of pages that can match the same URL, except where one is the other with literals for some of its
    /// parameters (<c>/blog/new</c> next to <c>/blog/[slug]</c>): the literal winning is the convention, as in Next.js.
    /// That holds within one source only. Between the app and a page package, or two packages, neither wrote the
    /// exception: a package update that adds <c>settings/page.tsx</c> would take <c>/help/settings</c> from the app's
    /// <c>app/help/[section]/page.tsx</c> without a word. An app page that replaces a package's (<c>.Override()</c>) counts
    /// as the package's. The winner is the endpoint the matcher prefers: lower order, then lower route precedence.
    /// </summary>
    private static IEnumerable<RouteWarning> OverlapWarnings(RouteTable table, RouteSources sources, Dictionary<string, RouteEndpoint> endpoints)
    {
        var pages = table.Pages.Select(page =>
        {
            var endpoint = endpoints.GetValueOrDefault(page.Pattern);
            var rank = (endpoint?.Order ?? 0, (endpoint?.RoutePattern ?? RoutePatternFactory.Parse(page.Template)).InboundPrecedence);
            return (page.File, Url: UrlPattern.Parse(page.Pattern), Rank: rank, Source: sources.PackageOf(page)?.Name ?? PageSource.AppName);
        }).ToList();

        for (var i = 0; i < pages.Count; i++)
        {
            for (var j = i + 1; j < pages.Count; j++)
            {
                if (!UrlSegment.Overlap(pages[i].Url, pages[j].Url))
                {
                    continue;
                }

                var (winner, loser) = pages[i].Rank.CompareTo(pages[j].Rank) <= 0 ? (pages[i], pages[j]) : (pages[j], pages[i]);
                if (winner.Source == loser.Source && UrlSegment.IsLiteralException(winner.Url, loser.Url))
                {
                    continue;
                }

                yield return new RouteWarning("overlap", [winner.File, loser.File], Overlap,
                    [winner.File, loser.File, UrlSegment.Format(UrlSegment.Intersection(winner.Url.Segments, loser.Url.Segments))]);
            }
        }
    }

    /// <summary>
    /// Endpoints of the app that tie with a page or a page action, which ASP.NET Core finds only on a request that
    /// matches both. It ranks the endpoints a URL matches by order, then route precedence, then its matcher policies in
    /// turn (an endpoint with HTTP methods ahead of one without, then one with hosts, then one with accepted content
    /// types), and a request that the two first in rank both fit fails with an AmbiguousMatchException, a 500. Every
    /// endpoint without the page marker is compared with the pages (the not-found fallback and the server actions carry it
    /// without a pattern), Netjes's own included: the locale redirect ties with <c>app/page.tsx</c>. One that names no
    /// HTTP method ranks after the pages, and has no method in common with them. Endpoints the matcher skips
    /// (<see cref="ISuppressMatchingMetadata"/>) are left out.
    /// </summary>
    private static IEnumerable<RouteWarning> EndpointTieWarnings(RouteTable table, IEnumerable<RouteEndpoint> endpoints)
    {
        var matched = endpoints.Where(e => e.Metadata.GetMetadata<ISuppressMatchingMetadata>()?.SuppressMatching != true).ToList();
        var others = matched.Where(e => e.Metadata.GetMetadata<PageEndpointMetadata>() is null).ToList();
        foreach (var (page, endpoint) in PageAndActionEndpoints(table, matched))
        {
            var name = endpoint.Metadata.GetMetadata<PageActionMetadata>() is null ? $"the page {page.File}" : $"the action of {page.File}";
            // A page mapped in a route group (app.MapGroup("/{tenant}")) is named as mapped, with the group's prefix.
            var url = endpoint.RoutePattern.RawText is { } mapped && mapped != page.Template ? mapped : page.Pattern;
            foreach (var other in others.Where(o => Tie(o, endpoint)))
            {
                yield return new RouteWarning("ambiguous-endpoint", [page.File], AmbiguousEndpoint,
                    [$"{string.Join(", ", Methods(other))} {other.RoutePattern.RawText}", name, url]);
            }
        }
    }

    /// <summary>
    /// The endpoints of the route table's pages, with each one's page: the endpoint that answers GET and HEAD (its
    /// loader's, or the file data source's) and, when one is mapped, the page action's.
    /// </summary>
    private static IEnumerable<(PageRoute Page, RouteEndpoint Endpoint)> PageAndActionEndpoints(RouteTable table, IEnumerable<RouteEndpoint> endpoints)
    {
        foreach (var endpoint in endpoints)
        {
            if (endpoint.Metadata.GetMetadata<PageEndpointMetadata>() is { Pattern: { } pattern } && table.Find(pattern) is { } page)
            {
                yield return (page, endpoint);
            }
        }
    }

    private static IReadOnlyList<string> Methods(RouteEndpoint endpoint) => endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [];

    /// <summary>
    /// Whether a request can match both endpoints with neither ranked ahead: an HTTP method in common, the same order and
    /// route precedence, the same literals, a host in common or none on either, and accepted content types listed by both
    /// or by neither. One route precedence means one number of segments and one kind of segment at each position: a
    /// literal, a parameter or a catch-all, each with or without a constraint. Constraints are not compared. A page's own
    /// are a catch-all's <c>minlength(1)</c>, which shares URLs with any constraint of the endpoint there but one that
    /// allows only an empty value, and those of a route group's prefix, which can share none: the endpoint's
    /// <c>{org:alpha}</c> next to a page under <c>/{tenant:int}</c> is a tie no request meets.
    /// </summary>
    private static bool Tie(RouteEndpoint a, RouteEndpoint b) =>
        Methods(a).Intersect(Methods(b), StringComparer.OrdinalIgnoreCase).Any()
        && a.Order == b.Order
        && a.RoutePattern.InboundPrecedence == b.RoutePattern.InboundPrecedence
        && Netjes.Rendering.CatchAllImagePrecedence.Compare(a, b) == 0
        && SameLiterals(a.RoutePattern, b.RoutePattern)
        && Meet(a.Metadata.GetMetadata<IHostMetadata>()?.Hosts, b.Metadata.GetMetadata<IHostMetadata>()?.Hosts)
        && ListsContentTypes(a) == ListsContentTypes(b);

    /// <summary>
    /// Whether the endpoint lists the content types it accepts. Two that both do tie for a request without a Content-Type,
    /// whatever they list: when no endpoint for the URL takes every content type, the matcher keeps them all for such a
    /// request, and it ranks endpoints only by whether they list content types. A request with a type both accept reaches
    /// both as well.
    /// </summary>
    private static bool ListsContentTypes(RouteEndpoint endpoint) => endpoint.Metadata.GetMetadata<IAcceptsMetadata>()?.ContentTypes is { Count: > 0 };

    /// <summary>Whether two patterns of one route precedence have the same literal wherever both have one, in any case, as the matcher compares them.</summary>
    private static bool SameLiterals(RoutePattern a, RoutePattern b) =>
        a.PathSegments.Zip(b.PathSegments).All(s =>
            Literal(a, s.First) is not { } x || Literal(b, s.Second) is not { } y || string.Equals(x, y, StringComparison.OrdinalIgnoreCase));

    /// <summary>The segment's literal; a parameter with a required value, as MVC gives a controller action's route, is matched as that value.</summary>
    private static string? Literal(RoutePattern pattern, RoutePatternPathSegment segment) => segment.Parts switch
    {
        [RoutePatternLiteralPart literal] => literal.Content,
        [RoutePatternParameterPart parameter] when pattern.RequiredValues.TryGetValue(parameter.Name, out var value)
            && Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) is { Length: > 0 } text => text,
        _ => null,
    };

    /// <summary>
    /// Whether two endpoints' hosts let a request through to both: neither lists any, or they list one in common, as
    /// written. The host policy keeps two hosts that differ only in case apart, though it matches a request's host in any
    /// case, and sends each request to one of them. Wildcards and ports are compared as written too.
    /// </summary>
    private static bool Meet(IReadOnlyList<string>? a, IReadOnlyList<string>? b) =>
        a is { Count: > 0 } && b is { Count: > 0 } ? a.Intersect(b, StringComparer.Ordinal).Any() : a is null or [] && b is null or [];

    /// <summary>
    /// Server actions and page actions that bind a <c>[FromForm]</c> positional record (a class or record built through
    /// its only constructor) whose constructor takes a field a browser leaves out of a post: a checkbox (<c>bool</c>) left
    /// unchecked, or a list with nothing checked or chosen. Form binding refuses such a post (400) before the action runs.
    /// Text fields are not named: a browser posts them even when empty.
    /// </summary>
    private static IEnumerable<RouteWarning> FormInputWarnings(RouteTable table, IEnumerable<RouteEndpoint> endpoints)
    {
        foreach (var endpoint in endpoints)
        {
            if (endpoint.Metadata.GetMetadata<MethodInfo>() is not { } method)
            {
                continue;
            }

            string action;
            string[] files;
            if (endpoint.Metadata.GetMetadata<ServerActionMetadata>() is { } server)
            {
                (action, files) = ($"The server action '{server.Name}'", []);
            }
            else if (endpoint.Metadata.GetMetadata<PageEndpointMetadata>() is { Pattern: { } pattern }
                     && (endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains(HttpMethods.Post) ?? false)
                     && table.Find(pattern) is { } page)
            {
                (action, files) = ($"The action of {page.File}", [page.File]);
            }
            else
            {
                continue;
            }

            foreach (var parameter in method.GetParameters().Where(EmptyFormInputs.IsFormObject))
            {
                var type = parameter.ParameterType;
                if (type.GetConstructor(Type.EmptyTypes) is not null || type.GetConstructors() is not [var constructor])
                {
                    continue;
                }

                var fields = constructor.GetParameters().Where(p => LeftOutWhenEmpty(p.ParameterType)).Select(p => p.Name!).ToList();
                if (fields.Count > 0)
                {
                    yield return new RouteWarning("form-input", files, FormInput, [action, type.Name, Quoted(fields)]);
                }
            }
        }
    }

    /// <summary>
    /// Page packages that draw their own shell, mounted in an app whose root layout, which wraps every page, is its own
    /// and has no route group layout directly below it (<c>app/(site)/layout.tsx</c>), where an app keeps its chrome so
    /// that the package's pages render outside it. What a layout draws is not known; the folders say how it is likely
    /// split.
    /// </summary>
    private static IEnumerable<RouteWarning> PackageShellWarnings(RouteTable table, RouteSources sources)
    {
        var shells = sources.Mounts.Where(m => m.Mount.Package.DrawsItsOwnShell).ToList();
        if (shells.Count == 0 || table.RootLayouts.FirstOrDefault(l => sources.OwnerOf(l) is null) is not { } layout)
        {
            yield break;
        }

        var root = sources.AppDirectory;
        var grouped = table.Pages.SelectMany(p => p.Segments).Any(s =>
            s.Layout is not null
            && sources.OwnerOf(s.Layout) is null
            && s.Id.StartsWith(root + "/(", StringComparison.Ordinal)
            && s.Id.EndsWith(')')
            && !s.Id[(root.Length + 1)..].Contains('/'));
        if (grouped)
        {
            yield break;
        }

        foreach (var shell in shells)
        {
            yield return new RouteWarning("package-shell", [layout], PackageShell,
                [shell.Name, shell.Mount.Pattern, layout, layout, $"{root}/(site)/layout.tsx"]);
        }
    }

    /// <summary>
    /// Page packages in the client build's record that the app does not mount, in production, where the route table comes
    /// from that build. Development and the commands read <c>node_modules</c> and no build.
    /// </summary>
    private IEnumerable<RouteWarning> PackageUnmountedWarnings(RouteSources sources, NetjesContext context) =>
        context.ScansPageFiles
            ? []
            : (services.GetRequiredService<ViteManifestProvider>().Record?.Packages ?? [])
                .Where(p => sources.Find(p.Name) is null)
                .Select(p => new RouteWarning("package-unmounted", [], PackageUnmounted, [p.Name]));

    /// <summary>
    /// Page packages whose pages stream, under a policy of Netjes's own that has no <c>{nonce}</c> and refuses inline
    /// scripts, as a hash-based policy does: it blocks what streams after the shell. A policy the app sends itself is not
    /// seen, and no policy, or one that allows inline scripts or leaves scripts alone, blocks nothing.
    /// </summary>
    private static IEnumerable<RouteWarning> PackageNonceWarnings(RouteSources sources, string? policy) =>
        policy is null || policy.Contains("{nonce}", StringComparison.Ordinal) || !CspChecks.RefusesInlineScripts(policy)
            ? []
            : sources.Mounts.Where(m => m.Mount.Package.RequiresNonce)
                .Select(m => new RouteWarning("package-nonce", [], PackageNonce, [m.Name, m.Mount.Pattern]));

    /// <summary>
    /// Files named like a metadata file (<see cref="MetadataFiles"/>) that are not at the root of the app directory: in a
    /// folder below it, or in a mounted page package. Read from the files, so in development and the commands only.
    /// </summary>
    private static IEnumerable<RouteWarning> MetadataFileWarnings(RouteSources sources, NetjesContext context)
    {
        if (!context.ScansPageFiles)
        {
            yield break;
        }

        var root = sources.AppDirectory;
        var appRoot = MetadataFiles.AppRoot(context);
        foreach (var file in NamedLikeMetadataFiles(appRoot).Where(f => f.Contains('/')))
        {
            var name = file[(file.LastIndexOf('/') + 1)..];
            if (MetadataFiles.IsName(name))
            {
                yield return new RouteWarning("metadata-file", [$"{root}/{file}"], NestedMetadataFile,
                    [$"{root}/{file}", $"{root}/", $"{root}/{name}"]);
            }
            else if (file.Split('/')[..^1].Any(folder => folder.StartsWith('@')))
            {
                yield return new RouteWarning("metadata-file", [$"{root}/{file}"], SlotSocialImage, [$"{root}/{file}"]);
            }
        }

        foreach (var mounted in sources.Mounts)
        {
            if (mounted.Install.Root is not { } packageRoot)
            {
                continue;
            }

            foreach (var file in NamedLikeMetadataFiles(Path.Combine(packageRoot, mounted.Install.Pages)))
            {
                var id = $"{mounted.Name}/{mounted.Install.Pages}/{file}";
                yield return new RouteWarning("metadata-file", [id],
                    MetadataFiles.IsName(file[(file.LastIndexOf('/') + 1)..]) ? PackageMetadataFile : PackageSocialImage,
                    [mounted.Name, id]);
            }
        }
    }

    /// <summary>The files below <paramref name="directory"/> named like a metadata file, by their paths in it with '/'.</summary>
    private static IEnumerable<string> NamedLikeMetadataFiles(string directory) =>
        Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                .Where(f => MetadataFiles.IsName(Path.GetFileName(f)) || SocialImageFiles.IsImageName(Path.GetFileName(f)))
                .Select(f => Path.GetRelativePath(directory, f).Replace(Path.DirectorySeparatorChar, '/'))
                .Where(f => !f.Split('/').Contains("node_modules"))
                .Order(StringComparer.Ordinal)
            : [];

    /// <summary>A checkbox's <c>bool</c>, or a list (an array, or any <c>IEnumerable&lt;T&gt;</c> but a string).</summary>
    private static bool LeftOutWhenEmpty(Type type) =>
        (Nullable.GetUnderlyingType(type) ?? type) == typeof(bool)
        || (type != typeof(string) && (type.IsArray || type.GetInterfaces().Append(type)
            .Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))));

    /// <summary>'a', 'a' and 'b', or 'a', 'b' and 'c'.</summary>
    private static string Quoted(IEnumerable<string> names)
    {
        var quoted = names.Select(n => $"'{n}'").ToList();
        return quoted.Count == 1 ? quoted[0] : $"{string.Join(", ", quoted[..^1])} and {quoted[^1]}";
    }

    /// <summary>Levenshtein distance, ignoring case: route values match parameter names in any case.</summary>
    private static int Distance(string a, string b)
    {
        a = a.ToLowerInvariant();
        b = b.ToLowerInvariant();
        var previous = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var current = new int[b.Length + 1];
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                current[j] = Math.Min(Math.Min(current[j - 1], previous[j]) + 1, previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            }

            previous = current;
        }

        return previous[b.Length];
    }
}

/// <summary>One segment of a page pattern in file syntax: a literal, <c>[x]</c>, <c>[...x]</c> or <c>[[...x]]</c>.</summary>
/// <param name="Text">The literal, or the parameter's name.</param>
internal readonly record struct UrlSegment(UrlSegmentKind Kind, string Text)
{
    public bool IsCatchAll => Kind is UrlSegmentKind.CatchAll or UrlSegmentKind.OptionalCatchAll;

    public static IReadOnlyList<UrlSegment> Parse(string pattern) =>
    [
        .. pattern.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(s => s switch
        {
            _ when s.StartsWith("[[...", StringComparison.Ordinal) => new UrlSegment(UrlSegmentKind.OptionalCatchAll, s[5..^2]),
            _ when s.StartsWith("[...", StringComparison.Ordinal) => new UrlSegment(UrlSegmentKind.CatchAll, s[4..^1]),
            _ when s.StartsWith('[') => new UrlSegment(UrlSegmentKind.Parameter, s[1..^1]),
            _ => new UrlSegment(UrlSegmentKind.Literal, s),
        }),
    ];

    public static string Format(IEnumerable<UrlSegment> segments) => "/" + string.Join('/', segments.Select(s => s.Kind switch
    {
        UrlSegmentKind.Parameter => $"[{s.Text}]",
        UrlSegmentKind.CatchAll => $"[...{s.Text}]",
        UrlSegmentKind.OptionalCatchAll => $"[[...{s.Text}]]",
        _ => s.Text,
    }));

    /// <summary>
    /// Whether some URL matches both patterns, as ASP.NET Core matches their templates: literals in any case, a
    /// parameter one segment, <c>[...x]</c> (<c>minlength(1)</c>) one or more, <c>[[...x]]</c> any number.
    /// </summary>
    public static bool Overlap(UrlPattern a, UrlPattern b)
    {
        var (x, xRest) = (a.Required, a.More);
        var (y, yRest) = (b.Required, b.More);
        for (var i = 0; ; i++)
        {
            if (i >= x.Count || i >= y.Count)
            {
                // Same length, or the shorter one takes any number of further segments.
                return (i >= x.Count && i >= y.Count) || (i >= x.Count ? xRest : yRest);
            }

            if (x[i] is { } l && y[i] is { } r && !string.Equals(l, r, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
    }

    /// <summary>Whether every URL that matches <paramref name="inner"/> also matches <paramref name="outer"/>.</summary>
    public static bool Covers(UrlPattern outer, UrlPattern inner)
    {
        var (o, oRest) = (outer.Required, outer.More);
        var (n, nRest) = (inner.Required, inner.More);
        for (var i = 0; i < n.Count; i++)
        {
            if (i >= o.Count)
            {
                return oRest;
            }

            if (o[i] is { } literal && !string.Equals(literal, n[i], StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        // Inner ends here, or goes on with any number of segments: outer must take exactly that.
        return o.Count == n.Count && (oRest || !nRest);
    }

    /// <summary>
    /// Whether <paramref name="winner"/> matches only URLs <paramref name="loser"/> matches too, and differs from it
    /// first by a literal where the loser has a parameter or catch-all: an exception carved out by a static segment.
    /// </summary>
    public static bool IsLiteralException(UrlPattern winner, UrlPattern loser)
    {
        if (!Covers(loser, winner))
        {
            return false;
        }

        var (w, l) = (winner.Segments, loser.Segments);
        for (var i = 0; i < w.Count; i++)
        {
            if (i >= l.Count || !Same(w[i], l[i]))
            {
                return w[i].Kind == UrlSegmentKind.Literal;
            }
        }

        return false;
    }

    /// <summary>The URLs two overlapping patterns both match, as a pattern; the first one's names where both have one.</summary>
    public static IReadOnlyList<UrlSegment> Intersection(IReadOnlyList<UrlSegment> first, IReadOnlyList<UrlSegment> second)
    {
        var result = new List<UrlSegment>();
        for (var i = 0; i < Math.Max(first.Count, second.Count); i++)
        {
            UrlSegment? a = i < first.Count ? first[i] : null;
            UrlSegment? b = i < second.Count ? second[i] : null;
            if (a?.IsCatchAll == true && b?.IsCatchAll == true)
            {
                // Both take the rest: the required one is the narrower.
                result.Add(a.Value.Kind == UrlSegmentKind.CatchAll || b.Value.Kind != UrlSegmentKind.CatchAll ? a.Value : b.Value);
                break;
            }

            if (a?.IsCatchAll == true || b?.IsCatchAll == true)
            {
                // One takes whatever the other has left.
                result.AddRange(a?.IsCatchAll == true ? second.Skip(i) : first.Skip(i));
                break;
            }

            if (a is not { } one || b is not { } two)
            {
                break;
            }

            result.Add(one.Kind == UrlSegmentKind.Literal || two.Kind != UrlSegmentKind.Literal ? one : two);
        }

        return result;
    }

    private static bool Same(UrlSegment a, UrlSegment b) => a.Kind == b.Kind && string.Equals(a.Text, b.Text, StringComparison.OrdinalIgnoreCase);

    /// <summary>One entry per segment that must be there (the literal, or null for any value), and whether more may follow.</summary>
    public static (List<string?> Required, bool More) Tokens(IReadOnlyList<UrlSegment> segments)
    {
        var required = new List<string?>();
        foreach (var segment in segments)
        {
            switch (segment.Kind)
            {
                case UrlSegmentKind.Literal:
                    required.Add(segment.Text);
                    break;
                case UrlSegmentKind.Parameter:
                    required.Add(null);
                    break;
                case UrlSegmentKind.CatchAll:
                    required.Add(null);
                    return (required, true);
                case UrlSegmentKind.OptionalCatchAll:
                    return (required, true);
            }
        }

        return (required, false);
    }
}

internal enum UrlSegmentKind { Literal, Parameter, CatchAll, OptionalCatchAll }

/// <summary>A page pattern split once for the pairwise overlap pass: its segments, and what a URL needs to match it.</summary>
/// <param name="Required">One entry per segment that must be there: the literal, or null for any value.</param>
/// <param name="More">Whether any number of further segments may follow.</param>
internal sealed record UrlPattern(IReadOnlyList<UrlSegment> Segments, IReadOnlyList<string?> Required, bool More)
{
    public static UrlPattern Parse(string pattern)
    {
        var segments = UrlSegment.Parse(pattern);
        var (required, more) = UrlSegment.Tokens(segments);
        return new UrlPattern(segments, required, more);
    }
}

/// <summary>Logs the route warnings once the app has started, in every mode; <c>netjes routes</c> reports them instead.</summary>
internal sealed class RouteDiagnosticsHostedService(RouteDiagnostics diagnostics, NetjesContext context) : IHostedLifecycleService
{
    public Task StartedAsync(CancellationToken cancellationToken)
    {
        if (context.Command?.Name is not "routes")
        {
            foreach (var warning in diagnostics.Check())
            {
                diagnostics.Log(warning);
            }
        }

        return Task.CompletedTask;
    }

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

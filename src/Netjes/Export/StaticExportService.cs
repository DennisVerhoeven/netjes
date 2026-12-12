using System.Net.Mime;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Netjes.Rendering;
using Netjes.Routing;
using Netjes.TypeGen;

namespace Netjes.Export;

/// <summary>
/// <c>netjes export</c> (<c>NETJES_COMMAND=export</c>): renders every page through the running app into static
/// HTML files, like Next.js <c>output: 'export'</c>. Dynamic pages are rendered for their <c>.StaticParams(...)</c>;
/// pages that need a server (form actions, authorization) fail the export unless excluded. A page whose loader, or a
/// layout loader above it, reads the query string is exported with a warning, since every URL is requested without one;
/// when the loader requires a value there, the page fails without one, and the warning says why. Endpoints marked
/// <c>.IncludeInExport()</c> are written as files at their URLs, as they answer a <c>GET</c>.
/// </summary>
internal sealed class StaticExportService(
    IServiceProvider services,
    NetjesContext context,
    IHostApplicationLifetime lifetime,
    CommandExit exit,
    ILogger<StaticExportService> logger) : IHostedLifecycleService
{
    /// <summary>
    /// The category of the warnings about loaders that read the query string, apart from the export's own: raising its
    /// log level silences them without hiding what the export wrote or why it failed.
    /// </summary>
    internal const string QueryStringCategory = "Netjes.Export.QueryString";

    // {Parameters} is a list of quoted query string keys: 'q', 'page' and 'sort'.
    private const string QueryStringPage =
        "{File} reads {Parameters} from the query string, but netjes export writes {Pattern} without one, and a static host serves that file for every query string. " +
        "To export a page for each value, make it a route parameter with .StaticParams(...); to keep the page on a server, exclude it with .ExcludeFromExport().";

    private const string QueryStringDynamicPage =
        "{File} reads {Parameters} from the query string, but netjes export writes each URL of {Pattern} without one, and a static host serves those files for every query string. " +
        "To export a page for each value, make it a route parameter with .StaticParams(...); to keep the page on a server, exclude it with .ExcludeFromExport().";

    // {Urls} names the first three pages, then how many more: /docs, /docs/a, /docs/b, and 2 more.
    private const string QueryStringLayoutPage =
        "{File} reads {Parameters} from the query string, but netjes export writes the page below it ({Urls}) without one, and a static host serves that file for every query string. " +
        "To export a page for each value, make it a route parameter with .StaticParams(...); to keep the page on a server, exclude it with .ExcludeFromExport(), which on the layout loader leaves out every page below the layout.";

    private const string QueryStringLayoutPages =
        "{File} reads {Parameters} from the query string, but netjes export writes the {Count} pages below it ({Urls}) without one, and a static host serves those files for every query string. " +
        "To export a page for each value, make it a route parameter with .StaticParams(...); to keep the pages on a server, exclude them with .ExcludeFromExport(), which on the layout loader leaves out every page below the layout.";

    // For a loader that requires a value from the query string ({Parameters} names those keys only), which minimal API
    // binding does not call without one (LoaderBinding.RequiresAValue): the page answers 400, and the export fails on it.
    private const string QueryStringRequiredPage =
        "{File} requires {Parameters} from the query string, but netjes export requests {Pattern} without one, so the app answers 400 and the export fails. " +
        "To export the page without one, give each such parameter a default value or a nullable type; to export a page for each value, make it a route parameter with .StaticParams(...); to keep the page on a server, exclude it with .ExcludeFromExport().";

    private const string QueryStringRequiredDynamicPage =
        "{File} requires {Parameters} from the query string, but netjes export requests each URL of {Pattern} without one, so the app answers 400 and the export fails. " +
        "To export the pages without one, give each such parameter a default value or a nullable type; to export a page for each value, make it a route parameter with .StaticParams(...); to keep the pages on a server, exclude them with .ExcludeFromExport().";

    private const string QueryStringRequiredLayout =
        "{File} requires {Parameters} from the query string, but netjes export requests every page below it ({Urls}) without one, so the layout loader cannot run and the export fails. " +
        "To export them without one, give each such parameter a default value or a nullable type; to export a page for each value, make it a route parameter with .StaticParams(...); to keep them on a server, exclude them with .ExcludeFromExport(), which on the layout loader leaves out every page below the layout.";

    // For an endpoint marked IncludeInExport; {Route} is its methods and route, as GET /feed.xml.
    private const string QueryStringFile =
        "{Route} reads {Parameters} from the query string, but netjes export writes {Url} once, without one, and a static host serves that file for every query string. " +
        "To keep it on a server, exclude it with .ExcludeFromExport().";

    private const string QueryStringRequiredFile =
        "{Route} requires {Parameters} from the query string, but netjes export requests {Url} without one, so the app answers 400 and the export fails. " +
        "To export it without one, give each such parameter a default value or a nullable type; to keep it on a server, exclude it with .ExcludeFromExport().";

    // For MapSitemap and MapRobotsTxt; {SiteUrl} is what their links start with, as http://localhost:5080.
    private const string LoopbackSiteUrl =
        "{Url} is written with the site URL {SiteUrl}, a loopback address, so its links point at the machine of whoever opens them. " +
        "Pass the static host's URL to MapSitemap and MapRobotsTxt in the {Environment} environment that netjes export runs in, for example through configuration.";

    // For NetjesOptions.SiteUrl, which a page's relative metadata URLs resolve against.
    private const string LoopbackPagesSiteUrl =
        "The pages are written with the site URL {SiteUrl} (Netjes:SiteUrl), a loopback address, so their absolute metadata URLs point at the machine of whoever opens them. " +
        "Set Netjes:SiteUrl to the static host's URL in the {Environment} environment that netjes export runs in.";

    /// <summary>A URL no page serves, so the app answers with its 404 page.</summary>
    private const string NotFoundProbe = "/__netjes_export_404";
    private const string LocalizedNotFoundProbe = "/_netjes/__netjes_export_404";

    /// <summary>
    /// The base path the client build was made for (<c>netjes({ basePath })</c>), which the <c>netjes()</c> Vite plugin
    /// writes next to the manifest: <c>{ "basePath": "/docs" }</c>. No file means the root.
    /// </summary>
    internal const string BasePathFile = "base-path.json";

    /// <summary>Left in the output so a later export knows the directory is its own to replace.</summary>
    internal const string Marker = ".netjes-export";

    /// <summary>Stands in for the exported site when checking where a redirect goes.</summary>
    private static readonly Uri SiteBase = new("https://site.invalid/");

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StartedAsync(CancellationToken cancellationToken)
    {
        // Nor when the app could not start: it says why in one line, and stops (NodeSidecarHostedService).
        if (context.Command is not { Name: "export" } command
            || services.GetRequiredService<PendingStartupFailure>().Exception is not null)
        {
            return;
        }

        int code;
        try
        {
            code = await ExportAsync(Path.GetFullPath(command.Output ?? "out", context.Root), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The export failed: {Message}", ex.Message);
            code = 1;
        }

        exit.Set(code);
        lifetime.StopApplication();
    }

    private async Task<int> ExportAsync(string output, CancellationToken cancellationToken)
    {
        using var client = services.GetRequiredService<ExportClient>().Create();
        var (pages, endpointFiles, problems, warnings) = await PlanAsync(client.BaseAddress);
        // Requested under the base path, so app.UsePathBase sees it and every URL the app writes carries it, as served.
        var mount = BuildBasePath(problems);
        var social = services.GetRequiredService<MetadataFiles>().SocialImages;
        var images = await PlanImagesAsync(pages, endpointFiles, social, client, mount, problems, cancellationToken);
        List<OutputFile> files =
        [
            new("/" + Marker, "the export's marker"),
            new("/404.html", "the not-found page"),
            .. pages.Select(page => new OutputFile(page.Path.TrimEnd('/') + "/index.html", $"{page.Path} ({page.Pattern})")),
            .. endpointFiles.Select(file => new OutputFile(file.Url, $"{file.Url} ({file.Route})")),
            .. images.Select(image => new OutputFile(image.Url, $"social image {image.Url}")),
        ];
        problems.AddRange(ClientBuildProblems(
            endpointFiles.Select(file => (file.Url, Name: $"the endpoint {file.Route}", IsEndpoint: true))
                .Concat(images.Select(image => (image.Url, Name: $"the social image {image.Url}", IsEndpoint: false))).ToArray(),
            social));
        problems.AddRange(CollisionProblems(files));
        problems.AddRange(DeviceNameProblems(files));
        problems.AddRange(OutputProblems(output));

        if (problems.Count > 0)
        {
            foreach (var problem in problems)
            {
                logger.LogError("Cannot export: {Problem}", problem);
            }

            return 1;
        }

        // Before the first request: MapSitemap lists these pages in the export.
        services.GetRequiredService<ExportPlan>().SetPages(pages);
        var queryStrings = services.GetRequiredService<ILoggerFactory>().CreateLogger(QueryStringCategory);
        foreach (var warning in warnings)
        {
            // The template is one of the constants above, so log sinks keep the file, the keys and the URLs as fields.
            queryStrings.LogWarning(warning.Template, warning.Arguments);
        }

        // A warning, not a problem: an export checked on the machine that made it has nowhere else to point.
        foreach (var file in endpointFiles)
        {
            if (file.Endpoint.Metadata.GetMetadata<SiteUrlMetadata>() is { } site && IsLoopback(site.SiteUrl))
            {
                logger.LogWarning(LoopbackSiteUrl, file.Url, site.SiteUrl.GetLeftPart(UriPartial.Path).TrimEnd('/'),
                    services.GetRequiredService<IHostEnvironment>().EnvironmentName);
            }
        }

        if (context.Options.SiteUrl is { IsAbsoluteUri: true } siteUrl && IsLoopback(siteUrl))
        {
            logger.LogWarning(LoopbackPagesSiteUrl, siteUrl.GetLeftPart(UriPartial.Path).TrimEnd('/'),
                services.GetRequiredService<IHostEnvironment>().EnvironmentName);
        }

        if (Directory.Exists(output))
        {
            Directory.Delete(output, recursive: true);
        }

        Directory.CreateDirectory(output);
        await File.WriteAllTextAsync(Path.Combine(output, Marker), "Written by netjes export; the next export replaces this directory.\n", cancellationToken);
        CopyClientBuild(output, social);
        var failures = 0;
        foreach (var page in pages)
        {
            var url = page.Path;
            var html = await RenderAsync(client, mount + url, StatusCodes.Status200OK, cancellationToken);
            if (html is null)
            {
                failures++;
                continue;
            }

            await WriteAsync(FileFor(output, url), html, cancellationToken);
        }

        // A localized slug page could answer or redirect an unprefixed probe. Locale routing leaves /_netjes alone.
        var notFoundProbe = services.GetService<LocalizationMarker>() is null ? NotFoundProbe : LocalizedNotFoundProbe;
        if (await RenderAsync(client, mount + notFoundProbe, StatusCodes.Status404NotFound, cancellationToken) is { } notFound)
        {
            await WriteAsync(Path.Combine(output, "404.html"), notFound, cancellationToken);
        }
        else
        {
            failures++;
        }

        foreach (var file in endpointFiles)
        {
            if (await FetchAsync(client, mount + file.Url, cancellationToken) is not { } bytes)
            {
                failures++;
                continue;
            }

            var path = FileFor(output, file.Url, index: null);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, bytes, cancellationToken);
        }

        foreach (var image in images)
        {
            if (await FetchAsync(client, mount + image.Url, cancellationToken, image.Type) is not { } bytes)
            {
                failures++;
                continue;
            }

            var path = FileFor(output, image.Url, index: null);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, bytes, cancellationToken);
        }

        if (failures > 0)
        {
            return 1;
        }

        logger.LogInformation("Exported {Count} pages and {Files} files to {Output}", pages.Count, endpointFiles.Count + images.Length, output);
        return 0;
    }

    private async Task<(string Url, string Type)[]> PlanImagesAsync(
        List<LocaleRouteEntry> pages, List<PlannedFile> endpointFiles, SocialImageFiles social,
        HttpClient client, string mount, List<string> problems, CancellationToken cancellationToken)
    {
        var generated = services.GetRequiredService<GeneratedSocialImages>();
        var routes = services.GetRequiredService<IRouteTableProvider>().Current;
        var matches = new Dictionary<string, RouteProbe.Match?>(StringComparer.Ordinal);
        var endpointUrls = endpointFiles.Select(file => file.Url).ToHashSet(StringComparer.Ordinal);
        var images = new List<(string Url, string Type)>();
        await using var scope = services.CreateAsyncScope();
        foreach (var page in pages)
        {
            if (routes.Find(page.Pattern) is not { } route)
            {
                continue;
            }

            images.AddRange(social.ForExport(route, page));
            foreach (var image in generated.ForExport(route, page))
            {
                var match = await MatchAsync(image.Url);
                // Only skip the PNG fetch when a winning app endpoint is already planned to write the URL.
                if (match is not { Ambiguous: true }
                    && (!endpointUrls.Contains(image.Url) || match?.Endpoint is not { } winner || IsGenerated(winner)))
                {
                    images.Add(image);
                }
            }
        }

        var imageUrls = images.Select(image => image.Url).ToHashSet(StringComparer.Ordinal);
        foreach (var file in endpointFiles)
        {
            // Static image middleware runs before routing. Generated images must win routing even for excluded pages.
            if (!imageUrls.Contains(file.Url) && (social.IsServedAt(file.Url)
                || (file.Url.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && IsGenerated((await MatchAsync(file.Url))?.Endpoint))))
            {
                problems.Add($"the endpoint {file.Route} cannot answer {file.Url} because the server serves a social image there. " +
                    "Give one of them another path or exclude the endpoint with .ExcludeFromExport().");
            }
        }

        return images.Distinct().ToArray();

        async Task<RouteProbe.Match?> MatchAsync(string url)
        {
            if (!matches.TryGetValue(url, out var match) && generated.Routing is { } routing && generated.Current.Count > 0)
            {
                var probe = LocaleRouteValues.CreateDocumentProbe(scope.ServiceProvider, client.BaseAddress);
                probe.Request.Method = HttpMethods.Get;
                probe.Request.PathBase = PathString.FromUriComponent(mount);
                probe.Request.Headers.Clear();
                foreach (var header in client.DefaultRequestHeaders)
                {
                    probe.Request.Headers[header.Key] = header.Value.ToArray();
                }

                probe.RequestAborted = cancellationToken;
                match = await routing.MatchAsync(probe, PathString.FromUriComponent(url).Value!, matchShortCircuits: true);
                matches.Add(url, match);
                if (match is { Ambiguous: true })
                {
                    problems.Add($"routing is ambiguous at {url}. Change an endpoint's path or order so only one endpoint wins.");
                }
            }

            return match;
        }

        static bool IsGenerated(Endpoint? endpoint) =>
            endpoint?.Metadata.GetMetadata<GeneratedSocialImages.ImageRoute>() is not null;
    }

    /// <summary>
    /// The base path the client build was made for, as a URL path (<c>/docs</c>), or <c>""</c> for the root; a list
    /// that is not one the plugin writes is a problem.
    /// </summary>
    private string BuildBasePath(List<string> problems)
    {
        var path = Path.Combine(context.ClientDist, ".vite", BasePathFile);
        if (!File.Exists(path))
        {
            return "";
        }

        string? basePath = null;
        try
        {
            using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            if (json.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                && json.RootElement.TryGetProperty("basePath", out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                basePath = value.GetString();
            }
        }
        catch (System.Text.Json.JsonException)
        {
        }

        // A path on this site: one leading '/', which a second would turn into a host.
        if (basePath is null || !basePath.StartsWith('/') || basePath.StartsWith("//", StringComparison.Ordinal) || basePath.Contains('\\'))
        {
            problems.Add($"the client build's base path in {path} is not one the netjes() Vite plugin writes; build again: `npm run build`");
            return "";
        }

        return PathString.FromUriComponent(basePath.TrimEnd('/')).ToUriComponent();
    }

    /// <summary>
    /// Why the export must not write to <paramref name="output"/>: it is replaced wholesale, so it has to be a directory
    /// of the app's own that holds nothing else (missing, empty, or a previous export).
    /// </summary>
    private List<string> OutputProblems(string output)
    {
        var problems = new List<string>();
        if (Contains(output, context.Root) || !Contains(context.Root, output))
        {
            problems.Add($"the output directory {output} must be inside the app ({context.Root}), such as 'out'");
            return problems;
        }

        var reserved = new List<string>
        {
            Path.Combine(context.Root, context.AppDirectory),
            context.PublicDirectory,
            context.ClientDist,
            context.ServerDist,
        };
        if (context.TypesFilePath is { } typesFile && Path.GetDirectoryName(typesFile) is { } typesDirectory)
        {
            reserved.Add(typesDirectory);
        }

        foreach (var directory in reserved.Select(d => Path.GetFullPath(d)))
        {
            if (Contains(directory, output) || Contains(output, directory))
            {
                problems.Add($"the output directory {output} overlaps {directory}, which the app needs; choose another, such as 'out'");
            }
        }

        if (problems.Count == 0 && Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any()
            && !File.Exists(Path.Combine(output, Marker)))
        {
            problems.Add($"the output directory {output} is not empty and not a previous export; empty it or choose another");
        }

        return problems;
    }

    /// <summary>
    /// A file the export writes: its path in the output as a URL path (<c>/about/index.html</c>, each segment as the URL
    /// has it), and what writes it, for the messages (<c>/about (/about)</c>).
    /// </summary>
    private sealed record OutputFile(string Path, string Name);

    /// <summary>
    /// An endpoint marked <c>.IncludeInExport()</c> that the export writes as a file at <paramref name="Url"/>, and its
    /// methods and route for the messages (<c>GET /llms.txt</c>).
    /// </summary>
    private sealed record PlannedFile(string Url, string Route, RouteEndpoint Endpoint);

    /// <summary>A page the export writes: its route, the endpoint that answers GET for it, and the URLs it is written for.</summary>
    private sealed record ExportedPage(PageRoute Route, RouteEndpoint? Get, IReadOnlyList<string> Urls);

    /// <summary>A warning about the pages the export writes: one of the templates above, and the arguments for its holes.</summary>
    private sealed record ExportWarning(string Template, object?[] Arguments);

    /// <summary>
    /// The URL of every page to render and of every endpoint to write as a file, or why some page or endpoint cannot be
    /// exported, and the warnings about what it would write (<see cref="QueryStringWarnings"/>).
    /// </summary>
    private async Task<(List<LocaleRouteEntry> Pages, List<PlannedFile> Files, List<string> Problems, List<ExportWarning> Warnings)> PlanAsync(Uri? address)
    {
        var table = services.GetRequiredService<IRouteTableProvider>().Current;
        var endpoints = services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        var planned = new List<LocaleRouteEntry>();
        var localization = LocaleRouteValues.Options(services);
        var exported = new List<ExportedPage>();
        var problems = new List<string>();
        // A fallback policy protects every endpoint without authorization metadata of its own.
        var fallback = services.GetService<IAuthorizationPolicyProvider>() is { } policies
            ? await policies.GetFallbackPolicyAsync()
            : null;

        foreach (var page in table.Pages)
        {
            var forPage = endpoints.Where(e => e.Metadata.GetMetadata<PageEndpointMetadata>()?.Pattern == page.Pattern).ToList();
            var get = forPage.FirstOrDefault(e => e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains(HttpMethods.Get) ?? true);
            // Excluding the loader, the action or the file pages (MapPages()) all leave the page out.
            if (forPage.Any(e => e.Metadata.GetMetadata<ExcludeFromExportMetadata>() is not null))
            {
                continue;
            }

            if (forPage.Any(e => e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains(HttpMethods.Post) ?? false))
            {
                problems.Add($"{page.Pattern} has a page action; form posts need a server. Exclude it with .ExcludeFromExport().");
                continue;
            }

            if (get is not null && ConventionAuthorization.AsksForAuthorization(get.Metadata) && get.Metadata.GetMetadata<IAllowAnonymous>() is null)
            {
                problems.Add($"{page.Pattern} requires authorization, which a static file cannot check. Exclude it with .ExcludeFromExport().");
                continue;
            }

            if (fallback is not null && (get is null || !ConventionAuthorization.AsksForAuthorization(get.Metadata)) && get?.Metadata.GetMetadata<IAllowAnonymous>() is null)
            {
                problems.Add(
                    $"{page.Pattern} requires authorization through the fallback policy, which a static file cannot check. " +
                    "Mark it .AllowAnonymous() or exclude it with .ExcludeFromExport().");
                continue;
            }

            if (page.Parameters.Count == 0)
            {
                planned.Add(new(page.Pattern, page.Pattern));
                exported.Add(new(page, get, [page.Pattern]));
                continue;
            }

            var localeValues = new LocaleRouteValues(page, localization);
            var staticParams = get?.Metadata.GetMetadata<StaticParamsMetadata>();
            if (staticParams is null && localeValues.NeedsStaticParams)
            {
                problems.Add($"{page.Pattern} is dynamic; list the pages to export with .StaticParams(...) on its loader, or .ExcludeFromExport().");
                continue;
            }

            var entries = new List<LocaleRouteEntry>();
            await using var scope = services.CreateAsyncScope();
            foreach (var values in staticParams?.Parameters(scope.ServiceProvider) ?? [new RouteValueDictionary()])
            {
                try
                {
                    entries.AddRange(localeValues.Expand(new RouteValueDictionary(values), row => UrlFor(page, row, localeValues.HasLocale)));
                }
                catch (ArgumentException ex)
                {
                    problems.Add($"{page.Pattern}: {ex.Message}");
                }
            }

            if (localeValues.HasLocale)
            {
                // Match the GET that will write the file, stopping after routing. No loader or other endpoint runs.
                var probe = LocaleRouteValues.CreateDocumentProbe(scope.ServiceProvider, address);
                entries = await LocaleRouteValues.SelectPathsAsync(entries, probe, localization, export: true);
            }

            planned.AddRange(entries);
            exported.Add(new(page, get, [.. entries.Select(entry => entry.Path)]));
        }

        var files = PlanFiles(endpoints, fallback, problems);
        return (planned, files, problems, [.. QueryStringWarnings(exported), .. FileQueryStringWarnings(files)]);
    }

    /// <summary>
    /// The endpoints marked <c>.IncludeInExport()</c>, each at the URL of its route, or why one cannot be a file there: it
    /// must answer <c>GET</c> (one that names no method answers every one), have no route parameters, end in a file
    /// extension and need no authorization. <c>.ExcludeFromExport()</c> wins, and a page is written as a page.
    /// </summary>
    private static List<PlannedFile> PlanFiles(IEnumerable<RouteEndpoint> endpoints, AuthorizationPolicy? fallback, List<string> problems)
    {
        var files = new List<PlannedFile>();
        foreach (var endpoint in endpoints)
        {
            if (endpoint.Metadata.GetMetadata<IncludeInExportMetadata>() is null
                || endpoint.Metadata.GetMetadata<ExcludeFromExportMetadata>() is not null
                // A server action carries the page marker too, but it is no page: it answers no GET, as below.
                || (endpoint.Metadata.GetMetadata<PageEndpointMetadata>() is not null && endpoint.Metadata.GetMetadata<ServerActionMetadata>() is null))
            {
                continue;
            }

            var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [];
            var raw = "/" + (endpoint.RoutePattern.RawText ?? "").TrimStart('/');
            var route = methods.Count > 0 ? $"{string.Join(", ", methods)} {raw}" : raw;
            if (methods.Count > 0 && !methods.Contains(HttpMethods.Get, StringComparer.OrdinalIgnoreCase))
            {
                problems.Add($"{route} is included in the export, which requests it with GET, but it does not answer GET. Map it for GET, as MapGet does, or exclude it with .ExcludeFromExport().");
                continue;
            }

            if (endpoint.RoutePattern.Parameters.Count > 0 || endpoint.RoutePattern.PathSegments.Any(s => s.Parts.Any(p => !p.IsLiteral)))
            {
                problems.Add($"{route} is included in the export, which writes it once, at one URL, but its route has parameters. Give it a URL without any, or exclude it with .ExcludeFromExport().");
                continue;
            }

            // Each segment becomes a directory or file name, as each value of a page's StaticParams does.
            var segments = endpoint.RoutePattern.PathSegments.Select(s => string.Concat(s.Parts.OfType<RoutePatternLiteralPart>().Select(p => p.Content))).ToList();
            if (segments.FirstOrDefault(segment => !IsSafeSegment(segment)) is { } unsafeSegment)
            {
                problems.Add(
                    $"{route} is included in the export, but its path segment '{unsafeSegment.Replace("\0", "\\0", StringComparison.Ordinal)}' is not a safe file or directory name " +
                    "(empty, '.', '..', or containing '/', '\\', ':' or NUL). Give it another URL, or exclude it with .ExcludeFromExport().");
                continue;
            }

            var url = "/" + string.Join('/', segments.Select(Uri.EscapeDataString));
            if (segments.Count == 0 || !HasExtension(segments[^1]))
            {
                problems.Add(
                    $"{route} is included in the export, but {url} has no file extension, which a static host needs to send the file with its type, as for /feed.xml. " +
                    "Add one, or exclude it with .ExcludeFromExport().");
                continue;
            }

            if (ConventionAuthorization.AsksForAuthorization(endpoint.Metadata) && endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null)
            {
                problems.Add($"{route} requires authorization, which a static file cannot check. Exclude it with .ExcludeFromExport().");
                continue;
            }

            if (fallback is not null && !ConventionAuthorization.AsksForAuthorization(endpoint.Metadata) && endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null)
            {
                problems.Add(
                    $"{route} requires authorization through the fallback policy, which a static file cannot check. " +
                    "Mark it .AllowAnonymous() or exclude it with .ExcludeFromExport().");
                continue;
            }

            files.Add(new(url, route, endpoint));
        }

        return files;
    }

    /// <summary>
    /// Whether a URL's host is this machine: <c>localhost</c> and the names below it, with or without the final dot, and
    /// the loopback addresses.
    /// </summary>
    private static bool IsLoopback(Uri url)
    {
        var host = url.IdnHost.TrimEnd('.');
        return url.IsLoopback
            || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether a file name has an extension: a dot with something after it (<c>feed.xml</c>, <c>.htaccess</c>).</summary>
    private static bool HasExtension(string segment)
    {
        var dot = segment.LastIndexOf('.');
        return dot >= 0 && dot < segment.Length - 1;
    }

    /// <summary>
    /// One warning for each endpoint written as a file that reads the query string: the export requests it without one,
    /// and a static host serves the file for any. One that requires a value there answers 400 without one, so its
    /// warning says that the export fails (<see cref="QueryStringWarnings"/>).
    /// </summary>
    private static IEnumerable<ExportWarning> FileQueryStringWarnings(List<PlannedFile> files)
    {
        foreach (var file in files)
        {
            var (keys, required) = QueryKeys(file.Endpoint.Metadata.OfType<IParameterBindingMetadata>(), []);
            if (required.Count > 0)
            {
                yield return new(QueryStringRequiredFile, [file.Route, Quoted(required), file.Url]);
            }
            else if (keys.Count > 0)
            {
                yield return new(QueryStringFile, [file.Route, Quoted(keys), file.Url]);
            }
        }
    }

    /// <summary>
    /// Endpoints written as files whose path a file of the client build has too, which the export copies: the server
    /// serves that file ahead of routing, so the endpoint never answers there. Compared as the output's paths are, so a
    /// file that differs only in case is one on Windows and macOS. The server leaves out a file whose name starts with a
    /// dot, but the copy and the endpoint's file would still be one file in the output.
    /// </summary>
    private IEnumerable<string> ClientBuildProblems(IReadOnlyList<(string Url, string Name, bool IsEndpoint)> files, SocialImageFiles social)
    {
        if (files.Count == 0 || !Directory.Exists(context.ClientDist))
        {
            yield break;
        }

        var copied = Directory.EnumerateFiles(context.ClientDist, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(context.ClientDist, file).Replace(Path.DirectorySeparatorChar, '/'))
            .Where(relative => relative.Split('/')[0] != ".vite" && !social.IsBuildSource(relative))
            .ToLookup(relative => PortableKey(string.Join('/', relative.Split('/').Select(Uri.EscapeDataString))));
        var dist = Path.GetRelativePath(context.Root, context.ClientDist).Replace(Path.DirectorySeparatorChar, '/');
        var publicDirectory = Path.GetRelativePath(context.Root, context.PublicDirectory).Replace(Path.DirectorySeparatorChar, '/');
        foreach (var file in files)
        {
            var path = string.Join('/', file.Url.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString));
            foreach (var match in copied[PortableKey(file.Url)])
            {
                var why = match != path
                    ? " on Windows and macOS, where paths that differ only in case, Unicode normalization or trailing dots and spaces are one file"
                    : !file.IsEndpoint || Path.GetFileName(match).StartsWith('.') ? "" : ", and the server serves the file";
                yield return $"{dist}/{match} (copied from {publicDirectory}/ by the build, or written by a Vite plugin) and {file.Name} both make {file.Url}{why}: " +
                    (file.IsEndpoint ? "remove one, or exclude the endpoint with .ExcludeFromExport()." : "rename or remove the conflicting file.");
            }
        }
    }

    /// <summary>
    /// One warning for each exported page whose loader reads the query string, and one for each layout loader that reads
    /// it above an exported page: the export requests every URL without a query string, and a static host serves the
    /// file it wrote for any. A loader that requires a value there (<see cref="LoaderBinding.RequiresAValue"/>) does not
    /// run without one, so its warning names those keys and says that the export fails. What a loader reads is what
    /// minimal API binding infers for its parameters (<see cref="LoaderBinding.QueryKeyOf"/>), so a loader that reads
    /// <c>HttpContext.Request.Query</c> itself, or takes a type that binds itself (<c>BindAsync</c>), goes unreported.
    /// </summary>
    private List<ExportWarning> QueryStringWarnings(List<ExportedPage> exported)
    {
        var warnings = new List<ExportWarning>();
        foreach (var (page, get, urls) in exported)
        {
            if (urls.Count == 0 || get is null)
            {
                continue;
            }

            // A page mapped in a route group has the group's route parameters too.
            var (keys, required) = QueryKeys(get.Metadata.OfType<IParameterBindingMetadata>(), [.. get.RoutePattern.Parameters.Select(p => p.Name)]);
            if (required.Count > 0)
            {
                warnings.Add(new(page.Parameters.Count == 0 ? QueryStringRequiredPage : QueryStringRequiredDynamicPage, [page.File, Quoted(required), page.Pattern]));
            }
            else if (keys.Count > 0)
            {
                warnings.Add(new(page.Parameters.Count == 0 ? QueryStringPage : QueryStringDynamicPage, [page.File, Quoted(keys), page.Pattern]));
            }
        }

        foreach (var loader in services.GetRequiredService<LayoutLoaderRegistry>().All)
        {
            IReadOnlyList<IParameterBindingMetadata> parameters;
            try
            {
                parameters = loader.InferParameterBindings().Parameters;
            }
            catch (Exception ex)
            {
                // MapLayoutLoader refuses a loader whose binding minimal APIs refuse; a warning never stops the export.
                logger.LogDebug(ex, "Skipped the query string check of the layout loader for {Segment}", loader.Segment.Id);
                continue;
            }

            var (keys, required) = QueryKeys(parameters, loader.Segment.Parameters);
            var below = exported.Where(e => e.Route.Segments.Any(s => s.Id == loader.Segment.Id)).SelectMany(e => e.Urls).Distinct().ToList();
            if (keys.Count == 0 || below.Count == 0)
            {
                continue;
            }

            var named = below.Count <= 3 ? string.Join(", ", below) : $"{string.Join(", ", below.Take(3))}, and {below.Count - 3} more";
            warnings.Add(required.Count > 0 ? new(QueryStringRequiredLayout, [loader.Segment.Layout, Quoted(required), named])
                : below.Count == 1 ? new(QueryStringLayoutPage, [loader.Segment.Layout, Quoted(keys), named])
                : new(QueryStringLayoutPages, [loader.Segment.Layout, Quoted(keys), below.Count, named]));
        }

        return warnings;
    }

    /// <summary>
    /// The query string keys the parameters read, and those that some parameter requires a value for, each once in any
    /// case, as ASP.NET Core matches them.
    /// </summary>
    private static (List<string> Keys, List<string> Required) QueryKeys(IEnumerable<IParameterBindingMetadata> parameters, IReadOnlyList<string> routeParameters)
    {
        var read = parameters.Select(p => (Key: LoaderBinding.QueryKeyOf(p, routeParameters), Required: LoaderBinding.RequiresAValue(p)))
            .Where(r => r.Key is not null)
            .ToList();
        return (Once(read.Select(r => r.Key!)), Once(read.Where(r => r.Required).Select(r => r.Key!)));

        static List<string> Once(IEnumerable<string> keys) => [.. keys.Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>'q', 'q' and 'page', or 'q', 'page' and 'sort'.</summary>
    private static string Quoted(List<string> keys)
    {
        var quoted = keys.Select(k => $"'{k}'").ToList();
        return quoted.Count == 1 ? quoted[0] : $"{string.Join(", ", quoted[..^1])} and {quoted[^1]}";
    }

    /// <summary>
    /// Output files that would be one file. Windows and macOS treat paths that differ only in case or Unicode
    /// normalization as one, and Windows drops trailing dots and spaces, so the export refuses what one file system
    /// would merge.
    /// </summary>
    private static IEnumerable<string> CollisionProblems(IEnumerable<OutputFile> files)
    {
        var seen = new Dictionary<string, OutputFile>(StringComparer.Ordinal);
        foreach (var file in files.Distinct())
        {
            var key = PortableKey(file.Path);
            if (seen.TryGetValue(key, out var other))
            {
                var why = other.Path == file.Path
                    ? ""
                    : " (on Windows and macOS, paths that differ only in case, Unicode normalization or trailing dots and spaces are one file)";
                yield return $"{other.Name} and {file.Name} map to the same output file, " +
                    $"{PathOf(other.Path)}{why}; give one of them another path or exclude it with .ExcludeFromExport().";
                continue;
            }

            seen.Add(key, file);
        }

        // A file where another needs a directory of that name: /feed.xml and /feed.xml/index.html.
        foreach (var file in files.Distinct())
        {
            var segments = PortableKey(file.Path).Split('/');
            for (var depth = 1; depth < segments.Length; depth++)
            {
                if (seen.TryGetValue(string.Join('/', segments[..depth]), out var other))
                {
                    var why = PathOf(file.Path).StartsWith(PathOf(other.Path) + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                        ? ""
                        : " (on Windows and macOS, paths that differ only in case, Unicode normalization or trailing dots and spaces are one file)";
                    yield return $"{other.Name} writes the file {PathOf(other.Path)}, and {file.Name} needs a directory of that name for {PathOf(file.Path)}{why}; " +
                        "give one of them another path or exclude it with .ExcludeFromExport().";
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Output files with a path segment Windows reserves for a device (<c>con</c>, <c>nul.txt</c>, <c>com1</c>): there it
    /// names the device in any case and with any extension, so no file or directory can have it.
    /// </summary>
    private static IEnumerable<string> DeviceNameProblems(IEnumerable<OutputFile> files) =>
        files.Distinct()
            .Where(file => file.Path.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(segment => IsDeviceName(Uri.UnescapeDataString(segment))))
            .Select(file => $"{file.Name} has a path segment that names a Windows device (CON, PRN, AUX, NUL, COM0-9, LPT0-9), " +
                "which cannot be a file or directory there; give it another path or exclude it with .ExcludeFromExport().");

    private static bool IsDeviceName(string segment)
    {
        var name = segment.TrimEnd('.', ' ').Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        return name is "CON" or "PRN" or "AUX" or "NUL"
            || (name.Length == 4 && (name.StartsWith("COM", StringComparison.Ordinal) || name.StartsWith("LPT", StringComparison.Ordinal))
                && (char.IsAsciiDigit(name[3]) || name[3] is '\u00b9' or '\u00b2' or '\u00b3'));
    }

    private static string PortableKey(string path) => string.Join('/', path.Split('/', StringSplitOptions.RemoveEmptyEntries)
        .Select(segment => Uri.UnescapeDataString(segment).Normalize(NormalizationForm.FormC).TrimEnd('.', ' ').ToUpperInvariant())
        .Where(segment => segment.Length > 0));

    private static string UrlFor(PageRoute page, RouteValueDictionary values, bool escapeLiterals)
    {
        var parameters = page.Parameters.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        var segments = new List<string>();
        foreach (var segment in page.Pattern.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var name = segment.Trim('[', ']').TrimStart('.');
            if (!segment.StartsWith('[') || !parameters.TryGetValue(name, out var parameter))
            {
                segments.Add(escapeLiterals ? Uri.EscapeDataString(segment) : segment);
                continue;
            }

            values.TryGetValue(parameter.Name, out var value);
            var parts = value switch
            {
                null => [],
                string text when parameter.Kind != RouteParameterKind.Single => text.Split('/', StringSplitOptions.RemoveEmptyEntries),
                string text => [text],
                IEnumerable<object?> items => items.Select(i => Convert.ToString(i, System.Globalization.CultureInfo.InvariantCulture) ?? "").ToArray(),
                System.Collections.IEnumerable items => items.Cast<object?>().Select(i => Convert.ToString(i, System.Globalization.CultureInfo.InvariantCulture) ?? "").ToArray(),
                _ => [Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? ""],
            };
            if (parts.Length == 0 && parameter.Kind != RouteParameterKind.OptionalCatchAll)
            {
                throw new ArgumentException($"a static params entry has no value for '{parameter.Name}'.");
            }

            // Each value becomes a directory name: nothing that could climb out of the output or name another path.
            if (parts.FirstOrDefault(part => !IsSafeSegment(part)) is { } unsafePart)
            {
                throw new ArgumentException(
                    $"'{unsafePart.Replace("\0", "\\0", StringComparison.Ordinal)}' for '{parameter.Name}' is not a safe path segment " +
                    "(empty, '.', '..', or containing '/', '\\', ':' or NUL).");
            }

            segments.AddRange(parts.Select(Uri.EscapeDataString));
        }

        return "/" + string.Join('/', segments);
    }

    /// <summary>An endpoint's answer to a <c>GET</c>, as it sent it, or null when that is no 200 (logged).</summary>
    private async Task<byte[]?> FetchAsync(HttpClient client, string url, CancellationToken cancellationToken, string? expectedType = null)
    {
        using var response = await client.GetAsync(url, cancellationToken);
        var status = (int)response.StatusCode;
        if (status != StatusCodes.Status200OK)
        {
            logger.LogError("Cannot export {Url}: the app answered {Status} instead of {Expected}", url, status, StatusCodes.Status200OK);
            return null;
        }

        if (expectedType is not null && response.Content.Headers.ContentType?.MediaType != expectedType)
        {
            logger.LogError("Cannot export {Url}: the app answered with {Type} instead of {Expected}",
                url, response.Content.Headers.ContentType?.MediaType, expectedType);
            return null;
        }

        return await response.Content.ReadAsByteArrayAsync(cancellationToken);
    }

    private async Task<string?> RenderAsync(HttpClient client, string url, int expected, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd(MediaTypeNames.Text.Html);
        using var response = await client.SendAsync(request, cancellationToken);
        var status = (int)response.StatusCode;
        if (status is >= 300 and < 400)
        {
            // Only a page's own Page.Redirect becomes a refresh page: a login, HTTPS or other middleware redirect
            // means the page needs a server, and exporting it as a stub would hide that.
            if (!response.Headers.Contains(PageRenderer.ExportRedirectHeader) || response.Headers.Location is not { } location)
            {
                logger.LogError("Cannot export {Url}: the app answered with a {Status} redirect that is not the page's own (Page.Redirect)", url, status);
                return null;
            }

            if (location.IsAbsoluteUri && client.BaseAddress is { } server
                && string.Equals(location.Authority, server.Authority, StringComparison.OrdinalIgnoreCase))
            {
                logger.LogError("Cannot export {Url}: it redirects to the export server itself ({Location}); use a relative URL", url, location);
                return null;
            }

            // A meta refresh drops a quote after url=, so it would go where the link and the live server do not.
            var sent = location.OriginalString;
            var normalized = Page.Normalize(sent);
            if (normalized.StartsWith('\'') || normalized.StartsWith('"'))
            {
                logger.LogError(
                    "Cannot export {Url}: it redirects to {Location}, which starts with a quote that a meta refresh drops; start a relative URL with '/' or './'",
                    url, sent);
                return null;
            }

            // Resolved as a browser reads it (tabs, newlines and leading spaces dropped), a path stays on the site.
            if (!Uri.TryCreate(SiteBase, normalized, out var resolved)
                || (resolved.Scheme != Uri.UriSchemeHttp && resolved.Scheme != Uri.UriSchemeHttps))
            {
                logger.LogError("Cannot export {Url}: it redirects to {Location}, which is neither a path on the site nor an http(s) URL", url, sent);
                return null;
            }

            // As sent: decoding would turn javascript%3A into a scheme and /%2Fhost into another site.
            var target = HtmlEncoder.Default.Encode(sent);
            return $"<!DOCTYPE html><html><head><meta charset=\"utf-8\"><meta http-equiv=\"refresh\" content=\"0; url={target}\">" +
                $"<link rel=\"canonical\" href=\"{target}\"></head><body><a href=\"{target}\">{target}</a></body></html>";
        }

        if (status != expected)
        {
            logger.LogError("Cannot export {Url}: the app answered {Status} instead of {Expected}", url, status, expected);
            return null;
        }

        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    private void CopyClientBuild(string output, SocialImageFiles social)
    {
        if (!Directory.Exists(context.ClientDist))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(context.ClientDist, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(context.ClientDist, file);
            if (relative.Split(Path.DirectorySeparatorChar)[0] == ".vite" || social.IsBuildSource(relative))
            {
                continue;
            }

            var destination = Path.Combine(output, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }
    }

    private static bool IsSafeSegment(string part) =>
        part.Length > 0 && part is not ("." or "..") && part.IndexOfAny(['/', '\\', ':', '\0']) < 0;

    /// <summary>The directory for a URL path, decoded the way static file servers map URLs to files.</summary>
    private static string PathOf(string url) =>
        Path.Combine([.. url.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString)]);

    /// <summary>
    /// The file for a page (<paramref name="index"/> in the URL's directory) or, without <paramref name="index"/>, for an
    /// endpoint (the URL's path itself), refusing anything that would land outside the output directory.
    /// </summary>
    private static string FileFor(string output, string url, string? index = "index.html")
    {
        var target = Path.GetFullPath(index is null ? Path.Combine(output, PathOf(url)) : Path.Combine(output, PathOf(url), index));
        var root = Path.EndsInDirectorySeparator(output) ? output : output + Path.DirectorySeparatorChar;
        return target.StartsWith(root, StringComparison.Ordinal)
            ? target
            : throw new InvalidOperationException($"{url} would be written outside the output directory ({target}).");
    }

    private static async Task WriteAsync(string path, string content, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, content, cancellationToken);
    }

    private static bool Contains(string directory, string path)
    {
        var relative = Path.GetRelativePath(directory, path);
        return relative == "." || (!LeadsUp(relative) && !Path.IsPathRooted(relative));
    }

    /// <summary>
    /// Whether a relative path climbs out of its directory: <c>..</c>, or <c>..</c> and a separator. A name that only
    /// starts with two dots (<c>..out</c>) is inside it.
    /// </summary>
    private static bool LeadsUp(string relative) =>
        relative == ".."
        || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
        || relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal);
}

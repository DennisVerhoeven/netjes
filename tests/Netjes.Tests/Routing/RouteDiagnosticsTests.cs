using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Netjes.Routing;
using Netjes.Tests.Endpoints;

namespace Netjes.Tests.Routing;

public class RouteDiagnosticsTests
{
    private const string Category = "Netjes.Routing.RouteDiagnostics";

    public sealed record ValueProps(string? Value);

    private static PageResult<ValueProps> Props(object? value) => Page.Props(new ValueProps(value?.ToString()));

    private static async Task<IReadOnlyList<string>> WarningsAsync(
        string[] files, Action<WebApplication>? map = null, Action<IServiceCollection>? services = null)
    {
        await using var app = await TestApp.StartAsync(files, map: map, services: services);
        return Warnings(app);
    }

    private static IReadOnlyList<string> Warnings(TestApp app) =>
        [.. app.Logs.Where(l => l.Category == Category && l.Level == LogLevel.Warning).Select(l => l.Message)];

    [Fact]
    public async Task PageLoader_ParameterFromTheQueryNextToAnUnboundRouteParameter_IsWarnedAtStartup()
    {
        var warnings = await WarningsAsync(
            ["app/blog/[slug]/page.tsx"],
            map: a => a.MapPageLoader("/blog/[slug]", (string id) => Props(id)));

        var warning = Assert.Single(warnings);
        Assert.Contains("app/blog/[slug]/page.tsx", warning);
        Assert.Contains("'id'", warning);
        Assert.Contains("'slug'", warning);
        Assert.Contains("query string", warning);
    }

    public sealed class Posts;

    public sealed record PostQuery(string Slug, int? Page);

    public sealed record SearchQuery(string? Id, int? Page);

    /// <summary>Binds itself from the request, so minimal API binding never looks at the route or the query string.</summary>
    public sealed class Paging
    {
        public static ValueTask<Paging?> BindAsync(HttpContext http) => ValueTask.FromResult<Paging?>(new Paging());
    }

    public static TheoryData<string, Action<WebApplication>> NotFromTheQuery => new()
    {
        { "[FromQuery]", a => a.MapPageLoader("/blog/[slug]", ([FromQuery] string id) => Props(id)) },
        { "[FromHeader]", a => a.MapPageLoader("/blog/[slug]", ([FromHeader] string id) => Props(id)) },
        { "[FromRoute] by name", a => a.MapPageLoader("/blog/[slug]", ([FromRoute(Name = "slug")] string id, int page) => Props(id + page)) },
        { "[FromServices]", a => a.MapPageLoader("/blog/[slug]", ([FromServices] Posts posts) => Props(posts)) },
        { "a service", a => a.MapPageLoader("/blog/[slug]", (Posts posts) => Props(posts)) },
        { "HttpContext and friends", a => a.MapPageLoader("/blog/[slug]", (HttpContext http, HttpRequest request, ClaimsPrincipal user, CancellationToken ct) => Props(http)) },
        { "[AsParameters] binding the route", a => a.MapPageLoader("/blog/[slug]", ([AsParameters] PostQuery query) => Props(query)) },
        { "[AsParameters] next to an unbound route", a => a.MapPageLoader("/blog/[slug]", ([AsParameters] SearchQuery query) => Props(query)) },
        { "BindAsync", a => a.MapPageLoader("/blog/[slug]", (Paging paging) => Props(paging)) },
        { "a case-only difference, which binds the route", a => a.MapPageLoader("/blog/[slug]", (string Slug, int page) => Props(Slug + page)) },
        { "every route parameter bound", a => a.MapPageLoader("/projects/[id]", (string id, string? q, int? page) => Props(id + q + page)) },
        { "an array next to a bound route", a => a.MapPageLoader("/blog/[slug]", (string slug, string[] tags) => Props(slug + tags.Length)) },
        { "no route parameters", a => a.MapPageLoader("/blog", (string? tag, string? id) => Props(tag + id)) },
    };

    [Theory]
    [MemberData(nameof(NotFromTheQuery))]
    public async Task PageLoader_ParametersThatDoNotBindFromTheQueryOrLeaveNoRouteParameterUnbound_AreNotWarned(
        string name, Action<WebApplication> map)
    {
        var warnings = await WarningsAsync(
            ["app/blog/page.tsx", "app/blog/[slug]/page.tsx", "app/projects/[id]/page.tsx"],
            map: map,
            services: s => s.AddSingleton<Posts>());

        Assert.True(warnings.Count == 0, $"{name}: {string.Join(" | ", warnings)}");
    }

    [Fact]
    public async Task PageLoader_AnArrayOnACatchAll_BindsFromTheQueryAndIsWarned()
    {
        // Route values are strings (a catch-all's segments joined by '/'); an array parameter binds from the query string.
        var warnings = await WarningsAsync(
            ["app/docs/[...slug]/page.tsx"],
            map: a => a.MapPageLoader("/docs/[...slug]", (string[] slug) => Props(slug.Length)));

        var warning = Assert.Single(warnings);
        Assert.Contains("app/docs/[...slug]/page.tsx", warning);
        Assert.Contains("'slug'", warning);
    }

    [Theory]
    [InlineData("slg")]
    [InlineData("sulg")]
    [InlineData("slugs")]
    public async Task PageLoader_ANearNameOfAnUnboundRouteParameter_IsTheOneWarned(string name)
    {
        // `page` is a query parameter like any other; the near name is the likely typo.
        var warnings = await WarningsAsync(
            ["app/blog/[slug]/page.tsx"],
            map: a => a.MapPageLoader("/blog/[slug]", NearName(name)));

        var warning = Assert.Single(warnings);
        Assert.Contains($"'{name}'", warning);
        Assert.Contains("'slug'", warning);
    }

    [Fact]
    public async Task PageLoader_NoNearNameOfTheUnboundRouteParameter_NamesEveryQueryParameterInOneWarning()
    {
        // Three edits or more from 'slug': no near name, so any of them could be the one meant for the route.
        var warnings = await WarningsAsync(
            ["app/blog/[slug]/page.tsx"],
            map: a => a.MapPageLoader("/blog/[slug]", (string s, int page, string? q) => Props(s + page + q)));

        var warning = Assert.Single(warnings);
        Assert.Contains("binds 's', 'page' and 'q' from the query string", warning);
        Assert.Contains("'slug'", warning);
    }

    [Fact]
    public async Task PageLoader_SeveralUnboundRouteParameters_AreAllNamed()
    {
        var warnings = await WarningsAsync(
            ["app/[team]/[project]/page.tsx"],
            map: a => a.MapPageLoader("/[team]/[project]", (string a1, int page) => Props(a1 + page)));

        var warning = Assert.Single(warnings);
        Assert.Contains("binds 'a1' and 'page' from the query string", warning);
        Assert.Contains("route parameters 'team' and 'project' of /[team]/[project]", warning);
    }

    [Fact]
    public async Task PageLoader_ARouteParameterTheLayoutLoaderAboveBinds_IsBound()
    {
        // The layout loader reads the locale for the whole section; the page loader needs only its query parameters.
        var warnings = await WarningsAsync(
            ["app/[locale]/layout.tsx", "app/[locale]/blog/page.tsx"],
            map: a =>
            {
                a.MapLayoutLoader("/[locale]", (string locale) => Props(locale));
                a.MapPageLoader("/[locale]/blog", (int? page, string? tag) => Props(page + tag));
            });

        Assert.Empty(warnings);
    }

    // A route group's prefix is part of the page's URL: its parameters are route parameters of the page.
    [Theory]
    [InlineData("by name")]
    [InlineData("[FromRoute]")]
    public async Task PageLoader_InARouteGroup_BindingTheGroupsRouteParameter_IsNotWarned(string how)
    {
        var warnings = await WarningsAsync(
            ["app/projects/page.tsx"],
            map: a =>
            {
                var tenant = a.MapGroup("/{tenant}");
                _ = how == "by name"
                    ? tenant.MapPageLoader("/projects", (string tenant, string? q) => Props(tenant + q))
                    : tenant.MapPageLoader("/projects", ([FromRoute(Name = "tenant")] string id, string? q) => Props(id + q));
            });

        Assert.Empty(warnings);
    }

    [Fact]
    public async Task PageLoader_InARouteGroup_ANearNameOfTheGroupsRouteParameter_IsWarned()
    {
        var warnings = await WarningsAsync(
            ["app/projects/page.tsx"],
            map: a => a.MapGroup("/{tenant}").MapPageLoader("/projects", (string tenat, string? q) => Props(tenat + q)));

        var warning = Assert.Single(warnings);
        // The URL the page answers at, as mapped: the group's prefix and the page's pattern.
        Assert.Contains("binds 'tenat' from the query string, not route parameter 'tenant' of /{tenant}/projects,", warning);
    }

    [Fact]
    public async Task PageLoader_AnArrayWithTheRouteParametersNameInAnotherCase_IsTheOneWarned()
    {
        var warnings = await WarningsAsync(
            ["app/docs/[...slug]/page.tsx"],
            map: a => a.MapPageLoader("/docs/[...slug]", (string[] Slug, int page) => Props(Slug.Length + page)));

        var warning = Assert.Single(warnings);
        Assert.Contains("'Slug'", warning);
    }

    [Fact]
    public async Task LayoutLoader_ParameterFromTheQueryNextToAnUnboundRouteParameter_IsWarned()
    {
        var warnings = await WarningsAsync(
            ["app/[team]/layout.tsx", "app/[team]/page.tsx"],
            map: a => a.MapLayoutLoader("/[team]", (string id) => Props(id)));

        var warning = Assert.Single(warnings);
        Assert.Contains("app/[team]/layout.tsx", warning);
        Assert.Contains("'id'", warning);
        Assert.Contains("'team'", warning);
    }

    [Fact]
    public async Task LayoutLoader_AnArrayNextToAnUnboundRouteParameter_BindsFromTheQueryAndIsWarned()
    {
        // Layout loaders bind arrays from the query string, as page loaders do.
        var warnings = await WarningsAsync(
            ["app/[team]/layout.tsx", "app/[team]/page.tsx"],
            map: a => a.MapLayoutLoader("/[team]", (string[] tags) => Props(tags.Length)));

        var warning = Assert.Single(warnings);
        Assert.Contains("app/[team]/layout.tsx", warning);
        Assert.Contains("binds 'tags' from the query string", warning);
        Assert.Contains("'team'", warning);
    }

    [Fact]
    public async Task LayoutLoader_AnArrayOnACatchAll_BindsFromTheQueryAndIsWarned()
    {
        var warnings = await WarningsAsync(
            ["app/docs/[...slug]/layout.tsx", "app/docs/[...slug]/page.tsx"],
            map: a => a.MapLayoutLoader("/docs/[...slug]", (string[] slug) => Props(slug.Length)));

        var warning = Assert.Single(warnings);
        Assert.Contains("binds the array 'slug' from the query string", warning);
    }

    [Fact]
    public async Task LayoutLoader_ARouteParameterTheLayoutLoaderAboveBinds_IsBound()
    {
        var warnings = await WarningsAsync(
            ["app/[team]/layout.tsx", "app/[team]/[project]/layout.tsx", "app/[team]/[project]/page.tsx"],
            map: a =>
            {
                a.MapLayoutLoader("/[team]", (string team) => Props(team));
                a.MapLayoutLoader("/[team]/[project]", (string project, string? q) => Props(project + q));
            });

        Assert.Empty(warnings);
    }

    public static TheoryData<string, string[], Action<WebApplication>, string, string> NoLoaderAboveBinds => new()
    {
        {
            "no layout loader", ["app/[locale]/layout.tsx", "app/[locale]/blog/page.tsx"],
            a => a.MapPageLoader("/[locale]/blog", (int? page, string? tag) => Props(page + tag)),
            "app/[locale]/blog/page.tsx", "locale"
        },
        {
            "a layout loader above binding another one", ["app/[team]/layout.tsx", "app/[team]/[project]/page.tsx"],
            a =>
            {
                a.MapLayoutLoader("/[team]", (string team) => Props(team));
                a.MapPageLoader("/[team]/[project]", (int? page) => Props(page));
            },
            "app/[team]/[project]/page.tsx", "project"
        },
        {
            "a layout loader of another section", ["app/shop/[id]/layout.tsx", "app/shop/[id]/page.tsx", "app/blog/[id]/page.tsx"],
            a =>
            {
                a.MapLayoutLoader("/shop/[id]", (string id) => Props(id));
                a.MapPageLoader("/blog/[id]", (string? q) => Props(q));
            },
            "app/blog/[id]/page.tsx", "id"
        },
        {
            "a layout loader below", ["app/[team]/layout.tsx", "app/[team]/[project]/layout.tsx", "app/[team]/[project]/page.tsx"],
            a =>
            {
                a.MapLayoutLoader("/[team]", (string? q) => Props(q));
                a.MapLayoutLoader("/[team]/[project]", (string team, string project) => Props(team + project));
            },
            "app/[team]/layout.tsx", "team"
        },
    };

    [Theory]
    [MemberData(nameof(NoLoaderAboveBinds))]
    public async Task Loader_ARouteParameterNoLayoutLoaderAboveBinds_IsStillWarned(
        string name, string[] files, Action<WebApplication> map, string file, string routeParameter)
    {
        var warnings = await WarningsAsync(files, map: map);

        Assert.True(warnings.Count > 0, $"{name}: no warning");
        Assert.All(warnings, w => Assert.Contains($"The loader of {file} ", w));
        Assert.All(warnings, w => Assert.Contains($"'{routeParameter}'", w));
    }

    public sealed record TeamFilter(string Name);

    public static TheoryData<string, Action<WebApplication>> LayoutNotFromTheQuery => new()
    {
        { "every route parameter bound", a => a.MapLayoutLoader("/[team]", (string team, string? q) => Props(team + q)) },
        { "[FromQuery]", a => a.MapLayoutLoader("/[team]", ([FromQuery] string id) => Props(id)) },
        { "an array next to a bound route", a => a.MapLayoutLoader("/[team]", (string team, string[] tags) => Props(team + tags.Length)) },
        { "a service", a => a.MapLayoutLoader("/[team]", (Posts posts, ClaimsPrincipal user) => Props(posts)) },
        { "no route parameters", a => a.MapLayoutLoader("app/(shop)", (string? id) => Props(id)) },
    };

    [Theory]
    [MemberData(nameof(LayoutNotFromTheQuery))]
    public async Task LayoutLoader_ParametersThatDoNotBindFromTheQueryOrLeaveNoRouteParameterUnbound_AreNotWarned(
        string name, Action<WebApplication> map)
    {
        var warnings = await WarningsAsync(
            ["app/[team]/layout.tsx", "app/[team]/page.tsx", "app/(shop)/layout.tsx", "app/(shop)/cart/page.tsx"],
            map: map,
            services: s => s.AddSingleton<Posts>());

        Assert.True(warnings.Count == 0, $"{name}: {string.Join(" | ", warnings)}");
    }

    private static readonly string[] Projects =
    [
        "app/projects/layout.tsx",
        "app/projects/page.tsx",
        "app/projects/[id]/page.tsx",
        "app/projects/[id]/settings/page.tsx",
        "app/blog/[slug]/page.tsx",
    ];

    [Fact]
    public async Task LayoutLoader_AQueryParameterNamedAfterARouteParameterOfAPageBelow_IsWarned()
    {
        // A layout loader binds only the route values of its own URL: this one gets ?id=, never the project's id.
        var warnings = await WarningsAsync(Projects, map: a => a.MapLayoutLoader("/projects", (string id) => Props(id)));

        var warning = Assert.Single(warnings);
        Assert.Contains("The loader of app/projects/layout.tsx binds 'id' from the query string", warning);
        Assert.Contains("route parameter 'id' of /projects/[id] below it", warning);
        Assert.Contains("its own URL, /projects.", warning);
        Assert.Contains("[FromQuery]", warning);
    }

    public static TheoryData<string, Action<WebApplication>, string> NamedAfterARouteParameterBelow => new()
    {
        { "in another case", a => a.MapLayoutLoader("/projects", (string Id) => Props(Id)), "Id" },
        { "an array", a => a.MapLayoutLoader("/projects", (string[] id) => Props(id.Length)), "id" },
        { "a TryParse type", a => a.MapLayoutLoader("/projects", (int? id) => Props(id)), "id" },
        { "next to an ordinary query parameter", a => a.MapLayoutLoader("/projects", (string? q, int id) => Props(q + id)), "id" },
    };

    [Theory]
    [MemberData(nameof(NamedAfterARouteParameterBelow))]
    public async Task LayoutLoader_AQueryParameterNamedAfterARouteParameterBelow_IsWarnedInEveryForm(
        string name, Action<WebApplication> map, string parameter)
    {
        var warnings = await WarningsAsync(Projects, map: map);

        var warning = Assert.Single(warnings);
        Assert.True(warning.Contains($"binds '{parameter}' from the query string, not route parameter 'id' of /projects/[id]", StringComparison.Ordinal), $"{name}: {warning}");
    }

    public static TheoryData<string, Action<WebApplication>> NotNamedAfterARouteParameterBelow => new()
    {
        { "[FromQuery]", a => a.MapLayoutLoader("/projects", ([FromQuery] string? id) => Props(id)) },
        { "another name", a => a.MapLayoutLoader("/projects", (string? q, int? page) => Props(q + page)) },
        { "a route parameter of a page in another section", a => a.MapLayoutLoader("/projects", (string? slug) => Props(slug)) },
        { "a service", a => a.MapLayoutLoader("/projects", (Posts id) => Props(id)) },
    };

    [Theory]
    [MemberData(nameof(NotNamedAfterARouteParameterBelow))]
    public async Task LayoutLoader_AQueryParameterNotNamedAfterARouteParameterBelow_IsNotWarned(string name, Action<WebApplication> map)
    {
        var warnings = await WarningsAsync(Projects, map: map, services: s => s.AddSingleton<Posts>());

        Assert.True(warnings.Count == 0, $"{name}: {string.Join(" | ", warnings)}");
    }

    [Fact]
    public async Task LayoutLoader_AParameterNamedAfterARouteParameterBelow_IsNotAlsoNamedForItsOwnUnboundRouteParameter()
    {
        // 'id' is meant for the page's id, not the team: only 'q' could be meant for the team.
        var files = new[] { "app/[team]/layout.tsx", "app/[team]/page.tsx", "app/[team]/[id]/page.tsx" };
        var alone = await WarningsAsync(files, map: a => a.MapLayoutLoader("/[team]", (string id) => Props(id)));
        var withQuery = await WarningsAsync(files, map: a => a.MapLayoutLoader("/[team]", (string id, string? q) => Props(id + q)));

        Assert.Contains("binds 'id' from the query string, not route parameter 'id' of /[team]/[id]", Assert.Single(alone));
        Assert.Equal(2, withQuery.Count);
        Assert.Single(withQuery, w => w.Contains("binds 'id' from the query string, not route parameter 'id'", StringComparison.Ordinal));
        Assert.Single(withQuery, w => w.Contains("binds 'q' from the query string, and route parameter 'team'", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("app/[id]/page.tsx", "app/[...rest]/page.tsx", "/x")]
    [InlineData("app/[id]/edit/page.tsx", "app/[...rest]/page.tsx", "/x/edit")]
    [InlineData("app/[id]/page.tsx", "app/[[...rest]]/page.tsx", "/x")]
    [InlineData("app/[...rest]/page.tsx", "app/[[...all]]/page.tsx", "/x")]
    [InlineData("app/page.tsx", "app/[[...slug]]/page.tsx", "/")]
    [InlineData("app/docs/page.tsx", "app/docs/[[...slug]]/page.tsx", "/docs")]
    [InlineData("app/[id]/page.tsx", "app/[id]/[[...rest]]/page.tsx", "/x")]
    // Literals in different places: neither page is the other with a literal for a parameter.
    [InlineData("app/en/[slug]/page.tsx", "app/[lang]/about/page.tsx", "/en/about")]
    [InlineData("app/a/[...rest]/page.tsx", "app/[b]/c/page.tsx", "/a/c")]
    // Different parameters at one position: a value meant for one can land in the other.
    [InlineData("app/[lang]/about/page.tsx", "app/[slug]/[page]/page.tsx", "/x/about")]
    public async Task OverlappingPatterns_AreWarnedNamingBothFilesAndTheOneThatWins(string winner, string loser, string url)
    {
        foreach (var files in new[] { [winner, loser], new[] { loser, winner } })
        {
            await using var app = await TestApp.StartAsync(files);

            var warning = Assert.Single(Warnings(app));
            Assert.Contains($"{winner} wins over {loser}", warning);
            Assert.Equal(winner, (string?)(await app.GetDataJsonAsync(url))["page"]);
        }
    }

    [Fact]
    public async Task OverlappingPatterns_InFoldersThatDifferOnlyInCase_AreWarned()
    {
        // Literals match in any case, so folders that differ only in case still overlap. Only a case-sensitive file
        // system (Linux, as a rule) can hold both folders; on macOS and Windows they are one folder.
        Assert.SkipUnless(TempFolderIsCaseSensitive(), "The temp folder's file system ignores case.");
        const string winner = "app/Docs/[id]/page.tsx", loser = "app/docs/[...rest]/page.tsx";

        foreach (var files in new[] { [winner, loser], new[] { loser, winner } })
        {
            await using var app = await TestApp.StartAsync(files);

            var warning = Assert.Single(Warnings(app));
            Assert.Contains($"{winner} wins over {loser}", warning);
            Assert.Equal(winner, (string?)(await app.GetDataJsonAsync("/docs/x"))["page"]);
        }
    }

    private static bool TempFolderIsCaseSensitive()
    {
        var folder = Directory.CreateTempSubdirectory("netjes-case-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "a"), "");
            return !File.Exists(Path.Combine(folder.FullName, "A"));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task OverlappingPatterns_TheWarningShowsTheURLsBothMatch()
    {
        var warnings = await WarningsAsync(["app/en/[slug]/page.tsx", "app/[lang]/about/page.tsx"]);

        Assert.Contains("/en/about", Assert.Single(warnings));
    }

    [Fact]
    public async Task OverlappingPatterns_APageWithALoaderAndAFilePage_AreCompared()
    {
        var warnings = await WarningsAsync(
            ["app/[id]/page.tsx", "app/[...rest]/page.tsx"],
            map: a => a.MapPageLoader("/[...rest]", (string rest) => Props(rest)));

        Assert.Contains("app/[id]/page.tsx wins over app/[...rest]/page.tsx", Assert.Single(warnings));
    }

    [Fact]
    public async Task OverlappingPatterns_AnEndpointOrderAheadOfPrecedence_DecidesTheWinner()
    {
        // The literal would win on precedence; the loader's order puts the parameter first, which is no longer the convention.
        await using var app = await TestApp.StartAsync(
            ["app/about/page.tsx", "app/[slug]/page.tsx"],
            map: a => a.MapPageLoader("/[slug]", (string slug) => Props(slug)).WithOrder(-1));

        Assert.Contains("app/[slug]/page.tsx wins over app/about/page.tsx", Assert.Single(Warnings(app)));
        Assert.Equal("app/[slug]/page.tsx", (string?)(await app.GetDataJsonAsync("/about"))["page"]);
    }

    [Theory]
    // The catch-all's minlength(1): it needs at least one segment.
    [InlineData("app/docs/page.tsx", "app/docs/[...slug]/page.tsx")]
    [InlineData("app/page.tsx", "app/[...slug]/page.tsx")]
    [InlineData("app/[id]/page.tsx", "app/[id]/[...rest]/page.tsx")]
    // Different lengths, or literals that differ.
    [InlineData("app/blog/page.tsx", "app/blog/[slug]/page.tsx")]
    [InlineData("app/posts/[id]/page.tsx", "app/docs/[...rest]/page.tsx")]
    [InlineData("app/[a]/x/page.tsx", "app/[b]/y/page.tsx")]
    // A page that is the other with literals for some of its parameters: the literal wins, as in Next.js.
    [InlineData("app/blog/new/page.tsx", "app/blog/[slug]/page.tsx")]
    [InlineData("app/Blog/new/page.tsx", "app/blog/[slug]/page.tsx")]
    [InlineData("app/About/page.tsx", "app/[slug]/page.tsx")]
    [InlineData("app/about/page.tsx", "app/[...slug]/page.tsx")]
    [InlineData("app/about/page.tsx", "app/[[...slug]]/page.tsx")]
    [InlineData("app/docs/[...path]/page.tsx", "app/[...slug]/page.tsx")]
    [InlineData("app/blog/[slug]/page.tsx", "app/[...rest]/page.tsx")]
    [InlineData("app/projects/[id]/settings/page.tsx", "app/projects/[id]/[tab]/page.tsx")]
    [InlineData("app/en/[slug]/page.tsx", "app/[lang]/[page]/page.tsx")]
    public async Task PatternsThatCannotMatchTheSameUrl_OrALiteralForAParameter_AreNotWarned(string one, string other)
    {
        var warnings = await WarningsAsync([one, other]);

        Assert.Empty(warnings);
    }

    [Fact]
    public async Task AnEndpointThatTiesWithAPage_IsWarnedNamingBothAndWithOrder()
    {
        // Both have order 0 and the same route precedence: a literal, then a catch-all with a constraint.
        await using var app = await TestApp.StartAsync(
            ["app/docs/[...path]/page.tsx"],
            map: a => a.MapGet("/docs/{**path:regex(\\.md$)}", (string path) => path),
            kestrel: true);

        var warning = Assert.Single(Warnings(app));
        Assert.Contains("GET /docs/{**path:regex(\\.md$)} and the page app/docs/[...path]/page.tsx both match URLs like /docs/[...path]", warning);
        Assert.Contains("with 500", warning);
        Assert.Contains(".WithOrder(-1)", warning);
        // A URL both match fails, and the page still gets the URLs the endpoint's constraint leaves to it.
        Assert.Equal(HttpStatusCode.InternalServerError, (await app.GetDocumentAsync("/docs/a.md")).StatusCode);
        Assert.Equal("app/docs/[...path]/page.tsx", (string?)(await app.GetDataJsonAsync("/docs/a"))["page"]);
    }

    /// <summary>An app with an endpoint next to its pages, and a request for a URL that both match.</summary>
    /// <param name="Pages">Conventions on <c>MapPages()</c>, which reach every page without a loader.</param>
    public sealed record EndpointNextToPages(
        string[] Files,
        Action<WebApplication> Map,
        Func<HttpRequestMessage> Request,
        Action<IServiceCollection>? Services = null,
        Action<WebApplication>? ConfigureApp = null,
        Action<IEndpointConventionBuilder>? Pages = null);

    private static Task<TestApp> StartAsync(EndpointNextToPages app) =>
        TestApp.StartAsync(app.Files, map: app.Map, services: app.Services, configureApp: app.ConfigureApp, pages: app.Pages);

    private static Func<HttpRequestMessage> Request(string method, string url, Func<HttpContent>? content = null) =>
        () => new HttpRequestMessage(new HttpMethod(method), url) { Content = content?.Invoke() };

    private static HttpContent Form() => new FormUrlEncodedContent([new("text", "hi")]);

    private static HttpContent Multipart() => new MultipartFormDataContent { { new ByteArrayContent([1]), "file", "a.txt" } };

    public sealed record JsonInput(string? Text);

    /// <summary>
    /// A pattern as MVC builds for a controller action whose attribute route is <c>{controller}/{action}</c>: each
    /// parameter has a required value, matched as a literal, and the order is 0. Conventional routes have an order above 0.
    /// </summary>
    private static RoutePattern HomeAction(string action) =>
        RoutePatternFactory.Parse("/{controller}/{action}", defaults: null, parameterPolicies: null, requiredValues: new { controller = "Home", action });

    public static TheoryData<string, EndpointNextToPages, string> EndpointsThatTie => new()
    {
        {
            "a literal", new(["app/about/page.tsx"], a => a.MapGet("/about", () => "about"), Request("GET", "/about")),
            "GET /about and the page app/about/page.tsx both match URLs like /about"
        },
        {
            "a literal in another case", new(["app/about/page.tsx"], a => a.MapGet("/About", () => "about"), Request("GET", "/about")),
            "GET /About and the page app/about/page.tsx both match URLs like /about"
        },
        {
            "another parameter name", new(["app/blog/[slug]/page.tsx"], a => a.MapGet("/blog/{id}", (string id) => id), Request("GET", "/blog/x")),
            "GET /blog/{id} and the page app/blog/[slug]/page.tsx both match URLs like /blog/[slug]"
        },
        {
            "another constraint on a catch-all", new(["app/[...slug]/page.tsx"], a => a.MapGet("/{**path:nonfile}", (string path) => path), Request("GET", "/x")),
            "GET /{**path:nonfile} and the page app/[...slug]/page.tsx both match URLs like /[...slug]"
        },
        {
            "HEAD only", new(["app/x/page.tsx"], a => a.MapMethods("/x", [HttpMethods.Head], () => Results.Ok()), Request("HEAD", "/x")),
            "HEAD /x and the page app/x/page.tsx both match URLs like /x"
        },
        {
            "in a route group",
            new(["app/docs/[...path]/page.tsx"], a => a.MapGroup("/docs").MapGet("/{**path:regex(\\.md$)}", (string path) => path), Request("GET", "/docs/a.md")),
            "GET /docs/{**path:regex(\\.md$)} and the page app/docs/[...path]/page.tsx both match URLs like /docs/[...path]"
        },
        {
            "next to a page loader in a route group",
            new(["app/projects/page.tsx"], a =>
            {
                a.MapGroup("/{tenant}").MapPageLoader("/projects", (string tenant) => Props(tenant));
                a.MapGet("/{org}/projects", (string org) => org);
            }, Request("GET", "/acme/projects")),
            "GET /{org}/projects and the page app/projects/page.tsx both match URLs like /{tenant}/projects"
        },
        {
            "the locale redirect",
            new(["app/page.tsx"], a => a.MapLocaleRedirect(), Request("GET", "/"),
                Services: s => s.AddNetjesLocalization(o => o.SupportedCultures = ["en", "nl"]), ConfigureApp: a => a.UseNetjesLocalization()),
            // Whatever methods the redirect names besides GET.
            " / and the page app/page.tsx both match URLs like /"
        },
        {
            "the hosts of the pages",
            new(["app/about/page.tsx"], a => a.MapGet("/about", () => "about").RequireHost("www.example"), Request("GET", "http://www.example/about"),
                Pages: p => p.RequireHost("www.example")),
            "GET /about and the page app/about/page.tsx both match URLs like /about"
        },
        {
            "a host of the pages among others",
            new(["app/about/page.tsx"], a => a.MapGet("/about", () => "about").RequireHost("example", "www.example"), Request("GET", "http://www.example/about"),
                Pages: p => p.RequireHost("www.example")),
            "GET /about and the page app/about/page.tsx both match URLs like /about"
        },
        {
            "a required value for each parameter",
            new(["app/home/about/page.tsx"], a => a.Map(HomeAction("About"), () => "home").WithMetadata(new HttpMethodMetadata([HttpMethods.Get])),
                Request("GET", "/home/about")),
            "GET /{controller}/{action} and the page app/home/about/page.tsx both match URLs like /home/about"
        },
        {
            "a page action without form input",
            new(["app/contact/page.tsx"], a =>
            {
                a.MapPageAction("/contact", () => Page.Redirect("/"));
                a.MapPost("/contact", () => "ok");
            }, Request("POST", "/contact")),
            "POST /contact and the action of app/contact/page.tsx both match URLs like /contact"
        },
        {
            "a page action with the same form input",
            new(["app/contact/page.tsx"], a =>
            {
                a.MapPageAction("/contact", ([FromForm] string? text) => Page.Redirect("/"));
                a.MapPost("/contact", ([FromForm] string? text) => text);
            }, Request("POST", "/contact", Form)),
            "POST /contact and the action of app/contact/page.tsx both match URLs like /contact"
        },
        {
            "a page action that accepts the same content type among others",
            new(["app/contact/page.tsx"], a =>
            {
                a.MapPageAction("/contact", ([FromForm] string? text) => Page.Redirect("/"));
                a.MapPost("/contact", (IFormFile file) => file.FileName);
            }, Request("POST", "/contact", Multipart)),
            "POST /contact and the action of app/contact/page.tsx both match URLs like /contact"
        },
        {
            // A form post reaches only the page action and a JSON post only the endpoint, but a post without a body has no
            // content type, and the matcher keeps both for it: no endpoint for the URL takes every content type.
            "JSON input where the page action takes a form, for a post without a body",
            new(["app/contact/page.tsx"], a =>
            {
                a.MapPageAction("/contact", ([FromForm] string? text) => Page.Redirect("/"));
                a.MapPost("/contact", (JsonInput input) => input.Text);
            }, Request("POST", "/contact")),
            "POST /contact and the action of app/contact/page.tsx both match URLs like /contact"
        },
    };

    [Theory]
    [MemberData(nameof(EndpointsThatTie))]
    public async Task EndpointsThatTieWithAPage_AreWarned(string name, EndpointNextToPages setup, string message)
    {
        await using var app = await StartAsync(setup);

        var response = await app.Client.SendAsync(setup.Request(), TestContext.Current.CancellationToken);
        var warnings = Warnings(app);

        // ASP.NET Core cannot choose between them (AmbiguousMatchException), and the warning names both.
        Assert.True(response.StatusCode == HttpStatusCode.InternalServerError, $"{name}: {(int)response.StatusCode}");
        Assert.True(warnings.Count == 1 && warnings[0].Contains(message, StringComparison.Ordinal), $"{name}: {string.Join(" | ", warnings)}");
    }

    public static TheoryData<string, EndpointNextToPages> EndpointsThatDoNotTie => new()
    {
        {
            "an earlier order",
            new(["app/docs/[...path]/page.tsx"], a => a.MapGet("/docs/{**path:regex(\\.md$)}", (string path) => path).WithOrder(-1), Request("GET", "/docs/a.md"))
        },
        { "a literal", new(["app/docs/[...path]/page.tsx"], a => a.MapGet("/docs/search.json", () => "[]"), Request("GET", "/docs/search.json")) },
        { "another literal", new(["app/about/page.tsx"], a => a.MapGet("/contact", () => "contact"), Request("GET", "/contact")) },
        { "a catch-all without a constraint", new(["app/docs/[...path]/page.tsx"], a => a.MapGet("/docs/{**path}", (string? path) => path), Request("GET", "/docs/a")) },
        { "another method", new(["app/about/page.tsx"], a => a.MapPost("/about", () => "about"), Request("POST", "/about")) },
        { "every method", new(["app/about/page.tsx"], a => a.Map("/about", () => "about"), Request("GET", "/about")) },
        { "an endpoint for links only", new(["app/about/page.tsx"], a => a.MapGet("/about", () => "about").WithMetadata(new SuppressMatchingMetadata()), Request("GET", "/about")) },
        {
            "a host the pages do not require",
            new(["app/about/page.tsx"], a => a.MapGet("/about", () => "about").RequireHost("www.example"), Request("GET", "http://www.example/about"))
        },
        {
            "no host where the pages require one",
            new(["app/about/page.tsx"], a => a.MapGet("/about", () => "about"), Request("GET", "http://www.example/about"), Pages: p => p.RequireHost("www.example"))
        },
        {
            "other hosts than the pages",
            new(["app/about/page.tsx"], a => a.MapGet("/about", () => "about").RequireHost("api.example"), Request("GET", "http://www.example/about"),
                Pages: p => p.RequireHost("www.example"))
        },
        {
            // The host policy keeps the two apart, though it matches a request's host in any case, and picks one of them.
            "a host of the pages in another case",
            new(["app/about/page.tsx"], a => a.MapGet("/about", () => "about").RequireHost("WWW.Example"), Request("GET", "http://www.example/about"),
                Pages: p => p.RequireHost("www.example"))
        },
        {
            "no form input where the page action has one",
            new(["app/contact/page.tsx"], a =>
            {
                a.MapPageAction("/contact", ([FromForm] string? text) => Page.Redirect("/"));
                a.MapPost("/contact", () => "ok");
            }, Request("POST", "/contact", Form))
        },
        {
            "other required values",
            new(["app/home/about/page.tsx"], a => a.Map(HomeAction("Index"), () => "home").WithMetadata(new HttpMethodMetadata([HttpMethods.Get])),
                Request("GET", "/home/about"))
        },
        { "no page", new(["app/page.tsx"], a => a.MapGet("/api/search", () => "[]"), Request("GET", "/api/search")) },
        { "a fallback", new(["app/page.tsx"], a => a.MapFallback(() => "fallback"), Request("GET", "/x")) },
        {
            "the sitemap, robots.txt, a server action and the image endpoint",
            new(["app/page.tsx"], a =>
            {
                a.MapSitemap(new Uri("https://example.com"));
                a.MapRobotsTxt(new Uri("https://example.com"));
                a.MapAction("posts.create", () => ServerAction.Ok());
            }, Request("GET", "/"))
        },
    };

    [Theory]
    [MemberData(nameof(EndpointsThatDoNotTie))]
    public async Task EndpointsThatDoNotTieWithAPage_AreNotWarned(string name, EndpointNextToPages setup)
    {
        await using var app = await StartAsync(setup);

        var response = await app.Client.SendAsync(setup.Request(), TestContext.Current.CancellationToken);
        var warnings = Warnings(app);

        // One of them answers, whatever it answers.
        Assert.True(response.StatusCode != HttpStatusCode.InternalServerError, $"{name}: 500");
        Assert.True(warnings.Count == 0, $"{name}: {string.Join(" | ", warnings)}");
    }

    public sealed record PinInput(string? Text, bool Pinned);

    public sealed record TagsInput(string? Name, string[] Tags, bool? Public);

    public sealed record SignInInput(string Email, string Password);

    public sealed record InitPinInput
    {
        public string? Text { get; init; }

        public bool Pinned { get; init; }
    }

    [Fact]
    public async Task ServerAction_APositionalFormInputWithACheckbox_IsWarned()
    {
        var warnings = await WarningsAsync(
            ["app/page.tsx"], map: a => a.MapAction("pins.add", ([FromForm] PinInput input) => ServerAction.Ok()));

        var warning = Assert.Single(warnings);
        Assert.Contains("'pins.add'", warning);
        Assert.Contains("PinInput", warning);
        Assert.Contains("'Pinned'", warning);
        Assert.DoesNotContain("'Text'", warning);
        Assert.Contains("init properties", warning);
    }

    [Fact]
    public async Task ServerAction_APositionalFormInputWithAListAndANullableCheckbox_NamesBoth()
    {
        var warnings = await WarningsAsync(
            ["app/page.tsx"], map: a => a.MapAction("tags.save", ([FromForm] TagsInput? input) => ServerAction.Ok()));

        Assert.Contains("'Tags' and 'Public'", Assert.Single(warnings));
    }

    [Fact]
    public async Task PageAction_APositionalFormInputWithACheckbox_IsWarnedNamingThePageFile()
    {
        await using var app = await TestApp.StartAsync(
            ["app/notes/page.tsx"], map: a => a.MapPageAction("/notes", ([FromForm] PinInput input) => Page.Redirect("/notes")));

        Assert.Contains("app/notes/page.tsx", Assert.Single(Warnings(app)));
    }

    public static TheoryData<string, Action<WebApplication>> FormInputsAMissingFieldDoesNotRefuse => new()
    {
        { "init properties", a => a.MapAction("pins.add", ([FromForm] InitPinInput input) => ServerAction.Ok()) },
        { "text fields only", a => a.MapAction("auth.login", ([FromForm] SignInInput input) => ServerAction.Ok()) },
        { "a checkbox of its own", a => a.MapAction("auth.login", ([FromForm] SignInInput input, [FromForm] bool? stay) => ServerAction.Ok()) },
        { "JSON", a => a.MapAction("pins.add", (PinInput input) => ServerAction.Ok()) },
    };

    [Theory]
    [MemberData(nameof(FormInputsAMissingFieldDoesNotRefuse))]
    public async Task FormInputs_ThatAMissingCheckboxDoesNotRefuse_AreNotWarned(string name, Action<WebApplication> map)
    {
        var warnings = await WarningsAsync(["app/page.tsx"], map: map);

        Assert.True(warnings.Count == 0, $"{name}: {string.Join(" | ", warnings)}");
    }

    [Fact]
    public async Task RoutesCommand_ReportsTheWarningsInsteadOfLoggingThem()
    {
        var output = Path.Combine(Path.GetTempPath(), $"netjes-{Guid.NewGuid():N}.json");
        await using var app = await TestApp.StartAsync(
            ["app/[id]/page.tsx", "app/[...rest]/page.tsx", "app/blog/[slug]/page.tsx"],
            map: a => a.MapPageLoader("/blog/[slug]", (string id) => Props(id)),
            configure: o => o.Command = new NetjesCommandOptions { Name = "routes", Output = output },
            services: s => s.AddSingleton(new Netjes.TypeGen.CommandExit(_ => { })));

        var report = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken))!;
        File.Delete(output);
        var warnings = report["warnings"]!.AsArray();

        Assert.Empty(Warnings(app));
        Assert.Equal(["query-binding", "overlap"], warnings.Select(w => (string?)w!["kind"]));
        Assert.Equal(["app/blog/[slug]/page.tsx"], warnings[0]!["files"]!.AsArray().Select(f => (string?)f));
        Assert.Equal(["app/[id]/page.tsx", "app/[...rest]/page.tsx"], warnings[1]!["files"]!.AsArray().Select(f => (string?)f));
        Assert.Contains("'id'", (string?)warnings[0]!["message"]);
        Assert.Contains("app/[id]/page.tsx wins over app/[...rest]/page.tsx", (string?)warnings[1]!["message"]);
    }

    [Fact]
    public async Task RoutesCommand_ReportsAnEndpointThatTiesWithAPage()
    {
        var output = Path.Combine(Path.GetTempPath(), $"netjes-{Guid.NewGuid():N}.json");
        await using var app = await TestApp.StartAsync(
            ["app/docs/[...path]/page.tsx"],
            map: a => a.MapGet("/docs/{**path:regex(\\.md$)}", (string path) => path),
            configure: o => o.Command = new NetjesCommandOptions { Name = "routes", Output = output },
            services: s => s.AddSingleton(new Netjes.TypeGen.CommandExit(_ => { })));

        var report = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken))!;
        File.Delete(output);
        var warnings = report["warnings"]!.AsArray();

        Assert.Empty(Warnings(app));
        var warning = Assert.Single(warnings)!;
        Assert.Equal("ambiguous-endpoint", (string?)warning["kind"]);
        Assert.Equal(["app/docs/[...path]/page.tsx"], warning["files"]!.AsArray().Select(f => (string?)f));
        Assert.Contains(".WithOrder(-1)", (string?)warning["message"]);
    }

    [Fact]
    public async Task RoutesCommand_ListsTheServerActionEndpoints_ButNotThePagesCatchAll()
    {
        var output = Path.Combine(Path.GetTempPath(), $"netjes-{Guid.NewGuid():N}.json");
        await using var app = await TestApp.StartAsync(
            ["app/page.tsx"],
            map: a => a.MapAction("posts.create", () => ServerAction.Ok()),
            configure: o => o.Command = new NetjesCommandOptions { Name = "routes", Output = output },
            services: s => s.AddSingleton(new Netjes.TypeGen.CommandExit(_ => { })));

        var report = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken))!;
        File.Delete(output);
        var endpoints = report["endpoints"]!.AsArray().Select(e => ((string?)e!["method"], (string?)e["route"])).ToList();

        Assert.Contains(("POST", "/_netjes/actions/posts.create"), endpoints);
        Assert.Contains(("GET", "/_netjes/antiforgery"), endpoints);
        Assert.DoesNotContain(endpoints, e => e.Item2 is null || e.Item2.Contains("{**", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Production_WarnsAtStartupAsWell()
    {
        await using var app = await TestApp.StartAsync([], environment: "Production", prepareRoot: root =>
        {
            Directory.CreateDirectory(Path.Combine(root, "dist", "client", ".vite"));
            File.WriteAllText(Path.Combine(root, "dist", "client", ".vite", "manifest.json"), """
                {
                  "node_modules/netjes/dist/client-entry.js": { "file": "assets/client-entry-AAA.js", "src": "node_modules/netjes/dist/client-entry.js", "isEntry": true },
                  "app/[id]/page.tsx": { "file": "assets/id-BBB.js", "src": "app/[id]/page.tsx", "isDynamicEntry": true },
                  "app/[...rest]/page.tsx": { "file": "assets/rest-CCC.js", "src": "app/[...rest]/page.tsx", "isDynamicEntry": true }
                }
                """);
        });

        Assert.Contains("app/[id]/page.tsx wins over app/[...rest]/page.tsx", Assert.Single(Warnings(app)));
    }

    [Fact]
    public async Task TheLogLevelOfTheCategory_SilencesBothKinds()
    {
        // The opt-out the README documents, for overlaps an app keeps on purpose.
        string[] files = ["app/[id]/page.tsx", "app/[...rest]/page.tsx", "app/blog/[slug]/page.tsx"];
        Action<WebApplication> map = a => a.MapPageLoader("/blog/[slug]", (string id) => Props(id));
        await using (var warned = await TestApp.StartAsync(files, map: map))
        {
            Assert.Equal(2, Warnings(warned).Count);
        }

        await using var app = await TestApp.StartAsync(files, map: map, prepareRoot: root => File.WriteAllText(
            Path.Combine(root, "appsettings.json"),
            """{ "Logging": { "LogLevel": { "Netjes.Routing.RouteDiagnostics": "Error" } } }"""));

        Assert.Empty(Warnings(app));
    }

    /// <summary>A page package that draws its own shell: its own header, navigation and footer around its pages.</summary>
    private static readonly PagePackage ShellPackage = new(TestPagePackage.Name, typeof(TestPagePackage).Assembly) { DrawsItsOwnShell = true };

    /// <summary>The warnings of an app with the page package installed in <c>node_modules</c> and mounted at <paramref name="prefix"/>.</summary>
    private static async Task<IReadOnlyList<string>> PackageWarningsAsync(
        string[] appFiles,
        string[] packageFiles,
        PagePackage? package = null,
        string prefix = "/help",
        Action<PagePackageBuilder>? mount = null,
        Action<WebApplication>? map = null,
        Action<NetjesOptions>? configure = null)
    {
        await using var app = await TestApp.StartAsync(
            appFiles,
            prepareRoot: root => TestPagePackage.Install(root, packageFiles),
            map: a =>
            {
                var mounted = a.MapPagePackage(package ?? TestPagePackage.Descriptor, prefix);
                mount?.Invoke(mounted);
                map?.Invoke(a);
            },
            configure: configure);
        return Warnings(app);
    }

    [Fact]
    public async Task PackageShell_APackageThatDrawsItsOwnShell_UnderARootLayoutWithNoRouteGroupLayout_IsWarnedWithTheFix()
    {
        var warnings = await PackageWarningsAsync(["app/layout.tsx", "app/page.tsx"], ["layout.tsx", "page.tsx"], ShellPackage);

        var warning = Assert.Single(warnings);
        Assert.Contains($"'{TestPagePackage.Name}' draws its own shell", warning);
        Assert.Contains("/help", warning);
        Assert.Contains("app/layout.tsx", warning);
        Assert.Contains("app/(site)/layout.tsx", warning);
    }

    [Theory]
    // The app's chrome is in a route group's layout, so the root layout is likely bare.
    [InlineData(true, new[] { "app/layout.tsx", "app/(site)/layout.tsx", "app/(site)/page.tsx" })]
    [InlineData(true, new[] { "app/layout.tsx", "app/(shop)/layout.tsx", "app/(shop)/cart/page.tsx", "app/about/page.tsx" })]
    // No root layout of the app's: nothing wraps the package's pages.
    [InlineData(true, new[] { "app/page.tsx" })]
    // A package that does not draw its shell renders inside the app's chrome on purpose.
    [InlineData(false, new[] { "app/layout.tsx", "app/page.tsx" })]
    public async Task PackageShell_AnAppWithARouteGroupLayout_OrNoRootLayout_OrAPackageWithoutAShell_IsNotWarned(bool drawsItsShell, string[] appFiles)
    {
        var warnings = await PackageWarningsAsync(appFiles, ["layout.tsx", "page.tsx"], drawsItsShell ? ShellPackage : TestPagePackage.Descriptor);

        Assert.Empty(warnings);
    }

    [Theory]
    // A layout in a group below another folder, or below another group, holds no chrome of the whole app.
    [InlineData("app/(site)/(inner)/layout.tsx", "app/(site)/(inner)/page.tsx")]
    [InlineData("app/blog/(posts)/layout.tsx", "app/blog/(posts)/page.tsx")]
    public async Task PackageShell_ARouteGroupLayoutNotDirectlyBelowTheRoot_StillWarns(string layout, string page)
    {
        var warnings = await PackageWarningsAsync(["app/layout.tsx", layout, page], ["layout.tsx", "page.tsx"], ShellPackage);

        Assert.Contains($"'{TestPagePackage.Name}' draws its own shell", Assert.Single(warnings));
    }

    [Fact]
    public async Task PackageShell_ARouteGroupLayoutOfAPackageMountedAtTheRoot_IsNotTheApps_AndStillWarns()
    {
        var warnings = await PackageWarningsAsync(
            ["app/layout.tsx", "app/about/page.tsx"], ["(center)/layout.tsx", "(center)/faq/page.tsx"], ShellPackage, prefix: "/");

        Assert.Contains("at / render inside app/layout.tsx", Assert.Single(warnings));
    }

    [Fact]
    public async Task ALayoutLoaderUnderBothPrefixesOfAPlacement_IsWarnedAboutOnce_ForAPageAtEither()
    {
        await using var app = await TestApp.StartAsync(
            [],
            prepareRoot: root => TestPagePackage.Install(root, ["layout.tsx", "page.tsx", "people/[id]/page.tsx"]),
            map: a => a.MapPagePackage(TestPagePackage.Descriptor, "/desk", new PagePackagePlacement("/office", ["/people"]))
                .MapLayoutLoader("app", (string? id) => Page.Props(new { id })));

        Assert.Contains("/office/people/[id]", Assert.Single(Warnings(app)));
    }

    /// <summary>A page package whose pages stream.</summary>
    private static readonly PagePackage StreamingPackage = new(TestPagePackage.Name, typeof(TestPagePackage).Assembly) { RequiresNonce = true };

    [Fact]
    public async Task PackageNonce_APackageThatStreams_UnderAPolicyWithoutANonce_IsWarned()
    {
        var warnings = await PackageWarningsAsync(
            ["app/page.tsx"], ["page.tsx"], StreamingPackage,
            configure: o => o.ContentSecurityPolicy = $"script-src 'self' {NetjesContentSecurityPolicy.ScriptHashes}; object-src 'none'");

        var warning = Assert.Single(warnings);
        Assert.Contains($"'{TestPagePackage.Name}'", warning);
        Assert.Contains("NetjesOptions.ContentSecurityPolicy has no {nonce}", warning);
        Assert.Contains("'nonce-{nonce}'", warning);
    }

    [Theory]
    // Scripts follow script-src-elem, else script-src, else default-src.
    [InlineData("default-src 'self'")]
    [InlineData("script-src-elem 'self'; script-src 'self' 'unsafe-inline'")]
    // Next to a hash or a nonce, browsers ignore 'unsafe-inline', and a nonce of the app's own is on no script Netjes streams.
    [InlineData("script-src 'self' 'unsafe-inline' 'sha256-AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA='")]
    [InlineData("script-src 'self' 'nonce-fixed'")]
    // Browsers enforce each policy of a list.
    [InlineData("frame-ancestors 'none', script-src 'self'")]
    public async Task PackageNonce_APackageThatStreams_UnderAnyPolicyThatRefusesInlineScripts_IsWarned(string policy)
    {
        var warnings = await PackageWarningsAsync(
            ["app/page.tsx"], ["page.tsx"], StreamingPackage, configure: o => o.ContentSecurityPolicy = policy);

        Assert.Contains("has no {nonce}", Assert.Single(warnings));
    }

    [Theory]
    [InlineData(true, "script-src 'nonce-{nonce}' 'strict-dynamic'; object-src 'none'")]
    // No policy of Netjes's: nothing it sends refuses the streamed scripts.
    [InlineData(true, null)]
    // A policy that leaves scripts alone, or allows inline ones, refuses nothing that streams.
    [InlineData(true, "frame-ancestors 'none'; base-uri 'self'")]
    [InlineData(true, "script-src 'self' 'unsafe-inline'")]
    [InlineData(true, "default-src 'self' 'unsafe-inline'; img-src *")]
    [InlineData(false, "script-src 'self'")]
    public async Task PackageNonce_APolicyWithANonce_NoPolicy_OrAPackageThatDoesNotStream_IsNotWarned(bool streams, string? policy)
    {
        var warnings = await PackageWarningsAsync(
            ["app/page.tsx"], ["page.tsx"], streams ? StreamingPackage : TestPagePackage.Descriptor,
            configure: o => o.ContentSecurityPolicy = policy);

        Assert.Empty(warnings);
    }

    [Fact]
    public async Task PackageUnmounted_InProduction_APackageInTheClientBuildThatIsNotMounted_IsWarned()
    {
        await using var app = await TestApp.StartAsync(
            [],
            environment: "Production",
            prepareRoot: root => TestPagePackage.WriteBuild(
                root, ["app/page.tsx"], [new(TestPagePackage.Name, ["page.tsx"]), new(TestPagePackage.Other.Name, ["page.tsx"])]),
            map: a => a.MapPagePackage(TestPagePackage.Other, "/status"));

        var warning = Assert.Single(Warnings(app));
        Assert.Contains($"'{TestPagePackage.Name}' is in the client build", warning);
        Assert.Contains("netjes({ packages })", warning);
        Assert.Contains("MapPagePackage", warning);
    }

    [Fact]
    public async Task QueryBinding_APackagesLoaders_AreNotWarnedAboutTheMountsUnboundPrefixParameters()
    {
        // The package is written before anyone picks its prefix, so a value of the prefix is the app's to read.
        var warnings = await PackageWarningsAsync(
            ["app/page.tsx"],
            ["layout.tsx", "page.tsx", "articles/page.tsx"],
            prefix: "/[tenant]/help",
            mount: m =>
            {
                m.MapPageLoader("/articles", (string? q) => Props(q));
                m.MapLayoutLoader("app", (string? theme) => Props(theme));
            });

        Assert.Empty(warnings);
    }

    [Fact]
    public async Task QueryBinding_APackagesLoader_IsStillWarnedAboutItsOwnUnboundRouteParameter_AndNotThePrefixs()
    {
        var warnings = await PackageWarningsAsync(
            ["app/page.tsx"],
            ["articles/[slug]/page.tsx"],
            prefix: "/[tenant]/help",
            mount: m => m.MapPageLoader("/articles/[slug]", (string? q) => Props(q)));

        var warning = Assert.Single(warnings);
        Assert.Contains("route parameter 'slug' of /[tenant]/help/articles/[slug] is bound by no parameter", warning);
        Assert.DoesNotContain("'tenant'", warning);
    }

    [Fact]
    public async Task QueryBinding_AnAppLoaderUnderTheMount_IsStillWarnedAboutThePrefixsParameter()
    {
        var warnings = await PackageWarningsAsync(
            ["app/page.tsx", "app/[tenant]/help/shortcuts/page.tsx"],
            ["page.tsx"],
            prefix: "/[tenant]/help",
            map: a => a.MapPageLoader("/[tenant]/help/shortcuts", (string? q) => Props(q)));

        var warning = Assert.Single(warnings);
        Assert.Contains("app/[tenant]/help/shortcuts/page.tsx", warning);
        Assert.Contains("route parameter 'tenant'", warning);
    }

    [Theory]
    // A package update that adds settings/page.tsx takes /help/settings from the app's page, and the reverse.
    [InlineData(new[] { "app/help/[section]/page.tsx" }, new[] { "page.tsx", "settings/page.tsx" }, $"{TestPagePackage.Name}/app/settings/page.tsx", "app/help/[section]/page.tsx")]
    [InlineData(new[] { "app/help/settings/page.tsx" }, new[] { "page.tsx", "[section]/page.tsx" }, "app/help/settings/page.tsx", $"{TestPagePackage.Name}/app/[section]/page.tsx")]
    public async Task Overlap_ALiteralForAParameter_FromAnotherSource_IsWarnedNamingBothFiles(string[] appFiles, string[] packageFiles, string winner, string loser)
    {
        var warnings = await PackageWarningsAsync(["app/page.tsx", .. appFiles], packageFiles);

        var warning = Assert.Single(warnings);
        Assert.Contains($"{winner} wins over {loser} for URLs like /help/settings", warning);
    }

    [Fact]
    public async Task Overlap_ALiteralForAParameter_InOnePackage_OrInTheAppsOverrideOfItsPage_IsNotWarned()
    {
        var warnings = await PackageWarningsAsync(
            ["app/page.tsx", "app/help/contact/page.tsx"],
            ["page.tsx", "settings/page.tsx", "contact/page.tsx", "[section]/page.tsx"],
            mount: m => m.Override("/help/contact"));

        Assert.Empty(warnings);
    }

    [Fact]
    public void AWarningsMessage_FillsItsHoles_AndReadsDoubledBracesAsOne_AsTheLogDoes()
    {
        var warning = new RouteWarning("package-unmounted", [], "'{Package}' is in netjes({{ packages }}), not {{nonce}}", ["@acme/x"]);

        Assert.Equal("'@acme/x' is in netjes({ packages }), not {nonce}", warning.Message);
    }

    [Fact]
    public async Task PackageUnmounted_InDevelopment_IsNotWarned_SinceNoClientBuildIsRead()
    {
        await using var app = await TestApp.StartAsync(
            ["app/page.tsx"],
            prepareRoot: root =>
            {
                TestPagePackage.Install(root, ["page.tsx"]);
                TestPagePackage.WriteBuild(root, ["app/page.tsx"], [new(TestPagePackage.Name, ["page.tsx"])]);
            });

        Assert.Empty(Warnings(app));
    }

    [Fact]
    public async Task RoutesCommand_ReportsThePackageWarnings_WithTheirKinds_AndBracesAsTheLogWritesThem()
    {
        var output = Path.Combine(Path.GetTempPath(), $"netjes-{Guid.NewGuid():N}.json");
        var package = new PagePackage(TestPagePackage.Name, typeof(TestPagePackage).Assembly) { DrawsItsOwnShell = true, RequiresNonce = true };
        await using var app = await TestApp.StartAsync(
            ["app/layout.tsx", "app/page.tsx"],
            prepareRoot: root => TestPagePackage.Install(root, ["page.tsx"]),
            map: a => a.MapPagePackage(package, "/help"),
            configure: o =>
            {
                o.ContentSecurityPolicy = "script-src 'self'";
                o.Command = new NetjesCommandOptions { Name = "routes", Output = output };
            },
            services: s => s.AddSingleton(new Netjes.TypeGen.CommandExit(_ => { })));

        var report = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken))!;
        File.Delete(output);
        var warnings = report["warnings"]!.AsArray();

        Assert.Equal(["package-shell", "package-nonce"], warnings.Select(w => (string?)w!["kind"]));
        Assert.Equal(["app/layout.tsx"], warnings[0]!["files"]!.AsArray().Select(f => (string?)f));
        Assert.Empty(warnings[1]!["files"]!.AsArray());
        Assert.Contains("has no {nonce}", (string?)warnings[1]!["message"]);
        Assert.Contains("'nonce-{nonce}' in the policy's script-src", (string?)warnings[1]!["message"]);
    }

    private static Delegate NearName(string name) => name switch
    {
        "slg" => (string slg, int page) => Props(slg + page),
        "sulg" => (string sulg, int page) => Props(sulg + page),
        "slugs" => (string slugs, int page) => Props(slugs + page),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    [Fact]
    public async Task MetadataFile_InANestedAppFolder_IsWarnedAndIgnored()
    {
        await using var app = await TestApp.StartAsync(
            ["app/page.tsx", "app/blog/page.tsx", "app/blog/icon.png", "app/(site)/manifest.webmanifest", "app/blog/not-an-icon.png"]);

        var warnings = Warnings(app);
        var nested = await app.GetDocumentAsync("/blog/icon.png");
        await app.GetDocumentAsync("/blog");

        Assert.Equal(2, warnings.Count);
        Assert.Contains(warnings, w => w.StartsWith("app/(site)/manifest.webmanifest is named like a metadata file", StringComparison.Ordinal));
        var warning = Assert.Single(warnings, w => w.Contains("app/blog/icon.png", StringComparison.Ordinal));
        Assert.Contains("only at the root of app/", warning);
        Assert.Contains("app/icon.png", warning); // where it would work
        Assert.Equal(HttpStatusCode.NotFound, nested.StatusCode);
        Assert.Null(app.Renderer.LastPayload["document"]!["head"]);
    }

    [Fact]
    public async Task MetadataFile_InAPagePackage_IsWarnedAndIgnored()
    {
        var warnings = await PackageWarningsAsync(["app/page.tsx"], ["page.tsx", "icon.svg", "guides/apple-icon.png"]);

        Assert.Equal(2, warnings.Count);
        Assert.All(warnings, w => Assert.Contains($"'{TestPagePackage.Name}'", w));
        Assert.Contains(warnings, w => w.Contains($"{TestPagePackage.Name}/app/icon.svg", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains($"{TestPagePackage.Name}/app/guides/apple-icon.png", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MetadataFile_AtTheAppRoot_IsNotWarned()
    {
        var warnings = await WarningsAsync(["app/page.tsx", "app/icon.png", "app/favicon.ico"]);

        Assert.Empty(warnings);
    }
}

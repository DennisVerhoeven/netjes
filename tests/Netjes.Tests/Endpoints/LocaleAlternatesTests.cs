using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Netjes.Tests.Endpoints;

public class LocaleAlternatesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task LocalizedPayload_ListsCulturePathsWithoutTheQueryOrBasePath(bool prefix, bool redirects)
    {
        await using var app = await TestApp.StartAsync(
            ["app/[lang]/posts/[slug]/page.tsx"],
            services: s => s.AddNetjesLocalization(o =>
            {
                o.SupportedCultures = ["en", "nl-BE"];
                o.PrefixDefaultLocale = prefix;
            }),
            configureApp: a => a.UseNetjesLocalization(),
            map: a =>
            {
                if (redirects)
                {
                    a.MapLocaleRedirect();
                }
            },
            pathBase: "/docs");

        var payload = await app.GetDataJsonAsync("/docs/nl-BE/posts/caf%C3%A9?view=full");

        var expected = new JsonObject
        {
            ["en"] = prefix ? "/en/posts/caf%C3%A9" : "/posts/caf%C3%A9",
            ["nl-BE"] = "/nl-BE/posts/caf%C3%A9",
        };
        if (!prefix || redirects)
        {
            expected["x-default"] = "/posts/caf%C3%A9";
        }

        Assert.True(JsonNode.DeepEquals(expected, payload["localeAlternates"]), payload["localeAlternates"]?.ToJsonString());
    }

    [Theory]
    [InlineData("/about", HttpStatusCode.OK)]
    [InlineData("/nl/missing", HttpStatusCode.NotFound)]
    [InlineData("/nl/not-found", HttpStatusCode.NotFound)]
    [InlineData("/nl/error", HttpStatusCode.InternalServerError)]
    public async Task OnlySuccessfulLocalizedPagesHaveAlternates(string url, HttpStatusCode status)
    {
        await using var app = await TestApp.StartAsync(
            ["app/about/page.tsx", "app/[lang]/not-found/page.tsx", "app/[lang]/error/page.tsx"],
            services: s => s.AddNetjesLocalization(o => o.SupportedCultures = ["en", "nl"]),
            configureApp: a => a.UseNetjesLocalization(),
            map: a =>
            {
                a.MapPageLoader("/[lang]/not-found", Page.NotFound);
                a.MapPageLoader("/[lang]/error", PageResult () => throw new InvalidOperationException("Page failed"));
            });

        using var response = await app.GetDataAsync(url);

        Assert.Equal(status, response.StatusCode);
        var payload = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!.AsObject();
        Assert.False(payload.ContainsKey("localeAlternates"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAppEndpointAtTheBarePath_KeepsTheDefaultCulturePrefixed(bool prefix)
    {
        await using var app = await TestApp.StartAsync(
            ["app/[lang]/about/page.tsx"],
            services: s => s.AddNetjesLocalization(o =>
            {
                o.SupportedCultures = ["en", "nl"];
                o.PrefixDefaultLocale = prefix;
            }),
            configureApp: a => a.UseNetjesLocalization(),
            map: a =>
            {
                a.MapGet("/about", () => "An app endpoint");
                a.MapLocaleRedirect();
                a.MapSitemap(new Uri("https://site.example"));
            });

        var payload = await app.GetDataJsonAsync("/nl/about");
        var sitemap = await app.Client.GetStringAsync("/sitemap.xml", Ct);

        Assert.DoesNotContain("hreflang=\"x-default\"", sitemap);
        Assert.Contains("<loc>https://site.example/en/about</loc>", sitemap);
        var expected = new JsonObject { ["en"] = "/en/about", ["nl"] = "/nl/about" };
        Assert.True(JsonNode.DeepEquals(expected, payload["localeAlternates"]), payload["localeAlternates"]?.ToJsonString());
    }

    [Fact]
    public async Task LocalizedPayload_EscapesLiteralSegments()
    {
        await using var app = await TestApp.StartAsync(
            ["app/[lang]/about us/page.tsx"],
            services: s => s.AddNetjesLocalization(o => o.SupportedCultures = ["en", "nl"]),
            configureApp: a => a.UseNetjesLocalization());

        var payload = await app.GetDataJsonAsync("/nl/about%20us");

        Assert.Equal("/nl/about%20us", (string?)payload["localeAlternates"]?["nl"]);
    }

    [Fact]
    public async Task DisabledAlternates_AreAbsentFromThePayload()
    {
        await using var app = await TestApp.StartAsync(
            ["app/[lang]/about/page.tsx"],
            services: s => s.AddNetjesLocalization(o =>
            {
                o.SupportedCultures = ["en", "nl"];
                o.Alternates = false;
            }),
            configureApp: a => a.UseNetjesLocalization());

        var payload = await app.GetDataJsonAsync("/nl/about");

        Assert.False(payload.AsObject().ContainsKey("localeAlternates"));
    }

    [Fact]
    public async Task APageWithoutMetadata_RendersAlternateLinksInTheDocumentHead()
    {
        string[] pages = ["app/[lang]/about/page.tsx"];
        await using var app = await TestApp.StartAsync(
            [],
            environment: "Production",
            prepareRoot: root =>
            {
                LocaleAlternatesBuild.WriteClientManifest(root, pages);
                LocaleAlternatesBuild.WriteServer(root, pages);
            },
            sidecar: LocaleAlternatesBuild.Sidecar,
            configure: o => o.SiteUrl = new Uri("https://site.example"),
            services: s => s.AddNetjesLocalization(o => o.SupportedCultures = ["en", "nl"]),
            configureApp: a => a.UseNetjesLocalization(),
            pathBase: "/nl");

        using var response = await app.GetDocumentAsync("/nl/en/about");
        var html = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<h1>Localized page</h1>", html);
        Assert.Equal(
            [("en", "https://site.example/nl/en/about"), ("nl", "https://site.example/nl/nl/about")],
            LocaleAlternatesBuild.HeadLinks(html));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Head_OmitsAUrlThatRoutesToAnotherPage(bool prefix)
    {
        string[] pages = ["app/[lang]/reports/page.tsx", "app/[lang]/[slug]/page.tsx"];
        await using var app = await TestApp.StartAsync(
            [],
            environment: "Production",
            prepareRoot: root =>
            {
                LocaleAlternatesBuild.WriteClientManifest(root, pages);
                LocaleAlternatesBuild.WriteServer(root, pages);
            },
            sidecar: LocaleAlternatesBuild.Sidecar,
            configure: o => o.SiteUrl = new Uri("https://site.example"),
            services: s =>
            {
                s.AddNetjesLocalization(o =>
                {
                    o.SupportedCultures = ["en", "nl"];
                    o.PrefixDefaultLocale = prefix;
                });
                UnprefixedDefaultLocaleTests.WithoutTheReportsPageWhere(path => path == "/nl/reports")(s);
            },
            configureApp: a => a.UseNetjesLocalization());

        var dutch = await app.GetDataJsonAsync("/nl/reports");
        Assert.Equal("app/[lang]/[slug]/page.tsx", (string?)dutch["page"]);

        var englishPath = prefix ? "/en/reports" : "/reports";
        using var response = await app.GetDocumentAsync(englishPath);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var links = LocaleAlternatesBuild.HeadLinks(await response.Content.ReadAsStringAsync(Ct));
        (string, string)[] expected = prefix
            ? [("en", $"https://site.example{englishPath}")]
            : [("en", $"https://site.example{englishPath}"), ("x-default", $"https://site.example{englishPath}")];
        Assert.Equal(expected, links);
    }
}

internal static partial class LocaleAlternatesBuild
{
    private static readonly string Repo = FindRepo();

    public static string Sidecar => Path.Combine(Repo, "packages", "netjes", "sidecar", "server.mjs");

    public static void WriteClientManifest(string root, IEnumerable<string> pages)
    {
        var manifest = Path.Combine(root, "dist", "client", ".vite");
        Directory.CreateDirectory(manifest);
        var entries = pages.Select((page, i) => $$"""
            "{{page}}": { "file": "assets/page{{i}}.js", "src": "{{page}}", "isDynamicEntry": true }
            """);
        File.WriteAllText(Path.Combine(manifest, "manifest.json"), $$"""
            {
              "node_modules/netjes/dist/client-entry.js": { "file": "assets/client.js", "src": "node_modules/netjes/dist/client-entry.js", "isEntry": true },
              {{string.Join(",\n", entries)}}
            }
            """);
    }

    public static void WriteServer(string root, IEnumerable<string> pages)
    {
        var server = Path.Combine(root, "dist", "server");
        Directory.CreateDirectory(server);
        File.WriteAllText(Path.Combine(root, "package.json"), """{ "type": "module" }""");
        var react = new Uri(Path.Combine(Repo, "node_modules", "react", "index.js")).AbsoluteUri;
        var renderer = new Uri(Path.Combine(Repo, "packages", "netjes", "dist", "server-render.js")).AbsoluteUri;
        var modules = string.Join(",\n", pages.Select(page => $"'/{page}': async () => ({{ default: Page }})"));
        File.WriteAllText(Path.Combine(server, "server-entry.js"), $$"""
            import { registerHooks } from 'node:module';
            import React from '{{react}}';
            const virtual = {
              'virtual:netjes/query': 'export const QueryShell = undefined;',
              'virtual:netjes/pages': 'export const pages = {}; export const appDir = "app"; export const packages = [];',
            };
            registerHooks({
              resolve(specifier, context, next) {
                return specifier in virtual
                  ? { url: 'data:text/javascript,' + encodeURIComponent(virtual[specifier]), shortCircuit: true }
                  : next(specifier, context);
              },
            });
            const { createServerRenderer } = await import('{{renderer}}');
            function Page() { return React.createElement('h1', null, 'Localized page'); }
            export const { render, renderToStream } = createServerRenderer({ {{modules}} });
            """);
    }

    public static (string Locale, string Href)[] HeadLinks(string html)
    {
        var head = html[..html.IndexOf("</head>", StringComparison.Ordinal)];
        return [.. AlternateLink().Matches(head).Select(match => (match.Groups[1].Value, match.Groups[2].Value))];
    }

    [GeneratedRegex("""<link rel="alternate" hrefLang="([^"]+)" href="([^"]+)"[^>]*>""")]
    private static partial Regex AlternateLink();

    private static string FindRepo()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Netjes.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Repository root not found.");
    }
}

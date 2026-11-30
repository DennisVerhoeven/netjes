using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Netjes.Tests.Endpoints;

/// <summary>
/// <c>MapLocaleRedirect</c> in the default prefix mode: a URL without a locale that a localized page answers once a
/// locale is in front of it gets a 307 to the visitor's locale.
/// </summary>
public class LocaleRedirectTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Pages = ["app/[lang]/page.tsx", "app/[lang]/about/page.tsx", "app/[lang]/docs/[slug]/page.tsx"];

    private static Task<TestApp> StartAsync(
        bool redirect = true, string? cookie = null, string? pathBase = null, string[]? files = null, bool kestrel = false,
        Action<WebApplication>? beforeNetjes = null) =>
        TestApp.StartAsync(
            files ?? Pages,
            services: s => s.AddNetjesLocalization(o =>
            {
                o.SupportedCultures = ["en", "nl"];
                o.LocaleCookie = cookie;
            }),
            configureApp: a => a.UseNetjesLocalization(),
            map: a =>
            {
                if (redirect)
                {
                    a.MapLocaleRedirect();
                }

                a.MapGet("/api/ping", () => "pong");
                a.MapPost("/api/ping", () => "posted");
            },
            pathBase: pathBase,
            kestrel: kestrel,
            beforeNetjes: beforeNetjes);

    private static Task<HttpResponseMessage> SendAsync(
        TestApp app, string url, string? acceptLanguage = "nl-BE,nl;q=0.9", HttpMethod? method = null, string? cookie = null, bool data = false)
    {
        var request = new HttpRequestMessage(method ?? HttpMethod.Get, url);
        if (acceptLanguage is not null)
        {
            request.Headers.Add("Accept-Language", acceptLanguage);
        }

        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        if (data)
        {
            request.Headers.Add(NetjesHeaders.Data, "1");
        }

        return app.Client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task AUrlWithoutALocale_RedirectsToTheVisitorsLocale()
    {
        await using var app = await StartAsync();

        var about = await SendAsync(app, "/about", acceptLanguage: "nl-BE");
        var slug = await SendAsync(app, "/docs/start", acceptLanguage: "de-DE,de;q=0.9");

        Assert.Equal(HttpStatusCode.TemporaryRedirect, about.StatusCode);
        Assert.Equal("/nl/about", about.Headers.Location?.ToString());
        Assert.Contains("Accept-Language", about.Headers.Vary);
        Assert.DoesNotContain("Cookie", about.Headers.Vary);
        Assert.Equal(HttpStatusCode.TemporaryRedirect, slug.StatusCode);
        Assert.Equal("/en/docs/start", slug.Headers.Location?.ToString());
    }

    [Fact]
    public async Task TheRedirect_KeepsTheQueryAndTheBasePath()
    {
        await using var app = await StartAsync(pathBase: "/base");

        var response = await SendAsync(app, "/base/about?tab=team&q=a%20b");

        Assert.Equal(HttpStatusCode.TemporaryRedirect, response.StatusCode);
        Assert.Equal("/base/nl/about?tab=team&q=a%20b", response.Headers.Location?.ToString());
    }

    [Fact]
    public async Task AClientNavigation_GetsTheRedirectPayload()
    {
        await using var app = await StartAsync();

        var response = await SendAsync(app, "/about", data: true);
        var payload = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("redirect", (string?)payload["kind"]);
        Assert.Equal("/nl/about", (string?)payload["location"]);
        Assert.Contains("Accept-Language", response.Headers.Vary);
    }

    [Fact]
    public async Task Head_IsRedirectedAsGet()
    {
        await using var app = await StartAsync();

        var response = await SendAsync(app, "/about", method: HttpMethod.Head);

        Assert.Equal(HttpStatusCode.TemporaryRedirect, response.StatusCode);
        Assert.Equal("/nl/about", response.Headers.Location?.ToString());
    }

    [Fact]
    public async Task APost_IsNotRedirected()
    {
        await using var app = await StartAsync();

        var response = await SendAsync(app, "/about", method: HttpMethod.Post);

        Assert.NotEqual(HttpStatusCode.TemporaryRedirect, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task TheAppsOwnEndpoints_AreLeftAlone()
    {
        // A localized catch-all answers /nl/api/ping too.
        await using var app = await StartAsync(files: [.. Pages, "app/[lang]/[...rest]/page.tsx"]);

        var get = await SendAsync(app, "/api/ping");
        var post = await SendAsync(app, "/api/ping", method: HttpMethod.Post);

        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal("pong", await get.Content.ReadAsStringAsync(Ct));
        Assert.Equal("posted", await post.Content.ReadAsStringAsync(Ct));
    }

    [Theory]
    [InlineData("/docs/start.md")]
    [InlineData("/_netjes/missing")]
    public async Task AUrlNoLocalizedPageAnswers_OrAFile_KeepsItsNotFound(string url)
    {
        await using var app = await StartAsync(files: [.. Pages, "app/[lang]/[...rest]/page.tsx"]);

        var response = await SendAsync(app, url);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task AUrlWithNoLocalizedPage_KeepsItsNotFound()
    {
        await using var app = await StartAsync();

        var response = await SendAsync(app, "/docs/start/deeper");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task TheLocaleCookie_WinsOverAcceptLanguage_AndIsVariedOn()
    {
        await using var app = await StartAsync(cookie: "locale");

        var chosen = await SendAsync(app, "/about", acceptLanguage: "en", cookie: "locale=nl");
        var unsupported = await SendAsync(app, "/about", acceptLanguage: "nl", cookie: "locale=xx");

        Assert.Equal("/nl/about", chosen.Headers.Location?.ToString());
        Assert.Contains("Accept-Language", chosen.Headers.Vary);
        Assert.Contains("Cookie", chosen.Headers.Vary);
        Assert.Equal("/nl/about", unsupported.Headers.Location?.ToString());
    }

    [Fact]
    public async Task WithoutTheCookieOption_ACookieIsIgnored()
    {
        await using var app = await StartAsync();

        var response = await SendAsync(app, "/about", acceptLanguage: "en", cookie: "locale=nl");

        Assert.Equal("/en/about", response.Headers.Location?.ToString());
    }

    [Fact]
    public async Task TheRoot_FollowsTheCookieToo()
    {
        await using var app = await StartAsync(cookie: "locale");

        var response = await SendAsync(app, "/", acceptLanguage: "en", cookie: "locale=nl");

        Assert.Equal("/nl", response.Headers.Location?.ToString());
        Assert.Contains("Cookie", response.Headers.Vary);
    }

    [Fact]
    public async Task AnUnsupportedLocale_StaysNotFound()
    {
        await using var app = await StartAsync();

        var response = await SendAsync(app, "/xx/about");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task ALocaleInAnotherCase_IsNormalised_NotRedirected()
    {
        // A localized catch-all answers /en/NL/about too.
        await using var app = await StartAsync(files: [.. Pages, "app/[lang]/[...rest]/page.tsx"]);

        var response = await SendAsync(app, "/NL/about", acceptLanguage: "en", data: true);
        var payload = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("app/[lang]/about/page.tsx", (string?)payload["page"]);
        Assert.Equal("nl", (string?)payload["locale"]);
    }

    [Fact]
    public async Task WithoutMapLocaleRedirect_AUrlWithoutALocale_IsNotFound_AsBefore()
    {
        await using var app = await StartAsync(redirect: false);

        var response = await SendAsync(app, "/about");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task ARedirect_NeverLeavesTheSite()
    {
        await using var app = await StartAsync(files: ["app/[lang]/[[...rest]]/page.tsx"], kestrel: true, beforeNetjes: TrustsAPrefixHeader);

        string[] targets =
        [
            "//evil.example", "//evil.example/", "/\\evil", "/\\/evil", "/%2F%2Fevil", "/%5Cevil", "/%5C%5Cevil",
            "/\t/evil", "/%09/evil", "/a%00b", "/a\u0001b", "///evil.example",
        ];
        foreach (var target in targets)
        {
            // A document's Location, and the location of a client navigation's redirect payload.
            foreach (var headers in new[] { new[] { "Accept-Language: nl" }, ["Accept-Language: nl", $"{NetjesHeaders.Data}: 1"] })
            {
                var answer = await RawRequests.SendAsync(app, "GET", target, headers);

                RawRequests.AssertStaysOnTheSite(target, answer);
                if (answer.Location is { } location)
                {
                    Assert.StartsWith("/nl/", location);
                }
            }
        }

        // A base path from a header the app trusts from anyone, as X-Forwarded-Prefix is without known proxies: on a
        // path the middleware redirects, and on the root, which MapLocaleRedirect's endpoint answers.
        foreach (var prefix in new[] { "//evil.example", "/\\evil.example", "/%5Cevil.example" })
        {
            foreach (var target in new[] { "/about", "/" })
            {
                foreach (var headers in new[] { new[] { "Accept-Language: nl", $"X-Prefix: {prefix}" }, ["Accept-Language: nl", $"X-Prefix: {prefix}", $"{NetjesHeaders.Data}: 1"] })
                {
                    var answer = await RawRequests.SendAsync(app, "GET", target, headers);

                    RawRequests.AssertStaysOnTheSite(prefix + target, answer);
                }
            }
        }

        // The controls: a plain URL, and the root, are redirected over the same connection kind, in both forms.
        var plain = await RawRequests.SendAsync(app, "GET", "/about", "Accept-Language: nl");
        Assert.Equal(307, plain.Status);
        Assert.Equal("/nl/about", plain.Location);
        Assert.Equal("/nl/about", (await RawRequests.SendAsync(app, "GET", "/about", "Accept-Language: nl", $"{NetjesHeaders.Data}: 1")).Location);
        Assert.Equal("/nl", (await RawRequests.SendAsync(app, "GET", "/", "Accept-Language: nl", $"{NetjesHeaders.Data}: 1")).Location);
    }

    [Fact]
    public async Task TheRoot_KeepsTheQuery_AndAClientNavigationGetsTheRedirectPayload()
    {
        await using var app = await StartAsync(pathBase: "/base");

        var document = await SendAsync(app, "/base/?tab=team");
        var data = await SendAsync(app, "/base/?tab=team", data: true);
        var payload = JsonNode.Parse(await data.Content.ReadAsStringAsync(Ct))!;

        Assert.Equal(HttpStatusCode.TemporaryRedirect, document.StatusCode);
        Assert.Equal("/base/nl?tab=team", document.Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.OK, data.StatusCode);
        Assert.Equal("redirect", (string?)payload["kind"]);
        Assert.Equal("/base/nl?tab=team", (string?)payload["location"]);
        Assert.Contains("Accept-Language", data.Headers.Vary);
        // A document and a payload share the URL: caches keep them apart.
        Assert.Contains(NetjesHeaders.Data, data.Headers.Vary);
        Assert.Contains(NetjesHeaders.Segments, data.Headers.Vary);
    }

    [Fact]
    public async Task TheRoot_EscapesTheBasePath_AsTheServerReadsIt()
    {
        await using var app = await StartAsync(pathBase: "/caf\u00e9 b");

        var response = await SendAsync(app, "/caf%C3%A9%20b/");

        Assert.Equal(HttpStatusCode.TemporaryRedirect, response.StatusCode);
        Assert.Equal("/caf%C3%A9%20b/nl", response.Headers.Location?.OriginalString);
    }

    [Theory]
    [InlineData("nl-BE", "/nl-BE/about")]
    [InlineData("nl", "/nl/about")]
    [InlineData("nl-NL", "/nl/about")]
    public async Task AnExactCulture_WinsOverItsLanguage_WhereverItIsListed(string acceptLanguage, string location)
    {
        await using var app = await TestApp.StartAsync(
            Pages,
            services: s => s.AddNetjesLocalization(o => o.SupportedCultures = ["en", "nl", "nl-BE"]),
            configureApp: a => a.UseNetjesLocalization(),
            map: a => a.MapLocaleRedirect());

        var response = await SendAsync(app, "/about", acceptLanguage: acceptLanguage);

        Assert.Equal(location, response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task TheCookie_IsFollowedOnlyWhenItNamesASupportedCulture()
    {
        await using var app = await StartAsync(cookie: "locale");

        // nl-BE is not supported: the cookie is no choice, and Accept-Language decides.
        var regional = await SendAsync(app, "/about", acceptLanguage: "en", cookie: "locale=nl-BE");
        var cased = await SendAsync(app, "/about", acceptLanguage: "en", cookie: "locale=NL");

        Assert.Equal("/en/about", regional.Headers.Location?.OriginalString);
        Assert.Equal("/nl/about", cased.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task APathAPagesConstraintRefuses_IsNotRedirected()
    {
        // A catch-all takes at least one segment: /en/docs is a 404, so /docs is one too.
        await using var app = await StartAsync(files: ["app/[lang]/docs/[...rest]/page.tsx"]);

        var bare = await SendAsync(app, "/docs");
        var below = await SendAsync(app, "/docs/start");

        Assert.Equal(HttpStatusCode.NotFound, bare.StatusCode);
        Assert.Null(bare.Headers.Location);
        Assert.Equal("/nl/docs/start", below.Headers.Location?.OriginalString);
    }

    internal static void TrustsAPrefixHeader(WebApplication app) =>
        app.Use((http, next) =>
        {
            if (http.Request.Headers["X-Prefix"] is [{ Length: > 0 } prefix])
            {
                http.Request.PathBase = prefix;
            }

            return next(http);
        });

    [Fact]
    public async Task APercentEscape_GoesBackAsTheServerReadIt()
    {
        // %2541 is the value %41, not A: the location must not let the client decode it twice.
        await using var app = await StartAsync(files: ["app/[lang]/[[...rest]]/page.tsx"], kestrel: true);

        var answer = await RawRequests.SendAsync(app, "GET", "/caf%C3%A9/%2541", "Accept-Language: nl");

        Assert.Equal(307, answer.Status);
        Assert.Equal("/nl/caf%C3%A9/%2541", answer.Location);
    }
}

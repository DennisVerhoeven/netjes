using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Matching;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Netjes.Tests.Endpoints;

/// <summary>
/// <c>PrefixDefaultLocale = false</c>: the default culture's pages answer the URL without the locale, through the
/// pages' own endpoints, and the default culture's prefix is redirected away permanently.
/// </summary>
public class UnprefixedDefaultLocaleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Pages = ["app/[lang]/page.tsx", "app/[lang]/about/page.tsx", "app/[lang]/contact/page.tsx"];

    private static Task<TestApp> StartAsync(
        string[]? files = null, bool redirect = false, string? cookie = null, Action<WebApplication>? map = null,
        Action<IServiceCollection>? services = null, Action<WebApplication>? configureApp = null, bool kestrel = false,
        string? pathBase = null, Action<WebApplication>? beforeNetjes = null, string environment = "Development", NetjesMode? mode = null) =>
        TestApp.StartAsync(
            files ?? Pages,
            services: s =>
            {
                s.AddNetjesLocalization(o =>
                {
                    o.SupportedCultures = ["en", "nl"];
                    o.PrefixDefaultLocale = false;
                    o.LocaleCookie = cookie;
                });
                services?.Invoke(s);
            },
            configureApp: a =>
            {
                configureApp?.Invoke(a);
                a.UseNetjesLocalization();
            },
            map: a =>
            {
                if (redirect)
                {
                    a.MapLocaleRedirect();
                }

                map?.Invoke(a);
            },
            kestrel: kestrel,
            pathBase: pathBase,
            beforeNetjes: beforeNetjes,
            environment: environment,
            mode: mode);

    private static Task<HttpResponseMessage> SendAsync(
        TestApp app, string url, string? acceptLanguage = null, bool data = false, string? cookie = null, HttpMethod? method = null)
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

    private static async Task<JsonNode> JsonOf(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;

    [Fact]
    public async Task TheUrlWithoutALocale_RendersTheDefaultCulture()
    {
        await using var app = await StartAsync(map: a => a.MapPageLoader("/[lang]/about", (string lang) => Page.Props(new { Lang = lang })));

        var payload = await JsonOf(await SendAsync(app, "/about?tab=team", data: true));
        var document = await SendAsync(app, "/about");

        Assert.Equal("app/[lang]/about/page.tsx", (string?)payload["page"]);
        Assert.Equal("en", (string?)payload["params"]!["lang"]);
        Assert.Equal("en", (string?)payload["props"]!["lang"]);
        Assert.Equal("en", (string?)payload["locale"]);
        Assert.Equal("/about?tab=team", (string?)payload["url"]);
        Assert.Equal(HttpStatusCode.OK, document.StatusCode);
        Assert.Equal("en", (string?)app.Renderer.LastPayload["document"]!["lang"]);
        Assert.Equal("/about", (string?)app.Renderer.LastPayload["url"]);
    }

    [Fact]
    public async Task AnotherCulture_KeepsItsPrefix()
    {
        await using var app = await StartAsync();

        var payload = await JsonOf(await SendAsync(app, "/nl/about", data: true));

        Assert.Equal("nl", (string?)payload["locale"]);
        Assert.Equal("/nl/about", (string?)payload["url"]);
    }

    [Theory]
    [InlineData("/en/about", "/about")]
    [InlineData("/EN/about", "/about")]
    [InlineData("/En/about?tab=team", "/about?tab=team")]
    [InlineData("/en", "/")]
    [InlineData("/EN", "/")]
    public async Task TheDefaultCulturesPrefix_RedirectsPermanentlyToTheUrlWithout(string url, string location)
    {
        await using var app = await StartAsync();

        var document = await SendAsync(app, url);
        var data = await SendAsync(app, url, data: true);
        var head = await SendAsync(app, url, method: HttpMethod.Head);

        Assert.Equal(HttpStatusCode.PermanentRedirect, document.StatusCode);
        Assert.Equal(location, document.Headers.Location?.OriginalString);
        Assert.Equal("redirect", (string?)(await JsonOf(data))["kind"]);
        Assert.Equal(location, (string?)(await JsonOf(data))["location"]);
        Assert.Equal(HttpStatusCode.PermanentRedirect, head.StatusCode);
    }

    [Fact]
    public async Task ThePermanentRedirect_KeepsTheBasePath()
    {
        await using var app = await StartAsync(pathBase: "/base");

        var about = await SendAsync(app, "/base/en/about?q=1");
        var home = await SendAsync(app, "/base/en");
        var rendered = await JsonOf(await SendAsync(app, "/base/about", data: true));

        Assert.Equal("/base/about?q=1", about.Headers.Location?.OriginalString);
        Assert.Equal("/base/", home.Headers.Location?.OriginalString);
        Assert.Equal("/base/about", (string?)rendered["url"]);
    }

    [Fact]
    public async Task WithTheRedirect_AVisitorOfAnotherLocale_IsSentThere_AndTheDefaultRenders()
    {
        await using var app = await StartAsync(redirect: true);

        var dutch = await SendAsync(app, "/about?tab=team", acceptLanguage: "nl-BE,nl;q=0.9");
        var dutchHome = await SendAsync(app, "/", acceptLanguage: "nl");
        var dutchNavigation = await SendAsync(app, "/about", acceptLanguage: "nl", data: true);
        var english = await SendAsync(app, "/about", acceptLanguage: "en-GB,en;q=0.9,nl;q=0.5");
        var crawler = await SendAsync(app, "/about");

        Assert.Equal(HttpStatusCode.TemporaryRedirect, dutch.StatusCode);
        Assert.Equal("/nl/about?tab=team", dutch.Headers.Location?.OriginalString);
        Assert.Contains("Accept-Language", dutch.Headers.Vary);
        Assert.Equal("/nl", dutchHome.Headers.Location?.OriginalString);
        Assert.Equal("/nl/about", (string?)(await JsonOf(dutchNavigation))["location"]);
        Assert.Equal(HttpStatusCode.OK, english.StatusCode);
        Assert.Contains("Accept-Language", english.Headers.Vary);
        Assert.DoesNotContain("Cookie", english.Headers.Vary);
        Assert.Equal(HttpStatusCode.OK, crawler.StatusCode);
        Assert.Contains("Accept-Language", crawler.Headers.Vary);
    }

    [Fact]
    public async Task WithTheRedirect_TheCookieWinsAndIsVariedOn()
    {
        await using var app = await StartAsync(redirect: true, cookie: "locale");

        var toDutch = await SendAsync(app, "/about", acceptLanguage: "en", cookie: "locale=nl");
        var stays = await SendAsync(app, "/about", acceptLanguage: "nl", cookie: "locale=en");

        Assert.Equal("/nl/about", toDutch.Headers.Location?.OriginalString);
        Assert.Contains("Cookie", toDutch.Headers.Vary);
        Assert.Equal(HttpStatusCode.OK, stays.StatusCode);
        Assert.Contains("Cookie", stays.Headers.Vary);
        Assert.Contains("Accept-Language", stays.Headers.Vary);
    }

    [Fact]
    public async Task WithoutTheRedirect_TheUrlWithoutALocaleAlwaysRendersTheDefault_AndVariesOnNothing()
    {
        await using var app = await StartAsync();

        var response = await SendAsync(app, "/about", acceptLanguage: "nl");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("Accept-Language", response.Headers.Vary);
        Assert.Equal("en", (string?)app.Renderer.LastPayload["locale"]);
    }

    [Fact]
    public async Task TheRoot_IsTheDefaultHome_AndMapLocaleRedirectDoesNotShadowIt()
    {
        await using var app = await StartAsync(redirect: true);

        var root = await SendAsync(app, "/", acceptLanguage: "en", data: true);
        var payload = await JsonOf(root);

        Assert.Equal(HttpStatusCode.OK, root.StatusCode);
        Assert.Equal("app/[lang]/page.tsx", (string?)payload["page"]);
        Assert.Equal("en", (string?)payload["locale"]);
        Assert.Equal("/", (string?)payload["url"]);
    }

    [Theory]
    [InlineData("/", "app/[lang]/page.tsx", "en", null)]
    [InlineData("/nl", "app/[lang]/page.tsx", "nl", null)]
    [InlineData("/NL", "app/[lang]/page.tsx", "nl", null)]
    [InlineData("/pricing", "app/[lang]/[slug]/page.tsx", "en", "pricing")]
    [InlineData("/nl/pricing", "app/[lang]/[slug]/page.tsx", "nl", "pricing")]
    public async Task ALocaleParameterTakesOnlySupportedCultures_SoASlugBesideItIsNoLocale(string url, string page, string locale, string? slug)
    {
        await using var app = await StartAsync(files: ["app/[lang]/page.tsx", "app/[lang]/[slug]/page.tsx"]);

        var payload = await JsonOf(await SendAsync(app, url, data: true));

        Assert.Equal(page, (string?)payload["page"]);
        Assert.Equal(locale, (string?)payload["locale"]);
        Assert.Equal(slug, (string?)payload["params"]!["slug"]);
    }

    [Fact]
    public async Task AnUnsupportedLocaleWithNoPageWithoutIt_StaysNotFound()
    {
        await using var app = await StartAsync();

        var response = await SendAsync(app, "/xx/about");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("app/about/page.tsx", "app/[lang]/about/page.tsx")]
    [InlineData("app/page.tsx", "app/[lang]/page.tsx")]
    [InlineData("app/[id]/page.tsx", "app/[lang]/[slug]/page.tsx")]
    public async Task APageAtTheUrlOfALocalizedPageWithoutItsLocale_StopsStartup_NamingBoth(string page, string localized)
    {
        var failure = await Assert.ThrowsAsync<Netjes.Routing.RouteConflictException>(() => StartAsync(files: [page, localized]));

        Assert.Contains(page, failure.Message);
        Assert.Contains(localized, failure.Message);
        Assert.Contains("PrefixDefaultLocale", failure.Message);
    }

    [Fact]
    public async Task ACachedPage_StillSendsAnotherLocalesVisitorOn()
    {
        var loads = 0;
        await using var app = await StartAsync(
            redirect: true,
            map: a => a.MapPageLoader("/[lang]/about", (string lang) =>
            {
                loads++;
                return Page.Props(new { Lang = lang });
            }).CachePage(TimeSpan.FromMinutes(5)),
            services: s => s.AddOutputCache(),
            configureApp: a => a.UseOutputCache(),
            environment: "Testing",
            mode: NetjesMode.Development);

        var english = await SendAsync(app, "/about", acceptLanguage: "en", data: true);
        var dutch = await SendAsync(app, "/about", acceptLanguage: "nl", data: true);
        var dutchDocument = await SendAsync(app, "/about", acceptLanguage: "nl");
        var englishAgain = await SendAsync(app, "/about", acceptLanguage: "en", data: true);

        Assert.Equal("en", (string?)(await JsonOf(english))["props"]!["lang"]);
        Assert.Equal("redirect", (string?)(await JsonOf(dutch))["kind"]);
        Assert.Equal(HttpStatusCode.TemporaryRedirect, dutchDocument.StatusCode);
        Assert.Equal("en", (string?)(await JsonOf(englishAgain))["props"]!["lang"]);
        Assert.Equal(1, loads);
    }

    [Fact]
    public async Task TheCache_KeysAnUnprefixedPageByTheNegotiatedLocale_NotTheRawHeader()
    {
        var store = new RecordingStore();
        await using var app = await StartAsync(
            redirect: true,
            map: a => a.MapPageLoader("/[lang]/about", (string lang) => Page.Props(new { Lang = lang })).CachePage(TimeSpan.FromMinutes(5)),
            services: s =>
            {
                s.AddOutputCache();
                s.AddSingleton<IOutputCacheStore>(store);
            },
            configureApp: a => a.UseOutputCache(),
            environment: "Testing",
            mode: NetjesMode.Development);

        await SendAsync(app, "/about", acceptLanguage: "en-GB,x-made-up;q=0.5", data: true);
        await SendAsync(app, "/nl/about", acceptLanguage: "en-GB", data: true);

        var unprefixed = Assert.Single(store.Keys, k => k.Contains("/about", StringComparison.Ordinal) && !k.Contains("/nl/", StringComparison.Ordinal));
        Assert.Contains("netjes-locale", unprefixed);
        Assert.Contains("=en", unprefixed);
        Assert.DoesNotContain("en-GB", unprefixed);
        Assert.DoesNotContain("x-made-up", unprefixed);
        Assert.DoesNotContain("netjes-locale", Assert.Single(store.Keys, k => k.Contains("/nl/about", StringComparison.Ordinal)));
    }

    /// <summary>An output-cache store that keeps entries in memory and records the key of each.</summary>
    private sealed class RecordingStore : IOutputCacheStore
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> _entries = new();

        public IReadOnlyCollection<string> Keys => [.. _entries.Keys];

        public ValueTask EvictByTagAsync(string tag, CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public ValueTask<byte[]?> GetAsync(string key, CancellationToken cancellationToken) =>
            ValueTask.FromResult(_entries.TryGetValue(key, out var value) ? value : null);

        public ValueTask SetAsync(string key, byte[] value, string[]? tags, TimeSpan validFor, CancellationToken cancellationToken)
        {
            _entries[key] = value;
            return ValueTask.CompletedTask;
        }
    }

    public sealed record NoteInput
    {
        [Required(ErrorMessage = "Write something.")]
        public string? Text { get; init; }
    }

    private static Task<TestApp> StartWithHandlersAsync(List<string?> saved) =>
        StartAsync(
            files: [.. Pages, "app/sign-in/page.tsx"],
            map: a =>
            {
                a.MapPageLoader("/[lang]/about", (ClaimsPrincipal user, string lang) =>
                    Page.Props(new { User = user.FindFirstValue(ClaimTypes.NameIdentifier), Lang = lang })).RequireAuthorization();
                a.MapPageAction("/[lang]/about", ([FromForm] NoteInput input) =>
                {
                    saved.Add(input.Text);
                    return Page.Redirect("/about");
                }).RequireAuthorization();
            },
            services: s => s.AddAuthorization().AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, SignInHandler>("Test", null),
            // Ahead of the antiforgery middleware, which checks the token against the signed-in user.
            beforeNetjes: a => a.UseAuthentication(),
            configureApp: a => a.UseAuthorization());

    private static HttpRequestMessage AsAda(HttpMethod method, string url, bool data = false, HttpContent? content = null, string? cookie = null)
    {
        var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Add(SignInHandler.Header, "ada");
        if (data)
        {
            request.Headers.Add(NetjesHeaders.Data, "1");
        }

        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        return request;
    }

    [Fact]
    public async Task TheUrlWithoutALocale_RunsThePagesLoader_WithItsAuthorization()
    {
        await using var app = await StartWithHandlersAsync([]);

        var payload = await JsonOf(await app.Client.SendAsync(AsAda(HttpMethod.Get, "/about", data: true), Ct));
        var document = await app.Client.SendAsync(AsAda(HttpMethod.Get, "/about"), Ct);
        var signedOut = await SendAsync(app, "/about");
        var signedOutPrefixed = await SendAsync(app, "/nl/about");
        var signedOutNavigation = await SendAsync(app, "/about", data: true);

        Assert.Equal("ada", (string?)payload["props"]!["user"]);
        Assert.Equal("en", (string?)payload["props"]!["lang"]);
        Assert.Equal(HttpStatusCode.OK, document.StatusCode);
        Assert.Equal("ada", (string?)app.Renderer.LastPayload["props"]!["user"]);
        // The same sign-in redirect as the prefixed URL gets, coming back to the URL the visitor asked for.
        Assert.Equal(signedOutPrefixed.StatusCode, signedOut.StatusCode);
        Assert.Equal(HttpStatusCode.TemporaryRedirect, signedOut.StatusCode);
        Assert.Equal("/sign-in?returnUrl=%2Fabout", signedOut.Headers.Location?.OriginalString);
        Assert.Equal("/sign-in?returnUrl=%2Fnl%2Fabout", signedOutPrefixed.Headers.Location?.OriginalString);
        Assert.Equal("/sign-in?returnUrl=%2Fabout", (string?)(await JsonOf(signedOutNavigation))["location"]);
    }

    [Fact]
    public async Task AFilePageBesideThem_StillRenders()
    {
        await using var app = await StartWithHandlersAsync([]);

        var payload = await JsonOf(await SendAsync(app, "/contact", data: true));

        Assert.Equal("app/[lang]/contact/page.tsx", (string?)payload["page"]);
        Assert.Equal("en", (string?)payload["locale"]);
        Assert.Equal("/contact", (string?)payload["url"]);
    }

    private sealed record Token(string Cookie, string Field, string Value);

    private static async Task<Token> TokenAsync(TestApp app, string url)
    {
        var response = await app.Client.SendAsync(AsAda(HttpMethod.Get, url, data: true), Ct);
        var antiforgery = (await JsonOf(response))["antiforgery"]!;
        return new Token(
            string.Join("; ", response.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0])),
            (string)antiforgery["formFieldName"]!,
            (string)antiforgery["requestToken"]!);
    }

    private static HttpRequestMessage Post(string url, Token? token, string text, bool data) =>
        AsAda(
            HttpMethod.Post, url, data,
            new FormUrlEncodedContent(token is null ? [new("text", text)] : [new(token.Field, token.Value), new("text", text)]),
            token?.Cookie);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APostToTheUrlWithoutALocale_RunsThePagesAction_AsAtThePrefixedUrl(bool data)
    {
        var saved = new List<string?>();
        await using var app = await StartWithHandlersAsync(saved);
        var token = await TokenAsync(app, "/about");

        var unprefixed = await app.Client.SendAsync(Post("/about", token, "Milk", data), Ct);
        var prefixed = await app.Client.SendAsync(Post("/nl/about", token, "Eggs", data), Ct);

        Assert.Equal(["Milk", "Eggs"], saved);
        Assert.Equal(prefixed.StatusCode, unprefixed.StatusCode);
        if (data)
        {
            Assert.Equal("/about", (string?)(await JsonOf(unprefixed))["location"]);
        }
        else
        {
            Assert.Equal(HttpStatusCode.SeeOther, unprefixed.StatusCode);
            Assert.Equal("/about", unprefixed.Headers.Location?.OriginalString);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARejectedPostToTheUrlWithoutALocale_IsRejectedAsAtThePrefixedUrl(bool data)
    {
        var saved = new List<string?>();
        await using var app = await StartWithHandlersAsync(saved);
        var token = await TokenAsync(app, "/about");

        var invalid = await app.Client.SendAsync(Post("/about", token, "", data), Ct);
        var invalidPage = data ? await JsonOf(invalid) : app.Renderer.LastPayload;
        var invalidPrefixed = await app.Client.SendAsync(Post("/nl/about", token, "", data), Ct);
        var forged = await app.Client.SendAsync(Post("/about", token: null, "Milk", data), Ct);
        var forgedPrefixed = await app.Client.SendAsync(Post("/nl/about", token: null, "Milk", data), Ct);

        Assert.Empty(saved);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        Assert.Equal(invalidPrefixed.StatusCode, invalid.StatusCode);
        Assert.Equal("app/[lang]/about/page.tsx", (string?)invalidPage["page"]);
        Assert.Equal("/about", (string?)invalidPage["url"]);
        Assert.Equal("en", (string?)invalidPage["locale"]);
        Assert.Equal(forgedPrefixed.StatusCode, forged.StatusCode);
        Assert.True(forged.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden, $"{forged.StatusCode}");
    }

    [Fact]
    public async Task NoRedirect_LeavesTheSite()
    {
        await using var app = await StartAsync(
            files: ["app/[lang]/[[...rest]]/page.tsx"], redirect: true, kestrel: true, beforeNetjes: LocaleRedirectTests.TrustsAPrefixHeader);

        string[] rests =
        [
            "//evil.example", "//evil.example/", "/\\evil", "/\\/evil", "/%2F%2Fevil", "/%5Cevil", "/%5C%5Cevil",
            "/\t/evil", "/%09/evil", "/a%00b", "/a\u0001b", "///evil.example",
        ];
        foreach (var rest in rests)
        {
            // The permanent redirect, which drops the default culture's prefix, and the 307 to another culture.
            foreach (var (target, language) in new[] { ("/en" + rest, "en"), ("/EN" + rest, "en"), (rest, "nl") })
            {
                // A document's Location, and the location of a client navigation's redirect payload.
                RawRequests.AssertStaysOnTheSite(target, await RawRequests.SendAsync(app, "GET", target, $"Accept-Language: {language}"));
                RawRequests.AssertStaysOnTheSite(target, await RawRequests.SendAsync(app, "GET", target, $"Accept-Language: {language}", $"{NetjesHeaders.Data}: 1"));
            }
        }

        foreach (var prefix in new[] { "//evil.example", "/\\evil.example", "/%5Cevil.example" })
        {
            foreach (var (target, language) in new[] { ("/en/about", "en"), ("/en", "en"), ("/about", "nl") })
            {
                RawRequests.AssertStaysOnTheSite(
                    prefix + target, await RawRequests.SendAsync(app, "GET", target, $"Accept-Language: {language}", $"X-Prefix: {prefix}"));
                RawRequests.AssertStaysOnTheSite(
                    prefix + target, await RawRequests.SendAsync(app, "GET", target, $"Accept-Language: {language}", $"X-Prefix: {prefix}", $"{NetjesHeaders.Data}: 1"));
            }
        }

        // The controls, over the same connection kind.
        Assert.Equal("/about", (await RawRequests.SendAsync(app, "GET", "/en/about", "Accept-Language: en")).Location);
        Assert.Equal("/about", (await RawRequests.SendAsync(app, "GET", "/en/about", "Accept-Language: en", $"{NetjesHeaders.Data}: 1")).Location);
        Assert.Equal("/nl/about", (await RawRequests.SendAsync(app, "GET", "/about", "Accept-Language: nl")).Location);
        Assert.Equal("/caf%C3%A9/%2541", (await RawRequests.SendAsync(app, "GET", "/en/caf%C3%A9/%2541", "Accept-Language: en")).Location);
    }

    [Theory]
    [InlineData("/en/nl", "app/[lang]/[slug]/page.tsx", "nl")]
    [InlineData("/en/NL", "app/[lang]/[slug]/page.tsx", "NL")]
    public async Task ThePrefixStays_WhereTheUrlWithoutItWouldBeAnotherLocale(string url, string page, string slug)
    {
        // /en/nl is the default locale's page for the slug "nl"; /nl is the Dutch home.
        await using var app = await StartAsync(files: ["app/[lang]/page.tsx", "app/[lang]/[slug]/page.tsx"]);

        var response = await SendAsync(app, url, data: true);
        var payload = await JsonOf(response);

        Assert.Equal("page", (string?)payload["kind"]);
        Assert.Equal(page, (string?)payload["page"]);
        Assert.Equal("en", (string?)payload["locale"]);
        Assert.Equal(slug, (string?)payload["params"]!["slug"]);
    }

    [Fact]
    public async Task ThePrefixStays_WhereAnotherEndpointTakesTheUrlWithoutIt()
    {
        // /api/ping is the app's own; /en/api/ping is the localized catch-all's.
        await using var app = await StartAsync(
            files: ["app/[lang]/[...rest]/page.tsx"],
            map: a => a.MapGet("/api/ping", () => "pong"));

        var prefixed = await SendAsync(app, "/en/api/ping", data: true);
        var own = await SendAsync(app, "/api/ping");

        Assert.Equal("app/[lang]/[...rest]/page.tsx", (string?)(await JsonOf(prefixed))["page"]);
        Assert.Equal("pong", await own.Content.ReadAsStringAsync(Ct));
    }

    public static TheoryData<string, Action<WebApplication>> EndpointsBesideTheUrlWithoutTheLocale => new()
    {
        { "HEAD only", a => a.MapMethods("/reports", [HttpMethods.Head], (HttpContext http) => Handled(http)) },
        { "an optional constrained value", a => a.MapGet("/reports/{id:int?}", (HttpContext http) => Handled(http)) },
        { "an app fallback", a => a.MapFallback((HttpContext http) => Handled(http)) },
        { "another host", a => a.MapGet("/reports", (HttpContext http) => Handled(http)).RequireHost("www.example") },
        { "an endpoint of the app", a => a.MapGet("/reports", (HttpContext http) => Handled(http)) },
    };

    private static IResult Handled(HttpContext http)
    {
        http.Response.Headers["X-Handler"] = "app";
        return Results.Ok();
    }

    [Theory]
    [MemberData(nameof(EndpointsBesideTheUrlWithoutTheLocale))]
    public async Task ThePermanentRedirect_LeadsOnlyWhereTheSamePageAnswers(string name, Action<WebApplication> map)
    {
        // Whatever routing gives the URL without the locale to, for the request's method and host: the redirect is sent
        // only where that URL answers with the same page.
        await using var app = await StartAsync(files: ["app/[lang]/reports/page.tsx"], map: map);

        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Head })
        {
            var prefixed = await SendAsync(app, "/en/reports", method: method);
            if (prefixed.StatusCode == HttpStatusCode.PermanentRedirect)
            {
                Assert.Equal("/reports", prefixed.Headers.Location?.OriginalString);
                var followed = await SendAsync(app, "/reports", method: method);
                Assert.False(followed.Headers.Contains("X-Handler"), $"{name}: {method} /en/reports went to the app's endpoint");
                Assert.Equal(HttpStatusCode.OK, followed.StatusCode);
            }
            else
            {
                Assert.Equal(HttpStatusCode.OK, prefixed.StatusCode);
                Assert.False(prefixed.Headers.Contains("X-Handler"), $"{name}: {method} /en/reports");
            }
        }
    }

    [Fact]
    public async Task ThePermanentRedirect_IsSent_WhereNoOtherEndpointTakesTheUrl()
    {
        // The control for the theory above: an endpoint for another host, or one for HEAD only, leaves GET /reports to the page.
        await using var app = await StartAsync(
            files: ["app/[lang]/reports/page.tsx"],
            map: a =>
            {
                a.MapGet("/reports", (HttpContext http) => Handled(http)).RequireHost("www.example");
                a.MapMethods("/reports", [HttpMethods.Head], (HttpContext http) => Handled(http));
            });

        var get = await SendAsync(app, "/en/reports");
        var head = await SendAsync(app, "/en/reports", method: HttpMethod.Head);

        Assert.Equal(HttpStatusCode.PermanentRedirect, get.StatusCode);
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
    }

    [Fact]
    public async Task ThePrefixStays_BeforeNetjessOwnPaths()
    {
        await using var app = await StartAsync(files: ["app/[lang]/[...rest]/page.tsx"]);

        var response = await SendAsync(app, "/en/_netjes/example", data: true);

        Assert.Equal("app/[lang]/[...rest]/page.tsx", (string?)(await JsonOf(response))["page"]);
    }

    [Fact]
    public async Task AnEndpointMappedThroughAMountBelowTheLocale_AnswersAtTheMountsUrlWithoutIt()
    {
        await using var app = await TestApp.StartAsync(
            ["app/[lang]/page.tsx"],
            prepareRoot: root => TestPagePackage.Install(root, ["page.tsx"]),
            services: s => s.AddNetjesLocalization(o =>
            {
                o.SupportedCultures = ["en", "nl"];
                o.PrefixDefaultLocale = false;
            }),
            configureApp: a => a.UseNetjesLocalization(),
            map: a =>
            {
                var mount = a.MapPagePackage(TestPagePackage.Descriptor, "/[lang]/help", new PagePackagePlacement("/[lang]/office", ["/people"]));
                mount.MapPost("/messages", (string lang) => "sent in " + lang).DisableAntiforgery();
                mount.GroupFor("/people").MapPost("/people/invite", (string lang) => "invited in " + lang).DisableAntiforgery();
            });

        var unprefixed = await app.Client.PostAsync("/help/messages", null, Ct);
        var dutch = await app.Client.PostAsync("/nl/help/messages", null, Ct);
        var page = await JsonOf(await SendAsync(app, "/help", data: true));
        var mounts = page["mounts"]!;

        Assert.Equal("sent in en", await unprefixed.Content.ReadAsStringAsync(Ct));
        Assert.Equal("sent in nl", await dutch.Content.ReadAsStringAsync(Ct));
        Assert.Equal("/help", (string?)mounts[TestPagePackage.Name]);
        Assert.Equal("/office", (string?)page["placements"]![TestPagePackage.Name]!["url"]);
        Assert.Equal("invited in en", await (await app.Client.PostAsync("/office/people/invite", null, Ct)).Content.ReadAsStringAsync(Ct));
        Assert.Equal("invited in nl", await (await app.Client.PostAsync("/nl/office/people/invite", null, Ct)).Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task AShortCircuitEndpointForAnotherMethod_DoesNotStopTheRedirect()
    {
        await using var app = await StartAsync(
            files: ["app/[lang]/reports/page.tsx"],
            map: a => a.MapPost("/en/reports", (HttpContext http) => Handled(http)).ShortCircuit());

        var prefixed = await SendAsync(app, "/en/reports");
        var followed = await SendAsync(app, "/reports", data: true);

        Assert.Equal(HttpStatusCode.PermanentRedirect, prefixed.StatusCode);
        Assert.Equal("/reports", prefixed.Headers.Location?.OriginalString);
        Assert.Equal("app/[lang]/reports/page.tsx", (string?)(await JsonOf(followed))["page"]);
    }

    public static TheoryData<string, Func<WebApplication, Delegate, IEndpointConventionBuilder>, string> ShortCircuitEndpointsAtTheUrlWithoutTheLocale => new()
    {
        { "for GET", (a, handler) => a.MapGet("/reports", handler), "GET" },
        { "for any method", (a, handler) => a.Map("/reports", handler), "GET" },
        { "for GET, sent in lowercase", (a, handler) => a.MapGet("/reports", handler), "get" },
        { "for a method listed in lowercase", (a, handler) => a.MapMethods("/reports", ["get"], handler), "GET" },
    };

    [Theory]
    [MemberData(nameof(ShortCircuitEndpointsAtTheUrlWithoutTheLocale))]
    public async Task AShortCircuitEndpoint_IsNeverRunToAskWhereAPathGoes(
        string name, Func<WebApplication, Delegate, IEndpointConventionBuilder> map, string method)
    {
        // Routing runs a short-circuit endpoint itself: asking routing about /reports would run it.
        var runs = 0;
        Func<HttpContext, IResult> handler = http =>
        {
            runs++;
            return Handled(http);
        };
        await using var app = await StartAsync(files: ["app/[lang]/reports/page.tsx"], map: a => map(a, handler).ShortCircuit());

        var prefixed = await SendAsync(app, "/en/reports", data: true, method: new HttpMethod(method));
        var asked = runs;
        await SendAsync(app, "/reports", method: new HttpMethod(method));

        Assert.True(asked == 0, $"{name}: run {asked} times to ask where /reports goes");
        Assert.True(runs == 1, $"{name}: a GET /reports did not reach it");
        Assert.Equal("app/[lang]/reports/page.tsx", (string?)(await JsonOf(prefixed))["page"]);
    }

    [Fact]
    public async Task AShortCircuitEndpointAtAnEncodedLiteral_IsNeverRunToAskWhereAPathGoes()
    {
        // /en/x%2541 is the slug x%41, and the URL without the locale is /x%41, the endpoint's literal: not /xA.
        var runs = 0;
        await using var app = await StartAsync(
            files: ["app/[lang]/[slug]/page.tsx"],
            map: a => a.MapGet("/x%41", (HttpContext http) =>
            {
                runs++;
                return Handled(http);
            }).ShortCircuit());

        var prefixed = await JsonOf(await SendAsync(app, "/en/x%2541", data: true));
        var asked = runs;
        await SendAsync(app, "/x%2541");

        Assert.Equal(0, asked);
        Assert.Equal(1, runs);
        Assert.Equal("app/[lang]/[slug]/page.tsx", (string?)prefixed["page"]);
    }

    public static TheoryData<string, string[], bool, string?> ShortCircuitEndpointsAPreflightMayReach => new()
    {
        // Routing gives a CORS preflight to an endpoint that takes preflights for the method it asks about, in any case.
        { "for GET, taking preflights", [HttpMethods.Get], true, "GET" },
        { "for GET, taking preflights, asked in mixed case", [HttpMethods.Get], true, "gEt" },
        // Where nothing for the path takes preflights, routing treats a preflight as a plain OPTIONS.
        { "for OPTIONS, taking none", [HttpMethods.Options], false, "GET" },
        // An OPTIONS with Origin that asks about no method, or an empty one, is no preflight: routing treats it as a plain OPTIONS.
        { "for OPTIONS, taking preflights, asked about no method", [HttpMethods.Delete, HttpMethods.Options], true, null },
        { "for OPTIONS, taking preflights, asked about an empty method", [HttpMethods.Delete, HttpMethods.Options], true, "" },
    };

    [Theory]
    [MemberData(nameof(ShortCircuitEndpointsAPreflightMayReach))]
    public async Task AShortCircuitEndpointAPreflightMayReach_IsNeverRunToAskWhereAPreflightGoes(
        string name, string[] methods, bool takesPreflights, string? asked)
    {
        var runs = 0;
        // Through Kestrel: the test server drops a header with an empty value.
        await using var app = await StartAsync(
            files: ["app/[lang]/reports/page.tsx"],
            kestrel: true,
            map: a => a.Map("/en/reports", (HttpContext http) =>
            {
                runs++;
                return Handled(http);
            }).WithMetadata(new HttpMethodMetadata(methods, acceptCorsPreflight: takesPreflights)).ShortCircuit());
        string[] headers = asked is null
            ? ["Origin: https://app.example"]
            : ["Origin: https://app.example", $"Access-Control-Request-Method: {asked}"];

        await RawRequests.SendAsync(app, "OPTIONS", "/reports", headers);
        var askedRuns = runs;
        await RawRequests.SendAsync(app, "OPTIONS", "/en/reports", headers);

        Assert.True(askedRuns == 0, $"{name}: run {askedRuns} times to ask where /reports goes");
        Assert.True(runs == 1, $"{name}: the preflight for /en/reports did not reach it");
    }

    private static HttpRequestMessage Preflight(string url, string asked = "GET") => Options(url, origin: true, asked);

    private static HttpRequestMessage Options(string url, bool origin, string? asked, HttpMethod? method = null)
    {
        var request = new HttpRequestMessage(method ?? HttpMethod.Options, url);
        if (origin)
        {
            request.Headers.Add("Origin", "https://app.example");
        }

        if (asked is not null)
        {
            request.Headers.Add("Access-Control-Request-Method", asked);
        }

        return request;
    }

    public static TheoryData<string, string[], bool, Func<string, HttpRequestMessage>, string> RequestsAShortCircuitEndpointDoesNotTake => new()
    {
        // An OPTIONS request without both preflight headers is no preflight, so it is the mount's OPTIONS endpoint's.
        { "a plain OPTIONS, beside one that takes preflights", [HttpMethods.Get], true, url => Options(url, origin: false, null), "options in en" },
        { "an OPTIONS with Origin alone, beside one that takes preflights", [HttpMethods.Get], true, url => Options(url, origin: true, null), "options in en" },
        { "an OPTIONS with Access-Control-Request-Method alone, beside one that takes preflights", [HttpMethods.Get], true, url => Options(url, origin: false, "GET"), "options in en" },
        // Only an OPTIONS is a preflight, whatever its headers.
        { "a POST with both preflight headers, beside one that takes preflights", [HttpMethods.Get], true, url => Options(url, origin: true, "GET", HttpMethod.Post), "post in en" },
        // A preflight goes only to an endpoint that takes preflights for the method it asks about: here the mount's.
        { "a preflight, beside one that takes none", [HttpMethods.Get], false, url => Preflight(url), "preflight in en" },
        { "a preflight for POST, beside one that takes preflights for GET", [HttpMethods.Get], true, url => Preflight(url, "POST"), "post in en" },
        // The OPTIONS an endpoint that takes preflights lists is not what a preflight asks about.
        { "a preflight, beside one that takes preflights and lists OPTIONS", [HttpMethods.Delete, HttpMethods.Options], true, url => Preflight(url), "preflight in en" },
    };

    [Theory]
    [MemberData(nameof(RequestsAShortCircuitEndpointDoesNotTake))]
    public async Task ARequestAShortCircuitEndpointDoesNotTake_ReachesTheMountWithoutTheLocale(
        string name, string[] methods, bool takesPreflights, Func<string, HttpRequestMessage> request, string answer)
    {
        await using var app = await TestApp.StartAsync(
            ["app/[lang]/page.tsx"],
            prepareRoot: root => TestPagePackage.Install(root, ["page.tsx"]),
            services: s => s.AddNetjesLocalization(o =>
            {
                o.SupportedCultures = ["en", "nl"];
                o.PrefixDefaultLocale = false;
            }),
            configureApp: a => a.UseNetjesLocalization(),
            map: a =>
            {
                var mount = a.MapPagePackage(TestPagePackage.Descriptor, "/[lang]/help");
                mount.MapMethods("/messages", [HttpMethods.Options], (string lang) => "options in " + lang);
                mount.MapGet("/messages", (string lang) => "preflight in " + lang)
                    .WithMetadata(new HttpMethodMetadata([HttpMethods.Get], acceptCorsPreflight: true));
                mount.MapPost("/messages", (string lang) => "post in " + lang)
                    .WithMetadata(new HttpMethodMetadata([HttpMethods.Post], acceptCorsPreflight: true))
                    .DisableAntiforgery();
                a.Map("/en/help/messages", (HttpContext http) => Handled(http))
                    .WithMetadata(new HttpMethodMetadata(methods, acceptCorsPreflight: takesPreflights))
                    .ShortCircuit();
            });

        var prefixed = await (await app.Client.SendAsync(request("/en/help/messages"), Ct)).Content.ReadAsStringAsync(Ct);
        var unprefixed = await (await app.Client.SendAsync(request("/help/messages"), Ct)).Content.ReadAsStringAsync(Ct);

        Assert.True(prefixed == answer, $"{name}: /en/help/messages answered {prefixed}");
        Assert.True(unprefixed == prefixed, $"{name}: /help/messages answered {unprefixed}");
    }

    [Fact]
    public async Task AnAppFallbackThatTakesTheUrlWithoutTheLocale_KeepsThePrefix()
    {
        // Netjes's not-found fallback leaves file names to an app fallback that takes them.
        await using var app = await StartAsync(
            files: ["app/[lang]/[slug]/page.tsx"],
            map: a => a.MapFallback("{**path}", (HttpContext http) => Handled(http)));

        var prefixed = await SendAsync(app, "/en/report.csv", data: true);

        Assert.Equal("app/[lang]/[slug]/page.tsx", (string?)(await JsonOf(prefixed))["page"]);
        Assert.True((await SendAsync(app, "/report.csv")).Headers.Contains("X-Handler"));
    }

    [Theory]
    [InlineData("/en/_netjes/example")]
    [InlineData("/en/_NetJes/example")]
    public async Task ThePrefixStays_BeforeNetjessOwnPaths_InAnyCase(string url)
    {
        await using var app = await StartAsync(files: ["app/[lang]/[...rest]/page.tsx"]);

        var response = await SendAsync(app, url, data: true);

        Assert.Equal("app/[lang]/[...rest]/page.tsx", (string?)(await JsonOf(response))["page"]);
    }

    [Fact]
    public async Task AVisitorOfAnotherLocale_IsSentOnlyToThatLocalesPage_NeverToAnEndpointAtItsUrl()
    {
        await using var app = await StartAsync(
            files: ["app/[lang]/reports/page.tsx"],
            redirect: true,
            map: a => a.MapGet("/nl/reports", (HttpContext http) => Handled(http)));

        var dutch = await SendAsync(app, "/reports", acceptLanguage: "nl", data: true);

        Assert.Equal("page", (string?)(await JsonOf(dutch))["kind"]);
        Assert.Equal("en", (string?)(await JsonOf(await SendAsync(app, "/reports", acceptLanguage: "nl", data: true)))["locale"]);
    }

    [Fact]
    public async Task AVisitorOfAnotherLocale_GetsTheDefaultLocalesPage_WhereThatLocalesUrlIsAnotherPages()
    {
        // The app's routing policy gives /nl/reports to the slug page: a Dutch visitor of /reports is not sent there.
        await using var app = await StartAsync(
            files: ["app/[lang]/reports/page.tsx", "app/[lang]/[slug]/page.tsx"],
            redirect: true,
            services: WithoutTheReportsPageWhere(path => path.StartsWith("/nl/", StringComparison.Ordinal)));

        var dutch = await JsonOf(await SendAsync(app, "/reports", acceptLanguage: "nl", data: true));
        var there = await JsonOf(await SendAsync(app, "/nl/reports", data: true));

        Assert.Equal("app/[lang]/[slug]/page.tsx", (string?)there["page"]);
        Assert.Equal("page", (string?)dutch["kind"]);
        Assert.Equal("app/[lang]/reports/page.tsx", (string?)dutch["page"]);
        Assert.Equal("en", (string?)dutch["locale"]);
    }

    [Fact]
    public async Task ThePermanentRedirect_IsNotSent_WhereTheUrlWithoutThePrefixIsAnotherPages()
    {
        // The app's routing policy gives /en/reports, spelled so, to the slug page, and /EN/reports to the reports page.
        // /reports is routed as /en/reports, so it is the slug page: /EN/reports keeps its prefix.
        await using var app = await StartAsync(
            files: ["app/[lang]/reports/page.tsx", "app/[lang]/[slug]/page.tsx"],
            services: WithoutTheReportsPageWhere(path => path.StartsWith("/en/", StringComparison.Ordinal)));

        var prefixed = await JsonOf(await SendAsync(app, "/EN/reports", data: true));
        var unprefixed = await JsonOf(await SendAsync(app, "/reports", data: true));

        Assert.Equal("app/[lang]/[slug]/page.tsx", (string?)unprefixed["page"]);
        Assert.Equal("page", (string?)prefixed["kind"]);
        Assert.Equal("app/[lang]/reports/page.tsx", (string?)prefixed["page"]);
    }

    [Fact]
    public async Task TwoEndpointsTiedForThePathWithTheLocale_LeaveTheUrlWithoutItToTheNotFound()
    {
        // Routing cannot choose between them for /en/reports: /reports is given to neither.
        await using var app = await StartAsync(
            files: ["app/[lang]/page.tsx"],
            map: a =>
            {
                for (var i = 0; i < 2; i++)
                {
                    a.MapGet("/en/reports", (HttpContext http) => Handled(http));
                }
            });

        var response = await SendAsync(app, "/reports");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    public static TheoryData<string, Func<Exception>> ErrorsOfTheApp => new()
    {
        { "named as routing's tie", () => new AmbiguousMatchException() },
        { "with the full name of routing's tie", () => new Microsoft.AspNetCore.Routing.Matching.AmbiguousMatchException() },
    };

    [Theory]
    [MemberData(nameof(ErrorsOfTheApp))]
    public async Task AnErrorWhileRoutingIsAsked_IsTheAnswer_WhateverItsName(string name, Func<Exception> error)
    {
        // Only routing's own tie counts as no answer: an error of the app's, one of the same name included, fails the
        // URL without the locale as it fails the URL with it.
        await using var app = await StartAsync(
            files: ["app/[lang]/reports/page.tsx"],
            services: Policy((http, _) =>
            {
                if (http.Request.Path == "/en/reports")
                {
                    throw error();
                }
            }));

        var unprefixed = await SendAsync(app, "/reports");
        var prefixed = await SendAsync(app, "/en/reports");

        Assert.True(prefixed.StatusCode == HttpStatusCode.InternalServerError, $"{name}: /en/reports answered {prefixed.StatusCode}");
        Assert.True(unprefixed.StatusCode == HttpStatusCode.InternalServerError, $"{name}: /reports answered {unprefixed.StatusCode}");
    }

    [Theory]
    [InlineData("/photo/a%2541", "a%41")]
    [InlineData("/photo/a%252Fb", "a%2Fb")]
    public async Task InterceptParams_AtTheUrlWithoutALocale_AreDecodedOnce(string url, string id)
    {
        await using var app = await StartAsync(
            files: ["app/[lang]/layout.tsx", "app/[lang]/page.tsx", "app/[lang]/photo/[id]/page.tsx", "app/[lang]/@modal/(.)photo/[photoId]/page.tsx"]);

        var payload = await JsonOf(await SendAsync(app, url, data: true));

        Assert.Equal(id, (string?)payload["params"]!["id"]);
        Assert.Equal(id, (string?)payload["intercepts"]![0]!["params"]!["photoId"]);
    }

    [Fact]
    public async Task AnAppEndpointBelowTheLocale_IsNotAnsweredWithoutIt()
    {
        // Only a page's endpoints and those mapped through a mount below the locale answer the URL without it.
        await using var app = await StartAsync(
            files: ["app/[lang]/page.tsx"],
            map: a => a.MapPost("/{lang}/feedback", (string lang) => "app " + lang).DisableAntiforgery());

        var unprefixed = await app.Client.PostAsync("/feedback", null, Ct);
        var prefixed = await app.Client.PostAsync("/en/feedback", null, Ct);

        Assert.NotEqual("app en", await unprefixed.Content.ReadAsStringAsync(Ct));
        Assert.Equal("app en", await prefixed.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task AValueBelowAMount_ReachesItsHandlerAsSent_WithOrWithoutTheLocale()
    {
        await using var app = await TestApp.StartAsync(
            ["app/[lang]/page.tsx"],
            prepareRoot: root => TestPagePackage.Install(root, ["page.tsx"]),
            services: s => s.AddNetjesLocalization(o =>
            {
                o.SupportedCultures = ["en", "nl"];
                o.PrefixDefaultLocale = false;
            }),
            configureApp: a => a.UseNetjesLocalization(),
            map: a => a.MapPagePackage(TestPagePackage.Descriptor, "/[lang]/help").MapGet("/labels/{label}", (string label) => "label " + label),
            kestrel: true);

        // %2541 is the value %41, which must not be decoded a second time to A.
        var unprefixed = await RawRequests.SendAsync(app, "GET", "/help/labels/%2541");
        var prefixed = await RawRequests.SendAsync(app, "GET", "/en/help/labels/%2541");

        Assert.Equal("label %41", prefixed.Body);
        Assert.Equal("label %41", unprefixed.Body);
    }

    [Fact]
    public async Task APathAPagesConstraintRefuses_IsNotRoutedWithTheDefaultLocale()
    {
        // A catch-all takes at least one segment: /en/docs is a 404, so /docs is one too.
        await using var app = await StartAsync(files: ["app/[lang]/docs/[...rest]/page.tsx"], redirect: true);

        var bare = await SendAsync(app, "/docs", acceptLanguage: "nl");
        var below = await SendAsync(app, "/docs/start", acceptLanguage: "nl");

        Assert.Equal(HttpStatusCode.NotFound, bare.StatusCode);
        Assert.Null(bare.Headers.Location);
        Assert.Equal("/nl/docs/start", below.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task TheGeneratedFile_HasTheUrlsWithoutTheLocale()
    {
        await using var app = await StartAsync(files: ["app/[lang]/page.tsx", "app/[lang]/about/page.tsx", "app/[lang]/blog/[slug]/page.tsx"]);

        var file = app.App.Services.GetRequiredService<Netjes.TypeGen.TypeScriptGenerator>().Generate();

        Assert.Contains("export const routePatterns = [\"/\", \"/[lang]\", \"/[lang]/about\", \"/[lang]/blog/[slug]\", \"/about\", \"/blog/[slug]\"] as const;", file);
        Assert.Contains("  \"/about\": Record<string, never>;", file);
        Assert.Contains("  \"/blog/[slug]\": { slug: string };", file);
    }

    [Fact]
    public async Task AMountBelowTheLocale_IsAtItsUrlWithoutIt()
    {
        await using var app = await TestApp.StartAsync(
            ["app/[lang]/page.tsx"],
            prepareRoot: root => TestPagePackage.Install(root, ["page.tsx", "x/page.tsx"]),
            services: s => s.AddNetjesLocalization(o =>
            {
                o.SupportedCultures = ["en", "nl"];
                o.PrefixDefaultLocale = false;
            }),
            configureApp: a => a.UseNetjesLocalization(),
            map: a => a.MapPagePackage(TestPagePackage.Descriptor, "/[lang]/help"));

        var unprefixed = await JsonOf(await SendAsync(app, "/help/x", data: true));
        var dutch = await JsonOf(await SendAsync(app, "/nl/help/x", data: true));

        Assert.Equal("/help/x", (string?)unprefixed["url"]);
        Assert.Equal("/help", (string?)unprefixed["mounts"]![TestPagePackage.Name]);
        Assert.Equal("/nl/help", (string?)dutch["mounts"]![TestPagePackage.Name]);
    }

    [Fact]
    public async Task AMountedPageAtAPagesUrlWithoutTheLocale_StopsStartup()
    {
        var failure = await Assert.ThrowsAsync<Netjes.Routing.RouteConflictException>(() => TestApp.StartAsync(
            ["app/help/page.tsx"],
            prepareRoot: root => TestPagePackage.Install(root, ["page.tsx"]),
            services: s => s.AddNetjesLocalization(o =>
            {
                o.SupportedCultures = ["en", "nl"];
                o.PrefixDefaultLocale = false;
            }),
            configureApp: a => a.UseNetjesLocalization(),
            map: a => a.MapPagePackage(TestPagePackage.Descriptor, "/[lang]/help")));

        Assert.Contains("app/help/page.tsx", failure.Message);
        Assert.Contains(TestPagePackage.Name, failure.Message);
    }

    [Fact]
    public async Task AStatusPageRunAgainForAUrlWithoutALocale_IsFoundWithTheDefaultLocale()
    {
        await using var app = await StartAsync(
            files: ["app/[lang]/about/page.tsx", "app/[lang]/status/[code]/page.tsx"],
            map: a => a.MapPageLoader("/[lang]/about", () => TypedResults.NoContent()),
            beforeNetjes: a =>
            {
                a.UseStatusCodePagesWithReExecute("/status/{0}");
                // An empty error from the app's own middleware, which the status code pages run again.
                a.Use(async (http, next) =>
                {
                    await next(http);
                    if (http.Response.StatusCode == StatusCodes.Status204NoContent)
                    {
                        http.Response.StatusCode = StatusCodes.Status410Gone;
                    }
                });
            });

        var unprefixed = await JsonOf(await SendAsync(app, "/about", data: true));
        var prefixed = await JsonOf(await SendAsync(app, "/nl/about", data: true));

        Assert.Equal("app/[lang]/status/[code]/page.tsx", (string?)prefixed["page"]);
        Assert.Equal("app/[lang]/status/[code]/page.tsx", (string?)unprefixed["page"]);
        Assert.Equal("410", (string?)unprefixed["params"]!["code"]);
        Assert.Equal("en", (string?)unprefixed["locale"]);
    }

    [Fact]
    public async Task AnotherSpellingOfTheUrlWithoutALocale_GoesToTheFilesSpelling()
    {
        // The literals of the route after the locale are the ones the URL without it spells.
        await using var app = await StartAsync(kestrel: true);

        Assert.Equal("/about?q=1", (await RawRequests.SendAsync(app, "GET", "/About?q=1")).Location);
        Assert.Equal(200, (await RawRequests.SendAsync(app, "GET", "/about")).Status);
    }

    [Fact]
    public async Task ARouteWarningForTheLocaleRedirectBesideTheRootPage_FollowsTheMode()
    {
        // Without the default prefix, MapLocaleRedirect maps nothing at "/", so it ties with no app/page.tsx.
        await using var app = await StartAsync(files: ["app/page.tsx", "app/[lang]/about/page.tsx"], redirect: true);

        Assert.DoesNotContain(app.Logs, l => l.Category == "Netjes.Routing.RouteDiagnostics" && l.Level == LogLevel.Warning);
        Assert.Equal("app/page.tsx", (string?)(await JsonOf(await SendAsync(app, "/", data: true)))["page"]);
    }

    /// <summary>An app's own routing policy, which routing asks on every request.</summary>
    private sealed class AppPolicy(Action<HttpContext, CandidateSet> apply) : MatcherPolicy, IEndpointSelectorPolicy
    {
        public override int Order => 0;

        public bool AppliesToEndpoints(IReadOnlyList<Endpoint> endpoints) => true;

        public Task ApplyAsync(HttpContext httpContext, CandidateSet candidates)
        {
            apply(httpContext, candidates);
            return Task.CompletedTask;
        }
    }

    private static Action<IServiceCollection> Policy(Action<HttpContext, CandidateSet> apply) =>
        s => s.AddSingleton<MatcherPolicy>(new AppPolicy(apply));

    /// <summary>A policy that takes the endpoints of a route with the literal <c>reports</c> out of routing's choice on the paths it picks.</summary>
    internal static Action<IServiceCollection> WithoutTheReportsPageWhere(Func<string, bool> when, bool documentsOnly = false) => Policy((http, candidates) =>
    {
        if (!when(http.Request.Path.Value ?? "") || (documentsOnly && http.Request.Headers.Accept != "text/html"))
        {
            return;
        }

        for (var i = 0; i < candidates.Count; i++)
        {
            if (candidates[i].Endpoint is RouteEndpoint route
                && route.RoutePattern.PathSegments.Any(s => s.Parts is [RoutePatternLiteralPart { Content: "reports" }]))
            {
                candidates.SetValidity(i, false);
            }
        }
    });

    /// <summary>An app's own exception, named as routing's tie is.</summary>
    private sealed class AmbiguousMatchException : Exception;

    /// <summary>Signs in the user the header names; its challenge is the app's sign-in redirect.</summary>
    private sealed class SignInHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string Header = "X-Test-User";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(
            Request.Headers[Header].ToString() is { Length: > 0 } id
                ? AuthenticateResult.Success(new AuthenticationTicket(
                    new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, id)], "Test")), "Test"))
                : AuthenticateResult.NoResult());

        protected override Task HandleChallengeAsync(AuthenticationProperties properties) => Page.RedirectToSignIn(Context, "/sign-in");
    }
}

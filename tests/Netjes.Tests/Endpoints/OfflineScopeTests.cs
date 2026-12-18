using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Netjes.Tests.Endpoints;

/// <summary>
/// <see cref="NetjesHeaders.OfflineScope"/>: whose pages a service worker may keep. On every page response while any
/// endpoint is <c>AvailableOffline()</c>, from the request's final user, never the user's identifier in clear, and
/// <c>unknown</c> (with nothing marked storable) when the server cannot tell the user apart.
/// </summary>
public class OfflineScopeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Files =
    [
        "app/layout.tsx",
        "app/not-found.tsx",
        "app/kitchen/page.tsx",
        "app/plain/page.tsx",
        "app/staff/page.tsx",
        "app/away/page.tsx",
        "app/account/page.tsx",
    ];

    /// <summary>
    /// The identities of the visitor, from a header: identities separated by <c>|</c>, each a comma-separated list of
    /// <c>type=value</c> claims (<c>nameid</c> for <see cref="ClaimTypes.NameIdentifier"/>, <c>sub</c>, <c>name</c> for
    /// <see cref="ClaimTypes.Name"/>), each identity authenticated.
    /// </summary>
    private sealed class ClaimsHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string Header = "X-Test-Identities";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers[Header].ToString() is not { Length: > 0 } text)
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            if (text == "throw")
            {
                throw new InvalidOperationException("The identity provider is down.");
            }

            var identities = text.Split('|').Select(identity => new ClaimsIdentity(
                identity.Split(',').Select(claim => claim.Split('=', 2)).Select(pair => new Claim(
                    pair[0] switch
                    {
                        "nameid" => ClaimTypes.NameIdentifier,
                        "name" => ClaimTypes.Name,
                        _ => pair[0],
                    },
                    pair[1])),
                "Test"));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identities), Scheme.Name)));
        }
    }

    /// <summary>A scheme of its own that always signs in the user <c>carol</c>.</summary>
    private sealed class CarolHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "carol")], "Carol")), Scheme.Name)));
    }

    /// <summary>Caches every GET, signed in or not, as an app's own policy may.</summary>
    private sealed class CacheEveryone : IOutputCachePolicy
    {
        public ValueTask CacheRequestAsync(OutputCacheContext context, CancellationToken cancellation)
        {
            context.EnableOutputCaching = true;
            context.AllowCacheLookup = true;
            context.AllowCacheStorage = true;
            context.AllowLocking = true;
            context.ResponseExpirationTimeSpan = TimeSpan.FromMinutes(5);
            return ValueTask.CompletedTask;
        }

        public ValueTask ServeFromCacheAsync(OutputCacheContext context, CancellationToken cancellation) => ValueTask.CompletedTask;

        public ValueTask ServeResponseAsync(OutputCacheContext context, CancellationToken cancellation) => ValueTask.CompletedTask;
    }

    /// <summary>A cookie scheme whose challenge redirects to a sign-in page.</summary>
    private const string SignInScheme = "SignIn";

    private static void Authentication(IServiceCollection services) =>
        services.AddAuthorization().AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, ClaimsHandler>("Test", null)
            .AddScheme<AuthenticationSchemeOptions, CarolHandler>("Carol", null)
            .AddCookie(SignInScheme, cookie => cookie.Events.OnRedirectToLogin = context => Page.RedirectToSignIn(context.HttpContext, "/plain"));

    private static void UseAuthentication(WebApplication app)
    {
        app.UseAuthentication();
        app.UseAuthorization();
    }

    private const string PageResponseHeader = "X-Netjes-Page-Response";

    private static Task<TestApp> StartAsync(Action<WebApplication>? map = null, bool offline = true, bool kestrel = false) =>
        TestApp.StartAsync(
            Files,
            map: a =>
            {
                var kitchen = a.MapPageLoader("/kitchen", () => Page.Props());
                if (offline)
                {
                    kitchen.AvailableOffline();
                }

                a.MapPageLoader("/away", () => Page.Redirect("/plain"));
                map?.Invoke(a);
            },
            services: Authentication,
            configureApp: UseAuthentication,
            kestrel: kestrel);

    private static HttpRequestMessage Request(string url, string? identities = null, bool data = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (identities is not null)
        {
            request.Headers.Add(ClaimsHandler.Header, identities);
        }

        if (data)
        {
            request.Headers.Add(NetjesHeaders.Data, "1");
        }

        return request;
    }

    private static async Task<HttpResponseMessage> SendAsync(TestApp app, string url, string? identities = null, bool data = false) =>
        await app.Client.SendAsync(Request(url, identities, data), Ct);

    private static string? Scope(HttpResponseMessage response) =>
        response.Headers.TryGetValues(NetjesHeaders.OfflineScope, out var values) ? values.Single() : null;

    private static async Task<string?> ScopeAsync(TestApp app, string url, string? identities = null, bool data = false) =>
        Scope(await SendAsync(app, url, identities, data));

    /// <summary>A scope of a user's own: what the scopes compared with it are checked against, so a missing header fails.</summary>
    private static string Personal(string? scope)
    {
        Assert.NotNull(scope);
        Assert.Matches("^[A-Za-z0-9_-]{22}$", scope);
        return scope;
    }

    [Fact]
    public async Task ASignedOutVisitor_IsAnon()
    {
        await using var app = await StartAsync();

        Assert.Equal("anon", await ScopeAsync(app, "/kitchen"));
        Assert.Equal("anon", await ScopeAsync(app, "/kitchen", data: true));
    }

    [Theory]
    [InlineData(null, false, true)]
    [InlineData("nameid=ada", false, true)]
    [InlineData("nameid=bob", false, true)]
    [InlineData("nameid=ada|nameid=bob", false, false)]
    [InlineData("nameid=ada", true, false)]
    [InlineData(null, true, false)]
    public async Task PartsCarryTheSameScopeAsWholePages(string? identity, bool available, bool stream)
    {
        await using var app = await TestApp.StartAsync(["app/layout.tsx", "app/page.tsx", "app/plain/page.tsx"],
            services: Authentication, configureApp: UseAuthentication, map: a =>
            {
                a.MapLayoutLoader("/", () => Page.Props());
                a.MapPageLoader("/plain", () => Page.Props()).AvailableOffline();
                var page = a.MapPageLoader("/", () => Page.Props()).AnswerInParts();
                if (available) page.AvailableOffline();
            });
        var scope = await ScopeAsync(app, "/plain", identity, data: true);
        Assert.NotNull(scope);
        using var request = Request("/", identity, data: true);
        request.Headers.Add("X-Netjes-Parts", "1");
        using var response = await app.Client.SendAsync(request, Ct);
        Assert.Equal(scope, Scope(response));
        Assert.False(response.Headers.Contains(PageResponseHeader));
        Assert.Equal(available, response.Headers.Contains(NetjesHeaders.Offline));
        if (stream)
        {
            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.Contains("X-Netjes-Parts", response.Headers.Vary);
            Assert.True(response.Headers.Contains(NetjesHeaders.ServerTime));
            Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
            Assert.StartsWith("{\"kind\":\"layout\"", await response.Content.ReadAsStringAsync(Ct));
        }
        Assert.Equal(stream ? "application/x-ndjson" : "application/json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task AnUnknownVisitorAtTheFirstLayoutGetsAWholePage()
    {
        await using var app = await TestApp.StartAsync(["app/layout.tsx", "app/page.tsx", "app/plain/page.tsx"],
            services: Authentication, configureApp: UseAuthentication, map: a =>
            {
                a.MapLayoutLoader("/", (HttpContext http) =>
                {
                    http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "Reader")], "custom"));
                    return Page.Props();
                });
                a.MapPageLoader("/plain", () => Page.Props()).AvailableOffline();
                a.MapPageLoader("/", () => Page.Props()).AnswerInParts();
            });
        using var request = Request("/", "nameid=ada", data: true);
        request.Headers.Add("X-Netjes-Parts", "1");
        using var response = await app.Client.SendAsync(request, Ct);
        Assert.Equal("unknown", Scope(response));
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task ASignedInUser_HasAScopeOfTheirOwn_TheSameOnEveryRequestAndEveryInstance()
    {
        await using var app = await StartAsync();
        await using var other = await StartAsync();

        var ada = await ScopeAsync(app, "/kitchen", "nameid=ada");
        var adaAgain = await ScopeAsync(app, "/plain", "nameid=ada", data: true);
        var adaElsewhere = await ScopeAsync(other, "/kitchen", "nameid=ada");
        var bob = await ScopeAsync(app, "/kitchen", "nameid=bob");

        Assert.NotNull(ada);
        Assert.NotEqual("anon", ada);
        Assert.NotEqual("unknown", ada);
        Assert.Equal(ada, adaAgain);
        Assert.Equal(ada, adaElsewhere);
        Assert.NotEqual(ada, bob);
    }

    [Theory]
    [InlineData("ada")]
    [InlineData("ada@example.com")]
    [InlineData("4b3f1c2e-0000-4000-8000-000000000001")]
    public async Task TheScope_NeverHoldsTheIdentifierInClear(string id)
    {
        await using var app = await StartAsync();

        var scope = await ScopeAsync(app, "/kitchen", $"nameid={id}");

        Assert.NotNull(scope);
        Assert.Matches("^[A-Za-z0-9_-]{22}$", scope);
        Assert.DoesNotContain(id, scope, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(id)).TrimEnd('='), scope, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NameIdentifierAndSub_HoldingOneValue_GiveOneScope()
    {
        await using var app = await StartAsync();

        var byNameIdentifier = Personal(await ScopeAsync(app, "/kitchen", "nameid=ada"));
        var bySub = await ScopeAsync(app, "/kitchen", "sub=ada");
        var byBoth = await ScopeAsync(app, "/kitchen", "nameid=ada,sub=ada");
        var twoIdentitiesAgreeing = await ScopeAsync(app, "/kitchen", "nameid=ada|sub=ada,name=Ada");
        // An identity without an identifier has no say.
        var besideOneWithout = await ScopeAsync(app, "/kitchen", "nameid=ada|name=Ada");

        Assert.Equal(byNameIdentifier, bySub);
        Assert.Equal(byNameIdentifier, byBoth);
        Assert.Equal(byNameIdentifier, twoIdentitiesAgreeing);
        Assert.Equal(byNameIdentifier, besideOneWithout);
    }

    [Fact]
    public async Task AnIdentitysNameIdentifier_GoesBeforeItsSub()
    {
        await using var app = await StartAsync();

        var ada = Personal(await ScopeAsync(app, "/kitchen", "nameid=ada"));
        var bob = Personal(await ScopeAsync(app, "/kitchen", "nameid=bob"));
        var adaWithAnotherSub = await SendAsync(app, "/kitchen", "nameid=ada,sub=bob");

        Assert.NotEqual(ada, bob);
        Assert.Equal(ada, Scope(adaWithAnotherSub));
        Assert.True(adaWithAnotherSub.Headers.Contains(NetjesHeaders.Offline));
    }

    [Theory]
    // A name is not unique.
    [InlineData("name=Ada")]
    // Two identities that disagree on who this is.
    [InlineData("nameid=ada|nameid=bob")]
    [InlineData("nameid=ada|sub=bob")]
    [InlineData("nameid=ada|nameid=ada,sub=ada|sub=bob")]
    // One identity that disagrees with itself.
    [InlineData("nameid=ada,nameid=bob")]
    [InlineData("sub=ada,sub=bob")]
    // Identifiers are compared as written.
    [InlineData("nameid=ada|nameid=ADA")]
    [InlineData("nameid=ada,nameid=ADA")]
    [InlineData("nameid=ada|sub=ADA")]
    // So are claim types: these are other claims, and leave the visitor without an identifier.
    [InlineData("SUB=ada")]
    [InlineData("HTTP://SCHEMAS.XMLSOAP.ORG/WS/2005/05/IDENTITY/CLAIMS/NAMEIDENTIFIER=ada")]
    public async Task AVisitorTheServerCannotTellApart_IsUnknown_AndNothingIsStorable(string identities)
    {
        await using var app = await StartAsync();

        var document = await SendAsync(app, "/kitchen", identities);
        var payload = await SendAsync(app, "/kitchen", identities, data: true);

        Assert.Equal(HttpStatusCode.OK, document.StatusCode);
        Assert.Equal("unknown", Scope(document));
        Assert.False(document.Headers.Contains(NetjesHeaders.Offline));
        Assert.Equal("unknown", Scope(payload));
        Assert.False(payload.Headers.Contains(NetjesHeaders.Offline));
        // A signed-in user the server can tell apart may store the page.
        Assert.True((await SendAsync(app, "/kitchen", "nameid=ada")).Headers.Contains(NetjesHeaders.Offline));
    }

    [Fact]
    public async Task EveryRenderedPage_CarriesIt_NotFoundPagesAndPayloadsToo()
    {
        await using var app = await StartAsync();

        var notFound = await SendAsync(app, "/nowhere", "nameid=ada");
        var notFoundPayload = await SendAsync(app, "/nowhere", "nameid=ada", data: true);
        var plain = await SendAsync(app, "/plain", "nameid=ada");
        var plainPayload = await SendAsync(app, "/plain", "nameid=ada", data: true);
        var payload = await SendAsync(app, "/kitchen", "nameid=ada", data: true);
        var ada = Personal(await ScopeAsync(app, "/kitchen", "nameid=ada"));

        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
        Assert.All([notFound, notFoundPayload, plain, plainPayload, payload], response => Assert.Equal(ada, Scope(response)));
        Assert.False(plain.Headers.Contains(NetjesHeaders.Offline));
        Assert.True(payload.Headers.Contains(NetjesHeaders.Offline));
    }

    [Fact]
    public async Task AnErrorPage_CarriesIt()
    {
        await using var app = await StartAsync(map: a => a.MapPageLoader("/plain", PageResult () => throw new InvalidOperationException("boom")));

        var error = await SendAsync(app, "/plain", "nameid=ada");

        Assert.Equal(HttpStatusCode.InternalServerError, error.StatusCode);
        Assert.Equal(Personal(await ScopeAsync(app, "/kitchen", "nameid=ada")), Scope(error));
    }

    [Fact]
    public async Task StaticFilesAndOtherEndpoints_DoNotCarryIt()
    {
        await using var app = await TestApp.StartAsync(
            Files,
            prepareRoot: root =>
            {
                Directory.CreateDirectory(Path.Combine(root, "public"));
                File.WriteAllText(Path.Combine(root, "public", "robots.txt"), "User-agent: *");
            },
            map: a =>
            {
                a.MapPageLoader("/kitchen", () => Page.Props()).AvailableOffline();
                a.MapGet("/api/time", () => Results.Ok(new { Now = 1 }));
                // Varies as a page does, but is no page.
                a.MapGet("/api/varies", (HttpContext http) =>
                {
                    http.Response.Headers.Vary = $"{NetjesHeaders.Data}, {NetjesHeaders.Segments}";
                    return Results.Ok(new { Now = 1 });
                });
            });

        var file = await app.Client.GetAsync("/robots.txt", Ct);
        var api = await app.Client.GetAsync("/api/time", Ct);
        var varies = await app.Client.GetAsync("/api/varies", Ct);

        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Null(Scope(file));
        Assert.Equal(HttpStatusCode.OK, api.StatusCode);
        Assert.Null(Scope(api));
        Assert.Equal(HttpStatusCode.OK, varies.StatusCode);
        Assert.Contains(NetjesHeaders.Segments, varies.Headers.Vary);
        Assert.Null(Scope(varies));
    }

    [Fact]
    public async Task WithoutAnyOptedInEndpoint_NoResponseCarriesIt()
    {
        await using var app = await StartAsync(offline: false);

        var page = await SendAsync(app, "/kitchen", "nameid=ada");
        Assert.Null(Scope(page));
        Assert.False(page.Headers.Contains(PageResponseHeader));
        Assert.Null(await ScopeAsync(app, "/kitchen", data: true));
        Assert.Null(await ScopeAsync(app, "/away"));
        Assert.Null(await ScopeAsync(app, "/nowhere"));
    }

    [Fact]
    public async Task APageFromTheOutputCache_CarriesTheCurrentVisitorsScope()
    {
        var loads = 0;
        await using var app = await TestApp.StartAsync(
            Files,
            map: a =>
            {
                a.MapPageLoader("/kitchen", () => Page.Props(new { Load = Interlocked.Increment(ref loads) }))
                    .CacheOutput("everyone")
                    .AvailableOffline();
                a.MapPageLoader("/plain", () => Page.Props());
            },
            services: s =>
            {
                Authentication(s);
                s.AddOutputCache(o => o.AddPolicy("everyone", new CacheEveryone()));
            },
            configureApp: a =>
            {
                UseAuthentication(a);
                a.UseOutputCache();
            },
            environment: "Testing",
            mode: NetjesMode.Development);
        var bob = await ScopeAsync(app, "/plain", "nameid=bob");

        var first = await SendAsync(app, "/kitchen", "nameid=ada");
        var cachedForBob = await SendAsync(app, "/kitchen", "nameid=bob");
        var cachedForAnon = await SendAsync(app, "/kitchen");
        var cachedForUnknown = await SendAsync(app, "/kitchen", "name=Ada");

        Assert.Equal(1, loads);
        Assert.NotEqual(Scope(first), Scope(cachedForBob));
        Assert.Equal(bob, Scope(cachedForBob));
        Assert.Single(cachedForBob.Headers.GetValues(NetjesHeaders.OfflineScope));
        Assert.True(cachedForBob.Headers.Contains(NetjesHeaders.Offline));
        Assert.Equal("anon", Scope(cachedForAnon));
        Assert.Equal("unknown", Scope(cachedForUnknown));
        Assert.False(cachedForUnknown.Headers.Contains(NetjesHeaders.Offline));
    }

    [Fact]
    public async Task TheScope_FollowsTheSchemeTheEndpointsPolicyNames()
    {
        await using var app = await StartAsync(map: a =>
            a.MapPageLoader("/staff", () => Page.Props())
                .RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = "Carol" })
                .AvailableOffline());
        await using var asCarol = await StartAsync();

        var staff = await ScopeAsync(app, "/staff", "nameid=ada");
        var kitchen = await ScopeAsync(app, "/kitchen", "nameid=ada");
        var carol = Personal(await ScopeAsync(asCarol, "/kitchen", "nameid=carol"));

        Assert.Equal(carol, staff);
        Assert.NotEqual(kitchen, staff);
    }

    [Fact]
    public async Task APageAnotherEndpointRenders_FromTheOutputCache_CarriesTheCurrentVisitorsScope()
    {
        var renders = 0;
        await using var app = await TestApp.StartAsync(
            Files,
            map: a =>
            {
                a.MapPageLoader("/kitchen", () => Page.Props()).AvailableOffline();
                a.MapGet("/rendered", () =>
                {
                    Interlocked.Increment(ref renders);
                    return Page.Render("/plain");
                }).CachePage(TimeSpan.FromMinutes(5));
            },
            services: s =>
            {
                Authentication(s);
                s.AddOutputCache();
            },
            configureApp: a =>
            {
                UseAuthentication(a);
                a.UseOutputCache();
            },
            environment: "Testing",
            mode: NetjesMode.Development);

        // CachePage keeps the pages of visitors who are not signed in.
        var first = await SendAsync(app, "/rendered");
        var cached = await SendAsync(app, "/rendered");

        Assert.Equal(1, renders);
        Assert.Equal(HttpStatusCode.OK, cached.StatusCode);
        Assert.Equal("anon", Scope(first));
        Assert.Equal("anon", Scope(cached));
        // What marks a page response in the cache's stored headers never goes out.
        Assert.False(first.Headers.Contains(PageResponseHeader));
        Assert.False(cached.Headers.Contains(PageResponseHeader));
    }

    /// <summary>A redirect, to a URL's other spelling, by a loader or by a challenge: none carries a scope.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("nameid=ada")]
    public async Task ARedirect_CarriesNoScope(string? identities)
    {
        // On Kestrel, which passes on the request target, so another spelling of the page's URL is redirected.
        await using var app = await StartAsync(
            map: a => a.MapPageLoader("/account", () => Page.Props())
                .RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = SignInScheme }),
            kestrel: true);

        var redirects = new List<HttpResponseMessage>();
        foreach (var url in new[] { "/away", "/Kitchen", "/account" })
        {
            var document = await SendAsync(app, url, identities);
            var payload = await SendAsync(app, url, identities, data: true);

            Assert.True((int)document.StatusCode is >= 300 and < 400, $"{url}: {document.StatusCode}");
            Assert.Equal(HttpStatusCode.OK, payload.StatusCode);
            Assert.Equal("redirect", (string?)System.Text.Json.Nodes.JsonNode.Parse(await payload.Content.ReadAsStringAsync(Ct))!["kind"]);
            redirects.Add(document);
            redirects.Add(payload);
        }

        Assert.All(redirects, response =>
        {
            Assert.Null(Scope(response));
            Assert.False(response.Headers.Contains(NetjesHeaders.Offline));
            Assert.False(response.Headers.Contains(PageResponseHeader));
        });
        // The pages themselves do.
        Assert.NotNull(await ScopeAsync(app, "/kitchen", identities));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("nameid=ada")]
    public async Task TheRoutersHandOff_CarriesNoScope(string? identities)
    {
        await using var app = await StartAsync(map: a => a.MapGet("/api/time", () => Results.Ok(new { Now = 1 })));

        // The client router followed a redirect to a URL that a mapped endpoint answers, or none: load it as a document.
        foreach (var url in new[] { "/api/time", "/nowhere" })
        {
            var request = Request(url, identities, data: true);
            request.Headers.Add(NetjesHeaders.Redirected, "1");

            var handOff = await app.Client.SendAsync(request, Ct);

            Assert.Equal("document", (string?)System.Text.Json.Nodes.JsonNode.Parse(await handOff.Content.ReadAsStringAsync(Ct))!["kind"]);
            Assert.Null(Scope(handOff));
            Assert.False(handOff.Headers.Contains(PageResponseHeader));
        }
    }

    /// <summary>
    /// An app's middleware ahead of authentication that fails on a page (its error page is rendered before
    /// authentication ran), and the output cache placed ahead of authentication (a stored page answered before it). The
    /// stored page holds an old scope among its headers, as one stored for another visitor or by an earlier version of
    /// the app may: the early answer drops it too.
    /// </summary>
    [Fact]
    public async Task APageRenderedBeforeAuthenticationRan_CarriesNeitherHeader()
    {
        const string oldScope = "an-old-scope";
        var loads = 0;
        await using var app = await TestApp.StartAsync(
            Files,
            map: a =>
            {
                a.MapPageLoader("/kitchen", (HttpContext http) =>
                    {
                        // Lands in the output cache's stored headers with the page.
                        http.Response.Headers[NetjesHeaders.OfflineScope] = oldScope;
                        return Page.Props(new { Load = Interlocked.Increment(ref loads) });
                    })
                    .CacheOutput("everyone")
                    .AvailableOffline();
                a.MapPageLoader("/plain", () => Page.Props());
            },
            services: s =>
            {
                Authentication(s);
                s.AddOutputCache(o => o.AddPolicy("everyone", new CacheEveryone()));
            },
            configureApp: a =>
            {
                a.Use((http, next) => http.Request.Query.ContainsKey("fail")
                    ? throw new InvalidOperationException("Ahead of authentication.")
                    : next(http));
                a.UseOutputCache();
                UseAuthentication(a);
            },
            environment: "Testing",
            mode: NetjesMode.Development);

        var failed = await SendAsync(app, "/plain?fail", "nameid=ada");
        var first = await SendAsync(app, "/kitchen", "nameid=ada");
        var cached = await SendAsync(app, "/kitchen", "nameid=ada");
        var cachedForAnon = await SendAsync(app, "/kitchen");

        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        // Rendered after authentication ran: the visitor's scope, and storable.
        Assert.Equal(1, loads);
        Assert.NotEqual(oldScope, Personal(Scope(first)));
        Assert.True(first.Headers.Contains(NetjesHeaders.Offline));
        Assert.All([failed, cached, cachedForAnon], response =>
        {
            Assert.False(response.Headers.Contains(NetjesHeaders.OfflineScope), $"Scope: {Scope(response)}");
            Assert.Null(Scope(response));
            Assert.False(response.Headers.Contains(NetjesHeaders.Offline));
            Assert.False(response.Headers.Contains(PageResponseHeader));
        });
    }

    [Fact]
    public async Task InAnAppWithoutAuthentication_EveryRenderedPageIsAnon()
    {
        await using var app = await TestApp.StartAsync(
            Files,
            map: a => a.MapPageLoader("/kitchen", () => Page.Props()).AvailableOffline());

        var document = await SendAsync(app, "/kitchen");
        var payload = await SendAsync(app, "/kitchen", data: true);
        var notFound = await SendAsync(app, "/nowhere");

        Assert.All([document, payload, notFound], response => Assert.Equal("anon", Scope(response)));
        Assert.True(document.Headers.Contains(NetjesHeaders.Offline));
    }

    /// <summary>
    /// What each response's <c>Cache-Control</c> is with one endpoint <c>AvailableOffline()</c>, and with none: a
    /// <c>CachePage</c> page (its first answer and the output cache's), redirects with and without a <c>Cache-Control</c>
    /// of their own, a <c>CachePage</c> page's redirect, and their redirect payloads.
    /// </summary>
    [Fact]
    public async Task OfflinePages_NeverChangeCacheControl()
    {
        static Task<TestApp> StartAsync(bool offline) => TestApp.StartAsync(
            Files,
            map: a =>
            {
                var kitchen = a.MapPageLoader("/kitchen", () => Page.Props());
                if (offline)
                {
                    kitchen.AvailableOffline();
                }

                a.MapPageLoader("/plain", () => Page.Props()).CachePage(TimeSpan.FromMinutes(5));
                a.MapPageLoader("/away", () => Page.Redirect("/kitchen"));
                a.MapPageLoader("/staff", (HttpContext http) =>
                {
                    http.Response.Headers.CacheControl = "private, max-age=60";
                    return Page.Redirect("/kitchen");
                });
                a.MapPageLoader("/account", () => Page.Redirect("/kitchen")).CachePage(TimeSpan.FromMinutes(5));
            },
            services: s => s.AddOutputCache(),
            configureApp: a => a.UseOutputCache(),
            environment: "Testing",
            mode: NetjesMode.Development);

        static async Task<List<string>> CacheControlsAsync(TestApp app)
        {
            var found = new List<string>();
            foreach (var (url, data) in new[]
            {
                ("/plain", false), ("/plain", false), ("/plain", true), ("/plain", true),
                ("/away", false), ("/away", true),
                ("/staff", false), ("/staff", true),
                ("/account", false), ("/account", false), ("/account", true), ("/account", true),
            })
            {
                var response = await SendAsync(app, url, data: data);
                found.Add($"{url} {(data ? "payload" : "document")} {(int)response.StatusCode}: {response.Headers.CacheControl}");
            }

            return found;
        }

        await using var withOffline = await StartAsync(offline: true);
        await using var without = await StartAsync(offline: false);

        Assert.Equal("anon", await ScopeAsync(withOffline, "/plain"));
        Assert.Equal(await CacheControlsAsync(without), await CacheControlsAsync(withOffline));
    }
}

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

    /// <summary>
    /// An app's own policy evaluator, which signs in the user <c>dave</c> whatever the policy names. It only returns its
    /// ticket: the authorization middleware puts the ticket's user on the request.
    /// </summary>
    private sealed class DaveEvaluator(IAuthorizationService authorization) : Microsoft.AspNetCore.Authorization.Policy.PolicyEvaluator(authorization)
    {
        public override Task<AuthenticateResult> AuthenticateAsync(AuthorizationPolicy policy, HttpContext context) =>
            Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(
                new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "dave")], "Dave")), "Dave")));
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

    private static void Authentication(IServiceCollection services) =>
        services.AddAuthorization().AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, ClaimsHandler>("Test", null)
            .AddScheme<AuthenticationSchemeOptions, CarolHandler>("Carol", null);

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
    public async Task EveryPageResponse_CarriesIt_RedirectsNotFoundPagesAndOtherPagesToo()
    {
        await using var app = await StartAsync();

        var redirect = await SendAsync(app, "/away", "nameid=ada");
        var redirectPayload = await SendAsync(app, "/away", "nameid=ada", data: true);
        var notFound = await SendAsync(app, "/nowhere", "nameid=ada");
        var notFoundPayload = await SendAsync(app, "/nowhere", "nameid=ada", data: true);
        var plain = await SendAsync(app, "/plain", "nameid=ada");
        var ada = Personal(await ScopeAsync(app, "/kitchen", "nameid=ada"));

        Assert.Equal(HttpStatusCode.TemporaryRedirect, redirect.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
        Assert.All([redirect, redirectPayload, notFound, notFoundPayload, plain], response => Assert.Equal(ada, Scope(response)));
        Assert.All([redirect, redirectPayload], response => Assert.True(response.Headers.CacheControl?.NoStore));
        Assert.False(plain.Headers.Contains(NetjesHeaders.Offline));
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

    [Fact]
    public async Task AResponseSentBeforeAuthenticationRan_CarriesTheVisitorsScope()
    {
        // On Kestrel, which passes on the request target, so another spelling of the page's URL is redirected.
        await using var app = await StartAsync(
            map: a =>
            {
                a.MapPageLoader("/staff", () => Page.Props())
                    .RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = "Carol" })
                    .AvailableOffline();
                a.MapGet("/api/time", () => Results.Ok(new { Now = 1 }));
            },
            kestrel: true);
        var ada = Personal(await ScopeAsync(app, "/kitchen", "nameid=ada"));
        var carol = Personal(await ScopeAsync(app, "/staff", "nameid=ada"));
        var toNoPage = Request("/nowhere", "nameid=ada", data: true);
        toNoPage.Headers.Add(NetjesHeaders.Redirected, "1");
        var toAnEndpoint = Request("/api/time", "nameid=ada", data: true);
        toAnEndpoint.Headers.Add(NetjesHeaders.Redirected, "1");

        // The redirect to the file's spelling, and the client router's request for a URL no page answers, are answered
        // ahead of authentication: the scope is still the visitor's, as authentication and the page's policy find them.
        var spelling = await SendAsync(app, "/Kitchen", "nameid=ada");
        var spellingPayload = await SendAsync(app, "/Kitchen", "nameid=ada", data: true);
        var redirectTarget = await app.Client.SendAsync(toNoPage, Ct);
        var endpointTarget = await app.Client.SendAsync(toAnEndpoint, Ct);
        var staffSpelling = await SendAsync(app, "/Staff", "nameid=ada");
        var anonSpelling = await SendAsync(app, "/Kitchen");

        Assert.Equal(HttpStatusCode.PermanentRedirect, spelling.StatusCode);
        Assert.Equal(ada, Scope(spelling));
        Assert.Equal("redirect", (string?)System.Text.Json.Nodes.JsonNode.Parse(await spellingPayload.Content.ReadAsStringAsync(Ct))!["kind"]);
        Assert.Equal(ada, Scope(spellingPayload));
        Assert.Equal("document", (string?)System.Text.Json.Nodes.JsonNode.Parse(await redirectTarget.Content.ReadAsStringAsync(Ct))!["kind"]);
        Assert.Equal(ada, Scope(redirectTarget));
        // Netjes's answer for an endpoint that is no page is a page response; the endpoint's own answer is not.
        Assert.Equal("document", (string?)System.Text.Json.Nodes.JsonNode.Parse(await endpointTarget.Content.ReadAsStringAsync(Ct))!["kind"]);
        Assert.Equal(ada, Scope(endpointTarget));
        Assert.Null(await ScopeAsync(app, "/api/time", "nameid=ada"));
        Assert.Equal(HttpStatusCode.PermanentRedirect, staffSpelling.StatusCode);
        Assert.Equal(carol, Scope(staffSpelling));
        Assert.Equal("anon", Scope(anonSpelling));
        Assert.Equal("unknown", Scope(await SendAsync(app, "/Kitchen", "name=Ada")));
        // A failing authentication leaves the visitor unknown, not signed out.
        Assert.Equal("unknown", Scope(await SendAsync(app, "/Kitchen", "throw")));
        // A redirect is visitor's own now: no shared cache may keep it and hand its scope to another.
        Assert.All([spelling, spellingPayload, anonSpelling], response =>
        {
            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.True(response.Headers.CacheControl?.Private);
        });
    }

    [Fact]
    public async Task AheadOfAuthentication_TheAppsOwnPolicyEvaluatorFindsTheUser()
    {
        await using var app = await TestApp.StartAsync(
            Files,
            map: a => a.MapPageLoader("/staff", () => Page.Props()).RequireAuthorization().AvailableOffline(),
            services: s =>
            {
                Authentication(s);
                s.AddSingleton<Microsoft.AspNetCore.Authorization.Policy.IPolicyEvaluator, DaveEvaluator>();
            },
            configureApp: UseAuthentication,
            kestrel: true);
        var dave = Personal(await ScopeAsync(app, "/staff"));

        var spelling = await SendAsync(app, "/Staff");

        Assert.Equal(HttpStatusCode.PermanentRedirect, spelling.StatusCode);
        Assert.Equal(dave, Scope(spelling));
    }

    [Fact]
    public async Task AheadOfAuthorization_InAnAppWithoutAuthentication_ItsPolicyEvaluatorFindsTheUser()
    {
        await using var app = await TestApp.StartAsync(
            Files,
            map: a => a.MapPageLoader("/staff", () => Page.Props()).RequireAuthorization().AvailableOffline(),
            services: s =>
            {
                s.AddAuthorization();
                s.AddSingleton<Microsoft.AspNetCore.Authorization.Policy.IPolicyEvaluator, DaveEvaluator>();
            },
            configureApp: a => a.UseAuthorization(),
            kestrel: true);
        var dave = Personal(await ScopeAsync(app, "/staff"));

        var spelling = await SendAsync(app, "/Staff");

        Assert.Equal(HttpStatusCode.PermanentRedirect, spelling.StatusCode);
        Assert.Equal(dave, Scope(spelling));
    }

    [Fact]
    public async Task OnlyARedirectWithoutACacheControlOfItsOwn_GoesOutPrivate()
    {
        await using var app = await TestApp.StartAsync(
            Files,
            map: a =>
            {
                a.MapPageLoader("/kitchen", () => Page.Props()).AvailableOffline();
                a.MapPageLoader("/plain", () => Page.Props()).CachePage(TimeSpan.FromMinutes(5));
                a.MapPageLoader("/away", (HttpContext http) =>
                {
                    http.Response.Headers.CacheControl = "private, max-age=60";
                    return Page.Redirect("/plain");
                });
            },
            services: s => s.AddOutputCache(),
            configureApp: a => a.UseOutputCache(),
            environment: "Testing",
            mode: NetjesMode.Development);

        // A CachePage page goes out as it would without offline pages: no Cache-Control, fresh or from the cache.
        var plain = await SendAsync(app, "/plain");
        var cachedPlain = await SendAsync(app, "/plain");
        var away = await SendAsync(app, "/away");

        Assert.Equal("anon", Scope(cachedPlain));
        Assert.Null(plain.Headers.CacheControl);
        Assert.Null(cachedPlain.Headers.CacheControl);
        // The app's own Cache-Control on a redirect is its own, as on a page.
        Assert.Equal(HttpStatusCode.TemporaryRedirect, away.StatusCode);
        Assert.Equal("anon", Scope(away));
        Assert.True(away.Headers.CacheControl?.Private);
        Assert.Equal(TimeSpan.FromSeconds(60), away.Headers.CacheControl?.MaxAge);
        Assert.False(away.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task FindingTheUserAheadOfAuthentication_LeavesTheRequestsUserAsItWas()
    {
        var services = new ServiceCollection().AddLogging();
        Authentication(services);
        await using var provider = services.BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider };
        http.Request.Headers[ClaimsHandler.Header] = "nameid=ada";
        var before = http.User;

        var user = await Netjes.Routing.ConventionAuthorization.UserAsync(http, [new AuthorizeAttribute { AuthenticationSchemes = "Carol" }]);
        var byDefault = await Netjes.Routing.ConventionAuthorization.UserAsync(http, []);

        Assert.Equal("carol", user.FindFirst(ClaimTypes.NameIdentifier)?.Value);
        Assert.Equal("ada", byDefault.FindFirst(ClaimTypes.NameIdentifier)?.Value);
        Assert.Same(before, http.User);
    }

    [Fact]
    public async Task InAnAppWithoutAuthentication_EveryVisitorIsAnon_ARedirectToTheFilesSpellingToo()
    {
        await using var app = await TestApp.StartAsync(
            Files,
            map: a => a.MapPageLoader("/kitchen", () => Page.Props()).AvailableOffline(),
            kestrel: true);

        var spelling = await SendAsync(app, "/Kitchen");

        Assert.Equal(HttpStatusCode.PermanentRedirect, spelling.StatusCode);
        Assert.Equal("anon", Scope(spelling));
        Assert.Equal("anon", await ScopeAsync(app, "/kitchen"));
    }
}

using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Netjes.Routing;

namespace Netjes.Tests.Endpoints;

/// <summary>
/// <c>AvailableOffline()</c>: which page responses tell a service worker it may store them (<see cref="NetjesHeaders.Offline"/>),
/// and the complete payloads such a page always sends.
/// </summary>
public class OfflinePageTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Files =
    [
        "app/layout.tsx",
        "app/not-found.tsx",
        "app/error.tsx",
        "app/kitchen/layout.tsx",
        "app/kitchen/page.tsx",
        "app/kitchen/[id]/page.tsx",
        "app/plain/page.tsx",
    ];

    private static bool Offline(HttpResponseMessage response) =>
        response.Headers.TryGetValues(NetjesHeaders.Offline, out var values) && values.Single() == "1";

    private static bool HasOfflineHeader(HttpResponseMessage response) => response.Headers.Contains(NetjesHeaders.Offline);

    private static async Task<HttpResponseMessage> DataAsync(TestApp app, string url, string? segments = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add(NetjesHeaders.Data, "1");
        if (segments is not null)
        {
            request.Headers.Add(NetjesHeaders.Segments, segments);
        }

        return await app.Client.SendAsync(request, Ct);
    }

    private static async Task<JsonNode> JsonAsync(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;

    [Fact]
    public async Task AnOptedInPage_MarksItsDocumentAndItsPayload()
    {
        await using var app = await TestApp.StartAsync(
            Files,
            map: a => a.MapPageLoader("/kitchen", () => Page.Props(new { Dish = "soup" })).AvailableOffline());

        var document = await app.GetDocumentAsync("/kitchen");
        var payload = await app.GetDataAsync("/kitchen");
        var head = await app.Client.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/kitchen"), Ct);
        var headPayload = new HttpRequestMessage(HttpMethod.Head, "/kitchen");
        headPayload.Headers.Add(NetjesHeaders.Data, "1");

        Assert.Equal(HttpStatusCode.OK, document.StatusCode);
        Assert.True(Offline(document));
        Assert.Equal(HttpStatusCode.OK, payload.StatusCode);
        Assert.True(Offline(payload));
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.True(Offline(head));
        Assert.True(Offline(await app.Client.SendAsync(headPayload, Ct)));
    }

    [Fact]
    public async Task AStreamedPayload_IsMarkedToo()
    {
        await using var app = await TestApp.StartAsync(
            Files,
            map: a => a.MapPageLoader("/kitchen", () => Page.Props(new { Later = Page.Defer(Task.FromResult(1)) })).AvailableOffline());

        var payload = await app.GetDataAsync("/kitchen");

        Assert.Equal("application/x-ndjson", payload.Content.Headers.ContentType?.MediaType);
        Assert.True(Offline(payload));
    }

    [Fact]
    public async Task OtherPages_AreNotMarked()
    {
        await using var app = await TestApp.StartAsync(
            Files,
            map: a =>
            {
                a.MapPageLoader("/kitchen", () => Page.Props()).AvailableOffline();
                a.MapPageLoader("/plain", () => Page.Props());
            });

        Assert.False(HasOfflineHeader(await app.GetDocumentAsync("/plain")));
        Assert.False(HasOfflineHeader(await app.GetDataAsync("/plain")));
    }

    [Fact]
    public async Task OnAGroup_MapPages_AMountAndPageRender_EveryPageIsMarked()
    {
        await using var app = await TestApp.StartAsync(
            Files,
            prepareRoot: root => TestPagePackage.Install(root, ["page.tsx", "x/page.tsx"]),
            map: a =>
            {
                a.MapGroup("/").AvailableOffline().MapPageLoader("/kitchen/[id]", (string id) => Page.Props(new { Id = id }));
                a.MapPagePackage(TestPagePackage.Descriptor, "/help").AvailableOffline();
                a.MapGet("/rendered", () => Page.Render("/plain")).AvailableOffline();
            },
            pages: p => p.AvailableOffline());

        foreach (var url in new[] { "/kitchen/7", "/kitchen", "/help", "/help/x", "/rendered" })
        {
            Assert.True(Offline(await app.GetDocumentAsync(url)), url);
            Assert.True(Offline(await app.GetDataAsync(url)), url);
        }
    }

    [Fact]
    public async Task OnlyTheMountsPages_AreMarked_NotTheApps()
    {
        await using var app = await TestApp.StartAsync(
            Files,
            prepareRoot: root => TestPagePackage.Install(root, ["page.tsx"]),
            map: a => a.MapPagePackage(TestPagePackage.Descriptor, "/help").AvailableOffline());

        Assert.True(Offline(await app.GetDocumentAsync("/help")));
        Assert.False(HasOfflineHeader(await app.GetDocumentAsync("/plain")));
    }

    [Fact]
    public async Task NotFoundAndErrorPages_AreNotMarked()
    {
        await using var app = await TestApp.StartAsync(
            Files,
            map: a =>
            {
                a.MapPageLoader("/kitchen", () => Page.NotFound()).AvailableOffline();
                a.MapPageLoader("/kitchen/[id]", (string id) => id == "500" ? throw new InvalidOperationException("boom") : Page.Forbidden()).AvailableOffline();
            },
            pages: p => p.AvailableOffline());

        foreach (var url in new[] { "/kitchen", "/kitchen/500", "/kitchen/7", "/nowhere" })
        {
            var document = await app.GetDocumentAsync(url);
            var payload = await app.GetDataAsync(url);

            Assert.NotEqual(HttpStatusCode.OK, document.StatusCode);
            Assert.False(HasOfflineHeader(document), url);
            Assert.False(HasOfflineHeader(payload), url);
        }
    }

    [Fact]
    public async Task Redirects_AreNotMarked()
    {
        await using var app = await TestApp.StartAsync(
            Files,
            map: a => a.MapPageLoader("/kitchen", () => Page.Redirect("/plain")).AvailableOffline());

        var document = await app.GetDocumentAsync("/kitchen");
        var payload = await app.GetDataAsync("/kitchen");

        Assert.Equal(HttpStatusCode.TemporaryRedirect, document.StatusCode);
        Assert.False(HasOfflineHeader(document));
        Assert.Equal("redirect", (string?)(await JsonAsync(payload))["kind"]);
        Assert.False(HasOfflineHeader(payload));
    }

    [Fact]
    public async Task ADraft_IsNotMarked()
    {
        await using var app = await TestApp.StartAsync(
            Files,
            map: a =>
            {
                a.MapGet("/api/draft/on", (IDraftMode draft) =>
                {
                    draft.Enable();
                    return Results.Ok();
                });
                a.MapPageLoader("/kitchen", () => Page.Props()).AvailableOffline();
            });
        var on = await app.Client.GetAsync("/api/draft/on", Ct);
        var cookie = on.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__netjes_draft=", StringComparison.Ordinal)).Split(';')[0];
        var draftDocument = new HttpRequestMessage(HttpMethod.Get, "/kitchen");
        draftDocument.Headers.Add("Cookie", cookie);
        var draftPayload = new HttpRequestMessage(HttpMethod.Get, "/kitchen");
        draftPayload.Headers.Add("Cookie", cookie);
        draftPayload.Headers.Add(NetjesHeaders.Data, "1");

        var document = await app.Client.SendAsync(draftDocument, Ct);
        var payload = await app.Client.SendAsync(draftPayload, Ct);

        Assert.Equal(HttpStatusCode.OK, document.StatusCode);
        Assert.True((bool?)(await JsonAsync(payload))["draftMode"]);
        Assert.False(HasOfflineHeader(document));
        Assert.False(HasOfflineHeader(payload));
        Assert.True(Offline(await app.GetDocumentAsync("/kitchen")));
    }

    [Fact]
    public async Task AFailedFormPostsPage_IsNotMarked()
    {
        await using var app = await TestApp.StartAsync(
            Files,
            map: a => a.MapAction("sign", ([Microsoft.AspNetCore.Mvc.FromForm] string? name) => ServerAction.Invalid("name", "Tell us your name.")),
            pages: p => p.AvailableOffline());
        var page = await app.GetDataAsync("/kitchen");
        Assert.True(Offline(page));
        var antiforgery = (await JsonAsync(page))["antiforgery"]!;
        var post = new HttpRequestMessage(HttpMethod.Post, "/_netjes/actions/sign")
        {
            Content = new FormUrlEncodedContent([
                new("name", ""),
                new("__netjes_return", "/kitchen"),
                new((string)antiforgery["formFieldName"]!, (string)antiforgery["requestToken"]!),
            ]),
        };
        post.Headers.Add("Cookie", string.Join("; ", page.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0])));

        var response = await app.Client.SendAsync(post, Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("app/kitchen/page.tsx", (string?)app.Renderer.LastPayload["page"]);
        Assert.False(HasOfflineHeader(response));
    }

    [Fact]
    public async Task APageActionsResponse_IsNotMarked()
    {
        await using var app = await TestApp.StartAsync(
            Files,
            map: a =>
            {
                var kitchen = a.MapGroup("/").AvailableOffline();
                kitchen.MapPageLoader("/kitchen", () => Page.Props(new { Saved = false }));
                kitchen.MapPageAction("/kitchen", () => Page.Props(new { Saved = true }));
            });
        var page = await app.GetDataAsync("/kitchen");
        Assert.True(Offline(page));
        var antiforgery = (await JsonAsync(page))["antiforgery"]!;
        var post = new HttpRequestMessage(HttpMethod.Post, "/kitchen")
        {
            Content = new FormUrlEncodedContent([new((string)antiforgery["formFieldName"]!, (string)antiforgery["requestToken"]!)]),
        };
        post.Headers.Add("Cookie", string.Join("; ", page.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0])));
        post.Headers.Add(NetjesHeaders.Data, "1");

        var response = await app.Client.SendAsync(post, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True((bool?)(await JsonAsync(response))["props"]!["saved"]);
        Assert.False(HasOfflineHeader(response));
    }

    [Fact]
    public async Task AClientRenderShell_IsNotMarked()
    {
        await using var app = await ClientRenderFallbackTests.StartAsync(
            map: a => a.MapPageLoader("/posts/[id]", (string id) => Page.Props(new { Title = $"Post {id}" })).AvailableOffline());

        var document = await app.GetDocumentAsync("/posts/7");
        var payload = await app.GetDataAsync("/posts/7");

        Assert.Equal(HttpStatusCode.OK, document.StatusCode);
        Assert.Contains("\"clientRender\":true", await document.Content.ReadAsStringAsync(Ct));
        Assert.False(HasOfflineHeader(document));
        // A client navigation needs no sidecar: its payload can be stored.
        Assert.True(Offline(payload));
    }

    [Fact]
    public async Task AnOptedInPayload_IgnoresTheSegmentsHeader_AndCarriesEveryLayoutsProps()
    {
        await using var app = await TestApp.StartAsync(
            Files,
            map: a =>
            {
                a.MapLayoutLoader("/kitchen", () => Page.Props(new { Shelf = "spices" }));
                a.MapPageLoader("/kitchen", () => Page.Props()).AvailableOffline();
                a.MapPageLoader("/kitchen/[id]", (string id) => Page.Props());
            });
        var key = (string)(await JsonAsync(await DataAsync(app, "/kitchen/7")))["segments"]![1]!["key"]!;
        var reusedElsewhere = await JsonAsync(await DataAsync(app, "/kitchen/8", segments: key));
        Assert.True((bool?)reusedElsewhere["segments"]![1]!["reused"]);

        var payload = await JsonAsync(await DataAsync(app, "/kitchen", segments: key));

        Assert.All(payload["segments"]!.AsArray(), segment => Assert.Null(segment!["reused"]));
        Assert.Equal("spices", (string?)payload["segments"]![1]!["props"]!["shelf"]);
    }

    [Fact]
    public async Task OfflinePageWithPartsAndReuseRequestedStillStoresCompleteLayouts()
    {
        await using var app = await TestApp.StartAsync(Files, map: a =>
        {
            a.MapLayoutLoader("/kitchen", () => Page.Props(new { Shelf = "spices" }));
            a.MapPageLoader("/kitchen", () => Page.Props()).AnswerInParts().AvailableOffline();
            a.MapPageLoader("/kitchen/[id]", (string id) => Page.Props());
        });
        var key = (string)(await JsonAsync(await DataAsync(app, "/kitchen/7")))["segments"]![1]!["key"]!;
        using var request = new HttpRequestMessage(HttpMethod.Get, "/kitchen");
        request.Headers.Add(NetjesHeaders.Data, "1");
        request.Headers.Add(NetjesHeaders.Parts, "1");
        request.Headers.Add(NetjesHeaders.Segments, key);
        using var response = await app.Client.SendAsync(request, Ct);
        Assert.True(Offline(response));
        Assert.Equal("anon", Assert.Single(response.Headers.GetValues(NetjesHeaders.OfflineScope)));
        var layout = (await JsonAsync(response))["segments"]![1]!;
        Assert.Null(layout["reused"]);
        Assert.Equal("spices", (string?)layout["props"]!["shelf"]);
    }

    [Fact]
    public async Task CacheControl_IsUnchanged()
    {
        await using var app = await TestApp.StartAsync(
            Files,
            map: a =>
            {
                a.MapPageLoader("/kitchen", () => Page.Props()).AvailableOffline();
                a.MapPageLoader("/plain", () => Page.Props());
            });

        // Each is a first visit, whose antiforgery cookie ASP.NET Core sends no-store, no-cache.
        var offline = await app.GetDocumentAsync("/kitchen");
        var plain = await app.GetDocumentAsync("/plain");
        var offlinePayload = await app.GetDataAsync("/kitchen");
        var plainPayload = await app.GetDataAsync("/plain");

        Assert.True(Offline(offline));
        Assert.True(offline.Headers.CacheControl?.NoStore);
        Assert.Equal(plain.Headers.CacheControl?.ToString(), offline.Headers.CacheControl?.ToString());
        Assert.True(offlinePayload.Headers.CacheControl?.NoStore);
        Assert.Equal(plainPayload.Headers.CacheControl?.ToString(), offlinePayload.Headers.CacheControl?.ToString());

        // A visitor who has the antiforgery cookie already: the page's own default, no-store, private, and nothing else.
        foreach (var (url, first) in new[] { ("/kitchen", offline), ("/plain", plain) })
        {
            var again = new HttpRequestMessage(HttpMethod.Get, url);
            again.Headers.Add("Cookie", string.Join("; ", first.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0])));
            var repeat = await app.Client.SendAsync(again, Ct);

            Assert.False(repeat.Headers.Contains("Set-Cookie"), url);
            Assert.Equal("no-store, private", repeat.Headers.CacheControl?.ToString());
            Assert.Equal(url == "/kitchen", Offline(repeat));
        }

        // A CachePage page beside an opted-in one goes out as it would without offline pages: with no Cache-Control,
        // fresh and from the output cache.
        await using var cached = await TestApp.StartAsync(
            Files,
            map: a =>
            {
                a.MapPageLoader("/kitchen", () => Page.Props()).AvailableOffline();
                a.MapPageLoader("/plain", () => Page.Props()).CachePage(TimeSpan.FromMinutes(5));
            },
            services: s => s.AddOutputCache(),
            configureApp: a => a.UseOutputCache(),
            environment: "Testing",
            mode: NetjesMode.Development);
        foreach (var response in new[]
        {
            await cached.GetDocumentAsync("/plain"), await cached.GetDocumentAsync("/plain"),
            await cached.GetDataAsync("/plain"), await cached.GetDataAsync("/plain"),
        })
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Null(response.Headers.CacheControl);
            Assert.False(HasOfflineHeader(response));
        }
    }

    [Theory]
    // A boundary (an error, not-found, forbidden or unauthorized page) is never stored, whatever its status.
    [InlineData("GET", 200, "not-found", false, false, false)]
    [InlineData("GET", 200, "error", false, false, false)]
    [InlineData("GET", 200, null, true, false, false)]
    [InlineData("GET", 200, null, false, true, false)]
    [InlineData("GET", 422, null, false, false, false)]
    [InlineData("POST", 200, null, false, false, false)]
    [InlineData("GET", 200, null, false, false, true)]
    [InlineData("HEAD", 200, null, false, false, true)]
    public void TheRenderersRule_ForWhatMayBeStored(string method, int status, string? pageKind, bool draft, bool clientRender, bool storable)
    {
        var http = new DefaultHttpContext();
        http.Request.Method = method;
        http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(OfflinePageMetadata.Instance), "kitchen"));

        Assert.Equal(storable, Netjes.Rendering.PageRenderer.Storable(http, pageKind, status, draft, clientRender));
    }

    [Fact]
    public async Task WithCachePage_TheHeaderSurvivesTheOutputCache()
    {
        var loads = 0;
        await using var app = await TestApp.StartAsync(
            Files,
            map: a => a.MapPageLoader("/kitchen", () => Page.Props(new { Load = Interlocked.Increment(ref loads) }))
                .CachePage(TimeSpan.FromMinutes(5))
                .AvailableOffline(),
            services: s => s.AddOutputCache(),
            configureApp: a => a.UseOutputCache(),
            environment: "Testing",
            mode: NetjesMode.Development);

        var first = await app.GetDocumentAsync("/kitchen");
        var cached = await app.GetDocumentAsync("/kitchen");
        var firstPayload = await app.GetDataAsync("/kitchen");
        var cachedPayload = await app.GetDataAsync("/kitchen");

        Assert.Equal(2, loads);
        Assert.True(Offline(first));
        Assert.True(Offline(cached));
        Assert.True(Offline(firstPayload));
        Assert.True(Offline(cachedPayload));
        Assert.Single(cached.Headers.GetValues(NetjesHeaders.Offline));
    }
}

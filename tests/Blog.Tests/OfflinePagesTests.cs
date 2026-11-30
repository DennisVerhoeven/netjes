using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Netjes;

namespace Blog.Tests;

/// <summary>
/// The Blog as an installable app with offline pages: which of its pages tell a service worker it may keep them, which
/// page responses carry the visitor's scope, and the files an installed app needs (examples/Blog/e2e/offline.spec.ts
/// proves the worker in a browser).
/// </summary>
public class OfflinePagesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.Single() : null;

    private static async Task<HttpResponseMessage> PayloadAsync(HttpClient client, string url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add(NetjesHeaders.Data, "1");
        return await client.SendAsync(request, Ct);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/docs/introduction")]
    [InlineData("/docs/getting-started/routing")]
    [InlineData("/offline")]
    public async Task TheHomePage_TheDocsAndTheFallback_AreAvailableOffline_AsDocumentsAndPayloads(string url)
    {
        await using var app = new GuestbookRateLimitTests.BlogApp();
        var client = app.CreateClient();

        var document = await client.GetAsync(url, Ct);
        var payload = await PayloadAsync(client, url);

        Assert.Equal(HttpStatusCode.OK, document.StatusCode);
        Assert.Equal("1", Header(document, NetjesHeaders.Offline));
        Assert.Equal("anon", Header(document, NetjesHeaders.OfflineScope));
        Assert.Equal(HttpStatusCode.OK, payload.StatusCode);
        Assert.Equal("1", Header(payload, NetjesHeaders.Offline));
        Assert.Equal("anon", Header(payload, NetjesHeaders.OfflineScope));
    }

    [Theory]
    [InlineData("/about")]
    [InlineData("/guestbook")]
    [InlineData("/blog")]
    public async Task OtherPages_CarryTheScope_ButAreNotMarkedToBeKept(string url)
    {
        await using var app = new GuestbookRateLimitTests.BlogApp();
        var client = app.CreateClient();

        var document = await client.GetAsync(url, Ct);
        var payload = await PayloadAsync(client, url);

        Assert.Equal(HttpStatusCode.OK, document.StatusCode);
        Assert.Null(Header(document, NetjesHeaders.Offline));
        Assert.Equal("anon", Header(document, NetjesHeaders.OfflineScope));
        Assert.Null(Header(payload, NetjesHeaders.Offline));
        Assert.Equal("anon", Header(payload, NetjesHeaders.OfflineScope));
    }

    [Fact]
    public async Task ADocThatDoesNotExist_CarriesTheScope_ButIsNotKept()
    {
        await using var app = new GuestbookRateLimitTests.BlogApp();
        var client = app.CreateClient();

        var document = await client.GetAsync("/docs/nope", Ct);
        var payload = await PayloadAsync(client, "/docs/nope");

        Assert.Equal(HttpStatusCode.NotFound, document.StatusCode);
        Assert.Null(Header(document, NetjesHeaders.Offline));
        Assert.Equal("anon", Header(document, NetjesHeaders.OfflineScope));
        Assert.Equal(HttpStatusCode.NotFound, payload.StatusCode);
        Assert.Null(Header(payload, NetjesHeaders.Offline));
        Assert.Equal("anon", Header(payload, NetjesHeaders.OfflineScope));
    }

    [Fact]
    public async Task ARedirect_CarriesNeitherHeader()
    {
        await using var app = new GuestbookRateLimitTests.BlogApp();
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var redirect = await client.GetAsync("/docs", Ct);

        Assert.Equal(HttpStatusCode.Redirect, redirect.StatusCode);
        Assert.Equal("/docs/introduction", redirect.Headers.Location?.OriginalString);
        Assert.Null(Header(redirect, NetjesHeaders.Offline));
        Assert.Null(Header(redirect, NetjesHeaders.OfflineScope));
    }

    [Fact]
    public async Task AnEndpointThatIsNoPage_CarriesNeitherHeader()
    {
        await using var app = new GuestbookRateLimitTests.BlogApp();
        var client = app.CreateClient();

        var response = await client.GetAsync("/api/docs/edition", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(Header(response, NetjesHeaders.Offline));
        Assert.Null(Header(response, NetjesHeaders.OfflineScope));
    }

    [Fact]
    public async Task TheManifest_IsServedAsAWebManifest()
    {
        await using var app = new GuestbookRateLimitTests.BlogApp();
        var client = app.CreateClient();

        var response = await client.GetAsync("/manifest.webmanifest", Ct);
        var manifest = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/manifest+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("standalone", (string?)manifest["display"]);
    }

    [Fact]
    public async Task TheContentSecurityPolicy_LetsTheAppsOwnWorkerRun_WithoutLoosenScripts()
    {
        await using var app = new GuestbookRateLimitTests.BlogApp();
        var client = app.CreateClient();

        var response = await client.GetAsync("/", Ct);
        var policy = Header(response, "Content-Security-Policy") ?? "";

        // 'strict-dynamic' ignores 'self' in script-src, and a worker falls back to script-src without its own directive.
        Assert.Contains("worker-src 'self'", policy, StringComparison.Ordinal);
        Assert.Contains("'strict-dynamic'", policy, StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe-inline", policy, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADocsPayload_SeedsTheEditionQuery_TheClientRefreshesFromTheEndpoint()
    {
        await using var app = new GuestbookRateLimitTests.BlogApp();
        var client = app.CreateClient();

        var payload = JsonNode.Parse(await (await PayloadAsync(client, "/docs/introduction")).Content.ReadAsStringAsync(Ct))!;
        var edition = await client.GetFromJsonAsync<JsonNode>("/api/docs/edition", Ct);

        var seeded = payload["queries"]!.AsArray().Single(q => q!["key"]!.ToJsonString() == """["docs","edition"]""")!;
        Assert.False(string.IsNullOrEmpty((string?)edition!["edition"]));
        Assert.Equal((string?)edition["edition"], (string?)seeded["data"]!["edition"]);
    }
}

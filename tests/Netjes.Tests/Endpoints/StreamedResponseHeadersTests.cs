using System.Net;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.DependencyInjection;

namespace Netjes.Tests.Endpoints;

/// <summary>
/// What a streamed response tells the proxies in front of the app (ADR 0080): Netjes's own streams (a streamed
/// document, an NDJSON payload with deferred values, the client-render shell with deferred values) and any
/// <c>text/event-stream</c> response go out with <c>X-Accel-Buffering: no</c>, an event stream also with
/// <c>no-transform</c>, and an event stream is never output-cached, not even under a policy that caches every GET.
/// </summary>
public class StreamedResponseHeadersTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(10);

    private static string? AccelBuffering(HttpResponseMessage response) =>
        response.Headers.TryGetValues("X-Accel-Buffering", out var values) ? string.Join(",", values) : null;

    /// <summary>As sent: HttpClient's parsed value would reorder the directives.</summary>
    private static string? CacheControl(HttpResponseMessage response) =>
        response.Headers.NonValidated.TryGetValues("Cache-Control", out var values) ? string.Join(",", values) : null;

    private static async IAsyncEnumerable<string> Events(Task release, [EnumeratorCancellation] CancellationToken cancellation = default)
    {
        yield return "1";
        await release.WaitAsync(Bound, cancellation);
        yield return "2";
    }

    /// <summary>A stream the handler writes itself: it sets the content type and writes and flushes each event.</summary>
    private static async Task HandWrittenStream(HttpContext http, Task release, string? cacheControl = null, string? accelBuffering = null)
    {
        http.Response.ContentType = "text/event-stream";
        if (cacheControl is not null)
        {
            http.Response.Headers.CacheControl = cacheControl;
        }

        if (accelBuffering is not null)
        {
            http.Response.Headers["X-Accel-Buffering"] = accelBuffering;
        }

        await http.Response.WriteAsync("data: 1\n\n", http.RequestAborted);
        await http.Response.Body.FlushAsync(http.RequestAborted);
        await release.WaitAsync(Bound, http.RequestAborted);
        await http.Response.WriteAsync("data: 2\n\n", http.RequestAborted);
    }

    [Fact]
    public async Task ServerSentEventsResult_GetsBothProxyHeaders()
    {
        await using var app = await TestApp.StartAsync(
            ["app/page.tsx"],
            map: a => a.MapGet("/events", (CancellationToken ct) => TypedResults.ServerSentEvents(Events(Task.CompletedTask, ct))));

        var response = await app.Client.GetAsync("/events", Ct);

        Assert.Equal("no", AccelBuffering(response));
        // The result's own no-cache and no-store, with no-transform added once.
        Assert.Equal(["no-cache", "no-store", "no-transform"], CacheControl(response)!.Split(',', StringSplitOptions.TrimEntries));
    }

    [Fact]
    public async Task HandWrittenEventStream_GetsBothProxyHeaders()
    {
        await using var app = await TestApp.StartAsync(
            ["app/page.tsx"],
            map: a => a.MapGet("/events", (HttpContext http) => HandWrittenStream(http, Task.CompletedTask)));

        var response = await app.Client.GetAsync("/events", Ct);

        Assert.Equal("no", AccelBuffering(response));
        Assert.Equal("no-cache, no-transform", CacheControl(response));
    }

    [Theory]
    [InlineData("text/event-stream; charset=utf-8")]
    [InlineData("Text/Event-Stream")]
    public async Task EventStream_InAnotherSpelling_GetsBothProxyHeaders(string contentType)
    {
        await using var app = await TestApp.StartAsync(
            ["app/page.tsx"],
            map: a => a.MapGet("/events", async (HttpContext http) =>
            {
                http.Response.ContentType = contentType;
                await http.Response.WriteAsync("data: 1\n\n", http.RequestAborted);
            }));

        var response = await app.Client.GetAsync("/events", Ct);

        Assert.Equal("no", AccelBuffering(response));
        Assert.Equal("no-cache, no-transform", CacheControl(response));
    }

    [Theory]
    [InlineData("private, max-age=0", "private, max-age=0, no-transform")]
    [InlineData("no-cache, No-Transform", "no-cache, No-Transform")]
    // A quoted field name is part of its directive, not a directive of its own.
    [InlineData("private=\"Content-Type,no-transform,ETag\"", "private=\"Content-Type,no-transform,ETag\", no-transform")]
    [InlineData("no-cache=\"a\\\",no-transform\"", "no-cache=\"a\\\",no-transform\", no-transform")]
    [InlineData("max-age=0 , no-transform", "max-age=0 , no-transform")]
    public async Task EventStream_KeepsTheAppsOwnHeaders(string cacheControl, string expected)
    {
        await using var app = await TestApp.StartAsync(
            ["app/page.tsx"],
            map: a => a.MapGet("/events", (HttpContext http) => HandWrittenStream(http, Task.CompletedTask, cacheControl, accelBuffering: "yes")));

        var response = await app.Client.GetAsync("/events", Ct);

        // An app that wants a proxy to buffer its stream says so, and the app's caching rules stay its own.
        Assert.Equal("yes", AccelBuffering(response));
        Assert.Equal(expected, CacheControl(response));
    }

    [Fact]
    public async Task EventStream_HeadersSetByMiddlewareAfterNetjes_AreKept()
    {
        await using var app = await TestApp.StartAsync(
            ["app/page.tsx"],
            configureApp: a => a.Use((http, next) =>
            {
                http.Response.OnStarting(() =>
                {
                    http.Response.Headers["X-Accel-Buffering"] = "yes";
                    return Task.CompletedTask;
                });
                return next(http);
            }),
            map: a => a.MapGet("/events", (HttpContext http) => HandWrittenStream(http, Task.CompletedTask)));

        var response = await app.Client.GetAsync("/events", Ct);

        Assert.Equal("yes", AccelBuffering(response));
    }

    [Fact]
    public async Task JsonEndpoint_IsLeftAlone()
    {
        await using var app = await TestApp.StartAsync(
            ["app/page.tsx"],
            map: a => a.MapGet("/api/items", () => Results.Ok(new { Count = 1 })));

        var response = await app.Client.GetAsync("/api/items", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(AccelBuffering(response));
        Assert.Null(CacheControl(response));
    }

    [Fact]
    public async Task StreamedDocument_TellsProxiesNotToBufferIt()
    {
        await using var app = await TestApp.StartAsync(["app/page.tsx"]);
        app.Renderer.OnStream = _ => ["<!DOCTYPE html><html><body>shell", "</body></html>"];

        var response = await app.Client.GetAsync("/", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no", AccelBuffering(response));
    }

    [Fact]
    public async Task CompleteDocument_ForACrawler_IsLeftToTheProxy()
    {
        await using var app = await TestApp.StartAsync(["app/page.tsx"]);
        app.Renderer.OnStream = _ => ["<!DOCTYPE html><html><body>shell", "</body></html>"];
        var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (compatible; Googlebot/2.1; +http://www.google.com/bot.html)");

        var response = await app.Client.SendAsync(request, Ct);

        Assert.True(Assert.Single(app.Renderer.StreamOptions).WaitForAll);
        Assert.Null(AccelBuffering(response));
    }

    [Fact]
    public async Task CompleteDocument_WithStreamDocumentsOff_IsLeftToTheProxy()
    {
        await using var app = await TestApp.StartAsync(["app/page.tsx"], configure: o => o.StreamDocuments = false);

        var response = await app.GetDocumentAsync("/");

        Assert.True(Assert.Single(app.Renderer.StreamOptions).WaitForAll);
        Assert.Null(AccelBuffering(response));
    }

    [Fact]
    public async Task StreamedDocument_KeepsTheAppsOwnValue()
    {
        await using var app = await TestApp.StartAsync(
            ["app/page.tsx"],
            configureApp: a => a.Use((http, next) =>
            {
                http.Response.Headers["X-Accel-Buffering"] = "yes";
                return next(http);
            }));
        app.Renderer.OnStream = _ => ["<!DOCTYPE html><html><body>shell", "</body></html>"];

        var response = await app.Client.GetAsync("/", Ct);

        Assert.Equal("yes", AccelBuffering(response));
    }

    [Fact]
    public async Task NdjsonPayload_TellsProxiesNotToBufferIt()
    {
        await using var app = await TestApp.StartAsync(
            ["app/page.tsx"],
            map: a => a.MapPageLoader("/", () => Page.Props(new { Later = Page.Defer(Task.FromResult(3)) })));

        var response = await app.GetDataAsync("/");

        Assert.Equal("application/x-ndjson", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no", AccelBuffering(response));
    }

    [Fact]
    public async Task JsonPayload_IsLeftToTheProxy()
    {
        await using var app = await TestApp.StartAsync(
            ["app/page.tsx"],
            map: a => a.MapPageLoader("/", () => Page.Props(new { Now = 3 })));

        var response = await app.GetDataAsync("/");

        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Null(AccelBuffering(response));
    }

    [Fact]
    public async Task ClientRenderShell_WithDeferredValues_TellsProxiesNotToBufferIt()
    {
        await using var app = await ClientRenderFallbackTests.StartAsync(
            map: a => a.MapPageLoader("/", () => Page.Props(new { Later = Page.Defer(Task.FromResult(3)) })));

        var response = await app.GetDocumentAsync("/");
        var html = await response.Content.ReadAsStringAsync(Ct);

        Assert.Contains("self.__netjes_d(", html);
        Assert.Equal("no", AccelBuffering(response));
    }

    [Fact]
    public async Task ClientRenderShell_WithoutDeferredValues_IsLeftToTheProxy()
    {
        await using var app = await ClientRenderFallbackTests.StartAsync(
            map: a => a.MapPageLoader("/", () => Page.Props(new { Now = 3 })));

        var response = await app.GetDocumentAsync("/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(AccelBuffering(response));
    }

    /// <summary>
    /// An app whose base policy caches every GET, added after Netjes's, as an app that calls <c>AddOutputCache</c>
    /// after <c>AddNetjes</c> does. In the Testing environment, where the output cache stores what it may.
    /// </summary>
    private static Task<TestApp> CachingEveryGetAsync(Action<WebApplication> map) =>
        TestApp.StartAsync(
            ["app/page.tsx"],
            map: map,
            services: s => s.AddOutputCache(o => o.AddBasePolicy(b => b.Cache())),
            configureApp: a => a.UseOutputCache(),
            environment: "Testing",
            mode: NetjesMode.Development);

    [Fact]
    public async Task UndeclaredEventStream_UnderACacheEveryGetPolicy_IsNotStored()
    {
        // Asked for without Accept: text/event-stream, so only the response tells it is a stream.
        var calls = 0;
        await using var app = await CachingEveryGetAsync(a => a.MapGet("/events", (HttpContext http) =>
        {
            Interlocked.Increment(ref calls);
            return HandWrittenStream(http, Task.CompletedTask);
        }));

        var first = await app.Client.GetStringAsync("/events", Ct);
        var second = await app.Client.GetStringAsync("/events", Ct);

        Assert.Equal(2, calls);
        Assert.Equal("data: 1\n\ndata: 2\n\n", first);
        Assert.Equal(first, second);
    }

    [Fact]
    public async Task JsonEndpoint_UnderACacheEveryGetPolicy_IsStillStored()
    {
        var calls = 0;
        await using var app = await CachingEveryGetAsync(a => a.MapGet("/api/count", () => Interlocked.Increment(ref calls)));

        await app.Client.GetStringAsync("/api/count", Ct);
        await app.Client.GetStringAsync("/api/count", Ct);

        Assert.Equal(1, calls);
    }

    /// <summary>
    /// The request-stage rule reads <c>Accept</c> as a list of media ranges: any spelling of <c>text/event-stream</c>,
    /// at any quality but 0, keeps the request out of the output cache, whatever its endpoint then answers. A JSON
    /// endpoint shows it, since its response alone would be stored.
    /// </summary>
    [Theory]
    [InlineData("TEXT/Event-Stream", 2)]
    [InlineData("application/json;q=0.9, text/event-stream;q=0.5", 2)]
    [InlineData("text/event-stream;q=0", 1)]
    [InlineData("application/json", 1)]
    public async Task RequestThatAcceptsAnEventStream_UnderACacheEveryGetPolicy_IsNotCached(string accept, int expectedCalls)
    {
        var calls = 0;
        await using var app = await CachingEveryGetAsync(a => a.MapGet("/api/count", () => Interlocked.Increment(ref calls)));

        for (var i = 0; i < 2; i++)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "/api/count");
            request.Headers.TryAddWithoutValidation("Accept", accept);
            (await app.Client.SendAsync(request, Ct)).EnsureSuccessStatusCode();
        }

        Assert.Equal(expectedCalls, calls);
    }

    /// <summary>
    /// A page asked for with <c>Accept: text/event-stream</c> is treated as any other endpoint: under a base policy that
    /// caches every GET it is rendered, neither served from the cache nor stored, while the same page asked for as usual
    /// is still cached. Skipping a page's cache this way gives a visitor nothing a query the page does not read would
    /// not. A page's own <c>CachePage</c>, like any policy on the endpoint itself, runs after the base policies and
    /// still applies.
    /// </summary>
    [Fact]
    public async Task Page_AskedForAsAnEventStream_IsLeftOutOfTheBasePolicy_ButNotOutOfItsOwn()
    {
        var loads = new Dictionary<string, int>();
        await using var app = await TestApp.StartAsync(
            ["app/page.tsx", "app/cached/page.tsx"],
            map: a =>
            {
                a.MapPageLoader("/", () => Page.Props(new { Load = loads["/"] = loads.GetValueOrDefault("/") + 1 }));
                a.MapPageLoader("/cached", () => Page.Props(new { Load = loads["/cached"] = loads.GetValueOrDefault("/cached") + 1 }))
                    .CachePage(TimeSpan.FromMinutes(5));
            },
            services: s => s.AddOutputCache(o => o.AddBasePolicy(b => b.Cache())),
            configureApp: a => a.UseOutputCache(),
            environment: "Testing",
            mode: NetjesMode.Development);

        async Task GetAsync(string path, bool eventStream)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add(NetjesHeaders.Data, "1");
            if (eventStream)
            {
                request.Headers.Accept.ParseAdd("text/event-stream");
            }

            (await app.Client.SendAsync(request, Ct)).EnsureSuccessStatusCode();
        }

        foreach (var path in new[] { "/", "/cached" })
        {
            await GetAsync(path, eventStream: true);
            await GetAsync(path, eventStream: true);
            await GetAsync(path, eventStream: false);
            await GetAsync(path, eventStream: false);
        }

        // "/": both event-stream requests rendered, then one render stored and served. "/cached": one render for all.
        Assert.Equal((3, 1), (loads["/"], loads["/cached"]));
    }

    public static TheoryData<string> Streams => ["typed", "declared", "undeclared"];

    /// <summary>
    /// Two visitors subscribe to one stream at once. The output cache holds back the requests for one key while the
    /// first of them runs, so without a decision before the endpoint runs, the second would wait for the first's stream
    /// to end. Each stream stays open until both have read event 1. Only the undeclared stream is asked for with
    /// <c>Accept: text/event-stream</c>: the other two must be told by their endpoint's metadata alone, so each rule of
    /// the decision has a case of its own.
    /// </summary>
    [Theory]
    [MemberData(nameof(Streams))]
    public async Task TwoSubscribers_UnderACacheEveryGetPolicy_BothGetTheFirstEventWhileTheStreamsAreOpen(string stream)
    {
        var bothRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        await using var app = await CachingEveryGetAsync(a =>
        {
            switch (stream)
            {
                case "typed":
                    a.MapGet("/events", (CancellationToken ct) =>
                    {
                        Interlocked.Increment(ref calls);
                        return TypedResults.ServerSentEvents(Events(bothRead.Task, ct));
                    });
                    break;
                case "declared":
                    // A handler with a parameter besides the context, so it maps as a route handler that takes metadata.
                    a.MapGet("/events", (HttpContext http, CancellationToken ct) =>
                    {
                        Interlocked.Increment(ref calls);
                        return HandWrittenStream(http, bothRead.Task);
                    }).Produces(StatusCodes.Status200OK, contentType: "text/event-stream");
                    break;
                default:
                    a.MapGet("/events", (HttpContext http) =>
                    {
                        Interlocked.Increment(ref calls);
                        return HandWrittenStream(http, bothRead.Task);
                    });
                    break;
            }
        });

        async Task<(StreamReader Reader, string First)> SubscribeAsync()
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "/events");
            if (stream == "undeclared")
            {
                request.Headers.Accept.ParseAdd("text/event-stream");
            }

            var response = await app.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Ct);
            var reader = new StreamReader(await response.Content.ReadAsStreamAsync(Ct));
            return (reader, (await reader.ReadLineAsync(Ct))!);
        }

        var subscribers = await Task.WhenAll(SubscribeAsync(), SubscribeAsync()).WaitAsync(Bound, Ct);
        bothRead.SetResult();

        Assert.Equal(2, calls);
        Assert.All(subscribers, s => Assert.Equal("data: 1", s.First));
        foreach (var (reader, _) in subscribers)
        {
            Assert.Contains("data: 2", await reader.ReadToEndAsync(Ct));
            reader.Dispose();
        }
    }
}

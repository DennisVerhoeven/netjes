using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Netjes.Tests.Endpoints;

public class AnswerInPartsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly string[] Files = ["app/layout.tsx", "app/page.tsx"];

    private static HttpRequestMessage Request(bool parts = true)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add("X-Netjes-Data", "1");
        if (parts) request.Headers.Add("X-Netjes-Parts", "1");
        request.Headers.AcceptEncoding.ParseAdd("gzip");
        return request;
    }

    [Fact]
    public async Task LayoutReachesProxyBeforePageFinishes()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var app = await TestApp.StartAsync(Files, kestrel: true, map: a =>
        {
            a.MapLayoutLoader("/", () => Page.Props(new { Title = "Outer" }));
            a.MapPageLoader("/", async () =>
            {
                await release.Task.WaitAsync(Ct);
                return Page.Props(new { Title = "Inner" });
            }).AnswerInParts();
        });
        await using var proxy = await BufferingProxy.StartAsync(app.Client.BaseAddress!);
        using var response = await proxy.Client.SendAsync(Request(), HttpCompletionOption.ResponseHeadersRead, Ct);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(Ct));
        var first = await reader.ReadLineAsync(Ct);
        release.SetResult();
        Assert.Contains("Outer", first);
        Assert.DoesNotContain("Inner", first);
        Assert.Contains("Inner", await reader.ReadLineAsync(Ct));
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Contains("X-Netjes-Parts", response.Headers.Vary);
        Assert.Empty(proxy.Buffered);
    }

    [Theory]
    [InlineData("cookie")]
    [InlineData("header")]
    [InlineData("session")]
    public async Task LateWriteSwitchesToWholeResponses(string kind)
    {
        await using var app = await TestApp.StartAsync(Files, kestrel: true,
            services: s => { s.AddDistributedMemoryCache(); s.AddSession(); },
            configureApp: a => a.UseSession(), map: a =>
        {
            a.MapLayoutLoader("/", () => Page.Props());
            a.MapPageLoader("/", (HttpContext http) =>
            {
                try
                {
                    if (kind == "cookie") http.Response.Cookies.Append("visited", "yes");
                    else if (kind == "header") http.Response.Headers["X-Test"] = "value";
                    else http.Session.SetString("test", "yes");
                }
                catch (InvalidOperationException) { }
                return Page.Props();
            }).AnswerInParts();
        });
        using var first = await app.Client.SendAsync(Request(), Ct);
        Assert.Contains("\"whole\"", await first.Content.ReadAsStringAsync(Ct));
        foreach (var parts in new[] { false, true })
        {
            using var whole = await app.Client.SendAsync(Request(parts), Ct);
            Assert.Equal("application/json", whole.Content.Headers.ContentType?.MediaType);
            Assert.True(whole.Headers.Contains(kind == "header" ? "X-Test" : "Set-Cookie"));
        }
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("redirect")]
    [InlineData("missing")]
    [InlineData("error")]
    public async Task TerminalResult(string kind)
    {
        var called = false;
        await using var app = await TestApp.StartAsync(Files, map: a =>
        {
            a.MapLayoutLoader("/", () => kind == "stop" ? Page.NotFound() : Page.Props());
            a.MapPageLoader("/", () =>
            {
                called = true;
                return kind switch
                {
                    "redirect" => Page.Redirect("/other"),
                    "missing" => Page.NotFound(),
                    "error" => throw new ApplicationException("failure"),
                    _ => Page.Props(new { Secret = "private" }),
                };
            }).AnswerInParts();
        });
        using var response = await app.Client.SendAsync(Request(), Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("private", body);
        Assert.Equal(kind != "stop", called);
        var lines = body.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(kind == "stop" ? 1 : 2, lines.Length);
        var last = JsonNode.Parse(lines[^1])!;
        if (kind == "redirect") Assert.Equal("/other", (string?)last["location"]);
        else Assert.Equal(kind == "error" ? 500 : 404, (int?)last["status"]);
    }

    [Fact]
    public async Task WithoutOptInBothCookiesSurvive()
    {
        await using var app = await TestApp.StartAsync(Files, services: s => s.AddSingleton<TimeProvider>(new FixedTime()), configureApp: a => a.Use(async (http, next) =>
        {
            http.Response.OnStarting(() =>
            {
                if (http.Items.ContainsKey("visited")) http.Response.Cookies.Append("visited", "yes");
                return Task.CompletedTask;
            });
            await next(http);
        }), map: a =>
        {
            a.MapLayoutLoader("/", () => Page.Props());
            a.MapPageLoader("/", (HttpContext http) =>
            {
                http.Items["visited"] = true;
                if (!http.Response.HasStarted) http.Response.Cookies.Append("direct", "yes");
                return Page.Props();
            }).WithMetadata(new Netjes.Routing.OmitAntiforgeryTokenMetadata());
        });
        string? expected = null;
        foreach (var parts in new[] { false, true })
        {
            using var response = await app.Client.SendAsync(Request(parts), Ct);
            Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
            var body = await response.Content.ReadAsStringAsync(Ct);
            expected ??= body;
            Assert.Equal(expected, body);
            var cookies = response.Headers.GetValues("Set-Cookie");
            Assert.Contains(cookies, c => c.StartsWith("visited=", StringComparison.Ordinal));
            Assert.Contains(cookies, c => c.StartsWith("direct=", StringComparison.Ordinal));
        }
    }

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    public async Task WholeWhenDisabledOrCachedOrNotRequested(bool enabled, bool requestParts, bool cached)
    {
        var order = new List<string>();
        await using var app = await TestApp.StartAsync(Files, configure: o => o.InstantLoading = enabled, map: a =>
        {
            a.MapLayoutLoader("/", () => { order.Add("layout"); return Page.Props(); });
            var page = a.MapPageLoader("/", () => { order.Add("page"); return Page.Props(); }).AnswerInParts();
            if (cached) page.CachePage(TimeSpan.FromMinutes(1));
        });
        using var response = await app.Client.SendAsync(Request(requestParts), Ct);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(["page", "layout"], order);
    }
}

using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.Authentication;
using System.Security.Claims;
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

    [Theory]
    [InlineData("deny", true)]
    [InlineData("secure", true)]
    [InlineData("consent", true)]
    [InlineData("deny", false)]
    [InlineData("secure", false)]
    [InlineData("consent", false)]
    public async Task CookiePolicyAppliesToLayoutAndPage(string policy, bool parts)
    {
        await using var app = await TestApp.StartAsync(Files, kestrel: true, configureApp: a =>
            a.UseCookiePolicy(new CookiePolicyOptions
            {
                CheckConsentNeeded = _ => policy == "consent",
                OnAppendCookie = context =>
                {
                    if (policy == "deny") context.IssueCookie = false;
                    if (policy == "secure")
                    {
                        context.CookieOptions.Secure = true;
                        context.CookieOptions.SameSite = SameSiteMode.Strict;
                    }
                }
            }), map: a =>
        {
            a.MapLayoutLoader("/", (HttpContext http) =>
            {
                http.Response.Cookies.Append("visitor", "alice");
                return Page.Props(new { Title = "Layout" });
            });
            a.MapPageLoader("/", (HttpContext http) =>
            {
                http.Response.Cookies.Append("reader", "bob");
                return Page.Props(new { Title = "Page" });
            }).AnswerInParts();
        });
        using var response = await app.Client.SendAsync(Request(parts), Ct);
        CheckCookies(response, "visitor");
        if (parts)
        {
            Assert.Contains("\"whole\"", await response.Content.ReadAsStringAsync(Ct));
            using var retry = await app.Client.SendAsync(Request(false), Ct);
            CheckCookies(retry, "visitor");
            CheckCookies(retry, "reader");
        }
        else CheckCookies(response, "reader");

        void CheckCookies(HttpResponseMessage answer, string key)
        {
            var values = answer.Headers.TryGetValues("Set-Cookie", out var headers) ? headers : [];
            var matches = values.Where(c => c.StartsWith(key + "=", StringComparison.Ordinal));
            if (policy != "secure") Assert.Empty(matches);
            else
            {
                var cookie = Assert.Single(matches);
                Assert.Contains("; secure", cookie, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    private sealed class TestTrailers : IHttpResponseTrailersFeature
    {
        public IHeaderDictionary Trailers { get; set; } = new HeaderDictionary();
    }

    [Fact]
    public async Task MiddlewareKeepsItsBodyTrailersCompressionAndCallbacks()
    {
        var trailers = new TestTrailers();
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var app = await TestApp.StartAsync(Files, kestrel: true,
            services: s => s.AddResponseCompression(o => o.MimeTypes = ["application/x-ndjson"]),
            configureApp: a =>
            {
                a.UseResponseCompression();
                a.Use(async (http, next) =>
                {
                    http.Features.Set<IHttpResponseTrailersFeature>(trailers);
                    http.Response.StatusCode = 202;
                    http.Items["body"] = http.Features.GetRequiredFeature<IHttpResponseBodyFeature>();
                    http.Response.Headers["X-Accel-Buffering"] = "middleware";
                    http.Response.OnStarting(() =>
                    {
                        http.Response.Headers["X-Started"] = "yes";
                        return Task.CompletedTask;
                    });
                    http.Response.OnCompleted(() =>
                    {
                        completed.SetResult();
                        return Task.CompletedTask;
                    });
                    await next(http);
                });
            }, map: a =>
            {
                a.MapLayoutLoader("/", (HttpContext http) =>
                {
                    Assert.Same(http.Items["body"], http.Features.Get<IHttpResponseBodyFeature>());
                    return Page.Props();
                });
                a.MapPageLoader("/", (HttpContext http) =>
                {
                    http.Response.AppendTrailer("X-Finished", "yes");
                    return Page.Props();
                }).AnswerInParts();
            });
        using var response = await app.Client.SendAsync(Request(), Ct);
        Assert.Equal(202, (int)response.StatusCode);
        Assert.Equal("yes", Assert.Single(response.Headers.GetValues("X-Started")));
        Assert.Equal("middleware", Assert.Single(response.Headers.GetValues("X-Accel-Buffering")));
        Assert.Contains("gzip", response.Content.Headers.ContentEncoding);
        await completed.Task.WaitAsync(Ct);
        Assert.Equal("yes", trailers.Trailers["X-Finished"]);
    }

    [Fact]
    public async Task LayoutLineCarriesDestinationCultureAndMount()
    {
        Assert.False((await LayoutLineAsync(placement: null)).AsObject().ContainsKey("placements"));
        var placement = (await LayoutLineAsync(new PagePackagePlacement("/[lang]/office", ["/people"])))["placements"]![TestPagePackage.Name]!;
        Assert.Equal("/nl/office", (string?)placement["url"]);
        Assert.Equal("/people", (string?)Assert.Single(placement["paths"]!.AsArray()));
    }

    private static async Task<JsonNode> LayoutLineAsync(PagePackagePlacement? placement)
    {
        await using var app = await TestApp.StartAsync(["app/layout.tsx", "app/[lang]/about/page.tsx"],
            prepareRoot: root => TestPagePackage.Install(root, ["app/page.tsx"]),
            services: s => s.AddNetjesLocalization(o => o.SupportedCultures = ["en", "nl"]),
            configureApp: a => a.UseNetjesLocalization(),
            map: a =>
            {
                _ = placement is null
                    ? a.MapPagePackage(TestPagePackage.Descriptor, "/[lang]/help")
                    : a.MapPagePackage(TestPagePackage.Descriptor, "/[lang]/help", placement);
                a.MapLayoutLoader("/", () => Page.Props());
                a.MapPageLoader("/[lang]/about", () => Page.Props()).AnswerInParts();
            });
        using var request = Request();
        request.RequestUri = new Uri("/nl/about", UriKind.Relative);
        using var response = await app.Client.SendAsync(request, Ct);
        var line = JsonNode.Parse((await response.Content.ReadAsStringAsync(Ct)).Split('\n')[0])!;
        Assert.Equal("layout", (string?)line["kind"]);
        Assert.Equal("nl", (string?)line["locale"]);
        Assert.Equal("/nl/help", (string?)line["mounts"]![TestPagePackage.Name]);
        return line;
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
        Assert.True(response.Headers.Contains("Set-Cookie"));
        Assert.Contains("X-Netjes-Data", response.Headers.Vary);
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
            if (kind == "cookie") Assert.Contains(whole.Headers.GetValues("Set-Cookie"), value => value.StartsWith("visited=", StringComparison.Ordinal));
            if (kind == "session") Assert.Contains(whole.Headers.GetValues("Set-Cookie"), value => value.StartsWith(".AspNetCore.Session=", StringComparison.Ordinal));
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationBetweenLoadersStopsTheChain(bool nested)
    {
        var calls = new List<string>();
        var files = new List<string> { "app/layout.tsx", "app/inner/page.tsx" };
        if (nested) files.Add("app/inner/layout.tsx");
        await using var app = await TestApp.StartAsync(files, map: a =>
        {
            a.MapLayoutLoader("/", (HttpContext http) =>
            {
                calls.Add("outer");
                http.RequestAborted = new CancellationToken(canceled: true);
                // No flush between the loaders to observe cancellation on their behalf.
                return Page.Props(new { Later = Page.Defer(Task.FromResult(1)) });
            });
            if (nested) a.MapLayoutLoader("/inner", () => { calls.Add("inner"); return Page.Props(); });
            a.MapPageLoader("/inner", () => { calls.Add("page"); return Page.Props(); }).AnswerInParts();
        });
        using var request = Request();
        request.RequestUri = new Uri("/inner", UriKind.Relative);
        using var response = await app.Client.SendAsync(request, Ct);
        Assert.Equal(["outer"], calls);
    }

    [Fact]
    public async Task RefusingInnerLayoutEndsTheStreamBeforePageData()
    {
        var called = false;
        await using var app = await TestApp.StartAsync(["app/layout.tsx", "app/inner/layout.tsx", "app/inner/page.tsx"], map: a =>
        {
            a.MapLayoutLoader("/", () => Page.Props(new { Title = "Public" }));
            a.MapLayoutLoader("/inner", () => Page.NotFound());
            a.MapPageLoader("/inner", () =>
            {
                called = true;
                return Page.Props(new { Secret = "restricted" });
            }).AnswerInParts();
        });
        using var request = Request();
        request.RequestUri = new Uri("/inner", UriKind.Relative);
        using var response = await app.Client.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.False(called);
        Assert.DoesNotContain("restricted", body);
        var lines = body.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains("Public", lines[0]);
        Assert.Equal(404, (int?)JsonNode.Parse(lines[1])!["status"]);
        Assert.Equal(200, (int)response.StatusCode);
    }

    [Fact]
    public async Task TwoLayoutsThenPageThenDeferredValues()
    {
        var order = new List<string>();
        await using var app = await TestApp.StartAsync(["app/layout.tsx", "app/inner/layout.tsx", "app/inner/page.tsx"], map: a =>
        {
            a.MapLayoutLoader("/", () => { order.Add("outer"); return Page.Props(); });
            a.MapLayoutLoader("/inner", () => { order.Add("inner"); return Page.Props(); });
            a.MapPageLoader("/inner", () =>
            {
                order.Add("page");
                return Page.Props(new { Later = Page.Defer(Task.FromResult(17)) });
            }).AnswerInParts();
        });
        using var request = Request();
        request.RequestUri = new Uri("/inner", UriKind.Relative);
        using var response = await app.Client.SendAsync(request, Ct);
        Assert.Equal(["outer", "inner", "page"], order);
        var body = await response.Content.ReadAsStringAsync(Ct);
        var lines = body.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonNode.Parse(line)!).ToArray();
        Assert.Equal(4, lines.Length);
        Assert.Single(lines[0]["segments"]!.AsArray());
        Assert.Equal(2, lines[1]["segments"]!.AsArray().Count);
        Assert.Equal("page", (string?)lines[2]["kind"]);
        Assert.Equal(17, (int?)lines[3]["value"]);
    }

    [Fact]
    public async Task InnerCookieRequestsWholeBeforePageLoaderRuns()
    {
        var calls = 0;
        await using var app = await TestApp.StartAsync(["app/layout.tsx", "app/inner/layout.tsx", "app/inner/page.tsx"], map: a =>
        {
            a.MapLayoutLoader("/", () => Page.Props());
            a.MapLayoutLoader("/inner", (HttpContext http) =>
            {
                http.Response.Cookies.Append("inner", "yes");
                return Page.Props();
            });
            a.MapPageLoader("/inner", () => { calls++; return Page.Props(); }).AnswerInParts();
        });
        using var request = Request();
        request.RequestUri = new Uri("/inner", UriKind.Relative);
        using var response = await app.Client.SendAsync(request, Ct);
        Assert.Contains("\"whole\"", await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task DeferredLayoutAndDescendantsWaitForThePageRegistry()
    {
        await using var app = await TestApp.StartAsync(
            ["app/layout.tsx", "app/a/layout.tsx", "app/a/b/layout.tsx", "app/a/b/page.tsx"], map: a =>
            {
                a.MapLayoutLoader("/", () => Page.Props());
                a.MapLayoutLoader("/a", () => Page.Props(new { Later = Page.Defer(Task.FromResult(17)) }));
                a.MapLayoutLoader("/a/b", () => Page.Props());
                a.MapPageLoader("/a/b", () => Page.Props()).AnswerInParts();
            });
        using var request = Request();
        request.RequestUri = new Uri("/a/b", UriKind.Relative);
        using var response = await app.Client.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        var lines = body.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonNode.Parse(line)!).ToArray();
        Assert.Equal(3, lines.Length);
        Assert.Equal("layout", (string?)lines[0]["kind"]);
        Assert.Single(lines[0]["segments"]!.AsArray());
        Assert.Equal("page", (string?)lines[1]["kind"]);
        Assert.Equal(3, lines[1]["segments"]!.AsArray().Count);
        Assert.Equal(17, (int?)lines[2]["value"]);
    }

    [Fact]
    public async Task WithoutALayoutLoaderTheResponseFeatureStaysInPlace()
    {
        await using var app = await TestApp.StartAsync(Files, configureApp: a => a.Use((http, next) =>
        {
            http.Items["response"] = http.Features.Get<IHttpResponseFeature>();
            return next(http);
        }), map: a => a.MapPageLoader("/", (HttpContext http) =>
            Page.Props(new { Original = ReferenceEquals(http.Items["response"], http.Features.Get<IHttpResponseFeature>()) }))
            .AnswerInParts());
        using var response = await app.Client.SendAsync(Request(), Ct);
        var page = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.True((bool?)page!["props"]!["original"]);
    }

    [Fact]
    public async Task WithoutALayoutLoaderThePageCanStillWriteHeaders()
    {
        await using var app = await TestApp.StartAsync(Files, map: a =>
            a.MapPageLoader("/", (HttpContext http) =>
            {
                http.Response.Headers["X-Page"] = "whole";
                return Page.Props();
            }).AnswerInParts());
        using var response = await app.Client.SendAsync(Request(), Ct);
        Assert.Equal("whole", Assert.Single(response.Headers.GetValues("X-Page")));
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
    }
}

public class AnswerInPartsTestsHeaders
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyOptedInPagesStreamAndOverridePublicCaching(bool optedIn)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var app = await TestApp.StartAsync(["app/layout.tsx", "app/report/page.tsx"], map: a =>
        {
            a.MapLayoutLoader("/", () => Page.Props());
            var page = a.MapPageLoader("/report", (HttpContext http) =>
            {
                http.Response.Headers["X-Report"] = "download";
                return Page.Props();
            }).WithMetadata(new Netjes.Routing.OmitAntiforgeryTokenMetadata());
            if (optedIn) page.AnswerInParts();
        }, configureApp: a => a.Use(async (http, next) =>
        {
            http.Response.Headers.CacheControl = "public, max-age=60";
            await next(http);
        }));
        using var request = new HttpRequestMessage(HttpMethod.Get, "/report");
        request.Headers.Add("X-Netjes-Data", "1");
        request.Headers.Add("X-Netjes-Parts", "1");
        using var response = await app.Client.SendAsync(request, ct);
        if (!optedIn)
        {
            Assert.True(response.Headers.CacheControl?.Public);
            Assert.Equal("download", Assert.Single(response.Headers.GetValues("X-Report")));
            return;
        }

        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("no", Assert.Single(response.Headers.GetValues("X-Accel-Buffering")));
        Assert.Contains("\"whole\"", await response.Content.ReadAsStringAsync(ct));
        Assert.Contains(app.Logs, log => log.Message.Contains("/report") && log.Message.Contains("X-Report"));
    }
}

public class AnswerInPartsTestsWrites
{
    private sealed class LateResult(Action<HttpContext> write) : IResult
    {
        public Task ExecuteAsync(HttpContext http)
        {
            write(http);
            return Page.Props(new { Private = "withhold" }).ExecuteAsync(http);
        }
    }

    [Theory]
    [InlineData("retained")]
    [InlineData("cookies")]
    [InlineData("starting")]
    [InlineData("status")]
    [InlineData("shared")]
    [InlineData("result")]
    [InlineData("remove")]
    public async Task SwallowedWriteAnywhereInTheEndpointRequestsWhole(string kind)
    {
        IHeaderDictionary? headers = null;
        IResponseCookies? cookies = null;
        void Write(HttpContext http)
        {
            try
            {
                if (kind == "retained") headers!["X-Visited"] = "yes";
                else if (kind == "remove") headers!.Remove("X-Missing");
                else if (kind == "cookies") cookies!.Append("visited", "yes");
                else if (kind == "starting") http.Response.OnStarting(() => Task.CompletedTask);
                else if (kind == "status") http.Response.StatusCode = 201;
                else http.Response.Headers["X-Visited"] = "yes";
            }
            catch (InvalidOperationException) { }
        }
        await using var app = await TestApp.StartAsync(["app/layout.tsx","app/page.tsx"], kestrel:true,
            configure: o => o.SharedProps = http =>
            {
                if (kind == "shared") Write(http);
                return ValueTask.FromResult<object?>(null);
            }, map: a =>
            {
                a.MapLayoutLoader("/", (HttpContext http) =>
                {
                    headers = http.Response.Headers;
                    cookies = http.Response.Cookies;
                    return Page.Props();
                });
                a.MapPageLoader("/", (HttpContext http) =>
                {
                    if (kind == "result") return (IResult)new LateResult(Write);
                    if (kind != "shared") Write(http);
                    return Page.Props(new { Private = "withhold" });
                }).AnswerInParts();
            });
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add(NetjesHeaders.Data, "1");
        request.Headers.Add(NetjesHeaders.Parts, "1");
        using var response = await app.Client.SendAsync(request, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("\"whole\"", body);
        Assert.DoesNotContain("withhold", body);
    }
}

public class AnswerInPartsTestsMetadata
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HttpRequestMessage Request(string path)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add(NetjesHeaders.Data, "1");
        request.Headers.Add(NetjesHeaders.Parts, "1");
        return request;
    }

    [Fact]
    public async Task MissingImageDescriptionKeepsTheStreamUncached()
    {
        await using var app = await TestApp.StartAsync([], environment:"Production", sidecar:"generated-images-sidecar.mjs",
            prepareRoot: root =>
            {
                TestPagePackage.WriteBuild(root, ["app/layout.tsx","app/posts/[slug]/page.tsx"], []);
                var server = Path.Combine(root,"dist","server");
                Directory.CreateDirectory(server);
                File.WriteAllText(Path.Combine(server,"metadata-images.json"),
                    """{"version":"test-build","files":["posts/[slug]/opengraph-image.tsx"]}""");
                File.WriteAllText(Path.Combine(root,"fail-image-info"), "");
            }, map: a =>
            {
                a.MapLayoutLoader("/", () => Page.Props());
                a.MapPageLoader("/posts/[slug]", () => Page.Props(new { Message = "complete" })).AnswerInParts();
            });
        using var response = await app.Client.SendAsync(Request("/posts/welcome"),Ct);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Contains("complete", await response.Content.ReadAsStringAsync(Ct));
    }

    [Theory]
    [InlineData(404)]
    [InlineData(500)]
    public async Task MetricCountsTerminalStatus(int status)
    {
        using var listener = new System.Diagnostics.Metrics.MeterListener();
        var route = "/metric" + status;
        var measured = new System.Collections.Concurrent.ConcurrentQueue<int>();
        listener.InstrumentPublished = (instrument, meter) =>
        {
            if (instrument.Name == "netjes.render.duration") meter.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<double>((_, _, tags, _) =>
        {
            var values = tags.ToArray().ToDictionary(t => t.Key, t => t.Value);
            if (values.Values.Contains(route)) measured.Enqueue((int)values["http.response.status_code"]!);
        });
        listener.Start();
        await using var app = await TestApp.StartAsync(["app/layout.tsx","app" + route + "/page.tsx"], map:a =>
        {
            a.MapLayoutLoader("/", () => Page.Props());
            a.MapPageLoader(route, () => status == 404 ? Page.NotFound() : throw new ApplicationException("failure")).AnswerInParts();
        });
        using var response = await app.Client.SendAsync(Request(route), Ct);
        Assert.Equal(200, (int)response.StatusCode);
        Assert.Contains(status, measured);
    }
}

public class AnswerInPartsTestsAccess
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HttpRequestMessage Request()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add(NetjesHeaders.Data, "1");
        request.Headers.Add(NetjesHeaders.Parts, "1");
        return request;
    }

    [Fact]
    public async Task StreamTokenAuthorizesAFormPost()
    {
        await using var app = await TestApp.StartAsync(["app/layout.tsx","app/page.tsx"], map: a =>
        {
            a.MapLayoutLoader("/", () => Page.Props());
            a.MapPageLoader("/", () => Page.Props()).AnswerInParts();
            a.MapPageAction("/", () => Page.Props(new { Saved = true }));
        });
        using var response = await app.Client.SendAsync(Request(), Ct);
        var lines = (await response.Content.ReadAsStringAsync(Ct)).Split('\n');
        var token = JsonNode.Parse(lines[1])!["antiforgery"]!;
        using var post = new HttpRequestMessage(HttpMethod.Post, "/")
        {
            Content = new FormUrlEncodedContent([new((string)token["formFieldName"]!, (string)token["requestToken"]!)])
        };
        post.Headers.Add(NetjesHeaders.Data, "1");
        post.Headers.Add("Cookie", string.Join("; ", response.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0])));
        using var result = await app.Client.SendAsync(post, Ct);
        Assert.True((bool?)JsonNode.Parse(await result.Content.ReadAsStringAsync(Ct))!["props"]!["saved"]);
    }

    private sealed class ReaderPolicy : IOutputCachePolicy
    {
        public ValueTask CacheRequestAsync(OutputCacheContext context, CancellationToken cancellationToken)
        {
            var name = context.HttpContext.User.Identity!.Name!;
            context.CacheVaryByRules.VaryByValues["reader"] = name;
            context.EnableOutputCaching = context.AllowCacheLookup = context.AllowCacheStorage = true;
            return ValueTask.CompletedTask;
        }

        public ValueTask ServeFromCacheAsync(OutputCacheContext context, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask ServeResponseAsync(OutputCacheContext context, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    private static Task<TestApp> ProtectedApp(Action loaded, bool cache = false) => TestApp.StartAsync(["app/layout.tsx","app/page.tsx"],
        environment:"Testing", mode:NetjesMode.Development, services:s =>
        {
            s.AddAuthentication("Cookies").AddCookie("Cookies");
            s.AddAuthorization();
            s.AddOutputCache(options => options.AddPolicy("reader", new ReaderPolicy()));
        }, configureApp:a =>
        {
            a.UseAuthentication();
            a.UseAuthorization();
            a.UseOutputCache();
        }, map:a =>
        {
            a.MapGet("/login/{name}", (HttpContext http, string name) =>
                http.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, name)], "Cookies"))));
            a.MapLayoutLoader("/", (ClaimsPrincipal user) => { loaded(); return Page.Props(new { Owner = user.Identity!.Name }); });
            var page = a.MapPageLoader("/", (ClaimsPrincipal user) => Page.Props(new { Reader = user.Identity!.Name }))
                .RequireAuthorization().AnswerInParts();
            if (cache) page.CacheOutput("reader");
        });

    [Fact]
    public async Task ChallengePrecedesLayoutAndPage()
    {
        var loaded = false;
        await using var app = await ProtectedApp(() => loaded = true);
        using var response = await app.Client.SendAsync(Request(), Ct);
        Assert.False(loaded);
        Assert.NotEqual("application/x-ndjson", response.Content.Headers.ContentType?.MediaType);
        Assert.DoesNotContain("reader", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task EachIdentityReceivesOnlyItsOwnDataWithOutputCacheEnabled()
    {
        await using var app = await ProtectedApp(() => {});
        foreach (var name in new[] { "Alice", "Bob" })
        {
            using var login = await app.Client.GetAsync("/login/" + name, Ct);
            using var request = Request();
            request.Headers.Add("Cookie", login.Headers.GetValues("Set-Cookie").First().Split(';')[0]);
            using var response = await app.Client.SendAsync(request, Ct);
            var lines = (await response.Content.ReadAsStringAsync(Ct)).Split('\n');
            Assert.Equal(name, (string?)JsonNode.Parse(lines[0])!["segments"]![0]!["props"]!["owner"]);
            Assert.Equal(name, (string?)JsonNode.Parse(lines[1])!["props"]!["reader"]);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CachedAnswerIsReusedOnlyWithinTheSameIdentity(bool parts)
    {
        var loads = 0;
        await using var app = await ProtectedApp(() => loads++, cache: true);
        foreach (var (name, expected) in new[] { ("Alice", 1), ("Bob", 2), ("Alice", 2) })
        {
            using var login = await app.Client.GetAsync("/login/" + name, Ct);
            for (var visit = 0; visit < 2; visit++)
            {
                using var request = Request();
                if (!parts) request.Headers.Remove(NetjesHeaders.Parts);
                request.Headers.Add("Cookie", login.Headers.GetValues("Set-Cookie").First().Split(';')[0]);
                using var response = await app.Client.SendAsync(request, Ct);
                var body = await response.Content.ReadAsStringAsync(Ct);
                Assert.Contains(name, body);
                Assert.DoesNotContain(name == "Alice" ? "Bob" : "Alice", body);
                Assert.Equal(expected, loads);
            }
        }
        Assert.Equal(2, loads);
    }
}

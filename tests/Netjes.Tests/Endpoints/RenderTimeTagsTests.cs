using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Netjes.Tests.Endpoints;

public class RenderTimeTagsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RevalidateTagAsync_EvictsOnlyPagesWhoseLoadersAddedThatTag()
    {
        var loads = 0;
        await using var app = new CacheTagTestApp(
            ["app/posts/[id]/page.tsx"],
            map: a => a.MapPageLoader("/posts/[id]", (string id, IPageCacheTags tags) =>
            {
                tags.Add($"post:{id}");
                return Page.Props(new { Load = Interlocked.Increment(ref loads) });
            }).CachePage(TimeSpan.FromMinutes(5), "posts"));

        async Task<int?> LoadAsync(string id) => (int?)(await app.GetDataAsync($"/posts/{id}"))["props"]!["load"];
        var cache = app.Services.GetRequiredService<IPageCache>();
        Assert.Equal(1, await LoadAsync("a"));
        Assert.Equal(2, await LoadAsync("b"));
        Assert.Equal(1, await LoadAsync("a"));

        await cache.RevalidateTagAsync("POST:A", Ct);
        Assert.Equal(1, await LoadAsync("a"));

        await cache.RevalidateTagAsync("post:a", Ct);
        Assert.Equal(3, await LoadAsync("a"));
        Assert.Equal(2, await LoadAsync("b"));

        await cache.RevalidateTagAsync("posts", Ct);
        Assert.Equal(4, await LoadAsync("a"));
        Assert.Equal(5, await LoadAsync("b"));
    }

    [Fact]
    public async Task WithCacheTags_MergesTagsFromPageAndLayoutResultsWithoutTaggingReusedSegments()
    {
        var loads = 0;
        var layoutLoads = 0;
        await using var app = new CacheTagTestApp(
            ["app/layout.tsx", "app/page.tsx"],
            map: a =>
            {
                a.MapLayoutLoader("/", () => Page.Props(new { Load = Interlocked.Increment(ref layoutLoads) }).WithCacheTags("layout"));
                a.MapPageLoader("/", () => Page.Props(new { Load = Interlocked.Increment(ref loads) })
                    .WithCacheTags("page").WithQuery(["featured"], 1).WithCacheTags("featured").WithStatus(200))
                    .CachePage(TimeSpan.FromMinutes(5));
            });

        var first = await app.GetDataAsync("/");
        var layoutKey = (string)first["segments"]!.AsArray().Single(s => s?["key"] is not null)!["key"]!;
        async Task<int?> LoadAsync(string? key = null) => (int?)(await app.GetDataAsync("/", key))["props"]!["load"];
        var cache = app.Services.GetRequiredService<IPageCache>();
        await app.Client.GetStringAsync("/", Ct);
        Assert.Equal(3, await LoadAsync(layoutKey));
        Assert.Equal(2, layoutLoads);

        await cache.RevalidateTagAsync("layout", Ct);
        await app.Client.GetStringAsync("/", Ct);
        Assert.Equal(3, layoutLoads);
        Assert.Equal(5, await LoadAsync());
        Assert.Equal(4, layoutLoads);
        Assert.Equal(3, await LoadAsync(layoutKey));

        await cache.RevalidateTagAsync("page", Ct);
        Assert.Equal(6, await LoadAsync(layoutKey));
        await cache.RevalidateTagAsync("featured", Ct);
        Assert.Equal(7, await LoadAsync(layoutKey));
    }

    [Fact]
    public async Task PageDefer_TagsFromSeparateScopesReachTheStreamedEntry()
    {
        var loads = 0;
        await using var app = new CacheTagTestApp(
            ["app/page.tsx"],
            map: a => a.MapPageLoader("/", (IPageCacheTags requestTags) => Page.Props(new
            {
                Load = Interlocked.Increment(ref loads),
                Values = Enumerable.Range(1, 8).Select(i => Page.Defer(async services =>
                {
                    await Task.Yield();
                    var tags = services.GetRequiredService<IPageCacheTags>();
                    Assert.NotSame(requestTags, tags);
                    tags.Add($"value:{i}");
                    return i;
                })).ToArray(),
            })).CachePage(TimeSpan.FromMinutes(5)));

        async Task<string> FetchAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/");
            request.Headers.Add(NetjesHeaders.Data, "1");
            using var response = await app.Client.SendAsync(request, Ct);
            Assert.Equal("application/x-ndjson", response.Content.Headers.ContentType?.MediaType);
            return await response.Content.ReadAsStringAsync(Ct);
        }

        Assert.Contains("\"load\":1", await FetchAsync(), StringComparison.Ordinal);
        Assert.Contains("\"load\":1", await FetchAsync(), StringComparison.Ordinal);
        await app.Services.GetRequiredService<IPageCache>().RevalidateTagAsync("value:8", Ct);
        Assert.Contains("\"load\":2", await FetchAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CacheOutput_MergesLateTagsAndSkipsInvalidAndExcessTags()
    {
        var calls = 0;
        var maxLength = new string('a', 256);
        var tooLong = maxLength + "a";
        const string reserved = "NeTjEs-reserved";
        await using var app = new CacheTagTestApp(
            ["app/page.tsx"],
            map: a => a.MapGet("/file", async (HttpContext http, IPageCacheTags tags) =>
            {
                await http.Response.WriteAsync(Interlocked.Increment(ref calls).ToString(), http.RequestAborted);
                await http.Response.Body.FlushAsync(http.RequestAborted);
                tags.Add("files", "files", tooLong, reserved, "bad\rtag", maxLength);
                tags.Add(Enumerable.Range(1, 63).Select(i => $"file:{i}").ToArray());
            }).CacheOutput(policy => policy.Tag("files")));

        Task<string> FetchAsync() => app.Client.GetStringAsync("/file", Ct);
        var cache = app.Services.GetRequiredService<IPageCache>();
        Assert.Equal("1", await FetchAsync());
        var warnings = app.Logs.Where(l => l.Level == LogLevel.Warning).Select(l => l.Message).ToArray();
        Assert.Contains(warnings, warning => warning.Contains("256 characters", StringComparison.Ordinal));
        Assert.Contains(warnings, warning => warning.Contains("reserved netjes-", StringComparison.Ordinal));
        Assert.Contains(warnings, warning => warning.Contains("64 tags", StringComparison.Ordinal));

        foreach (var tag in new[] { tooLong, reserved, "bad\rtag", "file:63" })
        {
            await cache.RevalidateTagAsync(tag, Ct);
            Assert.Equal("1", await FetchAsync());
        }

        await cache.RevalidateTagAsync("file:62", Ct);
        Assert.Equal("2", await FetchAsync());
        await cache.RevalidateTagAsync(maxLength, Ct);
        Assert.Equal("3", await FetchAsync());
        await cache.RevalidateTagAsync("files", Ct);
        Assert.Equal("4", await FetchAsync());
    }

    [Theory]
    [InlineData("Testing", false, false)]
    [InlineData("Testing", true, false)]
    [InlineData("Development", true, true)]
    public async Task Add_WithoutAnEligibleCacheEntry_DoesNotCollectTags(string environment, bool outputCache, bool cacheEndpoint)
    {
        var calls = 0;
        await using var app = new CacheTagTestApp(
            ["app/page.tsx"],
            map: a =>
            {
                var endpoint = a.MapGet("/file", (IPageCacheTags tags) =>
                {
                    tags.Add("file:1", "netjes-reserved");
                    return Interlocked.Increment(ref calls).ToString();
                });
                if (cacheEndpoint)
                {
                    endpoint.CacheOutput();
                }
            },
            environment: environment,
            outputCache: outputCache);

        Assert.Equal("1", await app.Client.GetStringAsync("/file", Ct));
        await app.Services.GetRequiredService<IPageCache>().RevalidateTagAsync("file:1", Ct);
        Assert.Equal(cacheEndpoint ? "1" : "2", await app.Client.GetStringAsync("/file", Ct));
        Assert.DoesNotContain(app.Logs, log => log.Level == LogLevel.Warning
            && log.Message.Contains("render-time cache", StringComparison.Ordinal));
    }

    [Fact]
    public async Task OutputCache_UsesTagsAndStorageVetoAfterTheFirstFlush()
    {
        var calls = 0;
        await using var app = new CacheTagTestApp(
            ["app/page.tsx"],
            map: a => a.MapGet("/flush/{mode}", async (string mode, HttpContext http) =>
            {
                await http.Response.WriteAsync(Interlocked.Increment(ref calls).ToString(), http.RequestAborted);
                await http.Response.Body.FlushAsync(http.RequestAborted);
                Assert.True(http.Response.HasStarted);

                var cache = http.Features.Get<IOutputCacheFeature>()!.Context;
                cache.Tags.Add("after-flush");
                if (mode == "veto")
                {
                    cache.AllowCacheStorage = false;
                }
            }).CacheOutput());

        Assert.Equal("1", await app.Client.GetStringAsync("/flush/tag", Ct));
        Assert.Equal("1", await app.Client.GetStringAsync("/flush/tag", Ct));
        await app.Services.GetRequiredService<IOutputCacheStore>().EvictByTagAsync("after-flush", Ct);
        Assert.Equal("2", await app.Client.GetStringAsync("/flush/tag", Ct));

        Assert.Equal("3", await app.Client.GetStringAsync("/flush/veto", Ct));
        Assert.Equal("4", await app.Client.GetStringAsync("/flush/veto", Ct));
    }
}

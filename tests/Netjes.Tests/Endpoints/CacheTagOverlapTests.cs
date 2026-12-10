using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Netjes.Tests.Endpoints;

public class CacheTagOverlapTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public class WaitingRequests
    {
        [Fact]
        public async Task RevalidateTagAsync_DuringARender_DoesNotReuseItForAWaitingRequest()
        {
            var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            await using var app = new CacheTagTestApp(
                ["app/page.tsx"],
                map: a => a.MapGet("/file", async (IPageCacheTags tags, CancellationToken cancellation) =>
                {
                    var revision = Interlocked.Increment(ref calls);
                    if (revision == 1)
                    {
                        read.SetResult();
                        await resume.Task.WaitAsync(cancellation);
                    }

                    tags.Add("file:1");
                    return revision.ToString();
                }).CacheOutput(),
                beforeOutputCache: a => a.Use((http, next) =>
                {
                    var response = next(http);
                    // The in-memory lookup and request policies complete synchronously. If this request joins the
                    // first render, the cache middleware has already reached its wait by the time next returns.
                    if (http.Request.Headers.ContainsKey("After-Eviction"))
                    {
                        waiting.SetResult();
                    }

                    return response;
                }));

            using var secondClient = app.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false });
            secondClient.DefaultRequestHeaders.Add("After-Eviction", "1");
            var first = app.Client.GetStringAsync("/file", Ct);
            Task<string> second;
            try
            {
                await read.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
                await app.Services.GetRequiredService<IPageCache>().RevalidateTagAsync("file:1", Ct);
                second = secondClient.GetStringAsync("/file", Ct);
                await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            }
            finally
            {
                resume.SetResult();
            }

            Assert.Equal("1", await first);
            Assert.Equal("2", await second);
            Assert.Equal("2", await app.Client.GetStringAsync("/file", Ct));
        }
    }

    public class DirectStoreWrites
    {
        [Fact]
        public async Task CacheOutput_DoesNotChangeTagsOnAnUnrelatedMiddlewareWrite()
        {
            var calls = 0;
            await using var app = new CacheTagTestApp(
                ["app/page.tsx"],
                map: a => a.MapGet("/file", (IPageCacheTags tags) =>
                {
                    tags.Add("file:1");
                    return Interlocked.Increment(ref calls).ToString();
                }).CacheOutput(),
                afterOutputCache: a => a.UseMiddleware<WritesToStore>());

            Assert.Equal("1", await app.Client.GetStringAsync("/file", Ct));
            var store = app.Services.GetRequiredService<IOutputCacheStore>();
            var cache = app.Services.GetRequiredService<IPageCache>();
            Assert.Equal(new byte[] { 1 }, await store.GetAsync("independent-entry", Ct));

            await cache.RevalidateTagAsync("file:1", Ct);
            Assert.Equal(new byte[] { 1 }, await store.GetAsync("independent-entry", Ct));
            await cache.RevalidateTagAsync("independent-tag", Ct);
            Assert.Null(await store.GetAsync("independent-entry", Ct));
            Assert.Equal("2", await app.Client.GetStringAsync("/file", Ct));
        }

        private sealed class WritesToStore(RequestDelegate next, IOutputCacheStore store)
        {
            public async Task Invoke(HttpContext http)
            {
                await next(http);
                if (http.Request.Path == "/file")
                {
                    await store.SetAsync("independent-entry", [1], ["independent-tag"], TimeSpan.FromMinutes(1), http.RequestAborted);
                }
            }
        }
    }

    public class OuterCacheMiddleware
    {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task RevalidateTagAsync_AfterNext_DoesNotWaitForResponseCompletion(bool failWrite)
        {
            var revalidated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            resume.SetResult();
            await using var app = new CacheTagTestApp(
                ["app/page.tsx"],
                map: a => a.MapGet("/file", (IPageCacheTags tags) =>
                {
                    tags.Add("file:1");
                    return Interlocked.Increment(ref calls).ToString();
                }).CacheOutput(),
                services: services =>
                {
                    var store = services.Single(d => d.ServiceType == typeof(IOutputCacheStore));
                    services.Replace(ServiceDescriptor.Singleton<IOutputCacheStore>(sp => new GatedStore(
                        (IOutputCacheStore)store.ImplementationFactory!(sp), writing, resume, failWrite)));
                },
                beforeOutputCache: a => a.Use(async (http, next) =>
                {
                    await next(http);
                    if (http.Request.Headers.ContainsKey("Revalidate"))
                    {
                        try
                        {
                            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                            await http.RequestServices.GetRequiredService<IPageCache>().RevalidateTagAsync("file:1", timeout.Token);
                            revalidated.SetResult();
                        }
                        catch (Exception exception)
                        {
                            revalidated.SetException(exception);
                        }
                    }
                }));

            using var request = new HttpRequestMessage(HttpMethod.Get, "/file");
            request.Headers.Add("Revalidate", "1");
            using var response = await app.Client.SendAsync(request, Ct);
            response.EnsureSuccessStatusCode();
            Assert.True(writing.Task.IsCompletedSuccessfully);
            await revalidated.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.Equal("1", await response.Content.ReadAsStringAsync(Ct));
            Assert.Equal("2", await app.Client.GetStringAsync("/file", Ct));
            Assert.Equal("2", await app.Client.GetStringAsync("/file", Ct));
        }
    }

    public class LateCachePolicy
    {
        [Fact]
        public async Task Revalidation_DuringARender_VetoesStorageWhenALatePolicyTagWasEvicted()
        {
            var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            await using var app = new CacheTagTestApp(
                ["app/page.tsx"],
                map: a => a.MapGet("/file", async (CancellationToken cancellation) =>
                {
                    var revision = Interlocked.Increment(ref calls);
                    if (revision == 1)
                    {
                        read.SetResult();
                        await resume.Task.WaitAsync(cancellation);
                    }

                    return revision.ToString();
                }).CacheOutput("late-tags"),
                services: services => services.AddOutputCache(options => options.AddPolicy("late-tags", new ResponseTagsPolicy("late:file"))));

            var first = app.Client.GetStringAsync("/file", Ct);
            try
            {
                await read.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
                await app.Services.GetRequiredService<IPageCache>().RevalidateTagAsync("late:file", Ct);
            }
            finally
            {
                resume.SetResult();
            }

            Assert.Equal("1", await first);
            Assert.Equal("2", await app.Client.GetStringAsync("/file", Ct));
            Assert.Equal("2", await app.Client.GetStringAsync("/file", Ct));
        }

        [Fact]
        public async Task CacheOutput_ReservesRoomForTagsAddedByTheResponsePolicy()
        {
            var policyTags = Enumerable.Range(1, 64).Select(i => $"policy:{i}").ToArray();
            var calls = 0;
            await using var app = new CacheTagTestApp(
                ["app/page.tsx"],
                map: a => a.MapGet("/file", (IPageCacheTags tags) =>
                {
                    tags.Add("render:file");
                    return Interlocked.Increment(ref calls).ToString();
                }).CacheOutput("late-tags"),
                services: services => services.AddOutputCache(options => options.AddPolicy("late-tags", new ResponseTagsPolicy(policyTags))));

            var cache = app.Services.GetRequiredService<IPageCache>();
            Assert.Equal("1", await app.Client.GetStringAsync("/file", Ct));
            await cache.RevalidateTagAsync("render:file", Ct);
            Assert.Equal("1", await app.Client.GetStringAsync("/file", Ct));
            await cache.RevalidateTagAsync("policy:64", Ct);
            Assert.Equal("2", await app.Client.GetStringAsync("/file", Ct));
        }

        private sealed class ResponseTagsPolicy(params string[] tags) : IOutputCachePolicy
        {
            public ValueTask CacheRequestAsync(OutputCacheContext context, CancellationToken cancellation)
            {
                context.EnableOutputCaching = true;
                context.AllowCacheLookup = true;
                context.AllowCacheStorage = true;
                context.AllowLocking = true;
                return ValueTask.CompletedTask;
            }

            public ValueTask ServeFromCacheAsync(OutputCacheContext context, CancellationToken cancellation) => ValueTask.CompletedTask;

            public ValueTask ServeResponseAsync(OutputCacheContext context, CancellationToken cancellation)
            {
                context.Tags.UnionWith(tags);
                return ValueTask.CompletedTask;
            }
        }
    }

    [Theory]
    [InlineData("post:1", 2)]
    [InlineData("post:2", 1)]
    [InlineData(null, 2)]
    public async Task Revalidation_DuringALoader_VetoesStorageWhenOneOfItsTagsWasEvicted(string? tag, int cachedRevision)
    {
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var revision = 1;
        var loads = 0;
        await using var app = new CacheTagTestApp(
            ["app/page.tsx"],
            map: a => a.MapPageLoader("/", async (IPageCacheTags tags, CancellationToken cancellation) =>
            {
                var value = Volatile.Read(ref revision);
                if (Interlocked.Increment(ref loads) == 1)
                {
                    read.SetResult();
                    await resume.Task.WaitAsync(cancellation);
                }

                tags.Add("post:1");
                return Page.Props(new { Revision = value });
            }).CachePage(TimeSpan.FromMinutes(5)));

        var first = app.GetDataAsync("/");
        try
        {
            await read.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Volatile.Write(ref revision, 2);
            var cache = app.Services.GetRequiredService<IPageCache>();
            if (tag is null)
            {
                await cache.RevalidatePathAsync("/", Ct);
            }
            else
            {
                await cache.RevalidateTagAsync(tag, Ct);
            }
        }
        finally
        {
            resume.SetResult();
        }

        Assert.Equal(1, (int?)(await first)["props"]!["revision"]);
        Assert.Equal(cachedRevision, (int?)(await app.GetDataAsync("/"))["props"]!["revision"]);
        Assert.Equal(cachedRevision, (int?)(await app.GetDataAsync("/"))["props"]!["revision"]);
        Assert.Equal(cachedRevision, loads);
    }

    [Fact]
    public async Task RevalidateTagAsync_DoesNotLeaveAnEntryFromAnAlreadyAdmittedStoreWrite()
    {
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        await using var app = new CacheTagTestApp(
            ["app/page.tsx"],
            map: a => a.MapGet("/file", (IPageCacheTags tags) =>
            {
                tags.Add("file:1");
                return Interlocked.Increment(ref calls).ToString();
            }).CacheOutput(),
            services: services =>
            {
                var store = services.Single(d => d.ServiceType == typeof(IOutputCacheStore));
                services.Replace(ServiceDescriptor.Singleton<IOutputCacheStore>(sp => new GatedStore(
                    (IOutputCacheStore)store.ImplementationFactory!(sp), writing, resume)));
            });

        var first = app.Client.GetStringAsync("/file", Ct);
        Task evicted;
        try
        {
            await writing.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            evicted = app.Services.GetRequiredService<IPageCache>().RevalidateTagAsync("file:1", Ct).AsTask();
            Assert.False(evicted.IsCompleted);
        }
        finally
        {
            resume.SetResult();
        }

        await evicted.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Equal("1", await first);
        Assert.Equal("2", await app.Client.GetStringAsync("/file", Ct));
        Assert.Equal("2", await app.Client.GetStringAsync("/file", Ct));
    }

    private sealed class GatedStore(
        IOutputCacheStore inner, TaskCompletionSource writing, TaskCompletionSource resume, bool failFirstWrite = false)
        : IOutputCacheStore
    {
        public ValueTask<byte[]?> GetAsync(string key, CancellationToken cancellationToken) =>
            inner.GetAsync(key, cancellationToken);

        public ValueTask EvictByTagAsync(string tag, CancellationToken cancellationToken) =>
            inner.EvictByTagAsync(tag, cancellationToken);

        public async ValueTask SetAsync(string key, byte[] value, string[]? tags, TimeSpan validFor, CancellationToken cancellationToken)
        {
            if (writing.TrySetResult())
            {
                await resume.Task.WaitAsync(cancellationToken);
                if (failFirstWrite)
                {
                    throw new InvalidOperationException("The store write failed.");
                }
            }

            await inner.SetAsync(key, value, tags, validFor, cancellationToken);
        }
    }
}

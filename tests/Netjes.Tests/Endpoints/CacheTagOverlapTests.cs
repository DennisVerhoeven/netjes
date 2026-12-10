using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Netjes.Tests.Endpoints;

public class CacheTagOverlapTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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

    private sealed class GatedStore(IOutputCacheStore inner, TaskCompletionSource writing, TaskCompletionSource resume)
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
            }

            await inner.SetAsync(key, value, tags, validFor, cancellationToken);
        }
    }
}

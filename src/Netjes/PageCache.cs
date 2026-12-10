using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.DependencyInjection;
using Netjes.Rendering;

namespace Netjes;

/// <summary>
/// Revalidates output-cached pages (<c>CachePage</c>) from anywhere: a webhook, a background job, a minimal API.
/// The counterpart of Next.js <c>revalidateTag</c> and <c>revalidatePath</c> outside server actions.
/// </summary>
public interface IPageCache
{
    /// <summary>
    /// Evicts every output-cache entry tagged with <paramref name="tag"/>, whether the policy set it or the response
    /// added it at render time.
    /// </summary>
    ValueTask RevalidateTagAsync(string tag, CancellationToken cancellationToken = default);

    /// <summary>
    /// Evicts the cached page at <paramref name="path"/>, both its document and its payload. It never evicts the entry of
    /// an endpoint that is not a page: evict that by a tag.
    /// </summary>
    ValueTask RevalidatePathAsync(string path, CancellationToken cancellationToken = default);
}

/// <summary>Registers tags for the current response from a loader, another endpoint or a service it calls.</summary>
public interface IPageCacheTags
{
    /// <summary>Adds tags if this response may be output-cached. Invalid tags and tags beyond the limit are skipped.</summary>
    void Add(params string[] tags);
}

internal sealed class PageCache(IServiceProvider services) : IPageCache
{
    private const int EvictionHistoryLimit = 4096;
    private readonly object _gate = new();
    private readonly Dictionary<string, long> _evictions = new(StringComparer.Ordinal);
    private readonly HashSet<PendingStore> _pending = [];
    private long _version;
    private long _forgottenThrough;

    // Output caching is optional; without it there is nothing to evict.
    private IOutputCacheStore? Store => services.GetService<IOutputCacheStore>();

    public async ValueTask RevalidateTagAsync(string tag, CancellationToken cancellationToken = default)
    {
        if (Store is not { } store)
        {
            return;
        }

        Task[] pending;
        lock (_gate)
        {
            // A loader may discover its tags long after it read the data. Keep eviction order, not a time-to-live that
            // a slow loader could outlast. If history fills, older renders cannot prove their tags are still current.
            if (_evictions.Count == EvictionHistoryLimit && !_evictions.ContainsKey(tag))
            {
                _forgottenThrough = _version;
                _evictions.Clear();
            }

            _evictions[tag] = ++_version;
            pending = _pending.Where(p => p.Tags.Contains(tag)).Select(p => p.Completed.Task).ToArray();
        }

        // A response which already passed the veto may still be writing to an asynchronous store. Evict after those
        // writes so they cannot restore an entry after this call returns. Renders that haven't finished don't wait.
        if (pending.Length != 0)
        {
            await Task.WhenAll(pending).WaitAsync(cancellationToken);
        }

        await store.EvictByTagAsync(tag, cancellationToken);
    }

    public ValueTask RevalidatePathAsync(string path, CancellationToken cancellationToken = default) =>
        RevalidateTagAsync(CachePaths.TagFor(path), cancellationToken);

    internal long BeginRender()
    {
        lock (_gate)
        {
            return _version;
        }
    }

    internal bool TryStore(long version, OutputCacheContext context)
    {
        if (context.Tags.Count == 0)
        {
            return true;
        }

        lock (_gate)
        {
            if (version < _forgottenThrough || context.Tags.Any(tag => _evictions.GetValueOrDefault(tag) > version))
            {
                return false;
            }

            var pending = new PendingStore(new HashSet<string>(context.Tags, StringComparer.Ordinal));
            _pending.Add(pending);
            context.HttpContext.Response.OnCompleted(() =>
            {
                lock (_gate)
                {
                    _pending.Remove(pending);
                }

                pending.Completed.SetResult();
                return Task.CompletedTask;
            });
            return true;
        }
    }

    private sealed class PendingStore(HashSet<string> tags)
    {
        public HashSet<string> Tags { get; } = tags;
        public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

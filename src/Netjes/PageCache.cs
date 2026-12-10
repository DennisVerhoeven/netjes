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
    /// <summary>
    /// Adds tags if this response may be output-cached. Does nothing without output caching.
    /// Invalid tags and tags beyond the limit are skipped.
    /// </summary>
    void Add(params string[] tags);
}

internal sealed class PageCache(IServiceProvider services, CacheTagOverlap overlap) : IPageCache
{
    // Output caching is optional; without it there is nothing to evict.
    private IOutputCacheStore? Store => services.GetService<IOutputCacheStore>();

    public async ValueTask RevalidateTagAsync(string tag, CancellationToken cancellationToken = default)
    {
        if (Store is not { } store)
        {
            return;
        }

        // A response which already passed the veto may still be writing to an asynchronous store. Evict after those
        // writes so they cannot restore an entry after this call returns. Renders that haven't finished don't wait.
        await overlap.BeginEviction(tag).WaitAsync(cancellationToken);
        await store.EvictByTagAsync(tag, cancellationToken);
    }

    public ValueTask RevalidatePathAsync(string path, CancellationToken cancellationToken = default) =>
        RevalidateTagAsync(CachePaths.TagFor(path), cancellationToken);
}

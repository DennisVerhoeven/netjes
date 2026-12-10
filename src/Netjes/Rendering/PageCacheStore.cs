using System.Buffers;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.DependencyInjection;

namespace Netjes.Rendering;

/// <summary>Finalizes tags and checks eviction overlap at the store boundary, after every response policy has run.</summary>
internal sealed class PageCacheStore(IOutputCacheStore inner, IHttpContextAccessor requests, CacheTagOverlap overlap)
    : IOutputCacheBufferStore
{
    internal static void DecorateMiddlewareStore(IApplicationBuilder app) =>
        app.ApplicationServices = new MiddlewareServices(app.ApplicationServices);

    public ValueTask<byte[]?> GetAsync(string key, CancellationToken cancellationToken) => inner.GetAsync(key, cancellationToken);

    public ValueTask EvictByTagAsync(string tag, CancellationToken cancellationToken) => inner.EvictByTagAsync(tag, cancellationToken);

    // The ASP.NET Core formatter prefers the buffered interface. Keep ordinary IOutputCacheStore writes transparent,
    // even for middleware activated with the same provider and running inside the output-cache middleware.
    public ValueTask SetAsync(string key, byte[] value, string[]? tags, TimeSpan validFor, CancellationToken cancellationToken) =>
        inner.SetAsync(key, value, tags, validFor, cancellationToken);

    async ValueTask<bool> IOutputCacheBufferStore.TryGetAsync(string key, PipeWriter destination, CancellationToken cancellationToken)
    {
        if (inner is IOutputCacheBufferStore buffered)
        {
            return await buffered.TryGetAsync(key, destination, cancellationToken);
        }

        if (await inner.GetAsync(key, cancellationToken) is not { } value)
        {
            return false;
        }

        await destination.WriteAsync(value, cancellationToken);
        return true;
    }

    async ValueTask IOutputCacheBufferStore.SetAsync(
        string key, ReadOnlySequence<byte> value, ReadOnlyMemory<string> tags, TimeSpan validFor, CancellationToken cancellationToken)
    {
        var context = requests.HttpContext?.Features.Get<IOutputCacheFeature>()?.Context;
        // The middleware passes the context's own key to the formatter, not just another key with the same text.
        if (context is null || !ReferenceEquals(key, GetCacheKey(context)))
        {
            await StoreAsync(key, value, tags, validFor, cancellationToken);
            return;
        }

        if (PageCacheTags.For(context.HttpContext)?.Merge(context) is { } merged)
        {
            tags = merged;
        }

        if (!overlap.TryBeginWrite(context, tags.Span, out var write))
        {
            // Skipping the store write alone is not a veto. The middleware returns CachedResponse to its waiters
            // even when nothing was written. Release it after serialization so only the original caller gets it.
            context.AllowCacheStorage = false;
            ReleaseCachedResponse(context);
            return;
        }

        using (write)
        {
            await StoreAsync(key, value, tags, validFor, cancellationToken);
        }
    }

    private ValueTask StoreAsync(
        string key, ReadOnlySequence<byte> value, ReadOnlyMemory<string> tags, TimeSpan validFor, CancellationToken cancellationToken) =>
        inner is IOutputCacheBufferStore buffered
            ? buffered.SetAsync(key, value, tags, validFor, cancellationToken)
            : inner.SetAsync(key, value.ToArray(), tags.ToArray(), validFor, cancellationToken);

    // ASP.NET Core 10 does not expose the selected key or a veto at the store boundary. The cache overlap tests
    // pin both hooks, including policies that add tags in ServeResponseAsync after the response has started.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_CacheKey")]
    private static extern string? GetCacheKey(OutputCacheContext context);

    [UnsafeAccessor(UnsafeAccessorKind.Method)]
    private static extern void ReleaseCachedResponse(OutputCacheContext context);

    // UseOutputCache takes its store from the builder when middleware is created. Host and request DI still use
    // the original provider, and other middleware's direct store operations pass through the adapter unchanged.
    private sealed class MiddlewareServices(IServiceProvider services) : IKeyedServiceProvider
    {
        private readonly Lazy<IOutputCacheStore?> _store = new(() =>
        {
            if (services.GetService<IOutputCacheStore>() is not { } store)
            {
                return null;
            }

            var requests = services.GetRequiredService<IHttpContextAccessor>();
            var overlap = services.GetRequiredService<CacheTagOverlap>();
            return new PageCacheStore(store, requests, overlap);
        });

        public object? GetService(Type serviceType) =>
            serviceType == typeof(IOutputCacheStore) ? _store.Value : services.GetService(serviceType);

        public object? GetKeyedService(Type serviceType, object? serviceKey) =>
            Keyed.GetKeyedService(serviceType, serviceKey);

        public object GetRequiredKeyedService(Type serviceType, object? serviceKey) =>
            Keyed.GetRequiredKeyedService(serviceType, serviceKey);

        private IKeyedServiceProvider Keyed => services as IKeyedServiceProvider
            ?? throw new InvalidOperationException("The application service provider does not support keyed services.");
    }
}

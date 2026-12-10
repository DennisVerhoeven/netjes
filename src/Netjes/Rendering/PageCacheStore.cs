using System.Buffers;
using System.IO.Pipelines;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.DependencyInjection;

namespace Netjes.Rendering;

/// <summary>Finalizes tags and checks eviction overlap at the store boundary, after every response policy has run.</summary>
internal class PageCacheStore(IOutputCacheStore inner, IHttpContextAccessor requests, CacheTagOverlap overlap) : IOutputCacheStore
{
    internal static void DecorateMiddlewareStore(IApplicationBuilder app) =>
        app.ApplicationServices = new MiddlewareServices(app.ApplicationServices);

    public ValueTask<byte[]?> GetAsync(string key, CancellationToken cancellationToken) => inner.GetAsync(key, cancellationToken);

    public ValueTask EvictByTagAsync(string tag, CancellationToken cancellationToken) => inner.EvictByTagAsync(tag, cancellationToken);

    public async ValueTask SetAsync(string key, byte[] value, string[]? tags, TimeSpan validFor, CancellationToken cancellationToken)
    {
        var context = CurrentRequest;
        tags = Merge(context) ?? tags;
        if (TryBeginWrite(context, tags, out var write))
        {
            using (write)
            {
                await inner.SetAsync(key, value, tags, validFor, cancellationToken);
            }
        }
    }

    private OutputCacheContext? CurrentRequest => requests.HttpContext?.Features.Get<IOutputCacheFeature>()?.Context;

    private static string[]? Merge(OutputCacheContext? context) =>
        context is null ? null : PageCacheTags.For(context.HttpContext)?.Merge(context);

    private bool TryBeginWrite(OutputCacheContext? context, ReadOnlySpan<string> tags, out IDisposable? write) =>
        overlap.TryBeginWrite(context, tags, out write);

    private sealed class BufferedStore(IOutputCacheBufferStore inner, IHttpContextAccessor requests, CacheTagOverlap overlap)
        : PageCacheStore(inner, requests, overlap), IOutputCacheBufferStore
    {
        public ValueTask<bool> TryGetAsync(string key, PipeWriter destination, CancellationToken cancellationToken) =>
            inner.TryGetAsync(key, destination, cancellationToken);

        public async ValueTask SetAsync(
            string key, ReadOnlySequence<byte> value, ReadOnlyMemory<string> tags, TimeSpan validFor, CancellationToken cancellationToken)
        {
            var context = CurrentRequest;
            if (Merge(context) is { } merged)
            {
                tags = merged;
            }

            if (TryBeginWrite(context, tags.Span, out var write))
            {
                using (write)
                {
                    await inner.SetAsync(key, value, tags, validFor, cancellationToken);
                }
            }
        }
    }

    // UseOutputCache takes its store from the application builder when middleware is created. Decorate there so the
    // app can register or replace the store in either order. The host and request DI still use the original provider.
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
            return store is IOutputCacheBufferStore buffered
                ? new BufferedStore(buffered, requests, overlap)
                : new PageCacheStore(store, requests, overlap);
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

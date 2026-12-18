using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Logging;
using Netjes.Routing;

namespace Netjes.Rendering;

internal sealed partial class PageRenderer
{
    private readonly ConcurrentDictionary<string, bool> _whole = new();
    private sealed class WholeResponse;
    private sealed record Parts(AntiforgeryPayload? Token);

    internal static bool SendingParts(HttpContext http) => http.Items[typeof(Parts)] is Parts;

    internal async ValueTask<object?> PartsAsync(EndpointFilterInvocationContext call, EndpointFilterDelegate next)
    {
        var http = call.HttpContext;
        var metadata = http.GetEndpoint()?.Metadata;
        if (!context.Options.InstantLoading || !HttpMethods.IsGet(http.Request.Method) || !IsDataRequest(http)
            || http.Request.Headers[NetjesHeaders.Parts] != "1" || metadata?.GetMetadata<PageRouteMetadata>()?.IsLoader != true
            || metadata.GetMetadata<CachedPageMetadata>() != null || metadata.GetMetadata<IOutputCachePolicy>() != null
            || metadata.GetMetadata<OutputCacheAttribute>() != null || http.Features.Get<IOutputCacheFeature>()?.Context.AllowCacheStorage == true
            || RouteOf(http) is not { } route || _whole.ContainsKey(route.Pattern))
        {
            return await next(call);
        }

        var keys = ReusableKeys(http);
        if (!route.Segments.Any(s => layoutLoaders.Find(s.Id) != null && !keys.Contains(layoutLoaders.KeyFor(s, http, assets.Version))))
        {
            return await next(call);
        }

        var loaded = await LoadSegmentsAsync(http, route.Segments, route, send: true);
        if (http.Items.ContainsKey(typeof(WholeResponse))) return Results.Empty;
        if (loaded.Stop is { } stop)
        {
            await StopAsync(http, stop, loaded.StoppedAt);
            return Results.Empty;
        }

        http.RequestAborted.ThrowIfCancellationRequested();
        return await WatchWritesAsync(http, route, () => next(call));
    }

    private async Task SendLayoutAsync(HttpContext http, PageRoute route, List<SegmentPayload> segments)
    {
        var collector = new DeferredCollector();
        DeferredCollector.Current = collector;
        string line;
        try
        {
            line = JsonSerializer.Serialize(new { kind = "layout", version = assets.Version, page = route.File,
                segments, @params = ParamsFor(http, route) }, jsonOptions.Value.SerializerOptions);
        }
        finally
        {
            DeferredCollector.Current = null;
        }

        // Deferred placeholders belong to the final payload's registry.
        if (collector.Values.Count != 0) return;
        if (!SendingParts(http))
        {
            http.Items[typeof(Parts)] = new Parts(AntiforgeryFor(http));
            http.Response.Headers.Append("Vary", "X-Netjes-Data, X-Netjes-Segments, X-Netjes-Parts");
            NoStore.Force(http, "no-store, private");
            http.Response.ContentType = "application/x-ndjson; charset=utf-8";
            StreamedResponses.Unbuffered(http);
        }

        await WriteLineAsync(http, line);
    }

    private async ValueTask<object?> WatchWritesAsync(HttpContext http, PageRoute route, Func<ValueTask<object?>> run)
    {
        if (!SendingParts(http)) return await run();
        var feature = http.Features.GetRequiredFeature<IHttpResponseFeature>();
        var original = feature.Headers;
        var cookies = http.Features.Get<IResponseCookiesFeature>();
        var copy = new HeaderDictionary(original.ToDictionary(h => h.Key, h => h.Value, StringComparer.OrdinalIgnoreCase));
        var session = http.Features.Get<ISessionFeature>()?.Session;
        string? changed = null;
        try
        {
            feature.Headers = copy;
            http.Features.Set<IResponseCookiesFeature>(new ResponseCookiesFeature(http.Features));
            if (session != null) http.Session = new WatchedSession(session, () => changed = "session");
            var result = await run();
            changed ??= copy.Keys.Concat(original.Keys).FirstOrDefault(name => original[name] != copy[name]);
            if (changed == null) return result;
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("response has already started", StringComparison.OrdinalIgnoreCase))
        {
            changed = "response headers";
        }
        finally
        {
            feature.Headers = original;
            http.Features.Set(cookies);
            if (session != null) http.Session = session;
        }

        http.Items[typeof(WholeResponse)] = true;
        _whole.TryAdd(route.Pattern, true);
        if (context.Mode == NetjesMode.Development)
            logger.LogWarning("Page {Pattern} wrote {Header} after a layout. Sending it whole from now on", route.Pattern, changed);
        await WriteLineAsync(http, "{\"kind\":\"whole\"}");
        return Results.Empty;
    }

    private sealed class WatchedSession(ISession inner, Action late) : ISession
    {
        public string Id => inner.Id;
        public bool IsAvailable => inner.IsAvailable;
        public IEnumerable<string> Keys => inner.Keys;
        public void Clear() => inner.Clear();
        public void Remove(string key) => inner.Remove(key);
        public Task LoadAsync(CancellationToken cancellationToken) => inner.LoadAsync(cancellationToken);
        public Task CommitAsync(CancellationToken cancellationToken) => inner.CommitAsync(cancellationToken);
        public bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out byte[]? value) => inner.TryGetValue(key, out value);
        public void Set(string key, byte[] value)
        {
            try { inner.Set(key, value); }
            catch (InvalidOperationException) { late(); throw; }
        }
    }
}

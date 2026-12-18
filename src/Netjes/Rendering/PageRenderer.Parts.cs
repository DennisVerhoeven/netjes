using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Netjes.Routing;

namespace Netjes.Rendering;

internal sealed partial class PageRenderer
{
    private readonly ConcurrentDictionary<string, bool> _whole = new();

    private sealed record Parts(AntiforgeryPayload? Token);

    internal static bool SendingParts(HttpContext http) => http.Items[typeof(Parts)] is Parts;

    internal async ValueTask<object?> PartsAsync(EndpointFilterInvocationContext call, EndpointFilterDelegate next)
    {
        var http = call.HttpContext;
        var metadata = http.GetEndpoint()?.Metadata;
        if (!context.Options.InstantLoading || !HttpMethods.IsGet(http.Request.Method) || !IsDataRequest(http)
            || http.Request.Headers[NetjesHeaders.Parts] != "1" || metadata?.GetMetadata<PageRouteMetadata>()?.IsLoader != true
            || metadata.GetMetadata<IOutputCachePolicy>() != null
            || metadata.GetMetadata<OutputCacheAttribute>() != null || http.Features.Get<IOutputCacheFeature>()?.Context.AllowCacheStorage == true
            || OfflinePages.IsOptedIn(http) || RouteOf(http) is not { } route || _whole.ContainsKey(route.Pattern))
        {
            return await next(call);
        }

        var keys = ReusableKeys(http);
        if (!route.Segments.Any(s => layoutLoaders.Find(s.Id) != null && !keys.Contains(layoutLoaders.KeyFor(s, http, assets.Version))))
        {
            return await next(call);
        }

        http.Features.Set(new WriteGuard(http, route.Pattern));
        var loaded = await LoadSegmentsAsync(http, route.Segments, route, send: true);
        if (await RetryWholeAsync(http)) return Results.Empty;
        if (loaded.Stop is { } stop)
        {
            await StopAsync(http, stop, loaded.StoppedAt);
            return Results.Empty;
        }

        http.RequestAborted.ThrowIfCancellationRequested();
        var result = await next(call);
        return await RetryWholeAsync(http) ? Results.Empty : result;
    }

    private async Task SendLayoutAsync(HttpContext http, PageRoute route, List<SegmentPayload> segments)
    {
        var collector = new DeferredCollector();
        DeferredCollector.Current = collector;
        string line;
        try
        {
            line = JsonSerializer.Serialize(new { kind = "layout", version = assets.Version, page = route.File,
                segments, @params = ParamsFor(http, route), mounts = MountsFor(http),
                locale = http.RequestServices.GetService<LocalizationMarker>() is null ? null : System.Globalization.CultureInfo.CurrentUICulture.Name }, jsonOptions.Value.SerializerOptions);
        }
        finally
        {
            DeferredCollector.Current = null;
        }

        // Deferred placeholders belong to the final payload's registry.
        if (collector.Values.Count != 0) return;
        if (!SendingParts(http))
        {
            if (!offline.CanStartParts(http)) return;
            OfflinePages.MarkPageResponse(http);
            http.Items[typeof(Parts)] = new Parts(AntiforgeryFor(http));
            http.Response.Headers.Append("Vary", "X-Netjes-Data, X-Netjes-Segments, X-Netjes-Parts");
            NoStore.Force(http, "no-store, private");
            http.Response.ContentType = "application/x-ndjson; charset=utf-8";
            StreamedResponses.Unbuffered(http);
        }

        await WriteLineAsync(http, line);
    }

    internal async Task<bool> RetryWholeAsync(HttpContext http)
    {
        if (http.Features.Get<WriteGuard>() is not { Changed: { } changed } guard) return false;
        if (guard.Retried) return true;
        guard.Retried = true;
        _whole.TryAdd(guard.Pattern, true);
        if (context.Mode == NetjesMode.Development)
            logger.LogWarning("Page {Pattern} wrote {Header} after a layout. Sending it whole from now on", guard.Pattern, changed);
        await WriteLineAsync(http, "{\"kind\":\"whole\"}");
        return true;
    }

}

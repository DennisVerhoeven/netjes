using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;

namespace Netjes.Rendering;

/// <summary>
/// What a streamed response tells the proxies in front of the app (ADR 0080). nginx with gzip on holds a response it
/// compresses until the response ends, unless the response says <c>X-Accel-Buffering: no</c>; it then still compresses,
/// flushed per chunk. Caddy and Traefik flush on their own, and Caddy and CDNs that honour <c>no-transform</c> leave the
/// body as it is.
/// </summary>
internal static class StreamedResponses
{
    /// <summary>The header nginx reads from an upstream response to decide whether to buffer it.</summary>
    public const string AccelBuffering = "X-Accel-Buffering";

    /// <summary>
    /// Sends the body as it is written, and tells a proxy to do the same: Netjes's own streams (a streamed document, an
    /// NDJSON payload with deferred values, the client-render shell with deferred values). A value already set (an app's
    /// <c>yes</c>) is kept.
    /// </summary>
    public static void Unbuffered(HttpContext http)
    {
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        http.Response.Headers.TryAdd(AccelBuffering, "no");
    }

    /// <summary>Whether a <c>Content-Type</c> is <c>text/event-stream</c>, in any casing and with any parameters.</summary>
    public static bool IsEventStream(string? contentType) =>
        MediaTypeHeaderValue.TryParse(contentType, out var media)
        && media.MediaType.Equals("text/event-stream", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// For any <c>text/event-stream</c> response, whoever writes it: <c>X-Accel-Buffering: no</c> unless the response
    /// has a value of its own, and <c>no-transform</c> added to its <c>Cache-Control</c> (or <c>no-cache, no-transform</c>
    /// when it has none). Added as the response starts; registered before routing, so the callback runs after those of
    /// the endpoint and of middleware after <c>UseNetjes</c>, and sees the headers they set.
    /// </summary>
    public static Task EventStreamHeaders(HttpContext http, RequestDelegate next)
    {
        http.Response.OnStarting(static state =>
        {
            var response = (HttpResponse)state;
            if (IsEventStream(response.ContentType))
            {
                response.Headers.TryAdd(AccelBuffering, "no");
                response.Headers.CacheControl = WithNoTransform(response.Headers.CacheControl.ToString());
            }

            return Task.CompletedTask;
        }, http.Response);
        return next(http);
    }

    private static string WithNoTransform(string cacheControl)
    {
        if (string.IsNullOrWhiteSpace(cacheControl))
        {
            return "no-cache, no-transform";
        }

        var directives = cacheControl.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return directives.Any(d => d.Equals("no-transform", StringComparison.OrdinalIgnoreCase))
            ? cacheControl
            : cacheControl + ", no-transform";
    }
}

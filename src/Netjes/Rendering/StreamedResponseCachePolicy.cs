using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace Netjes.Rendering;

/// <summary>
/// Keeps event streams out of the output cache (ADR 0080), whatever policy an app sets, such as a base policy that
/// caches every GET. The decision is made before the endpoint runs: the output cache holds back the requests for one key
/// while the first of them runs, so a second subscriber would otherwise wait for the first's stream to end, and a stream
/// it may store is copied into memory as it is sent. A request is a stream's when its endpoint declares that it produces
/// <c>text/event-stream</c> (<c>TypedResults.ServerSentEvents</c> does, and <c>.Produces(200, contentType:
/// "text/event-stream")</c>) or when its <c>Accept</c> asks for <c>text/event-stream</c> at any quality but 0 (an
/// <c>EventSource</c> sends that). That holds for a page too: a page that only a base policy caches, asked for that
/// way, is rendered, neither served from the cache nor stored, which gives a visitor nothing a query the page does not
/// read would not. A
/// <c>text/event-stream</c> response neither told is still never stored, once it has ended.
/// <para>
/// Added after the app's own base policies (<see cref="StreamedResponseCacheBasePolicySetup"/>): a policy that turns
/// caching on, as ASP.NET Core's default one does, would otherwise turn it back on after this one.
/// </para>
/// </summary>
internal sealed class StreamedResponseCachePolicy : IOutputCachePolicy
{
    private const string EventStream = "text/event-stream";

    public ValueTask CacheRequestAsync(OutputCacheContext context, CancellationToken cancellation)
    {
        var http = context.HttpContext;
        if (Declared(http.GetEndpoint()) || Accepted(http.Request))
        {
            context.EnableOutputCaching = false;
            context.AllowCacheLookup = false;
            context.AllowCacheStorage = false;
            context.AllowLocking = false;
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask ServeFromCacheAsync(OutputCacheContext context, CancellationToken cancellation) => ValueTask.CompletedTask;

    public ValueTask ServeResponseAsync(OutputCacheContext context, CancellationToken cancellation)
    {
        if (StreamedResponses.IsEventStream(context.HttpContext.Response.ContentType))
        {
            context.AllowCacheStorage = false;
        }

        return ValueTask.CompletedTask;
    }

    private static bool Declared(Endpoint? endpoint) =>
        endpoint?.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>()
            .Any(produces => produces.ContentTypes.Any(StreamedResponses.IsEventStream)) is true;

    private static bool Accepted(HttpRequest request) =>
        MediaTypeHeaderValue.TryParseList(request.Headers.Accept, out var accepted)
        && accepted.Any(media => media.MediaType.Equals(EventStream, StringComparison.OrdinalIgnoreCase) && media.Quality is not 0);
}

/// <summary>Adds <see cref="StreamedResponseCachePolicy"/> to every output-cached request, after the app's base policies.</summary>
internal sealed class StreamedResponseCacheBasePolicySetup : IPostConfigureOptions<OutputCacheOptions>
{
    public void PostConfigure(string? name, OutputCacheOptions options)
    {
        if (name == Options.DefaultName)
        {
            options.AddBasePolicy(new StreamedResponseCachePolicy());
        }
    }
}

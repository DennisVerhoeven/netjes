using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http;
using Netjes.Rendering;
using Netjes.Routing;

namespace Netjes.Images;

internal static partial class ImageEndpoint
{
    // Bump when Netjes changes registered-source validation or the meaning of an image variant.
    private const string SourceProcessingPolicyVersion = "1";

    private enum SourceLookupFailure { Busy, TimedOut }

    // Shared between the cache policy and the handler, including failures that should not be retried in the handler.
    private sealed record ResolvedImageSource(ImageSourceResult? Result, SourceLookupFailure? Failure = null);

    private static async ValueTask<ResolvedImageSource> ResolveSourceAsync(
        HttpContext http, ImageSourceRegistration registration, ImageSlots slots, NetjesImageOptions options, string path)
    {
        if (path.Length == registration.Prefix.Length)
        {
            return new(new ImageSourceResult.NotFound());
        }

        using var deadline = SourceDeadline(http, options);
        try
        {
            using var slot = await slots.SourceMetadata.AcquireAsync(1, deadline.Token);
            if (!slot.IsAcquired)
            {
                return new(null, SourceLookupFailure.Busy);
            }

            var services = http.RequestServices;
            var result = await registration.Factory(services)
                .OpenAsync(new PathString(path[registration.Prefix.Length..]), services, deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            return new(result);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !http.RequestAborted.IsCancellationRequested)
        {
            return new(null, SourceLookupFailure.TimedOut);
        }
    }

    private static async Task<Served?> ProcessSourceAsync(
        HttpContext http, ImageSourceRegistration registration, ImageSources sources, IImageProcessor processor,
        ImageSlots slots, NetjesImageOptions options, string path, ImageTransform transform)
    {
        var resolved = http.Features.Get<ResolvedImageSource>() ?? await ResolveSourceAsync(http, registration, slots, options, path);
        if (resolved.Failure is { } failure)
        {
            if (failure == SourceLookupFailure.Busy)
            {
                await SourceBusyAsync(http);
            }
            else
            {
                await SourceTimedOutAsync(http);
            }

            return null;
        }

        if (resolved.Result is ImageSourceResult.Moved moved)
        {
            await MoveAsync(http, sources, registration, options, path, moved.Url);
            return null;
        }

        if (resolved.Result is not ImageSourceResult.Found found)
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return null;
        }

        if (!ImageTransforms.AcceptableLength(found.Length, options))
        {
            await BadRequestAsync(http, "The source image is empty or larger than Netjes:Images:MaxSourceBytes.");
            return null;
        }

        // Keep the stream slot while the bytes are buffered, but do not take a processing slot during source I/O.
        using var deadline = SourceDeadline(http, options);
        using var fetching = await AcquireSourceStreamAsync(http, slots, deadline.Token);
        if (fetching is null || await ReadSourceAsync(http, found, deadline.Token) is not { } bytes)
        {
            return null;
        }

        // The I/O deadline does not apply to CPU work once the stream is closed.
        deadline.CancelAfter(Timeout.InfiniteTimeSpan);
        using var slot = await slots.Processing.AcquireAsync(1, http.RequestAborted);
        if (!slot.IsAcquired)
        {
            await BusyAsync(http, "Too many images are waiting to be processed (Netjes:Images:MaxConcurrency, MaxQueue).");
            return null;
        }

        if (ImageTransforms.Detect(bytes, options.AllowSvg) is not { } detected)
        {
            await BadRequestAsync(http, $"The source is not an allowed {ImageFormats.Names} image.");
            return null;
        }

        if (found.CacheTags is { Count: > 0 } tags)
        {
            PageCacheTags.For(http)?.Add([.. tags]);
        }

        var etag = SourceETag(http, options, registration, path, found, processor, transform);
        var served = await ProcessAsync(http, processor, new ImageSource(bytes, detected), transform with { Cut = found.Cut },
            etag, StatusCodes.Status400BadRequest);
        // A cache miss must validate these bytes before acknowledging a client's old copy.
        return served is not null && IsNotModified(http, options, etag, revalidate: true) ? null : served;
    }

    private static string SourceETag(
        HttpContext http, NetjesImageOptions options, ImageSourceRegistration registration, string path,
        ImageSourceResult.Found source, IImageProcessor processor, ImageTransform transform)
    {
        string[] fields =
        [
            SourceProcessingPolicyVersion, options.AllowSvg ? "svg" : "raster",
            processor.GetType().AssemblyQualifiedName!, processor.CacheVersion,
            http.Request.Scheme, http.Request.Host.ToUriComponent().ToLowerInvariant(), http.Request.PathBase.Value ?? "",
            registration.CacheNamespace, registration.Prefix, path, source.Version,
        ];
        var identity = string.Concat(fields.Select(field => FormattableString.Invariant($"{field.Length}:{field}")));
        return Hash(Encoding.UTF8.GetBytes(identity), transform);
    }

    private static CancellationTokenSource SourceDeadline(HttpContext http, NetjesImageOptions options)
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
        deadline.CancelAfter(options.SourceTimeout);
        return deadline;
    }

    private static async ValueTask<RateLimitLease?> AcquireSourceStreamAsync(
        HttpContext http, ImageSlots slots, CancellationToken cancellationToken)
    {
        try
        {
            var lease = await slots.SourceStreams.AcquireAsync(1, cancellationToken);
            if (lease.IsAcquired)
            {
                return lease;
            }

            lease.Dispose();
            await SourceBusyAsync(http);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && !http.RequestAborted.IsCancellationRequested)
        {
            await SourceTimedOutAsync(http);
        }

        return null;
    }

    private static async Task<byte[]?> ReadSourceAsync(
        HttpContext http, ImageSourceResult.Found source, CancellationToken cancellationToken)
    {
        try
        {
            byte[] bytes;
            await using (var stream = await source.OpenReadAsync(source.Version, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (stream is null)
                {
                    http.Response.StatusCode = StatusCodes.Status404NotFound;
                    return null;
                }

                bytes = new byte[source.Length];
                await stream.ReadExactlyAsync(bytes, cancellationToken);
                if (await stream.ReadAsync(new byte[1], cancellationToken) != 0)
                {
                    await InvalidSourceLengthAsync(http);
                    return null;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            return bytes;
        }
        catch (EndOfStreamException)
        {
            await InvalidSourceLengthAsync(http);
        }
        catch (IOException error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && !http.RequestAborted.IsCancellationRequested)
        {
            await SourceTimedOutAsync(http);
        }

        return null;
    }

    private static Task InvalidSourceLengthAsync(HttpContext http) =>
        BadRequestAsync(http, "The source image does not match its declared length.");

    private static Task SourceBusyAsync(HttpContext http) =>
        BusyAsync(http, "Too many registered images are waiting for source I/O (Netjes:Images:MaxSourceFetches, MaxQueue).");

    private static Task SourceTimedOutAsync(HttpContext http) =>
        WriteErrorAsync(http, StatusCodes.Status504GatewayTimeout, "The image source took longer than Netjes:Images:SourceTimeout.");

    private static async Task MoveAsync(
        HttpContext http, ImageSources sources, ImageSourceRegistration registration, NetjesImageOptions options, string path, string target)
    {
        if (path == target || target == registration.Prefix || !ImageSources.IsCanonicalPath(target)
            || !ReferenceEquals(sources.Match(target), registration))
        {
            await BadRequestAsync(http, "The image source did not give a new canonical URL below its own prefix.");
            return;
        }

        var query = new List<KeyValuePair<string, string?>> { new("url", target) };
        foreach (var key in new[] { "w", "q", "ar" })
        {
            if (http.Request.Query.TryGetValue(key, out var value))
            {
                query.Add(new(key, value.ToString()));
            }
        }

        var location = SafeLocation.Escape(http.Request.PathBase.Value + options.Path) + QueryString.Create(query).Value;
        if (!SafeLocation.StaysOnTheSite(location))
        {
            await BadRequestAsync(http, "The image source did not give a local redirect.");
            return;
        }

        http.Response.StatusCode = StatusCodes.Status308PermanentRedirect;
        http.Response.Headers.Location = location;
        http.Response.Headers.CacheControl = "public, max-age=60";
    }
}

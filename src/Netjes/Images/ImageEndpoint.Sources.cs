using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Netjes.Rendering;
using Netjes.Routing;

namespace Netjes.Images;

internal static partial class ImageEndpoint
{
    // Bump when Netjes changes registered-source validation or the meaning of an image variant.
    private const string SourceProcessingPolicyVersion = "2";

    private enum SourceLookupFailure { Busy, TimedOut }

    // Shared between the cache policy and the handler, including failures that should not be retried in the handler.
    private sealed record ResolvedImageSource(ImageSourceResult? Result, SourceLookupFailure? Failure = null);
    private sealed record SourceRead(byte[]? Bytes, bool LengthMismatch = false);

    private static async ValueTask<ResolvedImageSource> ResolveSourceAsync(
        HttpContext http, ImageSourceRegistration registration, ImageSlots slots, NetjesImageOptions options, string path)
    {
        if (path.Length == registration.Prefix.Length)
        {
            return new(new ImageSourceResult.NotFound());
        }

        var metadata = new SourceOperation(SourceTimeout(http, options), http.RequestAborted);
        SourceWork? work = null;
        try
        {
            metadata.Lease = await slots.SourceMetadata.AcquireAsync(1, metadata.Token);
            if (!metadata.Lease.IsAcquired)
            {
                return new(null, SourceLookupFailure.Busy);
            }

            var services = http.RequestServices;
            var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ImageEndpoint));
            work = new(services.CreateAsyncScope(), metadata, logger);
            http.Features.Set(work);
            var suffix = new PathString(path[registration.Prefix.Length..]);
            var result = await metadata.RunAsync(token =>
                registration.Factory(work.Services).OpenAsync(suffix, work.Services, token).AsTask());
            return new(result);
        }
        catch (OperationCanceledException) when (metadata.Token.IsCancellationRequested && !http.RequestAborted.IsCancellationRequested)
        {
            return new(null, SourceLookupFailure.TimedOut);
        }
        finally
        {
            if (work is null)
            {
                metadata.Dispose();
            }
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

        if (await FetchSourceAsync(http, found, slots, options) is not { } read)
        {
            return null;
        }

        // The source work still holds the stream slot while its buffered bytes wait to be processed.
        if (read.LengthMismatch)
        {
            await BadRequestAsync(http, "The source image does not match its declared length.");
            return null;
        }

        if (read.Bytes is not { } bytes)
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return null;
        }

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

        var etag = SourceETag(options, registration, path, found, processor, transform);
        var served = await ProcessAsync(http, processor, new ImageSource(bytes, detected), transform with { Cut = found.Cut },
            etag, StatusCodes.Status400BadRequest);
        // A cache miss must validate these bytes before acknowledging a client's old copy.
        return served is not null && IsNotModified(http, options, etag, revalidate: true) ? null : served;
    }

    private static async Task<SourceRead?> FetchSourceAsync(
        HttpContext http, ImageSourceResult.Found source, ImageSlots slots, NetjesImageOptions options)
    {
        var stream = new SourceOperation(SourceTimeout(http, options), http.RequestAborted);
        var transferred = false;
        try
        {
            stream.Lease = await slots.SourceStreams.AcquireAsync(1, stream.Token);
            if (!stream.Lease.IsAcquired)
            {
                await SourceBusyAsync(http);
                return null;
            }

            http.Features.Get<SourceWork>()!.TakeStreamSlot(stream);
            transferred = true;
            return await stream.RunAsync(token => ReadSourceAsync(source, token));
        }
        catch (OperationCanceledException) when (stream.Token.IsCancellationRequested && !http.RequestAborted.IsCancellationRequested)
        {
            await SourceTimedOutAsync(http);
            return null;
        }
        finally
        {
            if (!transferred)
            {
                stream.Dispose();
            }
        }
    }

    private static string SourceETag(
        NetjesImageOptions options, ImageSourceRegistration registration, string path,
        ImageSourceResult.Found source, IImageProcessor processor, ImageTransform transform)
    {
        string[] fields =
        [
            SourceProcessingPolicyVersion, options.AllowSvg ? "svg" : "raster",
            processor.GetType().AssemblyQualifiedName!, processor.CacheVersion,
            registration.CacheNamespace, source.CachePartition ?? "", registration.Prefix, path, source.Version,
        ];
        var identity = string.Concat(fields.Select(field => FormattableString.Invariant($"{field.Length}:{field}")));
        return Hash(Encoding.UTF8.GetBytes(identity), transform);
    }

    private static CancellationTokenSource SourceTimeout(HttpContext http, NetjesImageOptions options) =>
        new(options.SourceTimeout, http.RequestServices.GetRequiredService<TimeProvider>());

    private static async Task<SourceRead> ReadSourceAsync(ImageSourceResult.Found source, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var stream = await source.OpenReadAsync(source.Version, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (stream is null)
            {
                return new(null);
            }

            var bytes = new byte[source.Length];
            await stream.ReadExactlyAsync(bytes, cancellationToken);
            return await stream.ReadAsync(new byte[1], cancellationToken) == 0 ? new(bytes) : new(null, LengthMismatch: true);
        }
        catch (EndOfStreamException)
        {
            return new(null, LengthMismatch: true);
        }
        catch (IOException error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(null);
        }
    }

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

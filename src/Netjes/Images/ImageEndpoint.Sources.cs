using System.Text;
using System.Threading.RateLimiting;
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

        using var timeout = SourceTimeout(http, options);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, http.RequestAborted);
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

        if (await FetchSourceAsync(http, found, slots, options) is not { } fetched)
        {
            return null;
        }

        // Keep the stream slot while the bytes are buffered, but do not take a processing slot during source I/O.
        using var fetching = fetched.Lease;
        var read = fetched.Read;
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

    private static async Task<(SourceRead Read, RateLimitLease Lease)?> FetchSourceAsync(
        HttpContext http, ImageSourceResult.Found source, ImageSlots slots, NetjesImageOptions options)
    {
        using var timeout = SourceTimeout(http, options);
        CancellationTokenSource? deadline = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, http.RequestAborted);
        RateLimitLease? lease = null;
        try
        {
            var token = deadline.Token;
            lease = await AcquireSourceStreamAsync(http, slots, token);
            if (lease is null)
            {
                return null;
            }

            // DisposeAsync has no cancellation token and can block before returning its task.
            var reading = Task.Run(() => ReadSourceAsync(source, token));
            try
            {
                var read = await reading.WaitAsync(token);
                token.ThrowIfCancellationRequested();
                var fetched = (read, lease);
                lease = null;
                return fetched;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                var logger = http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ImageEndpoint));
                try
                {
                    http.RequestAborted.ThrowIfCancellationRequested();
                    await SourceTimedOutAsync(http);
                    if (!reading.IsCompleted)
                    {
                        // Let the response and output-cache lock complete, but finish the read before the request
                        // scope is disposed. Keep the stream slot and its token alive during that wait.
                        var pendingLease = lease;
                        var pendingDeadline = deadline;
                        http.Response.OnCompleted(async () =>
                        {
                            using var heldSlot = pendingLease;
                            using var heldDeadline = pendingDeadline;
                            await ObserveExpiredReadAsync(reading, token, logger);
                        });
                        lease = null;
                        deadline = null;
                    }
                }
                finally
                {
                    // If the request aborted or the timeout could not be written, keep ownership here.
                    if (lease is not null)
                    {
                        await ObserveExpiredReadAsync(reading, token, logger);
                    }
                }

                return null;
            }
        }
        finally
        {
            deadline?.Dispose();
            lease?.Dispose();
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

    private static async Task ObserveExpiredReadAsync(Task<SourceRead> reading, CancellationToken token, ILogger logger)
    {
        try
        {
            await reading;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Image source I/O failed after its request timed out or was canceled.");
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

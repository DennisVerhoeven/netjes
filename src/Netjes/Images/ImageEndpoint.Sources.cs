using System.Text;
using Microsoft.AspNetCore.Http;
using Netjes.Rendering;
using Netjes.Routing;

namespace Netjes.Images;

internal static partial class ImageEndpoint
{
    private static async Task<Served?> ProcessSourceAsync(
        HttpContext http, ImageSourceRegistration registration, ImageSources sources, IImageProcessor processor,
        ImageSlots slots, NetjesImageOptions options, string path, ImageTransform transform)
    {
        var resolved = http.Features.Get<ResolvedImageSource>() ?? await registration.ResolveAsync(http, path);
        if (resolved.Result is ImageSourceResult.Moved moved)
        {
            await MoveAsync(http, sources, resolved.Registration, options, path, moved.Url);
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

        var etag = SourceETag(path, found, transform);
        if (IsNotModified(http, options, etag, revalidate: true))
        {
            return null;
        }

        using var slot = await slots.Processing.AcquireAsync(1, http.RequestAborted);
        if (!slot.IsAcquired)
        {
            await BusyAsync(http, "Too many images are waiting to be processed (Netjes:Images:MaxConcurrency, MaxQueue).");
            return null;
        }

        var bytes = new byte[found.Length];
        await using (var stream = await found.OpenReadAsync(http.RequestAborted))
        {
            try
            {
                await stream.ReadExactlyAsync(bytes, http.RequestAborted);
            }
            catch (EndOfStreamException)
            {
                await BadRequestAsync(http, "The source image does not match its declared length.");
                return null;
            }

            if (await stream.ReadAsync(new byte[1], http.RequestAborted) != 0)
            {
                await BadRequestAsync(http, "The source image does not match its declared length.");
                return null;
            }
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

        return await ProcessAsync(http, processor, new ImageSource(bytes, detected), transform with { Cut = found.Cut },
            etag, StatusCodes.Status400BadRequest);
    }

    private static string SourceETag(string path, ImageSourceResult.Found source, ImageTransform transform) =>
        Hash(Encoding.UTF8.GetBytes($"{path}|{source.Version}"), transform);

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

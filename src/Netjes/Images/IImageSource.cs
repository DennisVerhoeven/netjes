using Microsoft.AspNetCore.Http;

namespace Netjes.Images;

/// <summary>A store of public images. Answers must not depend on the visitor, cookies or draft mode.</summary>
public interface IImageSource
{
    /// <summary>
    /// Resolves the canonical path after the registered prefix, with one leading slash. Use the request scope for
    /// services, not to decide who may see the image. Return not found for anything that is not public.
    /// </summary>
    ValueTask<ImageSourceResult> OpenAsync(PathString path, IServiceProvider services, CancellationToken cancellationToken);
}

/// <summary>What a public image source found at a path.</summary>
public abstract record ImageSourceResult
{
    private ImageSourceResult() { }

    /// <summary>Image metadata and a reader for its bytes. The endpoint only opens the stream on a cache miss.</summary>
    /// <param name="Length">The exact number of bytes, checked against the size limit before the stream is opened.</param>
    /// <param name="OpenReadAsync">Opens a readable stream at its start. The endpoint disposes it.</param>
    /// <param name="Version">Changes whenever the bytes or their crop or focal point change.</param>
    /// <param name="Cut">An optional crop and focal point in the upright image.</param>
    /// <param name="CacheTags">Tags to attach to the processed copies in the server's output cache.</param>
    public sealed record Found(
        long Length,
        Func<CancellationToken, ValueTask<Stream>> OpenReadAsync,
        string Version,
        ImageCut? Cut = null,
        IReadOnlyList<string>? CacheTags = null) : ImageSourceResult;

    /// <summary>The image does not exist or is not public.</summary>
    public sealed record NotFound : ImageSourceResult;

    /// <summary>The image has a new canonical URL below the same registered prefix, without the app's base path.</summary>
    public sealed record Moved(string Url) : ImageSourceResult;
}

/// <summary>How to frame a cut. Coordinates are fractions of the upright source image (0–1).</summary>
public sealed record ImageCut(ImageCrop? Crop = null, ImageFocus? Focus = null);

/// <summary>Where the usable rectangle starts, and how wide and tall it is, relative to the upright image.</summary>
public sealed record ImageCrop(double X, double Y, double Width, double Height);

/// <summary>The point to keep as close to the middle of the cut as the crop permits.</summary>
public sealed record ImageFocus(double X, double Y);

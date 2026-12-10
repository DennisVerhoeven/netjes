using Microsoft.AspNetCore.Http;

namespace Netjes.Images;

/// <summary>Resizes an image already read by an app's own endpoint, without putting it in the shared image cache.</summary>
public interface IImageTransformer
{
    /// <summary>
    /// Uses the configured image limits and negotiates the format with the request's Accept header.
    /// Accepts only raster images, even if the public optimizer allows SVG. The caller checks permission before
    /// reading the image and controls the response and its cache headers.
    /// </summary>
    ValueTask<ImageTransformResult> TransformAsync(
        ImageSource source, ImageRequest request, HttpContext http, CancellationToken cancellationToken = default);
}

/// <summary>The requested width and optionally quality, a configured aspect such as 16:9, and the framing.</summary>
public sealed record ImageRequest(int Width, int? Quality = null, string? Aspect = null, ImageCut? Cut = null);

/// <summary>The result of a transform outside the public image endpoint.</summary>
public abstract record ImageTransformResult
{
    private ImageTransformResult() { }

    /// <summary>The processed bytes and their media type.</summary>
    public sealed record Success(ProcessedImage Image) : ImageTransformResult;

    /// <summary>The requested variant or its input was refused.</summary>
    public sealed record Rejected(string Message) : ImageTransformResult;

    /// <summary>The image processing queue is full. The caller can send a 503 with Retry-After.</summary>
    public sealed record Busy : ImageTransformResult;
}

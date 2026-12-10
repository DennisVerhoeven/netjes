namespace Netjes.Images;

/// <summary>
/// Resizes and re-encodes images for the <c>&lt;Image&gt;</c> component's endpoint. The default does neither and
/// serves the original; add <c>Netjes.Images.SkiaSharp</c> (or your own) for real optimization.
/// </summary>
public interface IImageProcessor
{
    /// <summary>Formats it can encode, preferred first, e.g. <c>image/webp</c>. The endpoint uses one the browser accepts.</summary>
    IReadOnlyList<string> OutputFormats { get; }
    /// <summary>Whether this processor can apply an aspect cut.</summary>
    bool Cuts => false;

    /// <summary>
    /// Stable version of settings and behavior that affect registered-source variants or whether an image is accepted.
    /// Change it when those rules change without a change to the processor's assembly identity.
    /// </summary>
    string CacheVersion => "";

    /// <summary>Resizes and encodes <paramref name="source"/> as <paramref name="transform"/> asks. Throws <see cref="ImageRejectedException"/> to refuse an image.</summary>
    ValueTask<ProcessedImage> ProcessAsync(ImageSource source, ImageTransform transform, CancellationToken cancellationToken);
}

/// <summary>
/// The original image. When passed to the processor, <see cref="ContentType"/> is the detected format of the bytes,
/// not the file extension or a media type supplied by the source.
/// </summary>
public sealed record ImageSource(ReadOnlyMemory<byte> Content, string ContentType);

/// <param name="Width">One of the configured widths; processors should not upscale past the source.</param>
/// <param name="Quality">1–100.</param>
/// <param name="Format">One of <see cref="IImageProcessor.OutputFormats"/> the browser accepts, or null to keep the source format.</param>
public sealed record ImageTransform(int Width, int Quality, string? Format)
{
    /// <summary>The width-to-height ratio to cut to, or null to keep the original shape.</summary>
    public double? Aspect { get; init; }

    /// <summary>The framing of an aspect cut, from the image source or the app.</summary>
    public ImageCut? Cut { get; init; }
}

/// <summary>The image <see cref="IImageProcessor.ProcessAsync"/> produced.</summary>
/// <param name="Content">The bytes to send.</param>
/// <param name="ContentType">Their media type, e.g. <c>image/webp</c>.</param>
public sealed record ProcessedImage(ReadOnlyMemory<byte> Content, string ContentType);

/// <summary>
/// A processor refuses an image (too many pixels, say). The endpoint answers with the message, 400 for a local or
/// registered image and 502 for a remote one.
/// </summary>
public sealed class ImageRejectedException(string message) : Exception(message);

/// <summary>Serves images unchanged (but cached): the zero-dependency default.</summary>
public sealed class PassThroughImageProcessor : IImageProcessor
{
    /// <summary>Empty: it encodes nothing, so the source's format is always kept.</summary>
    public IReadOnlyList<string> OutputFormats => [];

    /// <summary>Returns the source's bytes and content type as they are.</summary>
    public ValueTask<ProcessedImage> ProcessAsync(ImageSource source, ImageTransform transform, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new ProcessedImage(source.Content, source.ContentType));
}

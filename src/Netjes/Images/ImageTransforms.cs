using System.Globalization;
using System.Xml;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Primitives;

namespace Netjes.Images;

/// <summary>The request rules and processing shared by public images and the app's own image endpoints.</summary>
internal static class ImageTransforms
{
    internal static (ImageTransform? Transform, string? Error) FromQuery(
        HttpRequest request, NetjesImageOptions options, IImageProcessor processor)
    {
        var query = request.Query;
        if (!TryReadInteger(query["w"], out var width))
        {
            return (null, "The w parameter (width) is required, written plainly (640, not 0640).");
        }

        int? quality = null;
        if (!StringValues.IsNullOrEmpty(query["q"]))
        {
            if (!TryReadInteger(query["q"], out var q) || q is < 1 or > 100)
            {
                return (null, "The q parameter (quality) must be between 1 and 100, written plainly (75, not 075).");
            }

            quality = q;
        }

        return Validate(
            new ImageRequest(width, quality, query.TryGetValue("ar", out var aspect) ? aspect.ToString() : null),
            request, options, processor);
    }

    internal static (ImageTransform? Transform, string? Error) Validate(
        ImageRequest request, HttpRequest http, NetjesImageOptions options, IImageProcessor processor)
    {
        if (request.Width <= 0 || !options.Widths.Contains(request.Width))
        {
            return (null, $"w={request.Width} is not a configured width. Allowed: {string.Join(", ", options.Widths)} (Netjes:Images:Widths).");
        }

        var quality = request.Quality ?? options.DefaultQuality;
        if (quality is < 1 or > 100 || !ImageEndpoint.QualitiesOf(options).Contains(quality))
        {
            return (null, $"q={quality} is not a configured quality. Allowed: {string.Join(", ", ImageEndpoint.QualitiesOf(options))} (Netjes:Images:Qualities).");
        }

        double? aspect = null;
        if (request.Aspect is { } name)
        {
            if (!options.Aspects.Contains(name, StringComparer.Ordinal) || !TryParseAspect(name, out var ratio))
            {
                return (null, "The ar parameter (aspect) must match an entry in Netjes:Images:Aspects, for example 16:9.");
            }

            aspect = ratio;
        }

        return (new ImageTransform(request.Width, quality, ImageEndpoint.NegotiateFormat(http, processor.OutputFormats))
        {
            Aspect = aspect,
            Cut = request.Cut,
        }, null);
    }

    internal static bool TryParseAspect(string name, out double ratio)
    {
        ratio = 0;
        var separator = name.IndexOf(':');
        if (separator <= 0 || !TryReadAspectSide(name.AsSpan(0, separator), out var x)
            || !TryReadAspectSide(name.AsSpan(separator + 1), out var y))
        {
            return false;
        }

        ratio = (double)x / (double)y;
        return true;
    }

    private static bool TryReadAspectSide(ReadOnlySpan<char> value, out decimal side) =>
        decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out side)
        && side > 0 && value.SequenceEqual(side.ToString("0.############################", CultureInfo.InvariantCulture));

    private static bool TryReadInteger(StringValues value, out int number) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number)
        && value.ToString() == number.ToString(CultureInfo.InvariantCulture);

    internal static bool AcceptableLength(long length, NetjesImageOptions options) =>
        length > 0 && length <= Math.Min(options.MaxSourceBytes, Array.MaxLength);

    /// <summary>Recognizes SVG separately so only opted-in apps pass XML through, never to the raster processor.</summary>
    internal static string? Detect(byte[] bytes, bool allowSvg) =>
        ImageFormats.Detect(bytes) ?? (allowSvg && IsSvg(bytes) ? "image/svg+xml" : null);

    private static bool IsSvg(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        try
        {
            using var xml = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            if (xml.MoveToContent() != XmlNodeType.Element || xml.LocalName != "svg"
                || xml.NamespaceURI != "http://www.w3.org/2000/svg")
            {
                return false;
            }

            while (xml.Read()) { }
            return true;
        }
        catch (XmlException)
        {
            return false;
        }
    }

    internal static ValueTask<ProcessedImage> ProcessAsync(
        IImageProcessor processor, ImageSource source, ImageTransform transform, CancellationToken cancellationToken) =>
        source.ContentType == "image/svg+xml"
            ? ValueTask.FromResult(new ProcessedImage(source.Content, source.ContentType))
            : processor.ProcessAsync(source, transform, cancellationToken);
}

internal sealed class ImageTransformer(NetjesContext context, IImageProcessor processor, ImageSlots slots) : IImageTransformer
{
    public async ValueTask<ImageTransformResult> TransformAsync(
        ImageSource source, ImageRequest request, HttpContext http, CancellationToken cancellationToken = default)
    {
        // A private Cache-Control header alone does not stop ASP.NET Core's output cache from storing a 200.
        if (http.Features.Get<IOutputCacheFeature>() is { } cache)
        {
            cache.Context.AllowCacheStorage = false;
        }

        var options = context.Options.Images;
        var (transform, error) = ImageTransforms.Validate(request, http.Request, options, processor);
        if (transform is null)
        {
            return new ImageTransformResult.Rejected(error!);
        }

        if (!ImageTransforms.AcceptableLength(source.Content.Length, options))
        {
            return new ImageTransformResult.Rejected("The image is empty or larger than Netjes:Images:MaxSourceBytes.");
        }

        cancellationToken = cancellationToken == default ? http.RequestAborted : cancellationToken;
        using var slot = await slots.Processing.AcquireAsync(1, cancellationToken);
        if (!slot.IsAcquired)
        {
            return new ImageTransformResult.Busy();
        }

        // This service returns bytes, not a sandboxed HTTP response. The public endpoint's SVG opt-in is not inherited.
        if (ImageFormats.Detect(source.Content.Span) is not { } detected)
        {
            return new ImageTransformResult.Rejected($"The source is not an allowed {ImageFormats.Names} image.");
        }

        try
        {
            var image = await processor.ProcessAsync(source with { ContentType = detected }, transform, cancellationToken);
            return new ImageTransformResult.Success(image);
        }
        catch (ImageRejectedException rejected)
        {
            return new ImageTransformResult.Rejected(rejected.Message);
        }
    }
}

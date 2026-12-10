using SkiaSharp;

namespace Netjes.Images.SkiaSharp;

internal static class ImageCuts
{
    // Match the browser's tolerance for fractions rounded at the image edge.
    private const double CropEdgeTolerance = 1e-6;

    /// <summary>The largest rectangle of the required aspect that fits the crop, with the focus nearest its center.</summary>
    internal static SKRectI Rectangle(int width, int height, double aspect, ImageCut? framing)
    {
        var (left, right, top, bottom) = (0, width, 0, height);
        if (framing?.Crop is { } crop && ValidAxis(crop.X, crop.Width) && ValidAxis(crop.Y, crop.Height))
        {
            (left, right) = Edges(width, crop.X, crop.Width);
            (top, bottom) = Edges(height, crop.Y, crop.Height);
        }
        var cropWidth = right - left;
        var cropHeight = bottom - top;
        var cutWidth = Math.Min(cropWidth, cropHeight * aspect);
        var cutHeight = Math.Min(cropHeight, cropWidth / aspect);
        var focus = framing?.Focus;
        var focusX = FocusOf(focus?.X, width, left, right);
        var focusY = FocusOf(focus?.Y, height, top, bottom);

        // Snap once to whole pixels, keeping the result within the crop, even for shapes narrower than a pixel.
        var w = Math.Max(1, (int)Math.Round(cutWidth));
        var h = Math.Max(1, (int)Math.Round(cutHeight));
        var x = (int)Math.Round(Math.Clamp(focusX - w / 2.0, left, right - w));
        var y = (int)Math.Round(Math.Clamp(focusY - h / 2.0, top, bottom - h));
        return SKRectI.Create(x, y, w, h);
    }

    private static bool ValidAxis(double start, double length) =>
        start >= 0 && start < 1 && length > 0 && start + length <= 1 + CropEdgeTolerance;

    private static (int Start, int End) Edges(int size, double start, double length)
    {
        var first = start * size;
        var last = Math.Min(1, start + length) * size;
        var from = (int)Math.Round(first);
        var to = (int)Math.Round(last);
        if (to > from)
        {
            return (from, to);
        }

        var nearest = Math.Min(size - 1, (int)Math.Floor((first + last) / 2));
        return (nearest, nearest + 1);
    }

    private static double FocusOf(double? fraction, int size, int start, int end) =>
        fraction is { } f && double.IsFinite(f) ? Math.Clamp(f, 0, 1) * size : (start + (double)end) / 2;
}

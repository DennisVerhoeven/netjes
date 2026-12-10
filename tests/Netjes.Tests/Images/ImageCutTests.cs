using Netjes.Images;
using Netjes.Images.SkiaSharp;
using SkiaSharp;

namespace Netjes.Tests.Images;

public class ImageCutTests
{
    [Theory]
    // 6 by 4, cut to the right of a crop that excludes the last column.
    [InlineData(1, 1, 4, 2, 1.0, 0.5, 1, 3, 1, 2, 2)]
    // A tall crop gets a landscape cut and clamps to the top edge.
    [InlineData(2, 0, 2, 4, 0.0, 0.0, 2, 2, 0, 2, 1)]
    // With no focus use the middle of the crop.
    [InlineData(1, 0, 4, 4, null, null, 2, 1, 1, 4, 2)]
    // A crop smaller than a pixel still fits one pixel, never upscaled.
    [InlineData(3, 2, 0.1, 0.1, null, null, 1, 3, 2, 1, 1)]
    public async Task Process_WithAspect_UsesOnlyTheExpectedPixels(
        double x, double y, double cropWidth, double cropHeight, double? focusX, double? focusY, double aspect,
        int left, int top, int width, int height)
    {
        using var source = new SKBitmap(6, 4);
        for (var row = 0; row < source.Height; row++)
        {
            for (var column = 0; column < source.Width; column++)
            {
                source.SetPixel(column, row, new SKColor((byte)(column * 40), (byte)(row * 60), 100));
            }
        }

        using var png = source.Encode(SKEncodedImageFormat.Png, 100);
        var transform = new ImageTransform(640, 100, null)
        {
            Aspect = aspect,
            Cut = new ImageCut(
                new ImageCrop(x / source.Width, y / source.Height, cropWidth / source.Width, cropHeight / source.Height),
                focusX is { } fx && focusY is { } fy ? new ImageFocus(fx, fy) : null),
        };

        var result = await new SkiaImageProcessor().ProcessAsync(
            new ImageSource(png.ToArray(), "image/png"), transform, TestContext.Current.CancellationToken);

        using var actual = SKBitmap.Decode(result.Content.Span);
        Assert.Equal((width, height), (actual.Width, actual.Height));
        for (var row = 0; row < height; row++)
        {
            for (var column = 0; column < width; column++)
            {
                Assert.Equal(source.GetPixel(left + column, top + row), actual.GetPixel(column, row));
            }
        }
    }
}

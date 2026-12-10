using Netjes.Images;
using Netjes.Images.SkiaSharp;
using SkiaSharp;

namespace Netjes.Tests.Images;

public class ImageCutTests
{
    public class CropEdgeParity
    {
        [Fact]
        public async Task FloatCrop_ThatRoundsPastTheImageEdge_UsesTheSamePixelsAsAnExactCrop()
        {
            using var bitmap = new SKBitmap(10, 10);
            bitmap.Erase(SKColors.Red);
            bitmap.SetPixel(2, 2, SKColors.Blue);
            bitmap.SetPixel(9, 9, SKColors.Green);
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            var source = new ImageSource(png.ToArray(), "image/png");
            var processor = new SkiaImageProcessor();
            var ct = TestContext.Current.CancellationToken;
            var focus = new ImageFocus(1, 1);
            var transform = new ImageTransform(64, 75, null) { Aspect = 1 };
            var exact = await processor.ProcessAsync(source,
                transform with { Cut = new ImageCut(new ImageCrop(0.2, 0.2, 0.8, 0.8), focus) }, ct);

            var widened = await processor.ProcessAsync(source,
                transform with { Cut = new ImageCut(new ImageCrop(0.2f, 0.2f, 0.8f, 0.8f), focus) }, ct);

            Assert.Equal(exact.Content.ToArray(), widened.Content.ToArray());
            using var actual = SKBitmap.Decode(widened.Content.Span);
            Assert.Equal((8, 8), (actual.Width, actual.Height));
            Assert.Equal(SKColors.Blue, actual.GetPixel(0, 0));
            Assert.Equal(SKColors.Green, actual.GetPixel(7, 7));
        }
    }

    public class CropEdgeClamp
    {
        [Fact]
        public async Task ToleratedOvershoot_ThatWouldRoundPastTheLastPixel_IsClampedBeforeRounding()
        {
            const int width = 600_000;
            using var bitmap = new SKBitmap(width, 1);
            bitmap.SetPixel(width - 6, 0, SKColors.Blue);
            bitmap.SetPixel(width - 1, 0, SKColors.Green);
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            var source = new ImageSource(png.ToArray(), "image/png");
            var transform = new ImageTransform(64, 75, null)
            {
                Aspect = 6,
                // The right edge is within the tolerance but rounds to width + 1 without the clamp.
                Cut = new ImageCut(new ImageCrop(1 - 6.0 / width, 0, 6.0 / width + 9e-7, 1), new ImageFocus(1, 0.5)),
            };

            var result = await new SkiaImageProcessor().ProcessAsync(source, transform, TestContext.Current.CancellationToken);

            using var actual = SKBitmap.Decode(result.Content.Span);
            Assert.Equal((6, 1), (actual.Width, actual.Height));
            Assert.Equal(SKColors.Blue, actual.GetPixel(0, 0));
            Assert.Equal(SKColors.Green, actual.GetPixel(5, 0));
        }
    }

    public class CropParity
    {
        [Theory]
        [InlineData(0.5, 0, 0, 0.5)]
        [InlineData(0.5, 0, 0.5, -0.5)]
        [InlineData(0.5, double.NaN, 0.5, 0.5)]
        [InlineData(double.PositiveInfinity, 0, 0.5, 0.5)]
        [InlineData(-0.25, 0, 0.5, 0.5)]
        [InlineData(0.75, 0, 0.5, 0.5)]
        [InlineData(0.5, 0.75, 0.5, 0.5)]
        public async Task InvalidRectangle_UsesFullImageAndKeepsFocus(double x, double y, double width, double height)
        {
            using var bitmap = new SKBitmap(6, 4);
            bitmap.Erase(SKColors.Red);
            for (var row = 0; row < 4; row++)
            {
                bitmap.SetPixel(0, row, SKColors.Blue);
            }

            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            var image = new ImageSource(png.ToArray(), "image/png");
            var processor = new SkiaImageProcessor();
            var focus = new ImageFocus(0, 0.5);
            var transform = new ImageTransform(64, 75, null) { Aspect = 1 };
            var ct = TestContext.Current.CancellationToken;
            var full = await processor.ProcessAsync(image, transform with { Cut = new ImageCut(Focus: focus) }, ct);
            var invalid = await processor.ProcessAsync(
                image, transform with { Cut = new ImageCut(new ImageCrop(x, y, width, height), focus) }, ct);

            Assert.Equal(full.Content.ToArray(), invalid.Content.ToArray());
            using var actual = SKBitmap.Decode(invalid.Content.Span);
            Assert.Equal((4, 4), (actual.Width, actual.Height));
            Assert.Equal(SKColors.Blue, actual.GetPixel(0, 0));
        }
    }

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

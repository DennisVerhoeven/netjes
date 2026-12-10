using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Netjes.Images;
using Netjes.Tests.Endpoints;
using SkiaSharp;

namespace Netjes.Tests.Images;

public class ImageTransformerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public class PrivateSvg
    {
        [Theory]
        [InlineData(false, "image/svg+xml")]
        [InlineData(true, "image/png")]
        public async Task PrivateTransform_RejectsSvgEvenWhenPublicSvgIsEnabled(bool utf16, string mediaType)
        {
            const string svg = """<svg xmlns="http://www.w3.org/2000/svg"><rect width="1" height="1"/></svg>""";
            byte[] bytes = utf16
                ? [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(svg)]
                : Encoding.UTF8.GetBytes(svg);
            await using var app = new CacheTagTestApp([], _ => { }, services =>
                services.Configure<NetjesOptions>(options => options.Images.AllowSvg = true));
            await using var scope = app.Services.CreateAsyncScope();
            var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };

            var result = await scope.ServiceProvider.GetRequiredService<IImageTransformer>()
                .TransformAsync(new ImageSource(bytes, mediaType), new ImageRequest(64), http, Ct);

            Assert.IsType<ImageTransformResult.Rejected>(result);
        }
    }

    [Fact]
    public async Task PrivateEndpoint_ResizesOnlyForAdmittedRequests_AndDoesNotShareItsResponse()
    {
        using var bitmap = new SKBitmap(128, 64);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var source = new ImageSource(png.ToArray(), "image/png");
        var calls = 0;
        await using var app = new CacheTagTestApp([], endpoints => endpoints.MapGet("/files/preview", async (HttpContext http) =>
        {
            if (http.Request.Headers.Cookie != "preview=allowed")
            {
                return Results.Unauthorized();
            }

            calls++;
            http.Response.Headers.CacheControl = "private, no-store";
            var transformer = http.RequestServices.GetRequiredService<IImageTransformer>();

            return await transformer.TransformAsync(source, new ImageRequest(64), http, http.RequestAborted) switch
            {
                ImageTransformResult.Success(var image) => Results.Bytes(image.Content.ToArray(), image.ContentType),
                ImageTransformResult.Rejected(var reason) => Results.BadRequest(reason),
                _ => Results.StatusCode(503),
            };
        }).CacheOutput(), services: services => services.AddNetjesSkiaImages());

        for (var i = 0; i < 2; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/files/preview");
            request.Headers.Add("Cookie", "preview=allowed");
            using var response = await app.Client.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.Private);
            using var resized = SKBitmap.Decode(await response.Content.ReadAsByteArrayAsync(Ct));
            Assert.Equal((64, 32), (resized.Width, resized.Height));
        }

        using var anonymous = await app.Client.GetAsync("/files/preview", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(2, calls);
    }
}

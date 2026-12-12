using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.DependencyInjection;
using Netjes.Images;
using Netjes.Tests.Endpoints;
using SkiaSharp;

namespace Netjes.Tests.Images;

public partial class ImageSourcesTests
{
    public class SourceRevision
    {
        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public async Task ReplacedRevision_IsNotServedUnderItsEarlierPublicDecision(bool conditional, bool throwIfMissing)
        {
            var current = "public-revision";
            var bytes = Png;
            var replace = false;
            var opens = 0;
            var source = new DelegatingSource((_, _, _) =>
            {
                if (current != "public-revision")
                {
                    return ValueTask.FromResult<ImageSourceResult>(new ImageSourceResult.NotFound());
                }

                return ValueTask.FromResult<ImageSourceResult>(new ImageSourceResult.Found(bytes.Length, (revision, _) =>
                {
                    opens++;
                    if (replace)
                    {
                        // Storage changes after resolution. The new record is private and has the same byte length.
                        current = "replacement";
                        bytes = [.. Png[..^1], 9];
                    }

                    if (revision == current)
                    {
                        return ValueTask.FromResult<Stream?>(new MemoryStream(bytes));
                    }

                    return throwIfMissing ? throw new FileNotFoundException() : ValueTask.FromResult<Stream?>(null);
                }, current, CacheTags: ["picture:42"]));
            });
            await using var app = Start(services => services.AddNetjesImageSource("/media", "library", _ => source));
            const string address = "/media/photo";
            using var first = await GetAsync(app, address);
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            Assert.Equal(Png, await first.Content.ReadAsByteArrayAsync(Ct));
            Assert.Equal(1, opens);

            await app.Services.GetRequiredService<IPageCache>().RevalidateTagAsync("picture:42", Ct);
            replace = true;
            using var request = new HttpRequestMessage(HttpMethod.Get, Url(address));
            if (conditional)
            {
                request.Headers.IfNoneMatch.Add(first.Headers.ETag!);
            }

            using var stale = await app.Client.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.NotFound, stale.StatusCode);
            Assert.Null(stale.Headers.ETag);
            Assert.Empty(await stale.Content.ReadAsByteArrayAsync(Ct));

            using var withdrawn = await GetAsync(app, address);
            Assert.Equal(HttpStatusCode.NotFound, withdrawn.StatusCode);
            Assert.Equal(2, opens);
        }
    }

    public class SourceCachePartitions
    {
        public class ResolvedStorePartitions
        {
            [Fact]
            public async Task StoreAliases_ReuseTheCachedBodyAndValidator()
            {
                var source = new Source();
                await using var app = Start(services => services.AddNetjesImageSource("/media", "library", _ => source));
                const string address = "/media/photo";
                using var first = await ConditionalAsync(app, address, host: "a.example");
                Assert.Equal(HttpStatusCode.OK, first.StatusCode);

                using var alias = await ConditionalAsync(app, address, host: "b.example");
                Assert.Equal(HttpStatusCode.OK, alias.StatusCode);
                Assert.Equal(Png, await alias.Content.ReadAsByteArrayAsync(Ct));
                Assert.Equal(first.Headers.ETag, alias.Headers.ETag);

                using var otherPort = await ConditionalAsync(app, address, first, "a.example:8080");
                Assert.Equal(HttpStatusCode.NotModified, otherPort.StatusCode);
                Assert.Equal(1, source.Reads);
            }

            [Fact]
            public async Task HostScopedSource_CannotReuseAnotherStoresBodyOrValidator()
            {
                var firstSource = new Source { CachePartition = "east" };
                byte[] replacement = [.. Png[..^1], 9];
                var nextSource = new Source { Reply = FromBytes(replacement) with { CachePartition = "west" } };
                await using var app = Start(services => services.AddHttpContextAccessor()
                    .AddNetjesImageSource("/media", "library", sp =>
                        sp.GetRequiredService<IHttpContextAccessor>().HttpContext!.Request.Host.Host switch
                        {
                            "a.example" or "alias.example" => firstSource,
                            "b.example" => nextSource,
                            _ => new Source { Reply = new ImageSourceResult.NotFound() },
                        }));
                const string address = "/media/photo";
                using var first = await ConditionalAsync(app, address, host: "a.example");
                Assert.Equal(Png, await first.Content.ReadAsByteArrayAsync(Ct));
                using var alias = await ConditionalAsync(app, address, first, "alias.example:8080");
                Assert.Equal(HttpStatusCode.NotModified, alias.StatusCode);
                Assert.Equal(1, firstSource.Reads);

                using var next = await ConditionalAsync(app, address, first, "b.example");
                Assert.Equal(HttpStatusCode.OK, next.StatusCode);
                Assert.Equal(replacement, await next.Content.ReadAsByteArrayAsync(Ct));
                Assert.NotEqual(first.Headers.ETag, next.Headers.ETag);
            }
        }

        [Fact]
        public async Task TighteningThePixelCap_CannotReuseAStoredCopy()
        {
            using var image = new SKBitmap(8, 8);
            using var png = image.Encode(SKEncodedImageFormat.Png, 100);
            var source = new Source { Reply = FromBytes(png.ToArray()) };
            await using var accepts = Start(services => services.AddNetjesImageSource("/media", "library", _ => source)
                .AddNetjesSkiaImages(options => options.MaxPixels = 64));
            await using var rejects = Start(services => services
                .AddSingleton(accepts.Services.GetRequiredService<IOutputCacheStore>())
                .AddNetjesImageSource("/media", "library", _ => source)
                .AddNetjesSkiaImages(options => options.MaxPixels = 63));
            const string address = "/media/photo";
            using var first = await GetAsync(accepts, address);
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);

            using var refused = await ConditionalAsync(rejects, address, first);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.Null(refused.Headers.ETag);
        }

        [Fact]
        public async Task ReplacingARegistration_InASharedStore_CannotReuseAnotherSourcesBodyOrValidator()
        {
            var firstSource = new Source();
            byte[] replacement = [.. Png[..^1], 9];
            var nextSource = new Source { Reply = FromBytes(replacement) };
            await using var firstApp = Start(services => services.AddNetjesImageSource("/media", "library", _ => firstSource));
            await using var nextApp = Start(services => services
                .AddSingleton(firstApp.Services.GetRequiredService<IOutputCacheStore>())
                .AddNetjesImageSource("/media", "new-library", _ => nextSource));
            const string address = "/media/photo";

            using var first = await GetAsync(firstApp, address);
            Assert.Equal(Png, await first.Content.ReadAsByteArrayAsync(Ct));
            using var next = await ConditionalAsync(nextApp, address, first);
            Assert.Equal(HttpStatusCode.OK, next.StatusCode);
            Assert.Equal(replacement, await next.Content.ReadAsByteArrayAsync(Ct));
            Assert.NotEqual(first.Headers.ETag, next.Headers.ETag);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task DisablingSvg_InvalidatesBothStoredCopiesAndValidators(bool sharedCache)
        {
            var source = new Source { Reply = FromBytes(Svg) };
            await using var on = Start(services => services.AddNetjesImageSource("/media", "library", _ => source)
                .Configure<NetjesOptions>(options => options.Images.AllowSvg = true));
            await using var off = Start(services =>
            {
                if (sharedCache)
                {
                    services.AddSingleton(on.Services.GetRequiredService<IOutputCacheStore>());
                }

                services.AddNetjesImageSource("/media", "library", _ => source);
            });
            const string address = "/media/photo";
            using var before = await GetAsync(on, address);
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);
            Assert.Equal("image/svg+xml", before.Content.Headers.ContentType?.MediaType);
            Assert.Contains("sandbox", Assert.Single(before.Headers.GetValues("Content-Security-Policy")));

            using var refused = await ConditionalAsync(off, address, before);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.Null(refused.Headers.ETag);

            using var unconditional = await GetAsync(off, address);
            Assert.Equal(HttpStatusCode.BadRequest, unconditional.StatusCode);
        }

        private static async Task<HttpResponseMessage> ConditionalAsync(
            CacheTagTestApp app, string path, HttpResponseMessage? previous = null, string? host = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Url(path));
            request.Headers.Host = host;
            if (previous is not null)
            {
                request.Headers.IfNoneMatch.Add(previous.Headers.ETag!);
            }

            return await app.Client.SendAsync(request, Ct);
        }
    }

    public class SourceInputValidation
    {
        [Theory]
        [InlineData("/media/%2e/photo.png")]
        [InlineData("/media/x/%2E%2e/photo.png")]
        [InlineData("/media/%252e%252e/photo.png")]
        [InlineData("/media%2f%2e%2e/photo.png")]
        [InlineData("/media/%5C../photo.png")]
        public async Task EncodedSegments_PassGenericPathCheck_ButNeverReachTheSource(string path)
        {
            Assert.True(ImageEndpoint.IsCanonicalPath(path));
            var source = new Source();
            await using var app = Start(services => services.AddNetjesImageSource("/media", "library", _ => source));

            using var response = await GetAsync(app, path);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Empty(source.Paths);
            Assert.Equal(0, source.Reads);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task InvalidXml_WithPublicSvgEnabled_IsABadRequest(bool invalidEncoding)
        {
            byte[] bytes = invalidEncoding
                ? [0x4C, 0x6F, 0xA7, 0x94] // Unsupported XML encoding, detected during reader construction.
                : """<svg xmlns="http://www.w3.org/2000/svg">"""u8.ToArray();
            var source = new Source { Reply = FromBytes(bytes) };
            await using var app = Start(services => services.AddNetjesImageSource("/media", "library", _ => source)
                .Configure<NetjesOptions>(options => options.Images.AllowSvg = true));

            using var response = await GetAsync(app, "/media/photo");

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(1)]
        public async Task StreamLengthMismatch_IsRefusedAndNotCached(int delta)
        {
            var source = new Source { Reply = FromBytes(Png, length: Png.Length + delta) };
            await using var app = Start(services => services.AddNetjesImageSource("/media", "library", _ => source));

            using var invalid = await GetAsync(app, "/media/photo");
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            Assert.Contains("declared length", await invalid.Content.ReadAsStringAsync(Ct));

            source.Reply = FromBytes(Png);
            using var valid = await GetAsync(app, "/media/photo");
            Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
            Assert.Equal(Png, await valid.Content.ReadAsByteArrayAsync(Ct));
        }

        [Fact]
        public async Task RegisteredRaster_OverThePixelCap_IsRefused()
        {
            using var image = new SKBitmap(8, 8);
            using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            var source = new Source { Reply = FromBytes(encoded.ToArray()) };
            await using var app = Start(services => services.AddNetjesImageSource("/media", "library", _ => source)
                .AddNetjesSkiaImages(options => options.MaxPixels = 63));

            using var response = await GetAsync(app, "/media/photo");

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("MaxPixels", await response.Content.ReadAsStringAsync(Ct));
        }

        [Fact]
        public async Task PrivateRecord_DoesNotOpenItsStream()
        {
            var store = new Source();
            var source = new DelegatingSource(async (path, services, ct) =>
            {
                var record = await store.OpenAsync(path, services, ct);
                return path == "/private.png" ? new ImageSourceResult.NotFound() : record;
            });
            await using var app = new CacheTagTestApp(["public/media/private.png"], _ => { },
                services => services.AddNetjesImageSource("/media", "library", _ => source));
            var root = app.Services.GetRequiredService<NetjesContext>().PublicDirectory;
            File.WriteAllBytes(Path.Combine(root, "media", "private.png"), Png);

            using var missing = await GetAsync(app, "/media/private.png");
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            Assert.Equal(0, store.Reads);

            using var visible = await GetAsync(app, "/media/public");
            Assert.Equal(HttpStatusCode.OK, visible.StatusCode);
            Assert.Equal(1, store.Reads);
        }

        [Fact]
        public async Task Moved_IntoANestedRegistration_IsRefused()
        {
            var parent = new Source { Reply = new ImageSourceResult.Moved("/media/nested/photo") };
            var child = new Source();
            await using var app = Start(services => services.AddNetjesImageSource("/media", "library", _ => parent)
                .AddNetjesImageSource("/media/nested", "featured", _ => child));

            using var response = await GetAsync(app, "/media/photo");

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Null(response.Headers.Location);
            Assert.Empty(child.Paths);
        }
    }

    private static readonly byte[] Svg = """<svg xmlns="http://www.w3.org/2000/svg"><rect width="1" height="1"/></svg>"""u8.ToArray();

    private static ImageSourceResult.Found FromBytes(byte[] bytes, string version = "1", int? length = null) =>
        new(length ?? bytes.Length, (_, _) => ValueTask.FromResult<Stream?>(new MemoryStream(bytes, writable: false)), version);

    private sealed class DelegatingSource(
        Func<PathString, IServiceProvider, CancellationToken, ValueTask<ImageSourceResult>> resolve) : IImageSource
    {
        public ValueTask<ImageSourceResult> OpenAsync(PathString path, IServiceProvider services, CancellationToken cancellationToken) =>
            resolve(path, services, cancellationToken);
    }
}

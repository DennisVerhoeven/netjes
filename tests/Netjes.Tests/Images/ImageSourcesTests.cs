using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Netjes.Images;
using Netjes.Rendering;
using Netjes.Tests.Endpoints;

namespace Netjes.Tests.Images;

public partial class ImageSourcesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    [Fact]
    public async Task UnlistedAspect_IsNotServed()
    {
        await using var app = Start();
        WritePublicFile(app);

        using var normal = await GetAsync(app, "/picture.png");
        using var response = await GetAsync(app, "/picture.png", "&ar=16:9");

        Assert.Equal(HttpStatusCode.OK, normal.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task RegisteredPrefixes_AreOrdinalOnSegmentBoundaries_AndLongestWins()
    {
        var parent = new Source();
        var child = new Source();
        await using var app = Start(services =>
        {
            services.AddNetjesImageSource("/media", "library", _ => parent);
            services.AddNetjesImageSource("/media/nested", "featured", _ => child);
        });
        WritePublicFile(app);

        using var nested = await GetAsync(app, "/media/nested/photo");
        using var other = await GetAsync(app, "/media/other");
        Assert.Equal(HttpStatusCode.OK, nested.StatusCode);
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        Assert.Equal("image/png", nested.Content.Headers.ContentType?.MediaType);
        Assert.Equal("/other", Assert.Single(parent.Paths));
        Assert.Equal("/photo", Assert.Single(child.Paths));

        using var publicFile = await GetAsync(app, "/picture.png");
        Assert.Equal(HttpStatusCode.OK, publicFile.StatusCode);
        foreach (var outside in new[] { "/medias/photo.png", "/Media/photo.png" })
        {
            using var refused = await GetAsync(app, outside);
            Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        }

        Assert.Single(parent.Paths);
        Assert.Single(child.Paths);
    }

    [Theory]
    [InlineData("/media/x/../photo.png")]
    [InlineData("/media/./photo.png")]
    [InlineData("/media//photo.png")]
    [InlineData("/media/")]
    [InlineData("/media/a\\photo.png")]
    [InlineData("/media/%2Fphoto.png")]
    [InlineData("/media/photo.png?a=b")]
    [InlineData("/media/photo.png#top")]
    [InlineData("/media/photo\0.png")]
    public async Task NonCanonicalPaths_AreRefusedBeforeOpeningTheSource(string path)
    {
        var source = new Source();
        await using var app = Start(services => services.AddNetjesImageSource("/media", "library", _ => source));

        using var response = await GetAsync(app, path);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(source.Paths);
    }

    [Fact]
    public async Task Moved_PreservesTheVariantAndBasePath_InAShortLived308()
    {
        var source = new Source { Reply = new ImageSourceResult.Moved("/media/new/photo.png") };
        await using var app = Start(services => services
            .AddNetjesImageSource("/media", "library", _ => source)
            .Configure<NetjesOptions>(options => options.Images.Aspects = ["16:9"]),
            beforeOutputCache: app => app.Use((http, next) =>
            {
                http.Request.PathBase = "/shop";
                return next(http);
            }));

        using var response = await app.Client.GetAsync(
            "/_netjes/image?url=%2Fmedia%2Fold%2Fphoto.png&w=640&q=75&ar=16%3A9", Ct);

        Assert.Equal(HttpStatusCode.PermanentRedirect, response.StatusCode);
        Assert.Equal("/shop/_netjes/image?url=%2Fmedia%2Fnew%2Fphoto.png&w=640&q=75&ar=16%3A9", response.Headers.Location?.OriginalString);
        Assert.True(response.Headers.CacheControl?.MaxAge > TimeSpan.Zero);
        Assert.True(response.Headers.CacheControl?.MaxAge <= TimeSpan.FromMinutes(1));

        source.Reply = new ImageSourceResult.NotFound();
        using var missing = await app.Client.GetAsync(
            "/_netjes/image?url=%2Fmedia%2Fold%2Fphoto.png&w=640&q=75&ar=16%3A9", Ct);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Theory]
    [InlineData("//other.example/media/photo.png")]
    [InlineData("/outside/photo.png")]
    [InlineData("/media/photo.png")]
    [InlineData("/media/photo.png?token=key")]
    [InlineData("/media/%2e%2e/photo.png")]
    public async Task Moved_ToAnUnusableTarget_IsNotARedirect(string target)
    {
        var source = new Source { Reply = new ImageSourceResult.Moved(target) };
        await using var app = Start(services => services.AddNetjesImageSource("/media", "library", _ => source));

        using var response = await GetAsync(app, "/media/photo.png");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task OutputCache_ReusesBytesForTheVersion_AndEvictsAllTaggedVariants()
    {
        var source = new Source { Tags = ["picture:42"] };
        await using var app = Start(services => services.AddNetjesImageSource("/media", "library", _ => source),
            beforeOutputCache: app => app.Use((http, next) =>
            {
                if (http.Request.Headers.Cookie.Count > 0)
                {
                    http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "reader")], "Test"));
                }

                return next(http);
            }));

        using var first = await GetAsync(app, "/media/photo.png");
        using var credentialed = new HttpRequestMessage(HttpMethod.Get, Url("/media/photo.png"));
        credentialed.Headers.Add("Cookie", "signed-in=yes");
        using var hit = await app.Client.SendAsync(credentialed, Ct);
        Assert.Equal(HttpStatusCode.OK, hit.StatusCode);
        Assert.Equal(Png, await hit.Content.ReadAsByteArrayAsync(Ct));
        Assert.True(hit.Headers.CacheControl?.MustRevalidate);
        Assert.Equal(TimeSpan.Zero, hit.Headers.CacheControl?.MaxAge);
        Assert.Equal(first.Headers.ETag, hit.Headers.ETag);
        Assert.Equal(1, source.Reads);

        source.Version = "2";
        using var newer = await GetAsync(app, "/media/photo.png");
        using var wider = await app.Client.GetAsync("/_netjes/image?url=/media/photo.png&w=828", Ct);
        Assert.Equal(HttpStatusCode.OK, newer.StatusCode);
        Assert.Equal(HttpStatusCode.OK, wider.StatusCode);
        Assert.NotEqual(first.Headers.ETag, newer.Headers.ETag);
        Assert.Equal(3, source.Reads);

        await app.Services.GetRequiredService<IPageCache>().RevalidateTagAsync("picture:42", Ct);
        using var evicted = await GetAsync(app, "/media/photo.png");
        using var evictedWider = await app.Client.GetAsync("/_netjes/image?url=/media/photo.png&w=828", Ct);
        Assert.Equal(HttpStatusCode.OK, evicted.StatusCode);
        Assert.Equal(HttpStatusCode.OK, evictedWider.StatusCode);
        Assert.Equal(5, source.Reads);
    }

    [Fact]
    public async Task Source_ThatStopsOfferingAnImage_CannotBeAnsweredByItsCachedCopy()
    {
        var source = new Source();
        await using var app = Start(services => services.AddNetjesImageSource("/media", "library", _ => source));

        using var first = await GetAsync(app, "/media/photo.png");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        source.Reply = new ImageSourceResult.NotFound();
        using var missing = await GetAsync(app, "/media/photo.png");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        source.Reply = null;
        source.Version = "2";
        using var publicAgain = await GetAsync(app, "/media/photo.png");
        Assert.Equal(HttpStatusCode.OK, publicAgain.StatusCode);
        Assert.Equal(2, source.Reads);
    }

    [Fact]
    public async Task ImageConfig_IncludesAllowedAspectsAndProcessorCapability()
    {
        var renderer = new FakeSsrRenderer();
        await using var app = new CacheTagTestApp(["app/page.tsx"], _ => { }, services => services
            .AddSingleton<ISsrRenderer>(renderer)
            .AddNetjesSkiaImages()
            .Configure<NetjesOptions>(options => options.Images.Aspects = ["16:9", "1.91:1", "16:9", "16/9"]));

        using var response = await app.Client.GetAsync("/", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var config = renderer.LastPayload["document"]?["images"];
        Assert.Equal(["16:9", "1.91:1"], config?["aspects"]?.AsArray().Select(value => (string?)value));
        Assert.True((bool?)config?["cuts"]);
    }

    [Fact]
    public async Task AllowedVariants_AreCachedSeparately_AndCarryTheSourcesCut()
    {
        var cut = new ImageCut(new ImageCrop(0, 0.1, 0.8, 0.8), new ImageFocus(0.7, 0.3));
        var source = new Source { Cut = cut };
        var processor = new RecordingProcessor();
        await using var app = Start(services => services
            .AddNetjesImageSource("/media", "library", _ => source)
            .AddSingleton<IImageProcessor>(processor)
            .Configure<NetjesOptions>(options =>
            {
                options.Images.Aspects = ["16:9", "1.91:1"];
                options.Images.Qualities = [80];
            }));

        foreach (var (query, accept) in new (string, string?)[]
        {
            ("&ar=16:9", null),
            ("&ar=16%3A9", null),
            ("&ar=1.91:1", null),
            ("&ar=16:9&q=80", null),
            ("&ar=16:9", "image/webp"),
        })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Url("/media/a") + query);
            if (accept is not null)
            {
                request.Headers.Accept.ParseAdd(accept);
            }

            using var response = await app.Client.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.Collection(processor.Transforms,
            transform => Assert.Equal((16d / 9, 75, null, cut), (transform.Aspect, transform.Quality, transform.Format, transform.Cut)),
            transform => Assert.Equal(1.91, transform.Aspect),
            transform => Assert.Equal(80, transform.Quality),
            transform => Assert.Equal("image/webp", transform.Format));

        foreach (var aspect in new[] { "16/9", "016:9", "16:9&ar=16:9", "", "2:1" })
        {
            using var refused = await GetAsync(app, "/media/a", "&ar=" + aspect);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        Assert.Equal(5, source.Paths.Count); // One of the five resolutions reused cached bytes.
        Assert.Equal(4, source.Reads);
    }

    [Fact]
    public async Task OversizeSource_IsRefusedBeforeReadingItsBytes()
    {
        var source = new Source();
        await using var app = Start(services => services
            .AddNetjesImageSource("/media", "library", _ => source)
            .Configure<NetjesOptions>(options => options.Images.MaxSourceBytes = Png.Length - 1));

        using var response = await GetAsync(app, "/media/photo.png");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, source.Reads);
    }

    private static CacheTagTestApp Start(Action<IServiceCollection>? services = null, Action<IApplicationBuilder>? beforeOutputCache = null) =>
        new(["public/picture.png"], _ => { }, services, beforeOutputCache: beforeOutputCache);

    private static void WritePublicFile(CacheTagTestApp app) =>
        File.WriteAllBytes(Path.Combine(app.Services.GetRequiredService<NetjesContext>().PublicDirectory, "picture.png"), Png);

    private static string Url(string path) => $"/_netjes/image?url={Uri.EscapeDataString(path)}&w=640";

    private static Task<HttpResponseMessage> GetAsync(CacheTagTestApp app, string path, string query = "") =>
        app.Client.GetAsync(Url(path) + query, Ct);

    private sealed class Source : IImageSource
    {
        public List<string> Paths { get; } = [];
        public int Reads { get; private set; }
        public string Version { get; set; } = "1";
        public string[]? Tags { get; init; }
        public ImageCut? Cut { get; init; }
        public string? CachePartition { get; init; }
        public ImageSourceResult? Reply { get; set; }

        public ValueTask<ImageSourceResult> OpenAsync(PathString path, IServiceProvider services, CancellationToken cancellationToken)
        {
            Paths.Add(path.Value!);
            return ValueTask.FromResult(Reply ?? new ImageSourceResult.Found(Png.Length, (_, _) =>
            {
                Reads++;
                return ValueTask.FromResult<Stream?>(new MemoryStream(Png));
            }, Version, Cut, Tags) { CachePartition = CachePartition });
        }
    }

    private sealed class RecordingProcessor : IImageProcessor
    {
        public IReadOnlyList<string> OutputFormats => ["image/webp"];
        public List<ImageTransform> Transforms { get; } = [];

        public ValueTask<ProcessedImage> ProcessAsync(
            ImageSource source, ImageTransform transform, CancellationToken cancellationToken)
        {
            Transforms.Add(transform);
            return ValueTask.FromResult(new ProcessedImage(source.Content, source.ContentType));
        }
    }
}

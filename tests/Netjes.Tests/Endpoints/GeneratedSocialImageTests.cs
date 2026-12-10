using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Netjes.Export;
using Netjes.Rendering;
using Netjes.Sidecar;
using Netjes.Tests.Rendering;
using Netjes.TypeGen;

namespace Netjes.Tests.Endpoints;

public class GeneratedSocialImageTests
{
    [Fact]
    public async Task Generator_AnswersAtTheRouteAndAppearsInNavigationMetadata()
    {
        await using var app = await TestApp.StartAsync([], environment: "Production", prepareRoot: WriteBuild,
            sidecar: "generated-images-sidecar.mjs");

        using var response = await app.GetDocumentAsync("/posts/welcome/opengraph-image.png");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
        var bytes = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ImageHeaderTests.Png(320, 180), bytes);

        var payload = await app.GetDataJsonAsync("/posts/welcome");
        var image = payload["fileMetadata"]?[0]?["openGraph"];
        Assert.Equal("/posts/welcome/opengraph-image.png", (string?)image?["url"]);
        Assert.Equal("A share card", (string?)image?["alt"]);
        Assert.Equal(320, (int?)image?["width"]);
        Assert.Equal(180, (int?)image?["height"]);
        Assert.Equal("image/png", (string?)image?["type"]);
    }

    [Fact]
    public async Task ImageLoader_PassesRouteAndProps_AndItsTagsEvictTheOutput()
    {
        var calls = 0;
        var title = "The first title";
        PageResult<ImageProps> Loader(string slug, IPageCacheTags tags)
        {
            Interlocked.Increment(ref calls);
            tags.Add($"post:{slug}");
            return Page.Props(new ImageProps(title));
        }

        await using var app = new ImageApp(endpoints => endpoints
            .MapMetadataImageLoader("/posts/[slug]/opengraph-image", Loader)
            .CachePage(TimeSpan.FromMinutes(5)));
        using var client = app.CreateClient();
        const string url = "/posts/welcome/opengraph-image.png";

        using var first = await client.GetAsync(url, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.True(first.Headers.CacheControl?.Public);
        Assert.Equal(ImageHeaderTests.Png(320, 180).Concat("The first title"u8.ToArray()),
            await first.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));

        title = "The next title";
        using var cached = await client.GetAsync(url, TestContext.Current.CancellationToken);
        Assert.Equal(first.Headers.ETag, cached.Headers.ETag);
        Assert.Equal(1, calls);

        await app.Services.GetRequiredService<IPageCache>().RevalidateTagAsync("post:welcome", TestContext.Current.CancellationToken);
        using var updated = await client.GetAsync(url, TestContext.Current.CancellationToken);
        Assert.Equal(ImageHeaderTests.Png(320, 180).Concat("The next title"u8.ToArray()),
            await updated.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Startup_WithAGeneratorButNoPeers_NamesBothPackagesAndTheFile()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Netjes.slnx")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        var package = Path.Combine(root.FullName, "packages", "netjes");
        var plugin = new Uri(Path.Combine(package, "vite", "plugin.mjs")).AbsoluteUri;
        await using var app = await TestApp.StartAsync(
            ["app/page.tsx", "app/opengraph-image.tsx"],
            configure: options => options.ViteDevPort = 0,
            sidecar: Path.Combine(package, "sidecar", "server.mjs"),
            prepareRoot: path =>
            {
                File.WriteAllText(Path.Combine(path, "package.json"), "{\"type\":\"module\"}");
                File.WriteAllText(Path.Combine(path, "vite.config.mjs"),
                    $"import netjes from {JsonSerializer.Serialize(plugin)}; export default {{ plugins: netjes({{ tailwind: false }}) }};");
            });

        var error = Assert.IsType<ViteDevServerFailedException>(
            app.App.Services.GetRequiredService<PendingStartupFailure>().Exception);
        Assert.Contains("app/opengraph-image.tsx", error.Message);
        Assert.Contains("npm install satori @resvg/resvg-wasm", error.Message);
    }

    [Fact]
    public async Task CustomJsonOptions_ChangeOnlyThePropsSentToTheGenerator()
    {
        await using var app = new ImageApp(endpoints => endpoints
            .MapMetadataImageLoader("/posts/[slug]/opengraph-image", () => Page.Props(new ImageProps("An app's naming policy"))),
            services => services.Configure<JsonOptions>(options => options.SerializerOptions.PropertyNamingPolicy = null));
        using var client = app.CreateClient();
        using var response = await client.GetAsync("/posts/welcome/opengraph-image.png", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ImageHeaderTests.Png(320, 180).Concat("An app's naming policy"u8.ToArray()),
            await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CachedImage_CookiesAndCredentialsBypassTheSharedResponse()
    {
        var title = "Public tile";
        await using var app = new ImageApp(endpoints => endpoints
            .MapMetadataImageLoader("/posts/[slug]/opengraph-image", () => Page.Props(new ImageProps(title)))
            .CachePage(TimeSpan.FromMinutes(5)));
        using var client = app.CreateClient();
        const string url = "/posts/welcome/opengraph-image.png";

        using var first = await client.GetAsync(url, TestContext.Current.CancellationToken);
        Assert.True(first.Headers.CacheControl?.Public);
        title = "A visitor's tile";
        foreach (var header in new[] { "Cookie", "Authorization" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Add(header, header == "Cookie" ? "visitor=one" : "Bearer test");
            using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
            Assert.True(response.Headers.CacheControl?.Private);
            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.Equal(ImageHeaderTests.Png(320, 180).Concat("A visitor's tile"u8.ToArray()),
                await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        }

        using var last = await client.GetAsync(url, TestContext.Current.CancellationToken);
        Assert.Equal(first.Headers.ETag, last.Headers.ETag);
    }

    [Fact]
    public async Task Generator_UsesThePagesAuthorizationAndRefusesAlternativeSpellings()
    {
        await using var app = new ImageApp(endpoints => endpoints
            .MapPageLoader("/posts/[slug]", () => Page.Props())
            .RequireAuthorization());
        using var client = app.CreateClient();

        using var privateImage = await client.GetAsync("/posts/welcome/opengraph-image.png", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, privateImage.StatusCode);
        Assert.True(privateImage.Headers.CacheControl?.NoStore);

        foreach (var url in new[] { "/Posts/welcome/opengraph-image.png", "/posts/welcome/OpenGraph-image.png",
            "/posts/welcome/opengraph-image.png/", "/posts/welcome/opengraph-image.png?title=override" })
        {
            using var response = await client.GetAsync(url, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    [Fact]
    public async Task Export_WritesTheGeneratedImageAtTheConcreteUrl()
    {
        int? exitCode = null;
        await using var app = await TestApp.StartAsync([], environment: "Production", prepareRoot: WriteBuild,
            sidecar: "generated-images-sidecar.mjs",
            configure: options => options.Command = new NetjesCommandOptions { Name = "export", Output = "out" },
            map: app => app.MapPageLoader("/posts/[slug]", () => Page.Props()).StaticParams(_ => [new { slug = "welcome" }]),
            services: services =>
            {
                services.AddSingleton(new CommandExit(code => exitCode = code));
                services.AddSingleton(sp => new ExportClient(() => ((TestServer)sp.GetRequiredService<IServer>()).CreateClient()));
            });
        Assert.Equal(0, exitCode);
        var path = Path.Combine(app.Root, "out", "posts", "welcome", "opengraph-image.png");
        Assert.True(File.Exists(path));
        Assert.Equal(ImageHeaderTests.Png(320, 180), await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
    }

    private sealed record ImageProps(string Title);

    private sealed class ImageApp(Action<IEndpointRouteBuilder> map, Action<IServiceCollection>? customize = null) : WebApplicationFactory<ImageApp>
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("netjes-image-test-");

        protected override void ConfigureWebHost(IWebHostBuilder builder) =>
            builder.UseContentRoot(_root.FullName).UseEnvironment("Production");

        protected override IHostBuilder CreateHostBuilder()
        {
            WriteBuild(_root.FullName);
            return Host.CreateDefaultBuilder().ConfigureWebHostDefaults(web => web
                .ConfigureServices(services =>
                {
                    services.AddNetjes(options => options.SidecarScript =
                        Path.Combine(AppContext.BaseDirectory, "Sidecar", "generated-images-sidecar.mjs"));
                    services.AddOutputCache();
                    services.AddAuthorization();
                    customize?.Invoke(services);
                })
                .Configure(app =>
                {
                    app.UseNetjes();
                    app.UseAuthorization();
                    app.UseAntiforgery();
                    app.UseOutputCache();
                    app.UseEndpoints(endpoints =>
                    {
                        map(endpoints);
                        endpoints.MapPages();
                    });
                }));
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            _root.Delete(recursive: true);
        }
    }

    private static void WriteBuild(string root)
    {
        TestPagePackage.WriteBuild(root, ["app/posts/[slug]/page.tsx"], []);
        var server = Path.Combine(root, "dist", "server");
        Directory.CreateDirectory(server);
        File.WriteAllText(Path.Combine(server, "metadata-images.json"),
            JsonSerializer.Serialize(new { version = "test-build", files = new[] { "posts/[slug]/opengraph-image.tsx" } }));
    }
}

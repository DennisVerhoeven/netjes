using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Netjes.Export;
using Netjes.Rendering;
using Netjes.TypeGen;
using Netjes.Tests.Rendering;

namespace Netjes.Tests.Endpoints;

public class SocialImageFilesTests
{
    [Fact]
    public async Task RootImage_IsServedAndIncludedInThePagePayload()
    {
        var image = ImageHeaderTests.Png(1200, 630);
        await using var app = await TestApp.StartAsync(["app/page.tsx"], prepareRoot: root =>
        {
            File.WriteAllBytes(Path.Combine(root, "app", "opengraph-image.png"), image);
            File.WriteAllText(Path.Combine(root, "app", "opengraph-image.alt.txt"), "A landscape");
        });

        var response = await app.GetDocumentAsync("/");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var file = Assert.Single(Assert.IsType<System.Text.Json.Nodes.JsonArray>(app.Renderer.LastPayload["fileMetadata"]));
        Assert.Contains("/opengraph-image.png", (string?)file!["openGraph"]!["url"]);
        Assert.Equal("A landscape", (string?)file["openGraph"]!["alt"]);
        Assert.Equal(1200, (int?)file["openGraph"]!["width"]);
        Assert.Equal(630, (int?)file["openGraph"]!["height"]);
        Assert.Equal("image/png", (string?)file["openGraph"]!["type"]);

        var imageResponse = await app.GetDocumentAsync("/opengraph-image.png");
        Assert.Equal(HttpStatusCode.OK, imageResponse.StatusCode);
        Assert.Equal(image, await imageResponse.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DynamicGroup_NavigationInheritsFilesByFolderAndServesOnlyTheirPublicUrls()
    {
        const string page = "app/(news)/blog/[slug]/page.tsx";
        await using var app = await TestApp.StartAsync(
            [page, "app/blog/latest/page.tsx", "app/(news)/blog/[slug]/@panel/default.tsx"],
            pathBase: "/docs",
            kestrel: true,
            prepareRoot: root =>
            {
                WriteImage(root, "app/opengraph-image.png");
                WriteImage(root, "app/(news)/blog/[slug]/opengraph-image.png");
                WriteImage(root, "app/(news)/blog/[slug]/@panel/twitter-image.png");
                File.WriteAllText(Path.Combine(root, "app", "(news)", "blog", "[slug]", "opengraph-image.alt.txt"), "  A café\n");
            });

        Assert.Contains(app.Logs, log => log.Message.Contains("@panel/twitter-image.png", StringComparison.Ordinal)
            && log.Message.Contains("parallel route", StringComparison.Ordinal));
        var payload = await app.GetDataJsonAsync("/docs/blog/caf%C3%A9");
        var files = Assert.IsType<System.Text.Json.Nodes.JsonArray>(payload["fileMetadata"]);
        Assert.Equal(["app", "app/(news)/blog/[slug]"], files.Select(f => (string?)f!["segment"]));
        Assert.DoesNotContain(files, f => f!["twitter"] is not null);
        var nested = files[1]!["openGraph"]!;
        Assert.Equal("A café", (string?)nested["alt"]);
        var url = Assert.IsType<string>((string?)nested["url"]);
        Assert.StartsWith("/docs/blog/caf%C3%A9/opengraph-image-", url);
        using var image = await app.GetDocumentAsync(url);
        Assert.Equal(HttpStatusCode.OK, image.StatusCode);
        Assert.Equal("image/png", image.Content.Headers.ContentType?.MediaType);
        Assert.Contains("nosniff", image.Headers.GetValues("X-Content-Type-Options"));

        foreach (var other in new[]
        {
            url.Replace("/blog/", "/BLOG/", StringComparison.Ordinal),
            url.Replace("opengraph", "%6Fpengraph", StringComparison.Ordinal),
            url.Replace(".png", ".png/", StringComparison.Ordinal),
            url.Replace("/blog/", "/blog/../blog/", StringComparison.Ordinal),
            url.Replace("/blog/", "/%62log/", StringComparison.Ordinal),
            "/docs/(news)/blog/%5Bslug%5D/opengraph-image.png",
            "/docs/blog/caf%C3%A9/opengraph-image.alt.txt",
            "/docs/blog/caf%C3%A9/twitter-image.png",
        })
        {
            var target = new Uri(app.Client.BaseAddress!.GetLeftPart(UriPartial.Authority) + other,
                new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true });
            using var refused = await app.Client.GetAsync(target, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        }

        Assert.Single(Assert.IsType<System.Text.Json.Nodes.JsonArray>((await app.GetDataJsonAsync("/docs/blog/latest"))["fileMetadata"]));
    }

    [Fact]
    public async Task NestedGif_IsInheritedWithoutALayout_AndReportsItsOwnDimensions()
    {
        await using var app = await TestApp.StartAsync(["app/blog/posts/page.tsx"], prepareRoot: root =>
            File.WriteAllBytes(Path.Combine(root, "app", "blog", "twitter-image.gif"),
                [.. "GIF89a"u8, 176, 4, 118, 2, 0, 0, 0]));

        var payload = await app.GetDataJsonAsync("/blog/posts");
        var entry = Assert.Single(Assert.IsType<System.Text.Json.Nodes.JsonArray>(payload["fileMetadata"]));
        Assert.Equal("app/blog", (string?)entry!["segment"]);
        Assert.Null(entry["openGraph"]);
        var twitter = entry["twitter"]!;
        Assert.Equal(1200, (int?)twitter["width"]);
        Assert.Equal(630, (int?)twitter["height"]);
        Assert.Equal("image/gif", (string?)twitter["type"]);
        using var request = new HttpRequestMessage(HttpMethod.Head, (string?)twitter["url"]);
        using var image = await app.Client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, image.StatusCode);
        Assert.Equal("image/gif", image.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task MountedPage_InheritsTheAppImageAtItsMount_NotThePackagesOwnFile()
    {
        await using var app = await TestApp.StartAsync(
            ["app/(site)/layout.tsx"],
            map: app => app.MapPagePackage(TestPagePackage.Descriptor, "/(site)/help"),
            prepareRoot: root =>
            {
                var package = TestPagePackage.Install(root, ["page.tsx", "topics/page.tsx"]);
                WriteImage(package, "app/twitter-image.png");
                WriteImage(root, "app/(site)/help/opengraph-image.png");
            });

        var payload = await app.GetDataJsonAsync("/help/topics");
        var entry = Assert.Single(Assert.IsType<System.Text.Json.Nodes.JsonArray>(payload["fileMetadata"]));
        Assert.Equal("app/(site)/help", (string?)entry!["segment"]);
        Assert.Null(entry["twitter"]);
        var url = Assert.IsType<string>((string?)entry["openGraph"]!["url"]);
        using var image = await app.GetDocumentAsync(url);
        Assert.Equal(HttpStatusCode.OK, image.StatusCode);
        Assert.Equal("image/png", image.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Production_ServesTheListedFileAtItsRouteButNotAtItsBuildPath()
    {
        await using var app = await TestApp.StartAsync([], environment: "Production", prepareRoot: WriteBuild);
        using var page = await app.GetDocumentAsync("/blog/hello");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var url = Assert.IsType<string>((string?)app.Renderer.LastPayload["fileMetadata"]?[0]?["openGraph"]?["url"]);
        using var response = await app.GetDocumentAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
        using var source = await app.GetDocumentAsync("/(news)/blog/%5Bslug%5D/opengraph-image.png");
        using var alt = await app.GetDocumentAsync("/(news)/blog/%5Bslug%5D/opengraph-image.alt.txt");
        Assert.Equal(HttpStatusCode.NotFound, source.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, alt.StatusCode);
        Assert.Null(app.Renderer.LastPayload["fileMetadata"]![0]!["twitter"]);
        using var unlisted = await app.GetDocumentAsync("/twitter-image.png");
        Assert.Equal(HttpStatusCode.OK, unlisted.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Export_WritesTheConcreteImageOrFailsWhenTheImageDoesNotAnswer(bool blockImage)
    {
        int? exitCode = null;
        await using var app = await TestApp.StartAsync(
            [],
            environment: "Production",
            prepareRoot: WriteBuild,
            configure: options => options.Command = new NetjesCommandOptions { Name = "export", Output = "out" },
            map: app => app.MapPageLoader("/blog/[slug]", () => Page.Props()).StaticParams(_ => [new { slug = "hello" }]),
            beforeNetjes: app => app.Use(async (http, next) =>
            {
                if (blockImage && http.Request.Path.Value!.EndsWith(".png", StringComparison.Ordinal))
                {
                    http.Response.StatusCode = 404;
                    return;
                }

                await next(http);
            }),
            services: services =>
            {
                services.AddSingleton(new CommandExit(code => exitCode = code));
                services.AddSingleton(sp => new ExportClient(() => ((TestServer)sp.GetRequiredService<IServer>()).CreateClient()));
            });

        Assert.Equal(blockImage ? 1 : 0, exitCode);
        var payload = app.Renderer.Payloads.Select(p => System.Text.Json.Nodes.JsonNode.Parse(p)!)
            .First(p => (string?)p["url"] == "/blog/hello");
        var url = Assert.IsType<string>((string?)payload["fileMetadata"]?[0]?["openGraph"]?["url"]);
        var output = Path.Combine(app.Root, "out");
        var target = Path.Combine(output, url.Split('?')[0].TrimStart('/'));
        if (blockImage)
        {
            Assert.False(File.Exists(target));
        }
        else
        {
            Assert.Equal(ImageHeaderTests.Png(1200, 630), await File.ReadAllBytesAsync(target, TestContext.Current.CancellationToken));
        }

        Assert.False(Directory.Exists(Path.Combine(output, "(news)")));
    }

    private static void WriteBuild(string root)
    {
        const string folder = "(news)/blog/[slug]";
        const string file = folder + "/opengraph-image.png";
        var dist = Path.Combine(root, "dist", "client");
        Directory.CreateDirectory(Path.Combine(dist, ".vite"));
        File.WriteAllText(Path.Combine(dist, ".vite", "manifest.json"),
            $$"""
            {
              "../../packages/netjes/dist/client-entry.js": { "file": "assets/client-entry.js", "isEntry": true },
              "app/{{folder}}/page.tsx": { "file": "assets/page.js", "src": "app/{{folder}}/page.tsx", "isDynamicEntry": true }
            }
            """);
        File.WriteAllText(Path.Combine(dist, ".vite", "metadata-files.json"), JsonSerializer.Serialize(new
        {
            files = new[] { file, folder + "/opengraph-image.alt.txt" },
        }));
        WriteImage(dist, file);
        WriteImage(dist, "twitter-image.png");
        File.WriteAllText(Path.Combine(dist, folder, "opengraph-image.alt.txt"), "An image");
    }

    private static void WriteImage(string root, string file)
    {
        var path = Path.Combine(root, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, ImageHeaderTests.Png(1200, 630));
    }
}

using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Rewrite;
using Netjes.Tests.Rendering;

namespace Netjes.Tests.Endpoints;

/// <summary>
/// Metadata files at the root of <c>app/</c> (<c>favicon.ico</c>, <c>icon*</c>, <c>apple-icon*</c> and the web app
/// manifest): served at the site root and linked from every document. Nothing else in <c>app/</c> is served.
/// </summary>
public class MetadataFilesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Svg = "<svg xmlns=\"http://www.w3.org/2000/svg\"><title>icon-marker</title></svg>";
    private const string WebManifest = """{ "name": "manifest-marker" }""";

    private static readonly byte[] Icon1 = ImageHeaderTests.Png(32, 32);
    private static readonly byte[] AppleIcon = ImageHeaderTests.Png(180, 180);
    private static readonly byte[] Favicon = ImageHeaderTests.Ico((16, 16), (32, 32));

    private static readonly string[] Pages = ["app/page.tsx", "app/layout.tsx", "app/about/page.tsx"];

    /// <summary>An app whose app/ holds every kind of metadata file, a nested icon, and files that must never be served.</summary>
    private static void WriteMetadataFiles(string root)
    {
        var app = Path.Combine(root, "app");
        File.WriteAllText(Path.Combine(app, "icon.svg"), Svg);
        File.WriteAllBytes(Path.Combine(app, "icon1.png"), Icon1);
        File.WriteAllBytes(Path.Combine(app, "apple-icon.png"), AppleIcon);
        File.WriteAllBytes(Path.Combine(app, "favicon.ico"), Favicon);
        File.WriteAllText(Path.Combine(app, "manifest.webmanifest"), WebManifest);
        File.WriteAllText(Path.Combine(app, "secret.json"), """{ "secret": "secret-marker" }""");
        // Colocated code and styles, of types a plain static file server would serve.
        File.WriteAllText(Path.Combine(app, "globals.css"), "/* secret-marker */");
        File.WriteAllText(Path.Combine(app, "util.js"), "export const secret = 'secret-marker';");
        File.WriteAllText(Path.Combine(app, "about", "icon.svg"), Svg);
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes))[..16];

    private static string Hash(string text) => Hash(System.Text.Encoding.UTF8.GetBytes(text));

    private static Task<TestApp> StartDevelopmentAsync(string? pathBase = null, Action<string>? prepareRoot = null) =>
        TestApp.StartAsync(Pages, prepareRoot: prepareRoot ?? WriteMetadataFiles, pathBase: pathBase);

    /// <summary>The head the document payload carries: each link as rel, href, type and sizes.</summary>
    private static async Task<(List<string> Icons, string? Manifest)> HeadOfAsync(TestApp app, string url = "/")
    {
        var response = await app.GetDocumentAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var head = app.Renderer.LastPayload["document"]!["head"];
        if (head is null)
        {
            return ([], null);
        }

        var icons = (head["icons"]?.AsArray() ?? []).Select(icon =>
            $"{(string?)icon!["rel"]} {(string?)icon["href"]} {(string?)icon["type"] ?? "-"} {(string?)icon["sizes"] ?? "-"}").ToList();
        return (icons, (string?)head["manifest"]);
    }

    [Theory]
    [InlineData("/icon.svg", "image/svg+xml")]
    [InlineData("/icon1.png", "image/png")]
    [InlineData("/apple-icon.png", "image/png")]
    [InlineData("/favicon.ico", "image/x-icon")]
    [InlineData("/manifest.webmanifest", "application/manifest+json")]
    [InlineData("/icon2.jpg", "image/jpeg")]
    [InlineData("/apple-icon1.jpeg", "image/jpeg")]
    [InlineData("/icon3.ico", "image/x-icon")]
    public async Task Development_ServesEachRootMetadataFile_WithItsContentType(string url, string contentType)
    {
        await using var app = await StartDevelopmentAsync(prepareRoot: root =>
        {
            WriteMetadataFiles(root);
            File.WriteAllBytes(Path.Combine(root, "app", "icon2.jpg"), ImageHeaderTests.Jpeg(0xC0, 64, 64));
            File.WriteAllBytes(Path.Combine(root, "app", "apple-icon1.jpeg"), ImageHeaderTests.Jpeg(0xC2, 120, 120));
            File.WriteAllBytes(Path.Combine(root, "app", "icon3.ico"), Favicon);
        });

        var response = await app.GetDocumentAsync(url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(contentType, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(app.Root, "app", url.TrimStart('/')), Ct), await response.Content.ReadAsByteArrayAsync(Ct));
    }

    [Fact]
    public async Task Development_ServesAManifestJson_AsJson()
    {
        await using var app = await StartDevelopmentAsync(prepareRoot: root => File.WriteAllText(Path.Combine(root, "app", "manifest.json"), WebManifest));

        var response = await app.GetDocumentAsync("/manifest.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
    }

    /// <summary>
    /// On Kestrel, which keeps the request target as sent: every other spelling of a metadata file, and every other file
    /// in app/, is not served. Kestrel itself refuses a null character in the path.
    /// </summary>
    [Theory]
    [InlineData("/page.tsx", HttpStatusCode.NotFound)]
    [InlineData("/layout.tsx", HttpStatusCode.NotFound)]
    [InlineData("/secret.json", HttpStatusCode.NotFound)]
    [InlineData("/globals.css", HttpStatusCode.NotFound)]
    [InlineData("/util.js", HttpStatusCode.NotFound)]
    [InlineData("/ICON.SVG", HttpStatusCode.NotFound)]
    [InlineData("/Icon.svg", HttpStatusCode.NotFound)]
    [InlineData("/icon.svg/", HttpStatusCode.NotFound)]
    [InlineData("/icon.svg.", HttpStatusCode.NotFound)]
    [InlineData("/%69con.svg", HttpStatusCode.NotFound)]
    [InlineData("/icon%2esvg", HttpStatusCode.NotFound)]
    [InlineData("/icon%2Esvg", HttpStatusCode.NotFound)]
    [InlineData("/icon.svg%00", HttpStatusCode.BadRequest)]
    [InlineData("/icon.svg%20", HttpStatusCode.NotFound)]
    [InlineData("/..%2Fapp%2Flayout.tsx", HttpStatusCode.NotFound)]
    [InlineData("/%2E%2E/app/layout.tsx", HttpStatusCode.NotFound)]
    [InlineData("/app/layout.tsx", HttpStatusCode.NotFound)]
    [InlineData("/about/icon.svg", HttpStatusCode.NotFound)]
    [InlineData("/about/page.tsx", HttpStatusCode.NotFound)]
    [InlineData("/about%2Ficon.svg", HttpStatusCode.NotFound)]
    [InlineData("/icon.svg%5C..%5Clayout.tsx", HttpStatusCode.NotFound)]
    [InlineData("/%5Clayout.tsx", HttpStatusCode.NotFound)]
    // Spellings the server normalizes to an allowed name: only the name as written is served.
    [InlineData("/x/../icon.svg", HttpStatusCode.NotFound)]
    [InlineData("/about/%2E%2E/icon.svg", HttpStatusCode.NotFound)]
    [InlineData("/./icon.svg", HttpStatusCode.NotFound)]
    public async Task Development_ServesNothingElseFromApp(string url, HttpStatusCode status)
    {
        await using var app = await TestApp.StartAsync(Pages, prepareRoot: WriteMetadataFiles, kestrel: true);
        // As sent: System.Uri would otherwise decode %69 to i and %2e to a dot before the request leaves.
        var target = new Uri(app.Client.BaseAddress!.GetLeftPart(UriPartial.Authority) + url, new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true });

        var response = await app.Client.GetAsync(target, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(status, response.StatusCode);
        Assert.DoesNotContain("icon-marker", body);
        Assert.DoesNotContain("secret-marker", body);
        Assert.DoesNotContain("export default function", body);
        Assert.NotEqual("image/svg+xml", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Development_OnKestrel_ServesTheFileAsWritten()
    {
        await using var app = await TestApp.StartAsync(Pages, prepareRoot: WriteMetadataFiles, kestrel: true);

        var response = await app.GetDocumentAsync("/icon.svg");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("icon-marker", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Development_TheHeadLinksEachFile_WithItsHashTypeAndSizes()
    {
        await using var app = await StartDevelopmentAsync();

        var (icons, manifest) = await HeadOfAsync(app);

        Assert.Equal(
        [
            "icon /favicon.ico - any",
            $"icon /icon.svg?{Hash(Svg)} image/svg+xml any",
            $"icon /icon1.png?{Hash(Icon1)} image/png 32x32",
            $"apple-touch-icon /apple-icon.png?{Hash(AppleIcon)} image/png 180x180",
        ], icons);
        Assert.Equal("/manifest.webmanifest", manifest);
    }

    [Fact]
    public async Task Development_UnderABasePath_TheHeadLinksCarryIt_AndTheFilesAreServedThere()
    {
        await using var app = await StartDevelopmentAsync(pathBase: "/base");

        var (icons, manifest) = await HeadOfAsync(app, "/base/");
        var served = await app.GetDocumentAsync($"/base/icon.svg?{Hash(Svg)}");

        Assert.Contains($"icon /base/icon.svg?{Hash(Svg)} image/svg+xml any", icons);
        Assert.Contains("icon /base/favicon.ico - any", icons);
        Assert.Equal("/base/manifest.webmanifest", manifest);
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
    }

    [Fact]
    public async Task Development_UnderABasePathThatIsEncoded_ServesTheFile_AndLinksItEncoded()
    {
        await using var app = await TestApp.StartAsync(Pages, prepareRoot: WriteMetadataFiles, pathBase: "/café", kestrel: true);
        var root = app.Client.BaseAddress!.GetLeftPart(UriPartial.Authority);

        var page = await app.Client.GetAsync(new Uri(root + "/caf%C3%A9/"), Ct);
        var icon = await app.Client.GetAsync(new Uri(root + "/caf%C3%A9/icon.svg"), Ct);
        var spelled = await app.Client.GetAsync(
            new Uri(root + "/caf%C3%A9/%69con.svg", new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true }), Ct);

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("/caf%C3%A9/manifest.webmanifest", (string?)app.Renderer.LastPayload["document"]!["head"]!["manifest"]);
        Assert.Equal(HttpStatusCode.OK, icon.StatusCode);
        Assert.Contains("icon-marker", await icon.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.NotFound, spelled.StatusCode);
    }

    [Theory]
    [InlineData("/x/../caf%C3%A9/icon.svg")]
    [InlineData("/caf%C3%A9/x/../icon.svg")]
    [InlineData("/caf%C3%A9/./icon.svg")]
    public async Task Development_UnderABasePath_ASpellingThatIsNormalizedToAFile_IsNotServed(string url)
    {
        await using var app = await TestApp.StartAsync(Pages, prepareRoot: WriteMetadataFiles, pathBase: "/café", kestrel: true);
        var root = app.Client.BaseAddress!.GetLeftPart(UriPartial.Authority);

        var response = await app.Client.GetAsync(new Uri(root + url, new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true }), Ct);

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("icon-marker", await response.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>A link in app/ to a file elsewhere, or null where the file system does not let the test make one.</summary>
    private static bool TryLink(string link, string target)
    {
        try
        {
            File.CreateSymbolicLink(link, target);
            return true;
        }
        // Windows without the right to make links (ERROR_PRIVILEGE_NOT_HELD); any other failure is the test's.
        catch (Exception ex) when (OperatingSystem.IsWindows()
            && (ex is UnauthorizedAccessException || (ex is IOException && ex.HResult == unchecked((int)0x80070522))))
        {
            return false;
        }
    }

    [Fact]
    public async Task Development_AnIconThatIsALink_IsLinked_WithTheHashOfWhatItLeadsTo()
    {
        var linked = false;
        await using var app = await StartDevelopmentAsync(prepareRoot: root =>
        {
            Directory.CreateDirectory(Path.Combine(root, "shared"));
            File.WriteAllText(Path.Combine(root, "shared", "icon.svg"), Svg);
            linked = TryLink(Path.Combine(root, "app", "icon.svg"), Path.Combine(root, "shared", "icon.svg"));
        });
        Assert.SkipUnless(linked, "This file system does not let the test make a link.");

        var (before, _) = await HeadOfAsync(app);
        const string edited = "<svg xmlns=\"http://www.w3.org/2000/svg\"><title>edited target</title></svg>";
        var target = Path.Combine(app.Root, "shared", "icon.svg");
        await File.WriteAllTextAsync(target, edited, Ct);
        File.SetLastWriteTimeUtc(target, DateTime.UtcNow.AddMinutes(1));
        var (after, _) = await HeadOfAsync(app);

        Assert.Equal([$"icon /icon.svg?{Hash(Svg)} image/svg+xml any"], before);
        Assert.Equal([$"icon /icon.svg?{Hash(edited)} image/svg+xml any"], after);
    }

    [Fact]
    public async Task Development_AnIconThatIsAChainOfLinks_IsLinked_WithTheHashOfTheFileAtItsEnd()
    {
        var linked = false;
        await using var app = await StartDevelopmentAsync(prepareRoot: root =>
        {
            Directory.CreateDirectory(Path.Combine(root, "shared"));
            File.WriteAllText(Path.Combine(root, "shared", "icon.svg"), Svg);
            linked = TryLink(Path.Combine(root, "shared", "current.svg"), Path.Combine(root, "shared", "icon.svg"))
                && TryLink(Path.Combine(root, "app", "icon.svg"), Path.Combine(root, "shared", "current.svg"));
        });
        Assert.SkipUnless(linked, "This file system does not let the test make a link.");

        await HeadOfAsync(app);
        const string edited = "<svg xmlns=\"http://www.w3.org/2000/svg\"><title>end of the chain</title></svg>";
        var target = Path.Combine(app.Root, "shared", "icon.svg");
        await File.WriteAllTextAsync(target, edited, Ct);
        File.SetLastWriteTimeUtc(target, DateTime.UtcNow.AddMinutes(1));
        var (after, _) = await HeadOfAsync(app);

        Assert.Equal([$"icon /icon.svg?{Hash(edited)} image/svg+xml any"], after);
    }

    [Fact]
    public async Task Development_ALinkThatGoesRoundInACircle_IsNoMetadataFile()
    {
        var linked = false;
        await using var app = await StartDevelopmentAsync(prepareRoot: root =>
        {
            linked = TryLink(Path.Combine(root, "app", "icon.svg"), Path.Combine(root, "loop.svg"))
                && TryLink(Path.Combine(root, "loop.svg"), Path.Combine(root, "app", "icon.svg"));
        });
        Assert.SkipUnless(linked, "This file system does not let the test make a link.");

        await app.GetDocumentAsync("/");

        Assert.Null(app.Renderer.LastPayload["document"]!["head"]);
    }

    [Theory]
    [InlineData("/icon.svg", HttpStatusCode.OK)]
    [InlineData("/x/../icon.svg", HttpStatusCode.NotFound)]
    [InlineData("/%69con.svg", HttpStatusCode.NotFound)]
    [InlineData("/./icon.svg", HttpStatusCode.NotFound)]
    public async Task Development_AnAbsoluteFormRequest_IsServedOnlyAsWritten(string path, HttpStatusCode status)
    {
        await using var app = await TestApp.StartAsync(Pages, prepareRoot: WriteMetadataFiles, kestrel: true);
        var address = app.Client.BaseAddress!;

        // As a proxy sends it: the request line holds the whole URL. HttpClient sends that form only through a proxy.
        using var tcp = new System.Net.Sockets.TcpClient();
        await tcp.ConnectAsync(address.Host, address.Port, Ct);
        await using var stream = tcp.GetStream();
        var request = $"GET http://{address.Authority}{path} HTTP/1.1\r\nHost: {address.Authority}\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(request), Ct);
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
        var answer = await reader.ReadToEndAsync(Ct);

        Assert.StartsWith($"HTTP/1.1 {(int)status} ", answer);
        Assert.Equal(status == HttpStatusCode.OK, answer.Contains("icon-marker", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Development_UnderABasePathAProxyTookOff_ServesTheFile()
    {
        // A proxy forwards /proxy/icon.svg as /icon.svg and says where it was; the app puts the base path back.
        await using var app = await TestApp.StartAsync(Pages, prepareRoot: WriteMetadataFiles, kestrel: true, beforeNetjes: a => a.Use((Microsoft.AspNetCore.Http.HttpContext http, Microsoft.AspNetCore.Http.RequestDelegate next) =>
        {
            if (http.Request.Headers["X-Forwarded-Prefix"] is [{ } prefix])
            {
                http.Request.PathBase = new Microsoft.AspNetCore.Http.PathString(prefix);
            }

            return next(http);
        }));
        using var request = new HttpRequestMessage(HttpMethod.Get, "/icon.svg");
        request.Headers.Add("X-Forwarded-Prefix", "/proxy");

        var response = await app.Client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Development_ARewriteThatDropsAFolder_DoesNotServeTheFile()
    {
        // /static/icon.svg is rewritten to /icon.svg: the target as sent ends with the name, but /static is no base path.
        await using var app = await TestApp.StartAsync(Pages, prepareRoot: WriteMetadataFiles, kestrel: true,
            beforeNetjes: a => a.UseRewriter(new RewriteOptions().AddRewrite("^static/(.*)", "$1", skipRemainingRules: true)));

        var response = await app.Client.GetAsync("/static/icon.svg", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Development_UnderABasePathWithAnEncodedSlash_ServesTheFile()
    {
        await using var app = await TestApp.StartAsync(Pages, prepareRoot: WriteMetadataFiles, pathBase: "/a%2Fb", kestrel: true);
        var root = app.Client.BaseAddress!.GetLeftPart(UriPartial.Authority);

        var response = await app.Client.GetAsync(new Uri(root + "/a%2Fb/icon.svg", new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true }), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Development_ALinkThatLeadsNowhere_IsNoMetadataFile_AndNoConflictWithPublic()
    {
        var linked = false;
        await using var app = await StartDevelopmentAsync(prepareRoot: root =>
        {
            linked = TryLink(Path.Combine(root, "app", "manifest.json"), Path.Combine(root, "missing.json"));
            Directory.CreateDirectory(Path.Combine(root, "public"));
            File.WriteAllText(Path.Combine(root, "public", "manifest.json"), WebManifest);
        });
        Assert.SkipUnless(linked, "This file system does not let the test make a link.");

        await app.GetDocumentAsync("/");

        Assert.Null(app.Renderer.LastPayload["document"]!["head"]);
    }

    [Fact]
    public async Task Development_UnderABasePathWithAHash_LinksTheFilesWithItEncoded()
    {
        await using var app = await StartDevelopmentAsync(pathBase: "/a#b");

        var (icons, manifest) = await HeadOfAsync(app, "/a%23b/");

        Assert.Equal("/a%23b/manifest.webmanifest", manifest);
        Assert.Contains($"icon /a%23b/icon.svg?{Hash(Svg)} image/svg+xml any", icons);
    }

    [Fact]
    public async Task Development_AFileAddedAfterTheStart_IsLinkedAndServed()
    {
        await using var app = await StartDevelopmentAsync(prepareRoot: _ => { });

        await File.WriteAllTextAsync(Path.Combine(app.Root, "app", "icon.svg"), Svg, Ct);
        var (icons, _) = await HeadOfAsync(app);
        var served = await app.GetDocumentAsync("/icon.svg");

        Assert.Equal([$"icon /icon.svg?{Hash(Svg)} image/svg+xml any"], icons);
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
        Assert.Equal("image/svg+xml", served.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Development_AnEditedFile_GetsANewHash()
    {
        await using var app = await StartDevelopmentAsync();
        await HeadOfAsync(app);

        const string edited = "<svg xmlns=\"http://www.w3.org/2000/svg\"><title>edited</title><rect/></svg>";
        var path = Path.Combine(app.Root, "app", "icon.svg");
        await File.WriteAllTextAsync(path, edited, Ct);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        var (icons, _) = await HeadOfAsync(app);

        Assert.Contains($"icon /icon.svg?{Hash(edited)} image/svg+xml any", icons);
    }

    [Fact]
    public async Task Development_WithoutMetadataFiles_TheDocumentHasNoHead()
    {
        await using var app = await StartDevelopmentAsync(prepareRoot: _ => { });

        await app.GetDocumentAsync("/");

        Assert.Null(app.Renderer.LastPayload["document"]!["head"]);
    }

    [Fact]
    public async Task Development_TheSameFileInPublicAndApp_StopsTheStart_NamingBoth()
    {
        var ex = await Assert.ThrowsAsync<NetjesStartupException>(() => StartDevelopmentAsync(prepareRoot: root =>
        {
            WriteMetadataFiles(root);
            Directory.CreateDirectory(Path.Combine(root, "public"));
            File.WriteAllText(Path.Combine(root, "public", "icon.svg"), Svg);
        }));

        Assert.Contains(Path.Combine("public", "icon.svg"), ex.Message);
        Assert.Contains(Path.Combine("app", "icon.svg"), ex.Message);
    }

    [Fact]
    public async Task Development_APublicManifestJson_WithNoManifestInApp_GetsNoLink()
    {
        await using var app = await StartDevelopmentAsync(prepareRoot: root =>
        {
            Directory.CreateDirectory(Path.Combine(root, "public"));
            File.WriteAllText(Path.Combine(root, "public", "manifest.json"), WebManifest);
            File.WriteAllText(Path.Combine(root, "public", "icon.svg"), Svg);
        });

        await app.GetDocumentAsync("/");

        Assert.Null(app.Renderer.LastPayload["document"]!["head"]);
    }

    private const string Manifest = """
        {
          "node_modules/netjes/dist/client-entry.js": { "file": "assets/client-entry-AAA.js", "src": "node_modules/netjes/dist/client-entry.js", "isEntry": true },
          "app/page.tsx": { "file": "assets/index-CCC.js", "src": "app/page.tsx", "isDynamicEntry": true }
        }
        """;

    /// <summary>
    /// What <c>npm run build</c> leaves: the plugin copied the root metadata files from app/ into dist/client and listed
    /// them, and Vite copied public/, which holds a manifest.json and an apple icon of its own.
    /// </summary>
    private static void WriteProductionBuild(string root)
    {
        var client = Path.Combine(root, "dist", "client");
        Directory.CreateDirectory(Path.Combine(client, ".vite"));
        File.WriteAllText(Path.Combine(client, ".vite", "manifest.json"), Manifest);
        File.WriteAllText(Path.Combine(client, ".vite", "metadata-files.json"), """{ "files": ["icon.svg", "favicon.ico", "manifest.webmanifest"] }""");
        File.WriteAllText(Path.Combine(client, "icon.svg"), Svg);
        File.WriteAllBytes(Path.Combine(client, "favicon.ico"), Favicon);
        File.WriteAllText(Path.Combine(client, "manifest.webmanifest"), WebManifest);
        // From public/: never linked.
        File.WriteAllText(Path.Combine(client, "manifest.json"), WebManifest);
        File.WriteAllBytes(Path.Combine(client, "apple-icon.png"), AppleIcon);
    }

    [Fact]
    public async Task Production_LinksTheFilesThePluginListed_FromTheClientBuild()
    {
        await using var app = await TestApp.StartAsync([], environment: "Production", prepareRoot: WriteProductionBuild);

        var (icons, manifest) = await HeadOfAsync(app);

        Assert.Equal(["icon /favicon.ico - any", $"icon /icon.svg?{Hash(Svg)} image/svg+xml any"], icons);
        Assert.Equal("/manifest.webmanifest", manifest);
    }

    [Theory]
    [InlineData("/icon.svg", "image/svg+xml")]
    [InlineData("/manifest.webmanifest", "application/manifest+json")]
    [InlineData("/favicon.ico", "image/x-icon")]
    [InlineData("/icon1.png", "image/png")]
    [InlineData("/icon2.jpg", "image/jpeg")]
    [InlineData("/apple-icon1.jpeg", "image/jpeg")]
    [InlineData("/manifest.json", "application/json")]
    public async Task Production_ServesTheBuiltFiles_WithTheirContentTypes(string url, string contentType)
    {
        await using var app = await TestApp.StartAsync([], environment: "Production", prepareRoot: root =>
        {
            WriteProductionBuild(root);
            var client = Path.Combine(root, "dist", "client");
            File.WriteAllBytes(Path.Combine(client, "icon1.png"), Icon1);
            File.WriteAllBytes(Path.Combine(client, "icon2.jpg"), ImageHeaderTests.Jpeg(0xC0, 64, 64));
            File.WriteAllBytes(Path.Combine(client, "apple-icon1.jpeg"), ImageHeaderTests.Jpeg(0xC2, 120, 120));
        });

        var response = await app.GetDocumentAsync(url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(contentType, response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Production_APublicManifestJson_WithNoManifestInApp_GetsNoLink()
    {
        await using var app = await TestApp.StartAsync([], environment: "Production", prepareRoot: root =>
        {
            WriteProductionBuild(root);
            File.WriteAllText(Path.Combine(root, "dist", "client", ".vite", "metadata-files.json"), """{ "files": ["icon.svg"] }""");
        });

        var (icons, manifest) = await HeadOfAsync(app);

        Assert.Null(manifest);
        Assert.DoesNotContain(icons, icon => icon.Contains("apple-icon", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Production_ABuildWithoutTheList_LinksNothing()
    {
        await using var app = await TestApp.StartAsync([], environment: "Production", prepareRoot: root =>
        {
            WriteProductionBuild(root);
            File.Delete(Path.Combine(root, "dist", "client", ".vite", "metadata-files.json"));
        });

        await app.GetDocumentAsync("/");

        Assert.Null(app.Renderer.LastPayload["document"]!["head"]);
    }

    [Theory]
    [InlineData("""{ "files": ["../app/layout.tsx", "page.tsx", ".vite/manifest.json", "icon.svg/../secret", "ICON.SVG", "missing-icon.png"] }""")]
    [InlineData("""{ "files": "icon.svg" }""")]
    [InlineData("not json")]
    public async Task Production_AListWithAnythingButMetadataFileNames_LinksOnlyThoseThatAre(string list)
    {
        await using var app = await TestApp.StartAsync([], environment: "Production", prepareRoot: root =>
        {
            WriteProductionBuild(root);
            File.WriteAllText(Path.Combine(root, "dist", "client", ".vite", "metadata-files.json"), list);
        });

        await app.GetDocumentAsync("/");

        Assert.Null(app.Renderer.LastPayload["document"]!["head"]);
    }

    [Fact]
    public async Task ADataRequest_CarriesNoHead()
    {
        await using var app = await StartDevelopmentAsync();

        var payload = await app.GetDataJsonAsync("/");

        Assert.Null(payload["document"]);
    }
}

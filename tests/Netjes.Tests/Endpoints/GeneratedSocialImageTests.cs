using System.Net;
using System.Globalization;
using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Netjes.Export;
using Netjes.Rendering;
using Netjes.Sidecar;
using Netjes.Tests.Rendering;
using Netjes.TypeGen;

namespace Netjes.Tests.Endpoints;

public class GeneratedSocialImageTests
{
    public class PipelineAccess
    {
        private const string PageUrl = "/posts/welcome";

        [Fact]
        public async Task CachedImage_RechecksPageOnlyMiddlewareBeforeServingAHit()
        {
            var ct = TestContext.Current.CancellationToken;
            var deny = false;
            var imageLoads = 0;
            await using var app = new ImageApp(endpoints =>
            {
                endpoints.MapMetadataImageLoader("/posts/[slug]/opengraph-image", () =>
                    Page.Props(new ImageProps((++imageLoads).ToString(CultureInfo.InvariantCulture))))
                    .CachePage(TimeSpan.FromMinutes(5));
            }, beforeNetjes: app => app.Use(async (http, next) =>
            {
                var requests = http.RequestServices.GetRequiredService<IHttpContextAccessor>();
                Assert.Same(http, requests.HttpContext);
                if (deny && http.Request.Path == PageUrl)
                {
                    http.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }

                await next(http);
                Assert.Same(http, requests.HttpContext);
            }));
            using var client = app.CreateClient();
            using var first = await client.GetAsync(ImageUrl, ct);
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            Assert.True(first.Headers.CacheControl?.Public);
            using var cached = await client.GetAsync(ImageUrl, ct);
            Assert.Equal(HttpStatusCode.OK, cached.StatusCode);
            Assert.Equal(1, imageLoads);

            deny = true;
            using var page = await client.GetAsync(PageUrl, ct);
            Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
            using var denied = await client.GetAsync(ImageUrl, ct);
            Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
            Assert.True(denied.Headers.CacheControl?.NoStore);
            Assert.Equal(1, imageLoads);
        }

        [Fact]
        public async Task ImagePolicy_DoesNotReuseAuthenticationFromThePagePath()
        {
            var ct = TestContext.Current.CancellationToken;
            var policy = new AuthorizationPolicyBuilder("PageOnly").RequireAuthenticatedUser().Build();
            await using var app = new ImageApp(endpoints =>
            {
                endpoints.MapPageLoader("/posts/[slug]", () => Page.Props()).RequireAuthorization(policy);
                endpoints.MapMetadataImageLoader("/posts/[slug]/opengraph-image", () => Page.Props()).RequireAuthorization(policy);
            }, services => services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, PageOnlyAuthentication>("PageOnly", _ => { }));

            using var client = app.CreateClient();
            client.DefaultRequestHeaders.Authorization = new("Bearer", "test");
            using var page = await client.GetAsync(PageUrl, ct);
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            using var image = await client.GetAsync(ImageUrl, ct);
            Assert.Equal(HttpStatusCode.Unauthorized, image.StatusCode);
            Assert.True(image.Headers.CacheControl?.NoStore);
        }

        [Fact]
        public async Task AnonymousPage_ProbeAuthenticatesPolicySchemesBeforeRunningTheLoader()
        {
            var ct = TestContext.Current.CancellationToken;
            var policy = new AuthorizationPolicyBuilder("PageOnly").RequireAuthenticatedUser().Build();
            await using var app = new ImageApp(endpoints =>
            {
                endpoints.MapPageLoader("/posts/[slug]", (ClaimsPrincipal user) =>
                    user.Identity?.IsAuthenticated == true ? Page.NotFound() : Page.Props())
                    .RequireAuthorization(policy).AllowAnonymous();
            }, services => services.AddAuthentication()
                .AddScheme<AuthenticationSchemeOptions, PageOnlyAuthentication>("PageOnly", _ => { })
                // With two schemes and no default, only the page policy asks for PageOnly.
                .AddScheme<AuthenticationSchemeOptions, PageOnlyAuthentication>("Other", _ => { }));

            using var client = app.CreateClient();
            using var anonymous = await client.GetAsync(ImageUrl, ct);
            Assert.Equal(HttpStatusCode.OK, anonymous.StatusCode);
            client.DefaultRequestHeaders.Authorization = new("Bearer", "test");
            using var page = await client.GetAsync(PageUrl, ct);
            Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
            using var image = await client.GetAsync(ImageUrl, ct);
            Assert.Equal(HttpStatusCode.NotFound, image.StatusCode);
            Assert.True(image.Headers.CacheControl?.NoStore);
        }

        [Fact]
        public async Task InheritedCatchAllImage_YieldsToAnExactAppEndpoint()
        {
            var url = "/welcome/details/a/b/" + GeneratedName("[slug]", "opengraph-image");
            await using var app = await TestApp.StartAsync([], environment: "Production",
                prepareRoot: root => WriteBuild(root, ["[slug]/details/[...rest]/page.tsx"], ["[slug]/opengraph-image.tsx"]),
                sidecar: "generated-images-sidecar.mjs",
                map: app => app.MapGet(url, () => "app endpoint"));

            using var response = await app.GetDocumentAsync(url);
            Assert.Equal("app endpoint", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            using var image = await app.GetDocumentAsync("/welcome/details/a/c/" + GeneratedName("[slug]", "opengraph-image"));
            Assert.Equal(HttpStatusCode.OK, image.StatusCode);
            Assert.Equal("image/png", image.Content.Headers.ContentType?.MediaType);
            Assert.DoesNotContain(app.Logs, entry => entry.Message.Contains("AmbiguousMatchException", StringComparison.Ordinal));
        }

        [Fact]
        public async Task ShortCircuitedImage_CannotSkipTheOwningPageCheck()
        {
            var ran = false;
            await using var app = new ImageApp(endpoints =>
            {
                endpoints.MapPageLoader("/posts/[slug]", () => Page.NotFound());
                endpoints.MapMetadataImageLoader("/posts/[slug]/opengraph-image", () =>
                {
                    ran = true;
                    return Page.Props();
                }).ShortCircuit();
            });
            using var client = app.CreateClient();
            using var image = await client.GetAsync(ImageUrl, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, image.StatusCode);
            Assert.True(image.Headers.CacheControl?.NoStore);
            Assert.False(ran);
        }

        [Fact]
        public async Task PageProbe_ReplaysThePathBaseMiddlewareUnderAForwardedPrefix()
        {
            var ct = TestContext.Current.CancellationToken;
            await using var app = new ImageApp(endpoints => endpoints.MapPageLoader("/posts/[slug]", (HttpContext http) =>
                http.Request.PathBase == "/proxy/app" && http.Request.Path == PageUrl
                    ? Page.Props() : Page.NotFound()),
                beforeNetjes: app => app.UseForwardedHeaders(new ForwardedHeadersOptions
                {
                    ForwardedHeaders = ForwardedHeaders.XForwardedPrefix,
                }).UsePathBase("/app"));
            using var client = app.CreateClient();
            client.DefaultRequestHeaders.Add("X-Forwarded-Prefix", "/proxy");
            using var page = await client.GetAsync("/app" + PageUrl, ct);
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            using var image = await client.GetAsync("/app" + ImageUrl, ct);
            Assert.Equal(HttpStatusCode.OK, image.StatusCode);
            Assert.Equal("image/png", image.Content.Headers.ContentType?.MediaType);
        }

        private sealed class PageOnlyAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
            UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
        {
            protected override Task<AuthenticateResult> HandleAuthenticateAsync()
            {
                if (Request.Path != PageUrl || Request.Headers.Authorization != "Bearer test")
                {
                    return Task.FromResult(AuthenticateResult.NoResult());
                }

                var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "reader")], Scheme.Name));
                return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(user, Scheme.Name)));
            }
        }
    }

    public class ImageDescriptions
    {
        [Fact]
        public async Task ClientRenderFallback_DoesNotWaitForColdImageDescriptions()
        {
            var ct = TestContext.Current.CancellationToken;
            await using var app = await TestApp.StartAsync([], environment: "Production", prepareRoot: WriteBuild,
                sidecar: "down-sidecar.mjs", configure: options => options.RenderTimeout = TimeSpan.FromSeconds(15));
            var pool = app.App.Services.GetRequiredService<SidecarPool>();
            while (pool.ReadyCount > 0)
            {
                await Task.Delay(10, ct);
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            using var response = await app.Client.GetAsync("/posts/welcome", timeout.Token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("clientRender", await response.Content.ReadAsStringAsync(ct));
        }

        [Fact]
        public async Task Navigation_WithFailedImageDescription_IsNotCached()
        {
            var ct = TestContext.Current.CancellationToken;
            await using var app = new ImageApp(endpoints => endpoints
                .MapPageLoader("/posts/[slug]", () => Page.Props())
                .CachePage(TimeSpan.FromMinutes(5)), prepare: root =>
                {
                    WriteBuild(root);
                    File.WriteAllText(Path.Combine(root, "fail-image-info"), "");
                });
            using var client = app.CreateClient();
            Assert.Null((await GetDataAsync())["fileMetadata"]);

            File.Delete(Path.Combine(app.Services.GetRequiredService<IHostEnvironment>().ContentRootPath, "fail-image-info"));
            Assert.Equal("A share card", (string?)(await GetDataAsync())["fileMetadata"]?[0]?["openGraph"]?["alt"]);

            async Task<JsonNode> GetDataAsync()
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "/posts/welcome");
                request.Headers.Add(NetjesHeaders.Data, "1");
                using var response = await client.SendAsync(request, ct);
                response.EnsureSuccessStatusCode();
                return JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!;
            }
        }
    }

    public class ImageSerialization
    {
        [Fact]
        public Task CustomJsonOptions_ChangeOnlyThePropsSentToTheGenerator() => CheckCustomJsonOptionsAsync();
    }
    public class RouteOwnership
    {
        [Fact]
        public async Task CachedAndUnmappedImages_RequireAnExistingOwningPage()
        {
            var exists = true;
            await using var app = new ImageApp(endpoints =>
            {
                endpoints.MapGet("/posts/shadowed", () => "not a page");
                endpoints.MapPageLoader("/posts/[slug]", (string slug) =>
                    slug == "shadowed" || exists && slug == "welcome" ? Page.Props() : Page.NotFound());
                endpoints.MapMetadataImageLoader("/posts/[slug]/opengraph-image", () => Page.Props())
                    .CachePage(TimeSpan.FromMinutes(5));
            }, prepare: root => WriteBuild(root,
                ["posts/[slug]/page.tsx"], ["posts/[slug]/opengraph-image.tsx", "posts/[slug]/twitter-image.tsx"]));
            using var client = app.CreateClient();
            using var first = await client.GetAsync(ImageUrl, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            Assert.True(first.Headers.CacheControl?.Public);
            using var unmapped = await client.GetAsync("/posts/welcome/" + GeneratedName("posts/[slug]", "twitter-image"),
                TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, unmapped.StatusCode);

            exists = false;
            foreach (var (slug, stem) in new[] { ("welcome", "opengraph-image"), ("welcome", "twitter-image"), ("shadowed", "opengraph-image") })
            {
                using var response = await client.GetAsync($"/posts/{slug}/{GeneratedName("posts/[slug]", stem)}",
                    TestContext.Current.CancellationToken);
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                Assert.True(response.Headers.CacheControl?.NoStore);
            }
        }

        [Fact]
        public async Task ImageLoader_EnforcesAuthorizationAddedByAFinalConvention()
        {
            await using var app = new ImageApp(endpoints =>
            {
                var image = endpoints.MapMetadataImageLoader("/posts/[slug]/opengraph-image", () => Page.Props());
                image.Finally(endpoint => endpoint.Metadata.Add(new AuthorizeAttribute("denied-image")));
            }, services =>
            {
                services.AddAuthorizationBuilder().AddPolicy("denied-image", policy => policy.RequireAssertion(_ => false));
                services.AddSingleton<IAuthorizationMiddlewareResultHandler, PlainDenial>();
            });
            using var client = app.CreateClient();
            using var response = await client.GetAsync(ImageUrl, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
        }

        [Theory]
        [InlineData("en", "/posts/welcome")]
        [InlineData("nl", "/nl/posts/welcome")]
        public async Task LocalizedPageCheck_UsesTheCanonicalPathAndRequestCulture(string locale, string pagePath)
        {
            var policy = new AuthorizationPolicyBuilder().RequireAssertion(authorization =>
                authorization.Resource is HttpContext http && http.Request.Path == pagePath
                && CultureInfo.CurrentUICulture.Name == locale).Build();
            await using var app = await TestApp.StartAsync([], environment: "Production",
                prepareRoot: root => WriteBuild(root, ["[lang]/posts/[slug]/page.tsx"], ["[lang]/posts/[slug]/opengraph-image.tsx"]),
                sidecar: "generated-images-sidecar.mjs",
                services: services =>
                {
                    services.AddAuthorization();
                    services.AddNetjesLocalization(options =>
                    {
                        options.SupportedCultures = ["en", "nl"];
                        options.PrefixDefaultLocale = false;
                    });
                },
                configureApp: app => app.UseNetjesLocalization().UseAuthorization(),
                map: app => app.MapPageLoader("/[lang]/posts/[slug]", () => Page.Props()).RequireAuthorization(policy));
            using var response = await app.GetDocumentAsync($"/{locale}/posts/welcome/{GeneratedName("[lang]/posts/[slug]", "opengraph-image")}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task AuthorizationAndLoader_SeeTheMatchedPageContext(bool fallback)
        {
            var policy = new AuthorizationPolicyBuilder().RequireAssertion(
                authorization => authorization.Resource is HttpContext http && IsPage(http)).Build();
            await using var app = new ImageApp(endpoints =>
            {
                var page = endpoints.MapPageLoader("/posts/[slug]", (HttpContext http, string slug) =>
                    IsPage(http) && slug == "welcome" ? Page.Props() : Page.NotFound()).WithMetadata(new PageMarker());
                if (!fallback)
                {
                    page.RequireAuthorization(policy);
                }
            }, services =>
            {
                if (fallback)
                {
                    services.AddAuthorizationBuilder().SetFallbackPolicy(policy);
                }
            });
            using var client = app.CreateClient();
            using var response = await client.GetAsync("/posts/welcome/" + GeneratedName("posts/[slug]", "opengraph-image"),
                TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);

            static bool IsPage(HttpContext http) => http.Request.Path == "/posts/welcome"
                && http.GetEndpoint()?.Metadata.GetMetadata<PageMarker>() is not null;
        }

        [Fact]
        public async Task CatchAllPage_InheritsAnImageAtItsConcreteAddress()
        {
            await using var app = await TestApp.StartAsync([], environment: "Production",
                prepareRoot: root => WriteBuild(root, ["[slug]/details/[...rest]/page.tsx"], ["[slug]/opengraph-image.tsx"]),
                sidecar: "generated-images-sidecar.mjs");
            const string address = "/welcome/details/a/b";
            var image = address + "/" + GeneratedName("[slug]", "opengraph-image");
            var data = await app.GetDataJsonAsync(address);
            Assert.Equal(image, (string?)data["fileMetadata"]?[0]?["openGraph"]?["url"]);
            using var response = await app.GetDocumentAsync(image);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
        }

        [Fact]
        public async Task ParallelDynamicFolders_HaveDistinctInheritedImagesAtTheirConcretePages()
        {
            await using var app = await TestApp.StartAsync([], environment: "Production",
                prepareRoot: root => WriteBuild(root, ["[slug]/details/page.tsx", "[id]/history/page.tsx"],
                    ["[slug]/opengraph-image.tsx", "[id]/opengraph-image.tsx"]),
                sidecar: "generated-images-sidecar.mjs");
            foreach (var (folder, page) in new[] { ("[slug]", "details"), ("[id]", "history") })
            {
                var target = $"/welcome/{page}";
                var data = await app.GetDataJsonAsync(target);
                var image = $"{target}/{GeneratedName(folder, "opengraph-image")}";
                Assert.Equal(image, (string?)data["fileMetadata"]?[0]?["openGraph"]?["url"]);
                using var response = await app.GetDocumentAsync(image);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var other = await app.GetDocumentAsync($"/welcome/{page}/{GeneratedName(folder == "[slug]" ? "[id]" : "[slug]", "opengraph-image")}");
                Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
            }
        }

        private sealed record PageMarker;

        private sealed class PlainDenial : IAuthorizationMiddlewareResultHandler
        {
            public Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult result)
            {
                if (result.Succeeded)
                {
                    return next(context);
                }

                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            }
        }
    }

    public class LoaderContract
    {
        [Theory]
        [InlineData("context")]
        [InlineData("request")]
        [InlineData("binder")]
        [InlineData("nested")]
        public async Task Registration_RejectsRequestBoundInputs(string source)
        {
            Delegate loader = source switch
            {
                "context" => (HttpContext _) => Page.Props(),
                "request" => (HttpRequest _) => Page.Props(),
                "binder" => (RequestValue _) => Page.Props(),
                _ => ([AsParameters] RequestInputs _) => Page.Props(),
            };
            await using var app = new ImageApp(endpoints =>
            {
                var error = Assert.Throws<InvalidOperationException>(() =>
                    endpoints.MapMetadataImageLoader("/posts/[slug]/opengraph-image", loader));
                Assert.Contains("route values or services", error.Message);
            });
            using var client = app.CreateClient();
        }

        private sealed record RequestValue
        {
            public static ValueTask<RequestValue> BindAsync(HttpContext http, ParameterInfo parameter) => ValueTask.FromResult(new RequestValue());
        }

        private sealed record RequestInputs(HttpRequest Request);
    }
    [Fact]
    public async Task Generator_AnswersAtTheRouteAndAppearsInNavigationMetadata()
    {
        await using var app = await TestApp.StartAsync([], environment: "Production", prepareRoot: WriteBuild,
            sidecar: "generated-images-sidecar.mjs");

        using var response = await app.GetDocumentAsync(ImageUrl);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
        var bytes = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ImageHeaderTests.Png(320, 180), bytes);

        var payload = await app.GetDataJsonAsync("/posts/welcome");
        var image = payload["fileMetadata"]?[0]?["openGraph"];
        Assert.Equal(ImageUrl, (string?)image?["url"]);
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
        var url = ImageUrl;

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

    private static async Task CheckCustomJsonOptionsAsync()
    {
        await using var app = new ImageApp(endpoints => endpoints
            .MapMetadataImageLoader("/posts/[slug]/opengraph-image", () => Page.Props(new ImageProps("An app's naming policy"))),
            services => services.Configure<JsonOptions>(options => options.SerializerOptions.PropertyNamingPolicy = new ImageNamingPolicy()),
            prepare: root =>
            {
                WriteBuild(root);
                File.WriteAllText(Path.Combine(root, "custom-image-props"), "");
            });
        using var client = app.CreateClient();
        using var response = await client.GetAsync(ImageUrl, TestContext.Current.CancellationToken);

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
        var url = ImageUrl;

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
            .RequireAuthorization(), services => services.AddAuthentication().AddCookie(options =>
            {
                options.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
            }));
        using var client = app.CreateClient();

        using var privateImage = await client.GetAsync(ImageUrl, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, privateImage.StatusCode);
        Assert.True(privateImage.Headers.CacheControl?.NoStore);

        foreach (var url in new[] { ImageUrl.Replace("/posts/", "/Posts/", StringComparison.Ordinal),
            ImageUrl.Replace("opengraph", "OpenGraph", StringComparison.Ordinal), ImageUrl + "/", ImageUrl + "?title=override" })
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
        var path = Path.Combine(app.Root, "out", "posts", "welcome", GeneratedName("posts/[slug]", "opengraph-image"));
        Assert.True(File.Exists(path));
        Assert.Equal(ImageHeaderTests.Png(320, 180), await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
    }

    private static string ImageUrl => "/posts/welcome/" + GeneratedName("posts/[slug]", "opengraph-image");

    private static string GeneratedName(string folder, string stem) =>
        stem + "-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(folder)))[..12] + ".png";

    private sealed record ImageProps(string Title);

    private sealed class ImageNamingPolicy : JsonNamingPolicy
    {
        public override string ConvertName(string name) => "custom_" + name;
    }

    private sealed class ImageApp(Action<IEndpointRouteBuilder> map, Action<IServiceCollection>? customize = null,
        Action<string>? prepare = null, Action<IApplicationBuilder>? beforeNetjes = null) : WebApplicationFactory<ImageApp>
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("netjes-image-test-");

        protected override void ConfigureWebHost(IWebHostBuilder builder) =>
            builder.UseContentRoot(_root.FullName).UseEnvironment("Production");

        protected override IHostBuilder CreateHostBuilder()
        {
            (prepare ?? WriteBuild)(_root.FullName);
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
                    beforeNetjes?.Invoke(app);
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

    private static void WriteBuild(string root) =>
        WriteBuild(root, ["posts/[slug]/page.tsx"], ["posts/[slug]/opengraph-image.tsx"]);

    private static void WriteBuild(string root, string[] pages, string[] files)
    {
        TestPagePackage.WriteBuild(root, pages.Select(page => "app/" + page).ToArray(), []);
        var server = Path.Combine(root, "dist", "server");
        Directory.CreateDirectory(server);
        File.WriteAllText(Path.Combine(server, "metadata-images.json"),
            JsonSerializer.Serialize(new { version = "test-build", files }));
    }
}

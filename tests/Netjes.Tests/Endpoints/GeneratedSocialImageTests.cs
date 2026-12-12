using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Encodings.Web;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.RateLimiting;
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
    public class ImageEndpointAuthorization
    {
        [Fact]
        public async Task AuthorizedPage_ImageChallengesAnonymousAndRendersWithNamedScheme()
        {
            var ct = TestContext.Current.CancellationToken;
            var imageLoads = 0;
            await using var app = new ImageApp(endpoints =>
            {
                endpoints.MapPageLoader("/posts/[slug]", [Authorize(AuthenticationSchemes = "Reader")] () => Page.Props());
                endpoints.MapMetadataImageLoader("/posts/[slug]/opengraph-image", () =>
                {
                    Interlocked.Increment(ref imageLoads);
                    return Page.Props();
                });
            }, AddReaderAuthentication);
            using var client = app.CreateClient();
            using var denied = await client.GetAsync(ImageUrl, ct);
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
            Assert.True(denied.Headers.CacheControl?.NoStore);
            Assert.Equal(0, imageLoads);

            client.DefaultRequestHeaders.Add("X-Reader-Key", "test-reader");
            using var image = await client.GetAsync(ImageUrl, ct);
            Assert.Equal(HttpStatusCode.OK, image.StatusCode);
            Assert.Equal("image/png", image.Content.Headers.ContentType?.MediaType);
            Assert.Equal(1, imageLoads);
        }

        [Fact]
        public async Task FallbackPolicy_EvaluatesTheImageRequest()
        {
            var ct = TestContext.Current.CancellationToken;
            await using var app = new ImageApp(_ => { }, services =>
            {
                AddReaderAuthentication(services);
                services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder("Reader")
                    .RequireAuthenticatedUser()
                    .RequireAssertion(context => context.Resource is HttpContext http && http.Request.Path == ImageUrl)
                    .Build());
            });
            using var client = app.CreateClient();
            using var denied = await client.GetAsync(ImageUrl, ct);
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
            client.DefaultRequestHeaders.Add("X-Reader-Key", "test-reader");
            using var image = await client.GetAsync(ImageUrl, ct);
            Assert.Equal(HttpStatusCode.OK, image.StatusCode);
        }

        [Fact]
        public async Task AllowAnonymous_OverridesFallbackWithoutRunningThePageLoader()
        {
            var ct = TestContext.Current.CancellationToken;
            var pageLoads = 0;
            await using var app = new ImageApp(endpoints =>
            {
                endpoints.MapPageLoader("/posts/[slug]", () =>
                {
                    Interlocked.Increment(ref pageLoads);
                    return Page.NotFound();
                }).AllowAnonymous();
                endpoints.MapMetadataImageLoader("/posts/[slug]/opengraph-image", () => Page.Props());
            }, services =>
            {
                AddReaderAuthentication(services);
                services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder("Reader")
                    .RequireAuthenticatedUser().Build());
            });
            using var client = app.CreateClient();
            using var image = await client.GetAsync(ImageUrl, ct);
            Assert.Equal(HttpStatusCode.OK, image.StatusCode);
            Assert.Equal(0, pageLoads);
        }

        [Fact]
        public async Task ImageLoader_NotFoundTakesPrecedenceOverAWarmCache()
        {
            var ct = TestContext.Current.CancellationToken;
            var exists = true;
            var title = "First card";
            var loads = 0;
            await using var app = new ImageApp(endpoints => endpoints
                .MapMetadataImageLoader("/posts/[slug]/opengraph-image", (string slug) =>
                {
                    Assert.Equal("welcome", slug);
                    Interlocked.Increment(ref loads);
                    return exists ? Page.Props(new ImageProps(title)).Inner : Page.NotFound();
                }).CachePage(TimeSpan.FromMinutes(5)));
            using var client = app.CreateClient();
            using var first = await client.GetAsync(ImageUrl, ct);
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            Assert.True(first.Headers.CacheControl?.Public);

            title = "Not rendered on a cache hit";
            using var cached = await client.GetAsync(ImageUrl, ct);
            Assert.Equal(HttpStatusCode.OK, cached.StatusCode);
            Assert.Equal(first.Headers.ETag, cached.Headers.ETag);

            exists = false;
            using var missing = await client.GetAsync(ImageUrl, ct);
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            Assert.True(missing.Headers.CacheControl?.NoStore);
            Assert.Equal(3, loads);
        }

        [Fact]
        public async Task PagePolicy_ImageUsesItsOwnPathAndNeverUsesTheSharedCache()
        {
            var ct = TestContext.Current.CancellationToken;
            var title = "First card";
            await using var app = new ImageApp(endpoints =>
            {
                endpoints.MapPageLoader("/posts/[slug]", () => Page.Props()).RequireAuthorization("ReaderPolicy");
                endpoints.MapMetadataImageLoader("/posts/[slug]/opengraph-image", () => Page.Props(new ImageProps(title)))
                    .CachePage(TimeSpan.FromMinutes(5));
            }, services => services.AddAuthorizationBuilder().AddPolicy("ReaderPolicy", policy => policy.RequireAssertion(context =>
                context.Resource is HttpContext http && http.Request.Path == ImageUrl)));
            using var client = app.CreateClient();
            foreach (var value in new[] { "First card", "Updated card" })
            {
                title = value;
                using var image = await client.GetAsync(ImageUrl, ct);
                Assert.Equal(HttpStatusCode.OK, image.StatusCode);
                Assert.True(image.Headers.CacheControl?.Private);
                Assert.True(image.Headers.CacheControl?.NoStore);
                Assert.Equal(ImageHeaderTests.Png(320, 180).Concat(Encoding.UTF8.GetBytes(value)),
                    await image.Content.ReadAsByteArrayAsync(ct));
            }
        }

        [Fact]
        public async Task ImageRequest_RunsWithOneGlobalConcurrencyPermit()
        {
            var ct = TestContext.Current.CancellationToken;
            await using var app = new ImageApp(_ => { }, services => services.AddRateLimiter(options =>
            {
                options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(_ =>
                    RateLimitPartition.GetConcurrencyLimiter("all", _ => new ConcurrencyLimiterOptions { PermitLimit = 1 }));
            }), beforeNetjes: app => app.UseRateLimiter());
            using var client = app.CreateClient();
            using var image = await client.GetAsync(ImageUrl, ct);
            Assert.Equal(HttpStatusCode.OK, image.StatusCode);
        }

        private static void AddReaderAuthentication(IServiceCollection services) => services.AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, ReaderAuthentication>("Reader", _ => { });

        private sealed class ReaderAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
            UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
        {
            protected override Task<AuthenticateResult> HandleAuthenticateAsync()
            {
                if (Request.Headers["X-Reader-Key"] != "test-reader")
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

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task FailedImageDescription_KeepsOfflineEligibilityAndSkipsOutputCache(bool data)
        {
            var ct = TestContext.Current.CancellationToken;
            var loads = 0;
            await using var app = new ImageApp(endpoints => endpoints
                .MapPageLoader("/posts/[slug]", () => Page.Props(new { Load = ++loads }))
                .AvailableOffline()
                .CachePage(TimeSpan.FromMinutes(5)), prepare: root =>
                {
                    WriteBuild(root);
                    File.WriteAllText(Path.Combine(root, "fail-image-info"), "");
                });
            using var client = app.CreateClient();
            using var incomplete = await GetPageAsync();
            Assert.Equal("1", Assert.Single(incomplete.Headers.GetValues(NetjesHeaders.Offline)));
            await CheckDescriptionAsync(incomplete, null);

            File.Delete(Path.Combine(app.Services.GetRequiredService<IHostEnvironment>().ContentRootPath, "fail-image-info"));
            using var complete = await GetPageAsync();
            await CheckDescriptionAsync(complete, "A share card");
            Assert.Equal(2, loads);

            async Task<HttpResponseMessage> GetPageAsync()
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "/posts/welcome");
                if (data)
                {
                    request.Headers.Add(NetjesHeaders.Data, "1");
                }

                var response = await client.SendAsync(request, ct);
                response.EnsureSuccessStatusCode();
                return response;
            }

            async Task CheckDescriptionAsync(HttpResponseMessage response, string? expectedAlt)
            {
                if (data)
                {
                    var payload = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!;
                    Assert.Equal(expectedAlt, (string?)payload["fileMetadata"]?[0]?["openGraph"]?["alt"]);
                }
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
        public async Task UnprefixedLocaleRewrite_DoesNotRunACompetingPublicImageLoader()
        {
            var ct = TestContext.Current.CancellationToken;
            var loads = 0;
            var name = GeneratedName("[lang]/posts/[slug]", "opengraph-image");
            await using var app = new ImageApp(endpoints =>
            {
                endpoints.MapPageLoader("/[lang]/posts/[slug]", () => Page.Props()).AllowAnonymous();
                endpoints.MapPageLoader("/[lang]/partners/posts/welcome", () => Page.Props()).RequireAuthorization("protected");
                endpoints.MapMetadataImageLoader("/[lang]/posts/[slug]/opengraph-image", () =>
                    {
                        Interlocked.Increment(ref loads);
                        return Page.Props();
                    })
                    .CachePage(TimeSpan.FromMinutes(5));
            }, services =>
            {
                services.AddNetjesLocalization(options => options.PrefixDefaultLocale = false);
                services.AddAuthorizationBuilder().AddPolicy("protected", policy => policy.RequireAssertion(_ => false));
                services.AddSingleton<IAuthorizationMiddlewareResultHandler, PlainDenial>();
            }, prepare: root => WriteBuild(root,
                ["[lang]/posts/[slug]/page.tsx", "[lang]/partners/posts/welcome/page.tsx"], ["[lang]/posts/[slug]/opengraph-image.tsx"]));
            using var client = app.CreateClient();
            using var page = await client.GetAsync("/partners/posts/welcome", ct);
            Assert.Equal(HttpStatusCode.Unauthorized, page.StatusCode);

            foreach (var method in new[] { HttpMethod.Get, HttpMethod.Head })
            {
                using var request = new HttpRequestMessage(method, $"/partners/posts/welcome/{name}");
                using var image = await client.SendAsync(request, ct);
                Assert.Equal(HttpStatusCode.NotFound, image.StatusCode);
                Assert.True(image.Headers.CacheControl?.NoStore);
                Assert.Equal(0, loads);
            }

            using var publicImage = await client.GetAsync($"/en/posts/welcome/{name}", ct);
            Assert.Equal(HttpStatusCode.OK, publicImage.StatusCode);
            Assert.Equal(1, loads);
        }

        [Fact]
        public async Task SharedGenerator_UsesTheConcretePageOwnerWhenPageOrderOverridesPrecedence()
        {
            var ct = TestContext.Current.CancellationToken;
            const string address = "/welcome/featured";
            var url = address + "/" + GeneratedName("[slug]", "opengraph-image");
            await using var app = new ImageApp(endpoints =>
            {
                endpoints.MapPageLoader("/[slug]/[section]", () => Page.Props())
                    .RequireHost("dynamic.example", "app.example").WithOrder(-1).AllowAnonymous();
                endpoints.MapPageLoader("/[slug]/featured", () => Page.Props())
                    .RequireAuthorization("literal");
                endpoints.MapGet(url, () => "app endpoint").RequireHost("app.example");
            }, services =>
            {
                services.AddAuthorizationBuilder().AddPolicy("literal", policy => policy.RequireAssertion(context =>
                    context.Resource is HttpContext http && http.Request.Headers["X-Literal-Reader"] == "allowed"));
                services.AddSingleton<IAuthorizationMiddlewareResultHandler, PlainDenial>();
            }, prepare: root => WriteBuild(root,
                ["[slug]/[section]/page.tsx", "[slug]/featured/page.tsx"], ["[slug]/opengraph-image.tsx"]));
            using var client = app.CreateClient();
            foreach (var host in new[] { "dynamic.example", "localhost" })
            {
                client.DefaultRequestHeaders.Host = host;
                if (host == "localhost")
                {
                    using var denied = await client.GetAsync(url, ct);
                    Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
                    client.DefaultRequestHeaders.Add("X-Literal-Reader", "allowed");
                }

                using var request = new HttpRequestMessage(HttpMethod.Get, address);
                request.Headers.Add(NetjesHeaders.Data, "1");
                using var page = await client.SendAsync(request, ct);
                var payload = JsonNode.Parse(await page.Content.ReadAsStringAsync(ct))!;
                Assert.Equal(url, (string?)payload["fileMetadata"]?[0]?["openGraph"]?["url"]);

                using var image = await client.GetAsync(url, ct);
                Assert.Equal(HttpStatusCode.OK, image.StatusCode);
                Assert.Equal(ImageHeaderTests.Png(320, 180), await image.Content.ReadAsByteArrayAsync(ct));
            }

            client.DefaultRequestHeaders.Host = "app.example";
            Assert.Equal("app endpoint", await client.GetStringAsync(url, ct));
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
        public async Task DynamicImage_RequiresItsPageToWinRouting()
        {
            var ct = TestContext.Current.CancellationToken;
            var loads = 0;
            var name = GeneratedName("posts/[slug]", "opengraph-image");
            await using var app = new ImageApp(endpoints =>
            {
                endpoints.MapPageLoader("/posts/[slug]", () => Page.Props()).AllowAnonymous().CachePage(TimeSpan.FromMinutes(5));
                endpoints.MapPageLoader("/posts/private", () => Page.Props()).RequireAuthorization("denied-page");
                endpoints.MapMetadataImageLoader("/posts/[slug]/opengraph-image", () => Page.Props(new { Title = $"Card {++loads}" }));
            }, services =>
            {
                services.AddAuthorizationBuilder().AddPolicy("denied-page", policy => policy.RequireAssertion(_ => false));
                services.AddSingleton<IAuthorizationMiddlewareResultHandler, PlainDenial>();
            }, prepare: root => WriteBuild(root, ["posts/[slug]/page.tsx", "posts/private/page.tsx"],
                ["posts/[slug]/opengraph-image.tsx"]));
            using var client = app.CreateClient();
            using var publicImage = await client.GetAsync(ImageUrl, ct);
            Assert.Equal(HttpStatusCode.OK, publicImage.StatusCode);
            using var protectedPage = await client.GetAsync("/posts/private", ct);
            Assert.Equal(HttpStatusCode.Unauthorized, protectedPage.StatusCode);

            foreach (var address in new[] { "private", "PRIVATE", "pr%69vate" })
            {
                using var image = await client.GetAsync($"/posts/{address}/{name}", ct);
                Assert.Equal(1, loads);
                Assert.Equal(HttpStatusCode.NotFound, image.StatusCode);
                Assert.True(image.Headers.CacheControl?.NoStore);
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
        Assert.Equal(2, calls);

        await app.Services.GetRequiredService<IPageCache>().RevalidateTagAsync("post:welcome", TestContext.Current.CancellationToken);
        using var updated = await client.GetAsync(url, TestContext.Current.CancellationToken);
        Assert.Equal(ImageHeaderTests.Png(320, 180).Concat("The next title"u8.ToArray()),
            await updated.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        Assert.Equal(3, calls);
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

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Export_UsesTheEndpointThatWinsTheImageUrl(bool exportPage, bool appEndpointWins)
    {
        var url = "/welcome/details/a/b/" + GeneratedName("[slug]", "opengraph-image");
        int? exitCode = null;
        await using var app = new ImageApp(endpoints =>
        {
            var page = endpoints.MapPageLoader("/[slug]/details/[...rest]", () => Page.Props())
                .StaticParams(_ => [new { slug = "welcome", rest = new[] { "a", "b" } }]);
            if (!exportPage)
            {
                page.ExcludeFromExport();
            }

            endpoints.MapGet(url, () => "app endpoint").WithOrder(appEndpointWins ? 0 : 1).IncludeInExport();
        }, services =>
        {
            services.Configure<NetjesOptions>(options => options.Command = new NetjesCommandOptions { Name = "export", Output = "out" });
            services.AddSingleton(new CommandExit(code => exitCode = code));
            services.AddSingleton(sp => new ExportClient(() => ((TestServer)sp.GetRequiredService<IServer>()).CreateClient()));
        }, prepare: root => WriteBuild(root, ["[slug]/details/[...rest]/page.tsx"], ["[slug]/opengraph-image.tsx"]));

        var root = app.Services.GetRequiredService<IHostEnvironment>().ContentRootPath;
        Assert.Equal(appEndpointWins ? 0 : 1, exitCode);
        var path = Path.Combine(root, "out", url.TrimStart('/'));
        if (!appEndpointWins)
        {
            Assert.False(File.Exists(path));
            return;
        }

        Assert.Equal("app endpoint", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Export_AppEndpointServingACard_WritesThePngWithoutIncludeInExport()
    {
        var ct = TestContext.Current.CancellationToken;
        var png = ImageHeaderTests.Png(640, 360);
        int? exitCode = null;
        await using var app = await TestApp.StartAsync([], environment: "Production", prepareRoot: WriteBuild,
            sidecar: "generated-images-sidecar.mjs",
            configure: options => options.Command = new NetjesCommandOptions { Name = "export", Output = "out" },
            map: endpoints =>
            {
                endpoints.MapPageLoader("/posts/[slug]", () => Page.Props()).StaticParams(_ => [new { slug = "welcome" }]);
                endpoints.MapGet(ImageUrl, () => Results.File(png, "image/png"));
            },
            services: services =>
            {
                services.AddSingleton(new CommandExit(code => exitCode = code));
                services.AddSingleton(sp => new ExportClient(() => ((TestServer)sp.GetRequiredService<IServer>()).CreateClient()));
            });

        Assert.Equal(0, exitCode);
        Assert.Equal(png, await File.ReadAllBytesAsync(Path.Combine(app.Root, "out", ImageUrl.TrimStart('/')), ct));
    }

    [Fact]
    public async Task Export_TiedImageWithAnExcludedPage_PreservesThePreviousExport()
    {
        var ct = TestContext.Current.CancellationToken;
        const string url = "/posts/welcome/opengraph-image.png";
        int? exitCode = null;
        await using var app = await TestApp.StartAsync([], environment: "Production", prepareRoot: root =>
        {
            WriteBuild(root, ["posts/welcome/page.tsx"], ["posts/welcome/opengraph-image.tsx"]);
            var output = Directory.CreateDirectory(Path.Combine(root, "out")).FullName;
            File.WriteAllText(Path.Combine(output, StaticExportService.Marker), "");
            File.WriteAllText(Path.Combine(output, "previous.html"), "previous export");
        }, sidecar: "generated-images-sidecar.mjs",
            configure: options => options.Command = new NetjesCommandOptions { Name = "export", Output = "out" },
            map: endpoints =>
            {
                endpoints.MapPageLoader("/posts/welcome", () => Page.Props()).ExcludeFromExport();
                endpoints.MapGet(url, () => "app endpoint").IncludeInExport();
            },
            services: services =>
            {
                services.AddSingleton(new CommandExit(code => exitCode = code));
                services.AddSingleton(sp => new ExportClient(() => ((TestServer)sp.GetRequiredService<IServer>()).CreateClient()));
            });

        Assert.Equal(1, exitCode);
        Assert.Equal("previous export", await File.ReadAllTextAsync(Path.Combine(app.Root, "out", "previous.html"), ct));
        Assert.Contains(app.Logs, entry => entry.Message.Contains(url) && entry.Message.Contains("ambiguous"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StaticSocialImageOnlyBuildChange_SeparatesSharedPageCacheEntries(bool changeAlt)
    {
        await using var cache = new ServiceCollection().AddOptions().AddOutputCache().BuildServiceProvider();
        var store = cache.GetRequiredService<IOutputCacheStore>();
        await using var before = Instance(320, "First caption");
        await using var after = Instance(changeAlt ? 320 : 640, changeAlt ? "Second caption" : "First caption");
        using var oldClient = before.CreateClient();
        using var newClient = after.CreateClient();

        var oldImage = await GetImageAsync(oldClient);
        var newImage = await GetImageAsync(newClient);
        Assert.Equal(changeAlt ? 320 : 640, (int?)newImage["width"]);
        Assert.Equal(changeAlt ? "Second caption" : "First caption", (string?)newImage["alt"]);
        Assert.Equal(changeAlt, (string?)oldImage["url"] == (string?)newImage["url"]);
        Assert.True(JsonNode.DeepEquals(oldImage, await GetImageAsync(oldClient)));

        ImageApp Instance(int width, string alt) => new(endpoints => endpoints
            .MapPageLoader("/", () => Page.Props()).CachePage(TimeSpan.FromMinutes(5)),
            services => services.AddSingleton(store), prepare: root =>
            {
                TestPagePackage.WriteBuild(root, ["app/page.tsx"], []);
                var client = Path.Combine(root, "dist", "client");
                File.WriteAllText(Path.Combine(client, ".vite", "metadata-files.json"),
                    """{"files":["opengraph-image.png","opengraph-image.alt.txt"]}""");
                File.WriteAllBytes(Path.Combine(client, "opengraph-image.png"), ImageHeaderTests.Png(width, 180));
                File.WriteAllText(Path.Combine(client, "opengraph-image.alt.txt"), alt);
            });

        static async Task<JsonNode> GetImageAsync(HttpClient client)
        {
            var ct = TestContext.Current.CancellationToken;
            using var request = new HttpRequestMessage(HttpMethod.Get, "/");
            request.Headers.Add(NetjesHeaders.Data, "1");
            using var response = await client.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            var payload = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct));
            return payload!["fileMetadata"]![0]!["openGraph"]!;
        }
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

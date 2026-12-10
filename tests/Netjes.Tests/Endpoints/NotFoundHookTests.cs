using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Netjes.Rendering;

namespace Netjes.Tests.Endpoints;

public partial class NotFoundHookTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task UnmatchedAddress_RedirectsBeforeRendering()
    {
        await using var app = new HookApp(pipeline: a => a.MapNotFoundHandler(
            _ => Answer(NotFoundResponse.Redirect("/new", StatusCodes.Status301MovedPermanently))));
        using var client = CreateClient(app);

        using var response = await client.GetAsync("/old", Ct);

        Assert.Equal(HttpStatusCode.MovedPermanently, response.StatusCode);
        Assert.Equal("/new", response.Headers.Location?.OriginalString);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Empty(((FakeSsrRenderer)app.Services.GetRequiredService<ISsrRenderer>()).Payloads);
    }

    [Fact]
    public async Task LoaderReturnsNotFound_RedirectsBeforeTheBoundaryLoads()
    {
        await using var app = new HookApp(
            pipeline: a => a.MapNotFoundHandler(_ => Answer(NotFoundResponse.Redirect("/new"))),
            map: a => a.MapPageLoader("/[slug]", () => Page.NotFound()),
            files: ["app/[slug]/page.tsx", "app/[slug]/not-found.tsx"]);
        using var client = CreateClient(app);

        using var response = await client.GetAsync("/old", Ct);

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.Equal("/new", response.Headers.Location?.OriginalString);
        Assert.Empty(((FakeSsrRenderer)app.Services.GetRequiredService<ISsrRenderer>()).Payloads);
    }

    [Fact]
    public async Task HandlerReturnsGone_SendsAnEmpty410()
    {
        await using var app = new HookApp(
            pipeline: a => a.MapNotFoundHandler(_ => Answer(NotFoundResponse.Gone())),
            files: ["app/error.tsx"]);
        using var client = CreateClient(app);

        using var response = await client.GetAsync("/retired", Ct);

        Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
        Assert.Null(response.Headers.Location);
        Assert.Empty(await response.Content.ReadAsStringAsync(Ct));
        Assert.Empty(((FakeSsrRenderer)app.Services.GetRequiredService<ISsrRenderer>()).Payloads);
    }

    public class MissingAddressLoopTests
    {
        [Theory]
        [InlineData("/old")]
        [InlineData("/old#same")]
        [InlineData("/o%6cd#same")]
        [InlineData("/section/../old")]
        [InlineData("http://localhost:80/base/old")]
        public async Task RedirectToTheSameAddress_IsTreatedAsAPass(string target)
        {
            var calls = new List<int>();
            await using var app = new HookApp(
                pipeline: a =>
                {
                    a.UsePathBase("/base");
                    a.MapNotFoundHandler(_ =>
                    {
                        calls.Add(1);
                        return Answer(NotFoundResponse.Redirect(target));
                    });
                    a.MapNotFoundHandler(_ =>
                    {
                        calls.Add(2);
                        return Answer(NotFoundResponse.Redirect("/new"));
                    });
                });
            using var client = CreateClient(app);

            using var response = await client.GetAsync("/base/old", Ct);

            Assert.Equal([1, 2], calls);
            Assert.Equal(HttpStatusCode.Found, response.StatusCode);
            Assert.Equal("/base/new", response.Headers.Location?.OriginalString);
        }
    }

    [Fact]
    public async Task UnmatchedAddressLookingLikeAFile_CanRedirect()
    {
        await using var app = new HookApp(
            pipeline: a => a.MapNotFoundHandler(_ => Answer(NotFoundResponse.Redirect("/new", StatusCodes.Status308PermanentRedirect))));
        using var client = CreateClient(app);

        using var response = await client.GetAsync("/old.html", Ct);

        Assert.Equal(HttpStatusCode.PermanentRedirect, response.StatusCode);
        Assert.Equal("/new", response.Headers.Location?.OriginalString);
    }

    [Theory]
    [InlineData("/known", HttpStatusCode.OK)]
    [InlineData("/file-page", HttpStatusCode.OK)]
    [InlineData("/existing.txt", HttpStatusCode.OK)]
    [InlineData("/_netjes/no-such-endpoint", HttpStatusCode.NotFound)]
    [InlineData("/_NETJES/missing.txt", HttpStatusCode.NotFound)]
    [InlineData("/_netjes%2Fmissing", HttpStatusCode.NotFound)]
    [InlineData("/api/unknown", HttpStatusCode.NotFound)]
    public async Task ExcludedRequest_NeverRunsAHandler(string path, HttpStatusCode status)
    {
        var calls = 0;
        await using var app = new HookApp(
            pipeline: a => a.MapNotFoundHandler(_ =>
            {
                calls++;
                return Answer(NotFoundResponse.Redirect("/new"));
            }),
            map: a =>
            {
                a.MapPageLoader("/known", () => Page.Props(new { Message = "Found" }));
                a.MapGet("/api/unknown", () => Results.NotFound());
            },
            files: ["app/known/page.tsx", "app/file-page/page.tsx", "public/existing.txt"]);
        using var client = CreateClient(app);

        using var response = await client.GetAsync(path, Ct);

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData(true, "/nl/story/old?q=1", "nl", "/nl/story/new")]
    [InlineData(false, "/story/old?q=1", "en", "/story/new")]
    public async Task LocalizedLoaderNotFound_HandlerSeesTheRequestedAddress(
        bool prefixDefault, string address, string culture, string target)
    {
        (string Address, string Culture)? seen = null;
        await using var app = new HookApp(
            map: a => a.MapPageLoader("/[lang]/story/[slug]", () => Page.NotFound()),
            files: ["app/[lang]/story/[slug]/page.tsx"],
            services: s => s.AddNetjesLocalization(o =>
            {
                o.SupportedCultures = ["en", "nl"];
                o.PrefixDefaultLocale = prefixDefault;
            }),
            afterNetjes: a =>
            {
                a.UseNetjesLocalization();
                a.MapNotFoundHandler(http =>
                {
                    seen = (http.Request.GetEncodedPathAndQuery(), CultureInfo.CurrentCulture.Name);
                    return Answer(NotFoundResponse.Redirect(target));
                });
            });
        using var client = CreateClient(app);

        using var response = await client.GetAsync(address, Ct);

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.Equal(target, response.Headers.Location?.OriginalString);
        Assert.Equal((address, culture), seen);
    }

    [Theory]
    [InlineData(false, "/base/help/old/topic?from=link")]
    [InlineData(true, "/base/help/old/topic?from=link")]
    public async Task MissingAddressBelowAMount_HandlerSeesTheFullAddress(bool configureFallback, string address)
    {
        string? seen = null;
        await using var app = new HookApp(
            pipeline: a =>
            {
                a.UsePathBase("/base");
                a.MapNotFoundHandler(http =>
                {
                    seen = http.Request.GetEncodedPathAndQuery();
                    return Answer(NotFoundResponse.Redirect("/help/new"));
                });
            },
            map: a =>
            {
                var mount = a.MapPagePackage(TestPagePackage.Descriptor, "/help");
                if (configureFallback)
                {
                    mount.ConfigureNotFound(fallback => fallback.AllowAnonymous());
                }
            },
            prepare: root => TestPagePackage.Install(root, ["page.tsx", "not-found.tsx"]));
        using var client = CreateClient(app);

        using var response = await client.GetAsync(address, Ct);

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.Equal("/base/help/new", response.Headers.Location?.OriginalString);
        Assert.Equal(address, seen);
    }

    [Fact]
    public async Task Handlers_RunInRegistrationOrderAndStopAtTheFirstAnswer()
    {
        var called = new List<int>();
        await using var app = new HookApp(pipeline: a => a
            .MapNotFoundHandler(_ =>
            {
                called.Add(1);
                return Answer(null);
            })
            .MapNotFoundHandler(_ =>
            {
                called.Add(2);
                return Answer(NotFoundResponse.Redirect("/new"));
            })
            .MapNotFoundHandler(_ =>
            {
                called.Add(3);
                return Answer(NotFoundResponse.Gone());
            }));
        using var client = CreateClient(app);

        using var response = await client.GetAsync("/old", Ct);

        Assert.Equal("/new", response.Headers.Location?.OriginalString);
        Assert.Equal([1, 2], called);
    }

    [Theory]
    [InlineData("/old/path", "app/not-found.tsx")]
    [InlineData("/old", "app/[slug]/not-found.tsx")]
    public async Task AllHandlersPass_TheNormalNotFoundPageRenders(string address, string page)
    {
        var calls = 0;
        await using var app = new HookApp(
            pipeline: a => a.MapNotFoundHandler(_ =>
            {
                calls++;
                return Answer(null);
            }),
            map: a => a.MapPageLoader("/[slug]", () => Page.NotFound()),
            files: ["app/[slug]/page.tsx", "app/[slug]/not-found.tsx"]);
        using var client = CreateClient(app);

        using var response = await client.GetAsync(address, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var renderer = (FakeSsrRenderer)app.Services.GetRequiredService<ISsrRenderer>();
        Assert.Equal(page, (string?)renderer.LastPayload["page"]);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClientRedirect_IsOnlyOutputCachedWhenTheHandlerOptsIn(bool allowCaching)
    {
        var calls = 0;
        await using var app = new HookApp(
            pipeline: a => a.MapNotFoundHandler(_ =>
            {
                calls++;
                return Answer(NotFoundResponse.Redirect("/new", allowCaching: allowCaching));
            }),
            map: a => a.MapPageLoader("/[slug]", () => (PageResult<NoProps>)Page.NotFound()).CachePage(TimeSpan.FromMinutes(1)),
            files: ["app/[slug]/page.tsx"],
            services: s => s.AddOutputCache(),
            afterNetjes: a => a.UseOutputCache());
        using var client = CreateClient(app);

        for (var i = 0; i < 2; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/old");
            request.Headers.Add(NetjesHeaders.Data, "1");
            using var response = await client.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains(NetjesHeaders.Data, response.Headers.Vary);
            Assert.Contains(NetjesHeaders.Segments, response.Headers.Vary);
            Assert.Equal(!allowCaching, response.Headers.CacheControl?.NoStore == true);
            var payload = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
            Assert.Equal("redirect", (string?)payload["kind"]);
            Assert.Equal("/new", (string?)payload["location"]);
        }

        Assert.Equal(allowCaching ? 1 : 2, calls);
        using var document = await client.GetAsync("/old", Ct);
        Assert.Equal(HttpStatusCode.Found, document.StatusCode);
        Assert.Equal("/new", document.Headers.Location?.OriginalString);
    }

    [Theory]
    [InlineData("//elsewhere.example/path")]
    [InlineData("/%2felsewhere.example/path")]
    [InlineData("/%5Celsewhere.example/path")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://name@elsewhere.example/path")]
    [InlineData("/new\r\nAnother:header")]
    public void UnsafeRedirectDestination_IsRejected(string destination) =>
        Assert.Throws<ArgumentException>(() => NotFoundResponse.Redirect(destination));

    private static ValueTask<NotFoundResponse?> Answer(NotFoundResponse? result) => ValueTask.FromResult(result);

    private static HttpClient CreateClient(HookApp app) =>
        app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private sealed class HookApp(
        Action<IApplicationBuilder>? pipeline = null,
        Action<IEndpointRouteBuilder>? map = null,
        string[]? files = null,
        Action<string>? prepare = null,
        Action<IServiceCollection>? services = null,
        Action<IApplicationBuilder>? afterNetjes = null)
        : WebApplicationFactory<NotFoundHookTests>
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("netjes-not-found-");

        protected override IHostBuilder CreateHostBuilder()
        {
            foreach (var file in (files ?? []).Append("app/not-found.tsx"))
            {
                var path = Path.Combine(_root.FullName, file);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "export default function Page() { return null }");
            }

            prepare?.Invoke(_root.FullName);
            return Host.CreateDefaultBuilder()
                .UseEnvironment("Testing")
                .ConfigureLogging(logging => logging.ClearProviders())
                .ConfigureWebHostDefaults(web => web
                    .ConfigureServices(s =>
                    {
                        s.AddNetjes(o => o.Mode = NetjesMode.Development);
                        s.AddDataProtection().UseEphemeralDataProtectionProvider();
                        s.AddSingleton<ISsrRenderer, FakeSsrRenderer>();
                        services?.Invoke(s);
                    })
                    .Configure(app =>
                    {
                        pipeline?.Invoke(app);
                        app.UseNetjes();
                        afterNetjes?.Invoke(app);
                        app.UseEndpoints(endpoints =>
                        {
                            map?.Invoke(endpoints);
                            endpoints.MapPages();
                        });
                    }));
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseContentRoot(_root.FullName);

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            _root.Delete(recursive: true);
        }
    }
}

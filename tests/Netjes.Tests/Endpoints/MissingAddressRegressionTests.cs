using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Netjes.Tests.Endpoints;

public partial class NotFoundHookTests
{
    public class FinallyFilterNotFoundTests
    {
        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public async Task FinallyConvention_TheHookDoesNotRunForAMaskedDenial(bool inGroup, bool appendFilter)
        {
            var loads = 0;
            var calls = 0;
            var filterCalls = 0;
            await using var app = new HookApp(
                pipeline: a => a.MapNotFoundHandler(_ =>
                {
                    calls++;
                    return Answer(NotFoundResponse.Redirect("/new"));
                }),
                map: a =>
                {
                    var group = a.MapGroup("");
                    var loader = group.MapPageLoader("/private", () =>
                    {
                        loads++;
                        return Page.Props();
                    });
                    IEndpointConventionBuilder filter = inGroup ? group : loader;
                    filter.Finally(endpoint =>
                    {
                        if (appendFilter)
                        {
                            endpoint.FilterFactories.Add((_, _) => _ =>
                            {
                                filterCalls++;
                                return ValueTask.FromResult<object?>(Page.NotFound());
                            });
                        }
                        else
                        {
                            endpoint.RequestDelegate = http => Page.NotFound().ExecuteAsync(http);
                        }
                    });
                },
                files: ["app/private/page.tsx"]);
            using var client = CreateClient(app);

            using var response = await client.GetAsync("/private", Ct);

            // ASP.NET Core builds the filter chain before Finally. A final convention can still replace the delegate.
            Assert.Equal(appendFilter ? HttpStatusCode.OK : HttpStatusCode.NotFound, response.StatusCode);
            Assert.Null(response.Headers.Location);
            Assert.Equal(appendFilter ? 1 : 0, loads);
            Assert.Equal(0, filterCalls);
            Assert.Equal(0, calls);
        }
    }

    public class EscapedNotFoundRedirectTests
    {
        [Theory]
        [InlineData("/posts/A", "/posts/A", false)]
        [InlineData("/posts/%2541", "/posts/new", false)]
        [InlineData("/posts/A", "/posts/A", true)]
        public async Task RedirectFromAnEscapedPercent_ComparesTheEscapedSlug(string target, string expected, bool absoluteForm)
        {
            await using var app = await TestApp.StartAsync(["app/posts/[slug]/page.tsx"],
                map: a => a.MapPageLoader("/posts/[slug]", (string slug) => slug is "A" or "new" ? Page.Props() : Page.NotFound()),
                beforeNetjes: a => a
                    .MapNotFoundHandler(_ => Answer(NotFoundResponse.Redirect(target)))
                    .MapNotFoundHandler(_ => Answer(NotFoundResponse.Redirect("/posts/new"))),
                kestrel: true);

            var source = absoluteForm ? new Uri(app.Client.BaseAddress!, "/posts/%2541").AbsoluteUri : "/posts/%2541";
            var response = await RawRequests.SendAsync(app, "GET", source);

            Assert.Equal(StatusCodes.Status302Found, response.Status);
            Assert.Equal(expected, response.Location);
            Assert.Equal(StatusCodes.Status200OK, (await RawRequests.SendAsync(app, "GET", Assert.IsType<string>(response.Location))).Status);
        }
    }

    public class CanonicalNotFoundRedirectTests
    {
        [Theory]
        [InlineData("/Posts/old", true, TrailingSlash.Ignore, "/new")]
        [InlineData("/posts/old/", true, TrailingSlash.Never, "/new")]
        [InlineData("/Posts/old/", true, TrailingSlash.Never, "/new")]
        [InlineData("/Posts/Old", true, TrailingSlash.Never, "/Posts/Old")]
        [InlineData("/Posts/old", false, TrailingSlash.Ignore, "/Posts/old")]
        [InlineData("/posts/old/", true, TrailingSlash.Ignore, "/posts/old/")]
        [InlineData("/Posts/old?view=full", true, TrailingSlash.Never, "/Posts/old?view=full")]
        public async Task RedirectThatCanonicalizesToTheSameAddress_IsTreatedAsAPass(
            string target, bool redirectLiteralCase, TrailingSlash trailingSlash, string expected)
        {
            await using var app = await TestApp.StartAsync(["app/posts/[slug]/page.tsx"],
                map: a => a.MapPageLoader("/posts/[slug]", (string slug) => slug == "Old" ? Page.Props() : Page.NotFound()),
                configure: o =>
                {
                    o.RedirectLiteralCase = redirectLiteralCase;
                    o.TrailingSlash = trailingSlash;
                },
                beforeNetjes: a => a
                    .MapNotFoundHandler(_ => Answer(NotFoundResponse.Redirect(target)))
                    .MapNotFoundHandler(_ => Answer(NotFoundResponse.Redirect("/new"))),
                pathBase: "/base",
                kestrel: true);

            var response = await RawRequests.SendAsync(app, "GET", "/base/posts/old");

            Assert.Equal(StatusCodes.Status302Found, response.Status);
            Assert.Equal("/base" + expected, response.Location);
        }

        [Fact]
        public async Task RedirectThatCanonicalizesAfterDroppingTheDefaultLocale_IsTreatedAsAPass()
        {
            await using var app = await TestApp.StartAsync(["app/[lang]/posts/[slug]/page.tsx"],
                map: a => a.MapPageLoader("/[lang]/posts/[slug]", () => Page.NotFound()),
                services: s => s.AddNetjesLocalization(o =>
                {
                    o.SupportedCultures = ["en", "nl"];
                    o.PrefixDefaultLocale = false;
                }),
                configure: o => o.TrailingSlash = TrailingSlash.Never,
                configureApp: a => a.UseNetjesLocalization(),
                beforeNetjes: a => a
                    .MapNotFoundHandler(_ => Answer(NotFoundResponse.Redirect("/en/Posts/old/")))
                    .MapNotFoundHandler(_ => Answer(NotFoundResponse.Redirect("/new"))),
                pathBase: "/base",
                kestrel: true);

            var response = await RawRequests.SendAsync(app, "GET", "/base/posts/old");

            Assert.Equal(StatusCodes.Status302Found, response.Status);
            Assert.Equal("/base/new", response.Location);
        }
    }

    public class CatchAllCanonicalNotFoundRedirectTests
    {
        [Fact]
        public async Task RedirectThatReturnsThroughMultipleSpellingRedirects_IsTreatedAsAPass()
        {
            await using var app = await TestApp.StartAsync(["app/posts/[...slug]/page.tsx"],
                map: a => a.MapPageLoader("/posts/[...slug]", () => Page.NotFound()),
                configure: o => o.TrailingSlash = TrailingSlash.Never,
                beforeNetjes: a => a
                    .MapNotFoundHandler(_ => Answer(NotFoundResponse.Redirect("/posts/old//")))
                    .MapNotFoundHandler(_ => Answer(NotFoundResponse.Redirect("/new"))),
                kestrel: true);

            var first = await RawRequests.SendAsync(app, "GET", "/posts/old//");
            Assert.Equal(StatusCodes.Status308PermanentRedirect, first.Status);
            Assert.Equal("/posts/old/", first.Location);

            var second = await RawRequests.SendAsync(app, "GET", "/posts/old/");
            Assert.Equal(StatusCodes.Status308PermanentRedirect, second.Status);
            Assert.Equal("/posts/old", second.Location);

            var response = await RawRequests.SendAsync(app, "GET", "/posts/old");
            Assert.Equal(StatusCodes.Status302Found, response.Status);
            Assert.Equal("/new", response.Location);
        }
    }

    public class NegotiatedNotFoundRedirectTests
    {
        [Fact]
        public async Task RedirectToLocaleNegotiatingRoot_WithPathScopedCookie_IsTreatedAsAPass()
        {
            await using var app = await TestApp.StartAsync(
                ["app/[lang]/page.tsx"],
                map: a =>
                {
                    a.MapPageLoader("/[lang]", (string lang) => lang == "en" ? Page.NotFound() : Page.Props());
                    a.MapLocaleRedirect();
                },
                services: s => s.AddNetjesLocalization(o =>
                {
                    o.SupportedCultures = ["en", "nl"];
                    o.LocaleCookie = "lang";
                }),
                configureApp: a => a.UseNetjesLocalization(),
                beforeNetjes: a => a
                    .MapNotFoundHandler(_ => Answer(NotFoundResponse.Redirect("/")))
                    .MapNotFoundHandler(_ => Answer(NotFoundResponse.Redirect("/new"))),
                kestrel: true);

            var cookies = new CookieContainer();
            cookies.Add(app.Client.BaseAddress!, new Cookie("lang", "nl", "/en"));
            using var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, CookieContainer = cookies })
            {
                BaseAddress = app.Client.BaseAddress,
            };
            client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");

            using var root = await client.GetAsync("/", Ct);
            Assert.Equal(HttpStatusCode.TemporaryRedirect, root.StatusCode);
            Assert.Equal("/en", root.Headers.Location?.OriginalString);

            using var missing = await client.GetAsync("/en", Ct);
            Assert.Equal(HttpStatusCode.Found, missing.StatusCode);
            Assert.Equal("/new", missing.Headers.Location?.OriginalString);
        }

        [Theory]
        [InlineData("/en", "en", "/new")]
        [InlineData("/en", "nl", "/new")]
        [InlineData("/nl", "en", "/new")]
        [InlineData("/old", "nl", "/")]
        public async Task RedirectToTheLocaleNegotiatingRoot_ChecksEveryLocale(string missingPath, string language, string expected)
        {
            await using var app = await TestApp.StartAsync(
                ["app/[lang]/page.tsx", "app/old/page.tsx"],
                map: a =>
                {
                    a.MapPageLoader("/[lang]", (string lang) => "/" + lang == missingPath ? Page.NotFound() : Page.Props());
                    a.MapPageLoader("/old", () => Page.NotFound());
                    a.MapLocaleRedirect();
                },
                services: s => s.AddNetjesLocalization(o => o.SupportedCultures = ["en", "nl"]),
                configureApp: a => a.UseNetjesLocalization(),
                beforeNetjes: a => a
                    .MapNotFoundHandler(_ => Answer(NotFoundResponse.Redirect("/")))
                    .MapNotFoundHandler(_ => Answer(NotFoundResponse.Redirect("/new"))),
                kestrel: true);

            var root = await RawRequests.SendAsync(app, "GET", "/", $"Accept-Language: {language}");
            Assert.Equal(StatusCodes.Status307TemporaryRedirect, root.Status);
            Assert.Equal("/" + language, root.Location);

            var response = await RawRequests.SendAsync(app, "GET", missingPath, $"Accept-Language: {language}");
            Assert.Equal(StatusCodes.Status302Found, response.Status);
            Assert.Equal(expected, response.Location);
        }
    }

    public class CanonicalRedirectEndpointTests
    {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task RedirectThatReturnsThroughASiblingCatchAll_IsTreatedAsAPass(bool anotherHostHasAShortCircuit)
        {
            await using var app = await TestApp.StartAsync(
                ["app/posts/[slug]/page.tsx", "app/posts/[...rest]/page.tsx"],
                map: a =>
                {
                    a.MapPageLoader("/posts/[slug]", () => Page.NotFound());
                    if (anotherHostHasAShortCircuit)
                    {
                        a.MapGet("/posts/{**other}", () => Results.Ok()).RequireHost("other.example").ShortCircuit();
                    }
                },
                configure: o => o.TrailingSlash = TrailingSlash.Never,
                beforeNetjes: a => a
                    .MapNotFoundHandler(_ => Answer(NotFoundResponse.Redirect("/posts/old//")))
                    .MapNotFoundHandler(_ => Answer(NotFoundResponse.Redirect("/new"))),
                kestrel: true);

            var first = await RawRequests.SendAsync(app, "GET", "/posts/old//");
            Assert.Equal(StatusCodes.Status308PermanentRedirect, first.Status);
            Assert.Equal("/posts/old/", first.Location);

            var second = await RawRequests.SendAsync(app, "GET", "/posts/old/");
            Assert.Equal(StatusCodes.Status308PermanentRedirect, second.Status);
            Assert.Equal("/posts/old", second.Location);

            var response = await RawRequests.SendAsync(app, "GET", "/posts/old");
            Assert.Equal(StatusCodes.Status302Found, response.Status);
            Assert.Equal("/new", response.Location);
        }

        [Fact]
        public async Task RedirectThroughDefaultLocaleRemoval_PreservesAnEscapedRouteValue()
        {
            await using var app = await TestApp.StartAsync(
                ["app/[lang]/posts/[slug]/page.tsx"],
                map: a => a.MapPageLoader("/[lang]/posts/[slug]", (string slug) => slug == "old%41" ? Page.NotFound() : Page.Props()),
                services: s => s.AddNetjesLocalization(o => o.PrefixDefaultLocale = false),
                configureApp: a => a.UseNetjesLocalization(),
                configure: o => o.TrailingSlash = TrailingSlash.Never,
                beforeNetjes: a => a
                    .MapNotFoundHandler(_ => Answer(NotFoundResponse.Redirect("/en/Posts/old%2541/")))
                    .MapNotFoundHandler(_ => Answer(NotFoundResponse.Redirect("/new"))),
                kestrel: true);

            var response = await RawRequests.SendAsync(app, "GET", "/posts/old%2541");

            Assert.Equal(StatusCodes.Status302Found, response.Status);
            Assert.Equal("/new", response.Location);
        }

        [Fact]
        public async Task ProbingAShortCircuitDestination_DoesNotExecuteIt()
        {
            var calls = 0;
            await using var app = await TestApp.StartAsync(
                ["app/old/page.tsx"],
                map: a =>
                {
                    a.MapPageLoader("/old", () => Page.NotFound());
                    a.MapGet("/new", () =>
                    {
                        calls++;
                        return Results.Ok();
                    }).ShortCircuit();
                },
                beforeNetjes: a => a.MapNotFoundHandler(_ => Answer(NotFoundResponse.Redirect("/new"))),
                kestrel: true);

            var response = await RawRequests.SendAsync(app, "GET", "/old");
            Assert.Equal(StatusCodes.Status302Found, response.Status);
            Assert.Equal("/new", response.Location);
            Assert.Equal(0, calls);

            var destination = await RawRequests.SendAsync(app, "GET", "/new");
            Assert.Equal(StatusCodes.Status200OK, destination.Status);
            Assert.Equal(1, calls);
        }

        [Theory]
        [InlineData(3, false)]
        [InlineData(8, true)]
        public async Task RedirectThatDoesNotReturnToTheSource_OnlyFollowsABoundedChain(int slashes, bool exceedsLimit)
        {
            var target = "/posts/another" + new string('/', slashes);
            await using var app = await TestApp.StartAsync(
                ["app/old/page.tsx", "app/posts/[...rest]/page.tsx"],
                map: a => a.MapPageLoader("/old", () => Page.NotFound()),
                configure: o => o.TrailingSlash = TrailingSlash.Never,
                beforeNetjes: a => a
                    .MapNotFoundHandler(_ => Answer(NotFoundResponse.Redirect(target)))
                    .MapNotFoundHandler(_ => Answer(NotFoundResponse.Redirect("/new"))),
                kestrel: true);

            var response = await RawRequests.SendAsync(app, "GET", "/old");

            Assert.Equal(StatusCodes.Status302Found, response.Status);
            Assert.Equal(exceedsLimit ? "/new" : target, response.Location);
        }
    }

    public class MissingAddressRegressionTests
    {
        [Theory]
        [InlineData(false, HttpStatusCode.NotFound, null, 0)]
        [InlineData(true, HttpStatusCode.Found, "/new", 1)]
        public async Task FallbackAuthorization_OnlyDispatchesIfTheRequestWasAllowed(
            bool allowed, HttpStatusCode status, string? location, int expectedCalls)
        {
            var calls = 0;
            await using var app = new HookApp(
                pipeline: a => a.MapNotFoundHandler(_ =>
                {
                    calls++;
                    return Answer(NotFoundResponse.Redirect("/new"));
                }),
                services: s =>
                {
                    s.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAssertion(_ => allowed).Build());
                    s.AddSingleton<IAuthorizationMiddlewareResultHandler, MaskDenial>();
                },
                afterNetjes: a => a.UseAuthorization());
            using var client = CreateClient(app);

            using var response = await client.GetAsync("/private.html", Ct);

            Assert.Equal(status, response.StatusCode);
            Assert.Equal(location, response.Headers.Location?.OriginalString);
            Assert.Empty(await response.Content.ReadAsStringAsync(Ct));
            Assert.Equal(expectedCalls, calls);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public async Task LoaderFilterThatMasksDenial_TheHookDoesNotRun(bool inGroup, bool afterLoader)
        {
            var loads = 0;
            var calls = 0;
            await using var app = new HookApp(
                pipeline: a => a.MapNotFoundHandler(_ =>
                {
                    calls++;
                    return Answer(NotFoundResponse.Redirect("/new"));
                }),
                map: a =>
                {
                    var group = a.MapGroup("");
                    var loader = group.MapPageLoader("/private", () =>
                    {
                        loads++;
                        return Page.Props();
                    });
                    IEndpointConventionBuilder filter = inGroup ? group : loader;
                    filter.AddEndpointFilter(async (http, next) =>
                    {
                        if (afterLoader)
                        {
                            await next(http);
                        }

                        return Page.NotFound();
                    });
                },
                files: ["app/private/page.tsx"]);
            using var client = CreateClient(app);

            using var response = await client.GetAsync("/private", Ct);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Null(response.Headers.Location);
            Assert.Equal(afterLoader ? 1 : 0, loads);
            Assert.Equal(0, calls);
        }

        [Theory]
        [InlineData("/status/{0}.html", false)]
        [InlineData("/status/{0}", false)]
        [InlineData("/status/404", true)]
        public async Task FrameworkReExecution_TheHookDoesNotRun(string statusPath, bool handleException)
        {
            var calls = 0;
            await using var app = new HookApp(
                pipeline: a =>
                {
                    if (handleException)
                    {
                        a.UseExceptionHandler(new ExceptionHandlerOptions
                        {
                            ExceptionHandlingPath = statusPath,
                            AllowStatusCode404Response = true,
                        });
                    }
                    else
                    {
                        a.UseStatusCodePagesWithReExecute(statusPath);
                    }

                    a.MapNotFoundHandler(_ =>
                    {
                        calls++;
                        return Answer(NotFoundResponse.Redirect("/new"));
                    });
                },
                map: a => a.MapGet("/api/missing", () => handleException
                    ? throw new InvalidOperationException("The endpoint failed.")
                    : Results.NotFound()));
            using var client = CreateClient(app);

            using var response = await client.GetAsync("/api/missing", Ct);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Null(response.Headers.Location);
            Assert.Equal(0, calls);
        }

        [Theory]
        [InlineData("/posts/Old", "/posts/old")]
        [InlineData("/posts/one%2Ftwo", "/posts/one/two")]
        public async Task RedirectToADistinctAddress_PreservesRouteValuesAndSeparators(string source, string destination)
        {
            await using var app = new HookApp(
                pipeline: a => a.MapNotFoundHandler(_ => Answer(NotFoundResponse.Redirect(destination))),
                map: a => a.MapPageLoader("/posts/[slug]", (string slug) => slug == "old" ? Page.Props() : Page.NotFound()),
                files: ["app/posts/[slug]/page.tsx", "app/posts/one/two/page.tsx"]);
            using var client = CreateClient(app);

            using var response = await client.GetAsync(source, Ct);

            Assert.Equal(HttpStatusCode.Found, response.StatusCode);
            Assert.Equal(destination, response.Headers.Location?.OriginalString);
            using var next = await client.GetAsync(destination, Ct);
            Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        }

        [Fact]
        public async Task AbortedLoaderHook_DoesNotFailOrPopulateTheOutputCache()
        {
            using var leaving = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            await using var app = new HookApp(
                pipeline: a => a.MapNotFoundHandler(async http =>
                {
                    if (Interlocked.Increment(ref calls) == 1)
                    {
                        // Model an abort on the server while keeping the test transport open to observe the outcome.
                        http.RequestAborted = leaving.Token;
                        started.SetResult();
                        await Task.Delay(Timeout.Infinite, http.RequestAborted);
                    }

                    return NotFoundResponse.Redirect("/new", allowCaching: true);
                }),
                map: a => a.MapPageLoader("/[slug]", () => Page.NotFound()).CachePage(TimeSpan.FromMinutes(1)),
                files: ["app/[slug]/page.tsx"],
                services: s => s.AddOutputCache(),
                afterNetjes: a => a.UseOutputCache());
            using var client = CreateClient(app);
            client.DefaultRequestHeaders.Add(NetjesHeaders.Data, "1");

            var first = client.GetAsync("/old", Ct);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
            var second = client.GetAsync("/old", Ct);
            await leaving.CancelAsync();

            using var aborted = await first.WaitAsync(TimeSpan.FromSeconds(5), Ct);
            using var response = await second.WaitAsync(TimeSpan.FromSeconds(5), Ct);
            Assert.Empty(await aborted.Content.ReadAsStringAsync(Ct));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("/new", (string?)JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!["location"]);
            Assert.Equal(2, calls);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Gone_SkipsFrameworkStatusCodePages(bool reExecute)
        {
            var statusPageCalls = 0;
            await using var app = new HookApp(
                pipeline: a =>
                {
                    if (reExecute)
                    {
                        a.UseStatusCodePagesWithReExecute("/status/{0}");
                    }
                    else
                    {
                        a.UseStatusCodePages();
                    }

                    a.MapNotFoundHandler(_ => Answer(NotFoundResponse.Gone()));
                },
                map: a => a.MapGet("/status/410", () =>
                {
                    statusPageCalls++;
                    return Results.Text("Status page");
                }));
            using var client = CreateClient(app);

            using var response = await client.GetAsync("/retired", Ct);

            Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
            Assert.Empty(await response.Content.ReadAsStringAsync(Ct));
            Assert.Equal(0, statusPageCalls);
        }

        [Theory]
        [InlineData("/new", "/caf%C3%A9/new")]
        [InlineData("/caf%C3%A9/new", "/caf%C3%A9/new")]
        [InlineData("/caf%c3%a9?from=old", "/caf%c3%a9?from=old")]
        public async Task RelativeRedirect_WithAnEscapedBasePath_PrefixesOnlyOnce(string destination, string location)
        {
            await using var app = new HookApp(pipeline: a =>
            {
                a.UsePathBase("/café");
                a.MapNotFoundHandler(_ => Answer(NotFoundResponse.Redirect(destination)));
            });
            using var client = CreateClient(app);

            using var response = await client.GetAsync("/caf%C3%A9/old", Ct);

            Assert.Equal(HttpStatusCode.Found, response.StatusCode);
            Assert.Equal(location, response.Headers.Location?.OriginalString);
        }

        [Theory]
        [InlineData("/en/story/old?q=1", "/base/story/new")]
        [InlineData("http://localhost/base/EN/story/old?q=1#same", "/base/story/new")]
        [InlineData("/en/story/old?q=2", "/base/en/story/old?q=2")]
        public async Task DefaultLocaleRedirect_OnlyPassesWhenCanonicalizationReturnsToTheSource(string target, string location)
        {
            await using var app = new HookApp(
                pipeline: a =>
                {
                    a.UsePathBase("/base");
                    a.MapNotFoundHandler(_ => Answer(NotFoundResponse.Redirect(target)));
                    a.MapNotFoundHandler(_ => Answer(NotFoundResponse.Redirect("/story/new")));
                },
                map: a => a.MapPageLoader("/[lang]/story/[slug]", (int q) => q == 2 ? Page.Props() : Page.NotFound()),
                files: ["app/[lang]/story/[slug]/page.tsx"],
                services: s => s.AddNetjesLocalization(o =>
                {
                    o.SupportedCultures = ["en", "nl"];
                    o.PrefixDefaultLocale = false;
                }),
                afterNetjes: a => a.UseNetjesLocalization());
            using var client = CreateClient(app);

            using var prefixed = await client.GetAsync("/base/en/story/old?q=1", Ct);
            Assert.Equal(HttpStatusCode.PermanentRedirect, prefixed.StatusCode);
            Assert.Equal("/base/story/old?q=1", prefixed.Headers.Location?.OriginalString);

            using var response = await client.GetAsync("/base/story/old?q=1", Ct);

            Assert.Equal(HttpStatusCode.Found, response.StatusCode);
            Assert.Equal(location, response.Headers.Location?.OriginalString);
        }

        private sealed class MaskDenial : IAuthorizationMiddlewareResultHandler
        {
            public Task HandleAsync(RequestDelegate next, HttpContext http, AuthorizationPolicy policy, PolicyAuthorizationResult result)
            {
                if (result.Succeeded)
                {
                    return next(http);
                }

                http.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            }
        }
    }
}

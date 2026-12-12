using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Netjes;
using Netjes.Images;
using Netjes.Rendering;
using Netjes.Routing;

namespace Microsoft.AspNetCore.Builder;

/// <summary>Adds Netjes to the middleware pipeline.</summary>
public static class NetjesApplicationBuilderExtensions
{
    /// <summary>
    /// Adds a handler for a missing page. Handlers run in registration order until one returns a
    /// <see cref="NotFoundResponse"/>. A handler that returns <see langword="null"/> passes.
    /// Register on the same application builder as <see cref="UseNetjes"/>.
    /// </summary>
    public static IApplicationBuilder MapNotFoundHandler(
        this IApplicationBuilder app, Func<HttpContext, ValueTask<NotFoundResponse?>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        NotFoundHandlers.For(app).Add(handler);
        return app;
    }

    /// <summary>
    /// Serves static files (public/ in development, the client build in production), adds routing, and renders
    /// the nearest <c>error.tsx</c> for exceptions thrown by pages. Call it before authentication and authorization.
    /// Middleware registered before it does not run again when a failed no-JavaScript form post renders its page.
    /// Every response that passes through it gets <c>X-Content-Type-Options: nosniff</c>, static files, client payloads,
    /// output-cache answers and the app's own endpoints included, unless the response has that header when it starts;
    /// a response that middleware registered before it writes without passing the request on does not.
    /// <c>Netjes:SecurityHeaders:Enabled</c> set to false turns that off (<see cref="NetjesOptions.SecurityHeaders"/>).
    /// A <c>text/event-stream</c> response that passes through it gets <c>X-Accel-Buffering: no</c>, unless it has a value
    /// of its own, and <c>no-transform</c> in its <c>Cache-Control</c>, so a proxy passes each event on as it is written.
    /// Last, after routing, a <c>GET</c> or <c>HEAD</c> for a page, or for the <c>/robots.txt</c> or <c>/sitemap.xml</c>
    /// that <c>MapRobotsTxt</c> and <c>MapSitemap</c> map, in another case of its literal segments gets a 308 to its
    /// spelling, or a client navigation to a page a redirect payload (<see cref="NetjesOptions.RedirectLiteralCase"/>),
    /// and so does one with a trailing slash under <see cref="TrailingSlash.Never"/>, before the output cache could
    /// store it.
    /// </summary>
    public static IApplicationBuilder UseNetjes(this IApplicationBuilder app)
    {
        var context = app.ApplicationServices.GetRequiredService<NetjesContext>();
        PagesFolder.ThrowIfItHasPageFiles(context);
        PageCacheStore.DecorateMiddlewareStore(app);
        var time = app.ApplicationServices.GetRequiredService<TimeProvider>();
        // Lets a failed no-JavaScript form post render the form's page in the same request.
        var reExecute = new ReExecute();
        app.Use((http, next) =>
        {
            http.Features.Set(reExecute);
            return next(http);
        });
        // Ahead of the static files and everything else Netjes adds, so no response that passes through here goes without.
        if (context.Options.SecurityHeaders.Enabled)
        {
            app.Use(NoSniff);
        }

        // Ahead of routing, so its response-start callback sees the headers of the endpoint and of later middleware.
        app.Use(StreamedResponses.EventStreamHeaders);
        // Runs outside output caching, so even a cached payload is sent with the current server time.
        app.Use((http, next) =>
        {
            if (http.Request.Headers.ContainsKey(NetjesHeaders.Data))
            {
                http.Response.OnStarting(() =>
                {
                    http.Response.Headers[NetjesHeaders.ServerTime] = time.GetUtcNow().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
                    return Task.CompletedTask;
                });
            }

            return next(http);
        });
        // Outside output caching too, so a cached page carries the current visitor's offline scope, and as early, so the
        // scope is set after the response-start callbacks of everything that runs later.
        app.Use(app.ApplicationServices.GetRequiredService<OfflinePages>().InvokeAsync);
        var socialImages = app.ApplicationServices.GetRequiredService<MetadataFiles>().SocialImages;
        app.Use(socialImages.Middleware);
        // Commands like `netjes generate` run before any build, so they need no manifest either.
        if (context.ScansPageFiles)
        {
            if (Directory.Exists(context.PublicDirectory))
            {
                app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(context.PublicDirectory) });
            }

            ServeMetadataFiles(app, context);
        }
        else
        {
            // Fail at startup, with instructions, rather than on the first request.
            try
            {
                _ = app.ApplicationServices.GetRequiredService<ViteManifestProvider>().Manifest;
            }
            catch (NetjesStartupException failure) when (context.IsTheProgram)
            {
                UnhandledStartupFailure.ExitIfUnhandled(failure, app.ApplicationServices, typeof(ViteManifestProvider).FullName!);
                throw;
            }
            // Vite's build metadata (.vite/manifest.json) lives inside the served folder; the file provider's dot-file
            // filter checks only the file name, not directory segments. Check every segment on both separators: the
            // provider trims leading slashes ("//.vite") and, on Windows, also splits on backslashes.
            app.Use((http, next) =>
            {
                if (socialImages.IsBuildSource(http.Request.Path.Value ?? "")
                    || (http.Request.Path.Value ?? "").Split('/', '\\').Contains(".vite", StringComparer.OrdinalIgnoreCase))
                {
                    http.Response.StatusCode = 404;
                    return Task.CompletedTask;
                }

                return next(http);
            });
            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = new PhysicalFileProvider(context.ClientDist),
                OnPrepareResponse = static file =>
                {
                    // Vite puts content-hashed files under /assets; they never change once built.
                    if (file.Context.Request.Path.StartsWithSegments("/assets"))
                    {
                        file.Context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
                    }
                },
            });
        }

        // Before routing, so the no-store Netjes forces on some responses (NoStore) is applied after the response-start
        // callbacks of loaders, actions and later middleware.
        app.Use(NoStore.KeepForced);
        // A re-executed request starts at routing and goes on only to a page.
        app.Use(reExecute.StartHere);
        app.UseRouting();
        var routeProbe = new RouteProbe(app.ApplicationServices.GetService<ShortCircuitRoutes>()
            ?? new ShortCircuitRoutes(app.ApplicationServices.GetRequiredService<EndpointDataSource>()), reExecute);
        app.Use(RouteProbe.StopAfterRouting);
        // First after routing, which it may run again: the locale redirects and the unprefixed default locale.
        LocaleRouting? localeRouting = null;
        if (app.ApplicationServices.GetService<LocalizationMarker>() is { } localization)
        {
            var options = app.ApplicationServices.GetRequiredService<IOptions<NetjesLocalizationOptions>>().Value;
            localeRouting = new LocaleRouting(options, localization, routeProbe);
            localization.Routing = localeRouting;
            app.Use(localeRouting.InvokeAsync);
        }

        app.Use(ReExecute.PagesOnly);
        // Ahead of authentication, the output cache and the endpoint: a redirect's URL that no page answers is loaded as
        // a document instead, and its endpoint runs then.
        app.Use(RedirectTargets.InvokeAsync);
        var spellings = OtherSpellings.AreRedirected(context) ? new OtherSpellings(context) : null;
        app.UseMiddleware<PageErrorMiddleware>(NotFoundHandlers.For(app), new CanonicalRedirects(routeProbe, localeRouting, spellings));
        // Last: it reads the endpoint routing chose, and answers ahead of the output cache, authentication and the page.
        if (spellings is not null)
        {
            app.Use(spellings.InvokeAsync);
        }

        var generatedImages = app.ApplicationServices.GetRequiredService<GeneratedSocialImages>();
        generatedImages.Routing = routeProbe;
        app.Use(generatedImages.PrepareAsync);
        app.Use(ImageEndpoint.CompleteSourceWorkAsync);
        return app;
    }

    /// <summary>
    /// In development, the metadata files at the root of the app directory, at the site root (ADR 0072): those names and
    /// nothing else, never a general file server over <c>app/</c>, and only as written (no percent-encoded spelling).
    /// A file of the same name in <c>public/</c> would shadow one of them, and stops the start; the build fails on it
    /// too. In production the build has copied them into the client build, which the static files serve.
    /// </summary>
    private static void ServeMetadataFiles(IApplicationBuilder app, NetjesContext context)
    {
        var appRoot = MetadataFiles.AppRoot(context);
        if (!Directory.Exists(appRoot))
        {
            return;
        }

        var root = context.Root;
        // Checked once, as the app starts; the files are served whether or not there are any yet, so one added while
        // the app runs is served as its link appears.
        foreach (var name in MetadataFiles.NamesIn(appRoot))
        {
            if (File.Exists(Path.Combine(context.PublicDirectory, name)))
            {
                throw new NetjesStartupException(
                    $"'{Path.GetRelativePath(root, Path.Combine(context.PublicDirectory, name))}' and '{Path.GetRelativePath(root, Path.Combine(appRoot, name))}' " +
                    $"are both served at /{name}. Keep one: the file in the app directory is linked from every page, the one in public/ only served.");
            }
        }

        var files = app.ApplicationServices.GetRequiredService<MetadataFiles>();
        var options = new StaticFileOptions { FileProvider = files.DevelopmentFiles(), ContentTypeProvider = new MetadataFiles.ContentTypes() };
        app.UseWhen(MetadataFiles.IsPlainRequest, branch => branch.UseStaticFiles(options));
    }

    /// <summary>
    /// Under a policy such as <c>script-src 'self'</c>, any response from the app's origin can be loaded as a script or
    /// a stylesheet; nosniff makes the browser refuse one whose Content-Type says otherwise. Added as the response
    /// starts, after the response-start callbacks of the endpoint and of later middleware, and only when the header is
    /// not there by then: the app's own value wins, and an output-cache answer, which may carry it among its stored
    /// headers, gets it once.
    /// </summary>
    private static Task NoSniff(HttpContext http, RequestDelegate next)
    {
        http.Response.OnStarting(static state =>
        {
            ((HttpResponse)state).Headers.TryAdd(HeaderNames.XContentTypeOptions, "nosniff");
            return Task.CompletedTask;
        }, http.Response);
        return next(http);
    }
}

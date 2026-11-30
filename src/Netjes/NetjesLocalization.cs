using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Localization.Routing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Netjes;
using Netjes.Rendering;
using Netjes.Routing;

namespace Netjes
{
    /// <summary>Locale routing, like Next.js's i18n: a <c>[lang]</c> folder in the URL decides the request culture.</summary>
    public sealed class NetjesLocalizationOptions
    {
        /// <summary>Culture names, e.g. <c>en</c>, <c>nl</c>. The first is the default.</summary>
        public string[] SupportedCultures { get; set; } = ["en"];

        /// <summary>The route parameter holding the locale: <c>app/[lang]/...</c>.</summary>
        public string RouteParameter { get; set; } = "lang";

        /// <summary>
        /// Whether the default culture is in the URL too (<c>/en/about</c>), as every other culture is. True by default.
        /// False puts the default culture's pages at the URL without the locale (<c>/about</c>), runs them with that
        /// URL's own loader, actions, authorization and conventions, and answers <c>/en/about</c> with a permanent
        /// redirect to <c>/about</c>, so each page has one URL.
        /// </summary>
        public bool PrefixDefaultLocale { get; set; } = true;

        /// <summary>Generate alternate-language links for localized pages and the sitemap. True by default.</summary>
        public bool Alternates { get; set; } = true;

        /// <summary>
        /// The name of a cookie that holds the visitor's chosen culture (<c>nl</c>), which the locale redirects of
        /// <c>MapLocaleRedirect</c> follow ahead of <c>Accept-Language</c>. Null (the default) reads no cookie. Netjes
        /// only reads it: the app sets it, from a language switcher, say.
        /// </summary>
        public string? LocaleCookie { get; set; }
    }

    /// <summary>
    /// Set when localization is on: lets the renderer send the locale and the document's <c>lang</c>, and holds whether
    /// <c>MapLocaleRedirect</c> was called, which <c>UseNetjes</c>, mapped before it, reads at request time.
    /// </summary>
    internal sealed class LocalizationMarker
    {
        private volatile bool _redirects;

        public LocaleRouting? Routing { get; set; }

        public bool Redirects
        {
            get => _redirects;
            set => _redirects = value;
        }
    }

    internal sealed class LocaleRedirectMetadata;
}

namespace Microsoft.Extensions.DependencyInjection
{
    /// <summary>Registers route-driven localization.</summary>
    public static class NetjesLocalizationServiceCollectionExtensions
    {
        /// <summary>
        /// Request localization driven by a <c>[lang]</c> route segment only, with <c>CultureInfo.CurrentCulture</c>/
        /// <c>CurrentUICulture</c> set for loaders, <c>useLocale()</c> on the client and the page's <c>&lt;html lang&gt;</c>.
        /// Pages outside the segment get the default culture: their URL names no locale, so taking one from a cookie or
        /// Accept-Language would let an output-cached copy serve the first visitor's language to everyone. (Add those
        /// providers to <c>RequestLocalizationOptions</c> yourself if those pages are not cached, and vary by them.)
        /// Pair with <c>app.UseNetjesLocalization()</c> after <c>UseNetjes()</c>.
        /// </summary>
        public static IServiceCollection AddNetjesLocalization(this IServiceCollection services, Action<NetjesLocalizationOptions>? configure = null)
        {
            var options = services.AddOptions<NetjesLocalizationOptions>();
            if (configure is not null)
            {
                options.Configure(configure);
            }

            services.AddSingleton<LocalizationMarker>();
            services.AddSingleton<ShortCircuitRoutes>();
            services.AddHostedService<UnprefixedLocaleCheck>();
            services.AddOptions<RequestLocalizationOptions>().Configure<IOptions<NetjesLocalizationOptions>>((localization, netjes) =>
            {
                var cultures = netjes.Value.SupportedCultures.Select(c => new CultureInfo(c)).ToList();
                localization.DefaultRequestCulture = new RequestCulture(cultures[0]);
                localization.SupportedCultures = cultures;
                localization.SupportedUICultures = cultures;
                // Finding a parent creates a culture for each name a client sends (cached by the runtime for good):
                // list nl-BE as well as nl if both should match.
                localization.FallBackToParentCultures = false;
                localization.FallBackToParentUICultures = false;
                localization.RequestCultureProviders =
                [
                    new RouteDataRequestCultureProvider { RouteDataStringKey = netjes.Value.RouteParameter, UIRouteDataStringKey = netjes.Value.RouteParameter },
                ];
            });
            return services;
        }
    }
}

namespace Microsoft.AspNetCore.Builder
{
    /// <summary>Adds route-driven localization to the pipeline, and maps the locale redirect.</summary>
    public static class NetjesLocalizationApplicationBuilderExtensions
    {
        /// <summary>
        /// Sets the request culture from the <c>[lang]</c> segment (it needs routing, so call it after <c>UseNetjes()</c>).
        /// Any endpoint whose route has the locale parameter answers 404 for a locale the app does not support (pages
        /// render the not-found page in the default culture), and gets a supported one in its configured case.
        /// </summary>
        public static IApplicationBuilder UseNetjesLocalization(this IApplicationBuilder app)
        {
            var options = app.ApplicationServices.GetRequiredService<IOptions<NetjesLocalizationOptions>>().Value;
            var defaultCulture = app.ApplicationServices.GetRequiredService<IOptions<RequestLocalizationOptions>>().Value.DefaultRequestCulture;
            app.Use(async (http, next) =>
            {
                if (http.Request.RouteValues.TryGetValue(options.RouteParameter, out var value) && value is string locale)
                {
                    var configured = options.SupportedCultures.FirstOrDefault(c => string.Equals(c, locale, StringComparison.OrdinalIgnoreCase));
                    // Every endpoint that binds the locale, not only pages: request localization would look the raw name
                    // up as a culture, and the runtime keeps each culture it finds for the life of the process.
                    if (configured is null)
                    {
                        if (http.GetEndpoint()?.Metadata.GetMetadata<Netjes.Routing.PageEndpointMetadata>() is not null)
                        {
                            // Request localization never runs for it: render in the app's default culture, not the server's.
                            http.Features.Set<IRequestCultureFeature>(new RequestCultureFeature(defaultCulture, provider: null));
                            CultureInfo.CurrentCulture = defaultCulture.Culture;
                            CultureInfo.CurrentUICulture = defaultCulture.UICulture;
                            await http.RequestServices.GetRequiredService<PageRenderer>().RenderNotFoundAsync(http);
                        }
                        else
                        {
                            http.Response.StatusCode = StatusCodes.Status404NotFound;
                        }

                        return;
                    }

                    // Loaders, params.lang and layout keys get the configured name, whatever case the URL used.
                    http.Request.RouteValues[options.RouteParameter] = configured;
                }

                await next(http);
            });
            return app.UseRequestLocalization();
        }

        /// <summary>
        /// Sends visitors to their locale where the URL names none. Their locale is the supported culture the cookie
        /// <see cref="NetjesLocalizationOptions.LocaleCookie"/> names holds, else the best supported one for the
        /// browser's Accept-Language (an <c>nl-BE</c> browser gets <c>nl-BE</c>, else <c>nl</c>), else the default.
        /// With <see cref="NetjesLocalizationOptions.PrefixDefaultLocale"/> (the default), it answers GET and HEAD for
        /// <c>/</c> with a 307 to the locale, e.g. <c>/nl</c>, and every other GET or HEAD without a locale and without
        /// a file extension that a localized page answers once the locale is in front (<c>/about</c> for
        /// <c>app/[lang]/about/page.tsx</c>) with a 307 there, query string kept; a client navigation gets a redirect
        /// payload. Without the default prefix, it maps nothing at <c>/</c>, which is the default culture's home: a URL
        /// without a locale renders in the default culture, unless the visitor's locale is another, which gets a 307 to
        /// that locale's URL. Every answer varies on Accept-Language, and on Cookie with a locale cookie. The app's own
        /// endpoints, non-localized pages and other methods than GET and HEAD are never redirected.
        /// </summary>
        public static IEndpointConventionBuilder MapLocaleRedirect(this IEndpointRouteBuilder endpoints)
        {
            // UseNetjes, mapped before this, reads it at request time.
            if (endpoints.ServiceProvider.GetService<LocalizationMarker>() is { } marker)
            {
                marker.Redirects = true;
            }

            if (!endpoints.ServiceProvider.GetRequiredService<IOptions<NetjesLocalizationOptions>>().Value.PrefixDefaultLocale)
            {
                // "/" is the default culture's home, which an endpoint here would shadow.
                return new NoEndpoints();
            }

            // HEAD too: with GET alone, a HEAD for / would go to whatever else matches it, the not-found page in a
            // localized app.
            return endpoints.MapMethods("/", [HttpMethods.Get, HttpMethods.Head], (HttpContext http, IOptions<NetjesLocalizationOptions> options) =>
            {
                var preferred = LocaleNegotiation.Negotiate(http, options.Value);
                LocaleNegotiation.Vary(http, options.Value);
                // As every locale redirect: the query string kept, a client navigation answered with a redirect payload,
                // and nothing sent that could lead off the site (a base path from a header, say).
                var location = SafeLocation.Escape($"{http.Request.PathBase.Value}/{preferred}") + http.Request.QueryString.Value;
                if (!SafeLocation.StaysOnTheSite(location))
                {
                    http.Response.StatusCode = StatusCodes.Status404NotFound;
                    return Task.CompletedTask;
                }

                return http.RequestServices.GetRequiredService<PageRenderer>().RedirectToAsync(http, location, permanent: false);
            }).WithDisplayName("Netjes locale redirect").WithMetadata(NetjesEndpointMetadata.Instance, new LocaleRedirectMetadata());
        }

        /// <summary>The conventions of an endpoint that is not mapped: there is none to apply them to.</summary>
        private sealed class NoEndpoints : IEndpointConventionBuilder
        {
            public void Add(Action<EndpointBuilder> convention)
            {
            }

            public void Finally(Action<EndpointBuilder> finallyConvention)
            {
            }
        }
    }
}

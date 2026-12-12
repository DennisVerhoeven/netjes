using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using Netjes.Routing;
using Netjes.TypeGen;

namespace Netjes.Rendering;

/// <summary>Builds images from the owning endpoints' final metadata, without invoking those endpoints.</summary>
internal sealed class GeneratedImageEndpoints(GeneratedSocialImages images, IRouteTableProvider routes,
    IServiceProvider services) : EndpointDataSource, IEndpointRouteBuilder
{
    private static readonly HttpMethodMetadata ReadMethods = new([HttpMethods.Get, HttpMethods.Head]);
    private IEndpointRouteBuilder? _app;

    // Keep minimal API image loaders in their own source, so reading the app's built page metadata cannot build images
    // recursively. ASP.NET still binds the image loaders and applies their own attributes, conventions and filters.
    ICollection<EndpointDataSource> IEndpointRouteBuilder.DataSources { get; } = new List<EndpointDataSource>();
    IServiceProvider IEndpointRouteBuilder.ServiceProvider => services;
    IApplicationBuilder IEndpointRouteBuilder.CreateApplicationBuilder() => _app!.CreateApplicationBuilder();

    internal void AttachTo(IEndpointRouteBuilder app)
    {
        if (!app.DataSources.Contains(this))
        {
            app.DataSources.Add(this);
        }

        _app ??= app;
    }

    public override IChangeToken GetChangeToken() => routes.GetChangeToken();

    public override IReadOnlyList<Endpoint> Endpoints
    {
        get
        {
            if (_app is null || images.Current.Count == 0)
            {
                return [];
            }

            var owners = _app.DataSources.Where(source => source != this).SelectMany(source => source.Endpoints)
                .Where(endpoint => endpoint.Metadata.GetMetadata<PageRouteMetadata>() is { } page
                    && (page.IsLoader || endpoint.Metadata.GetMetadata<PageActionMetadata>() is null))
                .ToDictionary(endpoint => endpoint.Metadata.GetMetadata<PageRouteMetadata>()!.Pattern, StringComparer.Ordinal);

            var mapped = ((IEndpointRouteBuilder)this).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>();
            var unmapped = images.Current.Where(image => !images.IsMapped(image)).SelectMany(images.RoutesFor)
                .Select(route => new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse(route.Template), 0,
                    new EndpointMetadataCollection(ReadMethods, route), DisplayName(route)));
            var endpoints = new List<Endpoint>();
            foreach (var endpoint in mapped.Concat(unmapped))
            {
                var route = endpoint.Metadata.GetMetadata<GeneratedSocialImages.ImageRoute>()!;
                if (owners.TryGetValue(route.Page.Pattern, out var owner))
                {
                    endpoints.Add(Build(endpoint, owner, route));
                }
            }

            return endpoints;
        }
    }

    internal static string DisplayName(GeneratedSocialImages.ImageRoute route) =>
        $"Generated social image {route.Image.Pattern} for {route.Page.Pattern}";

    internal sealed record Owner(PageRouteMetadata Page);

    private RouteEndpoint Build(RouteEndpoint image, Endpoint owner, GeneratedSocialImages.ImageRoute route)
    {
        var metadata = owner.Metadata.Where(Inherits).Concat(image.Metadata).ToList();
        metadata.Add(NetjesEndpointMetadata.Instance);
        metadata.Add(new Owner(owner.Metadata.GetMetadata<PageRouteMetadata>()!));
        var loader = new Loader(images.IsMapped(route.Image) ? image.RequestDelegate : null);
        metadata.Add(new CachePolicy(loader, metadata.OfType<IOutputCachePolicy>().LastOrDefault(),
            metadata.OfType<OutputCacheAttribute>().LastOrDefault() is not null));
        return new RouteEndpoint(async http =>
        {
            if (!GeneratedSocialImages.RequirePreparedRequest(http))
            {
                return;
            }

            if (await loader.LoadAsync(http) is { } result)
            {
                await images.ExecuteAsync(http, route.Image, result);
            }
            else if (!http.Response.HasStarted)
            {
                NoStore.Force(http, "private, no-store");
            }
        }, image.RoutePattern, image.Order, new EndpointMetadataCollection(metadata), image.DisplayName);
    }

    // Neither the page's endpoint identity nor its handler signature is inherited by the image.
    private static bool Inherits(object metadata) => metadata is not (PageEndpointMetadata or PageRouteMetadata
        or PagePropsMetadata or MethodInfo or IParameterBindingMetadata or IAcceptsMetadata or IProducesResponseTypeMetadata
        or IHttpMethodMetadata or IEndpointNameMetadata or IRouteNameMetadata)
        && metadata.GetType().FullName != "Microsoft.AspNetCore.Routing.ShortCircuit.ShortCircuitMetadata";

    private sealed class Loader(RequestDelegate? invoke)
    {
        internal async ValueTask<PageResult?> LoadAsync(HttpContext http)
        {
            if (invoke is null)
            {
                return Page.Props().Inner;
            }

            var prepared = http.Features.Get<GeneratedSocialImages.PreparedRequest>()!;
            if (!prepared.Loaded)
            {
                await invoke(http);
                prepared.Loaded = true;
            }

            return prepared.Result;
        }
    }

    // The loader runs once on the real request, before cache lookup on a public endpoint, or in the endpoint if
    // output caching is off. Uncacheable requests leave the loader to the endpoint, after authorization middleware.
    private sealed class CachePolicy(Loader loader, IOutputCachePolicy? inner, bool hasCacheAttribute) : IOutputCachePolicy
    {
        private const string BypassReason = "netjes-social-image-uncacheable";

        public async ValueTask CacheRequestAsync(OutputCacheContext context, CancellationToken cancellation)
        {
            if (inner is not null)
            {
                await inner.CacheRequestAsync(context, cancellation);
            }

            var http = context.HttpContext;
            if (!GeneratedSocialImages.CanUseSharedCache(http)
                || (hasCacheAttribute || context.AllowCacheLookup || context.AllowCacheStorage)
                && (!GeneratedSocialImages.CanRender(await loader.LoadAsync(http)) || http.Response.HasStarted
                    || http.Response.Headers.ContainsKey(HeaderNames.SetCookie)))
            {
                context.EnableOutputCaching = context.AllowCacheLookup = context.AllowCacheStorage = context.AllowLocking = false;
                // ASP.NET applies an OutputCacheAttribute after the endpoint policy, so also keep it off the public key.
                if (hasCacheAttribute)
                {
                    CacheBypass.Apply(context, BypassReason);
                }
            }
        }

        public ValueTask ServeFromCacheAsync(OutputCacheContext context, CancellationToken cancellation) =>
            inner?.ServeFromCacheAsync(context, cancellation) ?? ValueTask.CompletedTask;

        public async ValueTask ServeResponseAsync(OutputCacheContext context, CancellationToken cancellation)
        {
            if (inner is not null)
            {
                await inner.ServeResponseAsync(context, cancellation);
            }

            var http = context.HttpContext;
            if (!GeneratedSocialImages.CanUseSharedCache(http) || CacheBypass.Applied(context, BypassReason)
                || http.Response.StatusCode != StatusCodes.Status200OK || http.Response.Headers.ContainsKey(HeaderNames.SetCookie))
            {
                context.AllowCacheStorage = false;
            }
        }
    }
}

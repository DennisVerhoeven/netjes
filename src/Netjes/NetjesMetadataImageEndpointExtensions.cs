using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Netjes;
using Netjes.Rendering;
using Netjes.Routing;

namespace Microsoft.AspNetCore.Builder;

public static partial class NetjesEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Maps the loader for a generated social image, named by its app folder and file stem, for example
    /// <c>/blog/[slug]/opengraph-image</c>. Binds route values and services like a minimal API. Return
    /// <see cref="Page.Props{TProps}"/> to supply data or <see cref="Page.NotFound"/> for a plain 404.
    /// </summary>
    public static RouteHandlerBuilder MapMetadataImageLoader(this IEndpointRouteBuilder endpoints, string pattern, Delegate loader)
    {
        ArgumentNullException.ThrowIfNull(loader);
        if (endpoints is RouteGroupBuilder or PagePackageBuilder)
        {
            throw new InvalidOperationException("MapMetadataImageLoader must be called on the app's endpoint builder.");
        }

        var images = endpoints.ServiceProvider.GetRequiredService<GeneratedSocialImages>();
        var pages = endpoints.ServiceProvider.GetRequiredService<PagesEndpointDataSource>();
        var image = images.Require(pattern);
        var name = $"The metadata image loader of {image.File} ({image.Pattern})";
        var type = PagePropsMetadata.UnwrapAwaitable(loader.Method.ReturnType);
        if (type != typeof(PageResult) && !typeof(ITypedPageResult).IsAssignableFrom(type))
        {
            throw new InvalidOperationException($"{name} must return Page.Props() or Page.NotFound().");
        }

        LoaderBinding.RequireBindable(name, loader.Method, endpoints.ServiceProvider, image.Parameters, routed: true);
        var probe = new RouteEndpointBuilder(null, RoutePatternFactory.Parse(image.Template), 0);
        var binding = RequestDelegateFactory.InferMetadata(loader.Method, LoaderBinding.Options(endpoints.ServiceProvider, image.Parameters, probe));
        if (binding.EndpointMetadata.OfType<IParameterBindingMetadata>().Any(parameter =>
            LoaderBinding.QueryKeyOf(parameter, image.Parameters) is not null
            || parameter.ParameterInfo.GetCustomAttributes(inherit: true).OfType<IFromHeaderMetadata>().Any()))
        {
            throw new InvalidOperationException($"{name} binds a query or header parameter. Bind route values or services instead.");
        }

        images.Register(image);
        var builder = endpoints.MapMethods(image.Template, [HttpMethods.Get, HttpMethods.Head], loader);
        builder.Add(endpoint => images.AddConventions(image, endpoint, pages.PageConventions));
        return builder
            .AddEndpointFilter(EndAborted)
            .AddEndpointFilter(async (invocation, next) =>
            {
                var response = await next(invocation);
                var result = response switch
                {
                    PageResult untyped => untyped,
                    ITypedPageResult typed => typed.Inner,
                    _ => throw new InvalidOperationException($"{name} returned no page result."),
                };
                await images.ExecuteAsync(invocation.HttpContext, image, result);
                return Results.Empty;
            })
            .WithDisplayName($"Generated social image {image.Pattern}")
            .ExcludeFromDescription();
    }
}

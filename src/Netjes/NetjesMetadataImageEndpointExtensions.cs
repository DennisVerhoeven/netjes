using System.IO.Pipelines;
using System.Security.Claims;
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
    /// <c>/blog/[slug]/opengraph-image</c>. Binds the generator folder's route values, services, and cancellation. Return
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
        var imageEndpoints = endpoints.ServiceProvider.GetRequiredService<GeneratedImageEndpoints>();
        var image = images.Require(pattern);
        var name = $"The metadata image loader of {image.File} ({image.Pattern})";
        var type = PagePropsMetadata.UnwrapAwaitable(loader.Method.ReturnType);
        if (type != typeof(PageResult) && !typeof(ITypedPageResult).IsAssignableFrom(type))
        {
            throw new InvalidOperationException($"{name} must return Page.Props() or Page.NotFound().");
        }

        var services = endpoints.ServiceProvider;
        LoaderBinding.RequireBindable(name, loader.Method, services, image.Parameters, routed: true);
        var probe = new RouteEndpointBuilder(null, RoutePatternFactory.Parse("/"), 0);
        var binding = RequestDelegateFactory.InferMetadata(loader.Method, LoaderBinding.Options(services, image.Parameters, probe));
        var container = services.GetService<IServiceProviderIsService>();
        if (binding.EndpointMetadata.OfType<IParameterBindingMetadata>().Any(parameter =>
            !BindsImageInput(parameter, image.Parameters, container)))
        {
            throw new InvalidOperationException($"{name} binds a request-dependent parameter. Bind route values or services instead.");
        }

        images.Register(image);
        imageEndpoints.AttachTo(endpoints);
        var builders = images.RoutesFor(image).Select(route => (IEndpointConventionBuilder)imageEndpoints
            .MapMethods(route.Template, [HttpMethods.Get, HttpMethods.Head], loader)
            .WithDisplayName(GeneratedImageEndpoints.DisplayName(route))
            .WithMetadata(route)
            .ExcludeFromDescription()).ToArray();
        return new RouteHandlerBuilder(builders)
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
                invocation.HttpContext.Features.Get<GeneratedSocialImages.PreparedRequest>()!.Result = result;
                return Results.Empty;
            });
    }

    private static bool BindsImageInput(
        IParameterBindingMetadata parameter, string[] routeParameters, IServiceProviderIsService? container)
    {
        var info = parameter.ParameterInfo;
        var type = info.ParameterType;
        if (type == typeof(HttpContext) || type == typeof(HttpRequest) || type == typeof(HttpResponse)
            || type == typeof(ClaimsPrincipal) || type == typeof(Stream) || type == typeof(PipeReader)
            || type == typeof(IHttpContextAccessor))
        {
            return false;
        }

        if (LoaderBinding.SourceOf(parameter, routeParameters).Route is { } route)
        {
            return routeParameters.Contains(route, StringComparer.OrdinalIgnoreCase);
        }

        var attributes = Attribute.GetCustomAttributes(info);
        if (attributes.Any(attribute => attribute is IFromQueryMetadata or IFromHeaderMetadata or IFromFormMetadata or IFromBodyMetadata))
        {
            return false;
        }

        return attributes.Any(attribute => attribute is IFromServiceMetadata or FromKeyedServicesAttribute)
            || type == typeof(CancellationToken)
            || !parameter.HasBindAsync && !parameter.HasTryParse && container?.IsService(type) == true;
    }
}

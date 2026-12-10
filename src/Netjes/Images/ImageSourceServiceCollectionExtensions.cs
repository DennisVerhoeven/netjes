using Netjes.Images;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers public image sources for the Netjes image optimizer.</summary>
public static class ImageSourceServiceCollectionExtensions
{
    /// <summary>
    /// Registers a source at a canonical, app-relative path prefix, matched case-sensitively on segment boundaries.
    /// A more specific prefix wins. Register only sources that return the same public images to every visitor.
    /// </summary>
    public static IServiceCollection AddNetjesImageSource(
        this IServiceCollection services, string prefix, Func<IServiceProvider, IImageSource> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(prefix);
        if (!ImageSources.IsCanonicalPath(prefix))
        {
            throw new ArgumentException("An image source prefix must be a canonical path other than the root.", nameof(prefix));
        }

        if (services.Any(service => service.ImplementationInstance is ImageSourceRegistration registration && registration.Prefix == prefix))
        {
            throw new ArgumentException("An image source is already registered at this prefix.", nameof(prefix));
        }

        return services.AddSingleton(new ImageSourceRegistration(prefix, factory));
    }
}

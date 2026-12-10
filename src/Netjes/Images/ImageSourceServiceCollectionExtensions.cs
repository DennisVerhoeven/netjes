using Netjes.Images;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers public image sources for the Netjes image optimizer.</summary>
public static class ImageSourceServiceCollectionExtensions
{
    /// <summary>
    /// Registers a source at a canonical, app-relative path prefix, matched case-sensitively on segment boundaries.
    /// A more specific prefix wins. At any given host and base path, sources must return the same public images to every visitor.
    /// Set <see cref="ImageSourceResult.Found.CachePartition"/> when the same registration can resolve distinct stores.
    /// </summary>
    /// <param name="services">The app's services.</param>
    /// <param name="prefix">The canonical URL prefix owned by the source.</param>
    /// <param name="cacheNamespace">A stable identifier for this store in a shared cache. Change it when replacing the store.</param>
    /// <param name="factory">Creates or resolves the source in a separate service scope for this lookup and its stream.</param>
    public static IServiceCollection AddNetjesImageSource(
        this IServiceCollection services, string prefix, string cacheNamespace, Func<IServiceProvider, IImageSource> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(prefix);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheNamespace);
        if (!ImageSources.IsCanonicalPath(prefix))
        {
            throw new ArgumentException("An image source prefix must be a canonical path other than the root.", nameof(prefix));
        }

        if (services.Any(service => service.ImplementationInstance is ImageSourceRegistration registration && registration.Prefix == prefix))
        {
            throw new ArgumentException("An image source is already registered at this prefix.", nameof(prefix));
        }

        return services.AddSingleton(new ImageSourceRegistration(prefix, cacheNamespace, factory));
    }
}

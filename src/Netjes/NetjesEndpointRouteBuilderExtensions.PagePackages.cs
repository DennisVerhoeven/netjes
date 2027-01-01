using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Netjes;
using Netjes.Routing;

namespace Microsoft.AspNetCore.Builder;

public static partial class NetjesEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Mounts a page package at <paramref name="prefix"/>: its pages, layouts and boundaries merge into the app's route
    /// table by folder, so its layout at the mount wraps the app's own pages in that folder too. Call it before
    /// <c>MapPages()</c>, once per package, on the app rather than inside a <c>MapGroup</c>. Its npm half is found in
    /// <c>node_modules</c> in development and in the client build's record in production (<c>netjes({ packages })</c> in
    /// <c>vite.config.ts</c>); one that is not there stops the app in one line. Conventions on the result apply to the
    /// package's own endpoints, its file pages among them, but not to the app's pages under the prefix.
    /// </summary>
    /// <param name="endpoints">The app.</param>
    /// <param name="package">The package's descriptor.</param>
    /// <param name="prefix">
    /// The folders the package's pages go under, in folder syntax: <c>/help</c>, <c>/(marketing)/help</c>,
    /// <c>/support/(desk)/help</c>, <c>/[tenant]/help</c> or <c>/</c>.
    /// </param>
    /// <exception cref="ArgumentException"><paramref name="prefix"/> is not a mount prefix.</exception>
    /// <exception cref="InvalidOperationException">
    /// Called inside a <c>MapGroup</c>, after <c>MapPages()</c>, or for a package that is mounted already.
    /// </exception>
    public static PagePackageBuilder MapPagePackage(this IEndpointRouteBuilder endpoints, PagePackage package, string prefix) =>
        Mount(endpoints, package, prefix, placement: null);

    /// <summary>
    /// Mounts a page package as the overload without <paramref name="placement"/> does, with some of its pages under a
    /// second prefix: <c>app.MapPagePackage(package, "/desk", new PagePackagePlacement("/office", ["/people"]))</c> has the
    /// package's <c>/people</c> at <c>/office/people</c> and its other pages below <c>/desk</c>. It stays one package: its
    /// loaders, page actions and links keep their paths below the mount, a layout around pages of both prefixes wraps them
    /// under each with one loader and its conventions, and conventions on the result reach every endpoint of the package.
    /// The app's own pages can use the addresses the placed ones left.
    /// </summary>
    /// <remarks>
    /// A URL below either prefix that no page answers gets the app's not-found, unless the mount has
    /// <see cref="PagePackageBuilder.ConfigureNotFound"/>. An endpoint for a placed path maps through
    /// <see cref="PagePackageBuilder.GroupFor"/>.
    /// </remarks>
    /// <param name="endpoints">The app.</param>
    /// <param name="package">The package's descriptor.</param>
    /// <param name="prefix">The folders the package's other pages go under, as in the overload without <paramref name="placement"/>.</param>
    /// <param name="placement">The second prefix and the paths under it. It can be below <paramref name="prefix"/>, above it or beside it.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="prefix"/> is not a mount prefix, or has the URL of the placement's.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Called inside a <c>MapGroup</c>, after <c>MapPages()</c>, or for a package that is mounted already.
    /// </exception>
    /// <exception cref="RouteConflictException">Two of the package's pages are at one address, one under each prefix.</exception>
    public static PagePackageBuilder MapPagePackage(
        this IEndpointRouteBuilder endpoints, PagePackage package, string prefix, PagePackagePlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        return Mount(endpoints, package, prefix, placement);
    }

    private static PagePackageBuilder Mount(IEndpointRouteBuilder endpoints, PagePackage package, string prefix, PagePackagePlacement? placement)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(package);
        var mount = new PagePackageMount(package, MountPrefix.Parse(prefix), placement);
        if (endpoints is RouteGroupBuilder or PagePackageBuilder)
        {
            throw new InvalidOperationException(
                $"MapPagePackage('{package.Name}') is called inside a MapGroup, whose prefix and conventions would not reach the " +
                "package's pages: they are routed from the app's route table. Call app.MapPagePackage on the app, with the " +
                "group's URL in the mount's prefix.");
        }

        var services = endpoints.ServiceProvider;
        var sources = services.GetRequiredService<RouteSources>();
        if (sources.PagesMapped)
        {
            throw new InvalidOperationException(
                $"MapPagePackage('{package.Name}') is called after MapPages(), which has routed the pages. Mount the package " +
                "before app.MapPages().");
        }

        if (sources.Find(package.Name) is { } existing)
        {
            throw new InvalidOperationException(
                $"'{package.Name}' is mounted already, at {existing.Mount.Where}. A page package is mounted once.");
        }

        var context = services.GetRequiredService<NetjesContext>();
        try
        {
            var mounted = sources.Add(mount);
            try
            {
                // Builds the table with the package's files, so a conflict or a file it refuses stops the app here.
                _ = services.GetRequiredService<IRouteTableProvider>().Current;
            }
            catch
            {
                sources.Remove(mounted);
                throw;
            }
        }
        catch (NetjesStartupException failure) when (context.IsTheProgram)
        {
            UnhandledStartupFailure.ExitIfUnhandled(failure, services, typeof(PagePackageMounts).FullName!);
            throw;
        }

        return new PagePackageBuilder(endpoints, mount);
    }
}

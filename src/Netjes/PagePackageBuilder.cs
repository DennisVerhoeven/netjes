using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Netjes.TypeGen;

namespace Netjes.Routing;

/// <summary>
/// A page package's mount, which <c>MapPagePackage</c> returns. Endpoints mapped through it map below the mount's URL,
/// and conventions on it (<c>RequireAuthorization()</c>, <c>ExcludeFromExport()</c>) apply to the package's own
/// endpoints: its file pages and what is mapped through the mount. They do not reach the app's own pages under the
/// prefix; the conventions of a layout loader above them do. With a placement (<see cref="PagePackagePlacement"/>) they
/// reach the package's endpoints under both prefixes.
/// </summary>
public sealed class PagePackageBuilder : IEndpointRouteBuilder, IEndpointConventionBuilder
{
    private readonly IEndpointRouteBuilder _outer;
    private readonly RouteGroupBuilder _group;
    private readonly RouteGroupBuilder? _placed;

    internal PagePackageBuilder(IEndpointRouteBuilder outer, PagePackageMount mount)
    {
        _outer = outer;
        Mount = mount;
        _group = GroupAt(mount.Prefix);
        _placed = mount.Placement is { } placement ? GroupAt(placement.Prefix) : null;
        var owner = new PagePackageEndpointMetadata(mount.Package.Name);
        mount.Conventions.Add(endpoint => endpoint.Metadata.Add(owner));
    }

    private RouteGroupBuilder GroupAt(MountPrefix prefix)
    {
        var group = _outer.MapGroup(prefix.Template);
        var owner = new PagePackageEndpointMetadata(Mount.Package.Name, prefix);
        ((IEndpointConventionBuilder)group).Add(endpoint =>
        {
            endpoint.Metadata.Add(owner);
            if (Mount.Placement is not null && endpoint is RouteEndpointBuilder { RoutePattern: var pattern } && EndpointUrls.Route(pattern, prefix) is var route
                && Mount.PrefixOf(route) is var right && right != prefix)
            {
                throw new InvalidOperationException(
                    $"'{route}' is mapped under {prefix}, and the placement of '{Mount.Package.Name}' has that path under {right}, where the " +
                    $"package's links go. Map it with .GroupFor(\"{route}\") on the mount.");
            }
        });
        return group;
    }

    /// <summary>Where the package is mounted.</summary>
    public PagePackageMount Mount { get; }

    /// <summary>
    /// The app the package is mounted in, where its loaders and page actions map at their pages' templates and its server
    /// actions at <c>/_netjes/actions/{name}</c>, each with the mount's conventions.
    /// </summary>
    internal IEndpointRouteBuilder Outer => _outer;

    /// <summary>
    /// The route group for the package's endpoints at and below <paramref name="path"/>, a path below the mount: it maps
    /// under the prefix that has the path, which is the placement's for a path the placement covers and the mount's own for
    /// any other, and has the mount's conventions. <c>mount.GroupFor("/people").MapGet("/people/export", ...)</c> answers
    /// <c>/office/people/export</c> with a placement of <c>/people</c> at <c>/office</c>, and <c>/desk/people/export</c>
    /// without one, so a package maps its endpoints one way wherever an app puts them. Without a placement, mapping on the
    /// mount itself does the same. Conventions on the group are for its endpoints alone.
    /// </summary>
    /// <param name="path">The path, starting with <c>/</c>: a route template's start is enough.</param>
    /// <exception cref="ArgumentException"><paramref name="path"/> does not start with <c>/</c>.</exception>
    public RouteGroupBuilder GroupFor(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!path.StartsWith('/'))
        {
            throw new ArgumentException($"GroupFor(\"{path}\") on the mount of '{Mount.Package.Name}': a path below the mount starts with '/'.", nameof(path));
        }

        return new PrefixEndpoints(this, Mount.PrefixOf(path) == Mount.Prefix ? _group : _placed!).MapGroup("");
    }

    /// <summary>One prefix's endpoints, for <see cref="GroupFor"/>: what the group is made from, and so the mount it is of.</summary>
    internal sealed class PrefixEndpoints(PagePackageBuilder mount, IEndpointRouteBuilder group) : IEndpointRouteBuilder
    {
        public PagePackageBuilder Mount => mount;

        public IServiceProvider ServiceProvider => group.ServiceProvider;

        public ICollection<EndpointDataSource> DataSources => group.DataSources;

        public IApplicationBuilder CreateApplicationBuilder() => group.CreateApplicationBuilder();
    }

    /// <summary>
    /// Replaces the package's page at <paramref name="pattern"/> with the app's page in the same folder of the merged tree:
    /// <c>.Override("/help/contact")</c> renders <c>app/help/contact/page.tsx</c> in place of the package's
    /// <c>contact/page.tsx</c>. The app's page renders with the package's loader and page action, and keeps the
    /// conventions of the mount and of the layout loaders above the package's page; the app maps neither a loader nor a
    /// page action of its own for it. Without an override, an app page of the same shape as a package's page stops
    /// <c>MapPages()</c>. Call it before <c>MapPages()</c>.
    /// </summary>
    /// <param name="pattern">
    /// The page's URL pattern in file syntax, as the app links to it, below the mount: <c>/help/contact</c>,
    /// <c>/[tenant]/help/articles/[slug]</c>. It is matched by shape, literals in any case and one trailing slash left
    /// out, and names the parameters as the package's page and the app's page do.
    /// </param>
    /// <returns>The mount, for more calls.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="pattern"/> is no URL pattern (no leading <c>/</c>; a <c>\</c>, a <c>%</c>, <c>.</c>, <c>..</c>
    /// or an empty segment), or is not below the mount.
    /// </exception>
    /// <exception cref="RouteConflictException">
    /// The package has no page there, the app has none there, their parameters are named otherwise, the app's page is
    /// outside a folder whose files wrap the package's, or the page there is another package's.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Called after <c>MapPages()</c>, or the app maps a loader or page action of its own for the page, which would serve
    /// it in place of the package's.
    /// </exception>
    public PagePackageBuilder Override(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        var services = _outer.ServiceProvider;
        var sources = services.GetRequiredService<RouteSources>();
        var name = Mount.Package.Name;
        if (sources.PagesMapped)
        {
            throw new InvalidOperationException(
                $".Override(\"{pattern}\") on the mount of '{name}' is called after MapPages(), which has routed the pages. " +
                "Call it before app.MapPages().");
        }

        var url = OverridePattern(pattern);
        if (Mount.Prefixes.All(prefix => prefix.Below(url) is null))
        {
            throw new ArgumentException(
                $".Override(\"{pattern}\"): '{url}' is not below the mount of '{name}' at {Mount.Where}. An override replaces one " +
                $"of the package's pages, so its URL pattern starts with the mount's, {string.Join(" or ", Mount.Prefixes.Select(p => p.Pattern))}.",
                nameof(pattern));
        }

        var routes = services.GetRequiredService<IRouteTableProvider>();
        if (routes.Current.FindByShape(url) is { } page && sources.PackageOf(page) is { } owner && owner.Name != name)
        {
            throw new RouteConflictException(
                $".Override(\"{pattern}\") on the mount of '{name}': '{page.File}' at '{page.Pattern}' is a page of " +
                $"'{owner.Name}', mounted at {owner.Mount.Where}. Call .Override on that package's mount.");
        }

        sources.AddOverride(url);
        try
        {
            // Builds the table with the override, so one that fits no page stops the app here.
            var replaced = routes.Current.FindByShape(url);
            // The app's page renders with the package's loader and page action. One the app mapped for its page before
            // the mount would serve it in their place, without the mount's conventions.
            if (replaced is { Overrides: { } file } && sources.AppMappingFor(replaced.Pattern) is var (mapped, method))
            {
                throw new InvalidOperationException(
                    $".Override(\"{pattern}\") on the mount of '{name}': '{replaced.File}' replaces '{file}' and renders with the " +
                    $"package's loader and page action, but the app maps app.{method}(\"{mapped}\") for it, which would serve the " +
                    $"page in their place and without the mount's conventions. Remove the app's {method}, or the override.");
            }
        }
        catch
        {
            sources.RemoveOverride(url);
            throw;
        }

        return this;
    }

    /// <summary>
    /// Gives the not-found below the mount conventions of its own. An unknown URL below the mount is then answered by an
    /// endpoint that carries them, in place of the fallback that <c>MapPages()</c> adds, which carries none and so is
    /// covered by the app's fallback policy: <c>.ConfigureNotFound(notFound =&gt; notFound.AllowAnonymous())</c> gives a
    /// visitor that policy refuses the package's not-found with status 404, rather than the app's challenge. The page
    /// renders as without them, and its layout loaders are still authorized one by one before any of them runs. The
    /// mount's own conventions do not reach it, and a mount inside this one that has none of its own takes these. Each call
    /// adds to the conventions of the ones before. Call it before <c>MapPages()</c>. With a placement
    /// (<see cref="PagePackagePlacement"/>), the app's not-found answers the unknown URLs below both prefixes until this is
    /// called, and the package's does below both after it.
    /// </summary>
    /// <param name="configure">Puts the conventions on the not-found, as on any endpoint: <c>AllowAnonymous()</c>, <c>RequireAuthorization(...)</c>.</param>
    /// <returns>The mount, for more calls.</returns>
    /// <exception cref="InvalidOperationException">
    /// Called after <c>MapPages()</c>; on a mount at the root URL (<c>/</c>, <c>/(site)</c>), below which every unknown URL
    /// of the app is; on a mount whose URL has no literal segment (<c>/[tenant]</c>), below which, since a value matches any
    /// segment, the unknown URLs below the app's other mounts and folders are too; or when another mount at the same URL has
    /// conventions for its not-found.
    /// </exception>
    public PagePackageBuilder ConfigureNotFound(Action<IEndpointConventionBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var sources = _outer.ServiceProvider.GetRequiredService<RouteSources>();
        var name = Mount.Package.Name;
        if (sources.PagesMapped)
        {
            throw new InvalidOperationException(
                $".ConfigureNotFound(...) on the mount of '{name}' is called after MapPages(), which has mapped the endpoints. " +
                "Call it before app.MapPages().");
        }

        foreach (var prefix in Mount.Prefixes)
        {
            if (prefix.Pattern == "/")
            {
                throw new InvalidOperationException(
                    $".ConfigureNotFound(...) on the mount of '{name}' at {prefix}: a mount at the root URL has every unknown URL " +
                    "of the app below it, which the fallback that MapPages() adds answers. Mount the package at a prefix with a " +
                    "URL of its own for a not-found with conventions of its own.");
            }

            if (!prefix.HasLiteral)
            {
                throw new InvalidOperationException(
                    $".ConfigureNotFound(...) on the mount of '{name}' at {prefix}: its URL, {prefix.Pattern}, has no literal segment, " +
                    "and a value matches any segment, so the unknown URLs below the app's other mounts and folders would be below this " +
                    "mount too. Mount the package at a prefix with a literal segment, such as /[tenant]/help, for a not-found with " +
                    "conventions of its own.");
            }

            if (sources.Mounts.Where(m => m.Mount != Mount && m.Mount.NotFound is not null).SelectMany(m => m.Mount.Prefixes, (m, at) => (m.Name, At: at))
                    .FirstOrDefault(m => m.At.HasUrlOf(prefix)) is { Name: not null } other)
            {
                throw new InvalidOperationException(
                    $".ConfigureNotFound(...) on the mount of '{name}' at {prefix}: '{other.Name}' is mounted at the same URL, " +
                    $"at {other.At}, and its not-found has conventions already. One endpoint answers the unknown URLs " +
                    "below a URL: configure the not-found on one of the two mounts.");
            }
        }

        Mount.NotFound ??= new NotFoundConventions();
        configure(Mount.NotFound);
        return this;
    }

    /// <summary>
    /// Writes the package's own generated file at <paramref name="path"/>, for the app the package is developed in: the
    /// zod schemas of its loaders, page actions, layout loaders, server actions and endpoints, and its typed routes, all
    /// below the mount, with the links of <c>mounted()</c> typed by them. The file is the same wherever an app mounts the
    /// package, so the package ships it. It is written when the app starts in Development and by <c>netjes generate</c>,
    /// and <c>netjes generate --check</c> checks it, as for the app's own file.
    /// </summary>
    /// <param name="path">The file, relative to the app's root as <c>NetjesOptions.TypesFile</c> is: <c>../HelpCenter/generated/netjes.ts</c>.</param>
    /// <returns>The mount, for more calls.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="path"/> is empty, or is the app's generated file or another mounted package's.
    /// </exception>
    public PagePackageBuilder WriteTypes(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException($"WriteTypes on the mount of '{Mount.Package.Name}' needs the path of a file.", nameof(path));
        }

        var services = _outer.ServiceProvider;
        var context = services.GetRequiredService<NetjesContext>();
        var full = Path.GetFullPath(path, context.Root);
        if (context.TypesFilePath is { } app && SamePath(app, full))
        {
            throw new ArgumentException(
                $"WriteTypes(\"{path}\") on the mount of '{Mount.Package.Name}' names the app's own generated file " +
                "(NetjesOptions.TypesFile). Give the package's file a path of its own, in the package.", nameof(path));
        }

        if (services.GetRequiredService<RouteSources>().Mounts
                .FirstOrDefault(m => m.Mount != Mount && m.Mount.TypesFile is { } other && SamePath(other, full)) is { } owner)
        {
            throw new ArgumentException(
                $"WriteTypes(\"{path}\") on the mount of '{Mount.Package.Name}' names the generated file of '{owner.Name}'. " +
                "Give each package's file a path of its own.", nameof(path));
        }

        Mount.TypesFile = full;
        return this;
    }

    /// <summary>
    /// Adds an entry to an export of the package's own, in the app's generated file and in the package's:
    /// <c>.AddTypeScriptExport("blocks", "hero", new Dictionary&lt;string, Type&gt; { ["props"] = typeof(HeroBlock) })</c>
    /// writes <c>export const blocks = { "hero": { "props": HeroBlock } } as const;</c>, with the zod schema of each slot's
    /// type, so the app's code and the package's read the same schemas by key. The package owns the export: the app and
    /// other packages cannot add to it. Entries are in ordinal order of their keys, and slots of their names.
    /// </summary>
    /// <param name="group">
    /// The export's name, a JavaScript identifier of ASCII letters, digits, <c>_</c> and <c>$</c>: no reserved word,
    /// and none of the names a generated file declares or imports (<c>pages</c>, <c>Href</c>, <c>Link</c>, <c>z</c>, ...).
    /// A C# type of that name gets another name in both files.
    /// </param>
    /// <param name="key">The entry's key in the export, once per export; any text but <c>__proto__</c> and half a surrogate pair.</param>
    /// <param name="slots">The entry's types by name, each written as its zod schema; any name but <c>__proto__</c> and half a surrogate pair.</param>
    /// <returns>The mount, for more calls.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="group"/> is no identifier, a reserved word or a name of the generated file, <paramref name="key"/>
    /// or a slot's name is <c>__proto__</c> or holds half a surrogate pair, or a slot has no type or one no value has (an
    /// open generic type, a by-ref type, a pointer, <c>void</c>).
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The export has an entry of that key already, or the app or another package added the export.
    /// </exception>
    public PagePackageBuilder AddTypeScriptExport(string group, string key, IReadOnlyDictionary<string, Type> slots) =>
        AddTypeScriptExport(group, key, slots, appOnly: false);

    /// <summary>
    /// Adds an entry to an export of the package's own, as the overload without <paramref name="appOnly"/> does, and writes
    /// the export in the app's generated file alone when <paramref name="appOnly"/> is true. Use it for what the app
    /// registers through the package, such as the typed data of widgets the app adds: the package's own file is the same
    /// wherever an app mounts the package, and it ships, so it holds nothing that belongs to one app. The schemas of the
    /// entries' types are written in the app's file only, too.
    /// </summary>
    /// <param name="group">The export's name; its entries are all <paramref name="appOnly"/> or none. A name of the package's own file, such as <c>Link</c>, is free for an app-only export.</param>
    /// <param name="key">The entry's key in the export, once per export; any text but <c>__proto__</c> and half a surrogate pair.</param>
    /// <param name="slots">The entry's types by name, each written as its zod schema; any name but <c>__proto__</c> and half a surrogate pair.</param>
    /// <param name="appOnly">True to write the export in the app's generated file alone.</param>
    /// <returns>The mount, for more calls.</returns>
    /// <exception cref="ArgumentException">As for the overload without <paramref name="appOnly"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// As for the overload without <paramref name="appOnly"/>, or another entry of the export has the other value of <paramref name="appOnly"/>.
    /// </exception>
    public PagePackageBuilder AddTypeScriptExport(string group, string key, IReadOnlyDictionary<string, Type> slots, bool appOnly)
    {
        _outer.ServiceProvider.GetRequiredService<TypeGenRegistry>().Add(group, key, slots, Mount.Package.Name, appOnly);
        return this;
    }

    /// <summary>Two full paths of one file, also on a file system that ignores case.</summary>
    private static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>The pattern without one trailing slash, refusing what is no URL pattern in file syntax.</summary>
    private static string OverridePattern(string pattern)
    {
        ArgumentException Refused(string reason) => new($".Override(\"{pattern}\"): {reason}.", nameof(pattern));
        if (!pattern.StartsWith('/'))
        {
            throw Refused("a URL pattern starts with '/'");
        }

        if (pattern.Contains('\\'))
        {
            throw Refused("a URL pattern uses '/' between its segments, never '\\'");
        }

        if (pattern.Contains('%'))
        {
            throw Refused("a URL pattern is written as the page's folders name it, so it cannot hold '%'");
        }

        var url = pattern.Length > 1 && pattern.EndsWith('/') ? pattern[..^1] : pattern;
        foreach (var segment in url == "/" ? [] : url[1..].Split('/'))
        {
            if (segment.Length == 0)
            {
                throw Refused("a URL pattern cannot hold an empty segment");
            }

            if (segment is "." or "..")
            {
                throw Refused($"a URL pattern cannot hold the segment '{segment}'");
            }
        }

        return url;
    }

    IServiceProvider IEndpointRouteBuilder.ServiceProvider => _outer.ServiceProvider;

    ICollection<EndpointDataSource> IEndpointRouteBuilder.DataSources => ((IEndpointRouteBuilder)_group).DataSources;

    IApplicationBuilder IEndpointRouteBuilder.CreateApplicationBuilder() => _outer.CreateApplicationBuilder();

    void IEndpointConventionBuilder.Add(Action<EndpointBuilder> convention)
    {
        Mount.Conventions.Add(convention);
        ((IEndpointConventionBuilder)_group).Add(convention);
        (_placed as IEndpointConventionBuilder)?.Add(convention);
    }

    void IEndpointConventionBuilder.Finally(Action<EndpointBuilder> finallyConvention)
    {
        Mount.FinallyConventions.Add(finallyConvention);
        ((IEndpointConventionBuilder)_group).Finally(finallyConvention);
        (_placed as IEndpointConventionBuilder)?.Finally(finallyConvention);
    }
}

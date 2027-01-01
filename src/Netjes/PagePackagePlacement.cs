using Netjes.Routing;

namespace Netjes;

/// <summary>
/// The part of a page package that an app puts under a second prefix, which <c>MapPagePackage</c> takes:
/// <c>app.MapPagePackage(package, "/desk", new PagePackagePlacement("/office", ["/people"], except: ["/people/join"]))</c>.
/// The package stays one package: its pages keep their files, loaders and links, and each is at one of the two prefixes.
/// </summary>
public sealed class PagePackagePlacement
{
    private readonly string[][] _paths;
    private readonly string[][] _except;

    /// <summary>Puts the package's pages at and below <paramref name="paths"/> under <paramref name="prefix"/>.</summary>
    /// <param name="prefix">The second prefix, in folder syntax as the mount's own: <c>/office</c>, <c>/desk/office</c>, <c>/(staff)/office</c>.</param>
    /// <param name="paths">
    /// The paths to place, as the package links to them: <c>/people</c> is the page <c>/people</c> and every page below it.
    /// Each one is whole literal segments, in any case, and leaves out route groups.
    /// </param>
    /// <param name="except">
    /// Paths below the placed ones that stay under the mount's own prefix, each with every page below it. Where both hold
    /// a path, the longest decides.
    /// </param>
    /// <exception cref="ArgumentException">
    /// <paramref name="prefix"/> is not a mount prefix; <paramref name="paths"/> is empty; a path is no literal path below
    /// the package, or is there twice; or an exception is not below a placed path. The message has the reason.
    /// </exception>
    public PagePackagePlacement(string prefix, IReadOnlyList<string> paths, IReadOnlyList<string>? except = null)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        ArgumentNullException.ThrowIfNull(paths);
        Prefix = MountPrefix.Parse(prefix);
        Paths = [.. paths];
        Except = [.. except ?? []];
        if (Paths.Count == 0)
        {
            throw new ArgumentException($"The placement at '{prefix}' names no path of the package to put there.", nameof(paths));
        }

        _paths = [.. Paths.Select(path => Parse(path, nameof(paths)))];
        _except = [.. Except.Select(path => Parse(path, nameof(except)))];
        if (Paths.Concat(Except).GroupBy(path => path, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            throw new ArgumentException($"The placement at '{prefix}' has the path '{twice.Key}' more than once.", nameof(paths));
        }

        foreach (var exception in _except)
        {
            // Another exception above it keeps it under the mount's own prefix too, unless a longer path places it again.
            if (DepthIn(_paths, exception) <= DepthIn([.. _except.Where(other => other != exception)], exception))
            {
                throw new ArgumentException(
                    $"The placement at '{prefix}' has the exception '/{string.Join('/', exception)}', which is under the mount's own " +
                    "prefix without it: an exception is below a path that the placement names.", nameof(except));
            }
        }
    }

    /// <summary>The URL pattern of the second prefix, without route groups: <c>/office</c>, <c>/[tenant]/office</c>.</summary>
    public string Pattern => Prefix.Pattern;

    /// <summary>The package's paths under the second prefix, each with every page below it.</summary>
    public IReadOnlyList<string> Paths { get; }

    /// <summary>The paths below <see cref="Paths"/> that stay under the mount's own prefix.</summary>
    public IReadOnlyList<string> Except { get; }

    internal MountPrefix Prefix { get; }

    /// <summary>
    /// Whether <paramref name="path"/>, a URL or a pattern below the package's mount (<c>/people/42?tab=roles</c>,
    /// <c>/people/[id]</c>), is under the second prefix. Segments are compared whole, decoded and in any case, and the
    /// longest of <see cref="Paths"/> and <see cref="Except"/> that holds the path decides.
    /// </summary>
    public bool Covers(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var end = path.AsSpan().IndexOfAny('?', '#');
        return Holds([.. (end < 0 ? path : path[..end]).Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString)]);
    }

    /// <summary><see cref="Covers"/> for the segments of a path as folders spell them, without route groups.</summary>
    internal bool Holds(string[] segments) => DepthIn(_paths, segments) > DepthIn(_except, segments);

    /// <summary>How many segments the longest of <paramref name="paths"/> that holds <paramref name="segments"/> has; 0 when none does.</summary>
    private static int DepthIn(string[][] paths, string[] segments) =>
        paths.Where(path => path.Length <= segments.Length
                && path.Zip(segments).All(pair => string.Equals(pair.First, pair.Second, StringComparison.OrdinalIgnoreCase)))
            .Select(path => path.Length)
            .DefaultIfEmpty(0)
            .Max();

    private static string[] Parse(string path, string parameter)
    {
        if (path is null || !path.StartsWith('/') || path[1..].Split('/') is not { } segments || !segments.All(MountPrefix.IsLiteral))
        {
            throw new ArgumentException(
                $"'{path}' is no path a placement can name: write it as the package links to it, '/' and whole literal segments " +
                "as in '/people' or '/settings/theme', without route groups, values or a '/' at the end.", parameter);
        }

        return segments;
    }
}

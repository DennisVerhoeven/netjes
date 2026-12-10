namespace Netjes.Images;

internal sealed record ImageSourceRegistration(string Prefix, string CacheNamespace, Func<IServiceProvider, IImageSource> Factory);

internal sealed class ImageSources(IEnumerable<ImageSourceRegistration> registrations)
{
    private readonly ImageSourceRegistration[] _bySpecificity = [.. registrations.OrderByDescending(r => r.Prefix.Length)];

    internal ImageSourceRegistration? Match(string path) => _bySpecificity.FirstOrDefault(r =>
        path.StartsWith(r.Prefix, StringComparison.Ordinal)
        && (path.Length == r.Prefix.Length || path[r.Prefix.Length] is '/' or '%'));

    // The query parser already decoded the URL once. Do not expose a path a source could decode or interpret again.
    internal static bool IsCanonicalPath(string path) =>
        path.Length is > 1 and <= 2048 && path[0] == '/' && path.IndexOfAny(['%', '?', '#']) < 0
        && !path.Any(char.IsControl) && ImageEndpoint.IsCanonicalPath(path);
}

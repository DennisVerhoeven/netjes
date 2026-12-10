using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;
using Netjes.Routing;

namespace Netjes.Rendering;

/// <summary>
/// The metadata files at the root of the app directory (ADR 0072): <c>favicon.ico</c>, <c>icon.*</c> and
/// <c>icon1.png</c> and on, <c>apple-icon.*</c> and on, and <c>manifest.webmanifest</c> or <c>manifest.json</c>.
/// They are served at the site root and linked from every document's head. In development they are read from the app
/// directory, each file's hash and sizes kept until it changes; in production from the client build, where the
/// <c>netjes()</c> plugin copied them, and only those its list (<c>.vite/metadata-files.json</c>) names: the client
/// build also holds what Vite copied from <c>public/</c>, which is never linked.
/// </summary>
internal sealed partial class MetadataFiles(NetjesContext context, IRouteTableProvider routes)
{
    /// <summary>The list the plugin writes next to the Vite manifest, in the folder that is never served.</summary>
    internal const string ListFile = "metadata-files.json";

    private readonly ConcurrentDictionary<string, (DateTime Modified, long Length, MetadataFile File)> _development = new(StringComparer.Ordinal);
    private readonly Lazy<IReadOnlyList<MetadataFile>> _production = new(() => FromBuild(context));

    internal SocialImageFiles SocialImages { get; } = new(context, routes);

    /// <summary>The directory the files live in for this mode.</summary>
    private string Directory => context.ScansPageFiles ? AppRoot(context) : context.ClientDist;

    internal static string AppRoot(NetjesContext context) => Path.Combine(context.Root, context.AppDirectory);

    /// <summary>A metadata file's name: lower case, at the app's root, with one of the extensions its kind takes.</summary>
    [GeneratedRegex(@"^(?:favicon\.ico|icon[0-9]*\.(?:ico|png|svg|jpg|jpeg)|apple-icon[0-9]*\.(?:png|jpg|jpeg)|manifest\.(?:webmanifest|json))\z", RegexOptions.CultureInvariant)]
    private static partial Regex NameRegex();

    /// <summary>Whether <paramref name="name"/> is a metadata file's name, exactly as written (no other case, no path).</summary>
    public static bool IsName(string name) => NameRegex().IsMatch(name);

    /// <summary>The content type a metadata file is served and linked with.</summary>
    public static string ContentTypeOf(string name) => Path.GetExtension(name) switch
    {
        ".ico" => "image/x-icon",
        ".png" => "image/png",
        ".gif" => "image/gif",
        ".svg" => "image/svg+xml",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".webmanifest" => "application/manifest+json",
        _ => "application/json",
    };

    /// <summary>The metadata file names in the app directory's root, in ordinal order (development).</summary>
    public static IReadOnlyList<string> NamesIn(string directory)
    {
        try
        {
            return [.. System.IO.Directory.EnumerateFiles(directory).Select(Path.GetFileName).OfType<string>().Where(IsName)
                .Where(name => FileBehind(Path.Combine(directory, name)) is not null).Order(StringComparer.Ordinal)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// The file a path names, through any links, as the build reads it: null for a link that leads nowhere or to a folder.
    /// </summary>
    internal static FileInfo? FileBehind(string path)
    {
        var info = new FileInfo(path);
        try
        {
            if (info.LinkTarget is not null)
            {
                info = info.ResolveLinkTarget(returnFinalTarget: true) as FileInfo;
            }
        }
        catch (IOException)
        {
            return null;
        }

        return info is { Exists: true } ? info : null;
    }

    /// <summary>The files to link, in the order the head lists them.</summary>
    public IReadOnlyList<MetadataFile> Current() => context.ScansPageFiles ? FromApp() : _production.Value;

    /// <summary>The head's links for this request, under its base path; null when the app has no metadata files.</summary>
    public DocumentHeadPayload? HeadFor(HttpContext http)
    {
        var files = Current();
        if (files.Count == 0)
        {
            return null;
        }

        // As a URL path: a base path such as /café or /a#b is percent-encoded, so the browser requests it as the server
        // matches it (a raw # would end the path).
        var basePath = http.Request.PathBase.ToUriComponent();
        var icons = new List<HeadIconPayload>();
        string? manifest = null;
        foreach (var file in files)
        {
            if (file.Rel == "manifest")
            {
                manifest ??= $"{basePath}/{file.Name}";
                continue;
            }

            // The browser asks for /favicon.ico by that URL on its own, so it stays as it is, and is any size it holds.
            icons.Add(file.Name == "favicon.ico"
                ? new HeadIconPayload("icon", $"{basePath}/favicon.ico", null, "any")
                : new HeadIconPayload(file.Rel, $"{basePath}/{file.Name}?{file.Hash}", file.ContentType, file.Sizes));
        }

        return new DocumentHeadPayload(icons, manifest);
    }

    private List<MetadataFile> FromApp()
    {
        var directory = Directory;
        var files = new List<MetadataFile>();
        foreach (var name in NamesIn(directory))
        {
            // The file a link leads to: its time and length say when it changed, the link's own do not.
            if (FileBehind(Path.Combine(directory, name)) is not { } info)
            {
                continue;
            }

            if (_development.TryGetValue(name, out var cached) && cached.Modified == info.LastWriteTimeUtc && cached.Length == info.Length)
            {
                files.Add(cached.File);
                continue;
            }

            if (Read(directory, name) is { } file)
            {
                _development[name] = (info.LastWriteTimeUtc, info.Length, file);
                files.Add(file);
            }
        }

        return Ordered(files);
    }

    private static List<MetadataFile> FromBuild(NetjesContext context) =>
        Ordered([.. BuildNames(context).Where(IsName).Distinct(StringComparer.Ordinal)
            .Select(name => Read(context.ClientDist, name)).OfType<MetadataFile>()]);

    internal static List<string> BuildNames(NetjesContext context, string property = "files")
    {
        var list = Path.Combine(context.ClientDist, ".vite", ListFile);
        if (!File.Exists(list))
        {
            return [];
        }

        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(list));
            return json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty(property, out var listed)
                && listed.ValueKind == JsonValueKind.Array
                ? [.. listed.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!)]
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>favicon.ico, the icons, the apple icons, then the manifests; each kind by name.</summary>
    private static List<MetadataFile> Ordered(List<MetadataFile> files) =>
        [.. files.OrderBy(f => f.Name == "favicon.ico" ? 0 : f.Rel switch { "icon" => 1, "apple-touch-icon" => 2, _ => 3 })
            // manifest.webmanifest before manifest.json: the head links the first.
            .ThenBy(f => f.Name == "manifest.json" ? 1 : 0)
            .ThenBy(f => f.Name, StringComparer.Ordinal)];

    private static MetadataFile? Read(string directory, string name)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(Path.Combine(directory, name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        var rel = name.StartsWith("apple-icon", StringComparison.Ordinal) ? "apple-touch-icon"
            : name.StartsWith("manifest.", StringComparison.Ordinal) ? "manifest"
            : "icon";
        var sizes = rel == "manifest" ? null : ImageHeader.SizesOf(bytes, Path.GetExtension(name));
        return new MetadataFile(name, rel, ContentTypeOf(name), sizes, Convert.ToHexStringLower(SHA256.HashData(bytes))[..16]);
    }

    /// <summary>
    /// The development file provider over the app directory: it has the metadata files at its root and nothing else,
    /// never a page, a layout, a nested folder or a file whose name is a metadata file's in another case.
    /// </summary>
    public IFileProvider DevelopmentFiles() => new RootNamesOnly(AppRoot(context));

    /// <summary>
    /// Whether the request names a metadata file as it is written: the path of the request target, as sent, ends with the
    /// path below the base path exactly, and what comes before it is the base path as the client sent it, encoded or not,
    /// or nothing when a proxy took it off and the app put it back. So a percent-encoded name (<c>/%69con.svg</c>), a
    /// spelling the server normalizes to a name (<c>/x/../icon.svg</c>, <c>/./icon.svg</c>), in origin form or in absolute
    /// form, and a rewrite that drops a folder (<c>/static/icon.svg</c> to <c>/icon.svg</c>) are not served from the app
    /// directory.
    /// </summary>
    public static bool IsPlainRequest(HttpContext http) => IsPlainRequest(http, http.Request.Path.Value);

    internal static bool IsPlainRequest(HttpContext http, string? path)
    {
        var raw = http.Features.Get<IHttpRequestFeature>()?.RawTarget;
        // TestServer and some servers leave it empty: nothing to compare.
        if (string.IsNullOrEmpty(raw))
        {
            return true;
        }

        var target = raw.Split('?', 2)[0];
        // An absolute-form target (http://host/path): its path is what follows the authority, as sent, not as a URI
        // parser would normalize it.
        if (!target.StartsWith('/'))
        {
            var authority = target.IndexOf("://", StringComparison.Ordinal);
            if (authority < 0)
            {
                return false;
            }

            var slash = target.IndexOf('/', authority + 3);
            target = slash < 0 ? "/" : target[slash..];
        }

        if (string.IsNullOrEmpty(path) || !target.EndsWith(path, StringComparison.Ordinal))
        {
            return false;
        }

        // What comes before the name is nothing (a proxy took the base path off) or the base path itself, decoded as the
        // server decodes a path (%2F stays as it is). Anything else is a rewrite that dropped a folder, or a dot segment
        // the server's normalization removed: the name was reached another way.
        var prefix = target[..^path.Length];
        if (prefix.Length == 0)
        {
            return true;
        }

        try
        {
            return string.Equals(PathString.FromUriComponent(prefix).Value, http.Request.PathBase.Value, StringComparison.Ordinal);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>The content type of each metadata file, whatever the app's own static file mappings say.</summary>
    public sealed class ContentTypes : Microsoft.AspNetCore.StaticFiles.IContentTypeProvider
    {
        public bool TryGetContentType(string subpath, out string contentType)
        {
            contentType = ContentTypeOf(Path.GetFileName(subpath));
            return true;
        }
    }

    private sealed class RootNamesOnly(string root) : IFileProvider
    {
        private readonly PhysicalFileProvider _files = new(root);

        public IFileInfo GetFileInfo(string subpath)
        {
            var name = subpath.StartsWith('/') ? subpath[1..] : subpath;
            // Listed rather than looked up: on a file system that ignores case, a lookup would find Icon.SVG for icon.svg.
            return IsName(name) && NamesIn(root).Contains(name, StringComparer.Ordinal) ? _files.GetFileInfo(name) : new NotFoundFileInfo(name);
        }

        public IDirectoryContents GetDirectoryContents(string subpath) => NotFoundDirectoryContents.Singleton;

        public IChangeToken Watch(string filter) => NullChangeToken.Singleton;
    }
}

/// <summary>A metadata file: its name at the root, the link's rel, its content type, its sizes and its content hash.</summary>
internal sealed record MetadataFile(string Name, string Rel, string ContentType, string? Sizes, string Hash);

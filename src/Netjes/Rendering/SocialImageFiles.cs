using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;
using Netjes.Routing;

namespace Netjes.Rendering;

/// <summary>Social images in the app's route folders. A request never supplies a path on disk.</summary>
internal sealed partial class SocialImageFiles(NetjesContext context, IRouteTableProvider routes)
{
    private readonly Lazy<ILookup<string, string>> _build = new(() => MetadataFiles.BuildNames(context)
        .Distinct(StringComparer.Ordinal).Where(IsBuildName).ToLookup(FolderOf, StringComparer.Ordinal));
    private readonly Lazy<ILookup<string, string>> _mountedBuild = new(() => MetadataFiles.BuildNames(context, "mountedSocialImages")
        .Distinct(StringComparer.Ordinal).Where(IsBuildName).ToLookup(FolderOf, StringComparer.Ordinal));
    private HashSet<string>? _buildSources;
    private string? _buildVersion;
    private readonly ConditionalWeakTable<RouteTable, Folder[]> _folders = new();
    private readonly ConcurrentDictionary<string, (DateTime Modified, long Length, ImageInfo Image)> _images = new(StringComparer.Ordinal);

    internal string? BuildVersion => context.ScansPageFiles ? null : LazyInitializer.EnsureInitialized(ref _buildVersion, Fingerprint);

    private string Fingerprint()
    {
        var images = new List<string?[]>();
        foreach (var folder in RouteFolders().OrderBy(folder => folder.Relative, StringComparer.Ordinal))
        {
            var names = NamesIn(folder).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            foreach (var name in names.Where(IsImageName))
            {
                if (ReadImage(folder, name) is { } image)
                {
                    images.Add([folder.Relative, name, image.Hash, AltFor(folder, name, names)]);
                }
            }
        }

        return images.Count == 0 ? "" : Hash(JsonSerializer.SerializeToUtf8Bytes(images));
    }

    [GeneratedRegex(@"^(?:opengraph-image|twitter-image)\.(?:png|jpe?g|gif)\z", RegexOptions.CultureInvariant)]
    private static partial Regex ImageName();

    [GeneratedRegex(@"^(?:opengraph-image|twitter-image)(?:-[0-9a-f]{12})?\.(?:png|jpe?g|gif)\z", RegexOptions.CultureInvariant)]
    private static partial Regex PublicName();

    internal static bool IsImageName(string name) => ImageName().IsMatch(name);

    private static bool IsAltName(string name) => name is "opengraph-image.alt.txt" or "twitter-image.alt.txt";

    private string Root => context.ScansPageFiles ? MetadataFiles.AppRoot(context) : context.ClientDist;

    /// <summary>The build keeps the source layout for lookup, but neither the server nor the export serves it as-is.</summary>
    internal bool IsBuildSource(string path)
    {
        if (context.ScansPageFiles)
        {
            return false;
        }

        var name = path[(Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\')) + 1)..].TrimEnd(' ', '.').ToLowerInvariant();
        if (!IsAltName(name) && !IsImageName(name))
        {
            return false;
        }

        var sources = LazyInitializer.EnsureInitialized(ref _buildSources,
            () => _build.Value.SelectMany(folder => folder).Select(PortablePath).ToHashSet(StringComparer.OrdinalIgnoreCase));
        return sources.Contains(PortablePath(path));
    }

    private static string PortablePath(string path)
    {
        var parts = new List<string>();
        foreach (var part in path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "..")
            {
                if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
            }
            else if (part != ".")
            {
                parts.Add(PortablePart(part));
            }
        }

        return string.Join('/', parts);
    }

    private static string PortablePart(string part) => part.Normalize(NormalizationForm.FormC).TrimEnd(' ', '.');

    private static bool IsBuildName(string path)
    {
        var parts = path.Split('/');
        return parts[..^1].All(IsFolderName) && (IsImageName(parts[^1]) || IsAltName(parts[^1]));
    }

    private static bool IsFolderName(string name) => SafePart(name) && name[0] is not ('_' or '@' or '.') && name != "node_modules";

    private static bool SafePart(string name) =>
        name.Length != 0 && name is not ("." or "..") && !name.Equals(".vite", StringComparison.OrdinalIgnoreCase) && name.IndexOfAny(['/', '\\', ':', '\0']) < 0;

    private static string FolderOf(string name) => name[..(name.LastIndexOf('/') + 1)].TrimEnd('/');

    private static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private sealed record Folder(string Relative, string[] Pattern, string Suffix)
    {
        public static Folder From(string relative)
        {
            var parts = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var pattern = parts.Where(part => !(part.Length > 2 && part.StartsWith('(') && part.EndsWith(')'))).ToArray();
            // Two groups, or two dynamic folders with the same URL shape, may have different images.
            var suffix = parts.Length != pattern.Length || pattern.Any(part => part.StartsWith('['))
                ? "-" + Hash(Encoding.UTF8.GetBytes(relative))[..12]
                : "";
            return new Folder(relative, pattern, suffix);
        }

        public string NameFor(string image) => Path.GetFileNameWithoutExtension(image) + Suffix + Path.GetExtension(image);

        public string? PathFor(string name, IReadOnlyDictionary<string, object?> values)
        {
            var parts = new List<string>();
            foreach (var part in Pattern)
            {
                if (part.StartsWith('[') && part.EndsWith(']'))
                {
                    if (!values.TryGetValue(part.Trim('[', ']').TrimStart('.'), out var value) || value is null)
                    {
                        return null;
                    }

                    if (value is string[] rest)
                    {
                        parts.AddRange(rest);
                    }
                    else if (value is string single)
                    {
                        parts.Add(single);
                    }
                }
                else
                {
                    parts.Add(part);
                }
            }

            return parts.All(SafePart)
                ? "/" + string.Join('/', parts.Select(Uri.EscapeDataString).Append(NameFor(name)))
                : null;
        }
    }

    internal static IEnumerable<string> FoldersFor(PageRoute page)
    {
        yield return "";
        var folder = "";
        foreach (var part in page.Folder.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!IsFolderName(part))
            {
                yield break;
            }

            folder = folder.Length == 0 ? part : $"{folder}/{part}";
            yield return folder;
        }
    }

    private Folder[] RouteFolders() => _folders.GetValue(routes.Current, table =>
        [.. table.Pages.SelectMany(FoldersFor).Distinct(StringComparer.Ordinal).Select(Folder.From)]);

    internal RequestDelegate Middleware(RequestDelegate next)
    {
        CheckMountedBuild();
        return http => ServeAsync(http, next);
    }

    // Vite does not know where the app mounts packages. Check only the staged files and recorded failures those
    // mounts actually contribute. Vite has already copied public/ without risking an overwrite.
    private void CheckMountedBuild()
    {
        if (context.ScansPageFiles)
        {
            return;
        }

        var unreadable = MetadataFiles.BuildNames(context, "unreadableMountedSocialImages");
        var unreadableFolders = MetadataFiles.BuildNames(context, "unreadableMountedSocialFolders");
        var oversized = MetadataFiles.BuildNames(context, "oversizedMountedSocialImages");
        if (unreadable.Count == 0 && unreadableFolders.Count == 0 && oversized.Count == 0 && _mountedBuild.Value.Count == 0)
        {
            return;
        }

        var folders = RouteFolders();
        var contributing = folders.Select(folder => folder.Relative).ToHashSet(StringComparer.Ordinal);
        if (unreadableFolders.Find(contributing.Contains) is { } unreadableFolder)
        {
            throw new NetjesStartupException($"{context.AppDirectory}/{unreadableFolder} could not be listed during the client build. Make it readable and rebuild.");
        }

        bool Contributes(string source) => IsBuildName(source) && contributing.Contains(FolderOf(source));
        if (unreadable.Find(Contributes) is { } unreadableSource)
        {
            throw new NetjesStartupException($"{context.AppDirectory}/{unreadableSource} could not be read during the client build. Make it readable and rebuild.");
        }

        if (oversized.Find(source => Contributes(source) && IsImageName(Path.GetFileName(source))) is { } oversizedSource)
        {
            throw OversizedImage(oversizedSource);
        }

        var files = folders.SelectMany(folder => _mountedBuild.Value[folder.Relative].Select(source => (folder, source))).ToArray();
        if (files.Length == 0)
        {
            return;
        }

        var builtPaths = Directory.EnumerateFileSystemEntries(context.ClientDist, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(context.ClientDist, path).Replace(Path.DirectorySeparatorChar, '/'))
            .Where(path => path.Split('/', 2)[0] != ".vite" && !IsBuildSource(path))
            .ToLookup(path => PortablePart(Path.GetFileName(path)), StringComparer.OrdinalIgnoreCase);
        foreach (var (folder, source) in files)
        {
            var name = Path.GetFileName(source);
            var label = $"{context.AppDirectory}/{source}";
            if (IsImageName(name) && MetadataFiles.FileBehind(Path.Combine(MountedBuildRoot, source)) is { } info
                && info.Length > LimitMiB(name) * 1024 * 1024)
            {
                throw OversizedImage(source);
            }

            var portableSource = PortablePath(source);
            var conflict = builtPaths[name].FirstOrDefault(path =>
                string.Equals(PortablePath(path), portableSource, StringComparison.OrdinalIgnoreCase));
            if (conflict is null && IsImageName(name))
            {
                var pattern = folder.Pattern.Select(PortablePart).ToArray();
                conflict = builtPaths[folder.NameFor(name)].FirstOrDefault(path =>
                    SlotPattern.ParamsFor(pattern, PortablePath(path).Split('/')[..^1]) is not null);
            }

            if (conflict is not null)
            {
                var client = Path.GetRelativePath(context.Root, context.ClientDist).Replace(Path.DirectorySeparatorChar, '/');
                throw new NetjesStartupException($"{label} conflicts with {client}/{conflict}. Remove or rename one.");
            }
        }
    }

    private NetjesStartupException OversizedImage(string source) =>
        new($"{context.AppDirectory}/{source} exceeds the {LimitMiB(Path.GetFileName(source))} MiB limit for social images.");

    private string MountedBuildRoot => Path.Combine(context.ClientDist, ".vite", "social-images");

    private string ImagePath(Folder folder, string name)
    {
        var relative = folder.Relative.Length == 0 ? name : $"{folder.Relative}/{name}";
        var root = !context.ScansPageFiles && _mountedBuild.Value[folder.Relative].Contains(relative, StringComparer.Ordinal)
            ? MountedBuildRoot
            : Root;
        return Path.Combine(root, folder.Relative, name);
    }

    private IEnumerable<string> NamesIn(Folder folder)
    {
        if (!context.ScansPageFiles)
        {
            return _build.Value[folder.Relative].Concat(_mountedBuild.Value[folder.Relative]).Select(Path.GetFileName).OfType<string>();
        }

        try
        {
            // Match the build: do not walk through a linked folder. A file itself may be a link.
            var directory = Root;
            foreach (var part in folder.Relative.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                directory = Path.Combine(directory, part);
                if (new DirectoryInfo(directory) is not { Exists: true, LinkTarget: null })
                {
                    return [];
                }
            }

            // Read the names here, while errors from enumeration can still be handled.
            return [.. Directory.EnumerateFiles(directory).Select(Path.GetFileName).OfType<string>()];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private sealed record ImageInfo(string File, string Type, string Hash, int? Width, int? Height);

    private static int LimitMiB(string name) => name.StartsWith("opengraph-image.", StringComparison.Ordinal) ? 8 : 5;

    private ImageInfo? ReadImage(Folder folder, string name)
    {
        var path = ImagePath(folder, name);
        var limit = LimitMiB(name) * 1024 * 1024;
        try
        {
            if (MetadataFiles.FileBehind(path) is not { } info || info.Length == 0 || info.Length > limit)
            {
                return null;
            }

            var modified = info.LastWriteTimeUtc;
            var length = info.Length;
            if (_images.TryGetValue(path, out var cached) && cached.Modified == modified && cached.Length == length && cached.Image.File == info.FullName)
            {
                return cached.Image;
            }

            using var stream = info.OpenRead();
            var bytes = new byte[(int)length];
            stream.ReadExactly(bytes);
            var dimensions = ImageHeader.SizesOf(bytes, Path.GetExtension(name))?.Split('x');
            var image = new ImageInfo(info.FullName, MetadataFiles.ContentTypeOf(name), Hash(bytes)[..16],
                dimensions is [var width, _] ? int.Parse(width, CultureInfo.InvariantCulture) : null,
                dimensions is [_, var height] ? int.Parse(height, CultureInfo.InvariantCulture) : null);
            _images[path] = (modified, length, image);
            return image;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private string? AltFor(Folder folder, string name, string[] names)
    {
        var alt = Path.GetFileNameWithoutExtension(name) + ".alt.txt";
        if (!names.Contains(alt, StringComparer.Ordinal))
        {
            return null;
        }

        try
        {
            var path = ImagePath(folder, alt);
            if (MetadataFiles.FileBehind(path) is not { Length: > 0 and <= 65536 } info)
            {
                return null;
            }

            using var stream = info.OpenRead();
            using var reader = new StreamReader(stream);
            var text = new char[(int)info.Length + 1];
            var count = reader.ReadBlock(text);
            var value = new string(text, 0, count).Trim();
            return count == text.Length || value.Length == 0 ? null : value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal IReadOnlyList<FileMetadataPayload>? ForPage(PageRoute page, IReadOnlyDictionary<string, object?> values, string basePath)
    {
        var list = new List<FileMetadataPayload>();
        foreach (var relative in FoldersFor(page))
        {
            var folder = Folder.From(relative);
            var names = NamesIn(folder).Order(StringComparer.Ordinal).ToArray();
            var openGraph = Link("opengraph-image.");
            var twitter = Link("twitter-image.");
            if (openGraph is not null || twitter is not null)
            {
                list.Add(new FileMetadataPayload(relative.Length == 0 ? context.AppDirectory : $"{context.AppDirectory}/{relative}", openGraph, twitter));
            }

            FileMetadataImage? Link(string kind)
            {
                foreach (var name in names.Where(name => name.StartsWith(kind, StringComparison.Ordinal) && IsImageName(name)))
                {
                    if (folder.PathFor(name, values) is { } url && ReadImage(folder, name) is { } image)
                    {
                        return new FileMetadataImage($"{basePath}{url}?{image.Hash}", image.Type, image.Width, image.Height, AltFor(folder, name, names));
                    }
                }

                return null;
            }
        }

        return list.Count == 0 ? null : list;
    }

    private async Task ServeAsync(HttpContext http, RequestDelegate next)
    {
        var request = http.Request;
        if ((HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
            && ImageAt(request.Path.Value ?? "", expected => MetadataFiles.IsPlainRequest(http, expected)) is { } image)
        {
            await Results.File(image.File, image.Type, entityTag: new EntityTagHeaderValue($"\"{image.Hash}\""),
                enableRangeProcessing: true).ExecuteAsync(http);
            return;
        }

        await next(http);
    }

    internal bool IsServedAt(string url) =>
        ImageAt(PathString.FromUriComponent(url).Value ?? "", expected => expected == url) is not null;

    private ImageInfo? ImageAt(string path, Func<string, bool> isPlainRequest)
    {
        var index = path.LastIndexOf('/');
        if (index >= 0 && PublicName().IsMatch(path[(index + 1)..]))
        {
            var name = path[(index + 1)..];
            var url = path[..index].Split('/', StringSplitOptions.RemoveEmptyEntries);
            foreach (var folder in RouteFolders())
            {
                var suffix = folder.Suffix;
                var stem = Path.GetFileNameWithoutExtension(name);
                if (!stem.EndsWith(suffix, StringComparison.Ordinal))
                {
                    continue;
                }

                var source = stem[..(stem.Length - suffix.Length)] + Path.GetExtension(name);
                if (IsImageName(source) && SlotPattern.ParamsFor(folder.Pattern, url) is { } values
                    && folder.PathFor(source, values) is { } expected
                    && PathString.FromUriComponent(expected).Value == path
                    && isPlainRequest(expected)
                    && NamesIn(folder).Contains(source, StringComparer.Ordinal)
                    && ReadImage(folder, source) is { } image)
                {
                    return image;
                }
            }
        }

        return null;
    }

    internal IEnumerable<(string Url, string Type)> ForExport(PageRoute page, LocaleRouteEntry entry)
    {
        var url = PathString.FromUriComponent(entry.Path).Value!.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (entry.Locale is { } locale && entry.Group?.UnprefixedPath == entry.Path)
        {
            url = [locale, .. url];
        }

        var pattern = page.Pattern.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (SlotPattern.ParamsFor(pattern, url) is not { } values)
        {
            yield break;
        }

        foreach (var folder in ForPage(page, values, "") ?? [])
        {
            foreach (var image in new[] { folder.OpenGraph, folder.Twitter }.OfType<FileMetadataImage>())
            {
                yield return (image.Url.Split('?', 2)[0], image.Type);
            }
        }
    }
}

internal sealed record FileMetadataPayload(
    string Segment,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FileMetadataImage? OpenGraph,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FileMetadataImage? Twitter);

internal sealed record FileMetadataImage(
    string Url,
    string Type,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Width,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Height,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Alt);

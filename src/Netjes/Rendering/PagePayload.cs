using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Netjes.Routing;

namespace Netjes.Rendering;

// The JSON contract shared with the netjes client runtime (packages/netjes/src/payload.ts). Keep the two in sync.

internal sealed record PagePayload(
    string? Route,
    string? Page,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PageKind,
    IReadOnlyList<SegmentPayload> Segments,
    object Props,
    IReadOnlyDictionary<string, object?> Params,
    object? Shared,
    int Status,
    string Url,
    string Version,
    long RenderedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AntiforgeryPayload? Antiforgery,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<QueryPayload>? Queries,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ActionStatePayload? ActionState,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PageMetadata? Metadata,
    // A folder's social images, ordered independently of the layout chain (a folder need not have a layout).
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<FileMetadataPayload>? FileMetadata,
    // The page loader's PageMetadata.Lang: the document's lang, before the layouts' (SegmentPayload.Lang) and the root's.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Lang,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<InterceptPayload>? Intercepts,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool DraftMode,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BasePath,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Locale,
    // Alternate locales by tag, as paths below the app's base path. JsonObject preserves the configured tags.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonObject? LocaleAlternates,
    // Each mounted page package's URL for this request, by npm name (a JsonObject, which no DictionaryKeyPolicy renames).
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonObject? Mounts,
    // The second prefix of each package that has one, by npm name: { url, paths, except }. Nothing of it without one.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonObject? Placements,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DocumentPayload? Document)
{
    public string Kind => "page";
}

/// <summary>A layout sent before its page's loaders are done (<c>AnswerInParts</c>): a line of its own.</summary>
internal sealed record LayoutPayload(
    string Version,
    string Page,
    IReadOnlyList<SegmentPayload> Segments,
    IReadOnlyDictionary<string, object?> Params,
    JsonObject? Mounts,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonObject? Placements,
    string? Locale)
{
    [JsonPropertyOrder(-1)]
    public string Kind => "layout";
}

internal sealed record RedirectPayload(string Location, string Version)
{
    public string Kind => "redirect";
}

internal sealed record DocumentPayload(
    string Lang,
    DocumentAssets Assets,
    SpecialPagePayload? ErrorPage,
    ImageConfigPayload Images,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonObject? PublicConfig,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Nonce,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? VitalsEndpoint,
    // No sidecar was ready: .NET wrote the document without the page, and the client entry renders instead of hydrating.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool ClientRender = false,
    // The links to the app's metadata files (MetadataFiles), under the base path; none when it has no such files.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DocumentHeadPayload? Head = null,
    // NetjesOptions.SiteUrl: the base relative metadata URLs resolve against, unless a page's metadataBase says otherwise.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SiteUrl = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? InstantLoading = null,
    // Folders below the app directory for mounts with groups or parameters. An empty map confirms literal mounts.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonObject? MountFolders = null,
    // The same for the second prefix of a package that has one.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonObject? PlacementFolders = null,
    // NetjesLocalizationOptions.RouteParameter when different from the default, lang.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? LocaleParameter = null,
    // Only when the first (default) culture can be omitted from the URL.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? UnprefixedLocales = null);

/// <summary>The links the head gets for the app's metadata files: the icons in order, and the web app manifest.</summary>
internal sealed record DocumentHeadPayload(
    IReadOnlyList<HeadIconPayload> Icons,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Manifest);

/// <summary>An icon link: <c>rel</c> is <c>icon</c> or <c>apple-touch-icon</c>; <c>sizes</c> as the file's header gives them.</summary>
internal sealed record HeadIconPayload(
    string Rel,
    string Href,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Type,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Sizes);

/// <summary>What the <c>&lt;Image&gt;</c> component needs to build <c>srcset</c> URLs.</summary>
/// <param name="BasePath">The app's base path, for images served as is from public/ (the optimizer's url is not prefixed).</param>
internal sealed record ImageConfigPayload(
    string Path,
    IReadOnlyList<int> Widths,
    IReadOnlyList<int> Qualities,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BasePath,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Aspects,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Cuts);

/// <summary>A slot that may show this page instead, on a client navigation from inside its segment.</summary>
/// <param name="Params">The intercepting page's own route values, by position from the URL.</param>
internal sealed record InterceptPayload(
    string Segment,
    string Slot,
    string Page,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, object?>? Params = null);

internal sealed record SpecialPagePayload(string Page, IReadOnlyList<SegmentPayload> Segments);

/// <summary>A folder's segment files the client composes around the page, outermost first, and its loader's props.</summary>
internal sealed record SegmentPayload(
    string Id,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Layout,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Template,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Loading,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] object? Props = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Key = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Reused = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string?>? Slots = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Depth = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>? SlotParams = null,
    // The layout loader's PageMetadata.Lang. A reused segment has none: the client keeps the one it holds, as its props.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Lang = null)
{
    /// <summary>The segment's files; its parallel route slots resolved for <paramref name="route"/> (defaults without one).</summary>
    public static SegmentPayload From(RouteSegment segment, PageRoute? route = null) =>
        new(segment.Id, segment.Layout, segment.Template, segment.Loading, segment.Error)
        {
            Slots = segment.Slots.Count == 0
                ? null
                : new SortedDictionary<string, string?>(
                    segment.Slots.ToDictionary(s => s.Key, s => route is null ? s.Value.Default : segment.SlotFor(s.Key, route)),
                    StringComparer.Ordinal),
        };

    /// <summary>The client-side modules, for asset resolution.</summary>
    public IEnumerable<string> Modules() =>
        new[] { Layout, Template, Loading, Error }.Concat(Slots?.Values ?? []).OfType<string>();
}

internal sealed record AntiforgeryPayload(string FormFieldName, string? HeaderName, string? RequestToken);

/// <summary>A TanStack Query cache entry; <paramref name="UpdatedAt"/> is Unix milliseconds, like <c>dataUpdatedAt</c>.</summary>
internal sealed record QueryPayload(IReadOnlyList<object?> Key, object? Data, long UpdatedAt);

/// <summary>
/// The props of an error page. <paramref name="Withheld"/> says <paramref name="Message"/> is a stand-in for the
/// exception's own message, which only error details show: the client marks the error it builds from these props.
/// </summary>
internal sealed record ErrorProps(
    int Status,
    string Message,
    string? Stack,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Withheld = false);

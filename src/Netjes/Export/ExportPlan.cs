using Netjes.Routing;

namespace Netjes.Export;

/// <summary>
/// What <c>netjes export</c> writes, for the pages and sitemap it requests.
/// </summary>
internal sealed class ExportPlan
{
    private sealed record Snapshot(IReadOnlyList<LocaleRouteEntry> Pages, ILookup<LocaleGroup?, LocaleRouteEntry> Groups);

    private volatile Snapshot? _snapshot;

    /// <summary>The pages in writing order. Null outside an export and in an export that cannot run.</summary>
    public IReadOnlyList<LocaleRouteEntry>? Pages => _snapshot?.Pages;

    /// <summary>Publishes the pages and their locale groups before the first request.</summary>
    public void SetPages(IReadOnlyList<LocaleRouteEntry> pages) =>
        _snapshot = new Snapshot(pages, pages.Where(p => p.Group is not null).ToLookup(p => p.Group));

    public IEnumerable<LocaleRouteEntry> InGroup(LocaleGroup? group) =>
        _snapshot?.Groups[group] ?? [];
}

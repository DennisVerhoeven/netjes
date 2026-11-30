namespace Blog.Features.Docs;

/// <summary>The docs section, on the app router: app/docs/layout.tsx and app/docs/[...path]/page.tsx.</summary>
public static class DocsPages
{
    public sealed record DocLink(string Path, string Title);

    public sealed record DocsLayoutProps(IReadOnlyList<DocLink> Toc);

    public sealed record DocProps(Doc Doc);

    public sealed record EditionResponse(string Edition);

    public static void MapDocsPages(this IEndpointRouteBuilder app)
    {
        // Runs once per visit to /docs: navigating between docs pages reuses the table of contents.
        app.MapLayoutLoader("/docs", (DocsStore docs) =>
            Page.Props(new DocsLayoutProps([.. docs.All.Select(d => new DocLink(d.Path, d.Title))])));

        // A catch-all route value arrives as the remaining path, e.g. "getting-started/routing". An unknown path
        // renders app/docs/not-found.tsx inside the docs layout.
        app.MapPageLoader("/docs/[...path]", (string path, DocsStore docs) =>
            docs.Find(path) is { } doc
                ? Page.Props(new DocProps(doc))
                    // Seeded into the page's TanStack Query cache (key ["docs", "edition"], see DocsEdition.tsx), which is how a
                    // page a service worker kept shows the edition it was kept at, and asks again once it is old.
                    .WithQuery(["docs", "edition"], new EditionResponse(docs.Edition))
                    .WithMetadata(new PageMetadata { Title = doc.Title, Description = doc.Blocks.FirstOrDefault()?.Text })
                : Page.NotFound())
            // A service worker may keep every doc for offline use (examples/Blog/sw.ts).
            .AvailableOffline()
            // For `netjes export`: every doc, like generateStaticParams. Catch-all values are the path's segments.
            .StaticParams<DocsStore>(docs => docs.All.Select(d => new { path = d.Path.Split('/') }));

        // The client reads the edition again when a doc it shows is older than the query's stale time.
        app.MapGet("/api/docs/edition", (DocsStore docs) => TypedResults.Ok(new EditionResponse(docs.Edition)));

        app.MapGet("/docs", () => Results.Redirect("/docs/introduction"));
    }
}

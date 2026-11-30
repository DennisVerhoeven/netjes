using System.Net;
using System.Text.RegularExpressions;
using Netjes.Tests.Endpoints;

namespace Netjes.Tests.Rendering;

/// <summary>
/// A document rendered end to end, as in production: the server builds the payload, the sidecar Netjes ships renders
/// it with the package's compiled server renderer (<c>packages/netjes/dist</c>, which <c>npm run build</c> writes), and
/// the page sits under a real layout module that exports a viewport and no metadata.
/// </summary>
public partial class ViewportRenderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Icon = "<svg xmlns=\"http://www.w3.org/2000/svg\"/>";

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Netjes.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Repository root not found.");
    }

    private static string FileUrl(string path) => new Uri(path).AbsoluteUri;

    /// <summary>
    /// What a build leaves, but with modules of a few lines: the client manifest, the metadata file the plugin copied
    /// and its list, and a server entry that renders with the package's own server renderer.
    /// </summary>
    private static void WriteBuild(string root)
    {
        var repo = RepoRoot();
        var react = FileUrl(Path.Combine(repo, "node_modules", "react", "index.js"));
        var client = Path.Combine(root, "dist", "client");
        var server = Path.Combine(root, "dist", "server");
        var modules = Path.Combine(root, "modules");
        Directory.CreateDirectory(Path.Combine(client, ".vite"));
        Directory.CreateDirectory(server);
        Directory.CreateDirectory(modules);
        File.WriteAllText(Path.Combine(client, ".vite", "manifest.json"), """
            {
              "node_modules/netjes/dist/client-entry.js": { "file": "assets/client-entry-AAA.js", "src": "node_modules/netjes/dist/client-entry.js", "isEntry": true },
              "app/layout.tsx": { "file": "assets/layout-BBB.js", "src": "app/layout.tsx", "isDynamicEntry": true },
              "app/page.tsx": { "file": "assets/page-CCC.js", "src": "app/page.tsx", "isDynamicEntry": true },
              "app/about/page.tsx": { "file": "assets/about-DDD.js", "src": "app/about/page.tsx", "isDynamicEntry": true }
            }
            """);
        File.WriteAllText(Path.Combine(client, "icon.svg"), Icon);
        File.WriteAllText(Path.Combine(client, ".vite", "metadata-files.json"), """{ "files": ["icon.svg"] }""");
        // The layout as an app writes it, compiled: a viewport and no metadata.
        File.WriteAllText(Path.Combine(modules, "layout.mjs"), $$"""
            import React from '{{react}}';
            export const viewport = { initialScale: 2, themeColor: '#336699', colorScheme: 'light dark' };
            export default function Layout({ children }) { return React.createElement('main', null, children); }
            """);
        File.WriteAllText(Path.Combine(modules, "page.mjs"), $$"""
            import React from '{{react}}';
            export default function Page() { return React.createElement('h1', null, 'Home'); }
            """);
        // A page whose metadata URLs are relative, which the server's SiteUrl makes absolute.
        File.WriteAllText(Path.Combine(modules, "about.mjs"), $$"""
            import React from '{{react}}';
            export const metadata = { alternates: { canonical: '/about' }, openGraph: { images: '/og.png' } };
            export default function About() { return React.createElement('h1', null, 'About'); }
            """);
        // Vite's virtual modules, which the package's compiled modules import, as the plugin would provide them.
        File.WriteAllText(Path.Combine(server, "server-entry.js"), $$"""
            import { registerHooks } from 'node:module';
            const virtual = {
              'virtual:netjes/query': 'export const QueryShell = undefined;',
              'virtual:netjes/pages': 'export const pages = {}; export const appDir = "app"; export const packages = [];',
            };
            registerHooks({
              resolve(specifier, context, next) {
                return specifier in virtual
                  ? { url: 'data:text/javascript,' + encodeURIComponent(virtual[specifier]), shortCircuit: true }
                  : next(specifier, context);
              },
            });
            const { createServerRenderer } = await import('{{FileUrl(Path.Combine(repo, "packages", "netjes", "dist", "server-render.js"))}}');
            export const { render, renderToStream } = createServerRenderer({
              '/app/layout.tsx': () => import('{{FileUrl(Path.Combine(modules, "layout.mjs"))}}'),
              '/app/page.tsx': () => import('{{FileUrl(Path.Combine(modules, "page.mjs"))}}'),
              '/app/about/page.tsx': () => import('{{FileUrl(Path.Combine(modules, "about.mjs"))}}'),
            });
            """);
        File.WriteAllText(Path.Combine(root, "package.json"), """{ "type": "module" }""");
    }

    [Fact]
    public async Task ALayoutViewport_WithoutMetadata_IsTheDocumentsOneViewportTag_BesideTheIconLinks()
    {
        await using var app = await TestApp.StartAsync(
            [],
            environment: "Production",
            prepareRoot: WriteBuild,
            sidecar: Path.Combine(RepoRoot(), "packages", "netjes", "sidecar", "server.mjs"));

        var response = await app.GetDocumentAsync("/");
        var html = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<main><h1>Home</h1></main>", html);
        var head = html[..html.IndexOf("</head>", StringComparison.Ordinal)];
        Assert.Equal(["<meta name=\"viewport\" content=\"width=device-width, initial-scale=2\"/>"], [.. ViewportRegex().Matches(html).Select(m => m.Value)]);
        Assert.Contains("<meta name=\"viewport\"", head);
        Assert.Contains("<meta name=\"theme-color\" content=\"#336699\"/>", head);
        Assert.Contains("<meta name=\"color-scheme\" content=\"light dark\"/>", head);
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Icon)))[..16];
        Assert.Contains($"<link rel=\"icon\" href=\"/icon.svg?{hash}\" type=\"image/svg+xml\" sizes=\"any\"/>", head);
    }

    [Fact]
    public async Task TheSiteUrl_ReachesTheRenderedHead_AsTheBaseOfRelativeMetadataUrls()
    {
        await using var app = await TestApp.StartAsync(
            [],
            environment: "Production",
            prepareRoot: WriteBuild,
            sidecar: Path.Combine(RepoRoot(), "packages", "netjes", "sidecar", "server.mjs"),
            configure: o => o.SiteUrl = new Uri("https://site.example/"));

        var html = await (await app.GetDocumentAsync("/about")).Content.ReadAsStringAsync(Ct);
        var head = html[..html.IndexOf("</head>", StringComparison.Ordinal)];

        Assert.Contains("<link rel=\"canonical\" href=\"https://site.example/about\"/>", head);
        Assert.Contains("<meta property=\"og:image\" content=\"https://site.example/og.png\"/>", head);
    }

    [GeneratedRegex("<meta name=\"viewport\"[^>]*>")]
    private static partial Regex ViewportRegex();
}

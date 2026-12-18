using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Netjes.Tests.Endpoints;

namespace Netjes.Tests.Routing;

public class LocalizedGuessTests
{
    [Fact]
    public async Task BrowserMatchesThePageAndFoldersSelectedByTheServer()
    {
        var rows = new List<string>();
        foreach (var packages in new[] { "none", "one", "two", "nested" })
        foreach (var root in new[] { false, true })
        foreach (var language in new[] { "", "lang", "culture" })
        foreach (var prefixed in new[] { false, true })
        foreach (var slots in new[] { false, true })
        foreach (var shape in new[] { "literal", "group", "tenant" })
        {
            var localized = language.Length > 0;
            if (!localized && !prefixed) continue;
            var locale = localized ? $"[{language}]" : "site";
            var world = shape == "literal" ? locale : locale + "/(world)";
            var folder = shape == "tenant" ? world + "/[tenant]" : world;
            var files = new List<string>
            {
                $"app/{world}/layout.tsx", $"app/{world}/home/page.tsx", "app/outside/page.tsx",
                $"app/{world}/items/fixed/page.tsx", $"app/{world}/items/[id]/page.tsx", $"app/{world}/items/[...rest]/page.tsx"
            };
            if (slots) files.Add($"app/{world}/@side/default.tsx");
            if (root) files.AddRange([$"app/{locale}/page.tsx", $"app/{locale}/loading.tsx"]);
            var mounts = new Dictionary<string, string>();
            var targets = new List<string> { "store", "guide" };
            foreach (var name in targets)
            {
                var parent = name == "guide" && packages == "nested" ? folder + "/store" : folder;
                if (packages == "none" || (name == "guide" && packages == "one"))
                {
                    files.Add($"app/{parent}/{name}/page.tsx");
                    files.Add($"app/{parent}/{name}/loading.tsx");
                }
                else mounts[name] = $"/{parent}/{name}";
            }
            string[] packageFiles = ["page.tsx", "loading.tsx"];
            await using var app = await TestApp.StartAsync(files, pathBase: "/base",
                services: !localized ? null : s => s.AddNetjesLocalization(o =>
                {
                    o.SupportedCultures = ["en", "nl"];
                    o.RouteParameter = language;
                    o.PrefixDefaultLocale = prefixed;
                }),
                configureApp: !localized ? null : a => a.UseNetjesLocalization(),
                prepareRoot: dir =>
                {
                    foreach (var name in mounts.Keys) TestPagePackage.Install(dir, packageFiles, name);
                },
                map: a =>
                {
                    foreach (var (name, prefix) in mounts)
                        a.MapPagePackage(new PagePackage(name, typeof(TestPagePackage).Assembly), prefix);
                });

            var contexts = new List<object>();
            var answers = new List<object>();
            foreach (var basePath in new[] { "", "/base" })
            {
                foreach (var prefix in localized ? new[] { prefixed ? "/en" : "", "/nl" } : ["/site"])
                {
                    var path = prefix + (shape == "tenant" ? "/acme" : "");
                    await AddSource(basePath, prefix + "/home");
                    await AddSource(basePath, path + "/store");
                    foreach (var suffix in new[] { path + "/store", path + (packages == "nested" ? "/store/guide" : "/guide"),
                        prefix + "/items/fixed", prefix + "/items/one", prefix + "/items/one/two" })
                        await AddTarget(basePath + suffix);
                }
                await AddSource(basePath, "/outside");
                await AddTarget(basePath + "/outside");
            }
            async Task AddSource(string basePath, string path)
            {
                using var response = await app.GetDocumentAsync(basePath + path);
                response.EnsureSuccessStatusCode();
                var source = app.Renderer.LastPayload;
                var document = source["document"]!;
                AssertSamePrefixes(document["unprefixedLocales"]);
                contexts.Add(new { basePath, path, locale = source["locale"], mounts = source["mounts"],
                    mountFolders = document["mountFolders"], localeParameter = document["localeParameter"],
                    unprefixedLocales = document["unprefixedLocales"] });
            }
            void AssertSamePrefixes(System.Text.Json.Nodes.JsonNode? value)
            {
                if (prefixed) Assert.Null(value);
                else Assert.Equal(["en", "nl"], value!.Deserialize<string[]>()!);
            }
            async Task AddTarget(string url)
            {
                var data = await app.GetDataJsonAsync(url);
                Assert.Equal(200, (int?)data["status"]);
                answers.Add(new { url, page = data["page"], ids = data["segments"]!.AsArray().Select(s => (string?)s!["id"]) });
            }
            rows.Add(JsonSerializer.Serialize(new
            {
                shape = new { packages, root, language, prefixed, slots, shape },
                files = files.Concat(mounts.Keys.SelectMany(name => packageFiles.Select(file => $"{name}/app/{file}"))),
                contexts, targets = answers
            }));
        }

        using var check = Process.Start(new ProcessStartInfo("node")
        {
            ArgumentList = { "--experimental-strip-types", Path.Combine(SegmentFixtureTests.RepoRoot(), "packages", "netjes", "test", "fixtures", "segments", "check-guesses.mjs") },
            RedirectStandardInput = true, RedirectStandardError = true, UseShellExecute = false
        })!;
        var errors = check.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        foreach (var row in rows) await check.StandardInput.WriteLineAsync(row);
        check.StandardInput.Close();
        await check.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.True(check.ExitCode == 0, await errors);
    }
}

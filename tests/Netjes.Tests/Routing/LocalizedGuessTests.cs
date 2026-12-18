using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Netjes.Routing;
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
            void AssertSamePrefixes(JsonNode? value)
            {
                if (prefixed) Assert.Null(value);
                else Assert.Equal(["en", "nl"], value!.Deserialize<string[]>()!);
            }
            async Task AddTarget(string url)
            {
                var data = await app.GetDataJsonAsync(url);
                Assert.Equal(200, (int?)data["status"]);
                answers.Add(new { url, page = data["page"], mounts = data["mounts"], ids = data["segments"]!.AsArray().Select(s => (string?)s!["id"]) });
            }
            rows.Add(JsonSerializer.Serialize(new
            {
                shape = new { packages, root, language, prefixed, slots, shape },
                files = files.Concat(mounts.Keys.SelectMany(name => packageFiles.Select(file => $"{name}/app/{file}"))),
                contexts, targets = answers
            }));
        }

        // 192 localized shapes with 5 sources and 11 targets, 48 others with 3 and 6, at two base paths.
        await CompareAsync(rows, 2 * (192 * 5 * 11 + 48 * 3 * 6));
    }

    /// <summary>
    /// Page folders nobody would pick by hand: literal language folders beside their siblings, catch-alls beside and below
    /// the language folder, its name in another case than the option's, packages beside all of them, and in every second app
    /// pages of its own in place of a package's. The seed is the app's number, so a failure is the same app every time.
    /// </summary>
    [Fact]
    public async Task BrowserMatchesTheServerInGeneratedApps()
    {
        string[] first = ["[lang]", "[lang]", "[lang]", "[lang]", "en", "nl", "(a)", "(a)", "store", "guide", "[slug]", "[...rest]", "[[...rest]]"];
        string[] deeper = ["store", "store", "guide", "guide", "en", "nl", "(b)", "[id]", "[...rest]", "[[...rest]]"];
        string[] words = ["en", "nl", "EN", "store", "guide", "x"];
        var rows = new ConcurrentBag<string>();
        var compared = 0;
        var replaced = 0;
        await Parallel.ForAsync(0, 120, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = TestContext.Current.CancellationToken }, async (seed, _) =>
        {
            var random = new Random(seed);
            var files = new SortedSet<string>(StringComparer.Ordinal);
            for (var pages = random.Next(2, 7); pages > 0; pages--)
            {
                var folders = new List<string>();
                for (var depth = random.Next(0, 4); depth > 0 && !(folders.Count > 0 && folders[^1].Contains("...")); depth--)
                {
                    var choices = folders is [] or ["(a)"] ? first : deeper;
                    var folder = choices[random.Next(choices.Length)];
                    if (!folders.Contains(folder) || folder[0] is not ('[' or '(')) folders.Add(folder);
                }
                files.Add(string.Join('/', ["app", .. folders, "page.tsx"]));
                for (var i = 0; i <= folders.Count; i++)
                {
                    var folder = string.Join('/', ["app", .. folders.Take(i)]);
                    if (random.Next(10) < 4) files.Add(folder + "/layout.tsx");
                    if (random.Next(10) < 3) files.Add(folder + "/loading.tsx");
                }
            }
            var prefixed = random.Next(2) == 0;
            var (folderName, parameter) = random.Next(4) switch { 0 => ("[Lang]", "lang"), 1 => ("[lang]", "LANG"), _ => ("[lang]", "lang") };
            files = [.. files.Select(f => f.Replace("[lang]", folderName))];
            string[] packageFiles = ["page.tsx", "loading.tsx", "view/page.tsx"];
            var mounts = new Dictionary<string, string>();
            if (random.Next(3) > 0) mounts["shop"] = (random.Next(4) == 0 ? "" : "/(team)/[lang]") + (random.Next(3) == 0 ? "/[tenant]" : "") + "/shop";
            if (random.Next(3) == 0) mounts["info"] = (random.Next(2) == 0 ? mounts.GetValueOrDefault("shop") : "/[LANG]/(world)") + "/info";
            var ownPages = seed % 2 == 0 ? mounts.Values.SelectMany(prefix => new[] { prefix, prefix + "/view" }).ToHashSet() : [];
            string OwnFolder(string folder) => "app" + folder.Replace("[LANG]", folderName); // The app has one language folder, the package may spell it otherwise.
            files.UnionWith(ownPages.Select(folder => OwnFolder(folder) + "/page.tsx"));
            // Windows and macOS have one folder for two names that differ in case only, and then the list isn't what is on the disk.
            var onDisk = files.SelectMany(f => f.Split('/').Select((_, i) => string.Join('/', f.Split('/').Take(i)))).ToHashSet();
            Assert.Equal(onDisk.Count, onDisk.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            TestApp app;
            try
            {
                app = await TestApp.StartAsync(files,
                    services: s => s.AddNetjesLocalization(o =>
                    {
                        o.SupportedCultures = ["en", "nl"];
                        o.RouteParameter = parameter;
                        o.PrefixDefaultLocale = prefixed;
                    }),
                    configureApp: a => a.UseNetjesLocalization(),
                    prepareRoot: dir =>
                    {
                        foreach (var name in mounts.Keys) TestPagePackage.Install(dir, packageFiles, name);
                    },
                    map: a =>
                    {
                        foreach (var (name, prefix) in mounts)
                        {
                            var mount = a.MapPagePackage(new PagePackage(name, typeof(TestPagePackage).Assembly), prefix);
                            foreach (var folder in new[] { prefix, prefix + "/view" }.Where(ownPages.Contains))
                                mount.Override(string.Concat(folder.Split('/').Where(f => f.Length > 0 && f[0] != '(').Select(f => "/" + f)));
                        }
                    });
            }
            catch (RouteConflictException)
            {
                return; // Two of the generated pages have one URL: such an app does not start.
            }
            await using var started = app;

            var targets = new List<object>();
            JsonNode? source = null;
            foreach (var url in words.SelectMany(a => words.Select(b => $"/{a}/{b}")).Concat(words.Select(a => "/" + a)).Append("/")
                .Concat(Enumerable.Range(0, 12).Select(_ => "/" + string.Join('/', random.GetItems(words, 3))))
                .Concat(new[] { "", "/nl", "/EN" }.SelectMany(p => new[] { "/shop", "/shop/view", "/x/shop", "/info", "/shop/info", "/x/shop/info" }.Select(s => p + s))).Distinct())
            {
                using var response = await app.GetDataAsync(url);
                if (!response.IsSuccessStatusCode) continue;
                var data = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
                if (data["page"] is null) continue; // A redirect to the address without the default language.
                if (ownPages.Any(folder => OwnFolder(folder) + "/page.tsx" == (string?)data["page"])) Interlocked.Increment(ref replaced);
                targets.Add(new { url, page = (string?)data["page"], mounts = data["mounts"], ids = data["segments"]!.AsArray().Select(s => (string?)s!["id"]) });
                if (source is not null) continue;
                using var document = await app.GetDocumentAsync(url);
                source = app.Renderer.LastPayload;
            }
            if (source is null) return;
            Interlocked.Add(ref compared, targets.Count);
            rows.Add(JsonSerializer.Serialize(new
            {
                shape = new { seed, prefixed, parameter, files, mounts }, targets,
                files = files.Concat(mounts.Keys.SelectMany(name => packageFiles.Select(file => $"{name}/app/{file}"))),
                contexts = new[] { new { basePath = "", locale = source["locale"], localeAlternates = source["localeAlternates"], mounts = source["mounts"],
                    mountFolders = source["document"]!["mountFolders"], localeParameter = source["document"]!["localeParameter"],
                    unprefixedLocales = source["document"]!["unprefixedLocales"] } }
            }));
        });

        Assert.True(compared > 2000, $"only {compared} addresses to compare");
        Assert.True(replaced > 50, $"only {replaced} of them at an app's page in place of a package's");
        await CompareAsync(rows.OrderBy(r => r.Length), compared);
    }

    private static async Task CompareAsync(IEnumerable<string> rows, int expected)
    {
        using var check = Process.Start(new ProcessStartInfo("node")
        {
            ArgumentList = { "--experimental-strip-types", Path.Combine(SegmentFixtureTests.RepoRoot(), "packages", "netjes", "test", "fixtures", "segments", "check-guesses.mjs"), $"{expected}" },
            RedirectStandardInput = true, RedirectStandardError = true, UseShellExecute = false
        })!;
        var errors = check.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        foreach (var row in rows) await check.StandardInput.WriteLineAsync(row);
        check.StandardInput.Close();
        await check.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.True(check.ExitCode == 0, await errors);
    }
}

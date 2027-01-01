using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Netjes.Routing;
using Netjes.Tests.Endpoints;

namespace Netjes.Tests.Routing;

/// <summary>
/// Apps that have a page package at two prefixes, compared between the server and the code the browser runs: which page an
/// address has, the folders around it and what shows while it loads, the document <c>renderDocument</c> builds, and where
/// the package's links go. The seed is the app's number, so a failure is the same app every time. With
/// <c>COMPARISON_OUTPUT</c>, a folder, what each side answered is kept there, in <c>server.json</c> and <c>client.json</c>.
/// </summary>
public class PlacementComparisonTests
{
    private const int Apps = 96;
    private const string Package = TestPagePackage.Name;

    /// <summary>The package's own prefix and its second one: beside each other, and one inside the other (the other way around too).</summary>
    private static readonly (string First, string Second)[] Siblings =
    [
        ("/desk", "/office"), ("/(site)/desk", "/(staff)/office"), ("/(team)/desk", "/(team)/office"), ("/ops/desk", "/ops/office"),
        ("/ops/(team)/desk", "/ops/manage/office"), ("/[tenant]/desk", "/[tenant]/office"), ("/desk", "/[tenant]/office"), ("/[tenant]/desk", "/office"),
        ("/[tenant]/desk", "/[region]/(staff)/office"),
    ];

    private static readonly (string Outer, string Inner)[] Nested =
    [
        ("/desk", "/desk/office"), ("/desk", "/desk/tools/office"), ("/(site)/desk", "/(site)/desk/(staff)/office"), ("/desk", "/(staff)/desk/office"),
        ("/", "/office"), ("/", "/tools/(staff)/office"), ("/[tenant]/desk", "/[tenant]/desk/office"), ("/[tenant]", "/[tenant]/office"),
    ];

    private static readonly string[] Pages =
    [
        "", "reports", "reports/[id]", "reports/[id]/edit", "people", "people/[id]", "people/[id]/roles", "people/join", "people/join/[token]",
        "settings", "settings/theme", "settings/[section]", "settings/theme/colors", "logs/[[...filters]]", "guide/[...rest]", "archive/2024", "[page]",
    ];

    private static readonly string[] Links =
    [
        "/", "/?page=2", "/reports/7?tab=a#top", "/people", "/people/a%20b", "/People/o'brien", "/p%65ople/7", "/people/join", "/people/join/x?next=/desk",
        "/peoples", "/settings", "/settings/theme", "/settings/theme/colors", "/logs", "/logs/a/b", "/archive/2024#x", "/people%2F7",
    ];

    private sealed record Shape(
        string First, string Second, string[] Paths, string[] Except, string[] PackageFiles, string[] AppFiles, string? Override, bool? Prefixed, string PathBase)
    {
        public PagePackagePlacement Placement() => new(Second, Paths, Except);

        public Task<TestApp> StartAsync() => TestApp.StartAsync(
            AppFiles,
            pathBase: PathBase,
            services: Prefixed is not { } prefixed ? null : s => s.AddNetjesLocalization(o =>
            {
                o.SupportedCultures = ["en", "nl"];
                o.PrefixDefaultLocale = prefixed;
            }),
            configureApp: Prefixed is null ? null : a => a.UseNetjesLocalization(),
            prepareRoot: root => TestPagePackage.Install(root, PackageFiles),
            map: a =>
            {
                var mount = a.MapPagePackage(TestPagePackage.Descriptor, First, Placement());
                if (Override is { } page) mount.Override(page);
            });
    }

    private static T Any<T>(Random random, IReadOnlyList<T> items) => items[random.Next(items.Count)];

    private static string[] Url(string path) => [.. path.Split('/').Where(f => f.Length > 0 && f[0] != '(')];

    private static string Join(params string[] parts) => string.Join('/', parts.SelectMany(p => p.Split('/')).Where(p => p.Length > 0));

    private static Shape Generate(int seed)
    {
        var random = new Random(seed);
        var (first, second) = (seed % 3) switch
        {
            0 => Siblings[seed / 3 % Siblings.Length],
            1 => Nested[seed / 3 % Nested.Length],
            _ => (Nested[seed / 3 % Nested.Length].Inner, Nested[seed / 3 % Nested.Length].Outer),
        };
        bool? prefixed = random.Next(4) == 0 ? random.Next(2) == 0 : null;
        if (prefixed is not null) (first, second) = ("/[lang]" + first.TrimEnd('/'), "/[lang]" + second.TrimEnd('/'));

        string[] places = [.. new[] { "/people", "/settings", "/logs", "/reports", "/archive/2024", "/settings/theme" }.Where(_ => random.Next(3) == 0)];
        if (places.Length == 0) places = ["/people"];
        var inside = seed % 3 > 0 ? Inside.Of(first, second, new Random(~seed)) : null;
        string[] except = [.. new[] { "/people/join", "/settings/theme" }.Where(p => places.Any(placed => p.StartsWith(placed + "/", StringComparison.Ordinal)) && !places.Contains(p) && random.Next(2) == 0)];
        if (inside is not null) (places, except) = inside.Place(places, except);
        var placement = new PagePackagePlacement(second, places, except);

        var pages = Pages.Where(_ => random.Next(2) == 0).Append("people").Distinct().ToArray();
        var files = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var page in pages)
        {
            AddPage(files, Join(Any(random, ["", "", "(center)", "(center)", "(quiet)"]), page), random);
        }

        foreach (var folder in inside?.Pages ?? []) AddPage(files, folder, inside!.Random);

        if (random.Next(5) == 0) files.UnionWith(["@side/default.tsx", "@side/people/page.tsx"]);

        // The app has files of its own above the prefixes, and pages where the package has none or lets the app replace one.
        var prefixes = new[] { Join("app", first), Join("app", second) };
        bool InAPrefix(string folder) => prefixes.Any(p => folder == p || folder.StartsWith(p + "/", StringComparison.Ordinal));
        var own = new SortedSet<string>(StringComparer.Ordinal) { Join("app", prefixed is null ? "" : "[lang]", "about", "page.tsx") };
        foreach (var prefix in prefixes)
        {
            var above = prefix.Split('/');
            for (var i = 1; i < above.Length; i++)
            {
                var folder = Join(above[..i]);
                if (InAPrefix(folder)) continue;
                if (random.Next(2) == 0) own.Add(Join(folder, "layout.tsx"));
                if (random.Next(2) == 0) own.Add(Join(folder, "loading.tsx"));
            }
        }

        if (!Url(first).Concat(Url(second)).Any(s => s == "about"))
        {
            foreach (var page in pages.Where(p => placement.Covers("/" + p) && random.Next(3) == 0))
            {
                own.Add(Join("app", first, page, "page.tsx"));
            }
        }

        if (inside is not null) own.UnionWith(inside.AppFiles(files));

        string? replaced = null;
        if (random.Next(4) == 0)
        {
            var folder = Any(random, [.. files.Where(f => f.EndsWith("page.tsx", StringComparison.Ordinal) && f[0] != '@')])[..^"page.tsx".Length];
            var prefix = placement.Covers("/" + Join(Url(folder))) ? second : first;
            own.Add(Join("app", prefix, folder, "page.tsx"));
            replaced = "/" + Join(Url(Join(prefix, folder)));
        }

        return new Shape(first, second, places, except, [.. files], [.. own], replaced, prefixed, random.Next(3) == 0 ? "/base" : "");
    }

    /// <summary>A page, with files of its own in some of the folders above it.</summary>
    private static void AddPage(SortedSet<string> files, string folder, Random random)
    {
        files.Add(Join(folder, "page.tsx"));
        var above = folder.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i <= above.Length; i++)
        {
            foreach (var (file, chance) in new[] { ("layout", 4), ("loading", 4), ("template", 1), ("error", 1), ("not-found", 1) })
            {
                if (random.Next(10) < chance) files.Add(Join([.. above[..i], file + ".tsx"]));
            }
        }
    }

    /// <summary>
    /// Pages of the package's outer prefix inside the inner one: in the folder the inner one is called after, or at its
    /// address in another. In some apps the inner prefix has all its pages in such a folder too.
    /// </summary>
    private sealed record Inside(string Inner, bool InnerIsSecond, string Way, string Address, bool OneFolder, string[] Pages, Random Random)
    {
        public static Inside Of(string first, string second, Random random)
        {
            var (outer, inner) = Url(first).Length < Url(second).Length ? (first, second) : (second, first);
            var address = Join(Url(inner)[Url(outer).Length..]);
            var oneFolder = inner.StartsWith(outer.TrimEnd('/') + "/", StringComparison.Ordinal);
            var way = oneFolder ? Join(inner[outer.TrimEnd('/').Length..]) : address;
            string[] pages = [.. new[] { "extra", "extra/[id]", "extra/team/all" }.Where(_ => random.Next(3) > 0)
                .Select(page => Join(Any(random, ["", "", "", "(center)"]), Any(random, [way, way, address]), page))];
            return new Inside(inner, inner == second, way, address, oneFolder, pages, random);
        }

        public (string[] Paths, string[] Except) Place(string[] paths, string[] except) =>
            !InnerIsSecond ? ([.. paths, "/" + Address], except)
            : Pages.Length == 3 ? (["/" + Address], [$"/{Address}/extra/team"])
            : (paths, except);

        /// <summary>Files of the app in the folder of both, where the package has none of that name.</summary>
        public IEnumerable<string> AppFiles(SortedSet<string> package)
        {
            if (!OneFolder) yield break;
            foreach (var folder in new[] { "", "extra", "people" })
            {
                foreach (var file in new[] { "layout.tsx", "loading.tsx" })
                {
                    if (Random.Next(3) == 0 && !package.Contains(Join(Way, folder, file)) && (folder != "people" || !package.Contains(Join(folder, file)))) yield return Join("app", Inner, folder, file);
                }
            }

            foreach (var page in new[] { "own", "extra/own", "people/own" })
            {
                if (Random.Next(2) == 0) yield return Join("app", Inner, page, "page.tsx");
            }
        }
    }

    [Fact]
    public async Task TheBrowserAgreesWithTheServer_InGeneratedApps()
    {
        var startupFailures = new ConcurrentBag<string>();
        var inputs = new ConcurrentDictionary<int, string>();
        var answers = new ConcurrentDictionary<int, List<JsonObject>>();
        await Parallel.ForAsync(0, Apps, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = TestContext.Current.CancellationToken }, async (seed, _) =>
        {
            var shape = Generate(seed);
            TestApp app;
            try
            {
                app = await shape.StartAsync();
            }
            catch (Exception e)
            {
                startupFailures.Add($"{seed}: {e.Message} {JsonSerializer.Serialize(shape)}");
                return;
            }

            await using var started = app;
            (inputs[seed], answers[seed]) = await ObserveAsync(seed, shape, app);
        });

        Assert.True(startupFailures.IsEmpty, $"{startupFailures.Count} apps don't start:\n" + string.Join('\n', startupFailures.Take(5)));
        var server = new JsonArray([.. answers.OrderBy(a => a.Key).SelectMany(a => a.Value)]);
        var client = await ClientAsync(inputs.OrderBy(i => i.Key).Select(i => i.Value), server, startupFailures);
        var different = server.Zip(client).Where(pair => !JsonNode.DeepEquals(pair.First, pair.Second)).ToList();
        Assert.True(different.Count == 0, $"{different.Count} of {server.Count} rows differ:\n" + string.Join('\n', different.Take(3).Select(pair =>
            $"{pair.First!["kind"]} {pair.First["url"]} (from {pair.First["from"]}): " + string.Join("; ", ((JsonObject)pair.First).Where(f => !JsonNode.DeepEquals(f.Value, pair.Second![f.Key]))
                .Select(f => $"{f.Key} is {f.Value?.ToJsonString()} on the server and {pair.Second![f.Key]?.ToJsonString()} in the browser")) +
            $"\n{JsonSerializer.Serialize(Generate((int)pair.First["app"]!))}")));
        Assert.Equal(server.Count, client.Count);
        foreach (var (kind, least) in new[] { ("pending", 3000), ("document", 700), ("links", 800) })
        {
            var rows = server.Count(row => (string?)row!["kind"] == kind);
            Assert.True(rows >= least, $"only {rows} rows of {kind}");
        }

        Assert.True(server.Count(row => row!["page"] is null && (string?)row["kind"] == "pending") > 100, "too few addresses without a page");
    }

    /// <summary>Each of these apps starts as it is generated, and doesn't with one mistake in it.</summary>
    [Fact]
    public async Task OneMistake_StopsTheApp_InGeneratedApps()
    {
        var refused = new ConcurrentDictionary<string, int>();
        await Parallel.ForAsync(0, 24, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = TestContext.Current.CancellationToken }, async (seed, _) =>
        {
            var shape = Generate(seed);
            var page = shape.PackageFiles.First(f => f.EndsWith("page.tsx", StringComparison.Ordinal) && f[0] != '@');
            var at = shape.Placement().Covers("/" + Join(Url(page[..^"page.tsx".Length]))) ? shape.Second : shape.First;
            var mistakes = new List<(string Name, Shape App, string Message)>
            {
                ("one URL for both prefixes", shape with { Second = "/(again)" + shape.First.TrimEnd('/') }, "which is the URL of its own prefix"),
                ("an exception that is none", shape with { Except = ["/elsewhere"] }, "an exception is below a path that the placement names"),
                ("a path that is no path of a package", shape with { Paths = ["/people/[id]"] }, "is no path a placement can name"),
                ("two pages at one address", shape with { AppFiles = [.. shape.AppFiles.Append(Join("app", at, page)).Distinct()], Override = null }, ".Override("),
                ("two layouts in one folder", shape with
                {
                    PackageFiles = [.. shape.PackageFiles.Append("layout.tsx").Distinct()],
                    AppFiles = [.. shape.AppFiles, Join("app", shape.First, "layout.tsx"), Join("app", shape.Second, "layout.tsx")],
                }, "layout.tsx"),
            };
            if (seed % 3 > 0)
            {
                // A page of the inner prefix, and one of the outer prefix at its address.
                var inside = Inside.Of(shape.First, shape.Second, new Random(0));
                var same = Join(inside.InnerIsSecond ? shape.Paths[0] : "", "again");
                mistakes.Add(("a page of each prefix at one address", shape with
                {
                    PackageFiles = [.. shape.PackageFiles, Join(same, "page.tsx"), Join(inside.Address, same, "page.tsx")],
                    Except = shape.Paths[0] == "/" + inside.Address ? [.. shape.Except, $"/{inside.Address}/{inside.Address}"] : shape.Except,
                }, "Give one of the prefixes another address."));
            }

            foreach (var (name, app, message) in mistakes)
            {
                var error = await Record.ExceptionAsync(async () => await (await app.StartAsync()).DisposeAsync());
                Assert.True(error is RouteConflictException or ArgumentException, $"{seed}, {name}: {error?.ToString() ?? "it started"}\n{JsonSerializer.Serialize(app)}");
                Assert.Contains(message, error!.Message, StringComparison.Ordinal);
                refused.AddOrUpdate(name, 1, (_, count) => count + 1);
            }
        });

        Assert.Equal(6, refused.Count);
        Assert.Equal(5 * 24 + 16, refused.Values.Sum());
    }

    private static async Task<(string Input, List<JsonObject> Rows)> ObserveAsync(int seed, Shape shape, TestApp app)
    {
        var random = new Random(seed);
        var table = app.App.Services.GetRequiredService<IRouteTableProvider>().Current;
        var mount = PagePackageMount.ForTests(TestPagePackage.Descriptor, shape.First, shape.Placement());
        string[] languages = shape.Prefixed switch { null => [""], true => ["en", "nl"], false => ["", "nl"] };
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["[tenant]"] = Any(random, ["acme", "o%27brien%20%26%20co", "caf%C3%A9"]), ["[region]"] = "north", ["[id]"] = Any(random, ["7", "a%20b"]),
            ["[token]"] = "x", ["[section]"] = "mail", ["[page]"] = "terms", ["[...rest]"] = "a/b%20c", ["[[...filters]]"] = Any(random, ["", "new/old"]),
        };

        // Each page of both sources, each of the package's pages at the prefix that doesn't have it, and a few in another case.
        var patterns = table.Pages.Select(p => p.Pattern)
            .Concat(shape.PackageFiles.Where(f => f.EndsWith("page.tsx", StringComparison.Ordinal) && f[0] != '@')
                .SelectMany(f => new[] { shape.First, shape.Second }.Select(prefix => "/" + Join(Url(Join(prefix, f[..^"page.tsx".Length]))))))
            .Append(shape.Prefixed is null ? "/nothing/here" : "/[lang]/nothing/here").Distinct().ToList();
        var urls = patterns
            .Select(p => "/" + Join([.. p.Split('/').Select(s => s == "[lang]" ? Any(random, languages) : values.GetValueOrDefault(s, s))]))
            .SelectMany(url => random.Next(5) == 0 ? new[] { url, url.Replace("people", "People").Replace("office", "OFFICE") } : [url])
            .Select(url => shape.PathBase + (shape.PathBase.Length > 0 && url == "/" ? "" : url)).Distinct().ToList();

        var sources = new List<JsonNode>();
        var targets = new JsonArray();
        var pending = new List<JsonObject>();
        var documents = new List<JsonObject>();
        foreach (var url in urls)
        {
            using var response = await app.GetDataAsync(url);
            var data = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
            if ((string?)data["kind"] != "page") continue; // A redirect to the address without the default language.
            var found = response.IsSuccessStatusCode;
            pending.Add(new JsonObject
            {
                ["kind"] = "pending", ["app"] = seed, ["from"] = null, ["url"] = url, ["page"] = found ? data["page"]!.DeepClone() : null,
                ["segments"] = found ? Segments(data, whole: false) : null,
                ["mounts"] = found ? data["mounts"]!.DeepClone() : null, ["placements"] = found ? data["placements"]!.DeepClone() : null,
            });
            var target = new JsonObject { ["url"] = url, ["data"] = found ? data.DeepClone() : null };
            targets.Add(target);
            if (!found) continue;

            using var document = await app.GetDocumentAsync(url);
            document.EnsureSuccessStatusCode();
            var sent = app.Renderer.LastPayload;
            if (sources.Count < 2 && random.Next(3) == 0 || sources.Count == 0) sources.Add(sent);

            // renderDocument knows no slots, and it and the mount's own Url know no address without its language.
            if (shape.Prefixed == false) continue;
            if (sent["segments"]!.AsArray().All(s => s!["slots"] is null))
            {
                target["document"] = sent.DeepClone();
                documents.Add(new JsonObject
                {
                    ["kind"] = "document", ["app"] = seed, ["url"] = url, ["route"] = sent["route"]!.DeepClone(), ["segments"] = Segments(sent, whole: true),
                    ["mounts"] = sent["mounts"]!.DeepClone(), ["placements"] = sent["placements"]!.DeepClone(),
                    ["mountFolders"] = sent["document"]!["mountFolders"]!.DeepClone(), ["placementFolders"] = sent["document"]!["placementFolders"]!.DeepClone(),
                });
            }

            target["links"] = true;
            var request = new RouteValueDictionary(data["params"]!.AsObject().Where(p => p.Value is JsonValue).Select(p => KeyValuePair.Create(p.Key, (object?)(string?)p.Value)));
            var links = new JsonObject();
            foreach (var path in Links)
            {
                links[path] = LinkTo(path) is { } href ? shape.PathBase + href : null;
            }

            string? LinkTo(string path)
            {
                try
                {
                    return mount.Url(path, request).ToString();
                }
                catch (ArgumentException)
                {
                    return null; // The page has no value for the prefix.
                }
            }

            string? pathname = null;
            if (((string)data["page"]!).StartsWith(Package + "/", StringComparison.Ordinal))
            {
                // The package's path is the one the server writes this address for. There is none where [page] answers in
                // the place of people, which is at the other prefix: then it is the whole path.
                var whole = ((string)data["url"]!)[shape.PathBase.Length..].TrimEnd('/');
                pathname = mount.Prefixes.Select(p => Url(p.Folder).Length).OrderDescending()
                    .Select(length => "/" + string.Join('/', whole.Split('/').Skip(1 + length)))
                    .FirstOrDefault(path => LinkTo(path) is { } there && Uri.UnescapeDataString(there).TrimEnd('/').Equals(Uri.UnescapeDataString(whole), StringComparison.OrdinalIgnoreCase))
                    ?? whole;
            }

            documents.Add(new JsonObject { ["kind"] = "links", ["app"] = seed, ["url"] = url, ["links"] = links, ["pathname"] = pathname });
        }

        var rows = sources.SelectMany(source => pending.Select(row =>
        {
            var copy = (JsonObject)row.DeepClone();
            copy["from"] = source["url"]!.DeepClone();
            return copy;
        })).Concat(documents).ToList();
        var input = new JsonObject
        {
            ["app"] = seed, ["name"] = Package, ["mount"] = shape.First,
            ["placement"] = new JsonObject { ["prefix"] = shape.Second, ["paths"] = List(shape.Paths), ["except"] = List(shape.Except) },
            ["files"] = List(shape.AppFiles.Concat(shape.PackageFiles.Select(f => $"{Package}/app/{f}"))),
            ["sources"] = new JsonArray([.. sources]), ["targets"] = targets, ["paths"] = List(Links),
        };
        return (input.ToJsonString(), rows);
    }

    private static JsonArray List(IEnumerable<string> items) => new([.. items.Select(i => JsonValue.Create(i))]);

    private static JsonArray Segments(JsonNode payload, bool whole) => new([.. payload["segments"]!.AsArray().Select(segment =>
    {
        string[] fields = whole ? ["layout", "loading", "template", "error", "depth"] : ["layout", "loading"];
        return new JsonObject(fields.Select(f => KeyValuePair.Create(f, segment![f]?.DeepClone())).Prepend(KeyValuePair.Create("id", (JsonNode?)segment!["id"]!.DeepClone())));
    })]);

    /// <summary>What the browser's code makes of the same apps, row by row; both are kept in the folder a run asks for.</summary>
    private static async Task<JsonArray> ClientAsync(IEnumerable<string> apps, JsonArray server, IEnumerable<string> startupFailures)
    {
        var cancellation = TestContext.Current.CancellationToken;
        var asked = Environment.GetEnvironmentVariable("COMPARISON_OUTPUT");
        var folder = string.IsNullOrEmpty(asked) ? Directory.CreateTempSubdirectory("netjes-comparison-").FullName : Directory.CreateDirectory(asked).FullName;
        try
        {
            var file = Path.Combine(folder, "client.json");
            using var check = Process.Start(new ProcessStartInfo("node")
            {
                ArgumentList = { Path.Combine(SegmentFixtureTests.RepoRoot(), "packages", "netjes", "test", "fixtures", "segments", "observe-placements.mjs"), file },
                RedirectStandardInput = true, RedirectStandardError = true, UseShellExecute = false,
            })!;
            var errors = check.StandardError.ReadToEndAsync(cancellation);
            try
            {
                foreach (var app in apps) await check.StandardInput.WriteLineAsync(app);
                check.StandardInput.Close();
            }
            catch (IOException)
            {
                // It stopped before it read them all, and its errors say why.
            }

            await check.WaitForExitAsync(cancellation);
            Assert.True(check.ExitCode == 0, await errors);
            await File.WriteAllTextAsync(Path.Combine(folder, "server.json"),
                new JsonObject { ["apps"] = Apps, ["startupFailures"] = List(startupFailures), ["rows"] = server.DeepClone() }.ToJsonString(), cancellation);
            return (JsonArray)JsonNode.Parse(await File.ReadAllTextAsync(file, cancellation))!["rows"]!;
        }
        finally
        {
            if (string.IsNullOrEmpty(asked)) Directory.Delete(folder, recursive: true);
        }
    }
}

using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Netjes.Tests.Endpoints;
using Microsoft.Extensions.DependencyInjection;

namespace Netjes.Tests.Routing;

/// <summary>
/// The route and segments the server sends with a page's document, for each case in
/// packages/netjes/test/fixtures/segments/cases.json. <c>renderDocument</c> in netjes/testing builds that part of the
/// payload in TypeScript, and packages/netjes/test/render-document.test.tsx checks it against the same cases: a change
/// to either rule fails one of the two suites until the fixture says what both send.
/// </summary>
public class SegmentFixtureTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public static TheoryData<string> Cases => new(Load().Select(c => c.Name));

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task TheServer_SendsTheSegmentsTheSharedFixtureExpects(string name)
    {
        var expected = Load().Single(c => c.Name == name);
        var packages = expected.Packages ?? [];
        await using var app = await TestApp.StartAsync(
            expected.Files,
            configure: o => o.AppDirectory = expected.AppDir ?? "app",
            prepareRoot: root =>
            {
                foreach (var package in packages)
                {
                    TestPagePackage.Install(root, package.Files, package.Name);
                }
            },
            map: a =>
            {
                foreach (var package in packages)
                {
                    var mounted = new PagePackage(package.Name, typeof(TestPagePackage).Assembly);
                    _ = package.Placement is { } placement
                        ? a.MapPagePackage(mounted, package.Prefix, new PagePackagePlacement(placement.Prefix, placement.Paths, placement.Except))
                        : a.MapPagePackage(mounted, package.Prefix);
                }
            });

        await app.GetDocumentAsync(expected.Url);

        var payload = app.Renderer.LastPayload;
        Assert.Equal(expected.Page, (string?)payload["page"]);
        Assert.True(expected.PageKind != null || expected.Files.Contains(expected.Page) || packages.Count > 0);
        Assert.Equal(expected.Route, (string?)payload["route"]);
        Assert.Equal(expected.PageKind, (string?)payload["pageKind"]);
        Assert.Equal(expected.Status, (int?)payload["status"]);
        AssertSameJson("params", expected.Params, payload["params"]);
        AssertSameJson("segments", expected.Segments, payload["segments"]);
        AssertSameJson("mounts", expected.Mounts, payload["mounts"]);
        AssertSameJson("document.mountFolders", expected.MountFolders, payload["document"]?["mountFolders"]);
        AssertSameJson("placements", expected.Placements, payload["placements"]);
        AssertSameJson("document.placementFolders", expected.PlacementFolders, payload["document"]?["placementFolders"]);
    }

    private static void AssertSameJson(string what, JsonNode? expected, JsonNode? actual) =>
        Assert.True(
            JsonNode.DeepEquals(expected, actual),
            $"The fixture's {what} are {expected?.ToJsonString() ?? "none"}; the server sent {actual?.ToJsonString() ?? "none"}.");

    private static IReadOnlyList<SegmentCase> Load()
    {
        var path = Path.Combine(RepoRoot(), "packages", "netjes", "test", "fixtures", "segments", "cases.json");
        return JsonSerializer.Deserialize<SegmentCases>(File.ReadAllText(path), Web)!.Cases;
    }

    internal static string RepoRoot()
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

    [Fact]
    public async Task BrowserCandidatesMatchTheEndpointWinner()
    {
        var path = Path.Combine(RepoRoot(), "packages", "netjes", "test", "fixtures", "segments", "cases.json");
        var guesses = JsonNode.Parse(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken))!["guesses"]!.AsArray();
        foreach (var item in guesses)
        {
            var guess = item!.Deserialize<Guess>(Web)!;
            await using var app = await TestApp.StartAsync(guess.Files.Where(f => f.StartsWith("app/", StringComparison.Ordinal)).ToArray(),
                prepareRoot: root =>
                {
                    foreach (var name in (guess.MountFolders ?? []).Keys)
                    {
                        var prefix = name + "/app/";
                        TestPagePackage.Install(root, guess.Files.Where(f => f.StartsWith(prefix, StringComparison.Ordinal))
                            .Select(f => f[prefix.Length..]).ToArray(), name);
                    }
                },
                map: a =>
                {
                    foreach (var (name, folder) in guess.MountFolders ?? [])
                    {
                        a.MapPagePackage(new PagePackage(name, typeof(TestPagePackage).Assembly), "/" + folder);
                    }
                },
                services: s => s.AddNetjesLocalization(o =>
                {
                    o.SupportedCultures = ["en", "nl"];
                    o.RouteParameter = guess.LocaleParameter ?? "lang";
                    o.PrefixDefaultLocale = guess.PrefixDefaultLocale;
                }),
                configureApp: a => a.UseNetjesLocalization());
            var payload = await app.GetDataJsonAsync(guess.Url);
            Assert.Equal(guess.Page, (string?)payload["page"]);
            if (guess.Locale != null) Assert.Equal(guess.Locale, (string?)payload["locale"]);
            if (guess.Page == null) continue;
            await app.GetDocumentAsync(guess.Url);
            Assert.Equal(guess.LocaleParameter, (string?)app.Renderer.LastPayload["document"]?["localeParameter"]);
            AssertSameJson("mounts", item!["mounts"], payload["mounts"]);
        }
    }

    private sealed record Guess(string Url, string[] Files, string? Page, string? Locale,
        string? LocaleParameter, Dictionary<string, string>? MountFolders, bool PrefixDefaultLocale = true);

    private sealed record SegmentCases(IReadOnlyList<SegmentCase> Cases);

    private sealed record SegmentCase(
        string Name,
        string? AppDir,
        IReadOnlyList<string> Files,
        string Url,
        string Page,
        JsonObject Params,
        string? Route,
        string? PageKind,
        int Status,
        JsonArray Segments,
        IReadOnlyList<PackageCase>? Packages,
        JsonObject? Mounts,
        JsonObject? MountFolders,
        JsonObject? Placements,
        JsonObject? PlacementFolders);

    /// <summary>A page package, installed with <paramref name="Files"/> in its <c>app</c> folder and mounted at <paramref name="Prefix"/>.</summary>
    private sealed record PackageCase(string Name, string Prefix, IReadOnlyList<string> Files, PlacementCase? Placement);

    private sealed record PlacementCase(string Prefix, IReadOnlyList<string> Paths, IReadOnlyList<string> Except);
}

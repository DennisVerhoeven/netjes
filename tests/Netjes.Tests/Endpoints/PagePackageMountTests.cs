using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Netjes.Routing;

namespace Netjes.Tests.Endpoints;

/// <summary>
/// The URLs of a mounted page package: <see cref="PagePackageMount.Url"/> for a package's own services in C#, and the
/// <c>mounts</c> each page payload carries for its links in the browser.
/// </summary>
public class PagePackageMountTests
{
    private const string Help = TestPagePackage.Name;

    private static PagePackageMount MountAt(string prefix) => new(TestPagePackage.Descriptor, MountPrefix.Parse(prefix));

    private static Task<TestApp> StartAsync(string prefix, string[]? appFiles = null, Action<WebApplication>? map = null) =>
        TestApp.StartAsync(
            appFiles ?? ["app/page.tsx"],
            prepareRoot: root => TestPagePackage.Install(root, ["page.tsx", "x/page.tsx"]),
            map: a =>
            {
                a.MapPagePackage(TestPagePackage.Descriptor, prefix);
                map?.Invoke(a);
            });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MountFolders_AppearOnlyInDocumentsWithInstantLoading(bool enabled)
    {
        await using var app = await TestApp.StartAsync(
            ["app/page.tsx"],
            configure: options => options.InstantLoading = enabled,
            prepareRoot: root => TestPagePackage.Install(root, ["page.tsx"]),
            map: a => a.MapPagePackage(TestPagePackage.Descriptor, "/[tenant]/(site)/help"));

        await app.GetDocumentAsync("/");
        Assert.Equal(enabled ? "[tenant]/(site)/help" : null, (string?)app.Renderer.LastPayload["document"]?["mountFolders"]?[Help]);
        var data = await app.GetDataJsonAsync("/acme/help");
        Assert.Null(data["document"]);
        Assert.Null(data["mountFolders"]);
        Assert.Equal("/acme/help", (string?)data["mounts"]?[Help]);
    }

    [Fact]
    public async Task Payload_MapsEachMountedPackageToItsUrl_OnEveryPage()
    {
        await using var app = await TestApp.StartAsync(
            ["app/page.tsx"],
            prepareRoot: root =>
            {
                TestPagePackage.Install(root, ["page.tsx", "x/page.tsx"]);
                TestPagePackage.Install(root, ["status/page.tsx"], name: TestPagePackage.Other.Name);
            },
            map: a =>
            {
                a.MapPagePackage(TestPagePackage.Descriptor, "/support/(desk)/help");
                a.MapPagePackage(TestPagePackage.Other, "/");
            });

        foreach (var url in new[] { "/support/help/x", "/support/help", "/status", "/" })
        {
            var mounts = (await app.GetDataJsonAsync(url))["mounts"]!.AsObject();

            Assert.Equal(2, mounts.Count);
            Assert.Equal("/support/help", (string?)mounts[Help]);
            Assert.Equal("/", (string?)mounts[TestPagePackage.Other.Name]);
        }
    }

    [Fact]
    public async Task Payload_FillsAPrefixsValueFromEachRequest_AndIsNullWhereTheRequestHasNone()
    {
        await using var app = await StartAsync("/[tenant]/help");

        Assert.Equal("/acme/help", (string?)(await app.GetDataJsonAsync("/acme/help/x"))["mounts"]![Help]);
        Assert.Equal("/other/help", (string?)(await app.GetDataJsonAsync("/other/help"))["mounts"]![Help]);
        var outside = (await app.GetDataJsonAsync("/"))["mounts"]!.AsObject();
        Assert.True(outside.ContainsKey(Help));
        Assert.Null(outside[Help]);
    }

    [Fact]
    public async Task Payload_LeavesMountsOut_WhenNothingIsMounted()
    {
        await using var app = await TestApp.StartAsync(["app/page.tsx"]);

        Assert.False((await app.GetDataJsonAsync("/")).AsObject().ContainsKey("mounts"));
        await app.GetDocumentAsync("/");
        Assert.False(app.Renderer.LastPayload.AsObject().ContainsKey("mounts"));
    }

    [Fact]
    public async Task Payload_CarriesMountsInTheDocument_AndOnAnUnknownUrl()
    {
        await using var app = await StartAsync("/help");

        await app.GetDocumentAsync("/help/x");
        Assert.Equal("/help", (string?)app.Renderer.LastPayload["mounts"]![Help]);
        await app.GetDocumentAsync("/nope");
        Assert.Equal("/help", (string?)app.Renderer.LastPayload["mounts"]![Help]);
    }

    [Fact]
    public async Task Payload_KeepsThePackagesName_UnderADictionaryKeyPolicy()
    {
        await using var app = await TestApp.StartAsync(
            ["app/page.tsx"],
            prepareRoot: root => TestPagePackage.Install(root, ["page.tsx"]),
            map: a => a.MapPagePackage(TestPagePackage.Descriptor, "/help"),
            services: s => s.ConfigureHttpJsonOptions(o => o.SerializerOptions.DictionaryKeyPolicy = JsonNamingPolicy.SnakeCaseUpper));

        Assert.Equal("/help", (string?)(await app.GetDataJsonAsync("/help"))["mounts"]![Help]);
    }

    // (security) The value is the segment the request had, encoded again for the browser: a link below it goes back to
    // the same tenant, never to another path or host.
    [Theory]
    [InlineData("/a%2Fb/help/x", "/a%252Fb/help")]
    [InlineData("/a%3Fb/help/x", "/a%3Fb/help")]
    [InlineData("/a%23b/help/x", "/a%23b/help")]
    [InlineData("/100%25/help/x", "/100%25/help")]
    [InlineData("/a%20b/help/x", "/a%20b/help")]
    [InlineData("/%C3%BC/help/x", "/%C3%BC/help")]
    [InlineData("/ACME/HELP/x", "/ACME/help")]
    public async Task Payload_EncodesAPrefixsValueAsOneSegment(string url, string expected)
    {
        await using var app = await StartAsync("/[tenant]/help");

        var payload = await app.GetDataJsonAsync(url);

        Assert.Equal($"{Help}/app/x/page.tsx", (string?)payload["page"]);
        Assert.Equal(expected, (string?)payload["mounts"]![Help]);
    }

    // (security) A value a browser would resolve away gives no URL: a link below /../help would land on /help.
    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    public async Task Payload_IsNullForAPrefixValueThatIsEmptyOrADotSegment(string tenant)
    {
        await using var app = await StartAsync(
            "/[tenant]/help",
            map: a => a.MapGet("/render/{tenant?}", (HttpContext http) =>
            {
                http.Request.RouteValues["tenant"] = tenant;
                return Page.Render("/[tenant]/help/x");
            }));

        var mounts = (await app.GetDataJsonAsync("/render/acme"))["mounts"]!.AsObject();

        Assert.True(mounts.ContainsKey(Help));
        Assert.Null(mounts[Help]);
    }

    [Theory]
    [InlineData("/help", "/articles", "/help/articles")]
    [InlineData("/help", "/", "/help")]
    [InlineData("/help", "/?page=2", "/help?page=2")]
    [InlineData("/help", "/#top", "/help#top")]
    [InlineData("/help", "/articles/x?page=2#top", "/help/articles/x?page=2#top")]
    [InlineData("/support/(desk)/help", "/articles", "/support/help/articles")]
    [InlineData("/(marketing)/help", "/", "/help")]
    [InlineData("/", "/articles", "/articles")]
    [InlineData("/", "/", "/")]
    [InlineData("/help", "/.well-known/x", "/help/.well-known/x")]
    [InlineData("/help", "/a/.../b..", "/help/a/.../b..")]
    [InlineData("/help", "/x?next=/../y#/..", "/help/x?next=/../y#/..")]
    public void Url_PutsAStaticPrefixInFrontOfTheMountRelativePath(string prefix, string path, string expected)
    {
        Assert.Equal(new Href(expected), MountAt(prefix).Url(path));
    }

    [Fact]
    public void Url_FillsThePrefixsValues_AndIgnoresTheOthers()
    {
        var mount = MountAt("/[tenant]/(desk)/help/[lang]");

        var url = mount.Url("/articles", new RouteValueDictionary { ["tenant"] = "acme", ["LANG"] = "nl", ["slug"] = "x" });

        Assert.Equal(new Href("/acme/help/nl/articles"), url);
    }

    // (security) A value is one segment of the URL: a "/" (from %2F), "?", "#" or "%" in it stays in that segment, so a
    // link stays below its tenant.
    [Theory]
    [InlineData("a/b", "/a%2Fb/help/x")]
    [InlineData("a%2Fb", "/a%252Fb/help/x")]
    [InlineData("a?b", "/a%3Fb/help/x")]
    [InlineData("a#b", "/a%23b/help/x")]
    [InlineData("100%", "/100%25/help/x")]
    [InlineData("a b", "/a%20b/help/x")]
    [InlineData("..a", "/..a/help/x")]
    [InlineData("%2e%2e", "/%252e%252e/help/x")]
    [InlineData("ü", "/%C3%BC/help/x")]
    public void Url_EncodesEachValueAsOneSegment(string tenant, string expected)
    {
        Assert.Equal(new Href(expected), MountAt("/[tenant]/help").Url("/x", new RouteValueDictionary { ["tenant"] = tenant }));
    }

    // (security) A value the URL cannot carry as a segment of its own: none, an empty one, or a dot segment, which a
    // browser resolves away (/../help/x would be /help/x, outside every tenant).
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    public void Url_ThrowsForAValueThePrefixCannotTake(string? tenant)
    {
        var values = new RouteValueDictionary();
        if (tenant is not null)
        {
            values["tenant"] = tenant;
        }

        var ex = Assert.Throws<ArgumentException>(() => MountAt("/[tenant]/help").Url("/x", values));

        Assert.Equal("values", ex.ParamName);
        Assert.Contains($"'{TestPagePackage.Name}' is mounted at /[tenant]/help", ex.Message);
        Assert.Contains("'tenant'", ex.Message);
    }

    [Fact]
    public void Url_WithoutValues_ThrowsForAPrefixWithOne()
    {
        var ex = Assert.Throws<ArgumentException>(() => MountAt("/[tenant]/help").Url("/x"));

        Assert.Contains("'tenant'", ex.Message);
    }

    // (security) Only a path below the mount gets the prefix: another host, a scheme or a relative URL is refused, not
    // turned into a link that leaves the app.
    [Theory]
    [InlineData("//evil.example")]
    [InlineData("/\\evil.example")]
    [InlineData("https://evil.example")]
    [InlineData("HTTPS://evil.example")]
    [InlineData("javascript:alert(1)")]
    [InlineData("mailto:a@b.example")]
    [InlineData("articles")]
    [InlineData("?page=2")]
    [InlineData("#top")]
    [InlineData("")]
    [InlineData(" /x")]
    [InlineData("/\t/evil.example")]
    [InlineData("/x\n")]
    public void Url_RefusesAnythingButAPathBelowTheMount(string path)
    {
        foreach (var prefix in new[] { "/help", "/" })
        {
            var ex = Assert.Throws<ArgumentException>(() => MountAt(prefix).Url(path));

            Assert.Equal("path", ex.ParamName);
        }
    }

    // (security) A dot segment would climb out of the mount once a browser resolves it, also encoded or after a backslash,
    // which browsers read as a slash: /help/../account is /account. The mounted links in the browser refuse the same.
    [Theory]
    [InlineData("/../account")]
    [InlineData("/a/../../account")]
    [InlineData("/%2e%2e/account")]
    [InlineData("/%2E%2e/account")]
    [InlineData("/.%2e/account")]
    [InlineData("/%2e./account")]
    [InlineData("/./account")]
    [InlineData("/a\\..\\..\\account")]
    [InlineData("/..")]
    [InlineData("/..?x")]
    [InlineData("/..#x")]
    public void Url_RefusesADotSegment(string path)
    {
        foreach (var prefix in new[] { "/help", "/" })
        {
            var ex = Assert.Throws<ArgumentException>(() => MountAt(prefix).Url(path));

            Assert.Equal("path", ex.ParamName);
        }
    }

    [Fact]
    public void ForTests_MakesAMountWithoutAnApp_ThatBuildsTheSameUrlsAsAMountedOne()
    {
        var mount = PagePackageMount.ForTests(TestPagePackage.Descriptor, "/support/(desk)/help/[lang]");

        Assert.Same(TestPagePackage.Descriptor, mount.Package);
        Assert.Equal("support/(desk)/help/[lang]", mount.Folder);
        Assert.Equal("/support/help/[lang]", mount.Pattern);
        Assert.Equal(
            new Href("/support/help/nl/articles"),
            mount.Url("/articles", new RouteValueDictionary { ["lang"] = "nl" }));
    }

    [Fact]
    public void ForTests_RefusesAPrefixTheAppWouldRefuse_AndNoPackage()
    {
        var prefix = Assert.Throws<ArgumentException>(() => PagePackageMount.ForTests(TestPagePackage.Descriptor, "help"));
        Assert.Equal("prefix", prefix.ParamName);
        Assert.Throws<ArgumentException>(() => PagePackageMount.ForTests(TestPagePackage.Descriptor, "/[...rest]/help"));
        Assert.Throws<ArgumentNullException>(() => PagePackageMount.ForTests(null!, "/help"));
        Assert.Throws<ArgumentNullException>(() => PagePackageMount.ForTests(TestPagePackage.Descriptor, null!));
    }

    [Fact]
    public void MountsForTests_ListsTheMountsInOrder_AndFindsEachByItsPackage()
    {
        var help = PagePackageMount.ForTests(TestPagePackage.Descriptor, "/help");
        var status = PagePackageMount.ForTests(TestPagePackage.Other, "/");

        var mounts = PagePackageMounts.ForTests(help, status);

        Assert.Equal([help, status], mounts.All);
        Assert.Same(status, mounts.Get(TestPagePackage.Other.Name));
        var ex = Assert.Throws<InvalidOperationException>(() => PagePackageMounts.ForTests(help).Get(TestPagePackage.Other.Name));
        Assert.Contains($"'{TestPagePackage.Other.Name}' is not mounted", ex.Message);
        Assert.Empty(PagePackageMounts.ForTests().All);
    }

    [Fact]
    public void MountsForTests_RefusesAPackageMountedTwice_AsTheAppDoes()
    {
        var one = PagePackageMount.ForTests(TestPagePackage.Descriptor, "/help");
        var two = PagePackageMount.ForTests(TestPagePackage.Descriptor, "/other");

        var ex = Assert.Throws<ArgumentException>(() => PagePackageMounts.ForTests(one, two));

        Assert.Contains($"'{TestPagePackage.Name}'", ex.Message);
        Assert.Contains("once", ex.Message);
    }

    [Theory]
    [InlineData("/help")]
    [InlineData("/support/(desk)/help")]
    public async Task Render_RendersThePageBelowTheMount_WithTheProps(string prefix)
    {
        await using var app = await StartAsync(
            prefix,
            map: a => a.MapGet(
                "/featured",
                (PagePackageMounts mounts) => mounts.Get(Help).Render("/x", new { Featured = true })));

        var payload = await app.GetDataJsonAsync("/featured");

        Assert.Equal($"{Help}/app/x/page.tsx", (string?)payload["page"]);
        Assert.True((bool?)payload["props"]!["featured"]);
    }

    [Fact]
    public async Task Render_RendersTheMountItself_ForTheRoot()
    {
        await using var app = await StartAsync(
            "/help",
            map: a => a.MapGet("/featured", (PagePackageMounts mounts) => mounts.Get(Help).Render("/")));

        var payload = await app.GetDataJsonAsync("/featured");

        Assert.Equal($"{Help}/app/page.tsx", (string?)payload["page"]);
    }

    [Fact]
    public async Task Render_FindsThePageBelowAPrefixWithAValue_AndFillsTheValueFromTheRequest()
    {
        await using var app = await StartAsync(
            "/[tenant]/help",
            map: a => a.MapGet(
                "/elsewhere/{tenant}",
                (PagePackageMounts mounts) => mounts.Get(Help).Render("/x", new { Featured = true })));

        var payload = await app.GetDataJsonAsync("/elsewhere/acme");

        Assert.Equal($"{Help}/app/x/page.tsx", (string?)payload["page"]);
        Assert.Equal("/acme/help", (string?)payload["mounts"]![Help]);
    }

    // The path is a pattern below the mount, in file syntax, not a URL: a query, a fragment, another host or a
    // relative path is no page.
    [Theory]
    [InlineData("")]
    [InlineData("x")]
    [InlineData("//evil.example")]
    [InlineData("/\\evil.example")]
    [InlineData("https://evil.example")]
    [InlineData("/x?page=2")]
    [InlineData("/x#top")]
    [InlineData("?page=2")]
    public void Render_RefusesAnythingButAPatternBelowTheMount(string path)
    {
        var ex = Assert.Throws<ArgumentException>(() => MountAt("/help").Render(path));

        Assert.Equal("path", ex.ParamName);
    }

    private static PagePackagePlacement Office(string prefix) => new(prefix, ["/people", "/settings"], except: ["/people/join"]);

    [Theory]
    [InlineData("/", false)]
    [InlineData("/tickets", false)]
    [InlineData("/people", true)]
    [InlineData("/People/42?tab=roles#top", true)]
    [InlineData("/p%65ople", true)]
    [InlineData("/people%2F42", false)]
    [InlineData("/people-archive", false)]
    [InlineData("/tickets?next=/people", false)]
    [InlineData("/people/join", false)]
    [InlineData("/people/JOIN/later", false)]
    [InlineData("/people/joined", true)]
    [InlineData("/people/[id]", true)]
    [InlineData("/[section]", false)]
    public void Covers_ComparesWholeSegments_AndTheLongestPathDecides(string path, bool covered) =>
        Assert.Equal(covered, Office("/office").Covers(path));

    [Fact]
    public void Covers_LetsALongerPathPlaceAgainWhatAnExceptionLeaves()
    {
        var placement = new PagePackagePlacement("/office", ["/people", "/people/join/requests"], except: ["/people/join"]);

        Assert.False(placement.Covers("/people/join/now"));
        Assert.True(placement.Covers("/people/join/requests/7"));
    }

    [Theory]
    [InlineData(new string[0], new string[0], "names no path")]
    [InlineData(new[] { "people" }, new string[0], "'people' is no path")]
    [InlineData(new[] { "/" }, new string[0], "'/' is no path")]
    [InlineData(new[] { "/people/" }, new string[0], "'/people/' is no path")]
    [InlineData(new[] { "/people//x" }, new string[0], "'/people//x' is no path")]
    [InlineData(new[] { "/people/.." }, new string[0], "'/people/..' is no path")]
    [InlineData(new[] { "/people/[id]" }, new string[0], "'/people/[id]' is no path")]
    [InlineData(new[] { "/(main)/people" }, new string[0], "'/(main)/people' is no path")]
    [InlineData(new[] { "/_people" }, new string[0], "'/_people' is no path")]
    [InlineData(new[] { "/people", "/People" }, new string[0], "'/people' more than once")]
    [InlineData(new[] { "/people" }, new[] { "/people" }, "'/people' more than once")]
    [InlineData(new[] { "/people" }, new[] { "/tickets" }, "the exception '/tickets'")]
    [InlineData(new[] { "/people" }, new[] { "/people/join", "/people/join/now" }, "the exception '/people/join/now'")]
    public void APlacement_RefusesPathsItCannotPlace(string[] paths, string[] except, string reason) =>
        Assert.Contains(reason, Assert.Throws<ArgumentException>(() => new PagePackagePlacement("/office", paths, except)).Message);

    [Theory]
    [InlineData("/desk", "/office", "/office/people/42?tab=roles", "/desk/people/join", "/desk")]
    [InlineData("/desk", "/desk/office", "/desk/office/people/42?tab=roles", "/desk/people/join", "/desk")]
    [InlineData("/office/desk", "/(staff)/office", "/office/people/42?tab=roles", "/office/desk/people/join", "/office/desk")]
    [InlineData("/", "/office", "/office/people/42?tab=roles", "/people/join", "/")]
    public void Url_GoesUnderThePrefixThatHasThePath(string prefix, string second, string person, string join, string root)
    {
        var mount = PagePackageMount.ForTests(TestPagePackage.Descriptor, prefix, Office(second));

        Assert.Equal(person, mount.Url("/people/42?tab=roles").ToString());
        Assert.Equal(join, mount.Url("/people/join").ToString());
        Assert.Equal(root, mount.Url("/").ToString());
        Assert.Equal(prefix == "/" ? "/" : prefix, mount.Pattern);
        Assert.EndsWith("/office", mount.Placement!.Pattern);
    }

    [Fact]
    public void Url_FillsTheValuesOfThePrefixItGoesUnder()
    {
        var mount = PagePackageMount.ForTests(TestPagePackage.Descriptor, "/desk", Office("/[tenant]/office"));

        Assert.Equal("/a%2Fb/office/people", mount.Url("/people", new RouteValueDictionary { ["tenant"] = "a/b" }).ToString());
        Assert.Equal("/desk/tickets", mount.Url("/tickets").ToString());
        Assert.Contains("is mounted at /[tenant]/office", Assert.Throws<ArgumentException>(() => mount.Url("/people")).Message);
    }

    [Theory]
    [InlineData("/desk", "/desk")]
    [InlineData("/desk", "/(staff)/Desk")]
    [InlineData("/[tenant]/desk", "/[team]/desk")]
    public void APlacement_IsRefusedAtTheMountsOwnUrl(string prefix, string second)
    {
        var error = Assert.Throws<ArgumentException>(() => PagePackageMount.ForTests(TestPagePackage.Descriptor, prefix, Office(second)));

        Assert.Contains($"places pages at {second}, which is the URL of its own prefix {prefix}", error.Message);
    }

    [Theory]
    [InlineData("/desk", "/office")]
    [InlineData("/desk", "/desk/office")]
    [InlineData("/office/desk", "/office")]
    public async Task Render_RendersThePageUnderThePrefixThatHasIt(string prefix, string second)
    {
        await using var app = await TestApp.StartAsync(
            [$"app{prefix}/people/page.tsx"],
            prepareRoot: root => TestPagePackage.Install(root, ["page.tsx", "people/[id]/page.tsx", "people/join/page.tsx"]),
            map: a =>
            {
                var mount = a.MapPagePackage(TestPagePackage.Descriptor, prefix, Office(second)).Mount;
                a.MapGet("/person", () => mount.Render("/people/[id]", new { Name = "Ada" }));
                a.MapGet("/join", () => mount.Render("/people/join"));
            });

        var person = await app.GetDataJsonAsync("/person");
        Assert.Equal($"{second}/people/[id]", (string?)person["route"]);
        Assert.Equal("Ada", (string?)person["props"]?["name"]);
        Assert.Equal($"{prefix}/people/join", (string?)(await app.GetDataJsonAsync("/join"))["route"]);
        Assert.Equal($"app{prefix}/people/page.tsx", (string?)(await app.GetDataJsonAsync($"{prefix}/people"))["page"]);
    }

    [Fact]
    public async Task Payload_CarriesThePlacement_InDocumentsAndNavigations_WithTheSecondPrefixsUrl()
    {
        await using var app = await TestApp.StartAsync(
            ["app/page.tsx", "app/[tenant]/about/page.tsx"],
            prepareRoot: root =>
            {
                TestPagePackage.Install(root, ["page.tsx", "people/page.tsx", "people/join/page.tsx"]);
                TestPagePackage.Install(root, ["status/page.tsx"], name: TestPagePackage.Other.Name);
            },
            map: a =>
            {
                a.MapPagePackage(TestPagePackage.Descriptor, "/desk", Office("/[tenant]/(staff)/office"));
                a.MapPagePackage(TestPagePackage.Other, "/ops");
            });

        void AssertPlacement(System.Text.Json.Nodes.JsonNode payload, string? url)
        {
            var (name, placement) = Assert.Single(payload["placements"]!.AsObject());
            Assert.Equal(Help, name);
            Assert.True(placement!.AsObject().ContainsKey("url"));
            Assert.Equal(url, (string?)placement["url"]);
            Assert.Equal(["/people", "/settings"], placement["paths"]!.AsArray().Select(p => (string?)p));
            Assert.Equal(["/people/join"], placement["except"]!.AsArray().Select(p => (string?)p));
            Assert.Equal("/desk", (string?)payload["mounts"]![Help]);
        }

        AssertPlacement(await app.GetDataJsonAsync("/acme/office/people"), "/acme/office");
        AssertPlacement(await app.GetDataJsonAsync("/acme/about"), "/acme/office");
        AssertPlacement(await app.GetDataJsonAsync("/desk"), null);
        await app.GetDocumentAsync("/a%20b/office/people");
        AssertPlacement(app.Renderer.LastPayload, "/a%20b/office");
        Assert.Equal("[tenant]/(staff)/office", (string?)Assert.Single(app.Renderer.LastPayload["document"]!["placementFolders"]!.AsObject()).Value);
    }

    [Fact]
    public async Task Payload_HasNothingOfPlacements_WithoutOne()
    {
        await using var app = await StartAsync("/(site)/help");

        var data = await app.GetDataJsonAsync("/help");
        await app.GetDocumentAsync("/help");

        Assert.False(data.AsObject().ContainsKey("placements"));
        Assert.False(app.Renderer.LastPayload.AsObject().ContainsKey("placements"));
        Assert.False(app.Renderer.LastPayload["document"]!.AsObject().ContainsKey("placementFolders"));
    }
}

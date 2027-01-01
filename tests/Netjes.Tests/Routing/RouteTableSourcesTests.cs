using Netjes.Routing;

namespace Netjes.Tests.Routing;

/// <summary>
/// The route table built from several sources: the app's own folder and page packages mounted at a prefix, merged by
/// folder.
/// </summary>
public class RouteTableSourcesTests
{
    private const string Help = "@acme/help-center";

    private static PageSource App(params string[] files) => PageSource.App(files);

    private static PageSource Package(string prefix, params string[] files) => NamedPackage(Help, prefix, files);

    private static PageSource NamedPackage(string name, string prefix, params string[] files) =>
        PageSource.Package(name, "app", MountPrefix.Parse(prefix), files.Select(f => $"{name}/app/{f}"));

    private static RouteTable Build(params PageSource[] sources) => RouteTable.Build(sources, []);

    [Fact]
    public void APackagesLayoutAtItsMount_WrapsItsPagesAndTheAppsPagesInThatFolder()
    {
        var table = Build(
            App("app/layout.tsx", "app/help/shortcuts/page.tsx", "app/about/page.tsx"),
            Package("/help", "layout.tsx", "page.tsx", "contact/page.tsx"));

        string[] layouts = ["app/layout.tsx", $"{Help}/app/layout.tsx"];
        Assert.Equal(layouts, table.Find("/help")!.Layouts);
        Assert.Equal(layouts, table.Find("/help/contact")!.Layouts);
        Assert.Equal(layouts, table.Find("/help/shortcuts")!.Layouts);
        Assert.Equal(["app/layout.tsx"], table.Find("/about")!.Layouts);
    }

    [Fact]
    public void APackagesGroupLayout_WrapsAnAppPageInThatGroupOnly()
    {
        var table = Build(
            App("app/help/(center)/shortcuts/page.tsx", "app/help/about/page.tsx"),
            Package("/help", "(center)/layout.tsx", "(center)/articles/[slug]/page.tsx"));

        Assert.Equal([$"{Help}/app/(center)/layout.tsx"], table.Find("/help/shortcuts")!.Layouts);
        Assert.Equal([$"{Help}/app/(center)/layout.tsx"], table.Find("/help/articles/[slug]")!.Layouts);
        Assert.Empty(table.Find("/help/about")!.Layouts);
    }

    [Fact]
    public void SegmentIds_AreTheMergedFolders_AndFileIdsKeepTheirSource()
    {
        var table = Build(
            App("app/layout.tsx", "app/help/(center)/shortcuts/page.tsx"),
            Package("/help", "(center)/layout.tsx", "(center)/not-found.tsx", "(center)/articles/[slug]/page.tsx"));

        var shortcuts = table.Find("/help/shortcuts")!;
        Assert.Equal(["app", "app/help/(center)"], shortcuts.Segments.Select(s => s.Id));
        Assert.Equal("/help", shortcuts.Segments[1].Pattern);
        Assert.Equal($"{Help}/app/(center)/not-found.tsx", shortcuts.Segments[1].NotFound);
        Assert.Equal("app/help/(center)/shortcuts/page.tsx", shortcuts.File);
        Assert.Equal("app", shortcuts.Source);

        var article = table.Find("/help/articles/[slug]")!;
        Assert.Equal($"{Help}/app/(center)/articles/[slug]/page.tsx", article.File);
        Assert.Equal(Help, article.Source);
        Assert.Equal(shortcuts.Segments, article.Segments);
    }

    [Theory]
    [InlineData("/help", "/help/articles/[slug]", "/help/articles/{slug}", "app/help", new[] { "slug" }, new string[0])]
    [InlineData("/(marketing)/help", "/help/articles/[slug]", "/help/articles/{slug}", "app/(marketing)/help", new[] { "slug" }, new string[0])]
    [InlineData("/support/(desk)/help", "/support/help/articles/[slug]", "/support/help/articles/{slug}", "app/support/(desk)/help", new[] { "slug" }, new string[0])]
    [InlineData("/[tenant]/help", "/[tenant]/help/articles/[slug]", "/{tenant}/help/articles/{slug}", "app/[tenant]/help", new[] { "tenant", "slug" }, new[] { "tenant" })]
    [InlineData("/", "/articles/[slug]", "/articles/{slug}", "app", new[] { "slug" }, new string[0])]
    public void ThePrefix_IsPartOfThePagesPatternTemplateParametersAndSegments(
        string prefix, string pattern, string template, string segment, string[] parameters, string[] segmentParameters)
    {
        var table = Build(App(), Package(prefix, "layout.tsx", "articles/[slug]/page.tsx"));

        var route = Assert.Single(table.Pages);
        Assert.Equal(pattern, route.Pattern);
        Assert.Equal(template, route.Template);
        Assert.Equal(parameters, route.Parameters.Select(p => p.Name));
        var layout = Assert.Single(route.Segments);
        Assert.Equal(segment, layout.Id);
        Assert.Equal(segmentParameters, layout.Parameters);
    }

    [Fact]
    public void AnAppWithACustomDirectory_MergesPackagesUnderIt()
    {
        var table = RouteTable.Build([PageSource.App(["src/app/layout.tsx"], "src/app"), Package("/help", "layout.tsx", "page.tsx")], []);

        Assert.Equal(["src/app", "src/app/help"], table.Find("/help")!.Segments.Select(s => s.Id));
    }

    [Fact]
    public void WithoutAppFiles_ThePackagesAreStillRouted()
    {
        var table = Build(App(), Package("/help", "page.tsx"));

        Assert.Equal(["/help"], table.Pages.Select(p => p.Pattern));
    }

    [Fact]
    public void TheSingleSourceOverload_GivesTheSameTableAsTheAppSource()
    {
        string[] files =
        [
            "app/layout.tsx", "app/not-found.tsx", "app/error.tsx", "app/global-error.tsx", "app/page.tsx",
            "app/(shop)/layout.tsx", "app/(shop)/cart/page.tsx", "app/blog/[slug]/page.tsx", "app/blog/loading.tsx",
            "app/@modal/default.tsx", "app/@modal/(.)photo/[id]/page.tsx", "app/photo/[id]/page.tsx", "app/blog/Card.tsx",
        ];

        Assert.Equal(Describe(RouteTable.Build(files)), Describe(Build(App(files))));
    }

    // Held rather than thrown: the mount's .Override(), which runs after the table is built, can still resolve it, and
    // MapPages() throws whatever is left.
    [Theory]
    [InlineData("app/help/contact/page.tsx", "contact/page.tsx")]
    [InlineData("app/help/contact/page.tsx", "(center)/contact/page.tsx")]
    [InlineData("app/help/(x)/contact/page.tsx", "contact/page.tsx")]
    public void AnAppPageAndAPackagePageOfOneShape_AreAPendingConflict_AndThePackagesPageStays(string appFile, string packageFile)
    {
        var table = Build(App(appFile), Package("/help", packageFile));

        var conflict = Assert.Single(table.PendingConflicts);
        Assert.Equal("/help/contact", conflict.Pattern);
        Assert.Equal(appFile, conflict.AppFile);
        Assert.Equal($"{Help}/app/{packageFile}", conflict.PackageFile);
        Assert.Equal(
            $"'{Help}/app/{packageFile}' and '{appFile}' both match the URL '/help/contact'. Rename or remove the app's " +
            "page, or replace the package's page with .Override(\"/help/contact\") on its mount.",
            conflict.Message);
        Assert.Equal($"{Help}/app/{packageFile}", Assert.Single(table.Pages).File);
        Assert.Same(conflict, table.PendingConflictFor("/HELP/Contact"));
        Assert.Null(table.PendingConflictFor("/help"));
    }

    [Fact]
    public void PendingConflicts_ArePerShape_InOrderOfTheirUrl()
    {
        var table = Build(
            App("app/help/page.tsx", "app/help/b/page.tsx", "app/help/[id]/page.tsx", "app/help/a/page.tsx"),
            Package("/help", "a/page.tsx", "page.tsx", "[slug]/page.tsx", "c/page.tsx"));

        Assert.Equal(["/help", "/help/[slug]", "/help/a"], table.PendingConflicts.Select(c => c.Pattern));
        Assert.Equal(["/help", "/help/[slug]", "/help/a", "/help/b", "/help/c"], table.Pages.Select(p => p.Pattern));
    }

    [Theory]
    [InlineData("contact/page.tsx", "contact/page.tsx")]
    [InlineData("contact/page.tsx", "(center)/contact/page.tsx")]
    public void TwoPackagesPagesOfOneShape_Throw_NamingBoth(string one, string another)
    {
        var ex = Assert.Throws<RouteConflictException>(() =>
            Build(App(), NamedPackage("@acme/a", "/help", one), NamedPackage("@acme/b", "/help", another)));

        Assert.Equal(
            $"'@acme/a/app/{one}' and '@acme/b/app/{another}' both match the URL '/help/contact'. Mount one of them at another prefix.",
            ex.Message);
    }

    [Theory]
    [InlineData("layout")]
    [InlineData("not-found")]
    [InlineData("loading")]
    [InlineData("template")]
    [InlineData("error")]
    [InlineData("forbidden")]
    [InlineData("unauthorized")]
    public void TwoSegmentFilesFromTwoSourcesInOneFolder_Throw_NamingBoth(string name)
    {
        var app = Assert.Throws<RouteConflictException>(() => Build(App($"app/help/{name}.tsx"), Package("/help", $"{name}.tsx")));
        Assert.Equal(
            $"'{Help}/app/{name}.tsx' and 'app/help/{name}.tsx' are both the {name} of app/help. Remove the app's file, " +
            "or mount the package at another prefix.",
            app.Message);

        var packages = Assert.Throws<RouteConflictException>(() =>
            Build(App(), NamedPackage("@acme/a", "/help", $"(g)/{name}.tsx"), NamedPackage("@acme/b", "/help/(g)", $"{name}.tsx")));
        Assert.Equal(
            $"'@acme/a/app/(g)/{name}.tsx' and '@acme/b/app/{name}.tsx' are both the {name} of app/help/(g). Mount one of " +
            "them at another prefix.",
            packages.Message);
    }

    [Fact]
    public void SlotFilesFromTwoSourcesInOneSlot_Throw_NamingBoth()
    {
        var page = Assert.Throws<RouteConflictException>(() =>
            Build(App("app/help/@modal/photo/page.tsx"), Package("/help", "@modal/photo/page.tsx")));
        Assert.Contains($"'{Help}/app/@modal/photo/page.tsx' and 'app/help/@modal/photo/page.tsx'", page.Message);

        var fallback = Assert.Throws<RouteConflictException>(() =>
            Build(App("app/help/@modal/default.tsx"), Package("/help", "@modal/default.tsx")));
        Assert.Contains($"'{Help}/app/@modal/default.tsx' and 'app/help/@modal/default.tsx'", fallback.Message);
    }

    // A slot shows the first of its pages that ranks best, so one source's would silently win.
    [Fact]
    public void SlotPagesOfOneShapeFromTwoSources_Throw_NamingBoth()
    {
        var ex = Assert.Throws<RouteConflictException>(() =>
            Build(App("app/help/@modal/[id]/page.tsx"), Package("/help", "@modal/[slug]/page.tsx")));

        Assert.Equal(
            $"'{Help}/app/@modal/[slug]/page.tsx' and 'app/help/@modal/[id]/page.tsx' both match the URL '/[slug]' in " +
            "app/help/@modal. Remove the app's file, or mount the package at another prefix.",
            ex.Message);
    }

    [Fact]
    public void SlotPagesOfOneShapeFromOneSource_AreLeftAsTheyAre()
    {
        var table = Build(App("app/page.tsx", "app/@modal/[id]/page.tsx", "app/@modal/[slug]/page.tsx"), Package("/help", "page.tsx"));

        Assert.Equal(["/[id]", "/[slug]"], table.RootSegments.Single().Slots["modal"].Pages.Keys.Order(StringComparer.Ordinal));
    }

    // The client shows the first intercepting route whose segment the page is in, so one source's would silently win.
    [Fact]
    public void TwoSourcesInterceptingOneUrlFromOneSlot_Throw_NamingBoth()
    {
        var ex = Assert.Throws<RouteConflictException>(() =>
            Build(App("app/help/@modal/(.)photo/[id]/page.tsx"), Package("/help", "@modal/(.)photo/[slug]/page.tsx")));

        Assert.Equal(
            $"'{Help}/app/@modal/(.)photo/[slug]/page.tsx' and 'app/help/@modal/(.)photo/[id]/page.tsx' both intercept the URL " +
            "'/help/photo/[slug]' from the pages in app/help. Remove the app's file, or mount the package at another prefix.",
            ex.Message);
    }

    [Fact]
    public void TwoSourcesInterceptingOneUrlFromNestedSegments_Throw()
    {
        var ex = Assert.Throws<RouteConflictException>(() =>
            Build(App("app/help/(a)/@drawer/(.)photo/page.tsx"), Package("/help", "@modal/(.)photo/page.tsx")));

        Assert.Contains("both intercept the URL '/help/photo' from the pages in app/help/(a).", ex.Message);
    }

    [Fact]
    public void TwoSourcesInterceptingOneUrlFromSeparateSegments_AreBothKept()
    {
        var table = Build(App("app/(site)/@modal/(...)help/photo/page.tsx"), Package("/help", "@modal/(.)photo/page.tsx"));

        Assert.Equal(["app/(site)", "app/help"], table.Intercepts.Select(i => i.Segment));
    }

    [Fact]
    public void TwoAppPagesOfOneShape_StillThrowAtOnce_AlsoWhenAPackageHasOneToo()
    {
        var ex = Assert.Throws<RouteConflictException>(() =>
            Build(App("app/help/contact/page.tsx", "app/help/(x)/contact/page.tsx"), Package("/help", "contact/page.tsx")));

        Assert.Equal(
            "'app/help/(x)/contact/page.tsx' and 'app/help/contact/page.tsx' both match the URL '/help/contact'. Rename or remove one of them.",
            ex.Message);
    }

    [Theory]
    [InlineData("/help/contact")]
    [InlineData("/HELP/Contact")]
    public void AnOverride_ResolvesThePendingConflict_WithTheAppsFileInThePackagesRoute(string pattern)
    {
        var table = RouteTable.Build(
            [App("app/layout.tsx", "app/help/(site)/layout.tsx", "app/help/(site)/contact/page.tsx"), Package("/help", "contact/page.tsx")],
            [pattern]);

        Assert.Empty(table.PendingConflicts);
        var route = Assert.Single(table.Pages);
        Assert.Equal("/help/contact", route.Pattern);
        Assert.Equal("app/help/(site)/contact/page.tsx", route.File);
        Assert.Equal($"{Help}/app/contact/page.tsx", route.Overrides);
        Assert.Equal("app", route.Source);
        Assert.Equal(["app/layout.tsx", "app/help/(site)/layout.tsx"], route.Layouts);
        Assert.Same(route, table.Find("/help/contact"));
    }

    [Fact]
    public void AnOverride_KeepsThePackagesSpellingOfTheUrl()
    {
        var table = RouteTable.Build([App("app/help/(site)/Contact/page.tsx"), Package("/help", "contact/page.tsx")], ["/help/contact"]);

        var route = Assert.Single(table.Pages);
        Assert.Equal("/help/contact", route.Pattern);
        Assert.Equal("/help/contact", route.Template);
        Assert.Equal("app/help/(site)/Contact/page.tsx", route.File);
    }

    // The package's loader still serves the URL, and the layout loaders of the folders around the package's page
    // protect it, so the app's page cannot leave them.
    [Theory]
    [InlineData("app/help/contact/page.tsx", "app/help/(center)")]
    [InlineData("app/help/(site)/contact/page.tsx", "app/help/(center)")]
    [InlineData("app/(site)/help/contact/page.tsx", "app/help")]
    public void AnOverride_Throws_WhenTheAppsPageLeavesAFolderThatWrapsThePackagesPage(string appFile, string folder)
    {
        var ex = Assert.Throws<RouteConflictException>(() => RouteTable.Build(
            [App(appFile), Package("/help", "layout.tsx", "(center)/layout.tsx", "(center)/contact/page.tsx")], ["/help/contact"]));

        Assert.Equal(
            $".Override(\"/help/contact\"): '{appFile}' is not inside {folder}, whose files wrap '{Help}/app/(center)/contact/page.tsx'. " +
            "Move the app's page to app/help/(center)/contact/page.tsx.",
            ex.Message);
    }

    [Fact]
    public void AnOverride_InARouteGroupInsideTheFoldersThatWrapThePackagesPage_IsAccepted()
    {
        var table = RouteTable.Build(
            [App("app/help/(center)/(site)/contact/page.tsx"), Package("/help", "layout.tsx", "(center)/layout.tsx", "(center)/contact/page.tsx")],
            ["/help/contact"]);

        Assert.Equal("app/help/(center)/(site)/contact/page.tsx", Assert.Single(table.Pages).File);
    }

    [Fact]
    public void WithoutAnOverride_PagesLeftAloneHaveNone()
    {
        var table = Build(App("app/page.tsx"), Package("/help", "page.tsx"));

        Assert.All(table.Pages, p => Assert.Null(p.Overrides));
    }

    [Theory]
    [InlineData("/help/nope", new[] { "app/help/nope/page.tsx" }, new[] { "contact/page.tsx" }, "no page package has a page at '/help/nope'")]
    [InlineData("/about", new[] { "app/about/page.tsx" }, new[] { "contact/page.tsx" }, "no page package has a page at '/about'")]
    [InlineData("/help/contact", new string[0], new[] { "contact/page.tsx" }, "the app has no page at '/help/contact' (app/help/contact/page.tsx)")]
    [InlineData("/help/contact", new string[0], new[] { "(center)/contact/page.tsx" }, "the app has no page at '/help/contact' (app/help/(center)/contact/page.tsx)")]
    [InlineData("/help/articles/[slug]", new[] { "app/help/articles/[id]/page.tsx" }, new[] { "articles/[slug]/page.tsx" }, "name their parameters alike")]
    [InlineData("/help/articles/[id]", new[] { "app/help/articles/[slug]/page.tsx" }, new[] { "articles/[slug]/page.tsx" }, "name their parameters alike")]
    public void AnOverride_Throws_WhenItDoesNotFitTheFiles(string pattern, string[] appFiles, string[] packageFiles, string reason)
    {
        var ex = Assert.Throws<RouteConflictException>(() => RouteTable.Build([App(appFiles), Package("/help", packageFiles)], [pattern]));

        Assert.Contains($".Override(\"{pattern}\")", ex.Message);
        Assert.Contains(reason, ex.Message);
    }

    [Fact]
    public void TheTableAndItsErrors_AreTheSameWhateverOrderTheSourcesAndFilesComeIn()
    {
        PageSource[] sources =
        [
            App("app/layout.tsx", "app/help/(center)/shortcuts/page.tsx", "app/help/contact/page.tsx", "app/page.tsx"),
            Package("/help", "layout.tsx", "page.tsx", "(center)/layout.tsx", "(center)/articles/[slug]/page.tsx", "contact/page.tsx", "not-found.tsx"),
            NamedPackage("@acme/b", "/[tenant]/b", "layout.tsx", "page.tsx", "@modal/(.)x/page.tsx", "x/page.tsx"),
        ];
        var expected = Describe(Build(sources));

        foreach (var order in Orders(sources))
        {
            Assert.Equal(expected, Describe(Build(order)));
            Assert.Equal(expected, Describe(Build([.. order.Select(s => s with { Files = [.. s.Files.Reverse()] })])));
        }

        PageSource[] broken =
        [
            App("app/help/layout.tsx", "app/b/layout.tsx"),
            Package("/help", "layout.tsx"),
            NamedPackage("@acme/b", "/b", "layout.tsx"),
        ];
        var error = Assert.Throws<RouteConflictException>(() => Build(broken)).Message;
        foreach (var order in Orders(broken))
        {
            Assert.Equal(error, Assert.Throws<RouteConflictException>(() => Build(order)).Message);
        }

        PageSource[] outside =
        [
            App(),
            PageSource.Package("@acme/a", "app", MountPrefix.Parse("/a"), ["@acme/a/app/../y/page.tsx", "@acme/a/app/../x/page.tsx"]),
            PageSource.Package("@acme/b", "app", MountPrefix.Parse("/b"), ["@acme/b/app/../x/page.tsx"]),
        ];
        var invalid = Assert.Throws<InvalidPageFileException>(() => Build(outside)).Message;
        Assert.Contains("'@acme/a/app/../x/page.tsx'", invalid);
        foreach (var order in Orders(outside))
        {
            Assert.Equal(invalid, Assert.Throws<InvalidPageFileException>(() => Build(order)).Message);
            Assert.Equal(invalid, Assert.Throws<InvalidPageFileException>(() =>
                Build([.. order.Select(s => s with { Files = [.. s.Files.Reverse()] })])).Message);
        }
    }

    private static IEnumerable<PageSource[]> Orders(PageSource[] sources) => sources.Length <= 1
        ? [sources]
        : sources.SelectMany((source, i) => Orders([.. sources[..i], .. sources[(i + 1)..]]).Select(rest => (PageSource[])[source, .. rest]));

    // A file id names the package and a path inside its pages folder; one that leaves it could pass for another
    // package's file or the app's.
    [Theory]
    [InlineData("@acme/help-center/app/../../app/account/page.tsx")]
    [InlineData("@acme/help-center/app/../page.tsx")]
    [InlineData("@acme/help-center/app/./page.tsx")]
    [InlineData("@acme/help-center/app/a//page.tsx")]
    [InlineData("@acme/help-center/app/a\\page.tsx")]
    [InlineData("@acme/help-center/app\\page.tsx")]
    [InlineData("/@acme/help-center/app/page.tsx")]
    [InlineData("@acme/other/app/page.tsx")]
    [InlineData("app/page.tsx")]
    public void APackageFileId_OutsideItsPagesFolder_IsRefused(string file)
    {
        var source = PageSource.Package(Help, "app", MountPrefix.Parse("/help"), [file]);

        var ex = Assert.Throws<InvalidPageFileException>(() => Build(App(), source));

        Assert.Contains($"'{file}'", ex.Message);
        Assert.Contains($"'{Help}/app/'", ex.Message);
    }

    // Its ids would read as the app's files: app/app/page.tsx, or src/app/page.tsx for an app in src/app.
    [Theory]
    [InlineData("app", "app")]
    [InlineData("App", "app")]
    [InlineData("src", "src/app")]
    public void APackageNamedLikeTheAppDirectory_IsRefused(string name, string appDirectory)
    {
        var ex = Assert.Throws<ArgumentException>(() =>
            RouteTable.Build([PageSource.App([], appDirectory), PageSource.Package(name, "app", MountPrefix.Parse("/help"), [$"{name}/app/page.tsx"])], []));

        Assert.Contains($"'{name}'", ex.Message);
        Assert.Contains($"'{appDirectory}'", ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("../x")]
    [InlineData("@acme")]
    [InlineData("@acme/")]
    [InlineData("@/x")]
    [InlineData("@acme/x/y")]
    [InlineData("x/y")]
    [InlineData("x\\y")]
    [InlineData(".x")]
    [InlineData("_x")]
    [InlineData("x y")]
    [InlineData("C:x")]
    public void APackageWhoseNameIsNoNpmName_IsRefused(string name)
    {
        var ex = Assert.Throws<ArgumentException>(() => Build(App(), PageSource.Package(name, "app", MountPrefix.Parse("/help"), [])));

        Assert.Contains($"'{name}'", ex.Message);
        Assert.Contains("npm", ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("../x")]
    [InlineData("a/../b")]
    [InlineData("a/./b")]
    [InlineData("/app")]
    [InlineData("app/")]
    [InlineData("a//b")]
    [InlineData("a\\b")]
    [InlineData("C:/app")]
    public void APackageWhosePagesFolderLeavesThePackage_IsRefused(string pages)
    {
        var ex = Assert.Throws<ArgumentException>(() => Build(App(), PageSource.Package(Help, pages, MountPrefix.Parse("/help"), [])));

        Assert.Contains($"'{Help}/{pages}/'", ex.Message);
    }

    [Fact]
    public void ASourceWhoseFolderIsNoMountPrefix_IsRefused()
    {
        var ex = Assert.Throws<ArgumentException>(() => Build(App(), new PageSource(Help, "../x", $"{Help}/app/", [])));

        Assert.Contains("'/../x' is not a mount prefix", ex.Message);
    }

    [Theory]
    [InlineData("@acme/help-center")]
    [InlineData("@ACME/Help-Center")]
    public void TwoSourcesOfOneName_AreRefused(string another)
    {
        var ex = Assert.Throws<ArgumentException>(() => Build(App(), Package("/help"), NamedPackage(another, "/other")));

        Assert.Contains("more than once", ex.Message);
    }

    [Fact]
    public void ATableWithoutTheAppsSourceOrWithTwo_IsRefused()
    {
        Assert.Throws<ArgumentException>(() => Build(Package("/help")));
        Assert.Throws<ArgumentException>(() => Build(App(), App()));
    }

    [Theory]
    [InlineData("global-error.tsx")]
    [InlineData("(center)/global-error.tsx")]
    public void AGlobalErrorInAPackage_IsRefused(string file)
    {
        var ex = Assert.Throws<InvalidPageFileException>(() => Build(App(), Package("/help", file)));

        Assert.Equal(
            $"'{Help}/app/{file}': a page package cannot have a global-error file. The app's own (app/global-error) renders " +
            "when its root layout fails.",
            ex.Message);
    }

    [Theory]
    [InlineData("/help", "@modal/(...)photo/page.tsx")]
    [InlineData("/help", "@modal/(..)photo/page.tsx")]
    [InlineData("/help", "a/@modal/(..)(..)photo/page.tsx")]
    [InlineData("/help", "(center)/@modal/(..)photo/page.tsx")]
    [InlineData("/support/(desk)/help", "a/(g)/@modal/(..)(..)photo/page.tsx")]
    public void AnInterceptingRouteThatClimbsAboveTheMount_IsRefused(string prefix, string file)
    {
        var ex = Assert.Throws<InvalidPageFileException>(() => Build(App(), Package(prefix, file)));

        Assert.Contains($"'{Help}/app/{file}'", ex.Message);
        Assert.Contains($"above the mount prefix '{prefix}'", ex.Message);
    }

    [Theory]
    [InlineData("/help", "@modal/(.)photo/page.tsx", "/help/photo")]
    [InlineData("/help", "a/@modal/(..)photo/page.tsx", "/help/photo")]
    [InlineData("/help", "a/(g)/b/@modal/(..)(..)photo/page.tsx", "/help/photo")]
    [InlineData("/", "@modal/(...)photo/page.tsx", "/photo")]
    [InlineData("/(g)", "a/@modal/(...)photo/page.tsx", "/photo")]
    public void AnInterceptingRouteInsideTheMount_IsKept(string prefix, string file, string pattern)
    {
        var table = Build(App(), Package(prefix, file));

        Assert.Equal(pattern, Assert.Single(table.Intercepts).Pattern);
    }

    [Theory]
    [InlineData("[tenant]/page.tsx")]
    [InlineData("[Tenant]/page.tsx")]
    [InlineData("docs/[...tenant]/page.tsx")]
    [InlineData("docs/[[...tenant]]/page.tsx")]
    [InlineData("[tenant]/layout.tsx")]
    [InlineData("@modal/[tenant]/page.tsx")]
    public void APackageFileThatUsesAPrefixParameterAgain_IsRefused(string file)
    {
        var ex = Assert.Throws<InvalidPageFileException>(() => Build(App(), Package("/[tenant]/help", file)));

        Assert.Contains($"'{Help}/app/{file}'", ex.Message);
        Assert.Contains("'/[tenant]/help'", ex.Message);
    }

    [Fact]
    public void AColocatedFileInAFolderNamedLikeAPrefixParameter_IsLeftAlone()
    {
        var table = Build(App(), Package("/[tenant]/help", "page.tsx", "[tenant]/Card.tsx", "_lib/[tenant]/page.tsx"));

        Assert.Equal(["/[tenant]/help"], table.Pages.Select(p => p.Pattern));
    }

    // The folders would differ, so the package's layouts would not wrap the app's pages there, nor the app's the
    // package's, while the URLs match whatever their case.
    [Theory]
    [InlineData("/Help", "app/help/shortcuts/page.tsx", "page.tsx", "app/Help", "app/help")]
    [InlineData("/help", "app/Help/shortcuts/page.tsx", "page.tsx", "app/Help", "app/help")]
    [InlineData("/(Marketing)/help", "app/(marketing)/page.tsx", "page.tsx", "app/(Marketing)", "app/(marketing)")]
    [InlineData("/[Tenant]/help", "app/[tenant]/page.tsx", "page.tsx", "app/[Tenant]", "app/[tenant]")]
    [InlineData("/help", "app/help/(center)/shortcuts/page.tsx", "(Center)/layout.tsx", "app/help/(Center)", "app/help/(center)")]
    public void AFolderThatMatchesAnotherSourcesOnlyWhenCaseIsIgnored_IsRefused(
        string prefix, string appFile, string packageFile, string one, string another)
    {
        var ex = Assert.Throws<RouteConflictException>(() => Build(App(appFile), Package(prefix, packageFile)));

        Assert.Contains($"'{one}'", ex.Message);
        Assert.Contains($"'{another}'", ex.Message);
        Assert.Contains("differ only in case", ex.Message);
    }

    [Fact]
    public void FoldersOfOneSourceThatDifferOnlyInCase_AreLeftAsTheyAre()
    {
        var table = Build(App("app/About/layout.tsx", "app/about/page.tsx"), Package("/help", "page.tsx"));

        Assert.Equal(["/about", "/help"], table.Pages.Select(p => p.Pattern));
    }

    private static string Describe(RouteTable table) => string.Join("\n", [
        .. table.Pages.Select(p =>
            $"{p.Pattern} {p.Template} {p.File} {p.Source} {p.Overrides} [{string.Join(",", p.Parameters)}] " +
            $"[{string.Join(",", p.Segments.Select(Describe))}]"),
        $"not-found {table.NotFound?.File} [{string.Join(",", table.NotFound?.Segments.Select(Describe) ?? [])}]",
        $"error {table.Error?.File} [{string.Join(",", table.Error?.Segments.Select(Describe) ?? [])}]",
        $"global-error {table.GlobalError?.File}",
        $"root [{string.Join(",", table.RootSegments.Select(Describe))}]",
        .. table.Intercepts.Select(i => $"intercept {i}"),
        .. table.PendingConflicts.Select(c => $"pending {c}"),
    ]);

    private static string Describe(RouteSegment s) =>
        $"{s.Id} {s.Pattern} ({string.Join(",", s.Parameters)}) {s.Layout} {s.Template} {s.Loading} {s.Error} {s.NotFound} " +
        $"{s.Forbidden} {s.Unauthorized} {{{string.Join(";", s.Slots.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => $"{x.Key}={x.Value.Default}:{string.Join("|", x.Value.Pages.OrderBy(y => y.Key, StringComparer.Ordinal))}"))}}}";

    [Theory]
    [InlineData("/help", "help", "/help", "/help", new string[0])]
    [InlineData("/(marketing)/help", "(marketing)/help", "/help", "/help", new string[0])]
    [InlineData("/support/(desk)/help", "support/(desk)/help", "/support/help", "/support/help", new string[0])]
    [InlineData("/[tenant]/help", "[tenant]/help", "/[tenant]/help", "/{tenant}/help", new[] { "tenant" })]
    [InlineData("/", "", "/", "/", new string[0])]
    public void MountPrefix_GivesItsFolderPatternTemplateAndParameters(
        string prefix, string folder, string pattern, string template, string[] parameters)
    {
        var mount = MountPrefix.Parse(prefix);

        Assert.Equal(folder, mount.Folder);
        Assert.Equal(pattern, mount.Pattern);
        Assert.Equal(template, mount.Template);
        Assert.Equal(parameters, mount.Parameters);
    }

    // A prefix is a folder path that every page of the package goes under: anything that would match more than one
    // folder, hide the package, or climb out of the app directory is refused.
    [Theory]
    [InlineData("/help/[...x]", "catch-all")]
    [InlineData("/help/[[...x]]", "catch-all")]
    [InlineData("/[...x]/help", "catch-all")]
    [InlineData("/@x/help", "slot")]
    [InlineData("/_x/help", "private")]
    [InlineData("/(.)x", "intercepting")]
    [InlineData("/(..)x", "intercepting")]
    [InlineData("/(...)x", "intercepting")]
    [InlineData("/help/.", "'.'")]
    [InlineData("/./help", "'.'")]
    [InlineData("/help/..", "'..'")]
    [InlineData("/../help", "'..'")]
    [InlineData("/%2e%2e/help", "'%'")]
    [InlineData("/help%2Fx", "'%'")]
    [InlineData("/help\\x", "'\\'")]
    [InlineData("\\help", "'\\'")]
    [InlineData("/help//x", "empty segment")]
    [InlineData("//help", "empty segment")]
    [InlineData("/help/", "empty segment")]
    [InlineData("", "starts with '/'")]
    [InlineData("help", "starts with '/'")]
    [InlineData("/[a]/[A]", "more than once")]
    [InlineData("/[foo-bar]", "parameter name")]
    [InlineData("/[]", "parameter name")]
    [InlineData("/()", "not allowed")]
    [InlineData("/{tenant}/help", "not allowed")]
    [InlineData("/help?x", "not allowed")]
    [InlineData("/help#x", "not allowed")]
    [InlineData("/help*", "not allowed")]
    [InlineData("/he[l]p", "not allowed")]
    [InlineData("/he lp", "not allowed")]
    [InlineData("/help:x", "not allowed")]
    public void MountPrefix_Refuses_WithItsReason(string prefix, string reason)
    {
        var ex = Assert.Throws<ArgumentException>(() => MountPrefix.Parse(prefix));

        Assert.Contains($"'{prefix}'", ex.Message);
        Assert.Contains(reason, ex.Message);
        Assert.Equal("prefix", ex.ParamName);
    }

    /// <summary>
    /// A package with a shared layout, a group of everyday and office pages, and an exception under a placed path: the
    /// people and the settings go to the office, and the page that joins one stays with the desk.
    /// </summary>
    internal static readonly string[] DeskFiles =
    [
        "layout.tsx", "error.tsx", "not-found.tsx",
        "(main)/layout.tsx", "(main)/loading.tsx", "(main)/forbidden.tsx", "(main)/page.tsx", "(main)/tickets/page.tsx",
        "(main)/people/page.tsx", "(main)/people/[id]/page.tsx",
        "(main)/(wide)/loading.tsx", "(main)/(wide)/inbox/page.tsx", "(main)/(wide)/settings/theme/page.tsx",
        "(entry)/layout.tsx", "(entry)/sign-in/page.tsx", "(entry)/people/join/page.tsx",
    ];

    internal static PagePackagePlacement InTheOffice(string prefix) => new(prefix, ["/people", "/settings"], except: ["/people/join"]);

    private static PageSource Placed(string prefix, string second, params string[] files) =>
        PageSource.Package(Help, "app", MountPrefix.Parse(prefix), files.Select(f => $"{Help}/app/{f}"), InTheOffice(second));

    [Theory]
    [InlineData("/desk", "/office")]
    [InlineData("/desk", "/desk/office")]
    [InlineData("/office/desk", "/office")]
    public void PlacedFolders_GoUnderTheSecondPrefix_AndLeaveTheirOldAddressToTheApp(string first, string second)
    {
        var table = Build(App("app/layout.tsx", $"app{first}/people/page.tsx"), Placed(first, second, DeskFiles));

        Assert.Empty(table.PendingConflicts);
        Assert.Equal($"app{first}/people/page.tsx", table.Find($"{first}/people")!.File);
        Assert.Equal(
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                [first] = "(main)/page.tsx",
                [$"{first}/inbox"] = "(main)/(wide)/inbox/page.tsx",
                [$"{first}/people/join"] = "(entry)/people/join/page.tsx",
                [$"{first}/sign-in"] = "(entry)/sign-in/page.tsx",
                [$"{first}/tickets"] = "(main)/tickets/page.tsx",
                [$"{second}/people"] = "(main)/people/page.tsx",
                [$"{second}/people/[id]"] = "(main)/people/[id]/page.tsx",
                [$"{second}/settings/theme"] = "(main)/(wide)/settings/theme/page.tsx",
            },
            new SortedDictionary<string, string>(
                table.Pages.Where(p => !p.IsFromTheApp).ToDictionary(p => p.Pattern, p => p.File[$"{Help}/app/".Length..]), StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("/desk", "/office", "app/office", "app/office/(main)")]
    // Inside each other, the outer prefix's folder wraps the inner one, so the package's own layout is there once.
    [InlineData("/desk", "/desk/office", "app/desk", "app/desk/office/(main)")]
    [InlineData("/office/desk", "/office", "app/office", "app/office/(main)")]
    public void AFileAroundPagesOfBothPrefixes_IsAroundEachOfThemOnce(string first, string second, string root, string main)
    {
        var table = Build(App("app/layout.tsx", $"app{second}/(main)/mine/page.tsx"), Placed(first, second, DeskFiles));

        string[] layouts = ["app/layout.tsx", $"{Help}/app/layout.tsx", $"{Help}/app/(main)/layout.tsx"];
        Assert.All(new[] { first, $"{first}/tickets", $"{first}/inbox", $"{second}/people", $"{second}/people/[id]", $"{second}/settings/theme" },
            pattern => Assert.Equal(layouts, table.Find(pattern)!.Layouts));
        var people = table.Find($"{second}/people/[id]")!;
        Assert.Equal(["app", root, main], people.Segments.Select(s => s.Id));
        Assert.Equal($"{Help}/app/not-found.tsx", people.Segments[1].NotFound);
        Assert.Equal($"{Help}/app/(main)/forbidden.tsx", people.Segments[2].Forbidden);
        // The group below the second prefix is the package's, for the app's pages in it too.
        Assert.Equal(people.Segments, table.Find($"{second}/mine")!.Segments);
        Assert.Equal([$"{main}/(wide)"], table.Find($"{second}/settings/theme")!.Segments.Skip(3).Select(s => s.Id));
        Assert.Equal([$"app{first}/(main)/(wide)"], table.Find($"{first}/inbox")!.Segments.Skip(3).Select(s => s.Id));
    }

    [Theory]
    [InlineData("/desk", "/office")]
    [InlineData("/desk", "/desk/office")]
    [InlineData("/office/desk", "/office")]
    public void AFileAroundPagesOfOnePrefix_IsUnderThatOneAlone(string first, string second)
    {
        var table = Build(App($"app{second}/(entry)/mine/page.tsx"), Placed(first, second, DeskFiles));

        Assert.Equal($"{Help}/app/(entry)/layout.tsx", table.Find($"{first}/sign-in")!.Layouts[^1]);
        Assert.Equal($"{Help}/app/(entry)/layout.tsx", table.Find($"{first}/people/join")!.Layouts[^1]);
        Assert.DoesNotContain($"{Help}/app/(entry)/layout.tsx", table.Find($"{second}/mine")!.Layouts);
    }

    [Fact]
    public void AFolderWithAnExceptionInIt_HasItsFilesUnderBothPrefixes()
    {
        var table = Build(App(), Placed("/desk", "/office",
            "people/layout.tsx", "people/page.tsx", "people/join/page.tsx", "people/list/loading.tsx", "people/list/page.tsx"));

        Assert.Equal(["app/desk/people"], table.Find("/desk/people/join")!.Segments.Select(s => s.Id));
        Assert.Equal(["app/office/people", "app/office/people/list"], table.Find("/office/people/list")!.Segments.Select(s => s.Id));
        Assert.Equal(table.Find("/desk/people/join")!.Layouts, table.Find("/office/people")!.Layouts);
    }

    [Fact]
    public void AFileNoPageOfThePackageNeeds_GoesByItsOwnFolder()
    {
        var table = Build(
            App("app/office/people/mine/page.tsx", "app/desk/news/page.tsx"),
            Placed("/desk", "/office", "page.tsx", "people/layout.tsx", "news/layout.tsx"));

        Assert.Equal([$"{Help}/app/people/layout.tsx"], table.Find("/office/people/mine")!.Layouts);
        Assert.Equal([$"{Help}/app/news/layout.tsx"], table.Find("/desk/news")!.Layouts);
    }

    [Theory]
    [InlineData("/desk", "/office", "app/office")]
    [InlineData("/desk", "/desk/office", "app/desk")]
    [InlineData("/office/desk", "/office", "app/office")]
    public void ASlotsPages_MirrorThePagesWhereTheyAre(string first, string second, string aroundTheOffice)
    {
        var table = Build(App($"app{first}/people/page.tsx"), Placed(first, second,
            "layout.tsx", "page.tsx", "tickets/page.tsx", "people/page.tsx", "people/[id]/page.tsx",
            "@side/default.tsx", "@side/tickets/page.tsx", "@side/people/[...rest]/page.tsx"));

        string? Side(string pattern)
        {
            var route = table.Find(pattern)!;
            return route.Segments.Last(s => s.Slots.Count > 0).SlotFor("side", route)?[$"{Help}/app/@side/".Length..];
        }

        Assert.Equal(aroundTheOffice, table.Find($"{second}/people/[id]")!.Segments[^1].Id);
        Assert.Equal("people/[...rest]/page.tsx", Side($"{second}/people/[id]"));
        Assert.Equal("default.tsx", Side($"{second}/people"));
        Assert.Equal("tickets/page.tsx", Side($"{first}/tickets"));
        Assert.Equal("default.tsx", Side(first));
    }

    [Fact]
    public void ASlotsPageForAnyPage_IsUnderBothPrefixes()
    {
        var table = Build(App(), Placed("/desk", "/office", "layout.tsx", "tickets/page.tsx", "people/page.tsx", "@side/[...rest]/page.tsx"));

        Assert.All(table.Pages, page => Assert.Equal($"{Help}/app/@side/[...rest]/page.tsx", page.Segments[0].SlotFor("side", page)));
    }

    [Theory]
    [InlineData("/desk", "/office", new[] { "app/desk", "app/office" })]
    [InlineData("/desk", "/desk/office", new[] { "app/desk" })]
    public void AnInterceptingRoute_ShowsThePageAtThePrefixItIsUnder(string first, string second, string[] segments)
    {
        var table = Build(App(), Placed(first, second, "layout.tsx", "page.tsx", "tickets/[id]/page.tsx", "people/[id]/page.tsx",
            "@modal/(.)people/[id]/page.tsx", "@modal/(.)tickets/[id]/page.tsx"));

        Assert.Equal(segments, table.InterceptsFor($"{second}/people/[id]").Select(i => i.Segment));
        Assert.Equal(segments, table.InterceptsFor($"{first}/tickets/[id]").Select(i => i.Segment));
        Assert.Equal(2 * segments.Length, table.Intercepts.Count);
    }

    [Theory]
    [InlineData("/desk", "/desk/work", "work/history/page.tsx", "/desk/work/history", "/desk/work/people")]
    [InlineData("/desk", "/desk/work", "work/page.tsx", "/desk/work", "/desk/work/people")]
    [InlineData("/desk", "/desk/work", "work/[id]/page.tsx", "/desk/work/[id]", "/desk/work/people")]
    [InlineData("/desk", "/desk/(x)/work", "(main)/work/[id]/page.tsx", "/desk/work/[id]", "/desk/work/people")]
    [InlineData("/", "/work", "work/history/page.tsx", "/work/history", "/work/people")]
    [InlineData("/office/people", "/office", "people/[id]/page.tsx", "/office/people/[id]", "/office/people/tickets")]
    public void APageOfTheOuterPrefix_CanBeInsideTheInnerOne(string first, string second, string page, string url, string beside)
    {
        var table = Build(App(), Placed(first, second, "tickets/page.tsx", "people/page.tsx", page));

        Assert.Equal($"{Help}/app/{page}", table.Find(url)!.File);
        Assert.Equal("/" + string.Join('/', page.Split('/')[..^1].Where(f => f[0] != '(')), table.Find(url)!.PatternInItsPackage);
        Assert.StartsWith($"{Help}/app/", table.Find(beside)!.File);
        Assert.Equal(3, table.Pages.Count);
    }

    [Theory]
    [InlineData("/desk", "/desk/office", "office/people/page.tsx", "people/page.tsx", "/desk/office/people", "/desk")]
    [InlineData("/desk", "/desk/office", "(main)/office/people/[name]/page.tsx", "people/[id]/page.tsx", "/desk/office/people/[name]", "/desk")]
    [InlineData("/office/people", "/office", "page.tsx", "people/page.tsx", "/office/people", "/office/people")]
    public void TwoPagesOfThePackageAtOneAddress_AreRefused_NamingBothPrefixes(
        string first, string second, string daily, string placed, string url, string dailyPrefix)
    {
        var error = Assert.Throws<RouteConflictException>(() => Build(App(), Placed(first, second, "tickets/page.tsx", daily, placed)));

        Assert.StartsWith($"'{Help}/app/{daily}' and '{Help}/app/{placed}' both match the URL '{url}': ", error.Message);
        Assert.Contains($"'{Help}/app/{daily}' is under the prefix {dailyPrefix} and '{Help}/app/{placed}' under {second}", error.Message);
        Assert.EndsWith("Give one of the prefixes another address.", error.Message);
    }

    /// <summary>Pages of the outer prefix in a folder the inner prefix is called after, with layouts of one name in both.</summary>
    private static readonly string[] WorkFiles =
    [
        "layout.tsx", "(main)/layout.tsx", "(main)/loading.tsx", "(main)/people/page.tsx", "(main)/tickets/page.tsx",
        "work/layout.tsx", "work/(main)/layout.tsx", "work/(main)/history/page.tsx", "work/(main)/history/error.tsx",
    ];

    [Theory]
    [InlineData("/desk", "/office")]
    [InlineData("/desk", "/desk/work")]
    [InlineData("/desk", "/desk/work/office")]
    [InlineData("/", "/work")]
    public void ThePackagesFilesAreAroundThePagesBelowTheirFolder_WhereverThePrefixesAre(string first, string second)
    {
        var table = Build(App("app/layout.tsx"), Placed(first, second, [.. WorkFiles.Where(f => first != "/" || f != "layout.tsx")]));
        var (desk, office) = (first.TrimEnd('/'), second);

        string[] Layouts(string url) => [.. table.Find(url)!.Layouts.Where(l => l.StartsWith(Help, StringComparison.Ordinal) && l != $"{Help}/app/layout.tsx").Select(l => l[$"{Help}/app/".Length..])];
        Assert.Equal(["work/layout.tsx", "work/(main)/layout.tsx"], Layouts($"{desk}/work/history"));
        Assert.Equal(["(main)/layout.tsx"], Layouts($"{desk}/tickets"));
        Assert.Equal(["(main)/layout.tsx"], Layouts($"{office}/people"));
        Assert.Equal($"{Help}/app/work/(main)/history/error.tsx", table.Find($"{desk}/work/history")!.Segments[^1].Error);

        // One id is one folder with one set of files.
        var segments = table.Pages.SelectMany(p => p.Segments).DistinctBy(s => s).ToList();
        Assert.Equal(segments.Count, segments.DistinctBy(s => s.Id).Count());
    }

    [Fact]
    public void TheAppsFilesInAFolderOfBothPrefixes_AreAroundThePagesOfEachOfThem()
    {
        var table = Build(App("app/desk/work/layout.tsx"), Placed("/desk", "/desk/work", "people/page.tsx", "work/(main)/layout.tsx", "work/(main)/history/page.tsx"));

        var (history, people) = (table.Find("/desk/work/history")!, table.Find("/desk/work/people")!);
        Assert.Equal(["app/desk/work/layout.tsx", $"{Help}/app/work/(main)/layout.tsx"], history.Layouts);
        Assert.Equal(["app/desk/work/layout.tsx"], people.Layouts);
        // The one layout is one segment, so it stays on screen from one page to the other.
        Assert.Equal("app/desk/work", history.Segments[0].Id);
        Assert.Equal(people.Segments[0], history.Segments[0]);

        var both = Assert.Throws<RouteConflictException>(() =>
            Build(App("app/desk/work/layout.tsx"), Placed("/desk", "/desk/work", "people/page.tsx", "work/layout.tsx", "work/history/page.tsx")));
        Assert.StartsWith($"'{Help}/app/work/layout.tsx' and 'app/desk/work/layout.tsx' are both the layout of app/desk/work.", both.Message);
    }

    [Fact]
    public void AnAppPageInAFolderOfBothPrefixes_GoesWithThePackagesNearestFolder()
    {
        var table = Build(
            App("app/desk/work/mine/page.tsx", "app/desk/work/(main)/team/page.tsx", "app/desk/work/(main)/history/[id]/page.tsx"),
            Placed("/desk", "/desk/work", WorkFiles));

        Assert.Equal(table.Find("/desk/work/people")!.Segments, table.Find("/desk/work/team")!.Segments);
        Assert.Equal(table.Find("/desk/work/history")!.Segments, table.Find("/desk/work/history/[id]")!.Segments);
        Assert.Equal([$"{Help}/app/layout.tsx"], table.Find("/desk/work/mine")!.Layouts);

        // Outside the inner prefix, the outer one's folder is the only one.
        var deeper = Build(App("app/desk/work/mine/page.tsx"), Placed("/desk", "/desk/work/office", WorkFiles));
        Assert.Equal([$"{Help}/app/layout.tsx", $"{Help}/app/work/layout.tsx"], deeper.Find("/desk/work/mine")!.Layouts);
    }

    /// <summary>In memory: Windows has no folder of this name, and the other systems do.</summary>
    [Fact]
    public void ARouteGroupCalledAStar_IsAGroupLikeAnyOther()
    {
        var table = Build(App("app/(*)/layout.tsx", "app/(*)/about/page.tsx"), Package("/help", "(*)/layout.tsx", "(*)/contact/page.tsx"));

        var (about, contact) = (table.Find("/about")!, table.Find("/help/contact")!);
        Assert.Equal(("(*)/about", "help/(*)/contact"), (about.Folder, contact.Folder));
        Assert.Equal([("app/(*)", "app/(*)")], about.Segments.Select(s => (s.Id, s.Folder)));
        Assert.Equal([("app/help/(*)", "app/help/(*)")], contact.Segments.Select(s => (s.Id, s.Folder)));
    }

    /// <summary>The browser's guess has the same segments: route-guess.test.ts.</summary>
    [Fact]
    public void ARouteGroupCalledAStar_IsAGroupLikeAnyOther_InAFolderOfBothPrefixes()
    {
        var table = Build(
            App("app/(*)/layout.tsx", "app/(*)/about/page.tsx", "app/desk/work/(*)/layout.tsx", "app/desk/work/(*)/own/page.tsx"),
            Placed("/desk", "/desk/work", "people/page.tsx", "work/layout.tsx", "work/(*)/history/page.tsx"));

        string[] Folders(string url) => [.. table.Find(url)!.Segments.Select(s => s.Folder)];
        Assert.Equal(["app/(*)"], Folders("/about"));
        Assert.Equal(["app/desk/work", "app/desk/work/(*)"], Folders("/desk/work/history"));
        Assert.Equal(table.Find("/desk/work/history")!.Segments, table.Find("/desk/work/own")!.Segments);
        Assert.Empty(Folders("/desk/work/people"));
        Assert.Equal("app/desk/work/(*)", table.Find("/desk/work/own")!.Segments[^1].Id);
    }

    [Fact]
    public void AnOverrideOfAnOuterPageInsideTheInnerPrefix_IsInTheFolderItHasThere()
    {
        var table = RouteTable.Build(
            [App("app/desk/work/(main)/history/page.tsx"), Placed("/desk", "/desk/work", WorkFiles)], ["/desk/work/history"]);

        var page = table.Find("/desk/work/history")!;
        Assert.Equal(("app/desk/work/(main)/history/page.tsx", "/work/history"), (page.File, page.PatternInItsPackage));
        Assert.Equal("desk/work/(main)/history", page.Folder);
        Assert.Equal($"{Help}/app/work/(main)/layout.tsx", page.Layouts[^1]);

        var error = Assert.Throws<RouteConflictException>(() => RouteTable.Build(
            [App("app/desk/work/history/page.tsx"), Placed("/desk", "/desk/work", WorkFiles)], ["/desk/work/history"]));
        Assert.EndsWith("Move the app's page to app/desk/work/(main)/history/page.tsx.", error.Message);
        Assert.DoesNotContain("*", error.Message);
    }

    [Fact]
    public void AnOverrideOfAPlacedPage_IsInItsFolderUnderTheSecondPrefix()
    {
        var table = RouteTable.Build([App("app/office/(main)/people/page.tsx"), Placed("/desk", "/office", DeskFiles)], ["/office/people"]);

        var page = table.Find("/office/people")!;
        Assert.Equal("app/office/(main)/people/page.tsx", page.File);
        Assert.Equal($"{Help}/app/(main)/people/page.tsx", page.Overrides);
        Assert.Equal("/people", page.PatternInItsPackage);
        var error = Assert.Throws<RouteConflictException>(() =>
            RouteTable.Build([App("app/office/people/page.tsx"), Placed("/desk", "/office", DeskFiles)], ["/office/people"]));
        Assert.EndsWith("Move the app's page to app/office/(main)/people/page.tsx.", error.Message);
    }

    [Fact]
    public void AValueOfThePackagesFolders_IsNotAValueOfThePrefixTheyGoUnder()
    {
        var table = Build(App(), Placed("/[id]/desk", "/office", "tickets/page.tsx", "people/[id]/page.tsx"));
        Assert.Equal("/office/people/[id]", table.Pages.Single(p => p.PatternInItsPackage == "/people/[id]").Pattern);

        var error = Assert.Throws<InvalidPageFileException>(() =>
            Build(App(), Placed("/desk", "/[id]/office", "tickets/page.tsx", "people/[id]/page.tsx")));
        Assert.Contains("the mount prefix '/[id]/office' has it too", error.Message);
    }
}

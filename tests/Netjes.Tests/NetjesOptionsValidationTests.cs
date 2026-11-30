using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Netjes.Tests.Endpoints;

namespace Netjes.Tests;

/// <summary>Settings Netjes refuses as the app starts, with the option and the value in the message.</summary>
public class NetjesOptionsValidationTests
{
    private static NetjesOptions Resolve(Action<NetjesOptions>? configure = null, Dictionary<string, string?>? settings = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(settings ?? []).Build());
        services.AddNetjes(configure);
        return services.BuildServiceProvider().GetRequiredService<IOptions<NetjesOptions>>().Value;
    }

    [Theory]
    [InlineData("*")]       // every cookie, the sign-in cookies aside
    [InlineData(" *")]      // nothing before the '*' but a space, which no cookie name starts with
    [InlineData("cart*x")]
    [InlineData("*cart")]
    [InlineData("cart**")]
    [InlineData(".app.*.cart")]
    public void ANoReloadCookiesEntry_ThatIsNeitherANameNorAPrefix_IsRefused(string entry)
    {
        var ex = Assert.Throws<OptionsValidationException>(() => Resolve(o => o.NoReloadCookies = ["cart", entry]));

        Assert.Contains("Netjes:NoReloadCookies", ex.Message);
        Assert.Contains($"'{entry}'", ex.Message);
        Assert.Contains("'.app.cart.*'", ex.Message); // the form that works
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void AnEmptyNoReloadCookiesEntry_IsRefused(string entry)
    {
        // A Set-Cookie without '=' is read by browsers as a cookie with an empty name.
        var ex = Assert.Throws<OptionsValidationException>(() => Resolve(o => o.NoReloadCookies = [entry]));

        Assert.Contains("Netjes:NoReloadCookies", ex.Message);
        Assert.Contains("empty", ex.Message);
    }

    [Fact]
    public void ANoReloadCookiesEntryFromConfiguration_IsCheckedToo()
    {
        var ex = Assert.Throws<OptionsValidationException>(() => Resolve(settings: new() { ["Netjes:NoReloadCookies:0"] = "*" }));

        Assert.Contains("'*'", ex.Message);
    }

    [Fact]
    public void EveryRefusedEntry_IsInTheMessage()
    {
        var ex = Assert.Throws<OptionsValidationException>(() => Resolve(o => o.NoReloadCookies = ["*", "a*b"]));

        Assert.Equal(2, ex.Failures.Count());
        Assert.Contains("'*'", ex.Message);
        Assert.Contains("'a*b'", ex.Message);
    }

    [Fact]
    public void NamesAndPrefixes_AreAccepted()
    {
        var options = Resolve(o => o.NoReloadCookies = ["cart", ".app.cart.*", "a*", "x.y"]);

        Assert.Equal(["cart", ".app.cart.*", "a*", "x.y"], options.NoReloadCookies);
    }

    [Fact]
    public async Task ARefusedNoReloadCookiesEntry_StopsTheAppAtStartup()
    {
        var ex = await Assert.ThrowsAsync<OptionsValidationException>(() =>
            TestApp.StartAsync(["app/page.tsx"], configure: o => o.NoReloadCookies = [".app.cart*.store"]));

        Assert.Contains("'.app.cart*.store'", ex.Message);
    }

    [Theory]
    [InlineData("ftp://example.com/")]
    [InlineData("file:///var/www/")]
    [InlineData("https://example.com/?ref=1")]
    [InlineData("https://example.com/#top")]
    public void ASiteUrl_ThatIsNotAPlainHttpUrl_IsRefused(string url)
    {
        var ex = Assert.Throws<OptionsValidationException>(() => Resolve(o => o.SiteUrl = new Uri(url)));

        Assert.Contains("Netjes:SiteUrl", ex.Message);
        Assert.Contains("https://example.com", ex.Message); // the form that works
        Assert.DoesNotContain(url, ex.Message); // the value itself is never repeated: it may hold what should not be logged
    }

    [Theory]
    [InlineData("https://user:secret@example.com/")]
    [InlineData("ftp://user:secret@example.com/")]
    [InlineData("https://user:secret@example.com/?q=1")]
    public void ASiteUrlWithCredentials_IsRefused_WithoutRepeatingThem(string url)
    {
        var ex = Assert.Throws<OptionsValidationException>(() => Resolve(o => o.SiteUrl = new Uri(url)));

        Assert.Contains("Netjes:SiteUrl", ex.Message);
        Assert.Contains("credentials", ex.Message);
        Assert.DoesNotContain("secret", ex.Message);
        Assert.DoesNotContain("user", ex.Message);
    }

    [Theory]
    [InlineData("/store")]
    [InlineData("//user:secret@example.com/")]
    public void ARelativeSiteUrl_IsRefused_WithoutRepeatingIt(string url)
    {
        var ex = Assert.Throws<OptionsValidationException>(() => Resolve(o => o.SiteUrl = new Uri(url, UriKind.Relative)));

        Assert.Contains("Netjes:SiteUrl", ex.Message);
        Assert.Contains("not an absolute URL", ex.Message);
        Assert.DoesNotContain(url, ex.Message);
        Assert.DoesNotContain("secret", ex.Message);
    }

    [Fact]
    public void ASiteUrlFromConfiguration_IsReadAndChecked()
    {
        Assert.Equal(new Uri("https://example.com/shop/"), Resolve(settings: new() { ["Netjes:SiteUrl"] = "https://example.com/shop/" }).SiteUrl);
        var ex = Assert.Throws<OptionsValidationException>(() => Resolve(settings: new() { ["Netjes:SiteUrl"] = "https://example.com/?a=b" }));

        Assert.Contains("Netjes:SiteUrl", ex.Message);
    }

    [Theory]
    [InlineData("https://example.com")]
    [InlineData("http://localhost:5080/")]
    [InlineData("https://example.com/shop/")]
    public void APlainHttpSiteUrl_IsAccepted(string url) => Assert.Equal(new Uri(url), Resolve(o => o.SiteUrl = new Uri(url)).SiteUrl);
}

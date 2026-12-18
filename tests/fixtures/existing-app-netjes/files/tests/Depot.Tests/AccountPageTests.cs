using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

public class AccountPageTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient client;
    private readonly WebApplicationFactory<Program> factory;
    public AccountPageTests(WebApplicationFactory<Program> factory)
    {
        this.factory = factory;
        client = factory.CreateClient(new() { AllowAutoRedirect = false });
    }

    private async Task<JsonNode> Navigate()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/account");
        request.Headers.Add("X-Netjes-Data", "1");
        var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
    }

    private Task<HttpResponseMessage> Login(string path = "/login") =>
        client.PostAsync(path, new FormUrlEncodedContent(new Dictionary<string, string> { ["password"] = "parcel" }));

    [Fact]
    public async Task SignedOut_GoesToTheAppsOwnLogin_AndComesBack()
    {
        var document = await client.GetAsync("/account");
        Assert.Equal(HttpStatusCode.TemporaryRedirect, document.StatusCode);
        const string login = "/login?ReturnUrl=%2Faccount";
        Assert.Equal(login, document.Headers.Location?.OriginalString);
        Assert.Equal(login, (string?)(await Navigate())["location"]);
        Assert.Equal("/account", (await Login(login)).Headers.Location?.OriginalString);
        Assert.Contains("Ada", (await Navigate()).ToJsonString());
    }

    private async Task<HttpResponseMessage> Post(string note, bool scripts, JsonNode? token = null)
    {
        token ??= (await Navigate())["antiforgery"]!;
        var fields = new Dictionary<string, string> { ["note"] = note, ["__netjes_return"] = "/account" };
        var request = new HttpRequestMessage(HttpMethod.Post, "/_netjes/actions/account.save");
        if (scripts)
        {
            request.Headers.Add("X-Netjes-Data", "1");
            request.Headers.Add((string)token["headerName"]!, (string)token["requestToken"]!);
        }
        else fields[(string)token["formFieldName"]!] = (string)token["requestToken"]!;
        request.Content = new FormUrlEncodedContent(fields);
        return await client.SendAsync(request);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ABlankNote_IsAFieldError_WithAndWithoutScripts(bool scripts)
    {
        await Login();
        var response = await Post("   ", scripts);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("Enter a note", body);
        if (!scripts) Assert.Contains("\"note\":\"   \"", body);
    }

    [Fact]
    public async Task ANote_IsSaved_ForTheSignedInPersonOnly()
    {
        await Login();
        Assert.Equal(HttpStatusCode.OK, (await Post("Side door", true)).StatusCode);
        Assert.Contains("Side door", (await Navigate()).ToJsonString());
        await client.PostAsync("/logout", null);
        Assert.DoesNotContain("Side door", (await Navigate()).ToJsonString());

        // Depot's login form knows only Ada. Issue a second ticket with the same cookie scheme.
        var options = factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get("Depot");
        var person = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "Ben")], "Depot"));
        var ticket = options.TicketDataFormat.Protect(new AuthenticationTicket(person, "Depot"));
        client.DefaultRequestHeaders.Add("Cookie", $"{options.Cookie.Name}={ticket}");
        var second = (await Navigate()).ToJsonString();
        Assert.Contains("Ben", second);
        Assert.DoesNotContain("Side door", second);
        Assert.Equal(HttpStatusCode.OK, (await Post("Front door", true)).StatusCode);
        Assert.Contains("Front door", (await Navigate()).ToJsonString());
        client.DefaultRequestHeaders.Remove("Cookie");
        await Login();
        Assert.Contains("Side door", (await Navigate()).ToJsonString());
    }

    [Fact]
    public async Task SignedOut_WithValidAntiforgery_GoesToLoginWithoutSaving()
    {
        var token = JsonNode.Parse(await client.GetStringAsync("/_netjes/antiforgery"))!;
        var response = await Post("Unclaimed", false, token);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/login", response.Headers.Location!.AbsolutePath);
        await Login();
        Assert.DoesNotContain("Unclaimed", (await Navigate()).ToJsonString());
    }

    [Fact]
    public async Task TheApi_StillAnswers401_NotARedirect() =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);
}

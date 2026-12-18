using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

public class AccountPageTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient client;
    public AccountPageTests(WebApplicationFactory<Program> factory) =>
        client = factory.CreateClient(new() { AllowAutoRedirect = false });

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

    private async Task<HttpResponseMessage> Post(string note, bool scripts)
    {
        var token = (await Navigate())["antiforgery"]!;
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
    }

    [Fact]
    public async Task TheApi_StillAnswers401_NotARedirect() =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);
}

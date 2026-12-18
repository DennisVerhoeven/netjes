using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

public class ParcelApiTests
{
    [Fact]
    public async Task ParcelOrMissing()
    {
        using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();
        Assert.Equal("{\"id\":1,\"destination\":\"Leiden\"}", await client.GetStringAsync("/api/parcels/1"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/parcels/2")).StatusCode);
    }
}

public class SignInTests
{
    [Fact]
    public async Task LocalReturnOnly()
    {
        using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient(new() { AllowAutoRedirect = false });
        async Task<HttpResponseMessage> Login(string password, string target) =>
            await client.PostAsync("/login?ReturnUrl=" + Uri.EscapeDataString(target),
                new FormUrlEncodedContent(new Dictionary<string, string> { ["password"] = password }));

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login("wrong", "/")).StatusCode);
        var response = await Login("parcel", "/api/me");
        Assert.Contains(".AspNetCore.Depot=", response.Headers.GetValues("Set-Cookie").Single());
        Assert.Equal("/api/me", response.Headers.Location?.OriginalString);
        Assert.Equal("Ada", await client.GetStringAsync("/api/me"));
        Assert.Equal("/track.aspx?id=1", (await Login("parcel", "//other.test")).Headers.Location?.OriginalString);
        await client.PostAsync("/logout", null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);
    }
}

public class OldAddressTests
{
    [Fact]
    public async Task Track()
    {
        using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();
        Assert.Equal("Leiden", await client.GetStringAsync("/track.aspx?id=1"));
    }
}

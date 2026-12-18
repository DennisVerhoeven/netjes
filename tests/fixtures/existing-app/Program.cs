using Microsoft.AspNetCore.Http.HttpResults;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDataProtection()
    .SetApplicationName("Depot")
    .PersistKeysToFileSystem(new DirectoryInfo(builder.Configuration["Depot:Keys"] ?? "keys"));
builder.Services.AddAuthentication("Depot").AddCookie("Depot", options =>
{
    options.LoginPath = "/login";
    options.Events.OnRedirectToLogin = context =>
    {
        if (context.Request.Path.StartsWithSegments("/api"))
            context.Response.StatusCode = 401;
        else
            context.Response.Redirect(context.RedirectUri);
        return Task.CompletedTask;
    };
});
builder.Services.AddAuthorization();
builder.Services.AddAntiforgery();
builder.Services.AddHealthChecks();

var app = builder.Build();
var parcels = new Dictionary<int, string>();
parcels.Add(1, File.ReadAllText(app.Configuration["Depot:DataFile"]!).Trim());

app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapHealthChecks("/health");
app.MapGet("/login", () => Results.Content("""
    <form method="post">
      <label>Password <input type="password" name="password"></label>
      <button>Sign in</button>
    </form>
    """, "text/html"));
app.MapPost("/login", async (HttpContext context, string? returnUrl) =>
{
    var form = await context.Request.ReadFormAsync();
    if (form["password"] != "parcel") return Results.Unauthorized();
    var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "Ada")], "Depot");
    await context.SignInAsync("Depot", new ClaimsPrincipal(identity));
    return Results.LocalRedirect(RedirectHttpResult.IsLocalUrl(returnUrl) ? returnUrl : "/track.aspx?id=1");
});
app.MapPost("/logout", async (HttpContext context) => await context.SignOutAsync("Depot"));
app.MapGet("/api/me", (ClaimsPrincipal user) => user.Identity!.Name).RequireAuthorization();
app.MapGet("/api/parcels/{id}", (int id) => parcels.TryGetValue(id, out var destination)
    ? Results.Ok(new { id, destination }) : Results.NotFound());
app.MapGet("/track.aspx", (int id) => parcels.TryGetValue(id, out var city)
    ? Results.Text(city) : Results.NotFound());
app.Run();

public partial class Program;

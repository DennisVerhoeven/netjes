# Existing apps

[Add Netjes to an existing app](../getting-started.md#add-netjes-to-an-existing-app) installs the packages and adds the first page. Here is how to keep the endpoints and sign-in you already have. The check in [check-existing-app.sh](../../scripts/check-existing-app.sh) copies [Depot](../../tests/fixtures/existing-app/Program.cs), a parcel tracker, and follows those steps.

## Keep the app's pipeline

Depot already registers its cookie scheme, authorization and antiforgery. Before adding pages its startup looks like this, with the endpoint bodies left out.

```csharp
var app = builder.Build();
var parcels = new Dictionary<int, string>();
parcels.Add(1, File.ReadAllText(app.Configuration["Depot:DataFile"]!).Trim());
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
// Map the API, login, logout, tracking and health endpoints.
app.Run();
```

Add the services before building. Put Netjes routing before authentication and authorization so they see the selected endpoint. Keep all mappings available to commands, even when the data file is unavailable.

```csharp
builder.Services.AddNetjes();
var app = builder.Build();
app.UseNetjes();
var parcels = new Dictionary<int, string>();
if (app.GetNetjesCommand() is null)
{
    parcels.Add(1, File.ReadAllText(app.Configuration["Depot:DataFile"]!).Trim());
}
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
// Keep the existing endpoints.
app.MapAccount(parcels);
app.MapPages();
app.Run();
```

## One cookie scheme

Keep the existing login form and validate its local return URL.

Signing in or out through a Netjes action or form clears remembered pages in this tab and tells other tabs through `BroadcastChannel`. Changes by your own login and logout endpoints or another program go unnoticed by open documents. Load a new document in each affected tab, for example with `window.location.reload()`, so [Back and Forward](routing.md#back-and-forward) cannot reuse the previous visitor’s pages from the router’s memory.

Depot uses the default cookie return parameter, `ReturnUrl`. In its existing cookie options, handle challenges for pages and keep the API's 401.

```csharp
options.Events.OnRedirectToLogin = context =>
{
    if (context.Request.Path.StartsWithSegments("/api"))
    {
        context.Response.StatusCode = 401;
        return Task.CompletedTask;
    }
    return Page.RedirectToSignIn(context.HttpContext, "/login", "ReturnUrl");
};
```

Protect both the [loader and the action](../../tests/fixtures/existing-app-netjes/files/Features/Account/AccountPage.cs) with `RequireAuthorization()`. A document gets a redirect and client navigation gets a redirect payload. Both come back to `/account`. For an old address such as `/track.aspx?id=1`, use an ordinary anchor or a `Link` with an absolute URL and `reloadDocument`.

## Check old addresses

Every response through the middleware gains `X-Content-Type-Options: nosniff`. Depot's unknown `/unknown` now returns a rendered 404 with HTML and an antiforgery cookie. The file-like `/missing.aspx` and an unknown parcel still return empty 404s. The check compares the status, body, content type, redirect location and cookie names before and after sign-in.

## Keep the existing tests

Exclude nested projects and browser tests in the web project's property group.

```xml
<DefaultItemExcludes>$(DefaultItemExcludes);tests/**;e2e/**</DefaultItemExcludes>
```

For a custom factory follow [the test project](testing.md#the-test-project). Depot's tests use plain `WebApplicationFactory<Program>`. The check adds [a hosting startup](../../tests/fixtures/existing-app-netjes/testing/DepotHosting.cs) to the test assembly and sets `ASPNETCORE_HOSTINGSTARTUPASSEMBLIES=Depot.Tests` only for that process. Development mode reads page files from disk. A test renderer returns the payload without starting Node and the tests leave generated types alone. The published app checks the real rendering separately.

Outside this repository, run Depot’s xUnit v3 test project from the app folder. The hosting startup applies only to the test process. Depot reads its destination file at startup, including during development.

```bash
Depot__DataFile="$PWD/destination.txt" ASPNETCORE_HOSTINGSTARTUPASSEMBLIES=Depot.Tests dotnet run --project tests/Depot.Tests -c Release
```

Set `Depot__DataFile="$PWD/destination.txt"` when starting the development server too.

## When something is missing

- After changing a C# record, `npx netjes info` can warn that `generated/netjes.ts` is older. Run `npx netjes generate --check` to see the differing line and exit code 1. Publish can succeed with stale types. Run `npx netjes generate`, check again and commit the file.
- A Linux publish without npm on the path reports that `npm run build` exited with code 127. Install Node and npm on the build host. At runtime a missing Node executable stops the entire app with exit code 1, including the old endpoints. The startup error names Node.js and the path. Install Node or set `Netjes__NodeExecutable` to its executable.
- If Node exits after startup, the host restarts it. Register `builder.Services.AddHealthChecks().AddNetjes();` and map a [health endpoint](deployment.md#health-checks). It returns 503 during the gap. Depot still answers the API and tracking requests. With the default client fallback a signed-in visitor gets a 200 document for the account page. Once health returns 200, the server renders it again with the same cookie.

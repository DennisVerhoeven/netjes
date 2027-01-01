# Data and actions

A page's data comes from C#: page loaders, layout loaders, shared props and JSON endpoints. Its changes go through C# server actions. Their types become zod schemas and typed references in `generated/netjes.ts`.

## Page loaders

```csharp
app.MapPageLoader("/projects/[id]", async (string id, ClaimsPrincipal user, AppDb db, CancellationToken ct) =>
{
    var project = await db.FindProjectAsync(id, ct);
    if (project is null) return Page.NotFound();
    if (!project.HasMember(user)) return Page.Forbidden();
    return Page.Props(new ProjectProps(project.Name, project.Tasks))
        .WithQuery(["projects", id, "stats"], await db.StatsAsync(id, ct))
        .WithMetadata(new PageMetadata { Title = project.Name });
});
```

A loader binds like a minimal API: route values by name, services, `ClaimsPrincipal`, `HttpContext`, `CancellationToken` and `[FromQuery]`. Repeated query values bind to an array (`int[] ids`).

A loader reads no request body: posted data belongs in a page action or server action. A complex type that is not a registered service needs `[AsParameters]` or a static `BindAsync`. These stop the app at startup, naming the parameter and why:

- A loader or action parameter that minimal APIs cannot bind.
- A loader parameter that reads the body: `[FromBody]`, `[FromForm]` or `IFormFile`.
- `List<int>` or `IEnumerable<int>` for repeated query values. Minimal APIs would bind `IEnumerable<int>` from services.
- In a page loader, a type that adds accepts metadata (`IAcceptsMetadata`) for itself.

A page loader takes no `.Accepts<T>()` either: routing would match the page only for requests with that Content-Type, so navigations would get the not-found page.

Results:

- `Page.Props(record)` names the props type for `pages['/projects/[id]']`.
- `Page.NotFound()`, `Page.Forbidden()` and `Page.Unauthorized()` render the nearest boundary.
- `Page.Redirect(url)` redirects. `Page.LocalRedirect(returnUrl)` does so for URLs from the request. The client router follows both.
- A redirect to a URL no page answers (a signed file URL, an endpoint) makes the browser load it once as a document, so a page action's download form needs no `reloadDocument`.
- `.WithStatus(422)` changes the status.

A loader returns a `RouteHandlerBuilder`, so `.RequireAuthorization()`, `.CachePage(...)` and filters apply. A page's loader runs before its layouts' loaders, so a page under a layout that checks access checks it too.

### Links to pages

A link to one of the app's pages is an `Href` in the props record: `public sealed record NavLink(Href Href, string Label)`, built as `new Href($"/projects/{Uri.EscapeDataString(id)}")`.

- Encode each value. The URL is root-relative, without the base path, in the page file's spelling: `/About` fails for `app/about/page.tsx`, because the props parse compares literal segments with their case.
- `Href` is generated as the `Href` schema. The props parse checks it against the pages. The component passes it to `<Link href>` as is.
- `new Href(url)` throws `ArgumentException` unless the URL starts with `/` (not `//` or `/\`), `?`, `#`, `http:`, `https:`, `mailto:` or `tel:`. It also throws for a control character anywhere or a space at either end. `Href.TryCreate` returns false instead.
- C# checks only that shape. A root-relative `Href` that no page serves fails the whole props parse, and the page shows its error boundary. The server answers 500 only when no Suspense boundary (such as `loading.tsx`) sits above the parsing component. Otherwise it sends that boundary's fallback with the loader's status.
- A link to an endpoint or a file, such as `/llms.txt`, stays a `string` rendered with `useHref`. So does a link from a CMS, checked with `isHref` where it renders.
- No query or route value binds to an `Href`. A `returnUrl` stays a `string` for `Page.LocalRedirect`. A `[FromForm]` input takes a `string`, because form binding reads no `Href` from the field of its name.
- `LinkGenerator`'s `HttpContext` overloads add the base path, so pass `pathBase: PathString.Empty`.

## Layout loaders

`app.MapLayoutLoader("/projects/[id]", ...)` loads the data of `app/.../projects/[id]/layout.tsx`. Map it by URL or by folder (`app/(shop)`). The layout reads the data with `defineLayout(layouts['app/(app)/projects/[id]'], function Layout({ project, children }) { ... })`.

Conventions such as `.RequireAuthorization()` apply to every page below it. `NotFound` and `Forbidden` render the nearest boundary above the layout.

- It binds the route values of its own URL (`id` here, never a deeper `taskId`), the query string and services. A `[FromRoute]` that names a deeper value stops the app at startup.
- Nothing binds from a body. A complex type must be a service, use `[AsParameters]` or bind itself. `[FromBody]`, `[FromForm]` or a file stops the app at startup.
- On client navigations within the section it is skipped while its route values, user and roles are unchanged. Checks that must run on every request belong in conventions or page loaders. A layout loader must not depend on the query string or cookies.

## Shared props

`options.UseSharedProps(http => ValueTask.FromResult(new SiteProps(...)))` in `AddNetjes` gives every page and layout the same props, read with `useSharedProps(sharedProps)`. The usual content is the signed-in user, from `http.User`. The browser receives them.

## Server actions

```csharp
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc; // [FromForm]: not in the implicit usings

public sealed record Renamed(string Name);

public sealed record RenameInput
{
    [Required] public string Id { get; init; } = "";
    [Required(ErrorMessage = "Give it a name."), StringLength(100)] public string Name { get; init; } = "";
}

app.MapAction("projects.rename", async ([FromForm] RenameInput input, AppDb db, CancellationToken ct) =>
    await db.TryRenameAsync(input.Id, input.Name, ct)
        ? ServerAction.Ok(new Renamed(input.Name)).RevalidatePath($"/projects/{input.Id}")
        : ServerAction.Invalid("name", "That name is taken."));
```

```tsx
const [state, formAction, pending] = useAction(serverActions['projects.rename']);
const nameError = state?.ok === false ? state.errors.name?.[0] : undefined;

<Form action={formAction}>
  <input type="hidden" name="id" value={id} />
  <input name="name" defaultValue={state?.ok === false ? String(state.values?.name ?? '') : name} aria-invalid={nameError ? true : undefined} />
  {nameError && <p>{nameError}</p>}
  <button disabled={pending}>Rename</button>
</Form>
```

Results: `ServerAction.Ok(result)` or `Ok()`, `Invalid(field, message)` or `Invalid(errors)` (422), `Redirect(url)`, `Forbidden()` and `NotFound()`.

Chain these on a result:

- `.Revalidate(tags)` and `.RevalidatePath(paths)` evict output-cached pages and refresh the page.
- `.Refresh()`.
- `.Invalidate(queryKey)` and `.WithQuery(queryKey, data)`: update TanStack Query on the client.

### Inputs

- A `[FromForm]` input makes the form work without JavaScript. A success redirects back. A failure renders the page again with the errors and typed values.
- An input without `[FromForm]` binds JSON. `await serverActions['posts.like']({ slug })` resolves to `{ ok: true, result }` or `{ ok: false, errors }`.
- A server failure throws a `ServerActionError` to the nearest error boundary. It has `status`, and `withheld` when the server sent no message (a 5xx with error details off).
- For optimistic UI, call React's `useOptimistic` setter from `onSubmit`: `useAction(action, { onSubmit(formData) { setOptimistic(...) } })`.

- A `[FromForm]` input is never `null`, unless declared nullable. A post with none of its fields, such as a form of unchecked checkboxes, gets an empty input, checked like any other.
- Give form inputs `init` properties, not constructor parameters. A field the post leaves out (an unchecked checkbox, an empty list) keeps its default. For a positional record, form binding refuses such a post (400).
- A form input, and each type its properties and lists hold, needs exactly one public constructor. Form binding never builds a type with several or none, an abstract class or an interface, so such a type stops the app at startup.
- Bind a checkbox group or a list as a property of the input type: `public string[] Tags { get; init; } = [];`. A top-level `[FromForm]` list or dictionary reads fields named `[0]` or `[key]`, not its own name, and is `null` when none is posted.

### Validation

- DataAnnotations (`[Required]`, `[StringLength]`, `[Range]`, `[EmailAddress]`) and `IValidatableObject` on an action's input are checked before the action runs. A polymorphic JSON input is checked as the `[JsonDerivedType]` the call sends.
- Failures come back as field errors (422, `state.errors`), also without JavaScript, and the action is not called.
- No setup is needed. `builder.Services.AddValidation()` serves other minimal API endpoints, not `MapAction` or `MapPageAction`.
- An attribute that cannot be read, such as a `[Display]` whose resource type has no such name, stops the app at startup, also on a derived type that a JSON input lists with `[JsonDerivedType]`.

### Security and naming

- Every action needs `app.UseAntiforgery()` after authentication, and checks the origin. `<Form>` and `serverActions` send the token.
- `MapAction` bodies are limited to 1 MB (`ActionBodySizeLimit`). An upload action sets `[RequestSizeLimit(bytes)]`. Page actions keep the server's limit.
- Name actions `feature.verb`. Names ignore case. A second `MapAction` of a name, in the app or a page package, stops the app at startup.
- Every action answers at `/_netjes/actions/{name}`, so `MapAction` in a prefixed `MapGroup` throws. Map it on the app, or on `MapGroup("")` for shared conventions.
- Authorize inside the action or with `.RequireAuthorization()`, as for any endpoint.

### Page actions

`app.MapPageAction("/guestbook", ...)` takes a POST to the page's own URL from `<Form method="post">`, with fields typed in `forms['/guestbook']`.

- DataAnnotations and `IValidatableObject` on the input are checked as for `MapAction`. On a failure the delegate does not run and the page renders again from its loader (422).
- `const failed = usePageActionState()` gives `failed.errors` and `failed.values`, and null otherwise.
- Checks that need data stay in the delegate. Return `Page.Props(...)` with your errors, the typed values and `.WithStatus(422)`, or `Page.Redirect(...)` after a change.

### Rate limits

A rate limit goes on the action: `.RequireRateLimiting("sign-in")`, with `app.UseRateLimiter()` after `app.UseNetjes()`. Reject with `limiter.OnRejected = (context, _) => Page.TooManyRequests(context, "Too many attempts.")`.

- A refused page action renders its page again with 429. `usePageActionState()` gives `failed.status === 429`, the message in `failed.errors['']` and the declared fields' values (never a password).
- A server action's form without JavaScript gets the same through `useAction`. A script's call throws `ServerActionError` (429).
- Without `OnRejected`, a refused post gets the error page.

### Cookies

An action or post that sets or deletes a cookie (signing in or out) has three effects, in every tab of the app in that browser. The client router forgets the pages it keeps for back and forward, reloads the page on screen and clears the query cache. The action needs no code for this. A proxy must pass `X-Netjes-Cookies`.

A cookie that changes nothing another page shows, such as a cart's, goes in `options.NoReloadCookies = ["cart"]`.

- A name ending in `*` is a prefix, for a name per store: `".app.cart.*"`. A `*` anywhere else stops the app at startup.
- An action that writes only these cookies reloads nothing. Return what changed or call `.Refresh()`.
- A cookie authentication scheme's cookie always reloads, listed or not.

## Page packages

A mounted page package maps its own loaders, layout loaders, actions and endpoints through its mount and types them in its own generated file.

- The app's `generated/netjes.ts` routes the package's pages (`route('/help/contact')`) and holds only what the app maps itself. Run `npx netjes generate` after updating a package.
- The app's `MapPageLoader`, `MapPageAction` and `MapLayoutLoader` refuse a package's page or layout, naming the mount.
- A page the app replaces with `.Override` renders with the package's loader, so it reads its props from the package's file: `definePage(pages['/contact'], ...)` with `pages` from `'@acme/help-center/generated'`. The app's own pages under the prefix keep the app's loaders.
- Writing a package: map a minimal API endpoint with `mount.GroupFor("/people").MapGet("/people/export", ...)`, so it follows its pages when an app puts them at a second prefix.
- Schemas that both sides read by key, such as an export a package adds with `AddTypeScriptExport`, are in both files. With `appOnly: true` an export is in the app's file alone.

## JSON endpoints and TanStack Query

```csharp
app.MapGet("/api/projects/{slug}/stats", async Task<Results<Ok<ProjectStats>, NotFound>> (string slug, AppDb db) => ...)
    .RequireAuthorization();
```

```ts
async function fetchStats(url: string) {
  const response = await fetch(url);
  if (!response.ok) throw new Error(`Stats request failed with ${response.status}`);
  return api['GET /api/projects/{slug}/stats'].response.parse(await response.json());
}
const url = useHref(endpointUrl('GET /api/projects/{slug}/stats', { slug }));
const stats = useQuery({ queryKey: ['projects', slug, 'stats'], queryFn: () => fetchStats(url) });
```

Typed results (`TypedResults`, `Results<...>`) give the endpoint its `api` schemas, keyed by method and route template. `endpointUrl(key, params, search)` builds the URL of an app endpoint that is not a page, by the same key:

- A JSON endpoint has a key per method except `HEAD`.
- Any other endpoint has a key for `GET`, if it answers `GET`, and one for `POST`, if it accepts a posted form. So `<Form method="post" action={endpointUrl('POST /users/{id}/export', { id })}>` posts to a download.
- The route values and the query values the handler binds are typed from C#, an enum with its C# names and values. `search` adds other query values.
- The result is a `string` with no base path. `useHref` adds it, for a `fetch` or `<a href={useHref(endpointUrl(...))}>`. `<Link href>` rejects it, because an endpoint is not a page.

Seed the same query key from the loader with `.WithQuery(key, data)` and the query renders on the server without a fetch. Define the key once on each side. Seeded data is fresh for the default `staleTime` (one minute).

`MapGet` answers `GET` only. A `HEAD` to its URL goes to whatever else matches it, often the not-found page. For an endpoint that crawlers, link checkers or monitors probe, map `app.MapMethods(pattern, [HttpMethods.Get, HttpMethods.Head], handler)`. Its `api` key stays `GET` and the route. Pages, `/sitemap.xml`, `/robots.txt`, `/_netjes/image` and the locale redirect already answer `HEAD`.

## More

[Data loading](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/data-loading.md), [Actions and forms](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/actions-and-forms.md) and [Page packages](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/page-packages.md) in the guides.

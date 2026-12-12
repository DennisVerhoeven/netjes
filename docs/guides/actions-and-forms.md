# Actions and forms

A page changes data through server actions and page actions. A server action is a C# endpoint that React calls through a typed reference, not a `'use server'` function ([ADR 0011](../decisions/0011-server-actions-as-csharp-endpoints.md)). A page action takes a form post at the page's own URL. Both work without JavaScript.

This guide also covers validation, failed posts, the checks every post passes, revalidation, signing in and out, and uploads and downloads.

## A server action

`MapAction` maps a server action from a name and a minimal API delegate. It answers `POST /_netjes/actions/{name}`:

```csharp
// Features/Home/HomePage.cs
using Microsoft.AspNetCore.Mvc; // FromFormAttribute

public sealed record GreetInput
{
    public string? Name { get; init; }
}

public sealed record Greeting(string Text);

app.MapAction("home.greet", ([FromForm] GreetInput input) =>
    string.IsNullOrWhiteSpace(input.Name)
        ? ServerAction.Invalid("name", "Tell us your name.")
        : ServerAction.Ok(new Greeting($"Hello, {input.Name.Trim()}!")));
```

`[FromForm]`, `[FromQuery]`, `[FromRoute]`, `[FromHeader]` and `[FromServices]` live in `Microsoft.AspNetCore.Mvc`, which implicit usings do not include. Add `using Microsoft.AspNetCore.Mvc;` to the file. `[AsParameters]` lives in `Microsoft.AspNetCore.Http`, which implicit usings cover. The samples below leave the `using` out.

```tsx
// components/HelloForm.tsx
import { Form, useAction } from 'netjes';
import { serverActions } from '../generated/netjes.ts';

export function HelloForm() {
  const [state, formAction, pending] = useAction(serverActions['home.greet']);
  const error = state?.ok === false ? state.errors['name']?.[0] : undefined;
  return (
    <Form action={formAction}>
      <input name="name" defaultValue={state?.ok === false ? String(state.values?.['name'] ?? '') : ''} aria-invalid={error ? true : undefined} />
      {error && <p>{error}</p>}
      <button type="submit" disabled={pending}>{pending ? 'Saying hello…' : 'Say hello'}</button>
      {state?.ok && <p role="status">{state.result.text}</p>}
    </Form>
  );
}
```

`netjes new` writes this form. With JavaScript it calls the action with `fetch` and shows the result in place. Without JavaScript the browser posts the form and the page returns with the error or the result ([Forms without JavaScript](#forms-without-javascript)).

- A name is unique and made of letters, digits, `.`, `-` and `_`, as in `feature.verb`. Any other name makes `MapAction` throw at startup.
- Names are compared ignoring case, because routing matches the URL in any case. `posts.create` and `Posts.Create` are one name, and the error names who mapped each.
- Every action answers at `/_netjes/actions/{name}`, the one URL the client posts to. `MapAction` in a route group with a prefix, such as `app.MapGroup("/api")`, throws at startup. Map actions on the app, or on a group without a prefix (`app.MapGroup("")`) to give a set of actions the same conventions.
- A [page package](page-packages.md) maps its actions through its mount, at the same URLs and with the mount's conventions. Its actions share one namespace with the app's and every other package's, so start a package's names with its own (`help.vote`). A name the app maps again, in any case, stops the app and names the package and the app. A package's actions are typed in the package's own generated file, not in the app's.
- The delegate binds like any minimal API handler. A `[FromForm]` parameter binds form fields, which a `<Form>` posts, also without JavaScript. A parameter without it binds a JSON body, for calls from code. Services, `ClaimsPrincipal`, `HttpContext` and `CancellationToken` bind as usual.
- A delegate that minimal APIs cannot bind stops the app at startup with an `InvalidOperationException`. It names the action and gives minimal APIs' reason. Two inferred bodies, or `[FromForm]` fields next to a JSON body, are examples.
- `MapAction` returns a `RouteHandlerBuilder`. `.RequireAuthorization()`, `.RequireRateLimiting(...)` and filters work as on any endpoint ([Rate limits](#rate-limits)). Check inside the action what the user may do, as in any endpoint that changes data.
- Under `npm run dev`, `dotnet watch` applies a change inside an action to the running app. A new `MapAction` takes effect after a restart (Ctrl+R), and until then a post to it answers 405. `generated/netjes.ts` gains its reference on that start or with `npx netjes generate`.

### Results

| Result | What the client gets |
|---|---|
| `ServerAction.Ok(result)` | Success with a result: `{ ok: true, result }`. Returns `ServerActionResult<T>`, which types the result in the generated reference. |
| `ServerAction.Ok()` | Success without a result. |
| `ServerAction.Invalid(field, message)`, `ServerAction.Invalid(errors)` | Status 422 with the errors per field: `{ ok: false, status: 422, errors }`. |
| `ServerAction.Redirect(url)` | Success, then the client navigates to `url`. A relative or http(s) URL passes, checked as `Page.Redirect` checks it. |
| `ServerAction.Forbidden()`, `ServerAction.NotFound()` | 403 or 404. A call from React throws `ServerActionError` to the nearest error boundary, with the reason phrase (`Forbidden`, `Not Found`) as its message. A post without JavaScript gets the error page. |

Field names in `errors` use the app's JSON naming policy, so `Title` comes back as `title`, matching the field and the zod schema. Chain these methods on any result:

| Method | What it does |
|---|---|
| `.Revalidate(tags)` | Evict output-cached pages with these tags, then refresh the client's page. |
| `.RevalidatePath(paths)` | Evict the output-cached pages at these paths, then refresh the client's page. |
| `.Refresh()` | Refresh the client's page: every loader runs again. |
| `.Invalidate(queryKeys)` | Invalidate these TanStack Query keys, and those they prefix, so they are fetched again. |
| `.WithQuery(key, data)` | Set a TanStack Query entry on the client, without a fetch. |

```csharp
return ServerAction.Ok(new CreatedTask(number))
    .RevalidatePath($"/projects/{access.Slug}")
    .Invalidate(ProjectLayout.StatsKey(access.Slug));
```

## Calling an action from React

The generated `serverActions` map holds a typed reference to every `MapAction`.

- Its input is what the action reads. That is `FormData` for a `[FromForm]` action, the JSON input type otherwise (nullable and defaulted properties optional, computed ones left out), and `void` for an action that binds only services.
- Its result is the type given to `ServerAction.Ok(result)`, or `void` for an action that returns the untyped `ServerActionResult`.

```ts
export const serverActions = {
  "auth.logout": serverAction<void, void>("auth.logout"),
  "posts.like": serverAction<z.input<typeof LikeInput>, LikesResponse>("posts.like", { result: LikesResponse }),
  "tasks.create": serverAction<FormData, CreatedTask>("tasks.create", { result: CreatedTask }),
} as const;
```

Call a reference with an object, sent as JSON, or with `FormData`, sent as a form post. It resolves to an `ActionState`, `{ ok: true, result }` or, after a 422, `{ ok: false, status, errors, values }`. Any other failure (403, 404, 413, 500, a refused token) throws a `ServerActionError` with the `status`.

`withheld` is true when the server sent no message, for example for an exception in the action while error details are off. The message is then Netjes's own: `Server action <name> failed with status 500`. An error page can render the message only when `!error.withheld` ([`ServerActionError`](../reference/react-api.md#serveractionerror)).

The Blog's like button calls its action from a click, with an optimistic count:

```tsx
const likePost = serverActions['posts.like'];

const [pending, startTransition] = useTransition();
const [count, addLike] = useOptimistic(likes.data?.likes, (current) => (current ?? 0) + 1);

<button type="button" onClick={() => startTransition(async () => {
  addLike(undefined);
  await likePost({ slug });
})}>
  {count} likes
</button>
```

`serverAction<TInput, TResult>(name, { result })` from `netjes` writes such a reference by hand, with a schema to parse the result. An action that answers `ServerAction.Redirect(...)` resolves with no result even when its type promises one, because the router has moved on by then.

### Calls as the page starts

In the browser a call goes through the client router. The router adds the antiforgery token and the URL to return to, and acts on the answer. It registers in an effect that React runs after the page's own effects, so a call can arrive first: a form submitted while the page hydrates, or a call from a component's `useEffect` or `useLayoutEffect` as it mounts. Such a call waits up to 10 seconds for the router, then goes out as usual.

Links, `router.push`, `router.refresh()` and page action forms reach the router directly and need no wait.

A call with no router on its way fails at once. The error says the action "was called before the page was ready". This happens on the server, where no router registers, and in a component test without `createTestApp`'s `Wrapper` ([Testing](testing.md#answering-server-actions)). The call fails with the same error when the router has not registered within the 10 seconds, because React threw its render away.

### `useAction` and `<Form>`

[`useAction(action, options)`](../reference/react-api.md#useaction) wraps React's `useActionState` and returns `[state, formAction, isPending]`. Pass `formAction` to `<Form action>`:

- React runs the action, so `useFormStatus()` works in the form's buttons.
- On the server the form renders as a real post to the action, with the antiforgery token and the page's URL to return to. The same form works without JavaScript.
- After a failed post without JavaScript, `state` starts as that failure.
- `options.initialState` sets the state before the first submission. The default is `null`.
- `options.onSubmit(formData)` runs inside the action's transition, before the call. Put `useOptimistic` updates here: React keeps them until the action and the refresh after it have finished.

```tsx
const [shown, addPending] = useOptimistic<ShownProject[], ShownProject>(projects, (current, next) => [...current, next]);
const [state, formAction] = useAction(serverActions['projects.create'], {
  onSubmit: (data) => addPending({ slug: String(data.get('slug') ?? ''), name: String(data.get('name') ?? ''), pending: true }),
});
```

React resets a form after its action runs. To keep what the user typed after a failure, give each field `defaultValue={state.values.name}`. A failed state carries the submitted values of the fields the action declares, with or without JavaScript ([What a failed post hands back](#what-a-failed-post-hands-back)).

## Validation

`MapAction` and `MapPageAction` check the DataAnnotations of their inputs before the action runs. No setup is needed. A server action answers with the errors as `ServerAction.Invalid`, also without JavaScript. A page action renders its page again with them ([Validation in page actions](#validation-in-page-actions)).

```csharp
public sealed record CreateTaskInput
{
    [Required] public string ProjectSlug { get; init; } = "";

    [Required(ErrorMessage = "Give the task a title."), StringLength(200)]
    public string Title { get; init; } = "";

    public string? Priority { get; init; }
}

app.MapAction("tasks.create", async ([FromForm] CreateTaskInput input, ...) => ...);
```

- Attributes count on properties and on a record's constructor parameters (`record SignUpInput([Required, EmailAddress] string Email, ...)`).
- An input that implements `IValidatableObject` is validated once its attributes pass. Its errors without a member name are keyed `""`.
- A JSON input whose type lists derived types with `[JsonDerivedType]` is checked by the attributes of the type the call sends. This holds when the declared type is abstract or has none.
- When there are errors, the action does not run.
- `builder.Services.AddValidation()` is not needed for this. It is for the app's other minimal API endpoints, which keep their 400 problem details.
- A rule that needs data, such as a name that is taken, goes in the action: `return ServerAction.Invalid("email", "There is already an account with this email.")`.
- `MapAction` and `MapPageAction` read the attributes as they map the action. An attribute that cannot be read stops the app at startup and names the action, the parameter and the property. Examples are a `[Display]` whose resource type has no property of that name, and a validation attribute whose constructor throws. The same holds for such an attribute on a derived type that a JSON input lists with `[JsonDerivedType]`.
- A `[FromForm]` input is never `null`. A post that carries none of its fields, such as a form whose only fields are unchecked checkboxes, makes form binding build no object. The action then gets an empty input, as if each field were missing. Its `[Required]` members come back as field errors, and an input that passes reaches the action. Declare the parameter nullable (`[FromForm] NoteInput? input`) to get `null` instead ([ADR 0017](../decisions/0017-a-form-input-without-fields-is-empty-not-null.md)).

Give a form input `init` properties, not constructor parameters. Form binding builds a positional record only from a post that has every one of the constructor's fields. It refuses any other post with 400 before the action runs. The user gets the error page, or the call with JavaScript throws a `ServerActionError`. A browser leaves an unchecked checkbox out of the post, and a list with nothing checked or chosen. A positional record with a `bool` or a list therefore refuses a valid post.

With `init` properties a missing field keeps its default (`false` for a checkbox), and `[Required]` names the fields that must be there. A positional record works for text fields only, which a browser posts even when they are empty. Bind a checkbox next to it as a parameter of its own:

```csharp
([FromForm] SignInInput input, [FromForm] string? returnUrl, [FromForm] bool? stay, ...)
```

Netjes warns at startup about a positional form input whose constructor takes a `bool` or a list ([Route warnings](routing.md#a-form-input-that-refuses-a-post-without-a-checkbox)).

Form binding builds a form input only through its one public constructor. From a type with several public constructors or none, or from an abstract class or an interface, it builds nothing. The action would get an empty input or `null`. `MapAction` and `MapPageAction` stop the app at startup for such a type and name the action and the type. Give it one public constructor (a parameterless one with `init` properties, or a positional record's), or use a concrete type.

The same rule covers the types of the properties form binding fills (public getter and setter, not marked `[IgnoreDataMember]`) and the items of its lists. A type that form binding reads from one field may have any constructors: one with a `TryParse` method, or one that implements `IParsable<T>`, such as a strongly-typed id.

A checkbox group, several fields with one name, binds to a `string[]` property of the input type. It binds repeated fields (`Tags=a&Tags=b`) and indexed ones (`Tags[0]=a`) alike, and stays empty when nothing is checked:

```csharp
public sealed record TagInput { public string[] Tags { get; init; } = []; }

app.MapAction("posts.tag", ([FromForm] TagInput input) => ...);
```

A top-level `[FromForm] string[] tags` parameter does not work. ASP.NET Core's minimal APIs refuse it ("TryParse method found on string with incorrect format"), so Netjes stops the app at startup and names the action and that reason. Bind the list as a property of an input type, as above.

Other top-level lists bind in ways a form rarely fits:

- An array of numbers, dates or other values with a `TryParse` method (`[FromForm] int[] ids`) binds from repeated fields of its name (`ids=1&ids=2`). It is empty when none is posted.
- A list or dictionary of any other kind (`[FromForm] List<string> tags`, `[FromForm] List<LineInput> lines`, `[FromForm] Dictionary<string, string> notes`) binds from fields named by index or key alone: `[0]=a`, `[0].product=…`, `[gift]=…`. The parameter's name is not part of them, whatever `[FromForm(Name = ...)]` says. A checkbox group named `tags` never reaches it. The parameter is `null` when no such field is posted.
- Netjes leaves that `null`, unlike an input object without any of its fields ([ADR 0017](../decisions/0017-a-form-input-without-fields-is-empty-not-null.md)). An empty list would also stand for checked boxes posted under the parameter's name, which form binding drops.

Both work as properties of an input type. There fields carry the property's name, and a list keeps its default (`= []`) when nothing is posted.

## Forms without JavaScript

Every `<Form action={formAction}>` is also a plain HTML form. Without JavaScript, or before the page's JavaScript has run, the browser posts it to `/_netjes/actions/{name}` with the antiforgery token and a hidden `__netjes_return` field holding the page's URL. The answer depends on the result:

- **Success:** a 303 back to the page, or to the action's `ServerAction.Redirect` target.
- **`Invalid`:** the page is rendered again in the same request, status 422, with the errors and the declared fields' values. `useAction` starts with that state. The response goes out `Cache-Control: no-store`, since it holds what was typed.
- **`Forbidden`, `NotFound` and errors:** the error page with that status.

The page rendered for a failure runs the pipeline again from `UseNetjes`'s routing, as a GET of the return URL. Middleware registered before `app.UseNetjes()` does not run for it. Guard pages with endpoint authorization, not with a middleware in front.

The return URL must be a page of the app. If it routes anywhere else, such as a static file or an API, the home page renders instead. Where `/` is no page either, the error page renders with 422.

After an `Invalid` result, the address bar of a browser without JavaScript shows the action's URL (`/_netjes/actions/home.greet`) while the page is the one the form is on. Reloading asks to post the form again. Opening that URL with a GET is a 404, since an action answers only `POST`. Every plain form post behaves this way. A [page action](#page-actions) posts to the page's own URL, so the address bar keeps showing the page.

Test forms with JavaScript turned off: `test.use({ javaScriptEnabled: false })` in Playwright ([Testing](testing.md)).

## What a failed post hands back

A failure hands back what was typed only for the fields the action declares:

- its `[FromForm]` parameters, by name;
- the fields form binding reads into a `[FromForm]` type, by their C# or JSON names, nested and indexed ones included (`address.street`, `tags[0]`, `lines[0].product`, `notes[gift]`);
- the `[FromForm]` members of an `[AsParameters]` type.

It never hands back files, the antiforgery token, Netjes's own `__netjes_` fields, or a field whose name marks it as private. An action that reads the form itself (`IFormCollection`, `HttpRequest`) declares nothing, so it hands back nothing.

Without JavaScript the values are written into the page. A value over 16 KB comes back empty, and the values stop at 64 KB in all, field names included. With JavaScript the browser keeps the submitted values itself. The server names the fields it may hand back, up to 64 KB of names.

`NetjesOptions.PrivateFormFields` lists the words that mark a field as private. Names are compared ignoring case. The defaults are `password`, `passwd`, `pwd`, `pass`, `pw`, `passcode`, `passphrase`, `secret`, `token`, `apikey`, `privatekey`, `credential`, `pin`, `otp`, `totp`, `mfa`, `recovery`, `cvc`, `cvv`, `csc`, `cc`, `card`, `iban`, `ssn` and `bsn`. A word matches by its length:

- A word of five letters or more matches anywhere in the name, with `_`, `-` and `.` ignored: `newPassword`, `password2`, `api_key`, `recoveryEmail`.
- A word written with those separators matches the same way: `auth-code` also hides `authCode`.
- A shorter word matches as a word of the name, or at the start or end of one: `PINCode`, `card_number`, `cardnumber`, `newpwd`, and also `passengerName` and `compass`, but not `spinner`. `cc` and `csc` cover the browser's autocomplete names (`cc-number`, `cc-csc`).

A field hidden by mistake costs the user a retype. Replace the defaults in code:

```csharp
options.PrivateFormFields = ["password", "secret", "card"];
```

Configuration (`Netjes:PrivateFormFields`) adds its words to the defaults instead ([Options](../reference/options.md#actions-and-forms)).

## Page actions

A page action takes a form post at the page's own URL. Map it with `MapPageAction` and the page's pattern, next to the page's loader:

```csharp
public sealed record SignForm
{
    public string? Name { get; init; }
    public string? Message { get; init; }
}

public sealed record GuestbookProps(
    IReadOnlyList<GuestbookEntry> Entries,
    IReadOnlyDictionary<string, string>? Errors = null,
    SignForm? Values = null);

app.MapPageLoader("/guestbook", (GuestbookStore store) => Page.Props(new GuestbookProps(store.Recent())));

app.MapPageAction("/guestbook", ([FromForm] SignForm form, GuestbookStore store) =>
{
    var errors = Validate(form);
    if (errors.Count > 0)
    {
        return Page.Props(new GuestbookProps(store.Recent(), errors, form)).WithStatus(StatusCodes.Status422UnprocessableEntity);
    }

    store.Sign(form.Name!.Trim(), form.Message!.Trim());
    return Page.Redirect("/guestbook");
});
```

```tsx
// app/guestbook/page.tsx
export default definePage(pages['/guestbook'], function Guestbook({ entries, errors, values }) {
  const submitting = useNavigation().state === 'submitting';
  return (
    <Form method="post">
      <input name="name" defaultValue={values?.name ?? ''} aria-invalid={errors?.name ? true : undefined} />
      {errors?.name && <p>{errors.name}</p>}
      <textarea name="message" defaultValue={values?.message ?? ''} />
      <button type="submit" disabled={submitting}>Sign the guestbook</button>
    </Form>
  );
});
```

- A `<Form method="post">` without an `action` posts to the current URL. With JavaScript the client router posts it with `fetch` and treats the answer like a navigation. It follows a redirect, or shows the page the action rendered. When the URL stays the same, the answer replaces the current history entry.
- Return `Page.Redirect(...)` after a change (a 303 after a post), or `Page.Props(...)` to render the page again. The action supplies all of the page's props itself. The page's loader does not run for it, but its layouts' loaders do.
- The DataAnnotations of its inputs are checked before the delegate runs, as for a server action. A failure renders the page again with the errors ([Validation in page actions](#validation-in-page-actions)). A check the delegate makes itself, such as one that needs data, returns the page's props with the errors and values, as in the example.
- A `[FromForm]` input is never `null` unless the parameter is declared nullable. A post with none of its fields gets an empty input, checked like any other, as for a server action.
- The delegate binds like a minimal API POST handler: route values, `[FromForm]` fields, services. The app stops at startup, naming the page file and its URL, for a delegate minimal APIs cannot bind. Examples are two inferred bodies, form fields next to a JSON body, and a `[FromRoute]` naming no route value. It also stops for a form input that form binding could never build ([Validation](#validation)).
- The `[FromForm]` type is in the generated `forms` map: `forms['/guestbook']`. An action that takes `IFormCollection` and reads its fields itself is typed there as `z.record(z.string(), z.string())`: the fields by name, as the browser posts them. A field posted twice is one entry, so read the collection in C# when you need every value.
- A page with a page action cannot be exported to static files.

### Validation in page actions

A page action checks its inputs the way a server action does, with or without `AddValidation()`: DataAnnotations first, then `IValidatableObject`. When a check fails, the delegate does not run. Netjes renders the page again from its loader in the same request, with status 422 and `Cache-Control: no-store`. `usePageActionState()` returns the errors and the submitted values of the fields the action declares. See [What a failed post hands back](#what-a-failed-post-hands-back). With JavaScript the client router shows that page in place. Without it the browser shows it, and the address bar keeps the page's URL.

```csharp
public sealed record SignForm
{
    [Required(ErrorMessage = "Tell us who you are."), StringLength(40)]
    public string? Name { get; init; }

    [Required(ErrorMessage = "Leave a message."), StringLength(280)]
    public string? Message { get; init; }
}

app.MapPageAction("/guestbook", ([FromForm] SignForm form, GuestbookStore store) =>
{
    store.Sign(form.Name!.Trim(), form.Message!.Trim());
    return Page.Redirect("/guestbook");
});
```

```tsx
// app/guestbook/page.tsx
export default definePage(pages['/guestbook'], function Guestbook({ entries }) {
  const failed = usePageActionState();
  return (
    <Form method="post">
      <input name="name" defaultValue={String(failed?.values.name ?? '')} aria-invalid={failed?.errors.name ? true : undefined} />
      {failed?.errors.name && <p>{failed.errors.name[0]}</p>}
      <textarea name="message" defaultValue={String(failed?.values.message ?? '')} />
      <button type="submit">Sign the guestbook</button>
    </Form>
  );
});
```

`failed` has the shape of `useAction`'s failure state, `{ ok: false, status: 422, errors, values }`:

- `errors` is keyed with the app's JSON naming policy, as for a server action.
- `values` is keyed by the names the form posted.
- After the rate limiter refuses a post, `failed` is the same failure with status 429. See [Rate limits](#rate-limits).
- It is null on every other render, also after a server action's failure, which `useAction` reads.

An error only the delegate can find, such as a name that is taken, goes in the page's props, as in the [page action example](#page-actions).

## Antiforgery and the origin check

Every server action and page action requires a valid antiforgery token and a same-origin request. `AddNetjes()` registers antiforgery. Put `app.UseAntiforgery()` in the pipeline after `UseNetjes()` and after authentication:

```csharp
app.UseNetjes();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
```

- **The token.** Each page's payload carries a token. `<Form>` and the action references send it, in a hidden field or a header. A page action requires it even when it binds no form fields, such as a delete button. A call refused for its token gets 400 with `X-Netjes-Antiforgery: invalid`, and the client sends that call again once with a fresh token. No other answer is retried, because the action may have run. Output-cached pages carry no token: the client fetches one from `/_netjes/antiforgery` before the first post, so forms on cached pages need JavaScript. See [Caching](caching.md).
- **The origin.** A post gets 403 when its `Sec-Fetch-Site` is `cross-site` or its `Origin` is not the request's host. `NetjesOptions.AllowedActionOrigins` adds origins, such as a public host a proxy rewrites. It helps only for same-site origins, because a cross-site post is always refused. Behind a proxy that rewrites `Host`, call `UseForwardedHeaders()` so the app sees its public host.
- **`.DisableAntiforgery()`** on a page action turns off both checks. Use it for a payment or identity provider that posts a form back from its own site. On a server action it turns off the token check only. The origin check stays.

[Security](security.md) covers these checks in full, with the antiforgery cookie's settings.

## Body limits

A server action accepts a request body of up to 1 MB. `NetjesOptions.ActionBodySizeLimit` sets the limit, like Next.js's `serverActions.bodySizeLimit`. A larger body gets 413. A form post without JavaScript that is sent chunked, without a `Content-Length`, gets 400 instead, because the antiforgery check cannot read its token from the body. Calls from the client send the token in a header, so they get 413 either way.

- The option only lowers the server's limit, never raises it. `null` leaves the server's limit.
- One action gets its own limit, higher or lower, with `[RequestSizeLimit(bytes)]` or `[DisableRequestSizeLimit]` on its delegate or group, or with `.WithMetadata(new RequestSizeLimitAttribute(bytes))`. That limit replaces the server's.

```csharp
app.MapAction("photos.upload", [RequestSizeLimit(20 * 1024 * 1024)] (IFormFile photo, PhotoStore photos) => ...);
```

Page actions keep the server's limit (30 MB with Kestrel).

## Rate limits

Guard an action with ASP.NET Core's rate limiter like any endpoint. Add `.RequireRateLimiting(policy)` to `MapAction` or `MapPageAction`, and call `app.UseRateLimiter()` after `app.UseNetjes()` so the limiter sees the endpoint routing chose. On its own, a refused post gets an empty status (503, or the limiter's `RejectionStatusCode`). Netjes answers that with the error page, so the visitor loses the form. Set `Page.TooManyRequests` as the limiter's `OnRejected` to give the form back instead:

```csharp
builder.Services.AddRateLimiter(limiter =>
{
    limiter.OnRejected = (context, _) => Page.TooManyRequests(context, "Too many attempts. Try again in a minute.");
    limiter.AddFixedWindowLimiter("sign-in", window =>
    {
        window.PermitLimit = 5;
        window.Window = TimeSpan.FromMinutes(1);
    });
});

app.MapPageAction("/sign-in", ([FromForm] SignInForm form, ...) => ...).RequireRateLimiting("sign-in");
```

`Page.TooManyRequests` answers with status 429 and `Cache-Control: no-store`. It adds `Retry-After` when the limiter says when to come back, as a window or a token bucket does. What the caller gets depends on the request:

- **A page action's post** gets its page again from its loader, with and without JavaScript, as after a [failed validation](#validation-in-page-actions). `usePageActionState()` returns `{ ok: false, status: 429, errors, values }`. The message is under `errors['']` (default "Too many requests. Try again later."). `values` holds the submitted values of the fields the action declares, never a password or another private field. See [What a failed post hands back](#what-a-failed-post-hands-back).
- **A server action's form posted without JavaScript** gets the page it was posted from again, in the same way, and `useAction`'s state starts as that failure.
- **A server action called by script**, `useAction`'s form with JavaScript included, gets a failure with status 429 and the message. That throws a `ServerActionError`, and a 429 always sets its `message` to that text. See [`ServerActionError`](../reference/react-api.md#serveractionerror).
- **Any other request**, such as a page's `GET` behind a limit, gets an empty 429. Netjes answers it with the error page, or with a failure for a script's call.

The limiter runs before the action's own checks. Netjes hands a refused post back only if the post passes the origin and antiforgery checks of [Antiforgery and the origin check](#antiforgery-and-the-origin-check). A post that fails them gets the empty 429, and nothing it posted is written into a page.

Build the message from the request, such as its language: `(context, _) => Page.TooManyRequests(context, Texts.TooMany(context.HttpContext))`. A policy of your own (`IRateLimiterPolicy<T>`) returns it from its `OnRejected`, which the limiter calls in place of the global one.

```tsx
// app/sign-in/page.tsx
export default definePage(pages['/sign-in'], function SignIn() {
  const failed = usePageActionState();
  return (
    <Form method="post">
      {failed?.errors['']?.map((message) => <p role="alert" key={message}>{message}</p>)}
      <input name="email" type="email" defaultValue={String(failed?.values.email ?? '')} />
      <input name="password" type="password" />
      <button type="submit">Sign in</button>
    </Form>
  );
});
```

Put the limit on the action, not on the page. The page shown again goes through the limiter as a `GET` of its own, and a limit there refuses it too. Every refused post that is handed back renders its page, loaders included, so a limit that refuses a flood of posts renders a page for each.

## Revalidation

After an action, the client refreshes what changed:

- `.RevalidatePath("/projects/web")` and `.Revalidate("posts")` evict output-cached pages by path or by tag, then refresh the page on screen. `IPageCache` does the same from anywhere else, such as a webhook. See [Caching](caching.md).
- `.Refresh()` refreshes the page on screen without evicting anything.
- `.Invalidate(["projects", slug, "stats"])` makes TanStack Query fetch those queries again. `.WithQuery(key, data)` sets one without a fetch.
- `ServerAction.Redirect(url)` navigates instead.

A refresh runs every loader of the page again, layouts included, in the same history entry, without scrolling. If the user moved to another page while the action ran, the router neither redirects nor refreshes. Every action and form post also drops the pages the router prefetched.

## Signing in and out

An action that signs someone in or out changes what every page shows. Script cannot read `Set-Cookie`, so when a call from the client router sets or deletes a cookie, the response carries `X-Netjes-Cookies: changed`. The router acts on it as soon as it arrives, as [ADR 0014](../decisions/0014-signing-in-or-out-clears-what-back-shows.md) decides:

- It forgets the pages it keeps for back and forward, and its prefetched pages, which showed whoever was signed in before. Back and forward load those pages from the server again.
- Navigations and prefetches on their way went out with the old cookies, so they start over.
- It loads the page on screen from the server once, as Next.js does. The action's redirect or revalidation does this, or else a refresh.
- It clears the built-in `QueryClient`, seeded queries included, then applies the action's own `.WithQuery` entries. A memoized component whose props did not change keeps its last result until it renders or refetches.
- The app's other tabs in the same browser send the same cookies, so the tab that made the call tells them. Each forgets its pages, clears its `QueryClient` and loads the page on screen from the server again. Every tab then shows the same signed-in state. See [ADR 0021](../decisions/0021-signing-in-or-out-reaches-the-other-tabs.md).

A sign-out action only signs out:

```csharp
app.MapAction("auth.logout", async (HttpContext http) =>
{
    await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return ServerAction.Redirect("/");
});
```

The header follows these rules:

- Cookies the action writes count, its own `OnStarting` callbacks included.
- These do not count: the antiforgery cookie, cookies listed in [`NoReloadCookies`](#cookies-that-change-nothing-on-screen), and cookies a middleware wrote before the action ran or as the response starts. Cookie authentication's sliding renewal is one.
- Server actions and page actions are both marked, when the client router made the call. A post without JavaScript is not marked, because the browser loads the next page in full anyway.
- A sign-in that changes no cookie, such as one kept in a server-side session, is not seen. Set or delete a cookie in the action to mark it.
- Only the tab that made the call sees the header. It tells the app's other tabs (those under the same base path) on a `BroadcastChannel`, which every current browser has. In a browser without one, another tab keeps its router's memory and its query cache until it makes such a call itself.
- A proxy in front of the app must pass `X-Netjes-Cookies` and `X-Netjes-Antiforgery` through.

A form post is never sent twice. One still on its way when another call's header arrives shows its own answer, and the router keeps that page for no history entry. The page comes from the server when the user returns to it. Pages also go out with `Cache-Control: no-store, private` by default, so after a full page load the browser's own cache does not show the previous user's pages on Back. See [Caching](caching.md).

### Cookies that change nothing on screen

List the cookies that change nothing another page shows in `NoReloadCookies`. A cart's cookie is one, written by an action at the first add to the cart. By the rules above, it would load the page again in every tab. An action that writes only listed cookies, or them and the antiforgery cookie, counts as one that writes no cookie. The router keeps its pages and the query cache, refreshes nothing unless the action asks, and does not tell the other tabs. See [ADR 0066](../decisions/0066-cookies-the-app-names-change-without-reloading-every-tab.md).

```csharp
builder.Services.AddNetjes(options => options.NoReloadCookies = ["cart"]);

app.MapAction("cart.add", async ([FromForm] AddToCart input, HttpContext http, Carts carts) =>
{
    var cart = await carts.AddAsync(http, input); // writes the "cart" cookie the first time
    return ServerAction.Ok(cart);                 // the page shows the answer; no tab loads again
});
```

- Names are compared with their case, as browsers compare cookie names. A response that also writes a cookie outside the list is marked, as before.
- A name that ends in `*` is a prefix, for cookies whose names hold a value, such as a cart per store. `.app.cart.*` covers `.app.cart.amsterdam` and every other cookie whose name starts with `.app.cart.`. Make the prefix the text only those cookies start with (`.app.cart.`, not `.app.`).
- A `*` goes only at the end, after at least one character. A bare `*`, a `*` elsewhere and an empty name stop the app at startup with an `OptionsValidationException` that names the entry.
- The cookie of every cookie authentication scheme, ASP.NET Core Identity's included, always counts, whether the list names it or a prefix covers it. Its name is matched in any case, so signing in or out always reloads. Netjes knows only cookie authentication's names: keep any other cookie that holds who is signed in out of the list.
- When the page on screen shows what the cookie changed, return it from the action or ask for a refresh with `.Refresh()` or `.Revalidate(...)`.
- In configuration the list is `Netjes:NoReloadCookies` (`Netjes__NoReloadCookies__0=cart` as an environment variable). A list set in the `AddNetjes` delegate replaces it. See [options](../reference/options.md#where-options-come-from).

## `<Form>` in detail

| Prop | What it does |
|---|---|
| `method` | `'get'` (default) or `'post'`. A GET form navigates to its action with the fields as the query string. |
| `action` | Where to submit: a URL (default: the current one, where page actions listen), or a form action function such as `useAction`'s `formAction`. |
| `replace` | For a GET form: replace the history entry instead of adding one. |
| `reloadDocument` | Let the browser submit the form itself, with a full page load. |

The other props are those of a `<form>`, and a `ref` gets the `<form>` element. Without JavaScript every form is a native form. With it, `<Form>` submits with `fetch` and handles the answer:

- A page, or a redirect to one, is shown as a navigation.
- An HTML document that is not a Netjes page is shown as the browser would show it, and is never requested again as a GET.
- A response with `Content-Disposition: attachment` is saved as a download.
- A redirect to a URL of the app that no page answers, such as a file, is loaded by the browser once. See [A post that redirects to a file](#a-post-that-redirects-to-a-file).
- Anything else, or no answer, leaves the page and what was typed as they are. `useNavigation()` reports the failure with `kind: 'submit'` and its status. See [When a navigation fails](routing.md#when-a-navigation-fails).
- A redirect means the post went through. If the page it leads to then fails, the page and what was typed stay too. `useNavigation()` reports a navigation that failed (`kind: 'navigate'`, with that page's location), not the post, so a form that shows its failures does not invite a second post.

A submit button's `formaction`, `formmethod` and `formtarget` are honoured. The browser handles a form or button whose target is not `_self`, and an action on another origin. Under a base path, use `<SubmitButton formAction="/x">` instead of a plain button with `formAction`, so the base path is added with and without JavaScript.

POST forms carry the antiforgery token when the page has one. A form that posts to your own minimal API endpoint validates that token through ASP.NET Core's form binding, as any endpoint that binds a form does.

## Uploads and downloads

Bind uploaded files as `IFormFile` (or `IFormFileCollection`) in a page action or a server action. Give an action that takes large files its own size limit, as in [Body limits](#body-limits). Files are never handed back after a failure.

For an upload that must also work without JavaScript, post the form to a page action with `encType="multipart/form-data"`. With JavaScript, `<Form>` sends it as multipart too:

```tsx
<Form method="post" encType="multipart/form-data">
  <input type="file" name="photo" accept="image/*" />
  <button type="submit">Upload</button>
</Form>
```

```csharp
app.MapPageAction("/photos", async (IFormFile photo, PhotoStore photos, CancellationToken cancellationToken) =>
{
    await photos.SaveAsync(photo, cancellationToken);
    return Page.Redirect("/photos");
});
```

A server action called with `FormData` that holds a file sends it as multipart as well, so `useAction` uploads with JavaScript. Without JavaScript the browser sends files only from a form with `encType="multipart/form-data"`, and React warns about an `encType` on a form whose action is a function. That is why a page action is the way to upload when it must work either way.

A form post that answers with a file (`Content-Disposition: attachment`) is downloaded, but the client router reads the whole file into memory first. For a large file, pick one of these:

- Give the form `reloadDocument`, so the browser streams the file to disk.
- Have the post redirect to the file's URL, as in [A post that redirects to a file](#a-post-that-redirects-to-a-file).
- Link to a GET endpoint with a plain `<a download href={useHref(endpointUrl('GET /export.csv'))}>`. The browser downloads it itself. See [Endpoint URLs](data-loading.md#endpoint-urls).

### A form that downloads

A page action answers with a page or a redirect. A form that downloads, such as a person's data as a file, posts to a minimal API endpoint of its own. The endpoint binds a form field, so that ASP.NET Core checks the antiforgery token, and answers the file:

```csharp
app.MapPost("/users/{id}/export", (string id, [FromForm] string? intent) =>
    Results.File(ExportOf(id), "application/json", $"user-{id}.json"))
    .RequireAuthorization();
```

A minimal API refuses a form post with no body, so the form always posts a field, here `intent`. After `netjes generate`, the endpoint has a key in `endpointUrl()`, by method and route as written, and the form posts to its typed URL:

```tsx
import { Form } from 'netjes';
import { endpointUrl } from '../generated/netjes.ts';

<Form method="post" action={endpointUrl('POST /users/{id}/export', { id })}>
  <input type="hidden" name="intent" value="export" />
  <button type="submit">Download</button>
</Form>
```

`<Form>` puts the base path in front and adds the token, and the browser saves the attachment. Only a `POST` endpoint that accepts a form has a key. One that reads no form, such as a webhook, has none. See [Endpoint URLs](data-loading.md#endpoint-urls).

A page package's own `Form` takes only its pages' routes. A page of a package posts to an endpoint with the core `Form` and the package's `useHref`, which puts the mount and the base path in front:

```tsx
<Form method="post" action={useHref(endpointUrl('POST /users/{id}/export', { id }))}>
```

Import `Form` from `'netjes'`, and `useHref` and `endpointUrl` from the package's generated file. The core `Form` does not add the base path a second time.

### A post that redirects to a file

A page action can answer a form with a redirect to the file's own URL, such as a signed link that expires or counts its uses:

```csharp
app.MapPageAction("/files", ([FromForm] Guid id, FileStore files) => Page.Redirect(files.SignedUrl(id)));
```

```tsx
<Form method="post">
  <input type="hidden" name="id" value={file.id} />
  <button type="submit">Download</button>
</Form>
```

Without JavaScript the browser follows the redirect. With JavaScript, the client router requests the URL it was sent to as a redirect's target (`X-Netjes-Redirected`). No page answers that URL, so the server tells the router to load it as a document, without running its endpoint, and the browser loads it once. A file sent as an attachment (`Content-Disposition: attachment`) is streamed to disk while the page stays on screen. The form needs no `reloadDocument`. The same goes for a server action that redirects to such a URL. See [When the router hands over to the browser](routing.md#when-the-router-hands-over-to-the-browser).

using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Primitives;
using Netjes.Routing;

namespace Netjes.Rendering;

/// <summary>
/// The server's side of pages a service worker may keep (<c>AvailableOffline()</c>, ADR 0075): which page responses it may
/// store (<see cref="NetjesHeaders.Offline"/>) and whose they are (<see cref="NetjesHeaders.OfflineScope"/>).
/// </summary>
internal sealed class OfflinePages(EndpointDataSource endpoints, IHostEnvironment environment, IServiceProvider services)
{
    public const string Anonymous = "anon";
    public const string Unknown = "unknown";

    /// <summary>Set on a request whose response the renderer wrote: a page, a boundary, a redirect or a payload.</summary>
    private const string PageResponseKey = "Netjes.PageResponse";

    /// <summary>Set on a request whose response gets the scope callback: the renderer marks its response then.</summary>
    private const string ScopedKey = "Netjes.OfflineScoped";

    /// <summary>Set on a request Netjes answers ahead of authentication and authorization.</summary>
    private const string AheadKey = "Netjes.AheadOfAuthentication";

    /// <summary>The value of <see cref="PageResponseHeader"/> on a redirect the renderer wrote.</summary>
    private const string RedirectMark = "redirect";

    /// <summary>
    /// On a response the renderer wrote, while the scope callback runs for it, which takes it off before the headers go
    /// out. The output cache keeps it among a stored entry's headers, so an answer from the cache is known as a page
    /// response too, whatever endpoint it came from. Never sent.
    /// </summary>
    internal const string PageResponseHeader = "X-Netjes-Page-Response";

    private const string SubClaim = "sub";

    private sealed record Snapshot(IChangeToken Token, bool Any);

    private volatile Snapshot? _snapshot;

    /// <summary>The app authenticates its visitors: it registered ASP.NET Core authentication.</summary>
    private readonly bool _authenticates = services.GetService<IAuthenticationSchemeProvider>() is not null;

    /// <summary>
    /// Whether any endpoint of the app is <c>AvailableOffline()</c>; read again when the endpoints change (a page file
    /// added in development).
    /// </summary>
    public bool AnyOptedIn
    {
        get
        {
            var snapshot = _snapshot;
            if (snapshot is null || snapshot.Token.HasChanged)
            {
                var token = endpoints.GetChangeToken();
                snapshot = new Snapshot(token, endpoints.Endpoints.Any(e => e.Metadata.GetMetadata<OfflinePageMetadata>() is not null));
                _snapshot = snapshot;
            }

            return snapshot.Any;
        }
    }

    /// <summary>The request's endpoint is <c>AvailableOffline()</c>.</summary>
    public static bool IsOptedIn(HttpContext http) => http.GetEndpoint()?.Metadata.GetMetadata<OfflinePageMetadata>() is not null;

    /// <summary>
    /// The renderer wrote this response, so it is a page response whatever endpoint it came from, also when the output
    /// cache answers with it later (<see cref="PageResponseHeader"/>).
    /// </summary>
    public static void MarkPageResponse(HttpContext http) => Mark(http, "1");

    /// <summary>
    /// <see cref="MarkPageResponse"/> for a redirect, a 3xx or a redirect payload. One that has no <c>Cache-Control</c>
    /// as it starts goes out <c>no-store, private</c>, as a page without one of its own does: a 308 and a 200 payload may
    /// otherwise be kept by a shared cache and handed to another visitor, scope and all.
    /// </summary>
    public static void MarkRedirect(HttpContext http) => Mark(http, RedirectMark);

    /// <summary>
    /// Netjes answers this request ahead of authentication and authorization (a redirect to the URL's own spelling, the
    /// client router's hand-off): its scope is that of the user they would find.
    /// </summary>
    public static void MarkAheadOfAuthentication(HttpContext http) => http.Items[AheadKey] = true;

    private static void Mark(HttpContext http, string value)
    {
        http.Items[PageResponseKey] = true;
        if (http.Items.ContainsKey(ScopedKey))
        {
            http.Response.Headers[PageResponseHeader] = value;
        }
    }

    /// <summary>
    /// A response of a page's endpoint (a challenge's redirect too), of the not-found fallback or a server action, or one
    /// the renderer wrote (a page another endpoint rendered, an error page), fresh or from the output cache. Not a static
    /// file or another endpoint's answer, which a shared cache may keep and must not keep with one visitor's scope.
    /// </summary>
    private static bool IsPageResponse(HttpContext http, bool rendered) =>
        rendered
        || http.Items.ContainsKey(PageResponseKey)
        || http.GetEndpoint()?.Metadata.GetMetadata<PageEndpointMetadata>() is not null;

    /// <summary>
    /// While any endpoint is <c>AvailableOffline()</c>, puts the visitor's scope on each page response as it starts, after
    /// the response-start callbacks of the endpoint and of later middleware (an output-cache answer's stored headers
    /// included), from the request's user as authentication and authorization left it, or, for a response that starts
    /// before authentication ran, as they would find it. A visitor whose scope is <see cref="Unknown"/> gets no
    /// <see cref="NetjesHeaders.Offline"/>: what the worker would store could be anyone's.
    /// </summary>
    public Task InvokeAsync(HttpContext http, RequestDelegate next)
    {
        if (AnyOptedIn)
        {
            http.Items[ScopedKey] = true;
            http.Response.OnStarting(static async state =>
            {
                var (pages, http) = ((OfflinePages, HttpContext))state;
                var mark = http.Response.Headers[PageResponseHeader];
                var rendered = http.Response.Headers.Remove(PageResponseHeader);
                if (!IsPageResponse(http, rendered))
                {
                    return;
                }

                var scope = pages.ScopeOf(await pages.VisitorAsync(http));
                http.Response.Headers[NetjesHeaders.OfflineScope] = scope;
                if (scope == Unknown)
                {
                    http.Response.Headers.Remove(NetjesHeaders.Offline);
                }

                if (mark == RedirectMark && http.Response.Headers.CacheControl.Count == 0)
                {
                    http.Response.Headers.CacheControl = "no-store, private";
                }
            }, (this, http));
        }

        return next(http);
    }

    /// <summary>
    /// The request's user. For a response Netjes answers ahead of authentication and authorization (a redirect to the
    /// URL's own spelling, the client router's hand-off) and, in an app that authenticates, any response that starts
    /// before authentication ran (the middleware sets <see cref="IAuthenticationFeature"/> first thing; a failure ahead
    /// of it), the user authentication and the endpoint's authorization would find, so the scope is the visitor's there
    /// too. <see cref="Unknown"/>'s principal when a scheme throws.
    /// </summary>
    private async Task<ClaimsPrincipal?> VisitorAsync(HttpContext http)
    {
        var ahead = http.Items.ContainsKey(AheadKey) || (_authenticates && http.Features.Get<IAuthenticationFeature>() is null);
        if (!ahead)
        {
            return http.User;
        }

        try
        {
            return await ConventionAuthorization.UserAsync(http, http.GetEndpoint()?.Metadata ?? []);
        }
        catch (Exception) when (!http.RequestAborted.IsCancellationRequested)
        {
            // Authentication fails the same way where it runs; here the visitor stays unknown (not signed out), and
            // nothing is stored.
            return UnknownVisitor;
        }
    }

    /// <summary>An authenticated identity without an identifier, whose scope is <see cref="Unknown"/>.</summary>
    private static readonly ClaimsPrincipal UnknownVisitor = new(new ClaimsIdentity([], "unknown"));

    /// <summary>
    /// <see cref="Anonymous"/> without an authenticated identity. Otherwise the user's identifier: each authenticated
    /// identity's <see cref="ClaimTypes.NameIdentifier"/>, else its <c>sub</c>, which must be one value within the identity
    /// and the same in every identity that carries one (a name is not unique, so it does not count). The scope is a hash
    /// of the application's name and that identifier, the same on every request and every instance of the app, that
    /// never shows the identifier. <see cref="Unknown"/> when the authenticated identities carry no identifier, or more
    /// than one.
    /// </summary>
    public string ScopeOf(ClaimsPrincipal? user)
    {
        string? id = null;
        var authenticated = false;
        foreach (var identity in user?.Identities ?? [])
        {
            if (!identity.IsAuthenticated)
            {
                continue;
            }

            authenticated = true;
            if (IdentifierOf(identity) is not { } own)
            {
                continue;
            }

            if (own.Length == 0 || (id is not null && !string.Equals(id, own, StringComparison.Ordinal)))
            {
                return Unknown;
            }

            id = own;
        }

        if (!authenticated)
        {
            return Anonymous;
        }

        if (id is null)
        {
            return Unknown;
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{environment.ApplicationName}\n{id}"));
        return Base64Url.EncodeToString(hash)[..22];
    }

    /// <summary>
    /// The identity's <see cref="ClaimTypes.NameIdentifier"/>, else its <c>sub</c>; null when it has neither, and empty
    /// when the claims of that type disagree (or are empty), which makes the scope <see cref="Unknown"/>.
    /// </summary>
    private static string? IdentifierOf(ClaimsIdentity identity)
    {
        // Claim types compared as written: an identity's FindAll ignores case by default, and SUB is not sub.
        var claims = identity.Claims.Where(c => string.Equals(c.Type, ClaimTypes.NameIdentifier, StringComparison.Ordinal)).ToList();
        if (claims.Count == 0)
        {
            claims = [.. identity.Claims.Where(c => string.Equals(c.Type, SubClaim, StringComparison.Ordinal))];
        }

        string? value = null;
        foreach (var claim in claims)
        {
            if (claim.Value.Length == 0 || (value is not null && !string.Equals(value, claim.Value, StringComparison.Ordinal)))
            {
                return "";
            }

            value = claim.Value;
        }

        return value;
    }
}

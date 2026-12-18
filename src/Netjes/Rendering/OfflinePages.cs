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

    /// <summary>Set on a request whose response gets the scope callback: the renderer marks its response then.</summary>
    private const string ScopedKey = "Netjes.OfflineScoped";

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

    // Only whole pages can be stored. Other responses must identify the visitor at the first flush.
    public bool CanStream(HttpContext http) =>
        !IsOptedIn(http) && (!AnyOptedIn || (http.Items.ContainsKey(ScopedKey)
            && AuthenticationReady(http) && ScopeOf(http.User) != Unknown));

    private bool AuthenticationReady(HttpContext http) =>
        !_authenticates || http.Features.Get<IAuthenticationFeature>() is not null;

    /// <summary>
    /// The renderer wrote this page (a page, a boundary or a payload), so it carries the scope whatever endpoint it came
    /// from, also when the output cache answers with it later (<see cref="PageResponseHeader"/>). Nothing else is marked:
    /// not a redirect, not the client router's hand-off, not a static file or another endpoint's answer.
    /// </summary>
    public static void MarkPageResponse(HttpContext http)
    {
        if (http.Items.ContainsKey(ScopedKey))
        {
            http.Response.Headers[PageResponseHeader] = "1";
        }
    }

    /// <summary>
    /// While any endpoint is <c>AvailableOffline()</c>, puts the visitor's scope on each page the renderer wrote, as it
    /// starts, after the response-start callbacks of the endpoint and of later middleware (an output-cache answer's
    /// stored headers included), from the request's user as authentication and authorization left it. A visitor whose
    /// scope is <see cref="Unknown"/> gets no <see cref="NetjesHeaders.Offline"/>: what the worker would store could be
    /// anyone's. In an app that authenticates, a page that starts before authentication ran carries neither header:
    /// nothing is said for a visitor not yet known. No other header is touched.
    /// </summary>
    public Task InvokeAsync(HttpContext http, RequestDelegate next)
    {
        if (AnyOptedIn)
        {
            http.Items[ScopedKey] = true;
            http.Response.OnStarting(static state =>
            {
                var (pages, http) = ((OfflinePages, HttpContext))state;
                if (!http.Response.Headers.Remove(PageResponseHeader))
                {
                    // Not a page the renderer wrote.
                    return Task.CompletedTask;
                }

                // A stored entry of the output cache may hold an old one.
                http.Response.Headers.Remove(NetjesHeaders.OfflineScope);
                if (!pages.AuthenticationReady(http))
                {
                    // Authentication has not run: say nothing.
                    http.Response.Headers.Remove(NetjesHeaders.Offline);
                    return Task.CompletedTask;
                }

                var scope = pages.ScopeOf(http.User);
                http.Response.Headers[NetjesHeaders.OfflineScope] = scope;
                if (scope == Unknown)
                {
                    http.Response.Headers.Remove(NetjesHeaders.Offline);
                }

                return Task.CompletedTask;
            }, (this, http));
        }

        return next(http);
    }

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

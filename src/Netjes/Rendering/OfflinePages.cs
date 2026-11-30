using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Primitives;
using Netjes.Routing;

namespace Netjes.Rendering;

/// <summary>
/// The server's side of pages a service worker may keep (<c>AvailableOffline()</c>, ADR 0075): which page responses it may
/// store (<see cref="NetjesHeaders.Offline"/>) and whose they are (<see cref="NetjesHeaders.OfflineScope"/>).
/// </summary>
internal sealed class OfflinePages(EndpointDataSource endpoints, IHostEnvironment environment)
{
    public const string Anonymous = "anon";
    public const string Unknown = "unknown";

    /// <summary>Set on a request whose response the renderer wrote: a page, a boundary, a redirect or a payload.</summary>
    private const string PageResponseKey = "Netjes.PageResponse";

    private const string SubClaim = "sub";

    private sealed record Snapshot(IChangeToken Token, bool Any);

    private volatile Snapshot? _snapshot;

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

    /// <summary>The renderer wrote this response, so it is a page response whatever endpoint it came from.</summary>
    public static void MarkPageResponse(HttpContext http) => http.Items[PageResponseKey] = true;

    /// <summary>
    /// A response of a page's endpoint (a challenge's redirect too), of the not-found fallback or a server action, or one
    /// the renderer wrote (a page another endpoint rendered, an error page). Not a static file or another endpoint's
    /// answer, which a shared cache may keep and must not keep with one visitor's scope.
    /// </summary>
    private static bool IsPageResponse(HttpContext http) =>
        http.Items.ContainsKey(PageResponseKey) || http.GetEndpoint()?.Metadata.GetMetadata<PageEndpointMetadata>() is not null;

    /// <summary>
    /// While any endpoint is <c>AvailableOffline()</c>, puts the visitor's scope on each page response as it starts, after
    /// the response-start callbacks of the endpoint and of later middleware (an output-cache answer's stored headers
    /// included), from the request's user as authentication and authorization left it. A visitor whose scope is
    /// <see cref="Unknown"/> gets no <see cref="NetjesHeaders.Offline"/>: what the worker would store could be anyone's.
    /// </summary>
    public Task InvokeAsync(HttpContext http, RequestDelegate next)
    {
        if (AnyOptedIn)
        {
            http.Response.OnStarting(static state =>
            {
                var (pages, http) = ((OfflinePages, HttpContext))state;
                if (IsPageResponse(http))
                {
                    var scope = pages.ScopeOf(http.User);
                    http.Response.Headers[NetjesHeaders.OfflineScope] = scope;
                    if (scope == Unknown)
                    {
                        http.Response.Headers.Remove(NetjesHeaders.Offline);
                    }
                }

                return Task.CompletedTask;
            }, (this, http));
        }

        return next(http);
    }

    /// <summary>
    /// <see cref="Anonymous"/> without an authenticated identity. Otherwise the user's identifier, the value of the
    /// <see cref="ClaimTypes.NameIdentifier"/> and <c>sub</c> claims of the authenticated identities, which must all agree
    /// (a name is not unique, so it does not count): a hash of the application's name and that identifier, the same on
    /// every request and every instance of the app, that never shows the identifier. <see cref="Unknown"/> when the
    /// authenticated identities carry no identifier, or more than one.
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
            foreach (var claim in identity.Claims)
            {
                if (claim.Type is not (ClaimTypes.NameIdentifier or SubClaim))
                {
                    continue;
                }

                if (id is not null && !string.Equals(id, claim.Value, StringComparison.Ordinal))
                {
                    return Unknown;
                }

                id = claim.Value;
            }
        }

        if (!authenticated)
        {
            return Anonymous;
        }

        if (string.IsNullOrEmpty(id))
        {
            return Unknown;
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{environment.ApplicationName}\n{id}"));
        return Base64Url.EncodeToString(hash)[..22];
    }
}

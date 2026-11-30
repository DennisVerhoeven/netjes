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
using Microsoft.Net.Http.Headers;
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

    /// <summary>The renderer wrote this response, so it is a page response whatever endpoint it came from.</summary>
    public static void MarkPageResponse(HttpContext http) => http.Items[PageResponseKey] = true;

    /// <summary>
    /// A response of a page's endpoint (a challenge's redirect too), of the not-found fallback or a server action, or one
    /// the renderer wrote (a page another endpoint rendered, an error page), also when the output cache answers with it:
    /// every response the renderer writes varies by <see cref="NetjesHeaders.Data"/>, and the cache keeps that header.
    /// Not a static file or another endpoint's answer, which a shared cache may keep and must not keep with one visitor's
    /// scope.
    /// </summary>
    private static bool IsPageResponse(HttpContext http) =>
        http.Items.ContainsKey(PageResponseKey)
        || http.GetEndpoint()?.Metadata.GetMetadata<PageEndpointMetadata>() is not null
        || VariesByData(http.Response.Headers.Vary);

    private static bool VariesByData(StringValues vary)
    {
        foreach (var value in vary)
        {
            foreach (var name in (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (string.Equals(name, NetjesHeaders.Data, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// The app authenticates its visitors, and the response started before authentication ran (the middleware sets
    /// <see cref="IAuthenticationFeature"/> first thing): a redirect to the URL's own spelling, the client router's
    /// request for a URL no page answers, a failure ahead of it. Who the visitor is was never read, so the response says
    /// nothing about it, and a worker keeps the scope it holds.
    /// </summary>
    private bool BeforeAuthentication(HttpContext http) => _authenticates && http.Features.Get<IAuthenticationFeature>() is null;

    /// <summary>
    /// While any endpoint is <c>AvailableOffline()</c>, puts the visitor's scope on each page response as it starts, after
    /// the response-start callbacks of the endpoint and of later middleware (an output-cache answer's stored headers
    /// included), from the request's user as authentication and authorization left it. A visitor whose scope is
    /// <see cref="Unknown"/> gets no <see cref="NetjesHeaders.Offline"/>: what the worker would store could be anyone's.
    /// A response that started before authentication ran gets no scope and nothing to store: the visitor is not known.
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
                    if (pages.BeforeAuthentication(http))
                    {
                        http.Response.Headers.Remove(NetjesHeaders.OfflineScope);
                        http.Response.Headers.Remove(NetjesHeaders.Offline);
                        return Task.CompletedTask;
                    }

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
        var claims = identity.FindAll(ClaimTypes.NameIdentifier).ToList();
        if (claims.Count == 0)
        {
            claims = identity.FindAll(SubClaim).ToList();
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

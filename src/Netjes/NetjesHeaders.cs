namespace Netjes;

/// <summary>Names of the HTTP headers the client router and the server exchange.</summary>
public static class NetjesHeaders
{
    /// <summary>Sent by the client router to ask for the page payload as JSON instead of a rendered document.</summary>
    public const string Data = "X-Netjes-Data";
    /// <summary>Sent with a navigation that accepts layout lines before the page.</summary>
    public const string Parts = "X-Netjes-Parts";


    /// <summary>
    /// The server's clock (Unix milliseconds) when a data response was sent, also for output-cached ones. The client
    /// uses it to place the payload's server timestamps on its own clock.
    /// </summary>
    public const string ServerTime = "X-Netjes-Now";

    /// <summary>
    /// Sent by the client router with the keys of the layout segments it already has; their loaders are skipped and
    /// the payload marks them <c>reused</c>.
    /// </summary>
    public const string Segments = "X-Netjes-Segments";

    /// <summary>
    /// <c>invalid</c> on the 400 a client's server action call gets when the server refused its antiforgery token, so the
    /// action did not run. The client router sends only such a call again, once, with a fresh token; any other 400
    /// may come from an action that changed data first.
    /// </summary>
    public const string Antiforgery = "X-Netjes-Antiforgery";

    /// <summary>
    /// <c>changed</c> on the response to a client router's call of a server action or page action that set or deleted
    /// a cookie other than the antiforgery cookie (signing in or out, for one). Script cannot read Set-Cookie, so this
    /// tells the client router to forget the pages it keeps for back and forward, and its prefetched pages, which
    /// showed the app as it was before the change.
    /// </summary>
    public const string Cookies = "X-Netjes-Cookies";

    /// <summary>
    /// <c>1</c> on the client router's request, with <see cref="Data"/>, for the URL a redirect sent it to: a page's
    /// redirect or a server action's. Where routing finds no page for that URL (a file, another endpoint of the app, a URL
    /// that matches nothing), Netjes answers <c>{ "kind": "document" }</c> without running the endpoint, and the router
    /// loads the URL as a document, so the endpoint runs once.
    /// </summary>
    public const string Redirected = "X-Netjes-Redirected";

    /// <summary>
    /// <c>1</c> on a successful page response (a document or a client payload) of an endpoint marked
    /// <c>AvailableOffline()</c>: a service worker may store it. Never on a draft, a form post's response, a page the
    /// browser renders because no sidecar was ready, an error or not-found page, a redirect, or a response whose visitor
    /// has the scope <c>unknown</c> (<see cref="OfflineScope"/>).
    /// </summary>
    public const string Offline = "X-Netjes-Offline";

    /// <summary>
    /// Whose pages a service worker may keep, on every page the renderer writes (documents and payloads, not-found and
    /// error pages, fresh or from the output cache) while any endpoint is marked <c>AvailableOffline()</c>: <c>anon</c>
    /// for a visitor who is not signed in; for one who is, 22 characters derived from the application's name and the
    /// user's identifier (each identity's <c>ClaimTypes.NameIdentifier</c>, else its <c>sub</c>), the same on every
    /// request and every instance, and never the identifier itself; <c>unknown</c> for a signed-in visitor without such
    /// an identifier, or whose identities disagree on it. A worker drops every page it stored when the scope changes.
    /// Set as the response starts, from the request's final user, so a page from the output cache carries the current
    /// visitor's. Never on a redirect, the client router's hand-off, a static file or another endpoint's answer; a page
    /// that starts before authentication ran carries neither this header nor <see cref="Offline"/>.
    /// </summary>
    public const string OfflineScope = "X-Netjes-Offline-Scope";
}

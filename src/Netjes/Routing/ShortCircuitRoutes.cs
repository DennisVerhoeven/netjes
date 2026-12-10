using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Template;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace Netjes.Routing;

/// <summary>
/// Whether a short-circuit endpoint (<c>.ShortCircuit()</c>, <c>MapShortCircuit</c>) may answer a path: routing runs one
/// itself, so <see cref="LocaleRouting"/> does not ask routing about such a path. Its HTTP methods are checked, in any
/// case, and a CORS preflight (<c>OPTIONS</c> with <c>Origin</c> and <c>Access-Control-Request-Method</c>, as routing
/// tells one) counts for one that takes preflights by the method it asks about, not by an <c>OPTIONS</c> it lists, and
/// for one that takes none by the <c>OPTIONS</c> it lists; route constraints and hosts are not,
/// so a path one would refuse counts too. The matchers are built on first use and again after the
/// endpoints change.
/// </summary>
internal sealed class ShortCircuitRoutes(EndpointDataSource endpoints)
{
    private readonly Lock _gate = new();
    private volatile (TemplateMatcher Template, IReadOnlyList<string>? Methods, bool Preflight)[]? _matchers;
    private IDisposable? _watch;

    /// <param name="path">The path as routing gets it: decoded already, so it is not decoded again.</param>
    /// <param name="request">The request, for its method and, on a preflight, the method it asks about.</param>
    public bool MayAnswer(PathString path, HttpRequest request)
    {
        var method = request.Method;
        // As routing tells one: an empty Access-Control-Request-Method makes no preflight.
        var requested = request.Headers[HeaderNames.AccessControlRequestMethod];
        var asked = HttpMethods.IsOptions(method) && request.Headers.ContainsKey(HeaderNames.Origin)
            && !StringValues.IsNullOrEmpty(requested)
            ? requested.ToString()
            : null;
        var values = new RouteValueDictionary();
        foreach (var (template, methods, preflight) in Matchers())
        {
            values.Clear();
            if (Takes(methods, preflight, method, asked) && template.TryMatch(path, values))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether routing may give the request to an endpoint with these methods, as ASP.NET Core's HTTP method policy
    /// does: a preflight goes to one that takes preflights by the method it asks about, never by an <c>OPTIONS</c> it
    /// lists. Routing treats a preflight as a plain <c>OPTIONS</c> where nothing for the path takes preflights, which
    /// is not known here, so one that takes none counts by the <c>OPTIONS</c> it lists.
    /// </summary>
    private static bool Takes(IReadOnlyList<string>? methods, bool preflight, string method, string? asked) =>
        methods is null || methods.Any(m => HttpMethods.Equals(m, preflight && asked is not null ? asked : method));

    private (TemplateMatcher Template, IReadOnlyList<string>? Methods, bool Preflight)[] Matchers()
    {
        if (_matchers is { } matchers)
        {
            return matchers;
        }

        lock (_gate)
        {
            if (_matchers is { } built)
            {
                return built;
            }

            // Watched before the endpoints are read, so a change while they are read builds them again.
            _watch ??= ChangeToken.OnChange(endpoints.GetChangeToken, () =>
            {
                lock (_gate)
                {
                    _matchers = null;
                }
            });
            built = [.. endpoints.Endpoints
                .OfType<RouteEndpoint>()
                .Where(IsShortCircuit)
                .Select(e => (
                    new TemplateMatcher(new RouteTemplate(e.RoutePattern), new RouteValueDictionary(e.RoutePattern.Defaults)),
                    e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods is { Count: > 0 } methods ? methods : null,
                    e.Metadata.GetMetadata<IHttpMethodMetadata>()?.AcceptCorsPreflight ?? false))];
            _matchers = built;
            return built;
        }
    }

    // ASP.NET Core's marker for short-circuit endpoints is internal.
    public static bool IsShortCircuit(Endpoint? endpoint) =>
        endpoint?.Metadata.Any(m => m.GetType().FullName == "Microsoft.AspNetCore.Routing.ShortCircuit.ShortCircuitMetadata") == true;
}

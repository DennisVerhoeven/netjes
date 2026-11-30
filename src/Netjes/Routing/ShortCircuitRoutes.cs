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
/// tells one) counts for one that takes preflights for the method it asks about; route constraints and hosts are not,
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
        var asked = HttpMethods.IsOptions(method) && request.Headers.ContainsKey(HeaderNames.Origin)
            && request.Headers[HeaderNames.AccessControlRequestMethod] is { Count: > 0 } requested
            ? requested.ToString()
            : null;
        var values = new RouteValueDictionary();
        foreach (var (template, methods, preflight) in Matchers())
        {
            values.Clear();
            if ((methods is null || methods.Any(m => HttpMethods.Equals(m, method))
                    || (preflight && asked is not null && methods.Any(m => HttpMethods.Equals(m, asked))))
                && template.TryMatch(path, values))
            {
                return true;
            }
        }

        return false;
    }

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
                // ASP.NET Core's marker for them is internal.
                .Where(e => e.Metadata.Any(m => m.GetType().FullName == "Microsoft.AspNetCore.Routing.ShortCircuit.ShortCircuitMetadata"))
                .Select(e => (
                    new TemplateMatcher(new RouteTemplate(e.RoutePattern), new RouteValueDictionary(e.RoutePattern.Defaults)),
                    e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods is { Count: > 0 } methods ? methods : null,
                    e.Metadata.GetMetadata<IHttpMethodMetadata>()?.AcceptCorsPreflight ?? false))];
            _matchers = built;
            return built;
        }
    }
}

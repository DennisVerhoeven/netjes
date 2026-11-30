using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Template;
using Microsoft.Extensions.Primitives;

namespace Netjes.Routing;

/// <summary>
/// Whether a short-circuit endpoint (<c>.ShortCircuit()</c>, <c>MapShortCircuit</c>) may answer a path: routing runs one
/// itself, so <see cref="LocaleRouting"/> does not ask routing about such a path. Its HTTP methods are checked; route
/// constraints and hosts are not, so a path one would refuse counts too. The matchers are built on first use and again after the endpoints change.
/// </summary>
internal sealed class ShortCircuitRoutes(EndpointDataSource endpoints)
{
    private readonly Lock _gate = new();
    private volatile (TemplateMatcher Template, IReadOnlyList<string>? Methods)[]? _matchers;
    private IDisposable? _watch;

    public bool MayAnswer(string path, string method)
    {
        var values = new RouteValueDictionary();
        foreach (var (template, methods) in Matchers())
        {
            values.Clear();
            if ((methods is null || methods.Any(m => HttpMethods.Equals(m, method)))
                && template.TryMatch(path, values))
            {
                return true;
            }
        }

        return false;
    }

    private (TemplateMatcher Template, IReadOnlyList<string>? Methods)[] Matchers()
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
                    e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods is { Count: > 0 } methods ? methods : null))];
            _matchers = built;
            return built;
        }
    }
}

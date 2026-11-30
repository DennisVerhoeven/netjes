using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Template;
using Microsoft.Extensions.Primitives;

namespace Netjes.Routing;

/// <summary>
/// Whether a short-circuit endpoint (<c>.ShortCircuit()</c>, <c>MapShortCircuit</c>) may answer a path: routing runs one
/// itself, so <see cref="LocaleRouting"/> does not ask routing about such a path. Route constraints are not checked, so
/// a path one would refuse counts too. The matchers are built on first use and again after the endpoints change.
/// </summary>
internal sealed class ShortCircuitRoutes(EndpointDataSource endpoints)
{
    private readonly Lock _gate = new();
    private volatile TemplateMatcher[]? _matchers;
    private IDisposable? _watch;

    public bool MayAnswer(string path)
    {
        var values = new RouteValueDictionary();
        foreach (var matcher in Matchers())
        {
            values.Clear();
            if (matcher.TryMatch(path, values))
            {
                return true;
            }
        }

        return false;
    }

    private TemplateMatcher[] Matchers()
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
                .Select(e => new TemplateMatcher(new RouteTemplate(e.RoutePattern), new RouteValueDictionary(e.RoutePattern.Defaults)))];
            _matchers = built;
            return built;
        }
    }
}

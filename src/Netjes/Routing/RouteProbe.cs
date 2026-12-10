using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Netjes.Rendering;

namespace Netjes.Routing;

/// <summary>Asks the app's routing middleware which endpoint would match, without executing the endpoint.</summary>
internal sealed class RouteProbe(ShortCircuitRoutes shortCircuits, ReExecute reExecute)
{
    public sealed record Match(Endpoint? Endpoint, RouteValueDictionary Values);

    private sealed class Capture : IEndpointFeature
    {
        private static readonly Endpoint Stop = new(null, EndpointMetadataCollection.Empty, "Route probe");

        public Endpoint? Selected { get; private set; }
        public Match? Result { get; set; }

        Endpoint? IEndpointFeature.Endpoint
        {
            // Routing executes a short-circuit endpoint before calling its next middleware. Keep the matcher
            // result, but present an endpoint without the short-circuit metadata to that middleware.
            get => ShortCircuitRoutes.IsShortCircuit(Selected) ? Stop : Selected;
            set => Selected = value;
        }
    }

    public static Task StopAfterRouting(HttpContext http, RequestDelegate next)
    {
        if (http.Features.Get<IEndpointFeature>() is not Capture capture)
        {
            return next(http);
        }

        capture.Result = new Match(capture.Selected, http.Request.RouteValues);
        return Task.CompletedTask;
    }

    public async Task<Match?> MatchAsync(HttpContext http, string decodedPath, bool matchShortCircuits = false)
    {
        // A string cast to PathString decodes it as a URI component. Routing needs the already decoded path.
        var path = new PathString(decodedPath);
        // Locale routing leaves any path a short-circuit endpoint might answer alone. Redirect probes need
        // the actual winner, so they let routing match it, with execution suppressed by Capture.
        if (!matchShortCircuits && shortCircuits.MayAnswer(path, http.Request))
        {
            return null;
        }

        var (savedPath, savedEndpoint, savedValues) = (http.Request.Path, http.Features.Get<IEndpointFeature>(), http.Request.RouteValues);
        var capture = new Capture();
        http.Features.Set<IEndpointFeature>(capture);
        http.Request.Path = path;
        http.Request.RouteValues = [];
        try
        {
            await reExecute.Next(http);
            return capture.Result;
        }
        catch (Exception ex) when (IsRoutingsTie(ex))
        {
            // The request would have no endpoint to redirect from.
            return null;
        }
        finally
        {
            http.Request.Path = savedPath;
            http.Features.Set(savedEndpoint);
            http.Request.RouteValues = savedValues;
        }
    }

    // The routing exception is internal. Check its assembly too so a similarly named app exception goes on.
    private static bool IsRoutingsTie(Exception ex) =>
        ex.GetType() is { FullName: "Microsoft.AspNetCore.Routing.Matching.AmbiguousMatchException" } type
        && type.Assembly == typeof(MatcherPolicy).Assembly;
}

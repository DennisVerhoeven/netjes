using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using Netjes.Rendering;

namespace Netjes.Routing;

internal sealed class NotFoundHandlers
{
    private const string BuilderKey = "Netjes.NotFoundHandlers";
    private readonly List<Func<HttpContext, ValueTask<NotFoundResponse?>>> _handlers = [];

    public static NotFoundHandlers For(IApplicationBuilder app)
    {
        if (app.Properties.TryGetValue(BuilderKey, out var value) && value is NotFoundHandlers handlers)
        {
            return handlers;
        }

        var created = new NotFoundHandlers();
        app.Properties[BuilderKey] = created;
        return created;
    }

    public void Add(Func<HttpContext, ValueTask<NotFoundResponse?>> handler) => _handlers.Add(handler);

    public sealed class Pass(NotFoundHandlers handlers)
    {
        public NotFoundHandlers Handlers { get; } = handlers;
        public bool HasAnswered { get; set; }
    }

    public Pass? BeginPass(HttpContext http) =>
        _handlers.Count > 0
        && (HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method))
        && !IsReExecution(http)
        && !IsReservedPath(http.Request.Path)
            ? new Pass(this)
            : null;

    private static bool IsReExecution(HttpContext http) =>
        ReExecute.IsReExecution(http)
        || http.Features.Get<IStatusCodeReExecuteFeature>() is not null
        || http.Features.Get<IExceptionHandlerFeature>() is not null;

    // Framework re-execution can start downstream of Netjes's middleware, so check again at dispatch.
    private static Pass? CurrentPass(HttpContext http) => IsReExecution(http) ? null : http.Features.Get<Pass>();

    private static bool IsReservedPath(PathString path) =>
        path.StartsWithSegments("/_netjes", StringComparison.OrdinalIgnoreCase)
        || (path.Value is { } value && value.Contains('%')
            && new PathString(Uri.UnescapeDataString(value)).StartsWithSegments("/_netjes", StringComparison.OrdinalIgnoreCase));

    public static async Task RenderFallbackAsync(HttpContext http)
    {
        if (!await TryHandleRequestAsync(http))
        {
            await Page.NotFound().ExecuteAsync(http);
        }
    }

    public static ValueTask<bool> TryHandleRequestAsync(HttpContext http) => CurrentPass(http) is { } pass
        ? pass.Handlers.TryHandleAsync(http, pass)
        : ValueTask.FromResult(false);

    private sealed class LoaderResult
    {
        public bool NotFound { get; set; }
    }

    private static readonly Func<EndpointFilterFactoryContext, EndpointFilterDelegate, EndpointFilterDelegate> ObserveResult =
        static (_, next) => invocation => invocation.HttpContext.Features.Get<LoaderResult>() is { } loader
            ? RecordLoaderResultAsync(invocation, next, loader)
            : next(invocation);

    public static RouteHandlerBuilder ObserveLoader(RouteHandlerBuilder builder)
    {
        builder.Add(endpoint =>
        {
            endpoint.FilterFactories.Insert(0, static (_, next) => invocation =>
                CurrentPass(invocation.HttpContext) is not null
                    ? FilterLoaderAsync(invocation, next)
                    : next(invocation));
            endpoint.FilterFactories.Add(ObserveResult);
        });

        return new RouteHandlerBuilder([new LoaderConventions(builder)]);
    }

    // Group conventions run before the loader's. For conventions added directly to it, keep the observer last so
    // its next delegate is the loader itself, not an app filter that may return without calling the loader.
    private sealed class LoaderConventions(RouteHandlerBuilder builder) : IEndpointConventionBuilder
    {
        public void Add(Action<EndpointBuilder> convention) => builder.Add(endpoint =>
        {
            var filters = endpoint.FilterFactories;
            filters.Remove(ObserveResult);
            convention(endpoint);
            filters.Add(ObserveResult);
        });

        public void Finally(Action<EndpointBuilder> convention) => builder.Finally(convention);
    }

    private static async ValueTask<object?> RecordLoaderResultAsync(
        EndpointFilterInvocationContext invocation, EndpointFilterDelegate next, LoaderResult loader)
    {
        var result = await next(invocation);
        loader.NotFound = IsNotFound(result);
        return result;
    }

    private static bool IsNotFound(object? result) =>
        (result is ITypedPageResult typed ? typed.Inner : result) is PageResult { ResultKind: PageResult.Kind.NotFound };

    private static async ValueTask<object?> FilterLoaderAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var http = invocation.HttpContext;
        var previous = http.Features.Get<LoaderResult>();
        var loader = new LoaderResult();
        http.Features.Set(loader);
        try
        {
            var result = await next(invocation);
            return loader.NotFound && IsNotFound(result) && await TryHandleRequestAsync(http) ? TypedResults.Empty : result;
        }
        finally
        {
            http.Features.Set(previous);
        }
    }

    private async ValueTask<bool> TryHandleAsync(HttpContext http, Pass pass)
    {
        try
        {
            pass.HasAnswered = await TryAnswerAsync(http);
        }
        catch (OperationCanceledException ex) when (http.RequestAborted.IsCancellationRequested)
        {
            http.RequestServices.GetRequiredService<PageRenderer>().EndAborted(http, ex);
            pass.HasAnswered = true;
        }

        return pass.HasAnswered;
    }

    private async ValueTask<bool> TryAnswerAsync(HttpContext http)
    {
        foreach (var handler in _handlers)
        {
            if (await handler(http) is not { } answer)
            {
                continue;
            }

            string? location = null;
            if (answer.Location is { } destination
                && ((location = UnderBasePath(http.Request, destination)) is null || !await CanRedirectAsync(http, location)))
            {
                continue;
            }

            var outputCache = http.Features.Get<IOutputCacheFeature>()?.Context;
            if (!answer.AllowCaching || (http.RequestServices.GetService<IDraftMode>()?.IsEnabled ?? false)
                || PageCachePolicy.RendersEachTimeInDevelopment(http) || CachePaths.LeavesQueryUncached(http))
            {
                NoStore.Force(http, "no-store, private");
                if (outputCache is not null)
                {
                    outputCache.AllowCacheStorage = false;
                }
            }
            else if (outputCache is not null && !PageCachePolicy.Applied(http))
            {
                // A policy without the page keys cannot tell a document from a redirect payload for the same URL.
                outputCache.AllowCacheStorage = false;
            }

            http.Response.Headers.Append(HeaderNames.Vary, new StringValues([NetjesHeaders.Data, NetjesHeaders.Segments]));
            if (location is not null && PageRenderer.IsDataRequest(http))
            {
                http.Response.StatusCode = StatusCodes.Status200OK;
                if (!HttpMethods.IsHead(http.Request.Method))
                {
                    var version = http.RequestServices.GetRequiredService<IAssetResolver>().Version;
                    await http.Response.WriteAsJsonAsync(new RedirectPayload(location, version), http.RequestAborted);
                }
            }
            else
            {
                http.Response.StatusCode = answer.StatusCode;
                if (location is not null)
                {
                    http.Response.Headers.Location = location;
                }
                else if (http.Features.Get<IStatusCodePagesFeature>() is { } statusPages)
                {
                    statusPages.Enabled = false;
                }
            }

            return true;
        }

        return false;
    }

    internal static bool IsRedirectLocation(string location)
    {
        if (location.Any(c => c <= ' ' || c >= '\x7f' || c == '\\'))
        {
            return false;
        }

        if (location.StartsWith('/'))
        {
            var end = location.IndexOfAny(['?', '#']);
            return SafeLocation.StaysOnTheSite(end < 0 ? location : location[..end]);
        }

        return (location.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || location.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            && Uri.TryCreate(location, UriKind.Absolute, out var uri)
            && uri.Host.Length > 0 && uri.UserInfo.Length == 0;
    }

    private static string? UnderBasePath(HttpRequest request, string location)
    {
        if (!request.PathBase.HasValue || !location.StartsWith('/'))
        {
            return location;
        }

        var end = location.IndexOfAny(['?', '#']);
        try
        {
            var path = PathString.FromUriComponent(end < 0 ? location : location[..end]);
            return path.StartsWithSegments(request.PathBase) ? location : SafeLocation.Escape(request.PathBase.Value!) + location;
        }
        catch (InvalidOperationException)
        {
            // ASP.NET Core rejects paths containing an escaped NUL.
            return null;
        }
    }

    private static async ValueTask<bool> CanRedirectAsync(HttpContext http, string location)
    {
        if (!IsRedirectLocation(location)
            || !Uri.TryCreate(OriginalUrl(http), UriKind.Absolute, out var source)
            || !Uri.TryCreate(source, location, out var target))
        {
            return false;
        }

        var sameOrigin = source.Scheme == target.Scheme && source.Port == target.Port
            && string.Equals(source.IdnHost, target.IdnHost, StringComparison.OrdinalIgnoreCase);
        if (location.StartsWith('/') && (!sameOrigin || !SafeLocation.StaysOnTheSite(target.AbsolutePath)))
        {
            return false;
        }

        // Fragments do not reach the server. Compare resolved, escaped paths without folding case or turning an
        // escaped separator into a path boundary. A different query can also have a different answer.
        if (!sameOrigin
            || source.GetComponents(UriComponents.Query, UriFormat.UriEscaped) != target.GetComponents(UriComponents.Query, UriFormat.UriEscaped))
        {
            return true;
        }

        return source.AbsolutePath != target.AbsolutePath
            && !OtherSpellings.RedirectsBack(http, source, target.AbsolutePath)
            && !(http.RequestServices.GetService<LocalizationMarker>()?.Routing is { } locales
                && await locales.RedirectsBackToUnprefixedPathAsync(http, source, target.AbsolutePath));
    }

    private static string OriginalUrl(HttpContext http)
    {
        var request = http.Request;
        var target = http.Features.Get<IHttpRequestFeature>()?.RawTarget;
        if (target is not ['/', ..])
        {
            if (!Uri.TryCreate(target, UriKind.Absolute, out var absolute) || absolute.Scheme is not ("http" or "https"))
            {
                return request.GetEncodedUrl();
            }

            target = absolute.PathAndQuery;
        }

        // Path is decoded once already. Re-encoding it with PathString can turn %2541 into %41, which Uri reads as A.
        // Keep the original escaped path, adding a proxy's forwarded base path if the server never received it.
        var origin = request.Scheme + "://" + request.Host.ToUriComponent();
        var end = target.IndexOf('?');
        if (request.PathBase.HasValue
            && PathString.FromUriComponent(end < 0 ? target : target[..end]).Equals(request.Path, StringComparison.Ordinal))
        {
            return origin + SafeLocation.Escape(request.PathBase.Value!) + target;
        }

        return origin + target;
    }
}

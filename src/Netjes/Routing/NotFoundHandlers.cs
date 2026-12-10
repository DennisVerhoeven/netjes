using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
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
    private static readonly object AnsweredKey = new();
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

    public bool AppliesTo(HttpContext http) =>
        _handlers.Count > 0
        && (HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method))
        && !ReExecute.IsReExecution(http)
        && !IsReservedPath(http.Request.Path);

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

    public static ValueTask<bool> TryHandleRequestAsync(HttpContext http) =>
        http.Features.Get<NotFoundHandlers>()?.TryHandleAsync(http) ?? ValueTask.FromResult(false);

    public static bool HasAnswered(HttpContext http) => http.Items.ContainsKey(AnsweredKey);

    public static void AddLoaderFilter(EndpointBuilder builder)
    {
        // Wrap the app's filters, including route group filters, so the hook only sees the final loader result.
        builder.FilterFactories.Insert(0, static (_, next) => invocation =>
            invocation.HttpContext.Features.Get<NotFoundHandlers>() is { } handlers
                && invocation.HttpContext.GetEndpoint()?.Metadata.GetMetadata<PageRouteMetadata>() is { IsLoader: true }
                ? handlers.FilterLoaderAsync(invocation, next)
                : next(invocation));
    }

    private async ValueTask<object?> FilterLoaderAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var result = await next(invocation);
        if ((result is ITypedPageResult typed ? typed.Inner : result) is PageResult { ResultKind: PageResult.Kind.NotFound }
            && await TryHandleAsync(invocation.HttpContext))
        {
            return TypedResults.Empty;
        }

        return result;
    }

    private async ValueTask<bool> TryHandleAsync(HttpContext http)
    {
        foreach (var handler in _handlers)
        {
            if (await handler(http) is not { } answer)
            {
                continue;
            }

            var location = answer.Location is null ? null : PageRenderer.UnderBasePath(http, answer.Location);
            if (location is not null && !CanRedirect(http.Request, location))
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
            }

            http.Items[AnsweredKey] = true;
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

    private static bool CanRedirect(HttpRequest request, string location)
    {
        if (!IsRedirectLocation(location)
            || !Uri.TryCreate(request.GetEncodedUrl(), UriKind.Absolute, out var source)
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

        // Fragments do not reach the server. Compare the resolved paths with the same case and trailing-slash
        // tolerance as routing, but let a handler redirect to a different query on the same path.
        return !sameOrigin
            || !string.Equals(
                Uri.UnescapeDataString(source.AbsolutePath).TrimEnd('/'),
                Uri.UnescapeDataString(target.AbsolutePath).TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
            || source.GetComponents(UriComponents.Query, UriFormat.UriEscaped) != target.GetComponents(UriComponents.Query, UriFormat.UriEscaped);
    }
}

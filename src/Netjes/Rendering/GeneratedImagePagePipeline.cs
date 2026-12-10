using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using Netjes.Routing;

namespace Netjes.Rendering;

/// <summary>Runs a generated image's owning page through the app without sending a page response.</summary>
internal sealed class GeneratedImagePagePipeline : IStartupFilter
{
    internal static void Register(IServiceCollection services)
    {
        // Capture the pipeline before app middleware, including other startup filters and implicit authentication.
        if (!services.Any(service => service.ServiceType == typeof(IStartupFilter)
            && service.ImplementationType == typeof(GeneratedImagePagePipeline)))
        {
            services.Insert(0, ServiceDescriptor.Singleton<IStartupFilter, GeneratedImagePagePipeline>());
        }
    }

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> configure) => app =>
    {
        app.Use(next => http =>
        {
            http.Features.Set(new Entry(next, http.Request.Path));
            return next(http);
        });
        configure(app);
    };

    private sealed record Entry(RequestDelegate Invoke, PathString Path);
    private readonly record struct Answer(int Status, bool Private = true, string? CanonicalPath = null);

    internal static Task<(int Status, bool Private)> CheckAsync(
        HttpContext image, string path, GeneratedSocialImages.ImageRoute route)
    {
        if (image.Features.Get<Entry>() is not { } entry)
        {
            return Task.FromResult((StatusCodes.Status404NotFound, true));
        }

        // IHttpContextAccessor clears the previous context's holder when assigned. Don't share that holder (or
        // other ambient request state) with the probe. The host pipeline will establish its own ambient state.
        if (ExecutionContext.IsFlowSuppressed())
        {
            return Task.Run(CheckPageAsync, image.RequestAborted);
        }

        using var flow = ExecutionContext.SuppressFlow();
        return Task.Run(CheckPageAsync, image.RequestAborted);

        async Task<(int, bool)> CheckPageAsync()
        {
            var canonical = image.Request.PathBase.ToUriComponent() + path;
            var answer = await SendAsync(image, entry, canonical, new GeneratedImagePageProbe(route, image.Request.Path, path));
            if (answer.CanonicalPath is { } unprefixed)
            {
                answer = await SendAsync(image, entry, unprefixed, new GeneratedImagePageProbe(route, image.Request.Path, path));
            }

            return (answer.Status, answer.Private);
        }
    }

    private static async Task<Answer> SendAsync(HttpContext image, Entry entry, string target, GeneratedImagePageProbe probe)
    {
        var path = PathString.FromUriComponent(target);
        if (!path.StartsWithSegments(image.Request.PathBase, out var appPath))
        {
            return new(StatusCodes.Status404NotFound);
        }

        // Replay the part middleware moved from Path to PathBase. Keep any part that wasn't in the
        // incoming path in PathBase, including a prefix stripped by a proxy.
        var imagePath = image.Request.Path.Value!;
        var incomingPath = entry.Path.Value ?? "";
        var effectiveBase = image.Request.PathBase.Value ?? "";
        if (!incomingPath.EndsWith(imagePath, StringComparison.Ordinal))
        {
            return new(StatusCodes.Status404NotFound);
        }

        var consumed = incomingPath[..^imagePath.Length];
        if (!effectiveBase.EndsWith(consumed, StringComparison.Ordinal))
        {
            return new(StatusCodes.Status404NotFound);
        }

        var requestPath = new PathString(consumed) + appPath;
        await using var scope = image.RequestServices.CreateAsyncScope();
        var factory = scope.ServiceProvider.GetRequiredService<IHttpContextFactory>();
        IHeaderDictionary headers = new HeaderDictionary();
        headers.Host = image.Request.Headers.Host;
        if (image.Request.Headers.TryGetValue(HeaderNames.Cookie, out var cookie))
        {
            headers.Cookie = cookie;
        }

        if (image.Request.Headers.TryGetValue(HeaderNames.Authorization, out var authorization))
        {
            headers.Authorization = authorization;
        }

        var response = new ProbeResponse();
        var features = new FeatureCollection();
        features.Set(probe);
        features.Set<IHttpResponseFeature>(response);
        features.Set<IHttpResponseBodyFeature>(new ProbeBody(response));
        features.Set<IHttpRequestFeature>(new HttpRequestFeature
        {
            Method = HttpMethods.Get,
            Scheme = image.Request.Scheme,
            Protocol = image.Request.Protocol,
            PathBase = effectiveBase[..^consumed.Length],
            Path = requestPath.HasValue ? requestPath.Value! : "/",
            RawTarget = requestPath.ToUriComponent(),
            Headers = headers,
        });
        var http = factory.Create(features);
        try
        {
            http.RequestServices = scope.ServiceProvider;
            http.RequestAborted = image.RequestAborted;
            http.Connection.RemoteIpAddress = image.Connection.RemoteIpAddress;
            http.Connection.RemotePort = image.Connection.RemotePort;
            http.Connection.LocalIpAddress = image.Connection.LocalIpAddress;
            http.Connection.LocalPort = image.Connection.LocalPort;

            await entry.Invoke(http);
            http.RequestAborted.ThrowIfCancellationRequested();
            await response.StartAsync();
            var status = response.StartedStatus!.Value;
            if (status == StatusCodes.Status200OK && probe.Exists)
            {
                var privatePage = probe.Authenticated || GeneratedSocialImages.IsPrivate(http)
                    || response.Headers.ContainsKey(HeaderNames.SetCookie) || await probe.HasAccessPolicyAsync(http);
                return new(status, privatePage);
            }

            // Only Netjes's own default-locale canonicalization is followed. An app redirect is not a page response.
            if (status == StatusCodes.Status308PermanentRedirect && probe.CanonicalPath is { } canonical
                && response.Headers.Location == canonical)
            {
                return new(StatusCodes.Status404NotFound, CanonicalPath: canonical);
            }

            return new(status is StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden
                ? status : StatusCodes.Status404NotFound);
        }
        finally
        {
            try
            {
                await response.FinishAsync(scope.ServiceProvider.GetRequiredService<ILogger<GeneratedImagePagePipeline>>());
            }
            finally
            {
                factory.Dispose(http);
            }
        }
    }

    // Let middleware observe response start and register cleanup as usual, while the probe discards the body.
    private sealed class ProbeResponse : HttpResponseFeature
    {
        private readonly Stack<(Func<object, Task> Callback, object State)> _starting = new();
        private readonly Stack<(Func<object, Task> Callback, object State)> _completed = new();

        internal int? StartedStatus { get; private set; }
        public override bool HasStarted => StartedStatus.HasValue;

        public override void OnStarting(Func<object, Task> callback, object state)
        {
            if (HasStarted)
            {
                throw new InvalidOperationException("The response has already started.");
            }

            _starting.Push((callback, state));
        }

        public override void OnCompleted(Func<object, Task> callback, object state) => _completed.Push((callback, state));

        internal async Task StartAsync()
        {
            if (!HasStarted)
            {
                while (_starting.TryPop(out var entry))
                {
                    await entry.Callback(entry.State);
                }

                StartedStatus = StatusCode;
            }
        }

        internal async Task FinishAsync(ILogger logger)
        {
            while (_completed.TryPop(out var entry))
            {
                try
                {
                    await entry.Callback(entry.State);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "An OnCompleted callback failed for a generated image page request");
                }
            }
        }
    }

    private sealed class ProbeBody(ProbeResponse response) : StreamResponseBodyFeature(Stream.Null)
    {
        public override Task StartAsync(CancellationToken cancellationToken = default) => response.StartAsync();

        public override Task SendFileAsync(string path, long offset, long? count, CancellationToken cancellationToken = default) =>
            response.StartAsync();
    }
}

internal sealed class GeneratedImagePageProbe(GeneratedSocialImages.ImageRoute route, PathString imagePath, string pagePath)
{
    internal string? CanonicalPath { get; set; }
    internal bool Exists { get; private set; }
    internal bool Authenticated { get; private set; }
    private Endpoint? _page;

    internal static bool IsActive(HttpContext http) => http.Features.Get<GeneratedImagePageProbe>() is not null;

    internal bool OwnsPage(HttpContext http)
    {
        var endpoint = http.GetEndpoint();
        if (endpoint?.Metadata.GetMetadata<PageRouteMetadata>()?.Pattern is not { } pattern
            || http.RequestServices.GetRequiredService<IRouteTableProvider>().Current.Find(pattern) is not { IsFromTheApp: true } owner
            || !route.Image.AppliesTo(owner) || route.Image.At(owner).PagePathFor(imagePath) != pagePath)
        {
            return false;
        }

        _page = endpoint;
        return true;
    }

    internal void RecordPage(HttpContext http, string pattern, int status)
    {
        if (http.Response.HasStarted || _page is null || _page != http.GetEndpoint()
            || _page.Metadata.GetMetadata<PageRouteMetadata>()?.Pattern != pattern)
        {
            RecordNoPage(http, StatusCodes.Status404NotFound);
            return;
        }

        Authenticated = http.User.Identities.Any(identity => identity.IsAuthenticated);
        Exists = status == StatusCodes.Status200OK;
        http.Response.StatusCode = status;
    }

    internal void RecordNoPage(HttpContext http, int status)
    {
        Exists = false;
        if (!http.Response.HasStarted)
        {
            http.Response.StatusCode = status;
        }
    }

    // This is a cache classification only. The app pipeline has already made the access decision.
    internal async Task<bool> HasAccessPolicyAsync(HttpContext http) => _page?.Metadata is { } metadata
        && metadata.GetMetadata<IAllowAnonymous>() is null
        && (ConventionAuthorization.AsksForAuthorization(metadata)
            || http.RequestServices.GetService<IAuthorizationPolicyProvider>() is { } policies
                && await policies.GetFallbackPolicyAsync() is not null);
}

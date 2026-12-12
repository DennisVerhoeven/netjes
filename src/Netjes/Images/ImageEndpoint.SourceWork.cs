using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Netjes.Images;

internal static partial class ImageEndpoint
{
    // Also covers requests that never reach the handler, such as output-cache hits.
    internal static async Task CompleteSourceWorkAsync(HttpContext http, RequestDelegate next)
    {
        try
        {
            await next(http);
        }
        finally
        {
            FinishSourceWork(http);
        }
    }

    private static void TrackSourceWork(HttpContext http, SourceWork work)
    {
        http.Features.Set(work);
        // The output cache can write a body without calling the image handler.
        http.Response.OnStarting(static state =>
        {
            FinishSourceWork((HttpContext)state);
            return Task.CompletedTask;
        }, http);
    }

    private static void FinishSourceWork(HttpContext http)
    {
        if (http.Features.Get<SourceWork>() is { } work)
        {
            http.Features.Set<ResolvedImageSource>(null);
            http.Features.Set<SourceWork>(null);
            work.FinishInBackground();
        }
    }

    private sealed class SourceWork(AsyncServiceScope scope, SourceOperation metadata, ILogger logger)
    {
        private SourceOperation _operation = metadata;

        public IServiceProvider Services => scope.ServiceProvider;

        public void TakeStreamSlot(SourceOperation stream)
        {
            // Metadata has finished. The stream slot now bounds this scope and the buffered bytes.
            _operation.Dispose();
            _operation = stream;
        }

        public void FinishInBackground()
        {
            // Even the synchronous part of a source's disposal must not run on the request path.
            _ = Task.Run(async () =>
            {
                using var operation = _operation;
                await operation.ObservePendingAsync(logger);
                try
                {
                    await scope.DisposeAsync();
                }
                catch (Exception error)
                {
                    logger.LogWarning(error, "Image source scope disposal failed.");
                }
            });
        }
    }

    private sealed class SourceOperation(CancellationTokenSource timeout, CancellationToken aborted) : IDisposable
    {
        private readonly CancellationTokenSource _deadline = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, aborted);
        private Task? _pending;

        public RateLimitLease? Lease { get; set; }
        public CancellationToken Token => _deadline.Token;

        public async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> run)
        {
            var token = Token;
            var pending = Task.Run(() => run(token), token);
            _pending = pending;
            try
            {
                var result = await pending.WaitAsync(token);
                token.ThrowIfCancellationRequested();
                _pending = null;
                timeout.Dispose();
                return result;
            }
            catch when (!token.IsCancellationRequested)
            {
                // The request observed the error itself.
                _pending = null;
                throw;
            }
        }

        public async Task ObservePendingAsync(ILogger logger)
        {
            if (_pending is not { } pending)
            {
                return;
            }

            try
            {
                await pending;
            }
            catch (OperationCanceledException) when (_deadline.IsCancellationRequested)
            {
            }
            catch (Exception error)
            {
                logger.LogWarning(error, "Image source I/O failed after its request timed out or was canceled.");
            }
        }

        public void Dispose()
        {
            _deadline.Dispose();
            timeout.Dispose();
            Lease?.Dispose();
        }
    }
}

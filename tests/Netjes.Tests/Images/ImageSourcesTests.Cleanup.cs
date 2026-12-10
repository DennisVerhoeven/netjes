using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Netjes.Images;
using Netjes.Tests.Endpoints;

namespace Netjes.Tests.Images;

public partial class ImageSourcesTests
{
    public partial class BoundedSourceIo
    {
        public class SourceCleanup
        {
            [Fact(Timeout = 10_000)] // Watchdog for a deadlocked request. The source deadline uses the test clock.
            public async Task Timeout_AllowsTheNextRequestOnTheSameConnectionBeforeCleanupFinishes()
            {
                var ct = TestContext.Current.CancellationToken;
                using var cleanup = new Pause();
                var clock = new DeadlineClock();
                var source = new CleanupSource(cleanup);
                await using var app = await StartAsync(source, clock);
                using var client = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = 1 })
                {
                    BaseAddress = app.Client.BaseAddress,
                    DefaultRequestVersion = HttpVersion.Version11,
                    DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
                };
                try
                {
                    var pending = client.GetAsync(Url("/media/slow"), ct);
                    await cleanup.Entered.WaitAsync(ct);
                    clock.ExpireDeadline();

                    using var timeout = await pending;
                    Assert.Equal(HttpStatusCode.GatewayTimeout, timeout.StatusCode);
                    Assert.Contains("SourceTimeout", await timeout.Content.ReadAsStringAsync(ct));

                    using var next = await client.GetAsync("/ready", ct);
                    Assert.Equal(HttpStatusCode.OK, next.StatusCode);
                    Assert.Equal(Assert.Single(timeout.Headers.GetValues("X-Test-Connection")),
                        Assert.Single(next.Headers.GetValues("X-Test-Connection")));
                    Assert.False(cleanup.Finished.IsCompleted);
                    Assert.False(source.ScopeDisposed.IsCompleted);
                    Assert.True(source.Token.WaitHandle.WaitOne(0));
                }
                finally
                {
                    cleanup.Dispose();
                }

                await source.ScopeDisposed.WaitAsync(ct);
            }

            [Fact(Timeout = 10_000)] // Watchdog for a request stuck behind the aborted request's cache lock.
            public async Task ClientAbort_ReleasesTheCacheLockWhileCleanupStillHoldsTheStreamSlot()
            {
                var ct = TestContext.Current.CancellationToken;
                using var cleanup = new Pause();
                var source = new CleanupSource(cleanup);
                await using var app = await StartAsync(source, new DeadlineClock());
                using var disconnect = CancellationTokenSource.CreateLinkedTokenSource(ct);
                try
                {
                    var pending = app.Client.GetAsync(Url("/media/slow"), disconnect.Token);
                    await cleanup.Entered.WaitAsync(ct);
                    var aborted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    using var registration = source.Token.Register(() => aborted.SetResult());

                    await disconnect.CancelAsync();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
                    await aborted.Task.WaitAsync(ct);

                    using var second = await app.Client.GetAsync(Url("/media/slow"), ct);
                    Assert.Equal(HttpStatusCode.ServiceUnavailable, second.StatusCode);
                    Assert.NotNull(second.Headers.RetryAfter);
                    Assert.Contains("MaxSourceFetches", await second.Content.ReadAsStringAsync(ct));
                    Assert.Equal(2, source.Resolutions);
                    Assert.Equal(1, source.Opens);
                    Assert.False(cleanup.Finished.IsCompleted);
                    Assert.False(source.ScopeDisposed.IsCompleted);
                    Assert.True(source.Token.WaitHandle.WaitOne(0));
                }
                finally
                {
                    cleanup.Dispose();
                }

                await source.ScopeDisposed.WaitAsync(ct);
            }

            private static Task<TestApp> StartAsync(CleanupSource source, DeadlineClock clock) => TestApp.StartAsync(
                [],
                map: app => app.MapGet("/ready", () => "ready"),
                configure: options =>
                {
                    options.Images.MaxSourceFetches = 1;
                    options.Images.MaxQueue = 0;
                    options.Images.SourceTimeout = SourceLimit;
                },
                services: services => services.AddSingleton<TimeProvider>(clock)
                    .AddScoped<SourceLifetime>()
                    .AddNetjesImageSource("/media", "library", _ => source)
                    .AddOutputCache(),
                environment: "Testing",
                mode: NetjesMode.Development,
                kestrel: true,
                configureApp: app =>
                {
                    app.Use((http, next) =>
                    {
                        http.Response.Headers["X-Test-Connection"] = http.Connection.Id;
                        return next(http);
                    });
                    app.UseOutputCache();
                });

            private sealed class CleanupSource(Pause cleanup) : IImageSource
            {
                private readonly TaskCompletionSource _scopeDisposed = new(TaskCreationOptions.RunContinuationsAsynchronously);
                private int _resolutions;
                private int _opens;

                public Task ScopeDisposed => _scopeDisposed.Task;
                public CancellationToken Token { get; private set; }
                public int Resolutions => Volatile.Read(ref _resolutions);
                public int Opens => Volatile.Read(ref _opens);

                public ValueTask<ImageSourceResult> OpenAsync(PathString path, IServiceProvider services, CancellationToken cancellationToken)
                {
                    Interlocked.Increment(ref _resolutions);
                    return ValueTask.FromResult<ImageSourceResult>(new ImageSourceResult.Found(Png.Length, (_, ct) =>
                    {
                        Interlocked.Increment(ref _opens);
                        services.GetRequiredService<SourceLifetime>().Disposed = _scopeDisposed;
                        Token = ct;
                        return ValueTask.FromResult<Stream?>(new SlowDisposal(cleanup));
                    }, "1"));
                }
            }

            private sealed class SourceLifetime : IAsyncDisposable
            {
                public TaskCompletionSource? Disposed { get; set; }

                public ValueTask DisposeAsync()
                {
                    Disposed?.SetResult();
                    return ValueTask.CompletedTask;
                }
            }
        }
    }
}

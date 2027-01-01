using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Netjes.Images;
using Netjes.Tests.Endpoints;

namespace Netjes.Tests.Images;

public partial class ImageSourcesTests
{
    public partial class BoundedSourceIo
    {
        public class SourceResponseCleanup
        {
            [Fact(Timeout = 15_000)]
            public async Task CachedBodyWrite_DoesNotHoldTheMetadataSlot()
            {
                var ct = TestContext.Current.CancellationToken;
                using var write = new Pause();
                var source = new Source();
                await using var app = StartLimited(source, new DeadlineClock(), maxQueue: 1,
                    beforeOutputCache: app => app.Use(async (http, next) =>
                    {
                        if (!http.Request.Headers.ContainsKey("X-Pause-Body"))
                        {
                            await next(http);
                            return;
                        }

                        var body = http.Features.GetRequiredFeature<IHttpResponseBodyFeature>();
                        using var gated = new GatedBody(body, write);
                        http.Response.Body = gated;
                        try
                        {
                            await next(http);
                        }
                        finally
                        {
                            http.Features.Set(body);
                        }
                    }));
                using var warm = await GetAsync(app, "/media/photo");
                Assert.Equal(HttpStatusCode.OK, warm.StatusCode);

                using var request = new HttpRequestMessage(HttpMethod.Get, Url("/media/photo"));
                request.Headers.Add("X-Pause-Body", "1");
                var pending = app.Client.SendAsync(request, ct);
                try
                {
                    await write.Entered.WaitAsync(ct);
                    Assert.False(pending.IsCompleted);
                    Assert.Equal(1, source.Reads);

                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    limit.CancelAfter(TimeSpan.FromSeconds(5));
                    using var other = await app.Client.GetAsync(Url("/media/other"), limit.Token);
                    Assert.Equal(HttpStatusCode.OK, other.StatusCode);
                    Assert.Equal(Png, await other.Content.ReadAsByteArrayAsync(ct));
                    Assert.Equal(2, source.Reads);
                    Assert.False(write.Finished.IsCompleted);
                }
                finally
                {
                    write.Dispose();
                    using var hit = await pending;
                    Assert.Equal(HttpStatusCode.OK, hit.StatusCode);
                    Assert.Equal(Png, await hit.Content.ReadAsByteArrayAsync(ct));
                }
            }

            [Fact(Timeout = 10_000)]
            public async Task SuccessfulResponse_LeavesTheStreamSlotWithStalledScopeDisposal()
            {
                var ct = TestContext.Current.CancellationToken;
                using var disposal = new Pause();
                var otherResolutions = 0;
                var source = new DelegatingSource((path, services, _) =>
                {
                    if (path == "/slow")
                    {
                        services.GetRequiredService<SlowScopeDisposal>();
                    }
                    else if (path == "/other")
                    {
                        Interlocked.Increment(ref otherResolutions);
                    }

                    return ValueTask.FromResult<ImageSourceResult>(FromBytes(Png));
                });
                await using var app = Start(services => services
                    .AddScoped(_ => new SlowScopeDisposal(disposal))
                    .AddNetjesImageSource("/media", "library", _ => source)
                    .Configure<NetjesOptions>(options =>
                    {
                        options.Images.MaxSourceFetches = 1;
                        options.Images.MaxQueue = 0;
                    }));
                try
                {
                    using var success = await GetAsync(app, "/media/slow");
                    Assert.Equal(HttpStatusCode.OK, success.StatusCode);
                    Assert.Equal(Png, await success.Content.ReadAsByteArrayAsync(ct));
                    await disposal.Entered.WaitAsync(ct);

                    using var busy = await GetAsync(app, "/media/other");
                    Assert.Equal(HttpStatusCode.ServiceUnavailable, busy.StatusCode);
                    Assert.NotNull(busy.Headers.RetryAfter);
                    Assert.Contains("MaxSourceFetches", await busy.Content.ReadAsStringAsync(ct));
                    Assert.Equal(1, Volatile.Read(ref otherResolutions)); // Metadata succeeded; the stream slot is busy.
                    Assert.False(disposal.Finished.IsCompleted);
                }
                finally
                {
                    disposal.Dispose();
                }

                await disposal.Finished.WaitAsync(ct);
            }

            private sealed class SlowScopeDisposal(Pause gate) : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => new(gate.WaitAsync(CancellationToken.None));
            }

            private sealed class GatedBody(IHttpResponseBodyFeature body, Pause gate) : Stream
            {
                public override bool CanRead => false;
                public override bool CanSeek => false;
                public override bool CanWrite => true;
                public override long Length => throw new NotSupportedException();
                public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
                public override void Flush() => throw new NotSupportedException();
                public override Task FlushAsync(CancellationToken cancellationToken) => body.Stream.FlushAsync(cancellationToken);
                public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
                public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
                public override void SetLength(long value) => throw new NotSupportedException();
                public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
                public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
                    WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

                public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
                {
                    // Run OnStarting, then simulate a client that won't accept the body yet.
                    await body.StartAsync(cancellationToken);
                    await gate.WaitAsync(cancellationToken);
                    await body.Stream.WriteAsync(buffer, cancellationToken);
                }
            }
        }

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

            [Fact(Timeout = 10_000)]
            public async Task ClientAbort_DoesNotCancelAnotherReaderOfTheSameCacheMiss()
            {
                var ct = TestContext.Current.CancellationToken;
                using var cleanup = new Pause();
                var source = new CleanupSource(cleanup);
                var producer = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
                await using var app = await StartAsync(source, new DeadlineClock(), producer);
                using var disconnect = CancellationTokenSource.CreateLinkedTokenSource(ct);
                try
                {
                    var first = app.Client.GetAsync(Url("/media/slow"), disconnect.Token);
                    await cleanup.Entered.WaitAsync(ct);
                    var waiting = app.Client.GetAsync(Url("/media/slow"), ct);
                    await source.SecondLookup.WaitAsync(ct);

                    await disconnect.CancelAsync();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
                    using var second = await waiting;
                    Assert.Equal(HttpStatusCode.ServiceUnavailable, second.StatusCode);
                    Assert.NotNull(second.Headers.RetryAfter);
                    Assert.Contains("MaxSourceFetches", await second.Content.ReadAsStringAsync(ct));
                    Assert.Equal(1, source.Opens);
                    Assert.False(cleanup.Finished.IsCompleted);
                    // Even if the second lookup joined just too late to share the task, the cache
                    // must see a completed producer, never the first reader's cancellation.
                    await producer.Task.Unwrap().WaitAsync(ct);
                }
                finally
                {
                    cleanup.Dispose();
                }

                await source.ScopeDisposed.WaitAsync(ct);
            }

            private static Task<TestApp> StartAsync(CleanupSource source, DeadlineClock clock,
                TaskCompletionSource<Task>? producer = null) => TestApp.StartAsync(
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
                    if (producer is not null)
                    {
                        app.Use((http, next) =>
                        {
                            var task = next(http);
                            producer.TrySetResult(task);
                            return task;
                        });
                    }
                });

            private sealed class CleanupSource(Pause cleanup) : IImageSource
            {
                private readonly TaskCompletionSource _scopeDisposed = new(TaskCreationOptions.RunContinuationsAsynchronously);
                private readonly TaskCompletionSource _secondLookup = new(TaskCreationOptions.RunContinuationsAsynchronously);
                private int _resolutions;
                private int _opens;

                public Task ScopeDisposed => _scopeDisposed.Task;
                public Task SecondLookup => _secondLookup.Task;
                public CancellationToken Token { get; private set; }
                public int Resolutions => Volatile.Read(ref _resolutions);
                public int Opens => Volatile.Read(ref _opens);

                public ValueTask<ImageSourceResult> OpenAsync(PathString path, IServiceProvider services, CancellationToken cancellationToken)
                {
                    if (Interlocked.Increment(ref _resolutions) == 2)
                    {
                        _secondLookup.SetResult();
                    }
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

using System.Collections.Concurrent;
using System.Net;
using System.Threading.RateLimiting;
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
        private static readonly TimeSpan SourceLimit = TimeSpan.FromMinutes(1);

        [Fact]
        public async Task WarmCache_StillBoundsMetadataLookup()
        {
            using var pause = new Pause();
            var calls = 0;
            var source = new DelegatingSource(async (_, _, ct) =>
            {
                if (Interlocked.Increment(ref calls) == 2)
                {
                    await pause.WaitAsync(ct);
                }

                return FromBytes(Png);
            });
            await using var app = StartLimited(source, new DeadlineClock(), maxQueue: 1);
            using var warm = await GetAsync(app, "/media/photo");
            Assert.Equal(HttpStatusCode.OK, warm.StatusCode);

            var pending = GetAsync(app, "/media/photo");
            try
            {
                await pause.Entered.WaitAsync(TimeSpan.FromSeconds(10), Ct);
                var waiting = QueueSlot(app.Services.GetRequiredService<ImageSlots>().SourceMetadata);
                using var full = await GetAsync(app, "/media/photo");
                Assert.Equal(HttpStatusCode.ServiceUnavailable, full.StatusCode);
                Assert.NotNull(full.Headers.RetryAfter);
                Assert.Equal(2, Volatile.Read(ref calls));
                await AssertLocalAndPrivateWorkAsync(app);

                pause.Dispose();
                using var completed = await pending;
                Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
                using var released = await waiting.WaitAsync(Ct);
                Assert.True(released.IsAcquired);
            }
            finally
            {
                pause.Dispose();
                using var completed = await pending;
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task StalledStream_DoesNotTakeAProcessingSlot(bool stallOpening)
        {
            using var pause = new Pause();
            var ordinary = new Source();
            await using var app = StartLimited(StalledStream(pause, stallOpening, ordinary), new DeadlineClock(), maxQueue: 1);
            var pending = GetAsync(app, "/media/slow");
            try
            {
                await pause.Entered.WaitAsync(TimeSpan.FromSeconds(10), Ct);
                await AssertLocalAndPrivateWorkAsync(app);
                var waiting = QueueSlot(app.Services.GetRequiredService<ImageSlots>().SourceStreams);
                using var overflow = await GetAsync(app, "/media/other");
                Assert.Equal(HttpStatusCode.ServiceUnavailable, overflow.StatusCode);
                Assert.NotNull(overflow.Headers.RetryAfter);
                Assert.Equal(0, ordinary.Reads);

                pause.Dispose();
                using var completed = await pending;
                Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
                using (var released = await waiting.WaitAsync(Ct))
                {
                    Assert.True(released.IsAcquired);
                }

                using var recovered = await GetAsync(app, "/media/other");
                Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
                Assert.Equal(1, ordinary.Reads);
            }
            finally
            {
                pause.Dispose();
                using var completed = await pending;
            }
        }

        [Theory]
        [InlineData("metadata")]
        [InlineData("open")]
        [InlineData("read")]
        public async Task SourceTimeout_CancelsTheStalledOperation(string stage)
        {
            using var pause = new Pause();
            var clock = new DeadlineClock();
            var source = stage == "metadata"
                ? new DelegatingSource(async (_, _, ct) =>
                {
                    await pause.WaitAsync(ct);
                    return FromBytes(Png);
                })
                : StalledStream(pause, stage == "open", new Source());
            await using var app = StartLimited(source, clock);
            var pending = GetAsync(app, "/media/slow");
            try
            {
                await pause.Entered.WaitAsync(TimeSpan.FromSeconds(10), Ct);
                clock.ExpireDeadline();

                using var timedOut = await pending.WaitAsync(TimeSpan.FromSeconds(10), Ct);
                Assert.Equal(HttpStatusCode.GatewayTimeout, timedOut.StatusCode);
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pause.Finished);
            }
            finally
            {
                pause.Dispose();
                using var completed = await pending;
            }
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(0)]
        [InlineData(1)]
        public async Task StalledDisposal_ReturnsOnlyATimeout_AndKeepsItsStreamSlot(int lengthDelta)
        {
            using var cleanup = new Pause();
            var clock = new DeadlineClock();
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var opens = 0;
            CancellationToken openerToken = default;
            var source = new DelegatingSource((_, _, _) => ValueTask.FromResult<ImageSourceResult>(
                new ImageSourceResult.Found(Png.Length + lengthDelta, (_, ct) =>
                {
                    if (Interlocked.Increment(ref opens) != 1)
                    {
                        return ValueTask.FromResult<Stream?>(new MemoryStream(Png));
                    }

                    openerToken = ct;
                    return ValueTask.FromResult<Stream?>(new SlowDisposal(cleanup));
                }, "1")));
            var observed = 0;
            await using var app = StartLimited(source, clock, app => app.Use((http, next) =>
            {
                if (http.Request.Query["url"] == "/media/slow" && Interlocked.Exchange(ref observed, 1) == 0)
                {
                    http.Response.OnStarting(() => { started.SetResult(); return Task.CompletedTask; });
                    http.Response.OnCompleted(() => { finished.SetResult(); return Task.CompletedTask; });
                }

                return next(http);
            }), maxQueue: 1);
            var pending = GetAsync(app, "/media/slow");
            try
            {
                await cleanup.Entered.WaitAsync(TimeSpan.FromSeconds(10), Ct);
                Assert.False(started.Task.IsCompleted);
                clock.ExpireDeadline();

                using var timedOut = await pending.WaitAsync(TimeSpan.FromSeconds(5), Ct);
                Assert.Equal(HttpStatusCode.GatewayTimeout, timedOut.StatusCode);
                Assert.Contains("SourceTimeout", await timedOut.Content.ReadAsStringAsync(Ct));
                await finished.Task.WaitAsync(Ct);
                Assert.False(cleanup.Finished.IsCompleted);
                Assert.True(openerToken.WaitHandle.WaitOne(0));

                var waiting = QueueSlot(app.Services.GetRequiredService<ImageSlots>().SourceStreams);
                using var full = await GetAsync(app, "/media/slow").WaitAsync(TimeSpan.FromSeconds(5), Ct);
                Assert.Equal(HttpStatusCode.ServiceUnavailable, full.StatusCode);
                Assert.NotNull(full.Headers.RetryAfter);
                Assert.Equal(1, Volatile.Read(ref opens));
                await AssertLocalAndPrivateWorkAsync(app);

                cleanup.Dispose();
                using (var released = await waiting.WaitAsync(Ct))
                {
                    Assert.True(released.IsAcquired);
                }

                using var recovered = await GetAsync(app, "/media/other");
                Assert.Equal(lengthDelta == 0 ? HttpStatusCode.OK : HttpStatusCode.BadRequest, recovered.StatusCode);
                Assert.Equal(2, Volatile.Read(ref opens));
            }
            finally
            {
                cleanup.Dispose();
                using var completed = await pending;
            }
        }

        // Fill the queue while the operation is gated, then use the queued lease to observe its release.
        private static Task<RateLimitLease> QueueSlot(ConcurrencyLimiter limiter)
        {
            var waiting = limiter.AcquireAsync(1, Ct);
            Assert.False(waiting.IsCompleted);
            return waiting.AsTask();
        }

        private static DelegatingSource StalledStream(Pause pause, bool stallOpening, Source ordinary) =>
            new((path, services, ct) => path != "/slow"
                ? ordinary.OpenAsync(path, services, ct)
                : ValueTask.FromResult<ImageSourceResult>(new ImageSourceResult.Found(Png.Length, async (_, cancellation) =>
                {
                    if (stallOpening)
                    {
                        await pause.WaitAsync(cancellation);
                        return new MemoryStream(Png);
                    }

                    // This stream stalls on the EOF probe, not the declared bytes.
                    return new SlowEndOfStream(pause);
                }, "1")));

        private static CacheTagTestApp StartLimited(
            IImageSource source, DeadlineClock clock, Action<IApplicationBuilder>? beforeOutputCache = null, int maxQueue = 0)
        {
            var app = new CacheTagTestApp(["public/picture.png"], endpoints => endpoints.MapGet("/file-preview", async (HttpContext http) =>
            {
                var result = await http.RequestServices.GetRequiredService<IImageTransformer>()
                    .TransformAsync(new ImageSource(Png, "image/png"), new ImageRequest(64), http, http.RequestAborted);
                return result is ImageTransformResult.Success(var image)
                    ? Results.Bytes(image.Content.ToArray(), image.ContentType)
                    : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }), services => services.AddSingleton<TimeProvider>(clock)
                .AddNetjesImageSource("/media", "library", _ => source).Configure<NetjesOptions>(options =>
            {
                options.Images.MaxConcurrency = 1;
                options.Images.MaxSourceFetches = 1;
                options.Images.MaxQueue = maxQueue;
                options.Images.SourceTimeout = SourceLimit;
            }), beforeOutputCache: beforeOutputCache);
            WritePublicFile(app);
            return app;
        }

        private static async Task AssertLocalAndPrivateWorkAsync(CacheTagTestApp app)
        {
            using var local = await GetAsync(app, "/picture.png");
            using var preview = await app.Client.GetAsync("/file-preview", Ct);
            Assert.Equal(HttpStatusCode.OK, local.StatusCode);
            Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        }

        private sealed class Pause : IDisposable
        {
            private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public Task Entered => _entered.Task;
            public Task Finished => _finished.Task;

            public async Task WaitAsync(CancellationToken ct)
            {
                _entered.TrySetResult();
                try
                {
                    await _released.Task.WaitAsync(ct);
                    _finished.TrySetResult();
                }
                catch (OperationCanceledException)
                {
                    _finished.TrySetCanceled(ct);
                    throw;
                }
            }

            public void Dispose() => _released.TrySetResult();
        }

        // The tests fire the one-shot deadline only after the operation has reached its gate.
        private sealed class DeadlineClock : TimeProvider
        {
            private readonly ConcurrentDictionary<DeadlineTimer, byte> _active = new();

            public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            {
                Assert.Equal(SourceLimit, dueTime);
                Assert.Equal(Timeout.InfiniteTimeSpan, period);
                var timer = new DeadlineTimer(this, () => callback(state));
                _active.TryAdd(timer, 0);
                return timer;
            }

            public void ExpireDeadline() => Assert.Single(_active.Keys).Fire();

            private sealed class DeadlineTimer(DeadlineClock clock, Action callback) : ITimer
            {
                public void Fire()
                {
                    if (clock._active.TryRemove(this, out _))
                    {
                        callback();
                    }
                }

                public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
                public void Dispose() => clock._active.TryRemove(this, out _);
                public ValueTask DisposeAsync()
                {
                    Dispose();
                    return ValueTask.CompletedTask;
                }
            }
        }

        private sealed class SlowEndOfStream(Pause pause) : MemoryStream(Png, writable: false)
        {
            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                if (Position == Length)
                {
                    await pause.WaitAsync(cancellationToken);
                }

                return await base.ReadAsync(buffer, cancellationToken);
            }
        }

        private sealed class SlowDisposal(Pause pause) : MemoryStream(Png, writable: false)
        {
            public override async ValueTask DisposeAsync()
            {
                await pause.WaitAsync(CancellationToken.None);
                await base.DisposeAsync();
            }
        }
    }
}

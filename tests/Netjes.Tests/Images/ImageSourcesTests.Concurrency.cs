using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Netjes.Images;
using Netjes.Tests.Endpoints;

namespace Netjes.Tests.Images;

public partial class ImageSourcesTests
{
    public class BoundedSourceIo
    {
        [Fact]
        public async Task WarmCache_StillBoundsMetadataLookupAndAppliesItsDeadline()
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
            await using var app = StartLimited(source);
            using var warm = await GetAsync(app, "/media/photo");
            Assert.Equal(HttpStatusCode.OK, warm.StatusCode);

            var pending = GetAsync(app, "/media/photo");
            try
            {
                await pause.Entered.WaitAsync(TimeSpan.FromSeconds(10), Ct);
                using var full = await GetAsync(app, "/media/photo");
                Assert.Equal(HttpStatusCode.ServiceUnavailable, full.StatusCode);
                Assert.NotNull(full.Headers.RetryAfter);
                Assert.Equal(2, Volatile.Read(ref calls));
                await AssertLocalAndPrivateWorkAsync(app);

                using var timedOut = await pending.WaitAsync(TimeSpan.FromSeconds(5), Ct);
                Assert.Equal(HttpStatusCode.GatewayTimeout, timedOut.StatusCode);
                using var recovered = await GetAsync(app, "/media/photo");
                Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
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
        public async Task StalledStream_DoesNotTakeAProcessingSlot_AndIsCanceled(bool stallOpening)
        {
            using var pause = new Pause();
            var ordinaryOpens = 0;
            var source = new DelegatingSource((path, _, _) =>
            {
                var result = new ImageSourceResult.Found(Png.Length, async (_, ct) =>
                {
                    if (path != "/slow")
                    {
                        Interlocked.Increment(ref ordinaryOpens);
                        return new MemoryStream(Png);
                    }

                    if (stallOpening)
                    {
                        await pause.WaitAsync(ct);
                        return new MemoryStream(Png);
                    }

                    // This stream stalls on the EOF probe, not the declared bytes.
                    return new SlowEndOfStream(pause);
                }, "1");
                return ValueTask.FromResult<ImageSourceResult>(result);
            });
            await using var app = StartLimited(source);
            var pending = GetAsync(app, "/media/slow");
            try
            {
                await pause.Entered.WaitAsync(TimeSpan.FromSeconds(10), Ct);
                await AssertLocalAndPrivateWorkAsync(app);
                using var overflow = await GetAsync(app, "/media/other");
                Assert.Equal(HttpStatusCode.ServiceUnavailable, overflow.StatusCode);
                Assert.NotNull(overflow.Headers.RetryAfter);
                Assert.Equal(0, Volatile.Read(ref ordinaryOpens));

                using var timedOut = await pending.WaitAsync(TimeSpan.FromSeconds(5), Ct);
                Assert.Equal(HttpStatusCode.GatewayTimeout, timedOut.StatusCode);
                using var recovered = await GetAsync(app, "/media/other");
                Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
                Assert.Equal(1, Volatile.Read(ref ordinaryOpens));
            }
            finally
            {
                pause.Dispose();
                using var completed = await pending;
            }
        }

        private static CacheTagTestApp StartLimited(IImageSource source)
        {
            var app = new CacheTagTestApp(["public/picture.png"], endpoints => endpoints.MapGet("/file-preview", async (HttpContext http) =>
            {
                var result = await http.RequestServices.GetRequiredService<IImageTransformer>()
                    .TransformAsync(new ImageSource(Png, "image/png"), new ImageRequest(64), http, http.RequestAborted);
                return result is ImageTransformResult.Success(var image)
                    ? Results.Bytes(image.Content.ToArray(), image.ContentType)
                    : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }), services => services.AddNetjesImageSource("/media", "library", _ => source).Configure<NetjesOptions>(options =>
            {
                options.Images.MaxConcurrency = 1;
                options.Images.MaxSourceFetches = 1;
                options.Images.MaxQueue = 0;
                options.Images.SourceTimeout = TimeSpan.FromSeconds(2);
            }));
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

            public Task Entered => _entered.Task;

            public Task WaitAsync(CancellationToken ct)
            {
                _entered.TrySetResult();
                return _released.Task.WaitAsync(ct);
            }

            public void Dispose() => _released.TrySetResult();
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
    }
}

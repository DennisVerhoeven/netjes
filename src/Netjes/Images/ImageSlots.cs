using System.Threading.RateLimiting;

namespace Netjes.Images;

/// <summary>
/// The image endpoint's slots, each pool with <see cref="NetjesImageOptions.MaxQueue"/> requests waiting, oldest first.
/// </summary>
internal sealed class ImageSlots(NetjesContext context) : IDisposable
{
    /// <summary>Processing an image (including reads from local disk): <see cref="NetjesImageOptions.MaxConcurrency"/> at once.</summary>
    public ConcurrencyLimiter Processing { get; } = Create(context.Options.Images.MaxConcurrency, context.Options.Images);

    /// <summary>
    /// Fetching a remote image, held until it is processed: <see cref="NetjesImageOptions.MaxRemoteFetches"/> at once.
    /// A slow host fills these, not the ones local images need, and fetched sources waiting to be processed stay bounded too.
    /// </summary>
    public ConcurrencyLimiter Fetching { get; } = Create(context.Options.Images.MaxRemoteFetches, context.Options.Images);

    /// <summary>Resolving registered-source metadata, held until a stream slot takes over or the source scope closes.</summary>
    public ConcurrencyLimiter SourceMetadata { get; } = Create(context.Options.Images.MaxSourceFetches, context.Options.Images);

    /// <summary>Reading a registered-source stream, held through processing and cleanup to bound buffered images and open scopes.</summary>
    public ConcurrencyLimiter SourceStreams { get; } = Create(context.Options.Images.MaxSourceFetches, context.Options.Images);

    private static ConcurrencyLimiter Create(int permits, NetjesImageOptions options) => new(new ConcurrencyLimiterOptions
    {
        PermitLimit = Math.Max(1, permits),
        QueueLimit = Math.Max(0, options.MaxQueue),
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
    });

    public void Dispose()
    {
        Processing.Dispose();
        Fetching.Dispose();
        SourceMetadata.Dispose();
        SourceStreams.Dispose();
    }
}

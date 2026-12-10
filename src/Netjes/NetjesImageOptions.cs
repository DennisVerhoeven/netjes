namespace Netjes;

/// <summary>The <c>&lt;Image&gt;</c> component's optimization endpoint. Binds from <c>Netjes:Images</c>.</summary>
public sealed class NetjesImageOptions
{
    internal static readonly int[] DefaultWidths = [16, 32, 48, 64, 96, 128, 256, 384, 640, 750, 828, 1080, 1200, 1920, 2048, 3840];
    internal static readonly int[] DefaultQualities = [75];

    /// <summary>
    /// The widths the endpoint produces and the component builds <c>srcset</c> from. Default: Next.js's device and
    /// image sizes. Configured widths replace the defaults (they start empty so configuration binding does not add to them).
    /// </summary>
    public int[] Widths { get; set; } = [];

    /// <summary>
    /// Hosts remote images may come from: <c>images.example.com</c>, or <c>*.example.com</c> for its subdomains.
    /// Nothing else is fetched, and redirects are never followed.
    /// </summary>
    public string[] RemoteHosts { get; set; } = [];

    /// <summary>Fetch remote images over https only. Default true.</summary>
    public bool RemoteRequireHttps { get; set; } = true;

    /// <summary>Ports remote images may come from besides the scheme's default (443, or 80 for http).</summary>
    public int[] RemotePorts { get; set; } = [];

    /// <summary>How long fetching a remote image may take, headers and body together.</summary>
    public TimeSpan RemoteTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Separate deadlines for registered-source metadata and for opening, reading and disposing its stream.
    /// Both include the wait for their slot.
    /// </summary>
    public TimeSpan SourceTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>The largest source image the endpoint or transformer accepts.</summary>
    public long MaxSourceBytes { get; set; } = 20 * 1024 * 1024;

    /// <summary>
    /// How many images are processed at once (default one per CPU). A local file is read inside this slot.
    /// </summary>
    public int MaxConcurrency { get; set; } = Environment.ProcessorCount;

    /// <summary>
    /// How many remote images are fetched at once (default 16). These slots are separate from
    /// <see cref="MaxConcurrency"/>'s: a fetch waits on the network, and a slow host must not hold the slots local
    /// images need. A fetch keeps its slot until its image is processed, so fetched sources take at most this many
    /// times <see cref="MaxSourceBytes"/>.
    /// </summary>
    public int MaxRemoteFetches { get; set; } = 16;

    /// <summary>
    /// How many registered-source metadata lookups and, separately, how many source streams run at once (default 16
    /// per pool). A metadata slot stays held until the stream takes over or the source scope closes.
    /// Stream slots stay held through processing and source cleanup, even after timeout or disconnect.
    /// </summary>
    public int MaxSourceFetches { get; set; } = 16;

    /// <summary>
    /// How many requests may wait in each image slot pool (default 1000). Past this the endpoint answers 503 with
    /// <c>Retry-After</c>.
    /// </summary>
    public int MaxQueue { get; set; } = 1000;

    /// <summary>How long the output cache keeps an optimized image. Clients must revalidate registered-source images.</summary>
    public TimeSpan CacheDuration { get; set; } = TimeSpan.FromDays(7);

    /// <summary>The quality used when a request names none (1–100).</summary>
    public int DefaultQuality { get; set; } = 75;

    /// <summary>
    /// The qualities the endpoint accepts besides <see cref="DefaultQuality"/> (Next.js's <c>images.qualities</c>);
    /// the component rounds to the nearest. Default <c>[75]</c>; configured ones replace it.
    /// </summary>
    public int[] Qualities { get; set; } = [];
    /// <summary>The aspect cuts the endpoint accepts, e.g. <c>16:9</c>. Empty by default.</summary>
    public string[] Aspects { get; set; } = [];

    /// <summary>Serve SVG files from the public optimizer (unprocessed, sandboxed). The private transformer does not accept SVG.</summary>
    public bool AllowSvg { get; set; }

    /// <summary>
    /// The endpoint's path. It is used with one leading slash and none trailing (<c>img-opt/</c> becomes <c>/img-opt</c>),
    /// and other spellings of it are refused.
    /// </summary>
    public string Path { get; set; } = "/_netjes/image";
}

using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Netjes.Tests.Endpoints;

/// <summary>
/// The streams of <see cref="BufferingProxyTests"/> through nginx itself, with gzip on, as an app's nginx in front of it
/// may be configured: the check that <see cref="BufferingProxy"/> buffers where nginx does. nginx runs in Docker on the
/// host's network (Linux only), in front of the app on Kestrel. With Netjes's headers the first part arrives while the
/// endpoint waits, still gzip-encoded (nginx compresses and flushes each part); with the app's
/// <c>X-Accel-Buffering: yes</c>, nginx holds the response until the endpoint has ended.
/// </summary>
[Trait("Category", "Docker")]
public sealed class NginxProxyTests : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// On every container these tests start, so that what a killed test host left behind can be found:
    /// <c>docker ps -a --filter label=netjes-test-nginx</c>.
    /// </summary>
    private const string Label = "netjes-test-nginx";

    private string? _container;

    public static TheoryData<string> Kinds => [StreamingUpstream.EventStream, StreamingUpstream.Document];

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task FirstPart_ReachesTheClientGzipped_WhileTheEndpointWaits(string kind)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "nginx runs on the host's network, which Docker has on Linux only.");
        await using var upstream = await StreamingUpstream.StartAsync(kind, appBuffers: false);
        using var client = await StartNginxAsync(upstream.Address);

        var (response, body) = await upstream.FirstPartAsync(client);
        using (response)
        {
            Assert.False(upstream.Done.Task.IsCompleted);
            Assert.Equal(["gzip"], response.Content.Headers.ContentEncoding);
            upstream.Release.SetResult();
            await body.UntilAsync(upstream.Last, StreamingUpstream.Bound, "The rest of the stream did not arrive");
        }
    }

    /// <summary>
    /// How long the control gives nginx to pass on a first part it already has. Showing that nginx holds a part takes a
    /// window of time, as no signal says it did not send one; without buffering, nginx passes the part on at once (the
    /// case above reads it while the endpoint waits), far within this window.
    /// </summary>
    private static readonly TimeSpan Hold = TimeSpan.FromSeconds(2);

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task AppThatAsksForBuffering_IsHeldUntilTheEndpointEnds(string kind)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "nginx runs on the host's network, which Docker has on Linux only.");
        await using var upstream = await StreamingUpstream.StartAsync(kind, appBuffers: true);
        using var client = await StartNginxAsync(upstream.Address);

        var reading = upstream.FirstPartAsync(client, Hold + StreamingUpstream.Bound);
        await upstream.FirstWritten.Task.WaitAsync(StreamingUpstream.Bound, Ct);
        if (await Task.WhenAny(reading, Task.Delay(Hold, Ct)) == reading)
        {
            using var early = (await reading).Response;
            Assert.Fail("nginx passed the first part on while the endpoint waited: it did not buffer the response.");
        }

        // The endpoint ends, and only then does the first part reach the client.
        upstream.Release.SetResult();
        var (response, body) = await reading;
        using (response)
        {
            Assert.True(upstream.Done.Task.IsCompleted);
            Assert.Equal(["gzip"], response.Content.Headers.ContentEncoding);
            await body.UntilAsync(upstream.Last, StreamingUpstream.Bound, "The rest of the stream did not arrive");
        }
    }

    /// <summary>
    /// Starts nginx in front of <paramref name="upstream"/> with the configuration of the measurements in ADR 0080 and
    /// returns a client of it that accepts gzip and decompresses nothing.
    /// </summary>
    private async Task<HttpClient> StartNginxAsync(Uri upstream)
    {
        var port = FreePort();
        var config = $$"""
            events {}
            http {
              gzip on;
              gzip_proxied any;
              gzip_min_length 0;
              gzip_types text/plain text/css application/json application/javascript text/event-stream application/x-ndjson;
              server {
                listen 127.0.0.1:{{port}};
                location / { proxy_pass http://127.0.0.1:{{upstream.Port}}; proxy_http_version 1.1; }
              }
            }
            """;
        // The configuration goes in through the environment, so no file of the host is mounted into the container.
        var run = await DockerAsync(
            "run", "--rm", "-d", "--network", "host", "--label", Label, "-e", "NGINX_CONF=" + config,
            "nginx:1.27-alpine", "sh", "-c", "printf '%s' \"$NGINX_CONF\" > /etc/nginx/nginx.conf && exec nginx -g 'daemon off;'");
        _container = ContainerId(run.Stdout)
            ?? throw new InvalidOperationException(
                $"docker run printed no container ID. Find the container with docker ps -a --filter label={Label}.\n{run}");
        await ListeningAsync(port);
        return new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.None,
            UseCookies = false,
            AllowAutoRedirect = false,
            UseProxy = false,
        }) { BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = Timeout.InfiniteTimeSpan };
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <summary>Waits until nginx accepts connections: a container gives no signal of that.</summary>
    private async Task ListeningAsync(int port)
    {
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                using var socket = new TcpClient();
                await socket.ConnectAsync(IPAddress.Loopback, port, Ct);
                return;
            }
            catch (SocketException) when (deadline.Elapsed < TimeSpan.FromSeconds(30))
            {
                await Task.Delay(50, Ct);
            }
            catch (SocketException)
            {
                var logs = await DockerAsync(check: false, "logs", _container!);
                Assert.Fail($"nginx did not listen on {port.ToString(CultureInfo.InvariantCulture)} within 30 s:\n{logs}");
            }
        }
    }

    /// <summary>Removes the container, and fails the test when that does not work, so that no container is left behind unseen.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await DockerAsync("rm", "-f", _container);
        }
    }

    /// <summary>
    /// The ID that <c>docker run -d</c> prints on stdout as its last line, or null when there is none. Only stdout holds
    /// it: on a machine without the image, the pull's messages go to stderr.
    /// </summary>
    internal static string? ContainerId(string stdout)
    {
        var last = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
        return last is not null && Regex.IsMatch(last, "^[0-9a-f]{12,64}$") ? last : null;
    }

    [Theory]
    [InlineData("46e93d275c12a1b2c3d4e5f60718293a4b5c6d7e8f9012345678901234567890\n", "46e93d275c12a1b2c3d4e5f60718293a4b5c6d7e8f9012345678901234567890")]
    [InlineData("46e93d275c12\r\n", "46e93d275c12")]
    [InlineData("", null)]
    [InlineData("Unable to find image 'nginx:1.27-alpine' locally\n", null)]
    public void ContainerId_IsTheLastLineOfStdout_WhenItIsAnId(string stdout, string? expected) =>
        Assert.Equal(expected, ContainerId(stdout));

    private static Task<DockerResult> DockerAsync(params string[] args) => DockerAsync(check: true, args);

    /// <summary>What a <c>docker</c> command printed, each stream on its own.</summary>
    private sealed record DockerResult(string Stdout, string Stderr)
    {
        public override string ToString() => Stdout + Stderr;
    }

    /// <summary>
    /// Runs <c>docker</c> to its end, within five minutes, and returns its output. <c>docker run</c> pulls the image
    /// first on a machine that does not have it yet, such as a fresh CI runner.
    /// </summary>
    private static async Task<DockerResult> DockerAsync(bool check, params string[] args)
    {
        var start = new ProcessStartInfo("docker")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        await process.WaitForExitAsync(deadline.Token);
        var (stdout, stderr) = (await output, await error);
        if (check && process.ExitCode != 0)
        {
            Assert.Fail($"docker {string.Join(' ', args)} exited with {process.ExitCode}:\n{stdout}{stderr}");
        }

        return new DockerResult(stdout, stderr);
    }
}

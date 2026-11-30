using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Netjes.Tests.Endpoints;

/// <summary>
/// A reverse proxy on Kestrel (port 0) that buffers as nginx with <c>gzip on</c> does (ADR 0080): when the client
/// accepts gzip, the response's type is one nginx would compress, the app sent no <c>Content-Encoding</c> and no
/// <c>X-Accel-Buffering: no</c>, it reads the whole response from the app before it sends anything, headers included.
/// Otherwise it copies and flushes each read. It does not compress: only when it sends is what the tests observe.
/// <c>NginxProxyTests</c> checks the same cases against nginx itself.
/// </summary>
internal sealed class BufferingProxy : IAsyncDisposable
{
    /// <summary>The types the nginx configuration of NginxProxyTests compresses (<c>gzip_types</c>, and <c>text/html</c>, which nginx always does).</summary>
    private static readonly string[] Compressed =
        ["text/html", "text/plain", "text/css", "application/json", "application/javascript", "text/event-stream", "application/x-ndjson"];

    /// <summary>Hop-by-hop headers, and nginx's own, which it never passes on (<c>proxy_hide_header</c>'s defaults).</summary>
    private static readonly string[] NotForwarded = ["Transfer-Encoding", "Connection", "Keep-Alive", "X-Accel-Buffering"];

    private readonly WebApplication _app;
    private readonly HttpClient _upstream;
    private readonly ConcurrentQueue<string> _buffered = new();

    private BufferingProxy(WebApplication app, HttpClient upstream, HttpClient client)
    {
        _app = app;
        _upstream = upstream;
        Client = client;
    }

    /// <summary>A client of the proxy, which decompresses nothing and keeps no cookies.</summary>
    public HttpClient Client { get; }

    /// <summary>The paths of the responses the proxy held until they ended.</summary>
    public IReadOnlyList<string> Buffered => [.. _buffered];

    public static async Task<BufferingProxy> StartAsync(Uri upstream)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var upstreamClient = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.None,
            UseCookies = false,
            AllowAutoRedirect = false,
            UseProxy = false,
        }) { BaseAddress = upstream, Timeout = Timeout.InfiniteTimeSpan };
        var app = builder.Build();
        BufferingProxy? proxy = null;
        app.Run(http => proxy!.ForwardAsync(http));
        await app.StartAsync(TestContext.Current.CancellationToken);
        var client = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.None,
            UseCookies = false,
            AllowAutoRedirect = false,
        }) { BaseAddress = new Uri(app.Urls.First()), Timeout = Timeout.InfiniteTimeSpan };
        proxy = new BufferingProxy(app, upstreamClient, client);
        return proxy;
    }

    private async Task ForwardAsync(HttpContext http)
    {
        var request = new HttpRequestMessage(new HttpMethod(http.Request.Method), http.Request.Path + http.Request.QueryString);
        foreach (var (name, values) in http.Request.Headers)
        {
            if (!name.Equals("Host", StringComparison.OrdinalIgnoreCase))
            {
                request.Headers.TryAddWithoutValidation(name, (IEnumerable<string?>)values);
            }
        }

        using var response = await _upstream.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, http.RequestAborted);
        var buffers = Buffers(http.Request, response);
        http.Response.StatusCode = (int)response.StatusCode;
        foreach (var (name, values) in response.Headers.Concat(response.Content.Headers))
        {
            if (!NotForwarded.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                http.Response.Headers[name] = values.ToArray();
            }
        }

        await using var body = await response.Content.ReadAsStreamAsync(http.RequestAborted);
        if (buffers)
        {
            using var whole = new MemoryStream();
            await body.CopyToAsync(whole, http.RequestAborted);
            _buffered.Enqueue(http.Request.Path.Value!);
            await http.Response.Body.WriteAsync(whole.ToArray(), http.RequestAborted);
            return;
        }

        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await body.ReadAsync(buffer, http.RequestAborted)) > 0)
        {
            await http.Response.Body.WriteAsync(buffer.AsMemory(0, read), http.RequestAborted);
            await http.Response.Body.FlushAsync(http.RequestAborted);
        }
    }

    /// <summary>Whether nginx with gzip on would hold this response until it ends, as measured (ADR 0080).</summary>
    private static bool Buffers(HttpRequest request, HttpResponseMessage response)
    {
        var acceptsGzip = request.Headers.AcceptEncoding.ToString().Contains("gzip", StringComparison.OrdinalIgnoreCase);
        var compressible = response.Content.Headers.ContentType?.MediaType is { } type
            && Compressed.Contains(type, StringComparer.OrdinalIgnoreCase);
        var encoded = response.Content.Headers.ContentEncoding.Count > 0;
        var unbuffered = response.Headers.TryGetValues("X-Accel-Buffering", out var values)
            && values.Any(v => v.Equals("no", StringComparison.OrdinalIgnoreCase));
        return acceptsGzip && compressible && !encoded && !unbuffered;
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        _upstream.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

/// <summary>What a client of a proxy reads: the body as text, up to a marker, as it arrives.</summary>
internal sealed class ArrivingText(Stream body)
{
    private readonly System.Text.Decoder _decoder = System.Text.Encoding.UTF8.GetDecoder();
    private readonly System.Text.StringBuilder _text = new();

    public string Text => _text.ToString();

    /// <summary>Reads until the text holds <paramref name="marker"/>, and fails with <paramref name="reason"/> when it has not within <paramref name="bound"/>.</summary>
    public async Task UntilAsync(string marker, TimeSpan bound, string reason)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(bound);
        var bytes = new byte[4096];
        var chars = new char[4096];
        try
        {
            while (!_text.ToString().Contains(marker, StringComparison.Ordinal))
            {
                var read = await body.ReadAsync(bytes, deadline.Token);
                Assert.True(read > 0, $"The body ended before '{marker}': {_text}");
                _text.Append(chars, 0, _decoder.GetChars(bytes, 0, read, chars, 0));
            }
        }
        catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
        {
            Assert.Fail($"{reason} ('{marker}' not read within {bound.TotalSeconds} s; read so far: '{_text}')");
        }
    }
}

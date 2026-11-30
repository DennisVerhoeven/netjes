using System.IO.Pipelines;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Netjes.Tests.Endpoints;

/// <summary>
/// Streamed responses through a proxy that buffers as nginx with gzip on does (<see cref="BufferingProxy"/>): the first
/// part of each stream reaches the client while the endpoint is still waiting for the test, which lets it go on only
/// once the client has read that part. With the app's <c>X-Accel-Buffering: yes</c>, the same endpoint's response is
/// held until it ends.
/// </summary>
public class BufferingProxyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Kinds => [StreamingUpstream.EventStream, StreamingUpstream.Document, StreamingUpstream.Payload];

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task FirstPart_ReachesTheClient_WhileTheEndpointWaits(string kind)
    {
        await using var upstream = await StreamingUpstream.StartAsync(kind, appBuffers: false);
        await using var proxy = await BufferingProxy.StartAsync(upstream.Address);

        var (response, body) = await upstream.FirstPartAsync(proxy.Client);
        using (response)
        {
            Assert.False(upstream.Done.Task.IsCompleted);
            upstream.Release.SetResult();
            await body.UntilAsync(upstream.Last, StreamingUpstream.Bound, "The rest of the stream did not arrive");
        }

        Assert.Empty(proxy.Buffered);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task AppThatAsksForBuffering_IsHeldUntilTheEndpointEnds(string kind)
    {
        await using var upstream = await StreamingUpstream.StartAsync(kind, appBuffers: true);
        await using var proxy = await BufferingProxy.StartAsync(upstream.Address);
        // The endpoint runs to its end by itself.
        upstream.Release.SetResult();

        using var response = await proxy.Client.SendAsync(upstream.Request(), HttpCompletionOption.ResponseHeadersRead, Ct);

        // Not even the headers were sent before the endpoint was done.
        Assert.True(upstream.Done.Task.IsCompleted);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains(upstream.First, text);
        Assert.Contains(upstream.Last, text);
        Assert.Equal([upstream.Path], proxy.Buffered);
    }
}

/// <summary>
/// An app on Kestrel (port 0) with one stream of each kind Netjes sends or passes on: a hand-written event stream (no
/// <c>Content-Encoding</c>, unlike <c>TypedResults.ServerSentEvents</c>, whose <c>identity</c> alone stops nginx
/// buffering and would hide a missing header), a streamed document and an NDJSON payload with a deferred value. Each
/// sends its first part, then waits for <see cref="Release"/> before it sends the rest. <see cref="Done"/> is set once
/// the endpoint has returned. With <c>appBuffers</c>, the app sets <c>X-Accel-Buffering: yes</c> before Netjes runs.
/// </summary>
internal sealed class StreamingUpstream : IAsyncDisposable
{
    public const string EventStream = "event-stream";
    public const string Document = "document";
    public const string Payload = "payload";

    /// <summary>How long a test waits for a part of the body: only the bound of a failure.</summary>
    public static readonly TimeSpan Bound = TimeSpan.FromSeconds(10);

    /// <summary>How long an endpoint waits for <see cref="Release"/>: longer than <see cref="Bound"/>, so a test fails on its own read first.</summary>
    private static readonly TimeSpan EndpointBound = TimeSpan.FromSeconds(60);

    private readonly TestApp _app;
    private readonly string _kind;

    private StreamingUpstream(TestApp app, string kind)
    {
        _app = app;
        _kind = kind;
    }

    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Set once the event stream or the document has written and flushed its first part.</summary>
    public TaskCompletionSource FirstWritten { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Uri Address => _app.Client.BaseAddress!;

    public string Path => _kind == EventStream ? "/events" : "/";

    /// <summary>Text the first part holds.</summary>
    public string First => _kind switch
    {
        EventStream => "data: 1\n\n",
        Document => "<body>shell",
        _ => "}\n",
    };

    /// <summary>Text only the rest holds.</summary>
    public string Last => _kind switch
    {
        EventStream => "data: 2\n\n",
        Document => "<p>later</p>",
        _ => "\"id\":\"d0\"",
    };

    public static async Task<StreamingUpstream> StartAsync(string kind, bool appBuffers)
    {
        StreamingUpstream? upstream = null;
        var app = await TestApp.StartAsync(
            ["app/page.tsx"],
            configure: o => o.StreamTimeout = TimeSpan.FromMinutes(2),
            configureApp: a => a.Use(async (http, next) =>
            {
                if (appBuffers)
                {
                    http.Response.Headers["X-Accel-Buffering"] = "yes";
                }

                await next(http);
                upstream!.Done.TrySetResult();
            }),
            map: a =>
            {
                a.MapGet("/events", async (HttpContext http) =>
                {
                    http.Response.ContentType = "text/event-stream";
                    await http.Response.WriteAsync("data: 1\n\n", http.RequestAborted);
                    await http.Response.Body.FlushAsync(http.RequestAborted);
                    upstream!.FirstWritten.TrySetResult();
                    await upstream.Release.Task.WaitAsync(EndpointBound, http.RequestAborted);
                    await http.Response.WriteAsync("data: 2\n\n", http.RequestAborted);
                });
                a.MapPageLoader("/", () => Page.Props(new { Title = "t", Later = Page.Defer(LaterAsync(upstream!.Release.Task)) }));
            },
            kestrel: true);
        upstream = new StreamingUpstream(app, kind);
        app.Renderer.StreamHandler = (_, _) => Task.FromResult(upstream.DocumentStream());
        return upstream;
    }

    private static async Task<int> LaterAsync(Task release)
    {
        await release.WaitAsync(EndpointBound);
        return 3;
    }

    /// <summary>What the sidecar would stream: the shell, then, once released, the deferred part.</summary>
    private Stream DocumentStream()
    {
        var pipe = new Pipe();
        _ = Task.Run(async () =>
        {
            try
            {
                await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes("<!DOCTYPE html><html><body>shell"));
                FirstWritten.TrySetResult();
                await Release.Task.WaitAsync(EndpointBound);
                await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes("<p>later</p></body></html>"));
                await pipe.Writer.CompleteAsync();
            }
            catch (Exception failure)
            {
                await pipe.Writer.CompleteAsync(failure);
            }
        });
        return pipe.Reader.AsStream();
    }

    /// <summary>The request for this kind's stream, from a client that accepts gzip, as browsers do.</summary>
    public HttpRequestMessage Request()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, Path);
        request.Headers.AcceptEncoding.ParseAdd("gzip");
        if (_kind == EventStream)
        {
            request.Headers.Accept.ParseAdd("text/event-stream");
        }
        else if (_kind == Payload)
        {
            request.Headers.Add(NetjesHeaders.Data, "1");
        }

        return request;
    }

    /// <summary>
    /// Sends <see cref="Request"/> and reads up to the end of the first part, within <paramref name="bound"/> (by default
    /// <see cref="Bound"/>), decompressing as it reads when the response is gzip-encoded.
    /// </summary>
    public async Task<(HttpResponseMessage Response, ArrivingText Body)> FirstPartAsync(HttpClient client, TimeSpan? bound = null)
    {
        var within = bound ?? Bound;
        const string Reason = "The first part did not reach the client while the endpoint waited: the proxy held the response";
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(Request(), HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken)
                .WaitAsync(within, TestContext.Current.CancellationToken);
        }
        catch (TimeoutException)
        {
            Assert.Fail($"{Reason} (no headers within {within.TotalSeconds} s)");
            throw;
        }

        var stream = await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken);
        var gzip = response.Content.Headers.ContentEncoding.Contains("gzip", StringComparer.OrdinalIgnoreCase);
        var body = new ArrivingText(gzip ? new System.IO.Compression.GZipStream(stream, System.IO.Compression.CompressionMode.Decompress) : stream);
        await body.UntilAsync(First, within, Reason);
        return (response, body);
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}

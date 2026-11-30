using System.Net.Sockets;
using System.Text;

namespace Netjes.Tests.Endpoints;

/// <summary>The status and headers of an answer to a request sent with <see cref="RawRequests.SendAsync"/>.</summary>
internal sealed record RawAnswer(int Status, IReadOnlyDictionary<string, string> Headers, string Body)
{
    /// <summary>The <c>Location</c> header, or a redirect payload's location, which the client router follows.</summary>
    public string? Location => Headers.GetValueOrDefault("Location") ?? PayloadLocation;

    private string? PayloadLocation
    {
        get
        {
            // A client navigation's answer is JSON: a redirect payload, or a page's, which is no redirect. A body that
            // does not parse fails the test rather than pass as no redirect.
            if (Headers.GetValueOrDefault("Content-Type")?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) != true)
            {
                return null;
            }

            var payload = System.Text.Json.Nodes.JsonNode.Parse(Body);
            return (string?)payload?["kind"] == "redirect" ? (string?)payload["location"] : null;
        }
    }
}

/// <summary>
/// Requests whose target goes out exactly as written, to an app started with <c>kestrel: true</c>: HttpClient would
/// normalise <c>//evil.example</c> or <c>/\evil</c> before sending them.
/// </summary>
internal static class RawRequests
{
    public static async Task<RawAnswer> SendAsync(TestApp app, string method, string target, params string[] headers)
    {
        var ct = TestContext.Current.CancellationToken;
        var server = app.Client.BaseAddress!;
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(server.Host, server.Port, ct);
        await using var stream = tcp.GetStream();
        var head = new StringBuilder($"{method} {target} HTTP/1.1\r\nHost: {server.Authority}\r\nConnection: close\r\n");
        foreach (var header in headers)
        {
            head.Append(header).Append("\r\n");
        }

        await stream.WriteAsync(Encoding.ASCII.GetBytes(head.Append("\r\n").ToString()), ct);
        using var reader = new StreamReader(stream, Encoding.ASCII);
        var text = await reader.ReadToEndAsync(ct);
        var headEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        var lines = text[..headEnd].Split("\r\n");
        // A header sent on several lines, such as Vary, is one value.
        return new RawAnswer(
            int.Parse(lines[0].Split(' ')[1], System.Globalization.CultureInfo.InvariantCulture),
            lines.Skip(1).Select(line => line.Split(':', 2)).GroupBy(h => h[0], StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => string.Join(", ", g.Select(h => h[1].Trim())), StringComparer.OrdinalIgnoreCase),
            Dechunked(lines, text[(headEnd + 4)..]));
    }

    /// <summary>The body as sent, its chunks joined when it came in chunks.</summary>
    private static string Dechunked(string[] head, string body)
    {
        if (!head.Any(line => line.StartsWith("Transfer-Encoding:", StringComparison.OrdinalIgnoreCase) && line.Contains("chunked", StringComparison.OrdinalIgnoreCase)))
        {
            return body;
        }

        var result = new StringBuilder();
        var at = 0;
        while (true)
        {
            var sizeEnd = body.IndexOf("\r\n", at, StringComparison.Ordinal);
            var size = Convert.ToInt32(body[at..sizeEnd].Split(';')[0].Trim(), 16);
            if (size == 0)
            {
                return result.ToString();
            }

            result.Append(body, sizeEnd + 2, size);
            at = sizeEnd + 2 + size + 2;
        }
    }

    /// <summary>
    /// The answer is no redirect, or one to a path on this site, by its header or its payload: as sent, and as a client
    /// that decodes it would read it.
    /// </summary>
    public static void AssertStaysOnTheSite(string sent, RawAnswer answer)
    {
        if (answer.Location is not { } location)
        {
            return;
        }

        foreach (var spelling in new[] { location, Uri.UnescapeDataString(location) })
        {
            Assert.True(Page.IsLocalUrl(spelling), $"{sent} went to {location}");
            Assert.False(spelling.StartsWith("//", StringComparison.Ordinal) || spelling.StartsWith("/\\", StringComparison.Ordinal), $"{sent} went to {location}");
        }

        // A browser reads a backslash as a slash; escaped (%5C), it stays a character of the segment.
        Assert.DoesNotContain('\\', location);
    }
}

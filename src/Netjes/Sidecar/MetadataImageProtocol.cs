using System.Buffers;
using System.Net.Http;
using System.Text.Json;
using Netjes.Rendering;

namespace Netjes.Sidecar;

internal sealed record MetadataImageRequest(string File, IReadOnlyDictionary<string, object?>? Params = null, object? Props = null);
internal sealed record MetadataImageInfo(int Width, int Height, string ContentType, string? Alt);
internal sealed record MetadataImageResponse(int Status, byte[]? Bytes);

internal interface IMetadataImageRenderer
{
    Task<MetadataImageInfo?> ImageInfoAsync(string file, CancellationToken cancellationToken);
    Task<MetadataImageResponse> RenderImageAsync(MetadataImageRequest request, int limit, JsonSerializerOptions json, CancellationToken cancellationToken);
}

internal static class MetadataImageProtocol
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal const string Png = "image/png";

    internal static async Task<byte[]> ReadAsync(HttpContent content, int limit, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength > limit)
        {
            throw new SsrRenderException("The generated image response is too large.", null);
        }

        await using var body = await content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            while (true)
            {
                var count = await body.ReadAsync(chunk.AsMemory(0, Math.Min(chunk.Length, limit + 1 - (int)buffer.Length)), cancellationToken);
                if (count == 0)
                {
                    return buffer.ToArray();
                }

                if (buffer.Length + count > limit)
                {
                    throw new SsrRenderException("The generated image response is too large.", null);
                }

                buffer.Write(chunk, 0, count);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }
    }
}

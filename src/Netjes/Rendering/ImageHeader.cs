using System.Buffers.Binary;
using System.Globalization;

namespace Netjes.Rendering;

/// <summary>
/// The <c>sizes</c> of an icon link, read from the image's own header: a PNG's IHDR, an ICO's directory (where 0 means
/// 256), a JPEG's start of frame, a GIF's logical screen, and <c>any</c> for an SVG. A file that is truncated or not what its extension says
/// gets none, and nothing here throws.
/// </summary>
internal static class ImageHeader
{
    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <param name="bytes">The file, or at least its start (a JPEG's frame can come after its metadata).</param>
    /// <param name="extension">The file's extension with its dot, in lower case: <c>.png</c>, <c>.ico</c>, <c>.jpg</c>, <c>.jpeg</c>, <c>.gif</c> or <c>.svg</c>.</param>
    public static string? SizesOf(ReadOnlySpan<byte> bytes, string extension) => extension switch
    {
        ".png" => Png(bytes),
        ".gif" => Gif(bytes),
        ".ico" => Ico(bytes),
        ".jpg" or ".jpeg" => Jpeg(bytes),
        ".svg" => "any",
        _ => null,
    };

    private static string? Png(ReadOnlySpan<byte> bytes)
    {
        // The signature, then the IHDR chunk first: its length (13), its type, the width and the height, the rest of its 13
        // bytes and its CRC. A file cut short inside it is not read.
        if (bytes.Length < 33 || !bytes[..8].SequenceEqual(PngSignature) || BinaryPrimitives.ReadInt32BigEndian(bytes[8..]) != 13
            || !bytes[12..16].SequenceEqual("IHDR"u8))
        {
            return null;
        }

        return Size(BinaryPrimitives.ReadInt32BigEndian(bytes[16..]), BinaryPrimitives.ReadInt32BigEndian(bytes[20..]));
    }

    private static string? Gif(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 13 && (bytes[..6].SequenceEqual("GIF87a"u8) || bytes[..6].SequenceEqual("GIF89a"u8))
            ? Size(BinaryPrimitives.ReadUInt16LittleEndian(bytes[6..]), BinaryPrimitives.ReadUInt16LittleEndian(bytes[8..]))
            : null;

    private static string? Ico(ReadOnlySpan<byte> bytes)
    {
        // ICONDIR: reserved 0, type 1 (an icon), the entry count; then 16 bytes per entry, its width and height first.
        if (bytes.Length < 6 || BinaryPrimitives.ReadUInt16LittleEndian(bytes) != 0 || BinaryPrimitives.ReadUInt16LittleEndian(bytes[2..]) != 1)
        {
            return null;
        }

        var count = BinaryPrimitives.ReadUInt16LittleEndian(bytes[4..]);
        if (count == 0 || bytes.Length < 6 + 16 * count)
        {
            return null;
        }

        var sizes = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            var entry = bytes.Slice(6 + 16 * i, 16);
            var size = Size(entry[0] == 0 ? 256 : entry[0], entry[1] == 0 ? 256 : entry[1])!;
            if (!sizes.Contains(size))
            {
                sizes.Add(size);
            }
        }

        return string.Join(' ', sizes);
    }

    private static string? Jpeg(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 4 || bytes[0] != 0xFF || bytes[1] != 0xD8)
        {
            return null;
        }

        var at = 2;
        while (at + 1 < bytes.Length)
        {
            if (bytes[at] != 0xFF)
            {
                return null;
            }

            // Any number of fill bytes may come before a marker.
            var marker = bytes[at + 1];
            if (marker == 0xFF)
            {
                at++;
                continue;
            }

            at += 2;
            // Markers without a length: TEM, the restart markers, and the start and end of the image.
            if (marker is 0x01 or (>= 0xD0 and <= 0xD9))
            {
                if (marker == 0xD9)
                {
                    return null;
                }

                continue;
            }

            if (at + 2 > bytes.Length)
            {
                return null;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(bytes[at..]);
            if (length < 2)
            {
                return null;
            }

            // A start of frame (SOF0-SOF15 but DHT, JPG and DAC): its length, its precision, the height, the width, the
            // component count and three bytes per component, all of it in the file, and a length that is just that.
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                return length < 8 || at + length > bytes.Length || bytes[at + 7] == 0 || length != 8 + 3 * bytes[at + 7]
                    ? null
                    : Size(BinaryPrimitives.ReadUInt16BigEndian(bytes[(at + 5)..]), BinaryPrimitives.ReadUInt16BigEndian(bytes[(at + 3)..]));
            }

            // The start of scan: the image data follows, and no frame came before it.
            if (marker == 0xDA)
            {
                return null;
            }

            at += length;
        }

        return null;
    }

    private static string? Size(int width, int height) =>
        width > 0 && height > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{width}x{height}")
            : null;
}

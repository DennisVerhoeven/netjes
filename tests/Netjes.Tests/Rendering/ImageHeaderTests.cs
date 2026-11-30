using Netjes.Rendering;

namespace Netjes.Tests.Rendering;

/// <summary>The <c>sizes</c> of an icon link, read from the file's own header; a file that cannot be read has none.</summary>
public class ImageHeaderTests
{
    internal static byte[] Png(int width, int height)
    {
        var bytes = new byte[33];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' }.CopyTo(bytes, 0);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16), width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20), height);
        return bytes;
    }

    private static byte[] WithIhdrLength(byte[] png, int length)
    {
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(8), length);
        return png;
    }

    /// <summary>The <see cref="Jpeg"/> fixture with another component count in its frame, which keeps its length.</summary>
    private static byte[] WithComponentCount(byte[] jpeg, byte count)
    {
        jpeg[30] = count;
        return jpeg;
    }

    internal static byte[] Ico(params (int Width, int Height)[] entries)
    {
        var bytes = new byte[6 + 16 * entries.Length];
        bytes[2] = 1; // an icon
        bytes[4] = (byte)entries.Length;
        for (var i = 0; i < entries.Length; i++)
        {
            bytes[6 + 16 * i] = (byte)(entries[i].Width == 256 ? 0 : entries[i].Width);
            bytes[6 + 16 * i + 1] = (byte)(entries[i].Height == 256 ? 0 : entries[i].Height);
        }

        return bytes;
    }

    /// <summary>A JPEG with an APP0 segment before its start of frame, as cameras and encoders write them.</summary>
    internal static byte[] Jpeg(byte sof, int width, int height) =>
    [
        0xFF, 0xD8,
        0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0,
        // Fill bytes before a marker are allowed.
        0xFF, 0xFF, sof, 0x00, 0x11, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 0x03,
        1, 0x22, 0, 2, 0x11, 1, 3, 0x11, 1,
        0xFF, 0xD9,
    ];

    [Fact]
    public void Png_IsReadFromItsIhdr() => Assert.Equal("180x180", ImageHeader.SizesOf(Png(180, 180), ".png"));

    [Fact]
    public void Png_WithAnotherWidthAndHeight_GivesBoth() => Assert.Equal("32x16", ImageHeader.SizesOf(Png(32, 16), ".png"));

    [Fact]
    public void Ico_WithOneEntry_GivesItsSize() => Assert.Equal("32x32", ImageHeader.SizesOf(Ico((32, 32)), ".ico"));

    [Fact]
    public void Ico_WithSeveralEntries_GivesEachSizeOnce() =>
        Assert.Equal("16x16 32x32 48x48", ImageHeader.SizesOf(Ico((16, 16), (32, 32), (48, 48), (32, 32)), ".ico"));

    [Fact]
    public void Ico_ZeroInTheDirectory_Means256() => Assert.Equal("256x256", ImageHeader.SizesOf(Ico((256, 256)), ".ico"));

    [Fact]
    public void Jpeg_Baseline_IsReadFromSof0() => Assert.Equal("180x120", ImageHeader.SizesOf(Jpeg(0xC0, 180, 120), ".jpg"));

    [Fact]
    public void Jpeg_Progressive_IsReadFromSof2() => Assert.Equal("640x480", ImageHeader.SizesOf(Jpeg(0xC2, 640, 480), ".jpeg"));

    [Fact]
    public void Svg_IsAny() => Assert.Equal("any", ImageHeader.SizesOf("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8.ToArray(), ".svg"));

    public static TheoryData<string, byte[]> Unreadable => new()
    {
        { ".png", [] },
        { ".png", Png(32, 32)[..20] },
        { ".png", "not a png at all, just text"u8.ToArray() },
        { ".png", Png(0, 32) },
        // The width and the height are there, but the IHDR chunk is cut short.
        { ".png", Png(32, 32)[..24] },
        { ".png", WithIhdrLength(Png(32, 32), 12) },
        // It ends before the IHDR chunk's CRC.
        { ".png", Png(32, 16)[..30] },
        { ".ico", [0, 0, 1, 0] },
        { ".ico", Ico((32, 32))[..10] },
        { ".ico", [0, 0, 1, 0, 0, 0] },
        { ".ico", "garbage that is long enough"u8.ToArray() },
        { ".jpg", [0xFF, 0xD8] },
        { ".jpg", Jpeg(0xC0, 32, 32)[..24] },
        { ".jpg", [0xFF, 0xD8, 0xFF, 0xE0, 0xFF, 0xFF] },
        // A frame whose length says it ends before its dimensions, and one cut short before its stated end.
        { ".jpg", [0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x05, 0x08, 0x00, 0x10, 0x00, 0x20, 0x03, 0xFF, 0xD9] },
        { ".jpg", Jpeg(0xC0, 32, 16)[..30] },
        // A frame of three components whose length leaves no room for their descriptors.
        { ".jpg", [0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x08, 0x08, 0x00, 0x10, 0x00, 0x20, 0x03, 0xFF, 0xD9] },
        { ".jpg", [0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x08, 0x08, 0x00, 0x10, 0x00, 0x20, 0x00, 0xFF, 0xD9] },
        // A frame that says two components and has the length and descriptors of three.
        { ".jpg", WithComponentCount(Jpeg(0xC0, 180, 120), 2) },
        // A frame whose length leaves out its own dimensions, with the bytes after it in the file.
        { ".jpg", [0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x02, 0x08, 0x00, 0x10, 0x00, 0x20, 0x03, 0xFF, 0xD9] },
        { ".jpeg", "garbage that is long enough"u8.ToArray() },
        { ".gif", Png(32, 32) },
    };

    [Theory]
    [MemberData(nameof(Unreadable))]
    public void TruncatedOrGarbage_GivesNoSizes(string extension, byte[] bytes) => Assert.Null(ImageHeader.SizesOf(bytes, extension));
}

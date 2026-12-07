using System.Buffers.Binary;
using System.Text;
using Lumora.Core.Application.Features.Files;
using Xunit;

namespace Lumora.Core.Tests;

/// <summary>2026-12-07: uploaded photos lose their GPS position and other hidden details, and still show the same.</summary>
public sealed class ImageMetadataTests
{
    private static readonly byte[] Gps = "GPS-21.0285N-105.8542E"u8.ToArray();

    [Fact]
    public void A_jpeg_loses_exif_xmp_iptc_and_comments_but_keeps_jfif_colour_rotation_and_pixels()
    {
        var app0 = Segment(0xE0, [.. "JFIF\0"u8, 1, 2, 0, 0, 1, 0, 1, 0, 0]);
        var exif = Segment(0xE1, ExifWithOrientationAndGps(orientation: 6, littleEndian: true));
        var xmp = Segment(0xE1, [.. "http://ns.adobe.com/xap/1.0/\0"u8, .. Gps]);
        var icc = Segment(0xE2, [.. "ICC_PROFILE\0"u8, 1, 1, .. "colour"u8]);
        var iptc = Segment(0xED, [.. "Photoshop 3.0\0"u8, .. Gps]);
        var comment = Segment(0xFE, Gps);
        var dqt = Segment(0xDB, [0, .. Enumerable.Repeat((byte)1, 64)]);
        byte[] scan = [0xFF, 0xDA, 0x00, 0x08, 1, 1, 0, 0, 0x3F, 0, 0x12, 0x34, 0xFF, 0x00, 0x56, 0xFF, 0xD9];
        byte[] jpeg = [0xFF, 0xD8, .. app0, .. exif, .. xmp, .. icc, .. iptc, .. comment, .. dqt, .. scan];

        var clean = ImageMetadata.Strip(jpeg, "image/jpeg");

        Assert.Equal(-1, clean.AsSpan().IndexOf(Gps));
        byte[] expected = [0xFF, 0xD8, .. app0, .. ImageMetadataOrientation(6), .. icc, .. dqt, .. scan];
        Assert.Equal(expected, clean);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Big_and_little_endian_exif_give_the_same_rotation(bool littleEndian)
    {
        byte[] jpeg = [0xFF, 0xD8, .. Segment(0xE1, ExifWithOrientationAndGps(8, littleEndian)), 0xFF, 0xD9];
        var clean = ImageMetadata.Strip(jpeg, "image/jpeg");
        Assert.Equal([0xFF, 0xD8, .. ImageMetadataOrientation(8), 0xFF, 0xD9], clean);
    }

    [Fact]
    public void An_upright_photo_keeps_no_exif_at_all()
    {
        byte[] jpeg = [0xFF, 0xD8, .. Segment(0xE1, ExifWithOrientationAndGps(1, true)), 0xFF, 0xD9];
        Assert.Equal([0xFF, 0xD8, 0xFF, 0xD9], ImageMetadata.Strip(jpeg, "image/jpeg"));
    }

    [Fact]
    public void Clean_or_unreadable_files_come_back_as_the_same_array()
    {
        byte[] clean = [0xFF, 0xD8, .. Segment(0xDB, [0, 1, 2]), 0xFF, 0xD9];
        Assert.Same(clean, ImageMetadata.Strip(clean, "image/jpeg"));
        byte[] truncated = [0xFF, 0xD8, 0xFF, 0xE1, 0x10, 0x00, 1, 2];
        Assert.Same(truncated, ImageMetadata.Strip(truncated, "image/jpeg"));
        byte[] noEnd = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. Chunk("tEXt", Gps)];
        Assert.Same(noEnd, ImageMetadata.Strip(noEnd, "image/png"));
        Assert.Same(Gps, ImageMetadata.Strip(Gps, "application/pdf"));
    }

    [Fact]
    public void A_png_loses_text_exif_and_time_chunks_and_anything_after_its_end()
    {
        var ihdr = Chunk("IHDR", new byte[13]);
        var idat = Chunk("IDAT", [1, 2, 3]);
        var iend = Chunk("IEND", []);
        var icc = Chunk("iCCP", [.. "colour\0"u8, 0]);
        byte[] png =
        [
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. ihdr, .. icc, .. Chunk("eXIf", Gps), .. Chunk("tEXt", Gps),
            .. Chunk("iTXt", Gps), .. Chunk("zTXt", Gps), .. Chunk("tIME", new byte[7]), .. idat, .. iend, .. Gps
        ];

        var clean = ImageMetadata.Strip(png, "image/png");

        Assert.Equal([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. ihdr, .. icc, .. idat, .. iend], clean);
    }

    [Fact]
    public void A_webp_loses_exif_and_xmp_and_says_so_in_its_header()
    {
        // VP8X flags: ICC (bit 5), EXIF (bit 3), XMP (bit 2).
        var vp8x = RiffChunk("VP8X", [0b0010_1100, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        var iccp = RiffChunk("ICCP", "colour"u8.ToArray());
        var image = RiffChunk("VP8 ", [1, 2, 3]); // odd size: padded
        byte[] body = [.. "WEBP"u8, .. vp8x, .. iccp, .. image, .. RiffChunk("EXIF", Gps), .. RiffChunk("XMP ", Gps)];
        var webp = Riff(body);

        var clean = ImageMetadata.Strip(webp, "image/webp");

        Assert.Equal(-1, clean.AsSpan().IndexOf(Gps));
        var expectedVp8x = RiffChunk("VP8X", [0b0010_0000, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        Assert.Equal(Riff([.. "WEBP"u8, .. expectedVp8x, .. iccp, .. image]), clean);
    }

    private static byte[] ImageMetadataOrientation(ushort value)
    {
        byte[] tiff = [(byte)'M', (byte)'M', 0, 0x2A, 0, 0, 0, 8, 0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, (byte)value, 0, 0, 0, 0, 0, 0];
        return Segment(0xE1, [.. "Exif\0\0"u8, .. tiff]);
    }

    // EXIF whose IFD0 holds the orientation and a pointer to a GPS IFD with a position.
    private static byte[] ExifWithOrientationAndGps(ushort orientation, bool littleEndian)
    {
        var tiff = new byte[8 + 2 + 2 * 12 + 4 + Gps.Length];
        void U16(int at, ushort value)
        {
            if (littleEndian) BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(at), value);
            else BinaryPrimitives.WriteUInt16BigEndian(tiff.AsSpan(at), value);
        }
        void U32(int at, uint value)
        {
            if (littleEndian) BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(at), value);
            else BinaryPrimitives.WriteUInt32BigEndian(tiff.AsSpan(at), value);
        }
        tiff[0] = tiff[1] = (byte)(littleEndian ? 'I' : 'M');
        U16(2, 42);
        U32(4, 8);
        U16(8, 2);
        U16(10, 0x0112); U16(12, 3); U32(14, 1); U16(18, orientation);
        U16(22, 0x8825); U16(24, 4); U32(26, 1); U32(30, 38);
        Gps.CopyTo(tiff, 38);
        return [.. "Exif\0\0"u8, .. tiff];
    }

    private static byte[] Segment(byte marker, byte[] payload)
    {
        var length = payload.Length + 2;
        return [0xFF, marker, (byte)(length >> 8), (byte)length, .. payload];
    }

    private static byte[] Chunk(string type, byte[] data)
    {
        var length = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length);
        return [.. length, .. Encoding.ASCII.GetBytes(type), .. data, 0, 0, 0, 0];
    }

    private static byte[] RiffChunk(string type, byte[] data)
    {
        var size = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)data.Length);
        return data.Length % 2 == 1
            ? [.. Encoding.ASCII.GetBytes(type), .. size, .. data, 0]
            : [.. Encoding.ASCII.GetBytes(type), .. size, .. data];
    }

    private static byte[] Riff(byte[] body)
    {
        var size = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)body.Length);
        return [.. "RIFF"u8, .. size, .. body];
    }
}

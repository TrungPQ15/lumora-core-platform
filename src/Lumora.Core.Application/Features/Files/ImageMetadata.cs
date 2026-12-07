using System.Buffers.Binary;
using System.Text;

namespace Lumora.Core.Application.Features.Files;

/// <summary>
/// Removes the metadata people do not see but other people can read from an uploaded image (2026-12-07): GPS position,
/// camera and owner details, capture time, comments, XMP and IPTC. The pixels are not decoded or re-encoded, so
/// quality and size stay the same. What the picture needs to look right stays: the colour profile (ICC) and, for JPEG,
/// the rotation (EXIF Orientation), rewritten as the only EXIF field.
/// </summary>
/// <remarks>
/// A file whose structure cannot be followed is returned unchanged rather than refused: the type checks before this
/// already decide whether the upload is accepted. The same array is returned when nothing was removed, so callers can
/// tell with <see cref="object.ReferenceEquals"/> whether they need to store new bytes.
/// </remarks>
public static class ImageMetadata
{
    public static byte[] Strip(byte[] bytes, string contentType)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        try
        {
            return contentType switch
            {
                "image/jpeg" => StripJpeg(bytes),
                "image/png" => StripPng(bytes),
                "image/webp" => StripWebp(bytes),
                _ => bytes
            };
        }
        catch (Exception exception) when (exception is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            return bytes;
        }
    }

    // ---- JPEG: a list of segments (FF xx, big-endian length) until the image data (SOS). ----

    private const byte Sos = 0xDA, Eoi = 0xD9, App0 = 0xE0, App1 = 0xE1, App2 = 0xE2, App14 = 0xEE;

    private static byte[] StripJpeg(byte[] bytes)
    {
        if (bytes.Length < 4 || bytes[0] != 0xFF || bytes[1] != 0xD8) return bytes;
        var leading = new List<ArraySegment<byte>>(); // APP0 (JFIF) segments before anything else
        var kept = new List<ArraySegment<byte>>();
        var removed = false;
        ushort? orientation = null;
        var position = 2;
        while (position < bytes.Length)
        {
            if (bytes[position] != 0xFF) return bytes;
            var start = position;
            while (position < bytes.Length && bytes[position] == 0xFF) position++; // fill bytes
            if (position >= bytes.Length) return bytes;
            var marker = bytes[position++];
            if (marker == Sos || marker == Eoi)
            {
                // The image data and everything after it are copied as they are.
                kept.Add(new ArraySegment<byte>(bytes, start, bytes.Length - start));
                position = bytes.Length;
                break;
            }
            if (marker == 0x01 || marker is >= 0xD0 and <= 0xD7)
            {
                kept.Add(new ArraySegment<byte>(bytes, start, position - start));
                continue;
            }
            if (position + 2 > bytes.Length) return bytes;
            var length = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(position, 2));
            if (length < 2 || position + length > bytes.Length) return bytes;
            var segment = new ArraySegment<byte>(bytes, start, position + length - start);
            var payload = bytes.AsSpan(position + 2, length - 2);
            position += length;

            if (marker == App0 && kept.Count == 0)
                leading.Add(segment);
            else if (KeepsJpegSegment(marker, payload))
                kept.Add(segment);
            else
            {
                if (marker == App1 && orientation is null) orientation = ExifOrientation(payload);
                removed = true;
            }
        }
        if (!removed) return bytes;

        using var output = new MemoryStream(bytes.Length);
        output.Write([0xFF, 0xD8]);
        foreach (var segment in leading) output.Write(segment);
        if (orientation is > 1 and <= 8) output.Write(OrientationSegment(orientation.Value));
        foreach (var segment in kept) output.Write(segment);
        return output.ToArray();
    }

    // Kept: the tables and frame (every non-APP, non-comment marker), JFIF/JFXX (APP0), the ICC profile (APP2
    // "ICC_PROFILE") and Adobe's colour transform (APP14). Removed: EXIF and XMP (APP1), every other APPn (IPTC,
    // maker notes, multi-picture) and comments (COM).
    private static bool KeepsJpegSegment(byte marker, ReadOnlySpan<byte> payload) => marker switch
    {
        0xFE => false,
        App0 or App14 => true,
        App2 => payload.StartsWith("ICC_PROFILE\0"u8),
        >= 0xE0 and <= 0xEF => false,
        _ => true
    };

    // EXIF: "Exif\0\0", then a TIFF header (byte order, 42, offset of IFD0) and IFD0's entries of 12 bytes.
    private static ushort? ExifOrientation(ReadOnlySpan<byte> payload)
    {
        if (!payload.StartsWith("Exif\0\0"u8)) return null;
        var tiff = payload[6..];
        if (tiff.Length < 8) return null;
        var little = tiff[0] == (byte)'I' && tiff[1] == (byte)'I';
        if (!little && !(tiff[0] == (byte)'M' && tiff[1] == (byte)'M')) return null;
        ushort U16(ReadOnlySpan<byte> span) =>
            little ? BinaryPrimitives.ReadUInt16LittleEndian(span) : BinaryPrimitives.ReadUInt16BigEndian(span);
        uint U32(ReadOnlySpan<byte> span) =>
            little ? BinaryPrimitives.ReadUInt32LittleEndian(span) : BinaryPrimitives.ReadUInt32BigEndian(span);
        var ifd = U32(tiff[4..]);
        if (ifd > tiff.Length - 2) return null;
        var count = U16(tiff[(int)ifd..]);
        for (var index = 0; index < count; index++)
        {
            var entry = (int)ifd + 2 + index * 12;
            if (entry + 12 > tiff.Length) return null;
            if (U16(tiff[entry..]) == 0x0112 && U16(tiff[(entry + 2)..]) == 3) return U16(tiff[(entry + 8)..]);
        }
        return null;
    }

    /// <summary>An APP1 segment whose EXIF holds only the Orientation tag (big-endian TIFF, one IFD0 entry).</summary>
    internal static byte[] OrientationSegment(ushort orientation)
    {
        byte[] segment =
        [
            0xFF, App1, 0x00, 0x22,
            (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0,
            (byte)'M', (byte)'M', 0x00, 0x2A, 0x00, 0x00, 0x00, 0x08,
            0x00, 0x01,
            0x01, 0x12, 0x00, 0x03, 0x00, 0x00, 0x00, 0x01, (byte)(orientation >> 8), (byte)orientation, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00
        ];
        return segment;
    }

    // ---- PNG: the signature, then chunks (length, type, data, CRC) until IEND. ----

    private static readonly HashSet<string> PngMetadataChunks = new(StringComparer.Ordinal)
    {
        "eXIf", "tEXt", "iTXt", "zTXt", "tIME"
    };

    private static byte[] StripPng(byte[] bytes)
    {
        if (bytes.Length < 8) return bytes;
        var kept = new List<ArraySegment<byte>> { new(bytes, 0, 8) };
        var removed = false;
        var ended = false;
        var position = 8;
        while (position + 12 <= bytes.Length)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(position, 4));
            if (length > int.MaxValue || position + 12L + length > bytes.Length) return bytes;
            var type = Encoding.ASCII.GetString(bytes, position + 4, 4);
            var size = 12 + (int)length;
            if (PngMetadataChunks.Contains(type)) removed = true;
            else kept.Add(new ArraySegment<byte>(bytes, position, size));
            position += size;
            if (type == "IEND")
            {
                ended = true;
                break;
            }
        }
        // Without its end chunk the file is not one we can follow: left as it is.
        if (!ended) return bytes;
        // Bytes after IEND are not part of the image; they are dropped too.
        if (position < bytes.Length) removed = true;
        return removed ? Join(kept, bytes.Length) : bytes;
    }

    // ---- WebP: "RIFF", size, "WEBP", then chunks (four letters, little-endian size, data padded to even). ----

    private static byte[] StripWebp(byte[] bytes)
    {
        if (bytes.Length < 12) return bytes;
        var chunks = new List<(string Type, int Start, int Size)>();
        var removed = false;
        var position = 12;
        while (position + 8 <= bytes.Length)
        {
            var type = Encoding.ASCII.GetString(bytes, position, 4);
            var length = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(position + 4, 4));
            var size = 8L + length + (length & 1);
            if (position + size > bytes.Length) return bytes;
            if (type is "EXIF" or "XMP ") removed = true;
            else chunks.Add((type, position, (int)size));
            position += (int)size;
        }
        if (position != bytes.Length) return bytes;
        if (!removed) return bytes;

        using var output = new MemoryStream(bytes.Length);
        output.Write(bytes, 0, 12);
        foreach (var (type, start, size) in chunks)
        {
            if (type == "VP8X" && size >= 9)
            {
                // The extended header announces EXIF (bit 3) and XMP (bit 2); they are gone now.
                var header = bytes.AsSpan(start, size).ToArray();
                header[8] = (byte)(header[8] & ~0x0C);
                output.Write(header);
            }
            else output.Write(bytes, start, size);
        }
        var result = output.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), (uint)(result.Length - 8));
        return result;
    }

    private static byte[] Join(List<ArraySegment<byte>> parts, int capacity)
    {
        using var output = new MemoryStream(capacity);
        foreach (var part in parts) output.Write(part);
        return output.ToArray();
    }
}

using System.Buffers.Binary;
using System.Text;

namespace Seamstress.Core.IO;

/// <summary>
/// Reads whether an image file carries transparency from its header, without decoding the picture. Covers the
/// formats the texture picker accepts. JPEG has no alpha channel; unreadable or unknown files report false.
/// </summary>
public static class ImageAlpha
{
    /// <summary>PNG chunks such as tRNS can sit behind metadata, so a megabyte of header is plenty.</summary>
    private const int Limit = 1 << 20;

    private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
    private static readonly byte[] Riff = "RIFF"u8.ToArray();
    private static readonly byte[] WebpMagic = "WEBP"u8.ToArray();

    public static bool HasAlpha(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return false;
        try
        {
            using var stream = File.OpenRead(path);
            return HasAlpha(stream);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    public static bool HasAlpha(Stream stream)
    {
        var buffer = new byte[Limit];
        int length = 0;
        while (length < buffer.Length)
        {
            int read = stream.Read(buffer, length, buffer.Length - length);
            if (read <= 0)
                break;
            length += read;
        }
        var data = new ReadOnlySpan<byte>(buffer, 0, length);

        return data.Length >= 26 && data[..8].SequenceEqual(PngSignature) ? Png(data)
            : data.Length >= 30 && data[..4].SequenceEqual(Riff) && data[8..12].SequenceEqual(WebpMagic) ? Webp(data)
            : data.Length >= 30 && data[0] == 'B' && data[1] == 'M' ? Bmp(data)
            : false;
    }

    private static bool Png(ReadOnlySpan<byte> data)
    {
        // IHDR: width (4), height (4), bit depth (1), colour type (1).
        byte colorType = data[25];
        if (colorType is 4 or 6)
            return true;

        // Palette, grayscale and truecolour images can still declare one transparent colour in a tRNS chunk.
        int offset = 8;
        while (offset + 12 <= data.Length)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);
            if (length > int.MaxValue || offset + 12 + (int)length > data.Length)
                return false;
            string type = Encoding.ASCII.GetString(data.Slice(offset + 4, 4));
            if (type == "tRNS")
                return true;
            if (type == "IDAT")
                return false;
            offset += 12 + (int)length;
        }
        return false;
    }

    private static bool Webp(ReadOnlySpan<byte> data)
    {
        int offset = 12;
        while (offset + 8 <= data.Length)
        {
            string chunk = Encoding.ASCII.GetString(data.Slice(offset, 4));
            int size = BinaryPrimitives.ReadInt32LittleEndian(data[(offset + 4)..]);
            int start = offset + 8;
            if (size < 0 || start + size > data.Length)
                return false;
            var payload = data.Slice(start, size);
            switch (chunk)
            {
                case "VP8X" when payload.Length >= 10:
                    // Bit 4 of the feature flags marks an alpha channel.
                    return (payload[0] & 0x10) != 0;
                case "ALPH":
                    return true;
                case "VP8L" when payload.Length >= 5:
                    if (payload[0] != 0x2F)
                        return false;
                    // Bits 0-13 width, 14-27 height, bit 28 records whether alpha is used.
                    uint bits = BinaryPrimitives.ReadUInt32LittleEndian(payload[1..]);
                    return ((bits >> 28) & 1) != 0;
            }
            // Animated and metadata chunks may sit before the image chunks.
            offset = start + size + (size & 1);
        }
        return false;
    }

    private static bool Bmp(ReadOnlySpan<byte> data)
    {
        // biBitCount sits at offset 28 in a BITMAPINFOHEADER. 32-bit bitmaps may carry alpha.
        ushort bits = BinaryPrimitives.ReadUInt16LittleEndian(data[28..]);
        return bits >= 32;
    }
}

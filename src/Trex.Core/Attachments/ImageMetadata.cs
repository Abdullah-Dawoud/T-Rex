using System.Buffers.Binary;

namespace Trex.Core.Attachments;

/// <summary>Bounded header inspection for attached raster images. Does not decode or alter source pixels.</summary>
internal static class ImageMetadata
{
    private const int MaxDimension = 100_000;

    public static bool TryRead(string path, out int width, out int height)
    {
        width = height = 0;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Span<byte> header = stackalloc byte[32];
            var count = stream.Read(header);
            if (count >= 24 && header[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
                && header[12..16].SequenceEqual("IHDR"u8))
                return Valid(BinaryPrimitives.ReadInt32BigEndian(header[16..20]), BinaryPrimitives.ReadInt32BigEndian(header[20..24]), out width, out height);
            if (count >= 10 && (header[..6].SequenceEqual("GIF87a"u8) || header[..6].SequenceEqual("GIF89a"u8)))
                return Valid(BinaryPrimitives.ReadUInt16LittleEndian(header[6..8]), BinaryPrimitives.ReadUInt16LittleEndian(header[8..10]), out width, out height);
            if (count >= 26 && header[..2].SequenceEqual("BM"u8))
                return Valid(BinaryPrimitives.ReadInt32LittleEndian(header[18..22]), Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(header[22..26])), out width, out height);
            if (count >= 30 && header[..4].SequenceEqual("RIFF"u8) && header[8..12].SequenceEqual("WEBP"u8)
                && header[12..16].SequenceEqual("VP8X"u8))
                return Valid(1 + ReadUInt24LittleEndian(header[24..27]), 1 + ReadUInt24LittleEndian(header[27..30]), out width, out height);
            if (count >= 3 && header[..3].SequenceEqual(new byte[] { 0xff, 0xd8, 0xff }))
                return ReadJpegDimensions(stream, out width, out height);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        return false;
    }

    private static bool ReadJpegDimensions(Stream stream, out int width, out int height)
    {
        width = height = 0;
        stream.Position = 2;
        Span<byte> marker = stackalloc byte[5];
        for (var segments = 0; segments < 512 && stream.Read(marker[..2]) == 2; segments++)
        {
            if (marker[0] != 0xff) return false;
            while (marker[1] == 0xff) if (stream.Read(marker[1..2]) != 1) return false;
            var code = marker[1];
            if (code is 0xd8 or 0xd9 or 0x01 || code is >= 0xd0 and <= 0xd7) continue;
            if (stream.Read(marker[2..4]) != 2) return false;
            var length = BinaryPrimitives.ReadUInt16BigEndian(marker[2..4]);
            if (length < 2) return false;
            if (code is 0xc0 or 0xc1 or 0xc2 or 0xc3 or 0xc5 or 0xc6 or 0xc7 or 0xc9 or 0xca or 0xcb or 0xcd or 0xce or 0xcf)
            {
                if (length < 7 || stream.Read(marker) != 5) return false;
                return Valid(BinaryPrimitives.ReadUInt16BigEndian(marker[3..5]), BinaryPrimitives.ReadUInt16BigEndian(marker[1..3]), out width, out height);
            }
            if (stream.Seek(length - 2, SeekOrigin.Current) < 0) return false;
        }
        return false;
    }

    private static int ReadUInt24LittleEndian(ReadOnlySpan<byte> value) => value[0] | value[1] << 8 | value[2] << 16;

    private static bool Valid(long w, long h, out int width, out int height)
    {
        width = height = 0;
        if (w is < 1 or > MaxDimension || h is < 1 or > MaxDimension || w * h > 1_000_000_000) return false;
        width = (int)w; height = (int)h;
        return true;
    }
}

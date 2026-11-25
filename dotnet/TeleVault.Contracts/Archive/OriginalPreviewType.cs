using System.Buffers.Binary;

namespace TeleVault.Worker.Storage;

internal enum OriginalPreviewType { Jpeg = 1, Png = 2, Wav = 3, Mp4 = 4, Ogg = 5, Gif = 6, Webp = 7, Mp3 = 8, M4a = 9, Webm = 10 }

internal static class OriginalPreviewTypes
{
    internal static OriginalPreviewType? FromPrefix(ReadOnlySpan<byte> bytes)
    {
        ReadOnlySpan<byte> jpeg = [0xff, 0xd8, 0xff];
        ReadOnlySpan<byte> png = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a];
        if (bytes.StartsWith(jpeg))
            return OriginalPreviewType.Jpeg;
        if (bytes.StartsWith(png))
            return OriginalPreviewType.Png;
        if (bytes.StartsWith("OggS"u8))
            return OriginalPreviewType.Ogg;
        if (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8))
            return OriginalPreviewType.Gif;
        if (IsMp3(bytes))
            return OriginalPreviewType.Mp3;
        ReadOnlySpan<byte> ebml = [0x1a, 0x45, 0xdf, 0xa3];
        ReadOnlySpan<byte> webm = [0x42, 0x82, 0x84, 0x77, 0x65, 0x62, 0x6d];
        if (bytes.StartsWith(ebml) && bytes[..Math.Min(256, bytes.Length)].IndexOf(webm) >= 0)
            return OriginalPreviewType.Webm;
        if (bytes.Length >= 12)
        {
            if (bytes.StartsWith("RIFF"u8) && bytes[8..12].SequenceEqual("WAVE"u8))
                return OriginalPreviewType.Wav;
            if (bytes.StartsWith("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8))
                return OriginalPreviewType.Webp;
            var brand = bytes[8..12];
            if (bytes[4..8].SequenceEqual("ftyp"u8))
            {
                if (brand.SequenceEqual("M4A "u8) || brand.SequenceEqual("M4B "u8))
                    return OriginalPreviewType.M4a;
                if (brand.SequenceEqual("isom"u8) || brand.SequenceEqual("mp41"u8) ||
                    brand.SequenceEqual("mp42"u8) || brand.SequenceEqual("avc1"u8))
                    return OriginalPreviewType.Mp4;
            }
        }
        return null;
    }

    private static bool IsMp3(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 10 && bytes.StartsWith("ID3"u8) && bytes[3] is >= 2 and <= 4 &&
            bytes[4] != byte.MaxValue && ((bytes[6] | bytes[7] | bytes[8] | bytes[9]) & 0x80) == 0 ||
        bytes.Length >= 4 && bytes[0] == 0xff && (bytes[1] & 0xe0) == 0xe0 &&
            (bytes[1] & 0x18) != 0x08 && (bytes[1] & 0x06) == 0x02 &&
            (bytes[2] >> 4) is > 0 and < 15 && (bytes[2] & 0x0c) != 0x0c;

    internal static (int Width, int Height) JpegDimensions(ReadOnlySpan<byte> bytes)
    {
        int offset = 2;
        while (offset < bytes.Length && bytes[offset++] == 0xff)
        {
            while (offset < bytes.Length && bytes[offset] == 0xff)
                offset++;
            if (offset >= bytes.Length - 2)
                break;
            var marker = bytes[offset++];
            if (marker is 0xd9 or 0xda)
                break;
            int length = BinaryPrimitives.ReadUInt16BigEndian(bytes[offset..]);
            if (length < 2 || length > bytes.Length - offset)
                break;
            if (length >= 8 && marker is (>= 0xc0 and <= 0xcf) and not (0xc4 or 0xc8 or 0xcc))
                return (BinaryPrimitives.ReadUInt16BigEndian(bytes[(offset + 5)..]),
                    BinaryPrimitives.ReadUInt16BigEndian(bytes[(offset + 3)..]));
            offset += length;
        }
        return default;
    }

    internal static string Mime(this OriginalPreviewType type) => type switch
    {
        OriginalPreviewType.Jpeg => "image/jpeg",
        OriginalPreviewType.Png => "image/png",
        OriginalPreviewType.Wav => "audio/wav",
        OriginalPreviewType.Mp4 => "video/mp4",
        OriginalPreviewType.Ogg => "audio/ogg",
        OriginalPreviewType.Gif => "image/gif",
        OriginalPreviewType.Webp => "image/webp",
        OriginalPreviewType.Mp3 => "audio/mpeg",
        OriginalPreviewType.M4a => "audio/mp4",
        OriginalPreviewType.Webm => "video/webm",
        _ => throw new InvalidDataException("An archive original has an invalid preview type."),
    };
}

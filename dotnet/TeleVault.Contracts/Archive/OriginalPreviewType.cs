namespace TeleVault.Worker.Storage;

internal enum OriginalPreviewType { Jpeg = 1, Png = 2, Wav = 3, Mp4 = 4, Ogg = 5, Gif = 6, Webp = 7 }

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
        if (bytes.Length >= 12)
        {
            if (bytes.StartsWith("RIFF"u8) && bytes[8..12].SequenceEqual("WAVE"u8))
                return OriginalPreviewType.Wav;
            if (bytes.StartsWith("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8))
                return OriginalPreviewType.Webp;
            var brand = bytes[8..12];
            if (bytes[4..8].SequenceEqual("ftyp"u8) && (brand.SequenceEqual("isom"u8) ||
                brand.SequenceEqual("mp41"u8) || brand.SequenceEqual("mp42"u8) || brand.SequenceEqual("avc1"u8)))
                return OriginalPreviewType.Mp4;
        }
        return null;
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
        _ => throw new InvalidDataException("An archive original has an invalid preview type."),
    };
}

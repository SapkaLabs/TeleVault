using System.Buffers.Binary;
using TeleVault.Worker.Storage;

namespace TeleVault.Application;

internal static class OriginalDisplayMetadata
{
    internal static VerifiedDisplayMetadata Read(ReadOnlySpan<byte> bytes)
    {
        var preview = OriginalPreviewTypes.FromPrefix(bytes);
        var size = preview switch
        {
            OriginalPreviewType.Png when bytes.Length >= 33 &&
                BinaryPrimitives.ReadInt32BigEndian(bytes[8..]) == 13 && bytes[12..16].SequenceEqual("IHDR"u8) =>
                (BinaryPrimitives.ReadInt32BigEndian(bytes[16..]), BinaryPrimitives.ReadInt32BigEndian(bytes[20..])),
            OriginalPreviewType.Gif when bytes.Length >= 13 =>
                (BinaryPrimitives.ReadUInt16LittleEndian(bytes[6..]), BinaryPrimitives.ReadUInt16LittleEndian(bytes[8..])),
            OriginalPreviewType.Jpeg => JpegSize(bytes),
            OriginalPreviewType.Webp => WebpSize(bytes),
            OriginalPreviewType.Mp4 => Mp4Size(bytes),
            _ => default,
        };
        return size is (> 0, > 0) ? new(size.Item1, size.Item2, preview) : new(null, null, preview);
    }

    private static (int Width, int Height) JpegSize(ReadOnlySpan<byte> bytes)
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

    private static (int Width, int Height) WebpSize(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 25)
            return default;
        int length = BinaryPrimitives.ReadInt32LittleEndian(bytes[16..]);
        var data = bytes[20..];
        var kind = bytes[12..16];
        if (kind.SequenceEqual("VP8X"u8) && length == 10 && data.Length >= 10)
            return (1 + Read24(data[4..]), 1 + Read24(data[7..]));
        if (kind.SequenceEqual("VP8L"u8) && length >= 5 && data[0] == 0x2f)
        {
            uint dimensions = BinaryPrimitives.ReadUInt32LittleEndian(data[1..]);
            if ((dimensions >> 29) == 0)
                return (1 + (int)(dimensions & 0x3fff), 1 + (int)((dimensions >> 14) & 0x3fff));
        }
        if (kind.SequenceEqual("VP8 "u8) && length >= 10 && data.Length >= 10 &&
            (data[0] & 1) == 0 && data[3..6].SequenceEqual(new byte[] { 0x9d, 0x01, 0x2a }))
            return (BinaryPrimitives.ReadUInt16LittleEndian(data[6..]) & 0x3fff,
                BinaryPrimitives.ReadUInt16LittleEndian(data[8..]) & 0x3fff);
        return default;
    }

    private static int Read24(ReadOnlySpan<byte> bytes) => bytes[0] | bytes[1] << 8 | bytes[2] << 16;

    private static (int Width, int Height) Mp4Size(ReadOnlySpan<byte> bytes)
    {
        while (ReadBox(ref bytes, out var kind, out var payload))
        {
            if (kind.SequenceEqual("moov"u8))
            {
                while (ReadBox(ref payload, out var track, out var content))
                {
                    if (!track.SequenceEqual("trak"u8))
                        continue;
                    while (ReadBox(ref content, out var header, out var data))
                    {
                        if (!header.SequenceEqual("tkhd"u8) || data.IsEmpty)
                            continue;
                        int width = data[0] switch { 0 => 76, 1 => 88, _ => -1 };
                        if (width < 0 || data.Length < width + 8)
                            continue;
                        int horizontal = BinaryPrimitives.ReadUInt16BigEndian(data[width..]);
                        int vertical = BinaryPrimitives.ReadUInt16BigEndian(data[(width + 4)..]);
                        if (horizontal > 0 && vertical > 0)
                            return (horizontal, vertical);
                    }
                }
            }
        }
        return default;
    }

    private static bool ReadBox(ref ReadOnlySpan<byte> bytes, out ReadOnlySpan<byte> kind, out ReadOnlySpan<byte> payload)
    {
        kind = default;
        payload = default;
        if (bytes.Length < 8)
            return false;
        int header = 8;
        ulong size = BinaryPrimitives.ReadUInt32BigEndian(bytes);
        if (size == 1 && bytes.Length >= 16)
        {
            size = BinaryPrimitives.ReadUInt64BigEndian(bytes[8..]);
            header = 16;
        }
        if (size < (ulong)header || size > (ulong)bytes.Length)
            return false;
        kind = bytes[4..8];
        payload = bytes[header..(int)size];
        bytes = bytes[(int)size..];
        return true;
    }
}

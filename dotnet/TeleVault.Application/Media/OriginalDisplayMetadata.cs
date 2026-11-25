using System.Buffers.Binary;
using TeleVault.Worker.Storage;

namespace TeleVault.Application;

internal static class OriginalDisplayMetadata
{
    internal delegate void ReadOriginalBytes(long offset, Span<byte> destination);

    internal static VerifiedDisplayMetadata Read(ReadOnlySpan<byte> bytes, long length, ReadOriginalBytes readOriginal)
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
            OriginalPreviewType.Mp4 => Mp4Size(length, readOriginal),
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

    private static (int Width, int Height) Mp4Size(long length, ReadOriginalBytes readOriginal)
    {
        Span<byte> headerPrefix = stackalloc byte[1];
        Span<byte> dimensions = stackalloc byte[8];
        int remainingBoxes = 16_384;
        long next = 0;
        while (ReadBox(ref next, length, out var box))
        {
            if (box.Kind != Mp4BoxKind.Movie)
                continue;
            long nextTrack = box.Payload;
            while (ReadBox(ref nextTrack, box.End, out var track))
            {
                if (track.Kind != Mp4BoxKind.Track)
                    continue;
                long nextChild = track.Payload;
                while (ReadBox(ref nextChild, track.End, out var child))
                {
                    if (child.Kind != Mp4BoxKind.TrackHeader || child.Payload == child.End)
                        continue;
                    readOriginal(child.Payload, headerPrefix);
                    int widthOffset = headerPrefix[0] switch { 0 => 76, 1 => 88, _ => -1 };
                    if (widthOffset < 0 || child.End - child.Payload < widthOffset + dimensions.Length)
                        continue;
                    readOriginal(child.Payload + widthOffset, dimensions);
                    int width = BinaryPrimitives.ReadUInt16BigEndian(dimensions);
                    int height = BinaryPrimitives.ReadUInt16BigEndian(dimensions[4..]);
                    if (width > 0 && height > 0)
                        return (width, height);
                }
            }
        }
        return default;

        bool ReadBox(ref long offset, long containerEnd, out Mp4Box box)
        {
            box = default;
            long available = containerEnd - offset;
            if (available < 8 || remainingBoxes <= 0)
                return false;
            remainingBoxes--;
            Span<byte> header = stackalloc byte[8];
            readOriginal(offset, header);
            var kind = (Mp4BoxKind)BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
            ulong size = BinaryPrimitives.ReadUInt32BigEndian(header);
            int headerLength = header.Length;
            if (size == 1)
            {
                if (available < 16)
                    return false;
                readOriginal(offset + headerLength, header);
                size = BinaryPrimitives.ReadUInt64BigEndian(header);
                headerLength += header.Length;
            }
            else if (size == 0)
                size = (ulong)available;
            if (size < (ulong)headerLength || size > (ulong)available)
                return false;
            box = new(kind, offset + headerLength, offset + (long)size);
            offset = box.End;
            return true;
        }
    }

    private enum Mp4BoxKind : uint
    {
        Movie = 0x6d6f6f76, // moov
        Track = 0x7472616b, // trak
        TrackHeader = 0x746b6864, // tkhd
    }

    private readonly record struct Mp4Box(Mp4BoxKind Kind, long Payload, long End);
}

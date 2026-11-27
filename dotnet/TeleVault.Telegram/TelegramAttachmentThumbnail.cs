using TeleVault.Worker.Storage;
using TL;

namespace TeleVault.Worker.Telegram;

internal static class TelegramAttachmentThumbnail
{
    // The fixed Telegram JPEG header comes from WTelegramClient (MIT). See THIRD_PARTY_NOTICES.md.
    private static readonly byte[] StrippedJpegHeader = Convert.FromHexString(
        "ffd8ffe000104a46494600010100000100010000ffdb004300281c1e231e19282321232d2b28303c64413c37373c7b585d496491" +
        "8099968f808c8aa0b4e6c3a0aadaad8a8cc8ffcbdaeef5ffffff9bc1fffffffaffe6fdfff8ffdb0043012b2d2d3c353c76414176" +
        "f8a58ca5f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8" +
        "f8f8ffc00011080000000003012200021101031101ffc4001f000001050101010101010000000000000000010203040506070809" +
        "0a0bffc400b5100002010303020403050504040000017d01020300041105122131410613516107227114328191a1082342b1c115" +
        "52d1f02433627282090a161718191a25262728292a3435363738393a434445464748494a535455565758595a636465666768696a" +
        "737475767778797a838485868788898a92939495969798999aa2a3a4a5a6a7a8a9aab2b3b4b5b6b7b8b9bac2c3c4c5c6c7c8c9ca" +
        "d2d3d4d5d6d7d8d9dae1e2e3e4e5e6e7e8e9eaf1f2f3f4f5f6f7f8f9faffc4001f01000301010101010101010100000000000001" +
        "02030405060708090a0bffc400b51100020102040403040705040400010277000102031104052131061241510761711322328108" +
        "144291a1b1c109233352f0156272d10a162434e125f11718191a262728292a35363738393a434445464748494a53545556575859" +
        "5a636465666768696a737475767778797a82838485868788898a92939495969798999aa2a3a4a5a6a7a8a9aab2b3b4b5b6b7b8b9" +
        "bac2c3c4c5c6c7c8c9cad2d3d4d5d6d7d8d9dae2e3e4e5e6e7e8e9eaf2f3f4f5f6f7f8f9faffda000c03010002110311003f00");

    internal static RetainedAttachmentThumbnail? Select(PhotoSizeBase[]? sizes, string? originalType = null)
    {
        if (sizes is null)
            return null;

        foreach (var preview in sizes.OfType<PhotoCachedSize>()
            .Where(size => size.type != originalType && size.type is ("s" or "m" or "a" or "b") &&
                size.w is > 0 and <= RetainedAttachmentThumbnail.MaximumEdge &&
                size.h is > 0 and <= RetainedAttachmentThumbnail.MaximumEdge)
            .OrderByDescending(size => size.w * size.h))
            if (RetainedAttachmentThumbnail.Read(preview.bytes) is { } thumbnail)
                return thumbnail;

        foreach (var preview in sizes.OfType<PhotoStrippedSize>())
            if (preview.type == "i" && preview.type != originalType && Inflate(preview.bytes) is { } thumbnail)
                return thumbnail;

        return null;
    }

    internal static RetainedAttachmentThumbnail? Inflate(ReadOnlySpan<byte> preview)
    {
        if (preview.Length <= 3 || preview.Length > RetainedAttachmentThumbnail.MaximumBytes - StrippedJpegHeader.Length + 1 ||
            preview[0] != 1 || preview[1] == 0 || preview[2] == 0)
            return null;

        byte[] jpeg = new byte[StrippedJpegHeader.Length + preview.Length - 1];
        StrippedJpegHeader.CopyTo(jpeg, 0);
        jpeg[164] = preview[1]; // Low byte of the JPEG height.
        jpeg[166] = preview[2]; // Low byte of the JPEG width.
        preview[3..].CopyTo(jpeg.AsSpan(StrippedJpegHeader.Length));
        jpeg[^2] = 0xff;
        jpeg[^1] = 0xd9;
        return RetainedAttachmentThumbnail.Read(jpeg);
    }
}

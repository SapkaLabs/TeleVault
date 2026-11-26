using System.Collections.Immutable;

namespace TeleVault.Worker.Storage;

internal sealed class RetainedAttachmentThumbnail
{
    internal const int MaximumBytes = 16 * 1024;
    internal const int MaximumEdge = 320;

    private RetainedAttachmentThumbnail(ReadOnlySpan<byte> jpeg) => Jpeg = ImmutableArray.Create(jpeg);

    internal ImmutableArray<byte> Jpeg { get; }

    internal static RetainedAttachmentThumbnail? Read(ReadOnlySpan<byte> jpeg) =>
        jpeg.Length is >= 4 and <= MaximumBytes && jpeg[^2] == 0xff && jpeg[^1] == 0xd9 &&
        OriginalPreviewTypes.FromPrefix(jpeg) == OriginalPreviewType.Jpeg &&
        OriginalPreviewTypes.JpegDimensions(jpeg) is (> 0 and <= MaximumEdge, > 0 and <= MaximumEdge)
            ? new(jpeg) : null;
}

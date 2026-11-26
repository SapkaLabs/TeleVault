using TL;

namespace TeleVault.Worker.Telegram;

/// <summary>Decodes the versioned, scope-protected source reference produced by the observation mapper.</summary>
internal sealed class TelegramOriginalLocation
{
    internal const int DeferredEmojiCenter = -1;
    private TelegramOriginalLocation(int dataCenter, IObject location)
    {
        DataCenter = dataCenter;
        Location = location;
    }

    internal int DataCenter { get; }
    internal IObject Location { get; }

    internal static int WebFileOffset(long offset, long? length)
    {
        // upload.getWebFile takes a signed 32-bit offset and reports size as a signed 32-bit integer.
        if (offset > int.MaxValue || length > int.MaxValue)
            throw new TelegramOriginalSizeLimitException();
        return checked((int)offset);
    }

    internal static TelegramOriginalLocation Read(byte[] plaintext)
    {
        if (plaintext.Length is < 8 or > 24 * 1024)
            throw new InvalidDataException("Invalid Telegram original reference.");

        using var bytes = new MemoryStream(plaintext, writable: false);
        using var reader = new BinaryReader(bytes);
        int dc = reader.ReadInt32();
        var location = Serialization.ReadTLObject(reader, reader.ReadUInt32());
        bool allowed = location switch
        {
            InputPhotoFileLocation { id: > 0, thumb_size.Length: > 0 and <= 8 } => dc > 0,
            InputDocumentFileLocation { id: > 0, thumb_size.Length: 0 } => dc > 0,
            InputDocument { id: not 0, access_hash: 0, file_reference.Length: 0 } => dc == DeferredEmojiCenter,
            InputWebFileLocation { url.Length: > 0 } => dc == 0,
            InputWebFileGeoPointLocation { geo_point: InputGeoPoint { lat: >= -90 and <= 90, lon: >= -180 and <= 180 },
                w: >= 16 and <= 1024, h: >= 16 and <= 1024, zoom: >= 13 and <= 20, scale: >= 1 and <= 3 } => dc == 0,
            _ => false,
        };
        if (!allowed || bytes.Position != bytes.Length)
            throw new InvalidDataException("Invalid Telegram original reference.");
        return new TelegramOriginalLocation(dc, location);
    }

    internal static TelegramOriginalLocation ForDocument(Document document) => new(document.dc_id, new InputDocumentFileLocation
    {
        id = document.id, access_hash = document.access_hash, file_reference = document.file_reference ?? [], thumb_size = string.Empty,
    });

    internal bool IsSameVariant(TelegramOriginalLocation renewed) => (Location, renewed.Location) switch
    {
        (InputPhotoFileLocation old, InputPhotoFileLocation next) => old.id == next.id && old.thumb_size == next.thumb_size,
        (InputDocumentFileLocation old, InputDocumentFileLocation next) => old.id == next.id && old.thumb_size == next.thumb_size,
        (InputWebFileLocation old, InputWebFileLocation next) => old.url == next.url,
        (InputWebFileGeoPointLocation { geo_point: InputGeoPoint oldPoint } old,
         InputWebFileGeoPointLocation { geo_point: InputGeoPoint nextPoint } next) =>
            oldPoint.lat == nextPoint.lat && oldPoint.lon == nextPoint.lon &&
            oldPoint.flags == nextPoint.flags && oldPoint.accuracy_radius == nextPoint.accuracy_radius &&
            old.w == next.w && old.h == next.h && old.zoom == next.zoom && old.scale == next.scale,
        _ => false,
    };
}

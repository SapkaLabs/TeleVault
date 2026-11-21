using TL;

namespace TeleVault.Worker.Telegram;

/// <summary>Decodes the versioned, scope-protected source reference produced by the observation mapper.</summary>
internal sealed class TelegramOriginalLocation
{
    private TelegramOriginalLocation(int dataCenter, IObject location)
    {
        DataCenter = dataCenter;
        Location = location;
    }

    internal int DataCenter { get; }
    internal IObject Location { get; }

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
            InputWebFileLocation { url.Length: > 0 } => dc == 0,
            _ => false,
        };
        if (!allowed || bytes.Position != bytes.Length)
            throw new InvalidDataException("Invalid Telegram original reference.");
        return new TelegramOriginalLocation(dc, location);
    }

    internal bool IsSameVariant(TelegramOriginalLocation renewed) => (Location, renewed.Location) switch
    {
        (InputPhotoFileLocation old, InputPhotoFileLocation next) => old.id == next.id && old.thumb_size == next.thumb_size,
        (InputDocumentFileLocation old, InputDocumentFileLocation next) => old.id == next.id && old.thumb_size == next.thumb_size,
        (InputWebFileLocation old, InputWebFileLocation next) => old.url == next.url,
        _ => false,
    };
}

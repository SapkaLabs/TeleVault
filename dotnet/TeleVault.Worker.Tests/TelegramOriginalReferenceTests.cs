using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Telegram;
using TL;

namespace TeleVault.Worker.Tests;

[TestClass]
public sealed class TelegramOriginalReferenceTests
{
    [TestMethod]
    public void RefreshedTelegramReferenceMustPreserveTheIntendedFileAndVariant()
    {
        var original = Location(id: 12, thumb: "x", [1, 2]);
        Assert.IsTrue(original.IsSameVariant(Location(id: 12, thumb: "x", [3, 4])));
        Assert.IsFalse(original.IsSameVariant(Location(id: 13, thumb: "x", [3, 4])));
        Assert.IsFalse(original.IsSameVariant(Location(id: 12, thumb: "m", [3, 4])));
    }

    private static TelegramOriginalLocation Location(long id, string thumb, byte[] fileReference)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write(4);
        new InputPhotoFileLocation { id = id, access_hash = 1000, thumb_size = thumb, file_reference = fileReference }.WriteTL(writer);
        writer.Flush();
        return TelegramOriginalLocation.Read(bytes.ToArray());
    }
}

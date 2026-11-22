using System.Collections.Immutable;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Tests;

[TestClass]
public sealed class MediaManifestTests
{
    [TestMethod]
    public void ManifestRejectsMissingBytesAndUnsafeKeys()
    {
        Assert.ThrowsExactly<ArgumentException>(() => new MediaObjectKey("../staging"));
        Assert.ThrowsExactly<InvalidDataException>(() =>
            new MediaManifest(MediaObjectKey.Create(), 4, ImmutableArray<MediaChunk>.Empty));
        Assert.ThrowsExactly<InvalidDataException>(() =>
            new MediaManifest(MediaObjectKey.Create(), 4, [MediaChunk.FromBytes(1, "abc"u8)]));
    }
}

using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;
using TL;

namespace TeleVault.Worker.Tests;

[TestClass]
public sealed class AttachmentThumbnailTests
{
    // A synthetic 16 × 12 JPEG and its stripped Telegram representation.
    internal static byte[] SampleJpeg() => Convert.FromBase64String(
        "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDACgcHiMeGSgjISMtKygwPGRBPDc3PHtYXUlkkYCZlo+AjIqgtObDoKrarYqMyP/L2u71" +
        "////m8H////6/+b9//j/2wBDASstLTw1PHZBQXb4pYyl+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4" +
        "+Pj4+Pj4+Pj/wAARCAAMABADASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUF" +
        "BAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVW" +
        "V1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi" +
        "4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAEC" +
        "AxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVm" +
        "Z2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq" +
        "8vP09fb3+Pn6/9oADAMBAAIRAxEAPwBaKKKDI//Z");

    [TestMethod]
    public void OnlySmallInlineTelegramImagesBecomeRetainedThumbnails()
    {
        var jpeg = SampleJpeg();
        var preview = new PhotoCachedSize { type = "s", w = 16, h = 12, bytes = jpeg };
        var stripped = new PhotoStrippedSize { type = "i", bytes = Convert.FromHexString("010c105a28a28323") };
        var oversized = new PhotoCachedSize { type = "m", w = 321, h = 321, bytes = jpeg };
        var largePayload = new PhotoCachedSize { type = "m", w = 16, h = 12, bytes = new byte[16 * 1024 + 1] };

        CollectionAssert.AreEqual(jpeg, TelegramAttachmentThumbnail.Select([oversized, largePayload, preview])!.Jpeg.ToArray());
        Assert.IsNull(TelegramAttachmentThumbnail.Select([preview], originalType: "s"));
        CollectionAssert.AreEqual(jpeg, TelegramAttachmentThumbnail.Select([preview, stripped], originalType: "s")!.Jpeg.ToArray());
        Assert.IsNull(TelegramAttachmentThumbnail.Select([new PhotoStrippedSize { type = "i", bytes = [1, 0, 16, 42] }]));
        Assert.IsNull(TelegramAttachmentThumbnail.Select([new PhotoCachedSize { type = "s", w = 16, h = 12, bytes = [1, 2, 3] }]));
        jpeg[165] = 2;
        Assert.IsNull(RetainedAttachmentThumbnail.Read(jpeg), "The actual JPEG dimensions are bounded independently of Telegram's size metadata.");
    }

    [TestMethod]
    public void CaptureKeepsPhotoAndVideoThumbnailsWithoutChangingObservationIdentity()
    {
        var mapper = new TelegramObservationMapper((_, _) => [7]);
        byte[] jpeg = SampleJpeg();
        var preview = new PhotoCachedSize { type = "s", w = 16, h = 12, bytes = jpeg };
        var photo = new Photo
        {
            id = 7, dc_id = 2, file_reference = [3],
            sizes = [preview, new PhotoSize { type = "x", w = 600, h = 450, size = 50_000 }],
        };
        var document = new Document
        {
            id = 8, dc_id = 2, file_reference = [4], size = 80_000, mime_type = "video/mp4",
            attributes = [new DocumentAttributeVideo { w = 600, h = 450, duration = 2 }],
            thumbs = [preview],
        };
        var message = new Message
        {
            id = 17, peer_id = new PeerChat { chat_id = 99 }, message = "Synthetic photo",
            date = DateTime.UnixEpoch.AddDays(1), media = new MessageMediaPhoto { photo = photo, video = document },
        };

        var captured = (MessageObservation)mapper.MapMessage(message, null, _ => null);
        var media = ((PresentMessage)captured.State).Media;
        Assert.HasCount(2, media);
        Assert.AreEqual(ArchivedMediaKind.Photo, media[0].DisplayKind);
        Assert.AreEqual(ArchivedMediaKind.Video, media[1].DisplayKind);
        foreach (var attachment in media)
            CollectionAssert.AreEqual(jpeg, attachment.Thumbnail!.Jpeg.ToArray());

        photo.sizes = [photo.sizes[^1]];
        document.thumbs = [];
        var withoutThumbnails = (MessageObservation)mapper.MapMessage(message, null, _ => null);
        CollectionAssert.AreEqual(captured.SourceIdentity.ToArray(), withoutThumbnails.SourceIdentity.ToArray());
        Assert.IsTrue(((PresentMessage)withoutThumbnails.State).Media.All(item => item.Thumbnail is null));
    }
}

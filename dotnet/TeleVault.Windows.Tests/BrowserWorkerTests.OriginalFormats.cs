using System.Net;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Application;
using TeleVault.Platform.Windows;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Tests;

public sealed partial class BrowserWorkerTests
{
    [TestMethod]
    public async Task VerifiedOriginalsUseOnlyTheApprovedInlineFormats()
    {
        using var scratch = new ReaderTestDirectory();
        var profile = new WindowsArchiveProfile(Path.Combine(scratch.Path, "profile"), new DpapiSecretProtector(),
            new WindowsArchiveFiles(), new WindowsArchiveWriterLease());
        WindowsArchiveProfile.MountedArchive? mounted = null;
        await using var host = new ArchiveWorkerHost(services =>
        {
            profile.RegisterArchive(services);
            profile.RegisterBrowser(services, scratch.Path);
            services.AddHostedService(provider => new ReplayRecorder(() =>
                mounted = provider.GetRequiredService<WindowsArchiveProfile.MountedArchive>()));
        });
        await host.StartAsync();
        var archive = mounted!.Metadata;
        var registration = Guid.NewGuid();
        Assert.IsTrue(archive.TrySaveTelegramRegistration(1, null, registration));
        var (authority, _, peer) = SeedReaderChat(archive, registration, "Synthetic formats", 601);
        var runtime = AccessAdmission.ResolveRuntime(authority);
        var downloader = new ArchiveMediaDownloader(archive, mounted.BinaryStore);
        Uri launch = (await host.MintBrowserLaunchAsync())!;
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
        using var exchange = await ApproveTabAsync(host, http, launch, IPAddress.Loopback);
        string bearer = (await ReadJsonAsync(exchange)).GetProperty("bearer").GetString()!;

        byte[] largePng = new byte[24 * 1024 * 1024];
        byte[] png = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a];
        png.CopyTo(largePng, 0);
        largePng[^1] = 0x71;
        OriginalFormat[] formats =
        [
            new("photo.jpg", [0xff, 0xd8, 0xff, 0xe0], "image/jpeg"),
            new("large.png", largePng, "image/png"),
            new("audio.wav", "RIFF0000WAVE"u8.ToArray(), "audio/wav"),
            new("audio.ogg", "OggS"u8.ToArray(), "audio/ogg"),
            new("isom.mp4", "0000ftypisom"u8.ToArray(), "video/mp4"),
            new("mp41.mp4", "0000ftypmp41"u8.ToArray(), "video/mp4"),
            new("mp42.mp4", "0000ftypmp42"u8.ToArray(), "video/mp4"),
            new("avc1.mp4", "0000ftypavc1"u8.ToArray(), "video/mp4"),
            new("mislabelled.png", "<!doctype html><title>Synthetic attachment</title>"u8.ToArray()),
            new("drawing.svg", "<svg xmlns='http://www.w3.org/2000/svg'/>"u8.ToArray()),
            new("document.pdf", "%PDF-1.7"u8.ToArray()),
            new("archive.zip", [0x50, 0x4b, 0x03, 0x04]),
            new("image.gif", "GIF89a"u8.ToArray()),
            new("image.webp", "RIFF0000WEBP"u8.ToArray()),
            new("audio.mp3", "ID3"u8.ToArray()),
            new("other.mp4", "0000ftypqt  "u8.ToArray()),
            new("truncated.png", png[..7]),
            new("empty.bin", []),
        ];

        long lastJob = 0;
        for (int index = 0; index < formats.Length; index++)
        {
            var format = formats[index];
            var captured = new CapturedMedia(CapturedMediaKind.Document, 1_000 + index, "image/png", format.Name,
                format.Bytes.Length, [1]);
            RecordReaderMessage(archive, authority, peer, index, index + 2, new PresentMessage("Synthetic format", [captured]));
            var source = new ReaderOriginalSource(format.Bytes);
            int chunks = (format.Bytes.Length + MediaChunk.MaximumLength - 1) / MediaChunk.MaximumLength;
            // Each chunk is received, verified in staging and verified again after publication.
            int steps = chunks * 3 + 4;
            for (int attempt = 0; attempt < steps && await downloader.DownloadAsync(runtime, authority, source); attempt++)
            {
            }

            var job = archive.ReadArchiveJobs(1, authority.Scope.AccountId, lastJob).Single(row => row.Kind == ArchiveJobKind.Media);
            Assert.IsNotNull(job.Original, $"{format.Name} did not publish. {job.Status} {job.Condition}");
            lastJob = job.Id;
            string path = $"/api/v1/accounts/{authority.Scope.AccountId}/media/{job.Original.Id}";
            using var preview = await SendAsync(http, launch, IPAddress.Loopback, HttpMethod.Head, path + "?preview=1", bearer);
            Assert.AreEqual(HttpStatusCode.OK, preview.StatusCode, format.Name);
            Assert.AreEqual(format.Mime ?? "application/octet-stream", preview.Content.Headers.ContentType?.MediaType, format.Name);
            Assert.AreEqual(format.Mime is null ? "attachment" : "inline",
                preview.Content.Headers.ContentDisposition?.DispositionType, format.Name);
            Assert.AreEqual("nosniff", preview.Headers.GetValues("X-Content-Type-Options").Single(), format.Name);
            Assert.AreEqual((long)format.Bytes.Length, preview.Content.Headers.ContentLength, format.Name);
            Assert.IsEmpty(await preview.Content.ReadAsByteArrayAsync());

            using var download = await SendAsync(http, launch, IPAddress.Loopback, HttpMethod.Get, path, bearer);
            Assert.AreEqual(HttpStatusCode.OK, download.StatusCode, format.Name);
            Assert.AreEqual("attachment", download.Content.Headers.ContentDisposition?.DispositionType, format.Name);
            Assert.AreEqual(format.Name, download.Content.Headers.ContentDisposition?.FileNameStar, format.Name);
            await using var content = await download.Content.ReadAsStreamAsync();
            CollectionAssert.AreEqual(SHA256.HashData(format.Bytes), await SHA256.HashDataAsync(content), format.Name);
        }
    }

    private sealed record OriginalFormat(string Name, byte[] Bytes, string? Mime = null);
}

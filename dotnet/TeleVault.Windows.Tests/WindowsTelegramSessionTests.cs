using TeleVault.Platform.Windows;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Tests;

[TestClass]
[SupportedOSPlatform("windows")]
public sealed class WindowsTelegramSessionTests
{
    [TestMethod]
    public void ReopensActualBytesForOnlyTheBoundOwner()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("The protected session adapter requires Windows DPAPI.");

        using var profile = new PrivateProfile();
        byte[] original = "synthetic Telegram authorization bytes"u8.ToArray();
        var first = profile.Open(ProfileOwner);
        Assert.IsNull(first.Load());
        first.Save(original);
        string firstFile = Directory.GetFiles(profile.Sessions).Single();
        Assert.AreEqual(-1, File.ReadAllBytes(firstFile).AsSpan().IndexOf(original));
        CollectionAssert.AreEqual(original, profile.Open(ProfileOwner).Load());

        var other = profile.Open(ProfileOwner with { Account = new AccountArchive(1, 12) });
        Assert.IsNull(other.Load());
        other.Save([42]);
        string otherFile = Directory.GetFiles(profile.Sessions).Single(file => file != firstFile);
        File.Copy(firstFile, otherFile, overwrite: true);
        Assert.ThrowsExactly<CryptographicException>(() => other.Load());
        CollectionAssert.AreEqual(original, first.Load());
    }

    [TestMethod]
    public void DeniedReplacementPreservesThePreviousFileAndLatchesTheFailure()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("The protected session adapter requires Windows DPAPI.");

        using var profile = new PrivateProfile();
        var session = profile.Open(ProfileOwner);
        session.Save([1]);
        string path = Directory.GetFiles(profile.Sessions).Single();
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsExactly<IOException>(() => session.Save([2]));

        Assert.ThrowsExactly<IOException>(session.ThrowIfSaveFailed);
        Assert.ThrowsExactly<IOException>(() => session.Save([3]));
        CollectionAssert.AreEqual(new byte[] { 1 }, profile.Open(ProfileOwner).Load());
        Assert.AreEqual(path, Directory.GetFiles(profile.Sessions).Single());
    }

    [TestMethod]
    public void RechecksGenerationImmediatelyBeforePublishing()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("The protected session adapter requires Windows DPAPI.");

        using var profile = new PrivateProfile();
        var original = profile.Open(ProfileOwner);
        original.Save([1]);
        int checks = 0;
        var revoked = new ProtectedTelegramSession(profile.Path, ProfileOwner, _ => ++checks == 1, new DpapiSecretProtector(), new WindowsArchiveFiles());
        Assert.ThrowsExactly<IOException>(() => revoked.Save([2]));
        Assert.ThrowsExactly<IOException>(revoked.ThrowIfSaveFailed);
        CollectionAssert.AreEqual(new byte[] { 1 }, original.Load());
        Assert.AreEqual(1, Directory.GetFiles(profile.Sessions).Length);
    }

    [TestMethod]
    public void ReopensProtectedChallengeAndRemovesRevokedFiles()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("The protected session adapter requires Windows DPAPI.");

        using var profile = new PrivateProfile();
        var session = profile.Open(ProfileOwner);
        var challenge = new TelegramChallenge(TelegramChallengeKind.Code, "+15550100001", "synthetic-challenge-token",
            new TelegramCodePrompt(TelegramCodeDelivery.Telegram, 5, TelegramCodeDelivery.Sms, DateTimeOffset.UnixEpoch));
        session.Save([1]);
        session.SaveChallenge(challenge);
        string path = Directory.GetFiles(profile.Sessions, "*.challenge").Single();
        Assert.AreEqual(-1, File.ReadAllBytes(path).AsSpan().IndexOf("synthetic-challenge-token"u8));

        var reopened = profile.Open(ProfileOwner);
        Assert.AreEqual(challenge, reopened.LoadChallenge());
        Assert.IsNull(profile.Open(ProfileOwner with { Generation = ProfileOwner.Generation + 1 }).LoadChallenge());
        Assert.AreEqual(TelegramChallengeKind.Code.ToString(), challenge.ToString());
        reopened.DeleteRevokedSession();
        Assert.IsNull(reopened.Load());
        Assert.IsNull(reopened.LoadChallenge());
    }

    [TestMethod]
    public void CaptureRecordsBindToArchiveAccountAndPurposeAcrossReauthorization()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("Capture source references require Windows DPAPI.");

        using var profile = new PrivateProfile();
        var owner = profile.Open(ProfileOwner);
        byte[] clear = [10, 20, 30];
        var encrypted = owner.ProtectCaptureRecord(TelegramCaptureSecret.OriginalReference, clear);
        CollectionAssert.AreEqual(new byte[3], clear);
        var reauthorized = profile.Open(ProfileOwner with { Generation = ProfileOwner.Generation + 1, RegistrationRevision = Guid.NewGuid() });
        CollectionAssert.AreEqual(new byte[] { 10, 20, 30 }, reauthorized.ReadCaptureRecord(TelegramCaptureSecret.OriginalReference, encrypted));
        var neighbor = profile.Open(ProfileOwner with { Account = new AccountArchive(1, 12) });
        Assert.ThrowsExactly<CryptographicException>(() => neighbor.ReadCaptureRecord(TelegramCaptureSecret.OriginalReference, encrypted));
        Assert.ThrowsExactly<CryptographicException>(() => owner.ReadCaptureRecord(TelegramCaptureSecret.Evidence, encrypted));
    }

    private static TelegramSessionOwner ProfileOwner { get; } = new(
        new ArchiveIdentity("0123456789abcdef0123456789abcdef"),
        new AccountArchive(1, 11), Guid.Parse("501fd1159b1d4c13b9104a2ee9a4bd41"), 4);

    private sealed class PrivateProfile : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("TeleVault-session-");

        internal PrivateProfile()
        {
            Path = System.IO.Path.Combine(_root.FullName, "profile");
            using var profile = new WindowsArchiveFiles().PinPrivate(Path, create: true);
        }

        internal string Path { get; }
        internal string Sessions => System.IO.Path.Combine(Path, "telegram-sessions");
        internal ProtectedTelegramSession Open(TelegramSessionOwner owner) => new(Path, owner, binding => binding == owner, new DpapiSecretProtector(), new WindowsArchiveFiles());
        public void Dispose() => _root.Delete(recursive: true);
    }
}

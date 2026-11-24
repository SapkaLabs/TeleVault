using TeleVault.Platform.Windows;
using System.Runtime.Versioning;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Tests;

[TestClass]
[SupportedOSPlatform("windows")]
public sealed class WindowsTelegramRegistrationTests
{
    [TestMethod]
    public void ReplacesOnlyARegistrationWithoutDependentAccounts()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("Registration uses current-user Windows DPAPI.");

        using var fixture = new Fixture();
        using var archive = fixture.Open();
        var store = new ProtectedTelegramRegistration(fixture.Profile, archive.Identity,
            archive.ReadTelegramRegistration, archive.TrySaveTelegramRegistration, new DpapiSecretProtector(), new WindowsArchiveFiles());
        var initial = new TelegramApplicationRegistration(1, "0123456789abcdef0123456789abcdef");
        var replacement = new TelegramApplicationRegistration(2, "fedcba9876543210fedcba9876543210");
        Guid revision = store.TrySave(1, null, initial) ?? throw new AssertFailedException("First save failed.");
        byte[] ciphertext = File.ReadAllBytes(Directory.GetFiles(fixture.Registrations).Single());
        Assert.AreEqual(-1, ciphertext.AsSpan().IndexOf("0123456789abcdef0123456789abcdef"u8));
        Assert.AreEqual(initial.ApiHash, store.Read(1, revision)?.ApiHash);
        Assert.IsNull(store.Read(2, revision));

        var account = archive.CreateTelegramAccount(1, "Synthetic account");
        var asking = archive.TrySaveTelegramAuthorization(account, account.Authorization with
        {
            Generation = 1, Registration = revision, Attempt = Guid.NewGuid(), Phase = new TelegramAccountPhase.Requesting(),
        }) ?? throw new AssertFailedException("Could not start synthetic attempt.");
        Assert.IsNull(store.TrySave(1, revision, replacement));
        Assert.AreEqual(revision, archive.ReadTelegramRegistration(1));
        Assert.AreEqual(initial.ApiHash, store.Read(1, revision)?.ApiHash);
        Assert.HasCount(1, Directory.GetFiles(fixture.Registrations));

        Assert.IsNotNull(archive.TrySaveTelegramAuthorization(asking, asking.Authorization with
        {
            Generation = 2, Registration = null, Attempt = null, Phase = new TelegramAccountPhase.Disconnected(),
        }));
        Guid next = store.TrySave(1, revision, replacement) ?? throw new AssertFailedException("Replacement failed.");
        Assert.AreEqual(next, archive.ReadTelegramRegistration(1));
        Assert.AreEqual(replacement.ApiHash, store.Read(1, next)?.ApiHash);
        Assert.IsNull(store.Read(1, revision));
        Assert.HasCount(1, Directory.GetFiles(fixture.Registrations));
    }

    [TestMethod]
    public void DoesNotPublishARevisionWhenProtectedStorageRejectsTheWrite()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("Registration uses current-user Windows DPAPI.");

        using var fixture = new Fixture();
        using var archive = fixture.Open();
        File.WriteAllText(fixture.Registrations, "synthetic obstruction");
        var store = new ProtectedTelegramRegistration(fixture.Profile, archive.Identity,
            archive.ReadTelegramRegistration, archive.TrySaveTelegramRegistration, new DpapiSecretProtector(), new WindowsArchiveFiles());
        var registration = new TelegramApplicationRegistration(1, "0123456789abcdef0123456789abcdef");
        Assert.ThrowsExactly<IOException>(() => store.TrySave(1, null, registration));
        Assert.IsNull(archive.ReadTelegramRegistration(1));
        Assert.AreEqual("synthetic obstruction", File.ReadAllText(fixture.Registrations));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("TeleVault-registration-");
        private readonly string _archive;

        internal Fixture()
        {
            Profile = Path.Combine(_root.FullName, "profile");
            _archive = Path.Combine(_root.FullName, "archive");
            Directory.CreateDirectory(_archive);
            using var profile = new WindowsArchiveFiles().PinFolder(Profile, create: true);
        }

        internal string Profile { get; }
        internal string Registrations => Path.Combine(Profile, "telegram-registration");

        internal IArchiveMetadata Open() =>
            SqliteArchiveDatabase.Open(_archive, new ArchiveIdentity("0123456789abcdef0123456789abcdef"), create: true);

        public void Dispose() => _root.Delete(recursive: true);
    }
}

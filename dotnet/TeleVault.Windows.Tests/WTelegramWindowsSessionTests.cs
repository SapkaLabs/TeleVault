using TeleVault.Platform.Windows;
using System.Runtime.Versioning;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;
using TL;

namespace TeleVault.Worker.Tests;

[TestClass]
public sealed class WTelegramWindowsSessionTests
{
    [TestMethod]
    public async Task CommandsRequiringAChallengeFailBeforeConnecting()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("The client authorization store requires Windows DPAPI.");

        var root = Directory.CreateTempSubdirectory("TeleVault-login-");
        try
        {
            string profile = Path.Combine(root.FullName, "profile");
            using (new WindowsArchiveFiles().PinPrivate(profile, create: true)) { }
            var owner = new TelegramSessionOwner(new ArchiveIdentity("0123456789abcdef0123456789abcdef"),
                new AccountArchive(1, 11), Guid.NewGuid(), 1);
            bool current = true;
            var session = new ProtectedTelegramSession(profile, owner, binding => current && binding == owner, new DpapiSecretProtector(), new WindowsArchiveFiles());
            var registration = new TelegramApplicationRegistration(1, "0123456789abcdef0123456789abcdef");
            Assert.ThrowsExactly<FileNotFoundException>(() => new WTelegramAccountClient(registration, session, requireExistingSession: true));
            await using var adapter = new WTelegramAccountClient(registration, session, requireExistingSession: false);

            var unsupported = new TelegramLoginReply.Failed(TelegramLoginProblem.UnsupportedChallenge);
            Assert.AreEqual(unsupported, await adapter.SubmitCodeAsync("12345"));
            Assert.AreEqual(unsupported, await adapter.SubmitPasswordAsync("synthetic-password"));
            Assert.AreEqual(unsupported, await adapter.ResendCodeAsync());
            Assert.AreEqual(new TelegramLoginReply.Failed(TelegramLoginProblem.FreshLoginRequired), await adapter.VerifyAsync());
            Assert.IsFalse(Directory.Exists(Path.Combine(profile, "telegram-sessions")));

            current = false;
            Assert.ThrowsExactly<IOException>(() => session.Save([42]));
            Assert.AreEqual(new TelegramLoginReply.Failed(TelegramLoginProblem.ServiceUnavailable), await adapter.VerifyAsync());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}

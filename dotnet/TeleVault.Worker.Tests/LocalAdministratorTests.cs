using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Browser;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Tests;

[TestClass]
public sealed class LocalAdministratorTests
{
    [TestMethod]
    public void SetupPersistsOnlyVerifiersAndRecoveryRevokesPriorCodesAndGrants()
    {
        var folder = Directory.CreateTempSubdirectory("TeleVault-admin-");
        var identity = new ArchiveIdentity("0123456789abcdef0123456789abcdef");
        const string first = "synthetic original password";
        const string replacement = "synthetic replacement password";
        string[] original;
        try
        {
            using (var database = SqliteArchiveDatabase.Open(folder.FullName, identity, create: true))
            {
                var service = new LocalAdministrator(database, new OwnerBrowserAccess(1, TimeProvider.System), TimeProvider.System);
                string setup = service.LaunchPath["/#setup=".Length..];
                Assert.ThrowsExactly<BrowserAccessExpiredException>(() => service.Configure("wrong token", first));
                Assert.ThrowsExactly<ArgumentException>(() => service.Configure(setup, "short"));
                original = service.Configure(setup, first);
                Assert.AreEqual(8, original.Distinct().Count());
                Assert.AreEqual("/", service.LaunchPath);
                Assert.ThrowsExactly<BrowserAccessExpiredException>(() => service.Configure(setup, replacement));
                var stored = database.ReadAdministrator()!;
                Assert.AreNotEqual(first, stored.PasswordHash);
                Assert.IsFalse(original.Any(code => stored.RecoveryHashes.Contains(code, StringComparison.Ordinal)));
            }

            using var reopened = SqliteArchiveDatabase.Open(folder.FullName, identity, create: false);
            var access = new OwnerBrowserAccess(1, TimeProvider.System, reopened.ReadWorkspaceAccess);
            var administrator = new LocalAdministrator(reopened, access, TimeProvider.System);
            Assert.ThrowsExactly<BrowserAccessExpiredException>(() => administrator.SignIn(replacement));
            string bearer = administrator.SignIn(first);
            using var active = access.ResolvePrincipal(bearer).OpenStream();
            Assert.ThrowsExactly<BrowserAccessExpiredException>(() => administrator.RotateCodes("invalid"));
            string[] rotated = administrator.RotateCodes(bearer);
            Assert.ThrowsExactly<BrowserAccessExpiredException>(() => administrator.Recover(original[0], replacement));
            string[] recovered = administrator.Recover(rotated[0], replacement);
            Assert.IsTrue(active.Revoked.IsCancellationRequested);
            Assert.ThrowsExactly<BrowserAccessExpiredException>(() => access.ResolvePrincipal(bearer));
            Assert.ThrowsExactly<BrowserAccessExpiredException>(() => administrator.Recover(rotated[0], first));
            Assert.ThrowsExactly<BrowserAccessExpiredException>(() => administrator.Recover(rotated[1], first));
            Assert.ThrowsExactly<BrowserAccessExpiredException>(() => administrator.SignIn(first));
            Assert.IsNotNull(access.ResolvePrincipal(administrator.SignIn(replacement)));
            Assert.IsNotEmpty(administrator.Recover(recovered[0], first));
        }
        finally { folder.Delete(recursive: true); }
    }
}

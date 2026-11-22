using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Application;
using TeleVault.Worker.Browser;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Tests;

[TestClass]
public sealed class ReaderPrincipalIsolationTests
{
    [TestMethod]
    public void AccountListingCannotUseAnotherWorkspacesId()
    {
        var root = Directory.CreateTempSubdirectory("TeleVault-scope-");
        try
        {
            using var archive = SqliteArchiveMetadata.Open(root.FullName,
                new ArchiveIdentity("0123456789abcdef0123456789abcdef"), create: true);
            using var connection = new SqliteConnection($"Data Source={Path.Combine(root.FullName, "archive.sqlite3")};Pooling=False");
            connection.Open();
            using var seed = connection.CreateCommand();
            seed.CommandText = """
                INSERT INTO workspaces VALUES (2);
                INSERT INTO accounts (workspace_id, id, name) VALUES (1, 7, 'synthetic A'), (2, 7, 'synthetic B');
                """;
            seed.ExecuteNonQuery();
            var access = new OwnerBrowserAccess(2, TimeProvider.System);
            var token = access.Exchange(access.MintLaunchPath().Split('#')[1]);
            var principal = access.ResolvePrincipal(token);
            var reader = new ReaderOperations(archive, null!, "1.0.0");

            Assert.AreEqual("synthetic B", reader.Accounts(principal, 2).Single().Name);
            var foreign = Assert.ThrowsExactly<KeyNotFoundException>(() => reader.Accounts(principal, 1));
            var missing = Assert.ThrowsExactly<KeyNotFoundException>(() => reader.Accounts(principal, 999));
            Assert.AreEqual(missing.Message, foreign.Message);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}

using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Tests;

[TestClass]
public sealed class SqliteTelegramAuthorizationTests
{
    [TestMethod]
    public void StaleReplyCannotReactivateOneAccountOrChangeAnother()
    {
        using var fixture = new Fixture();
        Guid registration = Guid.NewGuid();
        using (var archive = fixture.Open(create: true))
        {
            Assert.IsTrue(archive.TrySaveTelegramRegistration(1, null, registration));
            var first = archive.CreateTelegramAccount(1, "First synthetic account");
            var second = archive.CreateTelegramAccount(1, "Second synthetic account");
            first = Save(archive, first, first.Authorization with
            {
                Generation = 1, Attempt = Guid.NewGuid(), Registration = registration,
                Phase = new TelegramAccountPhase.Checking(),
            });
            second = Save(archive, second, second.Authorization with
            {
                Generation = 1, TelegramUser = 202, Registration = registration,
                Phase = new TelegramAccountPhase.Connected(false),
            });
            var firstOwner = new TelegramSessionOwner(fixture.Identity, first.Scope, registration, 1);
            Assert.IsTrue(archive.IsTelegramSessionCurrent(firstOwner));
            Assert.IsFalse(archive.IsTelegramSessionCurrent(firstOwner with { Generation = 2 }));
            Assert.IsFalse(archive.TrySaveTelegramRegistration(1, registration, Guid.NewGuid()));

            var revoking = Save(archive, first, first.Authorization with
            {
                Attempt = null, UnconfirmedLogin = true, Phase = new TelegramAccountPhase.Revoking(),
            });
            Assert.IsNull(archive.TrySaveTelegramAuthorization(first, first.Authorization with
            {
                TelegramUser = 101, Phase = new TelegramAccountPhase.Connected(false),
            }));
            Assert.AreEqual(0L, fixture.Scalar("SELECT SourceEnabled FROM AccountControl WHERE AccountId = 1"));
            Assert.AreEqual(1L, fixture.Scalar("SELECT SourceEnabled FROM AccountControl WHERE AccountId = 2"));
            Assert.AreEqual(0L, fixture.Scalar("SELECT paused FROM AccountControl WHERE AccountId = 2"));
            Assert.AreEqual(second.Authorization.Revision,
                archive.ReadTelegramSetup(1).Accounts.Single(account => account.Scope == second.Scope).Authorization.Revision);

            Save(archive, revoking, revoking.Authorization with
            {
                Generation = 2, Registration = null, UnconfirmedLogin = false,
                Phase = new TelegramAccountPhase.Disconnected(),
            });
            Assert.IsFalse(archive.IsTelegramSessionCurrent(firstOwner));
        }

        using var reopened = fixture.Open();
        var setup = reopened.ReadTelegramSetup(1);
        Assert.AreEqual(registration, setup.Registration);
        Assert.HasCount(2, setup.Accounts);
        Assert.IsInstanceOfType<TelegramAccountPhase.Disconnected>(setup.Accounts[0].Authorization.Phase);
        Assert.AreEqual(202L, setup.Accounts[1].Authorization.TelegramUser);
    }

    [TestMethod]
    public void AccountEventAndCaptureAuthorityRollBackTogether()
    {
        using var fixture = new Fixture();
        using var archive = fixture.Open(create: true);
        Guid registration = Guid.NewGuid();
        Assert.IsTrue(archive.TrySaveTelegramRegistration(1, null, registration));
        var account = archive.CreateTelegramAccount(1, "Synthetic account");
        var connected = account.Authorization with
        {
            Generation = 1, TelegramUser = 101, Registration = registration,
            Phase = new TelegramAccountPhase.Connected(false),
        };
        long notification = fixture.Scalar("SELECT HighWater FROM BrowserStream WHERE WorkspaceId = 1");
        fixture.Execute("""
            CREATE TRIGGER fail_account_notice BEFORE INSERT ON BrowserNotification WHEN NEW.resource = 2
            BEGIN SELECT RAISE(ABORT, 'synthetic account notice failure'); END;
            """);
        Assert.ThrowsExactly<SqliteException>(() => archive.TrySaveTelegramAuthorization(account, connected));
        Assert.AreEqual(account.Authorization, archive.ReadTelegramSetup(1).Accounts.Single().Authorization);
        Assert.AreEqual(0L, fixture.Scalar("SELECT COUNT(*) FROM AccountControl WHERE SourceEnabled"));
        Assert.AreEqual(notification, fixture.Scalar("SELECT HighWater FROM BrowserStream WHERE WorkspaceId = 1"));

        fixture.Execute("DROP TRIGGER fail_account_notice");
        var accepted = Save(archive, account, connected);
        Assert.AreEqual(1L, fixture.Scalar("SELECT SourceEnabled FROM AccountControl"));
        Assert.AreEqual(2L, fixture.Scalar("SELECT resource FROM BrowserNotification ORDER BY id DESC LIMIT 1"));
        Assert.IsNull(archive.TrySaveTelegramAuthorization(accepted, connected with { TelegramUser = 999 }));
        Assert.AreEqual(101L, archive.ReadTelegramSetup(1).Accounts.Single().Authorization.TelegramUser);
    }

    [TestMethod]
    public void VerifiedIdentityCannotActivateInTwoWorkspaces()
    {
        using var fixture = new Fixture();
        using var archive = fixture.Open(create: true);
        fixture.Execute("""
                INSERT INTO Workspace (Id) VALUES (2);
                INSERT INTO BrowserStream (WorkspaceId, Epoch, HighWater, Floor)
                VALUES (2, '01112233-4455-6677-8899-AABBCCDDEEFF', 0, 0);
                """);
        Guid registrationA = Guid.NewGuid();
        Guid registrationB = Guid.NewGuid();
        Assert.IsTrue(archive.TrySaveTelegramRegistration(1, null, registrationA));
        Assert.IsTrue(archive.TrySaveTelegramRegistration(2, null, registrationB));
        var a = archive.CreateTelegramAccount(1, "Synthetic A");
        var b = archive.CreateTelegramAccount(2, "Synthetic B");
        Assert.AreEqual(a.Scope.AccountId, b.Scope.AccountId);
        a = Save(archive, a, a.Authorization with
        {
            Generation = 1, TelegramUser = 101, Registration = registrationA,
            Phase = new TelegramAccountPhase.Connected(false),
        });

        b = Save(archive, b, b.Authorization with
        {
            Generation = 1, TelegramUser = 101, Registration = registrationB,
            Phase = new TelegramAccountPhase.Connected(false),
        });

        var conflict = Assert.IsInstanceOfType<TelegramAccountPhase.Revoking>(b.Authorization.Phase);
        Assert.AreEqual(TelegramLoginProblem.IdentityMismatch, conflict.Problem?.Kind);
        Assert.IsNull(b.Authorization.TelegramUser);
        Assert.AreEqual(a.Authorization, archive.ReadTelegramAccount(a.Scope)!.Authorization);
        Assert.AreEqual(0L, fixture.Scalar("SELECT SourceEnabled FROM AccountControl WHERE WorkspaceId = 2"));
    }

    private static TelegramAccountSnapshot Save(
        IArchiveMetadata archive, TelegramAccountSnapshot expected, TelegramAccountAuthorization next) =>
        archive.TrySaveTelegramAuthorization(expected, next) ?? throw new AssertFailedException("Expected authorization update.");

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("TeleVault-telegram-state-");

        internal ArchiveIdentity Identity { get; } = new("0123456789abcdef0123456789abcdef");

        internal IArchiveMetadata Open(bool create = false) => SqliteArchiveDatabase.Open(_root.FullName, Identity, create);

        internal long Scalar(string sql) => (long)(Command(sql, command => command.ExecuteScalar()) ?? 0L);

        internal void Execute(string sql) => Command(sql, command => command.ExecuteNonQuery());

        private object? Command(string sql, Func<SqliteCommand, object?> execute)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(_root.FullName, "archive.sqlite3"),
                Pooling = false,
            }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return execute(command);
        }

        public void Dispose() => _root.Delete(recursive: true);
    }
}

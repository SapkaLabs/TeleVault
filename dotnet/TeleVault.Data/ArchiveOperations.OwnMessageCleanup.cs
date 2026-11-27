using System.Text.Json;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    public OwnMessageCleanup BeginOwnMessageCleanup(AccountArchive scope, long chat, long actor, OwnMessageWindow window,
        DateTimeOffset now) => _database.Write(db =>
    {
        var account = Account(db, scope, includeControl: true) ?? throw MissingTarget();
        var runs = db.InAccount<OwnMessageCleanupRow>(scope);
        if (Authorization(account) is not { Phase: TelegramAccountPhase.Connected, TelegramUser: { } user } authorization ||
            runs.Any(row => row.HoldsCapture) ||
            ReadCleanup(runs.OrderByDescending(row => row.Order).FirstOrDefault())?.RetryAfter > now)
            throw new TelegramAccountConflictException();

        var cleanup = new OwnMessageCleanup(Guid.NewGuid(), chat, actor, authorization.Generation, user, window,
            now.AddMinutes(10), OwnMessageCleanupPhase.Discovering, 0, [], []);
        db.Add(new OwnMessageCleanupRow
        {
            WorkspaceId = account.WorkspaceId, AccountId = account.AccountId, Id = cleanup.Id, Chat = chat,
            Order = db.AllocateId(), HoldsCapture = true, State = JsonSerializer.Serialize(cleanup),
        });
        SetCleanupPause(db, scope, account, true);
        return cleanup;
    });

    public OwnMessageCleanup? ReadOwnMessageCleanup(AccountArchive scope, long? chat = null, Guid? id = null) =>
        _database.Read(db => ReadCleanup(db.InAccount<OwnMessageCleanupRow>(scope)
            .Where(row => (chat == null || row.Chat == chat) && (id == null || row.Id == id)).OrderByDescending(row => row.Order).FirstOrDefault()));

    public OwnMessageCleanup? ReadActiveOwnMessageCleanup(AccountArchive scope) =>
        _database.Read(db => ReadCleanup(db.InAccount<OwnMessageCleanupRow>(scope).SingleOrDefault(row => row.HoldsCapture)));

    public OwnMessageCleanup? TrySaveOwnMessageCleanup(AccountArchive scope, OwnMessageCleanup expected, OwnMessageCleanup proposed) =>
        _database.Write(db =>
        {
            var row = db.InAccount<OwnMessageCleanupRow>(scope).SingleOrDefault(item => item.Id == expected.Id);
            if (row is null || ReadCleanup(row)!.Version != expected.Version)
                return null;
            var saved = proposed with { Version = checked(expected.Version + 1) };
            row.State = JsonSerializer.Serialize(saved);
            if (row.HoldsCapture != saved.HoldsCapture)
            {
                var account = Account(db, scope, includeControl: true) ?? throw MissingTarget();
                row.HoldsCapture = saved.HoldsCapture;
                SetCleanupPause(db, scope, account, saved.HoldsCapture);
            }
            if (expected.Phase == OwnMessageCleanupPhase.AwaitingConfirmation && saved.Phase == OwnMessageCleanupPhase.Removing)
                Audit(db, row.WorkspaceId, row.AccountId, new(saved.Actor), "telegram-own-message-cleanup-confirmed", row.Order);
            return saved;
        });

    private static OwnMessageCleanup? ReadCleanup(OwnMessageCleanupRow? row) => row is null ? null :
        JsonSerializer.Deserialize<OwnMessageCleanup>(row.State) ?? throw new InvalidDataException("Invalid Telegram cleanup state.");

    private static void SetCleanupPause(ArchiveDbContext db, AccountArchive scope, TelegramAccount account, bool cleanup)
    {
        bool paused = account.Session.WasPaused || cleanup;
        if (account.Control.Paused == paused)
            return;
        account.Control.Paused = paused;
        account.Control.Revision = new(checked(account.Control.Revision.Value + 1));
        Requeue(db, scope);
        Notify(db, scope, ArchiveResource.Account, affectsAllChats: true);
    }
}

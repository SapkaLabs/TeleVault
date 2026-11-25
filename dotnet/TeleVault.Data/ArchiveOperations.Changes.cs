using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    public ReaderChangePage ReadChanges(AccountArchive scope, long user, ReaderChangeQuery query, DateTimeOffset now)
    {
        if (query.Chat is <= 0 || query.Before is { Commit: <= 0 } or { Ordinal: < 0 } ||
            query.Before is { } before && (!Enum.IsDefined(before.Kind) || before.Kind == ReaderChangeKind.All))
            throw new ArgumentException("Invalid archived change position.");
        if (query.Filters is { } requested)
            ValidateChangeFilters(requested);
        return _database.Read(db =>
        {
            string? chatName = null;
            if (query.Chat is { } chat)
                chatName = RequireChat(db, scope, chat).Name;
            else
                RequireReaderAccount(db, scope);
            var settings = query.Chat is null ? ChangeSettings(db, scope, user) : null;
            var filters = query.Filters ?? (query.Chat is null
                ? new(settings?.Kind ?? ReaderChangeKind.All, settings?.Period ?? ReaderChangePeriod.Week)
                : new ReaderChangeFilters(ReaderChangeKind.All, ReaderChangePeriod.All));
            long? since = filters.Period switch
            {
                ReaderChangePeriod.Week => now.AddDays(-7).ToUnixTimeSeconds(),
                ReaderChangePeriod.Month => now.AddDays(-30).ToUnixTimeSeconds(),
                _ => null,
            };
            long? selectedChatsUser = SelectedChatsUser(db, scope, user);
            long through = query.Chat is null ? ChangeMarker(db, scope, selectedChatsUser) : 0;
            var page = _database.ReadChangeRows(db, scope, query.Chat, filters.Kind, since, query.Before,
                query.Chat is null && query.Before is null ? settings?.SeenThrough ?? 0 : null, selectedChatsUser);
            var topics = ReadSourceTopics(db, scope, page.Items.Select(item => item.Anchor));
            var items = page.Items.Select(item => item with { Topic = topics.GetValueOrDefault(item.Anchor) }).ToArray();
            return new ReaderChangePage(scope.AccountId, query.Chat, chatName, filters, items, page.Next, through, page.Unseen);
        });
    }

    public void SaveChangeFilters(AccountArchive scope, long user, ReaderChangeFilters filters)
    {
        ValidateChangeFilters(filters);
        Write(db =>
        {
            RequireReaderAccount(db, scope);
            var settings = ChangeSettings(db, scope, user) ?? AddChangeSettings(db, scope, user);
            settings.Kind = filters.Kind;
            settings.Period = filters.Period;
        });
    }

    public void MarkChangesSeen(AccountArchive scope, long user, long throughCommit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(throughCommit);
        Write(db =>
        {
            RequireReaderAccount(db, scope);
            if (throughCommit > ChangeMarker(db, scope, SelectedChatsUser(db, scope, user)))
                throw new ArgumentException("The change marker is ahead of the archive.");
            var settings = ChangeSettings(db, scope, user) ?? AddChangeSettings(db, scope, user);
            settings.SeenThrough = Math.Max(settings.SeenThrough, throughCommit);
        });
    }

    private static void ValidateChangeFilters(ReaderChangeFilters filters)
    {
        if (!Enum.IsDefined(filters.Kind) || !Enum.IsDefined(filters.Period))
            throw new ArgumentException("Invalid change filters.");
    }

    private static ReaderChangeSettings? ChangeSettings(ArchiveDbContext db, AccountArchive scope, long user)
    {
        var owner = new ApplicationUserId(user);
        return db.InAccount<ReaderChangeSettings>(scope).SingleOrDefault(row => row.UserId == owner);
    }

    private static ReaderChangeSettings AddChangeSettings(ArchiveDbContext db, AccountArchive scope, long user) => db.Add(
        new ReaderChangeSettings { WorkspaceId = new(scope.WorkspaceId), AccountId = new(scope.AccountId), UserId = new(user) }).Entity;

    private static long ChangeMarker(ArchiveDbContext db, AccountArchive scope, long? selectedChatsUser)
    {
        var observations = db.InAccount<MessageObservationRow>(scope);
        var transcripts = db.InAccount<ArchivedTranscript>(scope);
        if (selectedChatsUser is { } user)
        {
            var account = new TelegramAccountId(scope.AccountId);
            var chats = ChatGrants(db, new(scope.WorkspaceId), new(user)).Where(row => row.AccountId == account);
            var reactions = db.InAccount<ArchivedReactionSnapshot>(scope)
                .Where(row => chats.Any(chat => chat.PeerId == row.PeerId));
            // These are the three event IDs used by the scoped feed. Account batch IDs can also represent hidden chats.
            return Math.Max(
                observations.Where(row => chats.Any(chat => chat.PeerId == row.Message.PeerId))
                    .OrderByDescending(row => row.Id).Select(row => row.Id).FirstOrDefault().Value,
                Math.Max(
                    reactions.OrderByDescending(row => row.BatchId).Select(row => row.BatchId).FirstOrDefault().Value,
                    transcripts.Where(row => chats.Any(chat => chat.PeerId == row.Media.Observation.Message.PeerId))
                        .Max(row => (long?)row.Id) ?? 0));
        }
        var batch = db.InAccount<CaptureBatch>(scope).OrderByDescending(row => row.Id).Select(row => row.Id).FirstOrDefault();
        var observation = observations.OrderByDescending(row => row.Id).Select(row => row.Id).FirstOrDefault();
        long transcript = transcripts.OrderByDescending(row => row.Id).Select(row => row.Id).FirstOrDefault();
        return Math.Max(Math.Max(batch.Value, observation.Value), transcript);
    }
}

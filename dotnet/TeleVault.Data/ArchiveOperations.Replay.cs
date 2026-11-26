using System.Collections.Immutable;
using Microsoft.EntityFrameworkCore;
using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    private const int ReplayRetentionCount = 10_000;
    private const int ReplayRetentionSeconds = 24 * 60 * 60;

    public ArchiveCursor ReadArchiveCursor(long workspace) =>
        _database.Read(db => Cursor(db, WorkspaceKey(workspace)));

    public ArchiveReplay ReadArchiveReplay(long workspace, ArchiveCursor after, long applicationUser)
    {
        if (!after.IsWellFormed)
            return new ArchiveReplay.Rejected(ReplayRejection.Malformed);
        if (after.Archive != Identity.Value || after.Workspace != workspace)
            return new ArchiveReplay.Rejected(ReplayRejection.Foreign);
        var key = WorkspaceKey(workspace);
        return _database.Write<ArchiveReplay>(db =>
        {
            var stream = Stream(db, key);
            PruneNotifications(db, stream, 0);
            if (after.Epoch != stream.Epoch.Value.ToString("N") || after.Sequence < stream.Floor.Value)
                return new ArchiveReplay.Rejected(ReplayRejection.Expired);
            if (after.Sequence > stream.HighWater.Value)
                return new ArchiveReplay.Rejected(ReplayRejection.Future);
            var through = after with { Sequence = stream.HighWater.Value };

            // A caught-up subscriber has no committed events to fetch from this snapshot.
            if (after == through)
                return new ArchiveReplay.Available([], through);

            var cursor = new BrowserSequence(after.Sequence);
            var user = new ApplicationUserId(applicationUser);
            var grants = AccountGrants(db, key, user);
            var chatGrants = ChatGrants(db, key, user);
            var affected = db.InWorkspace<BrowserNotificationChat>(key);
            var operators = db.InWorkspace<WorkspaceMembership>(key)
                .Where(member => member.UserId == user && member.Active &&
                    (member.Role == WorkspaceRole.Owner || member.Role == WorkspaceRole.Operator));
            var events = db.InWorkspace<BrowserNotification>(key)
                .Where(row => row.Id > cursor && (row.Resource != ArchiveResource.Work || operators.Any()) &&
                    (row.AccountId == null && operators.Any() || grants.Any(grant => grant.AccountId == row.AccountId) ||
                    chatGrants.Any(grant => grant.AccountId == row.AccountId && (row.AffectsAllChats ||
                        affected.Any(chat => chat.NotificationId == row.Id && chat.AccountId == grant.AccountId && chat.PeerId == grant.PeerId)))))
                .OrderBy(row => row.Id)
                .Select(row => new { row.Id, row.AccountId, row.Resource })
                .Take(ArchiveStorageFacts.SubscriberEventLimit + 1).ToList();
            if (events.Count > ArchiveStorageFacts.SubscriberEventLimit)
                return new ArchiveReplay.Rejected(ReplayRejection.SlowReader);
            return new ArchiveReplay.Available(events.Select(row =>
                new ArchiveNotification(1, after with { Sequence = row.Id.Value }, row.AccountId?.Value, row.Resource)).ToImmutableArray(),
                through);
        });
    }

    public void MaintainBrowserReplay(long workspace) =>
        Write(db => PruneNotifications(db, Stream(db, WorkspaceKey(workspace)), 0));

    private ArchiveCursor Cursor(ArchiveDbContext db, WorkspaceId workspace) => Cursor(Stream(db, workspace));

    private ArchiveCursor Cursor(BrowserStream stream) =>
        new(Identity.Value, stream.Epoch.Value.ToString("N"), stream.WorkspaceId.Value, stream.HighWater.Value);

    private static BrowserStream Stream(ArchiveDbContext db, WorkspaceId workspace) =>
        db.Set<BrowserStream>().Local.FirstOrDefault(row => row.WorkspaceId == workspace) ??
        db.InWorkspace<BrowserStream>(workspace).SingleOrDefault() ?? throw MissingTarget();

    private static void Notify(ArchiveDbContext db, AccountArchive scope, ArchiveResource resource,
        IEnumerable<PeerId>? affected = null, bool affectsAllChats = false) =>
        Notify(db, new(scope.WorkspaceId), new(scope.AccountId), resource, affected, affectsAllChats);

    private static void Notify(ArchiveDbContext db, WorkspaceId workspace, TelegramAccountId? account, ArchiveResource resource,
        IEnumerable<PeerId>? affected = null, bool affectsAllChats = false)
    {
        var stream = Stream(db, workspace);
        var next = new BrowserSequence(checked(stream.HighWater.Value + 1));
        stream.HighWater = next;
        db.Add(new BrowserNotification
        {
            WorkspaceId = workspace, AccountId = account, Id = next, Resource = resource, CommittedAt = Now, AffectsAllChats = affectsAllChats,
        });
        if (account is { } accountId && affected is not null)
            foreach (var chat in affected.Distinct())
                db.Add(new BrowserNotificationChat { WorkspaceId = workspace, AccountId = accountId, NotificationId = next, PeerId = chat });
        int pending = db.Set<BrowserNotification>().Local.Count(row => row.WorkspaceId == workspace &&
            db.Entry(row).State == EntityState.Added);
        PruneNotifications(db, stream, pending);
    }

    private static void PruneNotifications(ArchiveDbContext db, BrowserStream stream, int pending)
    {
        var events = db.InWorkspace<BrowserNotification>(stream.WorkspaceId);
        long cutoff = Now - ReplayRetentionSeconds;
        var expired = events.Where(row => row.CommittedAt <= cutoff).OrderByDescending(row => row.Id)
            .Select(row => (BrowserSequence?)row.Id).FirstOrDefault();
        var overCount = stream.HighWater.Value > ReplayRetentionCount
            ? events.OrderByDescending(row => row.Id).Skip(ReplayRetentionCount - pending)
                .Select(row => (BrowserSequence?)row.Id).FirstOrDefault()
            : null;
        var floor = new BrowserSequence(Math.Max(expired?.Value ?? 0, overCount?.Value ?? 0));
        if (floor > stream.Floor)
        {
            events.Where(row => row.Id <= floor).ExecuteDelete();
            stream.Floor = floor;
        }
    }
}

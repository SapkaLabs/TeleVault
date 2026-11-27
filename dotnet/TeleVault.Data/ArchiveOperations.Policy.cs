using System.Text;
using Microsoft.EntityFrameworkCore;
using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    public LiveCaptureAuthority? ReadTelegramDiscoveryAuthority(AccountArchive scope) => _database.Read(db =>
    {
        var control = db.InAccount<AccountControl>(scope).SingleOrDefault(row => row.SourceEnabled);
        return control is null ? null : new LiveCaptureAuthority(scope, control.Generation.Value, control.PolicyRevision.Value,
            control.Revision.Value);
    });

    public TelegramCatalogPage ReadTelegramCatalog(AccountArchive scope, long after, string search)
    {
        if (after < 0 || Encoding.UTF8.GetByteCount(search) > 256)
            throw new ArgumentException("Invalid Telegram chat catalog page.");
        return _database.Read(db =>
        {
            var policy = Policy(db, scope);
            var start = new PeerId(after);
            var term = SortName(search);
            var peers = db.InAccount<Peer>(scope).Where(row => row.Id > start && row.SortName.Contains(term))
                .OrderBy(row => row.Id).Take(101).ToList();
            return new TelegramCatalogPage(new(policy.Desired.Value, policy.Applied.Value), peers.Take(100)
                .Select(row => new TelegramCatalogChat(row.Id.Value, row.Name, row.Selected, new(row.Kind, row.SourceId.Value)))
                .ToArray(), peers.Count > 100 ? peers[99].Id.Value : null);
        });
    }

    public TelegramPolicyRevisions? TrySetTelegramSelection(AccountArchive scope, long expected, IReadOnlyList<TelegramSelectionEdit> edits)
    {
        if (expected < 0 || edits.Count is < 1 or > 256 || edits.Any(edit => edit.Chat <= 0) ||
            edits.Select(edit => edit.Chat).Distinct().Count() != edits.Count)
            throw new ArgumentException("Invalid Telegram chat selection.", nameof(edits));

        return _database.Write<TelegramPolicyRevisions?>(db =>
        {
            var policy = Policy(db, scope);
            if (policy.Desired.Value != expected)
                return null;
            var selection = edits.ToDictionary(edit => new PeerId(edit.Chat), edit => edit.Selected);
            var ids = selection.Keys.ToArray();
            var peers = db.InAccount<Peer>(scope).Where(row => ids.Contains(row.Id)).ToList();
            if (peers.Count != ids.Length)
                throw MissingTarget();

            var changes = peers.Where(peer => peer.Selected != selection[peer.Id]).ToList();
            if (changes.Count == 0)
                return new(policy.Desired.Value, policy.Applied.Value);
            var revision = new PolicyRevision(checked(policy.Desired.Value + 1));
            policy.Desired = revision;
            var control = db.InAccount<AccountControl>(scope).Single();
            control.PolicyRevision = revision;
            control.Revision = new(checked(control.Revision.Value + 1));
            Requeue(db, scope);
            db.Add(new CapturePolicyRevision
            {
                WorkspaceId = policy.WorkspaceId, AccountId = policy.AccountId, Revision = revision, At = Now,
            });
            foreach (var peer in changes)
            {
                peer.Selected = selection[peer.Id];
                db.Add(new CaptureSelection
                {
                    WorkspaceId = peer.WorkspaceId, AccountId = peer.AccountId, Revision = revision,
                    PeerId = peer.Id, Selected = peer.Selected,
                });
                if (peer.Selected && (peer.InitialBackfillComplete ||
                    !Enqueue(db, peer, ArchiveJobKind.Backfill, FormattableString.Invariant($"chat:{peer.Id.Value}"))))
                    Enqueue(db, peer, ArchiveJobKind.Reconciliation,
                        FormattableString.Invariant($"chat:{peer.Id.Value}:revision:{revision.Value}"));
            }
            Notify(db, scope, ArchiveResource.Account, changes.Select(peer => peer.Id));
            return new(revision.Value, policy.Applied.Value);
        });
    }

    public TelegramLivePlan? ReadTelegramLivePlan(AccountArchive scope) => _database.Read(db =>
    {
        var row = db.InAccount<TelegramAccount>(scope).Where(row => row.Control.SourceEnabled && !row.Control.Paused)
            .Select(row => new { row.Control, row.Policy }).SingleOrDefault();
        if (row is null)
            return null;
        var peers = db.InAccount<Peer>(scope).Where(row => row.Selected).OrderBy(row => row.SourceId)
            .Select(row => new { row.Kind, row.SourceId }).ToList();
        var authority = new LiveCaptureAuthority(scope, row.Control.Generation.Value, row.Control.PolicyRevision.Value,
            row.Control.Revision.Value);
        return new TelegramLivePlan(authority, peers.Count != 0, row.Policy.Desired != row.Policy.Applied,
            peers.Where(peer => peer.Kind == TelegramPeerKind.Channel).Select(peer => peer.SourceId.Value).ToArray());
    });

    public bool TryPublishTelegramDiscovery(LiveCaptureAuthority authority, IReadOnlyList<DiscoveredTelegramChat> chats,
        IReadOnlyList<DiscoveredTelegramFolder>? folders = null)
    {
        // The requested Telegram page size does not constrain the returned vector.
        if (chats.Any(chat => chat.Name.Length == 0 || Encoding.UTF8.GetByteCount(chat.Name) > 1024 ||
            chat.Participants is < 0 || !ValidPeerPhoto(chat.Photo)))
            throw new ArgumentException("Invalid Telegram chat discovery page.", nameof(chats));
        if (folders is not null)
            ValidateFolders(folders);
        var scope = authority.Scope;
        return _database.Write(db =>
        {
            if (!HasAuthority(db, authority, allowPaused: true))
                return false;
            var sourceIds = chats.Select(chat => new SourcePeerId(chat.Peer.Id)).Distinct().ToArray();
            var known = db.InAccount<Peer>(scope).Where(row => sourceIds.Contains(row.SourceId))
                .ToDictionary(row => new TelegramPeer(row.Kind, row.SourceId.Value));
            var affected = new HashSet<PeerId>();
            bool foldersChanged = SaveFolders(db, scope, folders, affected);
            long now = CaptureTime;
            var folderIds = folders?.Select(item => item.Id).ToHashSet();
            var peerIds = known.Values.Select(peer => peer.Id).ToArray();
            var aliases = db.InAccount<TelegramPeerAlias>(scope).Where(row => peerIds.Contains(row.PeerId))
                .Select(row => new { row.PeerId, row.Name }).ToList().Select(row => (row.PeerId, row.Name)).ToHashSet();
            var memberships = folderIds is null ? null : ReadFolderMemberships(db, scope, peerIds, folderIds);
            PeerId? highest = null;
            foreach (var chat in chats.DistinctBy(item => item.Peer))
            {
                bool changed = false;
                if (!known.TryGetValue(chat.Peer, out var row))
                {
                    highest ??= db.InAccount<Peer>(scope).OrderByDescending(item => item.Id)
                        .Select(item => (PeerId?)item.Id).FirstOrDefault() ?? new PeerId(0);
                    highest = new PeerId(checked(highest.Value.Value + 1));
                    row = new Peer
                    {
                        WorkspaceId = new(scope.WorkspaceId), AccountId = new(scope.AccountId), Id = highest.Value,
                        SearchId = new(db.AllocateId()),
                        Kind = chat.Peer.Kind, SourceId = new(chat.Peer.Id),
                    };
                    db.Add(row);
                    known.Add(chat.Peer, row);
                }
                if (row.Name != chat.Name)
                {
                    row.Name = chat.Name;
                    row.SortName = SortName(chat.Name);
                    changed = true;
                }
                if (chat.Forum is { } forum && row.TelegramForum != forum)
                {
                    row.TelegramForum = forum;
                    changed = true;
                }
                if (chat.Participants is { } count && row.TelegramParticipants != count)
                {
                    row.TelegramParticipants = count;
                    changed = true;
                }
                if (chat.Broadcast is { } broadcast && row.TelegramBroadcast != broadcast)
                {
                    row.TelegramBroadcast = broadcast;
                    changed = true;
                }
                string? username = TelegramAlias.Normalized(chat.Username);
                if (row.TelegramUsername != username)
                {
                    row.TelegramUsername = username;
                    changed = true;
                }
                if (chat.Photo is { } picture)
                    changed |= RecordPeerPhoto(db, scope, row.Id, picture, now);
                if (chat.Archived is { } archived && row.TelegramArchived != archived)
                {
                    row.TelegramArchived = archived;
                    changed = true;
                }
                if (username is { } alias && aliases.Add((row.Id, alias)))
                {
                    db.Add(new TelegramPeerAlias { WorkspaceId = row.WorkspaceId, AccountId = row.AccountId, PeerId = row.Id, Name = alias });
                    changed = true;
                }
                if (folderIds is not null && chat.Folders is not null)
                    changed |= SaveFolderMembership(db, row, chat.Folders, folderIds, memberships![row.Id]);
                if (changed)
                    affected.Add(row.Id);
            }
            if (foldersChanged || affected.Count != 0)
                Notify(db, scope, ArchiveResource.Account, affected);
            return true;
        });
    }

    public bool TryPublishTelegramFolders(LiveCaptureAuthority authority, TelegramFolderPage page)
    {
        ValidateFolders(page.Folders);
        var scope = authority.Scope;
        return _database.Write(db =>
        {
            if (!HasAuthority(db, authority))
                return false;
            var affected = new HashSet<PeerId>();
            bool foldersChanged = SaveFolders(db, scope, page.Folders, affected);
            if (page.Memberships.Count != 0 && page.Folders.Count != 0)
            {
                var folderIds = page.Folders.Select(folder => folder.Id).ToHashSet();
                var sourceIds = page.Memberships.Select(member => new SourcePeerId(member.Peer.Id)).Distinct().ToArray();
                var peers = db.InAccount<Peer>(scope).AsNoTracking().Where(row => sourceIds.Contains(row.SourceId))
                    .ToDictionary(row => new TelegramPeer(row.Kind, row.SourceId.Value));
                var existing = ReadFolderMemberships(db, scope, peers.Values.Select(peer => peer.Id).ToArray(), folderIds);
                foreach (var member in page.Memberships.DistinctBy(member => member.Peer))
                    if (peers.TryGetValue(member.Peer, out var peer) && SaveFolderMembership(db, peer, member.Folders, folderIds, existing[peer.Id]))
                        affected.Add(peer.Id);
            }
            if (foldersChanged || affected.Count != 0)
                Notify(db, scope, ArchiveResource.Account, affected);
            return true;
        });
    }

    private static void ValidateFolders(IReadOnlyList<DiscoveredTelegramFolder> folders)
    {
        if (folders.Any(item => item.Id <= 0 || item.Name.Length is 0 or > 256 || item.Emoji?.Length > 64) ||
            folders.Select(item => item.Id).Distinct().Count() != folders.Count)
            throw new ArgumentException("Invalid Telegram folder snapshot.", nameof(folders));
    }

    private static ILookup<PeerId, TelegramChatFolderMember> ReadFolderMemberships(ArchiveDbContext db, AccountArchive scope,
        PeerId[] peers, HashSet<int> folders) => db.InAccount<TelegramChatFolderMember>(scope)
        .Where(row => peers.Contains(row.PeerId) && folders.Contains(row.FolderId)).ToList().ToLookup(row => row.PeerId);

    private static bool SaveFolderMembership(ArchiveDbContext db, Peer peer, IReadOnlyList<int> folders, HashSet<int> known,
        IEnumerable<TelegramChatFolderMember> previous)
    {
        var desired = folders.Where(known.Contains).ToHashSet();
        bool changed = false;
        foreach (var old in previous)
        {
            if (desired.Remove(old.FolderId))
                continue;
            db.Remove(old);
            changed = true;
        }
        foreach (int folder in desired)
            db.Add(new TelegramChatFolderMember
                { WorkspaceId = peer.WorkspaceId, AccountId = peer.AccountId, PeerId = peer.Id, FolderId = folder });
        return changed || desired.Count != 0;
    }

    private static bool SaveFolders(ArchiveDbContext db, AccountArchive scope, IReadOnlyList<DiscoveredTelegramFolder>? folders,
        HashSet<PeerId> affected)
    {
        if (folders is null)
            return false;
        var existing = db.InAccount<TelegramChatFolder>(scope).ToDictionary(row => row.Id);
        var changed = new HashSet<int>();
        for (int position = 0; position < folders.Count; position++)
        {
            var folder = folders[position];
            if (!existing.Remove(folder.Id, out var row))
            {
                row = new TelegramChatFolder { WorkspaceId = new(scope.WorkspaceId), AccountId = new(scope.AccountId), Id = folder.Id };
                db.Add(row);
            }
            if (row.Name == folder.Name && row.Emoji == folder.Emoji && row.Position == position)
                continue;
            (row.Name, row.Emoji, row.Position) = (folder.Name, folder.Emoji, position);
            changed.Add(folder.Id);
        }
        changed.UnionWith(existing.Keys);
        if (changed.Count == 0)
            return false;
        affected.UnionWith(db.InAccount<TelegramChatFolderMember>(scope).Where(row => changed.Contains(row.FolderId))
            .Select(row => row.PeerId).Distinct().ToArray());
        if (existing.Count > 0)
        {
            var removed = existing.Keys.ToArray();
            db.InAccount<TelegramChatFolderMember>(scope).Where(row => removed.Contains(row.FolderId)).ExecuteDelete();
            db.RemoveRange(existing.Values);
        }
        return true;
    }

    private static CapturePolicy Policy(ArchiveDbContext db, AccountArchive scope) =>
        db.InAccount<CapturePolicy>(scope).SingleOrDefault() ?? throw MissingTarget();
}

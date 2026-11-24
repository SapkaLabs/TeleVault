using System.Text;
using Microsoft.EntityFrameworkCore;
using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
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
                if (peer.Selected && !Enqueue(db, peer, ArchiveJobKind.Backfill, FormattableString.Invariant($"chat:{peer.Id.Value}")))
                    Enqueue(db, peer, ArchiveJobKind.Reconciliation,
                        FormattableString.Invariant($"chat:{peer.Id.Value}:revision:{revision.Value}"));
            }
            Notify(db, scope, ArchiveResource.Account);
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

    public bool TryPublishTelegramDiscovery(LiveCaptureAuthority authority, IReadOnlyList<DiscoveredTelegramChat> chats)
    {
        // The requested Telegram page size does not constrain the returned vector.
        if (chats.Any(chat => chat.Name.Length == 0 || Encoding.UTF8.GetByteCount(chat.Name) > 1024))
            throw new ArgumentException("Invalid Telegram chat discovery page.", nameof(chats));
        var scope = authority.Scope;
        return _database.Write(db =>
        {
            if (!HasAuthority(db, authority))
                return false;
            var sourceIds = chats.Select(chat => new SourcePeerId(chat.Peer.Id)).Distinct().ToArray();
            var known = db.InAccount<Peer>(scope).Where(row => sourceIds.Contains(row.SourceId))
                .ToDictionary(row => new TelegramPeer(row.Kind, row.SourceId.Value));
            PeerId? highest = null;
            bool changed = false;
            foreach (var chat in chats)
            {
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
                if (row.Name == chat.Name)
                    continue;
                row.Name = chat.Name;
                row.SortName = SortName(chat.Name);
                changed = true;
            }
            if (changed)
                Notify(db, scope, ArchiveResource.Account);
            return true;
        });
    }

    private static CapturePolicy Policy(ArchiveDbContext db, AccountArchive scope) =>
        db.InAccount<CapturePolicy>(scope).SingleOrDefault() ?? throw MissingTarget();
}

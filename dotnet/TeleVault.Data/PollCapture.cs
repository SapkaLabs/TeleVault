using Microsoft.EntityFrameworkCore;
using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed class PollCapture
{
    private readonly ArchiveDbContext _db;
    private readonly CaptureBatch _batch;
    private readonly Dictionary<long, HashSet<(TelegramPeer Peer, PeerId Chat, int Message)>> _owners = [];
    private readonly Dictionary<long, string> _latest;

    internal PollCapture(ArchiveDbContext db, AccountArchive scope, CaptureBatch batch, long[] polls, long[] updates)
    {
        _db = db;
        _batch = batch;
        var snapshots = db.InAccount<ArchivedPollSnapshot>(scope).Where(row => polls.Contains(row.PollId));
        _latest = snapshots.GroupBy(row => row.PollId)
            .Select(group => group.OrderByDescending(row => row.BatchId).ThenByDescending(row => row.Ordinal).First())
            .AsEnumerable().ToDictionary(row => row.PollId, row => row.Detail);
        if (updates.Length == 0)
            return;
        var peers = db.InAccount<Peer>(scope).Where(row => row.Selected);
        var owners = from row in db.InAccount<CurrentConversation>(scope)
                     join peer in peers on row.PeerId equals peer.Id
                     where row.Observation.PollId != null && updates.Contains(row.Observation.PollId.Value) && !row.Observation.Deleted
                     select new { Poll = row.Observation.PollId!.Value, peer.Kind, peer.SourceId, Chat = peer.Id, Message = row.SourceId };
        foreach (var owner in owners.AsEnumerable())
            ChangeOwner(null, owner.Poll, new(owner.Kind, owner.SourceId.Value), owner.Chat, checked((int)owner.Message.Value));
    }

    internal bool IsCaptured(PollObservation update) => _owners.TryGetValue(update.Poll, out var owners) &&
        owners.Any(owner => (update.Peer is null || owner.Peer == update.Peer) &&
            (!update.MessageId.HasValue || owner.Message == update.MessageId.Value));

    internal IEnumerable<PeerId> Chats(long poll) => _owners.TryGetValue(poll, out var owners)
        ? owners.Select(owner => owner.Chat) : [];

    internal void ChangeOwner(long? before, long? after, TelegramPeer peer, PeerId chat, int message)
    {
        if (before is { } previous && _owners.TryGetValue(previous, out var owners))
            owners.Remove((peer, chat, message));
        if (after is not { } next)
            return;
        if (!_owners.TryGetValue(next, out var current))
            _owners[next] = current = [];
        current.Add((peer, chat, message));
    }

    internal bool Record(long poll, ArchivedMessageDetail.Poll update, int ordinal)
    {
        _latest.TryGetValue(poll, out string? latest);
        var saved = ArchivedDetailJson.Read(latest) as ArchivedMessageDetail.Poll;
        var merged = Merge(saved, update);
        string detail = ArchivedDetailJson.Write(merged);
        if (detail == latest)
            return false;
        _db.Add(new ArchivedPollSnapshot
        {
            WorkspaceId = _batch.WorkspaceId, AccountId = _batch.AccountId, BatchId = _batch.Id, Ordinal = ordinal,
            PollId = poll, Detail = detail,
        });
        _latest[poll] = detail;
        return true;
    }

    private static ArchivedMessageDetail.Poll Merge(ArchivedMessageDetail.Poll? prior, ArchivedMessageDetail.Poll next)
    {
        if (prior is null)
            return next.Results is { } first
                ? next with { Results = first with { Votes = first.Votes.OrderBy(row => row.Key, StringComparer.Ordinal).ToArray() } }
                : next;

        var choices = next.Choices.Count > 0 ? next.Choices : prior.Choices;
        var previous = prior.Results;
        var results = next.Results;
        var votes = previous?.Votes.ToDictionary(row => row.Key, StringComparer.Ordinal) ?? new(StringComparer.Ordinal);
        foreach (var vote in results?.Votes ?? [])
        {
            votes.TryGetValue(vote.Key, out var previousVote);
            votes[vote.Key] = new PollVotes(vote.Key, vote.Count ?? previousVote?.Count, vote.Correct ?? previousVote?.Correct);
        }
        if (choices.Count > 0)
        {
            var allowed = choices.Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
            foreach (string key in votes.Keys.Where(key => !allowed.Contains(key)).ToArray())
                votes.Remove(key);
        }
        return new(next.Question ?? prior.Question, next.Quiz ?? prior.Quiz, next.Closed ?? prior.Closed, choices,
            previous is not null || results is not null ? new PollResultsSnapshot(results?.Total ?? previous?.Total,
                votes.Values.OrderBy(row => row.Key, StringComparer.Ordinal).ToArray()) : null);
    }
}

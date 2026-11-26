using System.Collections.Immutable;
using System.Globalization;
using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    public ReaderGroupProfiles ReadGroupProfiles(AccountArchive scope, long chat, long? after, long applicationUser, CancellationToken cancellation = default)
    {
        if (after is <= 0)
            throw new ArgumentException("Invalid group profile position.");

        return _database.ReadViewer(db =>
        {
            var groupId = RequireProfileGroup(db, scope, chat, applicationUser).Id;

            const int size = 32;
            var roster = db.InAccount<GroupRosterState>(scope).SingleOrDefault(row => row.GroupId == groupId);
            var profiles = db.InAccount<GroupProfile>(scope).Where(row => row.GroupId == groupId);
            if (after is { } position)
                profiles = profiles.Where(row => row.UserId > new SourcePeerId(position));
            var page = profiles.OrderBy(row => row.UserId).Take(size + 1)
                .Select(row => new { row.UserId, row.Name, row.Username, row.Bio, row.Thumbnail, row.SeenInMessages,
                    row.SeenInMembership, row.LastKnownMembership, row.MembershipBatch }).ToArray();
            return new ReaderGroupProfiles(page.Take(size).Select(row =>
                new ReaderGroupProfile(row.UserId.Value.ToString(CultureInfo.InvariantCulture), row.Name, row.Username,
                    row.Bio, row.Thumbnail, row.SeenInMessages, row.SeenInMembership,
                    roster is not null && roster.Coverage != GroupRosterCoverage.Complete && row.MembershipBatch < roster.Batch
                        ? GroupMembership.Unknown : row.LastKnownMembership,
                    row.LastKnownMembership)).ToArray(),
                page.Length > size ? page[size - 1].UserId.Value.ToString(CultureInfo.InvariantCulture) : null, roster?.Coverage);
        }, cancellation);
    }

    public ReaderGroupProfileProgress ReadGroupProfileProgress(AccountArchive scope, long chat, long applicationUser,
        CancellationToken cancellation) => _database.ReadViewer(db =>
    {
        var group = RequireProfileGroup(db, scope, chat, applicationUser);
        int count = db.InAccount<GroupProfile>(scope).Count(row => row.GroupId == group.Id);
        var roster = db.InAccount<GroupRosterState>(scope).SingleOrDefault(row => row.GroupId == group.Id);
        long? checkedAt = null;
        if (roster is not null)
        {
            var batch = new CaptureBatchId(roster.Batch);
            checkedAt = db.InAccount<CaptureBatch>(scope).Where(row => row.Id == batch)
                .Select(row => (long?)row.ObservedAt).SingleOrDefault();
        }

        var target = FormattableString.Invariant($"chat:{group.Id.Value}");
        var job = db.InAccount<ArchiveJob>(scope).Where(row => row.Kind == ArchiveJobKind.Backfill && row.Target == target)
            .Select(row => new { row.Status, row.Progress, row.Account.Control.Paused }).SingleOrDefault();
        ReaderGroupProfileBackfill? backfill = null;
        if (job is not null)
        {
            var status = job.Paused && job.Status is ArchiveJobStatus.Ready or ArchiveJobStatus.Running or
                ArchiveJobStatus.RetryScheduled or ArchiveJobStatus.Waiting ? ArchiveJobStatus.Paused : job.Status;
            backfill = new(status, job.Progress);
        }

        return new ReaderGroupProfileProgress(count, group.Selected, roster?.Coverage, checkedAt, backfill);
    }, cancellation);

    public ReaderGroupProfileHistory ReadGroupProfileHistory(AccountArchive scope, long chat, long user, long? before, long applicationUser, CancellationToken cancellation = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(user);
        if (before is <= 0)
            throw new ArgumentException("Invalid group profile history position.");
        return _database.ReadViewer(db =>
        {
            const int size = 32;
            var groupId = RequireProfileGroup(db, scope, chat, applicationUser).Id;
            var userId = new SourcePeerId(user);
            if (!db.InAccount<GroupProfile>(scope).Any(row => row.GroupId == groupId && row.UserId == userId))
                throw MissingTarget();
            var changes = db.InAccount<GroupProfileChange>(scope).Where(row => row.GroupId == groupId && row.UserId == userId);
            if (before is { } position)
                changes = changes.Where(row => row.Id < position);
            var page = changes.OrderByDescending(row => row.Id).Take(size + 1).ToArray();
            return new ReaderGroupProfileHistory(page.Take(size).Select(row => new ReaderGroupProfileChange(row.Id,
                DateTimeOffset.FromUnixTimeSeconds(row.ObservedAt), row.SourceAt is { } time ? DateTimeOffset.FromUnixTimeSeconds(time) : null,
                row.Evidence, row.Membership, row.Name, row.Username, row.Bio, row.Thumbnail)).ToArray(),
                page.Length > size ? page[size - 1].Id : null);
        }, cancellation);
    }

    private static Peer RequireProfileGroup(ArchiveDbContext db, AccountArchive scope, long chat, long applicationUser)
    {
        var groupId = new PeerId(chat);
        var permitted = PermittedPeers(db, scope, applicationUser) ?? db.InAccount<Peer>(scope);
        var group = permitted.SingleOrDefault(row => row.Id == groupId);
        return group is not null && IsGroup(group) ? group : throw MissingTarget();
    }

    private static bool IsGroup(Peer peer) => peer.Kind == TelegramPeerKind.Group ||
        peer.Kind == TelegramPeerKind.Channel && peer.TelegramBroadcast == false;

    private sealed class GroupProfileCapture(ArchiveDbContext db, AccountArchive scope, long batch, long now,
        Dictionary<(PeerId Group, SourcePeerId User), GroupProfile> profiles)
    {
        private readonly Dictionary<PeerId, GroupRosterState> _rosters = [];

        internal static GroupProfileCapture? Start(ArchiveDbContext db, AccountArchive scope, long batch, long now,
            ImmutableArray<CaptureInput> inputs, IReadOnlyDictionary<TelegramPeer, Peer> peers)
        {
            var links = new HashSet<(PeerId Group, SourcePeerId User)>();
            bool hasRoster = false;
            foreach (var input in inputs)
            {
                if (InputPeer(input) is not { } source || !peers.TryGetValue(source, out var peer) || !IsGroup(peer))
                    continue;
                if (input is MessageObservation { State: PresentMessage { Sender: { Kind: TelegramPeerKind.User } sender } })
                    links.Add((peer.Id, new(sender.Id)));
                if (input is MessageObservation message && !message.Membership.IsDefaultOrEmpty)
                    foreach (var member in message.Membership.Where(member => member.Peer == source && ValidMembership(member)))
                        links.Add((peer.Id, new(member.User)));
                if (input is GroupMembershipObservation membership && ValidMembership(membership))
                    links.Add((peer.Id, new(membership.User)));
                if (input is GroupRosterObservation roster && ValidRoster(roster))
                {
                    hasRoster = true;
                    foreach (var member in roster.Members)
                        links.Add((peer.Id, new(member.User)));
                }
            }
            if (links.Count == 0 && !hasRoster)
                return null;
            if (links.Count == 0)
                return new GroupProfileCapture(db, scope, batch, now, []);

            var groups = links.Select(link => link.Group).Distinct().ToArray();
            var users = links.Select(link => link.User).Distinct().ToArray();
            var existing = db.InAccount<GroupProfile>(scope)
                .Where(row => groups.Contains(row.GroupId) && users.Contains(row.UserId))
                .AsEnumerable().Where(row => links.Contains((row.GroupId, row.UserId)))
                .ToDictionary(row => (row.GroupId, row.UserId));
            return new GroupProfileCapture(db, scope, batch, now, existing);
        }

        internal bool RecordMessage(Peer group, MessageObservation message)
        {
            if (!IsGroup(group))
                return false;

            bool changed = false;
            if (message.State is PresentMessage { Sender: { Kind: TelegramPeerKind.User } sender } present)
            {
                var profile = Profile(group.Id, new(sender.Id));
                changed = !profile.SeenInMessages;
                profile.SeenInMessages = true;
                changed |= ObserveProfile(profile, message.SenderProfile, GroupProfileEvidence.Message, present.SenderDisplay);
            }
            if (!message.Membership.IsDefaultOrEmpty)
                foreach (var membership in message.Membership)
                    if (membership.Peer == message.Peer)
                        changed |= RecordMembership(group, membership);
            return changed;
        }

        internal bool RecordMembership(Peer group, GroupMembershipObservation membership) =>
            IsGroup(group) && ValidMembership(membership) &&
            SetMembership(Profile(group.Id, new(membership.User)), membership.Membership,
                GroupProfileEvidence.MembershipEvent, membership.SourceAt);

        internal bool RecordRoster(Peer group, GroupRosterObservation observation)
        {
            if (!IsGroup(group) || !ValidRoster(observation))
                return false;
            if (!_rosters.TryGetValue(group.Id, out var roster))
            {
                roster = db.InAccount<GroupRosterState>(scope).SingleOrDefault(row => row.GroupId == group.Id)
                    ?? db.Add(new GroupRosterState
                    {
                        WorkspaceId = new(scope.WorkspaceId), AccountId = new(scope.AccountId), GroupId = group.Id,
                    }).Entity;
                _rosters.Add(group.Id, roster);
            }
            if (observation.Version is { } version && roster.Version is { } previousVersion && version < previousVersion)
                return false;

            var visible = new HashSet<SourcePeerId>();
            foreach (var member in observation.Members)
            {
                var user = new SourcePeerId(member.User);
                visible.Add(user);
                var profile = Profile(group.Id, user);
                SetMembership(profile, GroupMembership.Current, GroupProfileEvidence.Roster, member.JoinedAt);
                ObserveProfile(profile, member.Profile, GroupProfileEvidence.Roster);
            }
            if (observation.Coverage == GroupRosterCoverage.Complete)
            {
                var current = db.InAccount<GroupProfile>(scope)
                    .Where(row => row.GroupId == group.Id && row.LastKnownMembership == GroupMembership.Current);
                foreach (var row in current)
                    profiles.TryAdd((group.Id, row.UserId), row);
                foreach (var entry in profiles.Values)
                    if (entry.GroupId == group.Id && entry.LastKnownMembership == GroupMembership.Current && !visible.Contains(entry.UserId))
                        SetMembership(entry, GroupMembership.Former, GroupProfileEvidence.Roster);
            }
            roster.Coverage = observation.Coverage;
            roster.Batch = batch;
            roster.Version = observation.Version ?? roster.Version;
            return true;
        }

        internal static bool ValidRoster(GroupRosterObservation roster) =>
            Enum.IsDefined(roster.Coverage) && !roster.Members.IsDefault &&
            roster.Members.Length <= GroupRosterObservation.MemberLimit &&
            roster.Members.All(member => member.User > 0 && ValidSourceTime(member.JoinedAt)) &&
            (roster.Coverage != GroupRosterCoverage.Complete || roster.Peer.Kind == TelegramPeerKind.Group);

        private static bool ValidMembership(GroupMembershipObservation membership) =>
            membership.User > 0 && membership.Membership is GroupMembership.Current or GroupMembership.Former &&
            ValidSourceTime(membership.SourceAt);

        private static bool ValidSourceTime(long? time) => time is null or (>= 0 and <= 253402300799);

        private GroupProfile Profile(PeerId group, SourcePeerId user)
        {
            var link = (group, user);
            if (!profiles.TryGetValue(link, out var profile))
            {
                profile = db.Add(new GroupProfile
                {
                    WorkspaceId = new(scope.WorkspaceId), AccountId = new(scope.AccountId),
                    GroupId = group, UserId = user,
                }).Entity;
                profiles.Add(link, profile);
            }

            return profile;
        }

        private bool SetMembership(GroupProfile profile, GroupMembership membership, GroupProfileEvidence evidence, long? sourceAt = null)
        {
            profile.SeenInMembership = true;
            long effectiveAt = evidence == GroupProfileEvidence.MembershipEvent ? sourceAt ?? now : now;
            bool olderEvent = effectiveAt < profile.MembershipEffectiveAt;
            bool changed = olderEvent ? evidence == GroupProfileEvidence.MembershipEvent : profile.LastKnownMembership != membership;
            if (changed && !AlreadyObserved())
            {
                db.Add(new GroupProfileChange
                {
                    WorkspaceId = profile.WorkspaceId, AccountId = profile.AccountId,
                    GroupId = profile.GroupId, UserId = profile.UserId, Id = db.AllocateId(),
                    ObservedAt = now, SourceAt = sourceAt, Evidence = evidence, Membership = membership,
                });
            }
            else
                changed = false;

            if (olderEvent)
                return changed;
            profile.LastKnownMembership = membership;
            profile.MembershipBatch = batch;
            profile.MembershipEffectiveAt = effectiveAt;
            return changed;

            bool AlreadyObserved()
            {
                if (evidence != GroupProfileEvidence.MembershipEvent || !sourceAt.HasValue)
                    return false;
                return db.Set<GroupProfileChange>().Local.Any(row => row.WorkspaceId == profile.WorkspaceId &&
                        row.AccountId == profile.AccountId && row.GroupId == profile.GroupId && row.UserId == profile.UserId &&
                        row.Evidence == evidence && row.SourceAt == sourceAt && row.Membership == membership) ||
                    db.InAccount<GroupProfileChange>(scope).Any(row => row.GroupId == profile.GroupId && row.UserId == profile.UserId &&
                        row.Evidence == evidence && row.SourceAt == sourceAt && row.Membership == membership);
            }
        }

        private bool ObserveProfile(GroupProfile profile, CapturedGroupProfile? fields, GroupProfileEvidence evidence, string? display = null)
        {
            if (!MergeProfile(profile, fields, display) && (profile.ProfileHistoryStarted ||
                profile is { Name: null, Username: null, Bio: null, PhotoId: null }))
                return false;
            profile.ProfileHistoryStarted = true;
            db.Add(new GroupProfileChange
            {
                WorkspaceId = profile.WorkspaceId, AccountId = profile.AccountId,
                GroupId = profile.GroupId, UserId = profile.UserId, Id = db.AllocateId(),
                ObservedAt = now, Evidence = evidence, Name = profile.Name, Username = profile.Username,
                Bio = profile.Bio, Thumbnail = profile.Thumbnail,
            });
            return true;
        }

        private static bool MergeProfile(GroupProfile profile, CapturedGroupProfile? fields, string? display = null)
        {
            var name = Visible(fields?.Name, CapturedGroupProfile.NameLimit) ??
                Visible(display, CapturedGroupProfile.NameLimit) ?? profile.Name;
            var username = Visible(fields?.Username, CapturedGroupProfile.UsernameLimit) ?? profile.Username;
            var bio = Visible(fields?.Bio, CapturedGroupProfile.BioLimit) ?? profile.Bio;
            var photo = ValidPeerPhoto(fields?.Photo) ? fields?.Photo : null;
            bool photoChanged = photo is not null &&
                (profile.PhotoId != photo.Id || profile.Thumbnail is null && photo.Thumbnail is not null);
            bool changed = profile.Name != name || profile.Username != username || profile.Bio != bio || photoChanged;
            profile.Name = name;
            profile.Username = username;
            profile.Bio = bio;
            if (photoChanged)
            {
                profile.PhotoId = photo!.Id;
                profile.Thumbnail = photo.Thumbnail;
            }
            return changed;
        }

        private static string? Visible(string? value, int limit) =>
            string.IsNullOrWhiteSpace(value) || value.Length > limit ? null : value;
    }
}

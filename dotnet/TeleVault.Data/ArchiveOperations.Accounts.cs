using System.Collections.Immutable;
using Microsoft.EntityFrameworkCore;
using TeleVault.Contracts;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    public WorkspaceAccess? ReadWorkspaceAccess(long workspace, long applicationUser) => _database.Read(db =>
    {
        var key = WorkspaceKey(workspace);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(applicationUser);
        var user = new ApplicationUserId(applicationUser);
        var member = db.InWorkspace<WorkspaceMembership>(key)
            .SingleOrDefault(row => row.UserId == user && row.Active);
        if (member is null || !Enum.IsDefined(member.Role))
            return null;
        var accounts = db.InWorkspace<TelegramAccountGrant>(key).Where(row => row.UserId == user)
            .Select(row => row.AccountId).ToList().Select(id => id.Value).ToImmutableHashSet();
        return new WorkspaceAccess(member.Role, member.Revision, accounts);
    });

    public Guid? ReadTelegramRegistration(long workspace) =>
        _database.Read(db => Registration(db, WorkspaceKey(workspace))?.Revision.Value);

    public IReadOnlyList<long> ReadTelegramWorkspaces() => _database.Read(db => db.Set<TelegramAccount>()
        .Select(row => row.WorkspaceId).Distinct().OrderBy(id => id).ToList().Select(id => id.Value).ToArray());

    public TelegramAccountSnapshot? ReadTelegramAccount(AccountArchive scope) =>
        _database.Read(db => Account(db, scope) is { } row ? Snapshot(row) : null);

    public (Guid? Registration, IReadOnlyList<TelegramAccountSnapshot> Accounts) ReadTelegramSetup(long workspace, long? applicationUser = null) =>
        _database.Read(db =>
        {
            var key = WorkspaceKey(workspace);
            var registration = Registration(db, key);
            var accounts = db.InWorkspace<TelegramAccount>(key);
            if (applicationUser is { } id)
            {
                var user = new ApplicationUserId(id);
                var grants = db.InWorkspace<TelegramAccountGrant>(key).Where(row => row.UserId == user);
                accounts = accounts.Where(row => grants.Any(grant => grant.AccountId == row.AccountId));
            }
            var snapshots = accounts.Include(row => row.Session).OrderBy(row => row.AccountId).ToList().Select(Snapshot).ToArray();
            return (registration?.Revision.Value, (IReadOnlyList<TelegramAccountSnapshot>)snapshots);
        });

    public bool TrySaveTelegramRegistration(long workspace, Guid? expected, Guid revision) => _database.Write(db =>
    {
        var key = WorkspaceKey(workspace);
        var current = Registration(db, key);
        if (current?.Revision.Value != expected)
            return false;
        if (current?.Revision.Value == revision)
            return true;

        // A disconnected account has no registration reference.
        if (db.InWorkspace<TelegramSession>(key).Any(row => row.Registration != null))
            return false;

        if (current is null)
            db.Add(new TelegramRegistration { WorkspaceId = key, Revision = new(revision) });
        else
            current.Revision = new(revision);
        Notify(db, key, null, ArchiveResource.Account);
        Audit(db, key, null, null, "telegram-registration-changed", 0);
        return true;
    });

    public TelegramAccountSnapshot CreateTelegramAccount(long workspace, string name) => _database.Write(db =>
    {
        var key = WorkspaceKey(workspace);
        var current = db.InWorkspace<TelegramAccount>(key).OrderByDescending(row => row.AccountId)
            .Select(row => (TelegramAccountId?)row.AccountId).FirstOrDefault();
        var id = new TelegramAccountId(checked((current?.Value ?? 0) + 1));
        var row = new TelegramAccount
        {
            WorkspaceId = key, AccountId = id, Name = name, SortName = SortName(name),
            Session = new TelegramSession { WorkspaceId = key, AccountId = id,
                Phase = TelegramAuthorizationJson.WritePhase(TelegramAccountAuthorization.Initial.Phase).GetRawText() },
            Control = new AccountControl { WorkspaceId = key, AccountId = id },
            Policy = new CapturePolicy { WorkspaceId = key, AccountId = id },
        };
        db.Add(row);
        bool owner = db.InWorkspace<WorkspaceMembership>(key).Any(m => m.UserId == ArchiveDbContext.LocalUser && m.Active);
        if (owner)
            db.Add(new TelegramAccountGrant { WorkspaceId = key, AccountId = id, UserId = ArchiveDbContext.LocalUser });
        Audit(db, key, id, owner ? ArchiveDbContext.LocalUser : null, "telegram-account-created", 0);
        Notify(db, key, id, ArchiveResource.Account);
        return Snapshot(row);
    });

    public bool IsTelegramSessionCurrent(TelegramSessionOwner owner) => Identity == owner.Archive &&
        _database.Read(db =>
        {
            var row = Account(db, owner.Account);
            return row is not null && row.Session.Registration?.Value == owner.RegistrationRevision &&
                row.Session.Generation.Value == owner.Generation &&
                Registration(db, row.WorkspaceId)?.Revision.Value == owner.RegistrationRevision;
        });

    public TelegramAccountSnapshot? TrySaveTelegramAuthorization(TelegramAccountSnapshot expected, TelegramAccountAuthorization proposed) =>
        _database.Write(db =>
        {
            var row = Account(db, expected.Scope, includeControl: true);
            if (row is null)
                return null;
            var current = Authorization(row);
            if (current.Revision != expected.Authorization.Revision || current.Generation != expected.Authorization.Generation ||
                current.Attempt != expected.Authorization.Attempt || proposed.Generation < current.Generation ||
                current.TelegramUser is { } retained && proposed.TelegramUser != retained ||
                proposed.Registration is { } registration && Registration(db, row.WorkspaceId)?.Revision.Value != registration ||
                proposed.Phase is TelegramAccountPhase.Connected connected &&
                    (proposed.Registration is null || proposed.TelegramUser is not > 0 || connected.Paused != proposed.WasPaused) ||
                row.Control.Generation.Value > proposed.Generation)
                return null;

            if (proposed.Phase is TelegramAccountPhase.Connected && proposed.TelegramUser is { } verified)
            {
                var userId = new TelegramUserId(verified);
                if (db.Set<TelegramAccount>().Any(other => other.ActiveTelegramUserId == userId &&
                    (other.WorkspaceId != row.WorkspaceId || other.AccountId != row.AccountId)))
                    proposed = proposed with
                    {
                        Attempt = null, TelegramUser = current.TelegramUser, UnconfirmedLogin = false,
                        Phase = new TelegramAccountPhase.Revoking(new(TelegramLoginProblem.IdentityMismatch)),
                    };
            }

            var saved = proposed with { Revision = checked(current.Revision + 1) };
            ApplySession(row, saved);
            bool enabled = saved.Phase is TelegramAccountPhase.Connected;
            if (row.Control.Generation.Value != saved.Generation || row.Control.SourceEnabled != enabled || row.Control.Paused != saved.WasPaused)
            {
                row.Control.Generation = new(saved.Generation);
                row.Control.SourceEnabled = enabled;
                row.Control.Paused = saved.WasPaused;
                row.Control.Revision = new(checked(row.Control.Revision.Value + 1));
                Requeue(db, expected.Scope);
            }
            Notify(db, expected.Scope, ArchiveResource.Account);
            if (current.Generation != saved.Generation || current.Phase.GetType() != saved.Phase.GetType())
                Audit(db, row.WorkspaceId, row.AccountId, null, "telegram-authorization-changed", saved.Revision);
            return expected with { Authorization = saved };
        });

    public void RequireFreshAuthorization() => Write(db =>
    {
        var accounts = db.Set<TelegramAccount>().Include(row => row.Control).Include(row => row.Session).ToList();
        bool changed = false;
        foreach (var row in accounts)
        {
            var auth = Authorization(row);
            bool fenced = auth.Phase is TelegramAccountPhase.Disconnected or
                TelegramAccountPhase.Interrupted { Problem.Kind: TelegramLoginProblem.FreshLoginRequired } &&
                auth.Attempt is null && auth.Registration is null && !auth.UnconfirmedLogin &&
                auth.Generation == row.Control.Generation.Value && !row.Control.SourceEnabled;
            if (fenced)
                continue;
            long generation = checked(Math.Max(auth.Generation, row.Control.Generation.Value) + 1);
            ApplySession(row, auth with
            {
                Attempt = null, Registration = null, Generation = generation, UnconfirmedLogin = false,
                Revision = checked(auth.Revision + 1),
                Phase = auth.Phase is TelegramAccountPhase.Disconnected
                    ? auth.Phase : new TelegramAccountPhase.Interrupted(new(TelegramLoginProblem.FreshLoginRequired)),
            });
            row.Control.Generation = new(generation);
            row.Control.SourceEnabled = false;
            row.Control.Revision = new(checked(row.Control.Revision.Value + 1));
            changed = true;
        }
        changed |= db.Set<TelegramRegistration>().ExecuteDelete() > 0;
        if (!changed)
            return;
        db.SaveChanges();
        var interrupted = db.Set<ArchiveJob>().Where(row => row.Status == ArchiveJobStatus.Running && !row.Account.Control.SourceEnabled);
        db.Set<JobAttempt>().Where(row => row.Result == null && interrupted.Any(job => job.WorkspaceId == row.WorkspaceId &&
            job.AccountId == row.AccountId && job.Id == row.JobId))
            .ExecuteUpdate(setters => setters.SetProperty(row => row.Result, AttemptOutcome.Cancelled));
        db.Set<MediaAcquisition>().Where(row => row.Reserved > 0 && interrupted.Any(job => job.WorkspaceId == row.WorkspaceId &&
            job.AccountId == row.AccountId && job.Id == row.JobId))
            .ExecuteUpdate(setters => setters.SetProperty(row => row.Reserved, 0L));
        interrupted.ExecuteUpdate(setters => setters.SetProperty(row => row.Status, ArchiveJobStatus.Ready)
            .SetProperty(row => row.AttemptId, (JobAttemptId?)null));
        db.Set<SourceCheckpoint>().ExecuteUpdate(setters => setters.SetProperty(row => row.Connection, CaptureConnection.Interrupted));
        foreach (var stream in db.Set<BrowserStream>())
        {
            stream.Epoch = new(Guid.NewGuid());
            stream.Floor = stream.HighWater;
        }
    });

    private static TelegramRegistration? Registration(ArchiveDbContext db, WorkspaceId workspace) =>
        db.InWorkspace<TelegramRegistration>(workspace).SingleOrDefault();

    private static void Audit(ArchiveDbContext db, WorkspaceId workspace, TelegramAccountId? account,
        ApplicationUserId? actor, string action, long revision) => db.Add(new SecurityAuditEvent
        {
            WorkspaceId = workspace, AccountId = account, ActorId = actor, Id = new(db.AllocateId()),
            Action = action, Revision = revision, At = Now,
        });

    private static TelegramAccount? Account(ArchiveDbContext db, AccountArchive scope, bool includeControl = false)
    {
        var accounts = db.InAccount<TelegramAccount>(scope).Include(row => row.Session).AsQueryable();
        return (includeControl ? accounts.Include(row => row.Control) : accounts).SingleOrDefault();
    }

    private static TelegramAccountSnapshot Snapshot(TelegramAccount row) => new(Scope(row), row.Name, Authorization(row));

    private static TelegramAccountAuthorization Authorization(TelegramAccount row) =>
        new(row.Session.Generation.Value, row.Session.AttemptId?.Value, row.Session.Registration?.Value,
            row.TelegramUserId?.Value, row.Session.WasPaused, row.Session.UnconfirmedLogin,
            TelegramAuthorizationJson.ReadPhase(row.Session.Phase), row.Session.Revision);

    private static void ApplySession(TelegramAccount row, TelegramAccountAuthorization auth)
    {
        row.TelegramUserId = auth.TelegramUser is { } user ? new(user) : null;
        row.ActiveTelegramUserId = auth.Phase switch
        {
            TelegramAccountPhase.Disconnected => null,
            TelegramAccountPhase.Connected => row.TelegramUserId,
            _ => row.ActiveTelegramUserId,
        };
        row.Session.Generation = new(auth.Generation);
        row.Session.AttemptId = auth.Attempt is { } attempt ? new(attempt) : null;
        row.Session.Registration = auth.Registration is { } registration ? new(registration) : null;
        row.Session.WasPaused = auth.WasPaused;
        row.Session.UnconfirmedLogin = auth.UnconfirmedLogin;
        row.Session.Phase = TelegramAuthorizationJson.WritePhase(auth.Phase).GetRawText();
        row.Session.Revision = auth.Revision;
    }
}

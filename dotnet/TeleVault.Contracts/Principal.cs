using TeleVault.Worker.Storage;
using System.Collections.Immutable;

namespace TeleVault.Contracts;

/// <summary>The current authority obtained by resolving verified sign-in evidence in Access.</summary>
public sealed class Principal
{
    private readonly IPrincipalAdmission _admission;

    internal Principal(long applicationUser, long workspace, IPrincipalAdmission admission,
        LiveCaptureAuthority? runtimeAuthority = null, long? membershipRevision = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(applicationUser);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workspace);
        ApplicationUser = applicationUser;
        Workspace = workspace;
        _admission = admission;
        RuntimeAuthority = runtimeAuthority;
        MembershipRevision = membershipRevision;
    }

    public long ApplicationUser { get; }
    public long Workspace { get; }
    internal LiveCaptureAuthority? RuntimeAuthority { get; }
    internal long? MembershipRevision { get; }

    /// <summary>Holds current access through a bounded admission. External I/O runs outside the permit.</summary>
    public T Admit<T>(Func<T> operation) => _admission.Admit(operation);

    internal T Admit<T>(Func<T> operation, long? account, WorkspaceRole role) =>
        _admission.Admit(operation, account is { } id ? ArchiveAccessTarget.WholeAccount(id) : default, role);

    internal T Admit<T>(Func<T> operation, ArchiveAccessTarget target, WorkspaceRole role) =>
        _admission.Admit(operation, target, role);

    public PrincipalStreamLease OpenStream() => _admission.OpenStream();
}

internal interface IPrincipalAdmission
{
    T Admit<T>(Func<T> operation);
    T Admit<T>(Func<T> operation, ArchiveAccessTarget target, WorkspaceRole role) => Admit(operation);
    PrincipalStreamLease OpenStream();
}

internal enum WorkspaceRole { Owner = 1, Operator = 2, Reader = 3 }

internal sealed record WorkspaceAccess(WorkspaceRole Role, long Revision, ImmutableHashSet<long> Accounts)
{
    internal ImmutableHashSet<GrantedChat> Chats { get; init; } = [];
}

internal readonly record struct GrantedChat(long Account, long Chat);

internal readonly record struct ArchiveAccessTarget
{
    private enum Scope { Workspace, WholeAccount, VisibleAccount, Chat }

    private ArchiveAccessTarget(Scope scope, long account, long chat = 0)
    {
        _scope = scope;
        _account = account;
        _chat = chat;
    }

    private readonly Scope _scope;
    private readonly long _account;
    private readonly long _chat;

    internal static ArchiveAccessTarget WholeAccount(long account) => new(Scope.WholeAccount, account);
    internal static ArchiveAccessTarget VisibleAccount(long account) => new(Scope.VisibleAccount, account);
    internal static ArchiveAccessTarget Chat(long account, long chat) => new(Scope.Chat, account, chat);

    internal bool IsAllowed(WorkspaceAccess access)
    {
        long account = _account;
        return _scope == Scope.Workspace || access.Accounts.Contains(account) || _scope switch
        {
            Scope.VisibleAccount => access.Chats.Any(chat => chat.Account == account),
            Scope.Chat => access.Chats.Contains(new(account, _chat)),
            _ => false,
        };
    }
}

public sealed class PrincipalStreamLease : IDisposable
{
    private Action? _release;

    internal PrincipalStreamLease(CancellationToken revoked, Action release)
    {
        Revoked = revoked;
        _release = release;
    }

    public CancellationToken Revoked { get; }

    public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
}

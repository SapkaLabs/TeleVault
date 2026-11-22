using TeleVault.Worker.Storage;

namespace TeleVault.Contracts;

/// <summary>The current authority obtained by resolving verified sign-in evidence in Access.</summary>
public sealed class Principal
{
    private readonly IPrincipalAdmission _admission;

    internal Principal(long applicationUser, long workspace, IPrincipalAdmission admission,
        LiveCaptureAuthority? runtimeAuthority = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(applicationUser);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workspace);
        ApplicationUser = applicationUser;
        Workspace = workspace;
        _admission = admission;
        RuntimeAuthority = runtimeAuthority;
    }

    public long ApplicationUser { get; }
    public long Workspace { get; }
    internal LiveCaptureAuthority? RuntimeAuthority { get; }

    /// <summary>Holds current access through a bounded admission. External I/O runs outside the permit.</summary>
    public T Admit<T>(Func<T> operation) => _admission.Admit(operation);

    public PrincipalStreamLease OpenStream() => _admission.OpenStream();
}

internal interface IPrincipalAdmission
{
    T Admit<T>(Func<T> operation);
    PrincipalStreamLease OpenStream();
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

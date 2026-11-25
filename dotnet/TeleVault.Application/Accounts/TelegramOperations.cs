using TeleVault.Contracts;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Application;

/// <summary>Telegram setup state visible to an authorized browser.</summary>
internal sealed record TelegramSetupResponse(bool Registered, bool RegistrationUnavailable, IReadOnlyList<TelegramAccountResponse> Accounts);

/// <summary>Account status and the minimum information needed to continue its login attempt.</summary>
internal sealed record TelegramAccountResponse(long Id, string Name, string? Attempt, JsonElement Phase,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TelegramCaptureResponse? Capture,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TelegramArchiveErasureResponse? ArchiveErasure = null);

internal sealed record TelegramArchiveErasureResponse(long Revision, bool CleanupPending);

/// <summary>Connection and coverage indicators for a selected account archive.</summary>
internal sealed record TelegramCaptureResponse(string Connection, bool KnownGap);

/// <summary>One catalog page and the policy revisions for its account.</summary>
internal sealed record TelegramCatalogResponse(TelegramPolicyRevisions Revisions, IReadOnlyList<TelegramChatResponse> Chats, long? Next);

/// <summary>A named chat scoped to its owning account archive.</summary>
internal sealed record TelegramChatResponse(long Account, string AccountName, long Chat, string Name, bool Selected,
    long DesiredRevision, long AppliedRevision, string? PeerKind);

internal sealed class TelegramOperations(IArchiveMetadata archive, ProtectedTelegramRegistration registrations, TelegramAccounts accounts)
{
    internal TelegramSetupResponse Setup(Principal grant, long workspace)
    {
        var setup = AccessAdmission.InWorkspace(grant, workspace,
            () => archive.ReadTelegramSetup(workspace, grant.ApplicationUser), WorkspaceRole.Operator);
        bool available = false;
        try
        {
            available = setup.Registration is { } revision && registrations.Read(workspace, revision) is not null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or CryptographicException or ArgumentException)
        {
            // The owner can deliberately replace a lost registration when its sessions no longer depend on it.
        }

        var results = setup.Accounts.Select(account => ConvertAccount(account, includeCapture: true)).ToArray();
        return AccessAdmission.InWorkspace(grant, workspace, () => new TelegramSetupResponse(available,
            setup.Registration.HasValue && !available, results), WorkspaceRole.Operator);
    }

    internal void Register(Principal grant, long workspace, int apiId, string apiHash)
    {
        var configuration = new TelegramApplicationRegistration(apiId, apiHash);
        var expected = AccessAdmission.InWorkspace(grant, workspace, () => archive.ReadTelegramRegistration(workspace), WorkspaceRole.Owner);
        if (AccessAdmission.InWorkspace(grant, workspace, () => registrations.TrySave(workspace, expected, configuration), WorkspaceRole.Owner) is null)
            throw new TelegramAccountConflictException();
    }

    internal TelegramAccountResponse CreateAccount(Principal grant, long workspace, string name)
    {
        if (string.IsNullOrEmpty(name) || name != name.Trim() || Encoding.UTF8.GetByteCount(name) > 96 || name.Any(char.IsControl))
            throw new ArgumentException("Enter a valid Telegram account name.", nameof(name));
        return AccessAdmission.InWorkspace(grant, workspace, () => ConvertAccount(archive.CreateTelegramAccount(workspace, name)), WorkspaceRole.Owner);
    }

    internal TelegramAccountResponse Begin(Principal grant, AccountArchive scope, string phone) =>
        StartCommand(grant, scope, () => accounts.BeginAsync(grant, scope, phone));

    internal TelegramAccountResponse Advance(Principal grant, AccountArchive scope, Guid attempt, TelegramLoginAction action) =>
        StartCommand(grant, scope, () => accounts.AdvanceAsync(grant, scope, attempt, action));

    internal TelegramAccountResponse Control(Principal grant, AccountArchive scope, TelegramAccountControl control) =>
        StartCommand(grant, scope, () => accounts.ControlAsync(grant, scope, control));

    internal async Task<bool> DiscoverAsync(Principal grant, AccountArchive scope, bool restart, CancellationToken cancellation)
    {
        var pending = accounts.DiscoverAsync(grant, scope, restart);

        try
        {
            bool more = await pending.WaitAsync(cancellation);
            return grant.Admit(() => more);
        }
        catch (TelegramAccountConflictException)
        {
            grant.Admit(() => false);
            throw;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            _ = ObserveAsync(pending);
            throw;
        }
    }

    private TelegramAccountResponse StartCommand(Principal grant, AccountArchive scope,
        Func<Task<TelegramAccountSnapshot>> command)
    {
        var pending = command();
        _ = ObserveAsync(pending);
        return AccessAdmission.InAccount(grant, scope, () => ConvertAccount(ReadAccount(scope)));
    }

    private TelegramAccountResponse ConvertAccount(TelegramAccountSnapshot account, bool includeCapture = false)
    {
        var record = account.Authorization;
        return new TelegramAccountResponse(account.Scope.AccountId, account.Name, record.Attempt?.ToString("N"),
            TelegramAuthorizationJson.WritePhase(record.Phase),
            includeCapture && record.Phase is TelegramAccountPhase.Connected { Paused: false } &&
            archive.ReadTelegramCaptureHealth(account.Scope) is { } health ? new(health.Connection, health.KnownGap) : null,
            record.Phase is TelegramAccountPhase.Disconnected ? new(record.Revision, account.ErasurePending) : null);
    }

    private TelegramAccountSnapshot ReadAccount(AccountArchive scope) => archive.ReadTelegramAccount(scope)
        ?? throw new KeyNotFoundException("The Telegram account was not found.");

    private static async Task ObserveAsync(Task pending)
    {
        try { await pending; }
        catch (Exception) { /* Durable intent is recovered by the worker. No credential data is logged here. */ }
    }
}

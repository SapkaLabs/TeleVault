using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Browser;

/// <summary>Telegram setup state visible to an authorized browser.</summary>
internal sealed record TelegramSetupResponse(bool Registered, bool RegistrationUnavailable, IReadOnlyList<TelegramAccountResponse> Accounts);

/// <summary>Account status and the minimum information needed to continue its login attempt.</summary>
internal sealed record TelegramAccountResponse(long Id, string Name, string? Attempt, JsonElement Phase,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TelegramCaptureResponse? Capture);

/// <summary>Connection and coverage indicators for a selected account archive.</summary>
internal sealed record TelegramCaptureResponse(string Connection, bool KnownGap);

/// <summary>One catalog page and the policy revisions for its account.</summary>
internal sealed record TelegramCatalogResponse(TelegramPolicyRevisions Revisions, IReadOnlyList<TelegramChatResponse> Chats, long? Next);

/// <summary>A named chat scoped to its owning account archive.</summary>
internal sealed record TelegramChatResponse(long Account, string AccountName, long Chat, string Name, bool Selected,
    long DesiredRevision, long AppliedRevision, string? PeerKind);

[SupportedOSPlatform("windows")]
internal sealed class TelegramBrowserApi(SqliteArchiveMetadata archive, WindowsTelegramRegistration registrations, TelegramAccounts accounts)
{
    internal TelegramSetupResponse Setup(OwnerBrowserAccess.Grant grant)
    {
        var setup = archive.ReadTelegramSetup(grant.Workspace);
        bool available = false;
        try
        {
            available = setup.Registration is { } revision && registrations.Read(grant.Workspace, revision) is not null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or CryptographicException or ArgumentException)
        {
            // The owner can deliberately replace a lost registration when its sessions no longer depend on it.
        }

        var results = setup.Accounts.Select(account => ConvertAccount(account, includeCapture: true)).ToArray();
        return grant.Admit(() => new TelegramSetupResponse(available, setup.Registration.HasValue && !available, results));
    }

    internal void Register(OwnerBrowserAccess.Grant grant, int apiId, string apiHash)
    {
        var configuration = new TelegramApplicationRegistration(apiId, apiHash);
        var expected = archive.ReadTelegramRegistration(grant.Workspace);
        if (grant.Admit(() => registrations.TrySave(grant.Workspace, expected, configuration)) is null)
            throw new TelegramAccountConflictException();
    }

    internal TelegramAccountResponse CreateAccount(OwnerBrowserAccess.Grant grant, string name)
    {
        if (string.IsNullOrEmpty(name) || name != name.Trim() || Encoding.UTF8.GetByteCount(name) > 96 || name.Any(char.IsControl))
            throw new ArgumentException("Enter a valid Telegram account name.", nameof(name));
        return grant.Admit(() => ConvertAccount(archive.CreateTelegramAccount(grant.Workspace, name)));
    }

    internal TelegramAccountResponse Begin(OwnerBrowserAccess.Grant grant, long account, string phone) =>
        StartCommand(grant, account, scope => accounts.BeginAsync(scope, phone));

    internal TelegramAccountResponse Advance(OwnerBrowserAccess.Grant grant, long account, Guid attempt, TelegramLoginAction action) =>
        StartCommand(grant, account, scope => accounts.AdvanceAsync(scope, attempt, action));

    internal TelegramAccountResponse Control(OwnerBrowserAccess.Grant grant, long account, TelegramAccountControl control) =>
        StartCommand(grant, account, scope => accounts.ControlAsync(scope, control));

    internal async Task<bool> DiscoverAsync(OwnerBrowserAccess.Grant grant, long account, bool restart, CancellationToken cancellation)
    {
        var scope = new AccountArchive(grant.Workspace, account);
        var pending = grant.Admit(() => accounts.DiscoverAsync(scope, restart, publish =>
        {
            try { return grant.Admit(publish); }
            catch (BrowserAccessExpiredException) { return false; }
        }));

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

    internal TelegramCatalogResponse Catalog(OwnerBrowserAccess.Grant grant, long account, long after, string search)
    {
        var scope = new AccountArchive(grant.Workspace, account);
        string name = ReadAccount(scope).Name;
        var page = archive.ReadTelegramCatalog(scope, after, search);
        var chats = page.Chats.Select(chat => new TelegramChatResponse(account, name, chat.Id, chat.Name, chat.Selected,
            page.Revisions.Desired, page.Revisions.Applied, chat.Peer?.Kind switch
            {
                TelegramPeerKind.User => "person",
                TelegramPeerKind.Group => "group",
                TelegramPeerKind.Channel => "channel",
                _ => null,
            })).ToArray();
        return grant.Admit(() => new TelegramCatalogResponse(page.Revisions, chats, page.Next));
    }

    internal TelegramPolicyRevisions Select(OwnerBrowserAccess.Grant grant, long account, long expected, IReadOnlyList<TelegramSelectionEdit> edits) =>
        grant.Admit(() => archive.TrySetTelegramSelection(new AccountArchive(grant.Workspace, account), expected, edits))
        ?? throw new TelegramAccountConflictException();

    private TelegramAccountResponse StartCommand(OwnerBrowserAccess.Grant grant, long account,
        Func<AccountArchive, Task<TelegramAccountSnapshot>> command)
    {
        var scope = new AccountArchive(grant.Workspace, account);
        var pending = grant.Admit(() => command(scope));
        _ = ObserveAsync(pending);
        return grant.Admit(() => ConvertAccount(ReadAccount(scope)));
    }

    private TelegramAccountResponse ConvertAccount(TelegramAccountSnapshot account, bool includeCapture = false)
    {
        var record = account.Authorization;
        return new TelegramAccountResponse(account.Scope.AccountId, account.Name, record.Attempt?.ToString("N"),
            TelegramAuthorizationJson.WritePhase(record.Phase),
            includeCapture && record.Phase is TelegramAccountPhase.Connected { Paused: false } &&
            archive.ReadTelegramCaptureHealth(account.Scope) is { } health ? new(health.Connection, health.KnownGap) : null);
    }

    private TelegramAccountSnapshot ReadAccount(AccountArchive scope) => archive.ReadTelegramAccount(scope)
        ?? throw new KeyNotFoundException("The Telegram account was not found.");

    private static async Task ObserveAsync(Task pending)
    {
        try { await pending; }
        catch (Exception) { /* Durable intent is recovered by the worker. No credential data is logged here. */ }
    }
}

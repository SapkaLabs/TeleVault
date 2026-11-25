using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using TeleVault.Application;
using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Browser;

/// <summary>An authenticated tab and its local reader name.</summary>
internal sealed record SignedInLocalReader(string Bearer, string Name);

internal sealed class LocalReaders(IArchiveMetadata archive, OwnerBrowserAccess access, TimeProvider clock)
{
    private const string AdministratorName = "administrator";
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);
    private readonly PasswordHasher<string> _hasher = new();
    private readonly Lazy<string> _unknownPassword = new(() => new PasswordHasher<string>().HashPassword(
        "unknown", Convert.ToHexString(RandomNumberGenerator.GetBytes(32))));
    private readonly Lock _signIn = new();
    private int _failures;
    private long _lastFailure;

    internal IReadOnlyList<LocalReaderAccount> List(Principal owner) =>
        AccessAdmission.InWorkspace(owner, access.Workspace, () => archive.ReadLocalReaders(access.Workspace), WorkspaceRole.Owner);

    internal LocalReaderAccount Read(Principal owner, long id) =>
        AccessAdmission.InWorkspace(owner, access.Workspace, () =>
            archive.ReadLocalReaders(access.Workspace, id).SingleOrDefault() ?? throw MissingReader(), WorkspaceRole.Owner);

    internal LocalReaderAccount Create(Principal owner, string name, string password, IReadOnlyList<LocalReaderGrant> grants) =>
        AccessAdmission.InWorkspace(owner, access.Workspace, () =>
        {
            string normalized = Normalize(name) ?? throw new ArgumentException("Use 3 to 40 letters, digits, dots, hyphens, or underscores for the reader name.");
            var targets = NormalizeGrants(grants);
            return archive.CreateLocalReader(access.Workspace, owner.ApplicationUser, normalized, Hash(normalized, password), targets);
        }, WorkspaceRole.Owner);

    internal LocalReaderAccount Update(Principal owner, long id, long revision, bool active, string? password,
        IReadOnlyList<LocalReaderGrant> grants) => AccessAdmission.InWorkspace(owner, access.Workspace, () =>
    {
        ArgumentOutOfRangeException.ThrowIfNegative(revision);
        var targets = NormalizeGrants(grants);
        string? hash = password is null ? null : Hash(Read(owner, id).Name, password);
        var saved = archive.UpdateLocalReader(access.Workspace, owner.ApplicationUser, id, revision, active, hash, targets);
        access.RevokeUser(id);
        return saved;
    }, WorkspaceRole.Owner);

    internal SignedInLocalReader SignIn(string name, string password)
    {
        lock (_signIn)
        {
            if (_failures >= 5)
            {
                if (clock.GetElapsedTime(_lastFailure) < RetryDelay)
                    throw new BrowserAccessCapacityException();
                _failures = 0;
            }
            string? normalized = Normalize(name);
            var reader = normalized is null ? null : archive.ReadLocalReaderCredentials(access.Workspace, normalized);
            if (password.Length <= 256 && _hasher.VerifyHashedPassword(normalized ?? "unknown",
                    reader?.PasswordHash ?? _unknownPassword.Value, password) != PasswordVerificationResult.Failed && reader is not null)
            {
                string grant = access.IssueGrant(reader.ApplicationUser, reader.Revision);
                _failures = 0;
                return new SignedInLocalReader(grant, normalized!);
            }
            _failures++;
            _lastFailure = clock.GetTimestamp();
            throw new BrowserAccessExpiredException();
        }
    }

    private string Hash(string name, string password)
    {
        if (password.Length is < 12 or > 256 || string.IsNullOrWhiteSpace(password))
            throw new ArgumentException("Use a password of 12 to 256 characters.");
        return _hasher.HashPassword(name, password);
    }

    private static string? Normalize(string name)
    {
        if (name.Length is < 3 or > 40 || !char.IsAsciiLetterOrDigit(name[0]) ||
            !name.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_'))
            return null;
        string normalized = name.ToLowerInvariant();
        return normalized == AdministratorName ? null : normalized;
    }

    private static LocalReaderGrant[] NormalizeGrants(IReadOnlyList<LocalReaderGrant> grants)
    {
        if (grants.Any(grant => grant is null || grant.Account <= 0 || grant.Chat is <= 0))
            throw new ArgumentException("Choose valid accounts and chats.");
        var wholeAccounts = grants.Where(grant => grant.Chat is null).Select(grant => grant.Account).ToHashSet();
        return grants.Distinct().Where(grant => grant.Chat is null || !wholeAccounts.Contains(grant.Account))
            .OrderBy(grant => grant.Account).ThenBy(grant => grant.Chat).ToArray();
    }

    private static KeyNotFoundException MissingReader() => new("The named local reader was not found.");
}

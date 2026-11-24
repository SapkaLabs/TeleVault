using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Browser;

internal sealed class LocalAdministrator(IArchiveMetadata archive, OwnerBrowserAccess access, TimeProvider clock)
{
    private const string User = "administrator";
    private readonly PasswordHasher<string> _hasher = new();
    private readonly Lock _gate = new();
    private readonly string _setupToken = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    private int _failures;
    private long _lastFailure;

    internal bool Configured => archive.ReadAdministrator() is not null;
    internal string LaunchPath => Configured ? "/" : "/#setup=" + _setupToken;

    internal string[] Configure(string setupToken, string password)
    {
        lock (_gate)
        {
            if (setupToken != _setupToken || Configured)
                throw new BrowserAccessExpiredException();
            return ReplaceCodes(null, HashPassword(password));
        }
    }

    internal string SignIn(string password)
    {
        lock (_gate)
        {
            CheckAttempts();
            var current = archive.ReadAdministrator();
            if (current is null || password.Length > 256 ||
                _hasher.VerifyHashedPassword(User, current.PasswordHash, password) == PasswordVerificationResult.Failed)
                throw FailedAttempt();
            _failures = 0;
            return access.IssueGrant();
        }
    }

    internal string[] Recover(string code, string password)
    {
        lock (_gate)
        {
            CheckAttempts();
            var current = archive.ReadAdministrator();
            if (current is null || !current.RecoveryHashes.Split('\n').Contains(Digest(code.Trim().ToUpperInvariant())))
                throw FailedAttempt();
            var codes = ReplaceCodes(current, HashPassword(password));
            access.RevokeAll();
            _failures = 0;
            return codes;
        }
    }

    internal string[] RotateCodes(string bearer)
    {
        lock (_gate)
            return access.ResolvePrincipal(bearer).Admit(() =>
            {
                var current = archive.ReadAdministrator() ?? throw new BrowserAccessExpiredException();
                return ReplaceCodes(current, current.PasswordHash);
            }, null, WorkspaceRole.Owner);
    }

    private string[] ReplaceCodes(AdministratorCredentials? previous, string passwordHash)
    {
        var codes = Enumerable.Range(0, 8).Select(_ => Convert.ToHexString(RandomNumberGenerator.GetBytes(16))).ToArray();
        var updated = new AdministratorCredentials(passwordHash, string.Join('\n', codes.Select(Digest)));
        if (!archive.TrySetAdministrator(previous, updated))
            throw new BrowserAccessExpiredException();
        return codes;
    }

    private string HashPassword(string password)
    {
        if (password.Length is < 12 or > 256 || string.IsNullOrWhiteSpace(password))
            throw new ArgumentException("Use a password of 12 to 256 characters.");
        return _hasher.HashPassword(User, password);
    }

    private static string Digest(string code) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code)));

    private void CheckAttempts()
    {
        if (_failures < 5)
            return;
        if (clock.GetElapsedTime(_lastFailure) < TimeSpan.FromSeconds(30))
            throw new BrowserAccessCapacityException();
        _failures = 0;
    }

    private BrowserAccessExpiredException FailedAttempt()
    {
        _failures++;
        _lastFailure = clock.GetTimestamp();
        return new BrowserAccessExpiredException();
    }
}

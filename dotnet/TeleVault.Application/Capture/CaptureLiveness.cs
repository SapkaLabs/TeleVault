using System.Collections.Concurrent;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Telegram;

internal sealed class CaptureLiveness(TimeProvider clock)
{
    private static readonly TimeSpan FreshFor = TimeSpan.FromSeconds(30);
    private readonly ConcurrentDictionary<AccountArchive, (LiveCaptureAuthority Authority, long Timestamp, DateTimeOffset CheckedAt)> _checks = new();
    private readonly ConcurrentDictionary<AccountArchive, (long Generation, DashboardCaptureRetry Retry)> _retries = new();

    internal void Record(LiveCaptureAuthority authority) =>
        _checks[authority.Scope] = (authority, clock.GetTimestamp(), clock.GetUtcNow());

    internal (DateTimeOffset CheckedAt, bool Fresh)? Read(LiveCaptureAuthority authority) =>
        _checks.TryGetValue(authority.Scope, out var check) && check.Authority == authority
            ? (check.CheckedAt, clock.GetElapsedTime(check.Timestamp) <= FreshFor) : null;

    internal DateTimeOffset? ReadLastContact(AccountArchive scope, long generation) =>
        _checks.TryGetValue(scope, out var check) && check.Authority.Generation == generation ? check.CheckedAt : null;

    internal void RecordRetry(AccountArchive scope, long generation, DashboardCaptureRetry? retry)
    {
        if (retry is null)
            _retries.TryRemove(scope, out _);
        else
            _retries[scope] = (generation, retry);
    }

    internal DashboardCaptureRetry? ReadRetry(AccountArchive scope, long generation) =>
        _retries.TryGetValue(scope, out var record) && record.Generation == generation ? record.Retry : null;
}

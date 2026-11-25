using System.Collections.Concurrent;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Telegram;

internal sealed class CaptureLiveness(TimeProvider clock)
{
    private static readonly TimeSpan FreshFor = TimeSpan.FromSeconds(30);
    private readonly ConcurrentDictionary<AccountArchive, (LiveCaptureAuthority Authority, long Timestamp, DateTimeOffset CheckedAt)> _checks = new();

    internal void Record(LiveCaptureAuthority authority) =>
        _checks[authority.Scope] = (authority, clock.GetTimestamp(), clock.GetUtcNow());

    internal (DateTimeOffset CheckedAt, bool Fresh)? Read(LiveCaptureAuthority authority) =>
        _checks.TryGetValue(authority.Scope, out var check) && check.Authority == authority
            ? (check.CheckedAt, clock.GetElapsedTime(check.Timestamp) <= FreshFor) : null;
}

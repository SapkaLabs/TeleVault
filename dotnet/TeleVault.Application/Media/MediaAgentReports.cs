using System.Collections.Immutable;

namespace TeleVault.Worker.Storage;

internal enum MediaAgentStage { Active = 1, Received, Committed, Finished }
internal readonly record struct MediaAgentAttempt(LiveCaptureAuthority Authority, long Job, long Attempt);
internal sealed record MediaAgentReport(MediaAgentAttempt Attempt, long Sequence, MediaAgentStage Stage, int Bytes = 0);

/// <summary>Orders replaceable reports within a fenced attempt. Durable publication remains with the archive writer.</summary>
internal sealed class MediaAgentReports(TimeProvider clock)
{
    private const int MaximumAttempts = 512;
    private readonly Lock _gate = new();
    private readonly Dictionary<(AccountArchive, long), Entry> _entries = [];

    internal bool Begin(MediaAgentAttempt attempt)
    {
        if (attempt.Job <= 0 || attempt.Attempt <= 0 || attempt.Authority.Generation <= 0)
            return false;
        lock (_gate)
        {
            var key = (attempt.Authority.Scope, attempt.Job);
            if (_entries.TryGetValue(key, out var previous) && (previous.Attempt.Authority.Generation > attempt.Authority.Generation ||
                previous.Attempt.Authority.Generation == attempt.Authority.Generation && previous.Attempt.Attempt >= attempt.Attempt))
                return false;
            if (!_entries.ContainsKey(key) && _entries.Count >= MaximumAttempts)
            {
                var retired = _entries.Where(item => item.Value.Finished).OrderBy(item => item.Value.ReportedAt).Take(1).ToArray();
                if (retired.Length == 0)
                    return false;
                _entries.Remove(retired[0].Key);
            }
            _entries[key] = new(attempt, 0, clock.GetUtcNow(), false, 0);
            return true;
        }
    }

    internal bool TryReport(MediaAgentReport report)
    {
        if (report.Sequence <= 0 || !Enum.IsDefined(report.Stage) || report.Bytes is < 0 or > MediaChunk.MaximumLength ||
            report.Bytes > 0 && report.Stage is not (MediaAgentStage.Received or MediaAgentStage.Committed))
            return false;
        lock (_gate)
        {
            var key = (report.Attempt.Authority.Scope, report.Attempt.Job);
            if (!_entries.TryGetValue(key, out var previous) || previous.Attempt != report.Attempt || previous.Finished ||
                report.Sequence <= previous.Sequence)
                return false;
            _entries[key] = previous with
            {
                Sequence = report.Sequence, ReportedAt = clock.GetUtcNow(), Finished = report.Stage == MediaAgentStage.Finished,
                UncommittedBytes = report.Stage == MediaAgentStage.Received ? report.Bytes : 0,
            };
            return true;
        }
    }

    internal ImmutableArray<(DateTimeOffset At, int UncommittedBytes)> ActiveReports(LiveCaptureAuthority authority)
    {
        lock (_gate)
            return [.. _entries.Values.Where(row => row.Attempt.Authority == authority && !row.Finished)
                .Select(row => (row.ReportedAt, row.UncommittedBytes))];
    }

    private readonly record struct Entry(MediaAgentAttempt Attempt, long Sequence, DateTimeOffset ReportedAt, bool Finished,
        int UncommittedBytes);
}

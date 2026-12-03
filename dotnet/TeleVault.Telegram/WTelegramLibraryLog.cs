using System.Globalization;

namespace TeleVault.Worker.Telegram;

/// <summary>Routes WTelegramClient's process-wide callback to the resident worker's diagnostics.</summary>
internal sealed class WTelegramLibraryLog : IDisposable
{
    private static WTelegramLibraryLog? _active;
    private readonly WorkerDiagnostics? _diagnostics;
    private readonly Lock _warningsGate = new();
    private readonly Dictionary<(DiagnosticEvent Event, int? Code, TelegramRpcReason? Reason), WarningSeries> _warnings = [];
    private bool _disposed;
    private static readonly TimeSpan ReportInterval = TimeSpan.FromMinutes(1);

    internal WTelegramLibraryLog(WorkerDiagnostics? diagnostics)
    {
        _diagnostics = diagnostics;
        if (diagnostics is not null)
            Interlocked.CompareExchange(ref _active, this, null);
    }

    public void Dispose()
    {
        Interlocked.CompareExchange(ref _active, null, this);
        lock (_warningsGate)
        {
            _disposed = true;
            foreach (var series in _warnings.Values)
                if (series.Entry.Count != series.ReportedCount)
                    _diagnostics?.Write(series.Entry);
            _warnings.Clear();
        }
    }

    internal static void Forward(int _, string message)
    {
        var active = Volatile.Read(ref _active);
        if (active is not null && ReadEvent(message.AsSpan()) is { } entry)
            active.Record(entry);
    }

    private void Record(DiagnosticEntry entry)
    {
        if (entry.Level is not (DiagnosticLevel.Warn or DiagnosticLevel.Error))
        {
            _diagnostics?.Write(entry);
            return;
        }

        // The SDK callback is process-wide. Aggregate its allowlisted categories without adding account identifiers.
        var key = (entry.Event, entry.RpcCode is -503 or 303 or 400 or 401 or 403 or 404 or 406 or 420 or 500 ? entry.RpcCode : null,
            entry.RpcReason);
        var now = DateTimeOffset.UtcNow;
        lock (_warningsGate)
        {
            if (_disposed)
                return;
            if (!_warnings.TryGetValue(key, out var series))
                series = new(entry with { Operation = Guid.NewGuid(), Count = 0, FirstOccurredAt = now }, now, 0);
            var sample = entry with { Operation = series.Entry.Operation, Count = series.Entry.Count + 1,
                FirstOccurredAt = series.Entry.FirstOccurredAt, LastOccurredAt = now };
            series = series with { Entry = sample };
            if (series.ReportedCount == 0 || now - series.ReportedAt >= ReportInterval)
            {
                _diagnostics?.Write(sample);
                series = series with { ReportedCount = sample.Count ?? 0, ReportedAt = now };
            }
            _warnings[key] = series;
        }
    }

    private sealed record WarningSeries(DiagnosticEntry Entry, DateTimeOffset ReportedAt, long ReportedCount);

    // The callback supplies formatted text. Emit only fixed events and individually parsed numbers.
    private static DiagnosticEntry? ReadEvent(ReadOnlySpan<char> message)
    {
        message = message.TrimStart();
        int separator = message.IndexOf('>');
        if (separator is > 0 and <= 5)
        {
            var prefix = message[..separator];
            if (prefix[0] == '-')
                prefix = prefix[1..];
            if (!prefix.IsEmpty && !prefix.ContainsAnyExceptInRange('0', '9'))
                message = message[(separator + 1)..].TrimStart();
        }

        if (message.StartsWith("Sending ", StringComparison.Ordinal))
            return FirstWord(message["Sending ".Length..].TrimStart()) is "Messages_GetDialogs"
                ? Event(DiagnosticLevel.Debug, DiagnosticEvent.LibraryDialogsRequested) : null;

        if (message.StartsWith("→ ", StringComparison.Ordinal))
            message = message["→ ".Length..].TrimStart();
        else if (message.StartsWith("Receiving ", StringComparison.Ordinal))
            message = message["Receiving ".Length..].TrimStart();

        return FirstWord(message) switch
        {
            "Messages_Dialogs" => Event(DiagnosticLevel.Debug, DiagnosticEvent.LibraryDialogsReceived),
            "Messages_DialogsSlice" => Event(DiagnosticLevel.Debug, DiagnosticEvent.LibraryDialogsSliceReceived),
            "Messages_DialogsNotModified" => Event(DiagnosticLevel.Debug, DiagnosticEvent.LibraryDialogsNotModified),
            "RpcError" => ReadRpcError(message["RpcError".Length..].TrimStart()),
            _ => ReadConnectionEvent(message)
        };
    }

    private static DiagnosticEntry? ReadConnectionEvent(ReadOnlySpan<char> message)
    {
        if (message.StartsWith("WTelegramClient ", StringComparison.Ordinal))
            return Event(DiagnosticLevel.Debug, DiagnosticEvent.LibraryStarted);
        if (message.StartsWith("Connecting to ", StringComparison.Ordinal) ||
            message.StartsWith("Requested connection to DC ", StringComparison.Ordinal))
            return Event(DiagnosticLevel.Debug, DiagnosticEvent.LibraryConnecting);
        if (message.StartsWith("Connected to ", StringComparison.Ordinal))
            return Event(DiagnosticLevel.Debug, DiagnosticEvent.LibraryConnected);
        if (message.StartsWith("Alt DC disconnected:", StringComparison.Ordinal))
            return Event(DiagnosticLevel.Warn, DiagnosticEvent.LibraryDisconnected);
        if (message.SequenceEqual("Disposing the client"))
            return Event(DiagnosticLevel.Debug, DiagnosticEvent.LibraryDisposing);
        if (message.StartsWith("SocketException ", StringComparison.Ordinal))
            return Event(DiagnosticLevel.Warn, DiagnosticEvent.LibrarySocketError);
        if (message.StartsWith("An exception occured in the reactor:", StringComparison.Ordinal))
            return Event(DiagnosticLevel.Error, DiagnosticEvent.LibraryReactorError);
        if (message.StartsWith("While deserializing ", StringComparison.Ordinal))
            return Event(DiagnosticLevel.Warn, DiagnosticEvent.LibraryDecodeError);
        return null;
    }

    private static DiagnosticEntry ReadRpcError(ReadOnlySpan<char> message)
    {
        var status = FirstWord(message);
        var entry = Event(DiagnosticLevel.Warn, DiagnosticEvent.LibraryRpcError);
        if (status.Length > 4 || !int.TryParse(status, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int code))
            return entry;

        var detail = message[status.Length..].TrimStart();
        return entry with { RpcCode = code, RpcReason = ReadRpcReason(code, detail), RetryAfterSeconds = ReadRetryDelay(FirstWord(detail)) };
    }

    internal static TelegramRpcReason? ReadRpcReason(int code, ReadOnlySpan<char> detail)
    {
        const string badMessage = "BadMsgNotification ";
        if (code == -503 && detail.StartsWith(badMessage, StringComparison.Ordinal))
            return FirstWord(detail[badMessage.Length..].TrimStart()) switch
            {
                "16" => TelegramRpcReason.MessageIdTooLow,
                "17" => TelegramRpcReason.MessageIdTooHigh,
                "32" => TelegramRpcReason.SequenceTooLow,
                "33" => TelegramRpcReason.SequenceTooHigh,
                "48" => TelegramRpcReason.InvalidServerSalt,
                _ => null
            };

        var reason = FirstWord(detail);
        if (code == -503 && (reason.Equals("Timeout", StringComparison.OrdinalIgnoreCase) ||
            reason.Equals("Timedout", StringComparison.OrdinalIgnoreCase)))
            return TelegramRpcReason.RpcTimeout;
        return code switch
        {
            400 when reason is "FILE_REFERENCE_EXPIRED" or "FILEREF_UPGRADE_NEEDED" or "FILE_REFERENCE_INVALID"
                => TelegramRpcReason.StaleFileReference,
            400 when reason is "CONNECTION_NOT_INITED" => TelegramRpcReason.ConnectionNotInitialized,
            303 when reason.StartsWith("FILE_MIGRATE_", StringComparison.Ordinal) => TelegramRpcReason.FileMigration,
            420 when reason.StartsWith("FLOOD_WAIT_", StringComparison.Ordinal) ||
                     reason.StartsWith("FLOOD_PREMIUM_WAIT_", StringComparison.Ordinal) => TelegramRpcReason.FloodWait,
            _ => null
        };
    }

    private static int? ReadRetryDelay(ReadOnlySpan<char> reason)
    {
        const string regular = "FLOOD_WAIT_";
        const string premium = "FLOOD_PREMIUM_WAIT_";
        var seconds = reason.StartsWith(regular, StringComparison.Ordinal) ? reason[regular.Length..]
            : reason.StartsWith(premium, StringComparison.Ordinal) ? reason[premium.Length..] : default;
        return int.TryParse(seconds, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : null;
    }

    private static ReadOnlySpan<char> FirstWord(ReadOnlySpan<char> message)
    {
        int end = message.IndexOfAny(" \t\r\n");
        return end < 0 ? message : message[..end];
    }

    private static DiagnosticEntry Event(DiagnosticLevel level, DiagnosticEvent kind) =>
        new(level, DiagnosticComponent.WTelegram, kind);
}

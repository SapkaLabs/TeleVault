using System.Globalization;

namespace TeleVault.Worker.Telegram;

/// <summary>Routes WTelegramClient's process-wide callback to the resident worker's diagnostics.</summary>
internal sealed class WTelegramLibraryLog : IDisposable
{
    private static WTelegramLibraryLog? _active;
    private readonly WorkerDiagnostics? _diagnostics;

    internal WTelegramLibraryLog(WorkerDiagnostics? diagnostics)
    {
        _diagnostics = diagnostics;
        if (diagnostics is not null)
            Interlocked.CompareExchange(ref _active, this, null);
    }

    public void Dispose() => Interlocked.CompareExchange(ref _active, null, this);

    internal static void Forward(int _, string message)
    {
        var active = Volatile.Read(ref _active);
        if (active is not null && ReadEvent(message.AsSpan()) is { } entry)
            active._diagnostics?.Write(entry);
    }

    // The callback supplies formatted text. Emit only fixed events and individually parsed numbers.
    private static DiagnosticEntry? ReadEvent(ReadOnlySpan<char> message)
    {
        message = message.TrimStart();
        int separator = message.IndexOf('>');
        if (separator is > 0 and <= 4 && !message[..separator].ContainsAnyExceptInRange('0', '9'))
            message = message[(separator + 1)..].TrimStart();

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
            return Event(DiagnosticLevel.Debug, DiagnosticEvent.LibraryDisposed);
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

        var reason = FirstWord(message[status.Length..].TrimStart());
        return entry with { RpcCode = code, RetryAfterSeconds = ReadRetryDelay(reason) };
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

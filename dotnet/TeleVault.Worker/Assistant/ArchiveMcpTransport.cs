using System.IO.Pipes;
using System.Text;
using Microsoft.Extensions.Hosting;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Assistant;

internal sealed class ArchiveMcpTransport(string archiveId, Func<ArchiveMcpSession> session) : BackgroundService
{
    private const string PipePrefix = "TeleVault.ArchiveMcp.";
    private const int Slots = 8;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(Enumerable.Range(0, Slots).Select(_ => ListenAsync(stoppingToken)));

    private async Task ListenAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            using var pipe = new NamedPipeServerStream(PipePrefix + archiveId, PipeDirection.InOut, Slots, PipeTransmissionMode.Byte, Options);
            try
            {
                await pipe.WaitForConnectionAsync(stoppingToken).ConfigureAwait(false);
                using var input = new StreamReader(pipe, Utf8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
                using var output = new StreamWriter(pipe, Utf8, leaveOpen: true) { NewLine = "\n" };
                try
                {
                    using var setup = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    setup.CancelAfter(TimeSpan.FromSeconds(5));
                    var lines = new ArchiveMcpLines(input);
                    if (await lines.ReadAsync(setup.Token).ConfigureAwait(false) is { Length: 64 } credential)
                    {
                        var server = session();
                        using var connection = server.OpenConnection(credential);
                        using var closed = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, connection.Revoked);
                        await server.ServeAsync(lines, output, credential, closed.Token).ConfigureAwait(false);
                    }
                }
                finally
                {
                    // Disconnect before writer disposal can attempt to flush a cancelled response.
                    await pipe.DisposeAsync().ConfigureAwait(false);
                }
            }
            catch (Exception error) when (error is IOException or DecoderFallbackException or OperationCanceledException
                                          or ObjectDisposedException or ArchiveConnectionUnavailableException)
            {
                // Clients can close at any point. Never send their request data to diagnostics.
            }
        }
    }

    internal static async Task<int> RunStdioAsync(Stream standardInput, Stream standardOutput)
    {
        string? archive = Environment.GetEnvironmentVariable("TELEVAULT_ARCHIVE_ID");
        try
        {
            string? path = Environment.GetEnvironmentVariable("TELEVAULT_MCP_CREDENTIAL_FILE");
            string? credential = path is null
                ? Environment.GetEnvironmentVariable("TELEVAULT_MCP_CREDENTIAL")
                : await ReadCredentialAsync(path).ConfigureAwait(false);
            return await RunStdioAsync(standardInput, standardOutput, archive, credential).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return 2;
        }
    }

    private static async Task<string?> ReadCredentialAsync(string path)
    {
        if (!Path.IsPathFullyQualified(path))
            return null;
        string local = Path.GetFullPath(path);
        if (local.Length < 3 || !char.IsAsciiLetter(local[0]) || local[1] != ':' || local[2] != Path.DirectorySeparatorChar ||
            new DriveInfo(local[..3]).DriveType == DriveType.Network)
            return null;
        using var file = new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 128, useAsync: true);
        if (file.Length > 128)
            return null;
        using var reader = new StreamReader(file, Utf8);
        char[] secret = new char[128];
        int count = await reader.ReadBlockAsync(secret.AsMemory()).ConfigureAwait(false);
        return new string(secret, 0, count).TrimEnd('\r', '\n');
    }

    internal static async Task<int> RunStdioAsync(Stream standardInput, Stream standardOutput, string? archive, string? credential)
    {
        if (!IsHex(archive, 32) || !IsHex(credential, 64))
            return 2;
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipePrefix + archive, PipeDirection.InOut, Options);
            await pipe.ConnectAsync(3_000).ConfigureAwait(false);
            using var input = new StreamReader(standardInput, Utf8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            using var output = new StreamWriter(pipe, Utf8, leaveOpen: true) { NewLine = "\n", AutoFlush = true };
            await output.WriteLineAsync(credential).ConfigureAwait(false);

            using var closed = new CancellationTokenSource();
            var requests = CopyRequestsAsync(new ArchiveMcpLines(input), output, closed.Token);
            var responses = CopyResponsesAsync(pipe, standardOutput, closed.Token);
            var first = await Task.WhenAny(requests, responses).ConfigureAwait(false);
            await first.ConfigureAwait(false);
            if (first == requests)
                await responses.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            else
                closed.Cancel();
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or TimeoutException or DecoderFallbackException
                                      or OperationCanceledException)
        {
            return 1;
        }
    }

    private static async Task CopyRequestsAsync(ArchiveMcpLines input, StreamWriter pipe, CancellationToken cancellation)
    {
        while (await input.ReadAsync(cancellation).ConfigureAwait(false) is { } request)
        {
            if (request.Length > 0)
                await pipe.WriteLineAsync(request.AsMemory(), cancellation).ConfigureAwait(false);
        }
        await pipe.WriteLineAsync(ReadOnlyMemory<char>.Empty, cancellation).ConfigureAwait(false);
    }

    private static async Task CopyResponsesAsync(Stream pipe, Stream output, CancellationToken cancellation)
    {
        using var reader = new StreamReader(pipe, Utf8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        using var writer = new StreamWriter(output, Utf8, leaveOpen: true) { NewLine = "\n" };
        // A revoked or disconnected worker can stop halfway through a pipe write.
        // Only complete frames cross into the MCP client's stdout.
        var frames = new ArchiveMcpLines(reader, maximumLineLength: 2 * 1024 * 1024);
        while (await frames.ReadAsync(cancellation).ConfigureAwait(false) is { } frame)
        {
            await writer.WriteLineAsync(frame.AsMemory(), cancellation).ConfigureAwait(false);
            await writer.FlushAsync(cancellation).ConfigureAwait(false);
        }
    }

    private static bool IsHex(string? value, int length) => value?.Length == length && value.All(char.IsAsciiHexDigitLower);
}

internal sealed class ArchiveMcpLines(TextReader input, int maximumLineLength = 16 * 1024)
{
    private readonly char[] _buffer = new char[4096];
    private int _position;
    private int _count;

    internal async ValueTask<string?> ReadAsync(CancellationToken cancellation)
    {
        var line = new StringBuilder();
        CancellationTokenSource? deadline = null;
        try
        {
            while (true)
            {
                if (_position == _count)
                {
                    if (line.Length > 0 && deadline is null)
                    {
                        deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                        deadline.CancelAfter(TimeSpan.FromSeconds(5));
                    }
                    _position = 0;
                    _count = await input.ReadAsync(_buffer.AsMemory(), deadline?.Token ?? cancellation).ConfigureAwait(false);
                    if (_count == 0)
                        return line.Length == 0 ? null : throw new IOException("An MCP message was missing its newline.");
                }
                int newline = Array.IndexOf(_buffer, '\n', _position, _count - _position);
                int end = newline < 0 ? _count : newline;
                if (line.Length + end - _position > maximumLineLength)
                    throw new IOException("The MCP message exceeded the input limit.");
                line.Append(_buffer, _position, end - _position);
                _position = newline < 0 ? _count : newline + 1;
                if (newline >= 0)
                    return line.ToString().TrimEnd('\r');
            }
        }
        finally { deadline?.Dispose(); }
    }
}

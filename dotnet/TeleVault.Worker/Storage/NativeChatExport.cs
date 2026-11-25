using System.Globalization;
using TeleVault.Application;
using TeleVault.Platform;
using TeleVault.Worker.Browser;

namespace TeleVault.Worker.Storage;

public static class NativeChatExport
{
    public const string Usage = """
        TeleVault.Export export-chat --account <id> --chat <id> --format <json|html-zip> --out <file>
          [--data-dir <absolute folder>] [--from <yyyy-MM-dd>] [--through <yyyy-MM-dd>] [--zone <time zone>]
          [--media <images,video,audio,files|none>] [--max-file-mib <whole number>] [--link-playback]
        Date limits are inclusive in the selected time zone. The default zone is UTC.
        Enter the local TeleVault administrator password at the terminal prompt.
        """;

    public static async Task<string> RunAsync(string[] args, ISecretProtector protector, IArchiveFiles files,
        IArchiveWriterLease writerLease, Func<string> readPassword, CancellationToken cancellation)
    {
        var command = Parse(args);
        cancellation.ThrowIfCancellationRequested();
        var data = DataDirectory.OpenExisting(command.DataDirectory);
        var archive = new LocalArchive(data, protector, files, writerLease);
        using var mounted = archive.OpenExisting();
        var recovery = new NativeExportRecovery(data.Secrets, mounted.Metadata.Identity, protector, files);
        return await ExportAsync(command, mounted.Metadata, mounted.BinaryStore, files, recovery, readPassword, cancellation).ConfigureAwait(false);
    }

    internal static ExportCommand Parse(string[] args)
    {
        if (args.Length == 0 || args[0] != "export-chat")
            throw new ArgumentException(Usage);
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        bool link = false;
        for (int index = 1; index < args.Length; index++)
        {
            string option = args[index];
            if (option == "--link-playback" && !link)
            {
                link = true;
                continue;
            }
            if (option is not ("--account" or "--chat" or "--format" or "--out" or "--data-dir" or "--from" or "--through" or
                "--zone" or "--media" or "--max-file-mib") || index + 1 == args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal) ||
                !options.TryAdd(option, args[++index]))
                throw new ArgumentException(Usage);
        }

        string Require(string name) => options.TryGetValue(name, out string? value) && !string.IsNullOrWhiteSpace(value)
            ? value : throw new ArgumentException($"Supply {name}.");
        var format = Require("--format") switch
        {
            "json" => ChatExportFormat.Json, "html-zip" => ChatExportFormat.HtmlZip,
            _ => throw new ArgumentException("Choose json or html-zip for --format."),
        };
        if (format == ChatExportFormat.Json && (link || options.ContainsKey("--media") || options.ContainsKey("--max-file-mib")))
            throw new ArgumentException("Media options require --format html-zip.");
        var selection = new ChatExportSelection(format, ReadDate(options.GetValueOrDefault("--from")), ReadDate(options.GetValueOrDefault("--through")),
            options.GetValueOrDefault("--zone", "UTC"), ReadMedia(options.GetValueOrDefault("--media")),
            options.TryGetValue("--max-file-mib", out var cap) ? ReadMiB(cap) : null, !link);
        selection.Validate();
        string output = Path.GetFullPath(Require("--out"));
        if (Path.GetFileName(output).Contains(':'))
            throw new ArgumentException("Give --out an ordinary file path.");
        string expectedExtension = format == ChatExportFormat.Json ? ".json" : ".zip";
        if (!string.Equals(Path.GetExtension(output), expectedExtension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Choose an output file ending in {expectedExtension}.");
        string root = options.GetValueOrDefault("--data-dir", DataDirectory.DefaultRoot);
        if (!Path.IsPathFullyQualified(root))
            throw new ArgumentException("Give the TeleVault data folder as a full path.");
        return new(root, ReadPositive(Require("--account")), ReadPositive(Require("--chat")), output, selection);
    }

    internal static async Task<string> ExportAsync(ExportCommand command, IArchiveMetadata archive, IBinaryStore store, IArchiveFiles files,
        NativeExportRecovery recovery, Func<string> readPassword, CancellationToken cancellation)
    {
        string directory = Path.GetDirectoryName(command.Output)!;
        using var pin = files.PinFolder(directory, create: false);
        if (File.Exists(command.Output) || Directory.Exists(command.Output))
            throw new IOException("The output path already exists. Choose a new file.");
        cancellation.ThrowIfCancellationRequested();
        var access = new OwnerBrowserAccess(1, TimeProvider.System, archive.ReadWorkspaceAccess);
        try
        {
            var administrator = new LocalAdministrator(archive, access, TimeProvider.System);
            if (!administrator.Configured)
                throw new UnauthorizedAccessException("Set up the local TeleVault administrator before exporting.");
            var grant = access.ResolvePrincipal(administrator.SignIn(readPassword()));
            var scope = new AccountArchive(grant.Workspace, command.Account);
            var writer = new ChatExportWriter(archive, originals: new OriginalOperations(archive, store));
            using var exports = new PreparedChatExports(writer, command.DataDirectory);
            var receipt = exports.Stage(grant, scope, command.Chat, command.Selection, cancellation);
            using var download = exports.Take(grant, scope, command.Chat, receipt.Id);
            var pending = recovery.Track(directory);
            FileStream output;
            try { output = files.OpenFile(pending.Temporary, FileAccess.Write, FileShare.None, FileMode.CreateNew); }
            catch
            {
                pending.Forget();
                throw;
            }
            try
            {
                using (output)
                {
                    await download.DeliverAsync(grant, output, cancellation).ConfigureAwait(false);
                    output.Flush(flushToDisk: true);
                }
                cancellation.ThrowIfCancellationRequested();
                ChatExportWriter.Authorize(grant, scope);
                if (!files.TryPublish(pending.Temporary, command.Output))
                    throw new IOException("The output path already exists or could not be published.");
                pending.Forget();
                return command.Output;
            }
            catch
            {
                pending.Discard();
                throw;
            }
        }
        catch (BrowserAccessExpiredException)
        {
            throw new UnauthorizedAccessException("Administrator sign-in was denied or expired.");
        }
        finally { access.Close(); }
    }

    private static long ReadPositive(string value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long result) && result > 0
            ? result : throw new ArgumentException("Account and chat IDs must be positive integers.");

    private static long ReadMiB(string value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long result) && result is > 0 and <= long.MaxValue / (1024 * 1024)
            ? result * 1024 * 1024 : throw new ArgumentException("Give a positive whole number of MiB for --max-file-mib.");

    private static DateOnly? ReadDate(string? value) => value is null ? null :
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date : throw new ArgumentException("Use yyyy-MM-dd for export dates.");

    private static ChatExportMediaCategory[]? ReadMedia(string? value) => value switch
    {
        null => null,
        "none" => [],
        _ => value.Split(',').Select(category => category switch
        {
            "images" => ChatExportMediaCategory.Images, "video" => ChatExportMediaCategory.Video,
            "audio" => ChatExportMediaCategory.Audio, "files" => ChatExportMediaCategory.Files,
            _ => throw new ArgumentException("Choose images, video, audio, files, or none for --media."),
        }).Distinct().ToArray(),
    };

    internal sealed record ExportCommand(string DataDirectory, long Account, long Chat, string Output, ChatExportSelection Selection);
}

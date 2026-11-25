using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Application;

internal sealed class ChatExportWriter(IArchiveMetadata archive, int maximumMessages = 100_000,
    OriginalOperations? originals = null, long maximumZipBytes = 2L * 1024 * 1024 * 1024, int offlinePageSize = 100)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false) },
    };

    internal ChatExportOptions Options(Principal grant, AccountArchive scope, long chat) =>
        AccessAdmission.InAccount(grant, scope, () => new ChatExportOptions(archive.FirstExportDate(scope, chat), maximumMessages,
            originals is null ? [ChatExportFormat.Json] : [ChatExportFormat.Json, ChatExportFormat.HtmlZip],
            originals is null ? null : maximumZipBytes), WorkspaceRole.Owner);

    internal void Write(Principal grant, AccountArchive scope, long chat, ChatExportSelection selection, Stream output,
        CancellationToken cancellation, string? stagingDirectory = null)
    {
        Authorize(grant, scope);
        if (selection.Format == ChatExportFormat.HtmlZip && originals is not null && stagingDirectory is not null)
        {
            WriteOffline(grant, scope, chat, selection, output, stagingDirectory, cancellation);
            return;
        }
        if (selection.Format != ChatExportFormat.Json)
            throw new ArgumentException("The requested export format is unavailable.");
        using var writer = new Utf8JsonWriter(output);
        archive.VisitChatExport(scope, chat, selection, maximumMessages, header =>
        {
            Authorize(grant, scope);
            writer.WriteStartObject();
            writer.WriteNumber("schema_version", 1);
            writer.WritePropertyName("archive");
            JsonSerializer.Serialize(writer, header, Json);
            writer.WriteStartArray("messages");
        }, message =>
        {
            Authorize(grant, scope);
            WriteMessage(writer, message);
            writer.Flush();
        }, cancellation);
        cancellation.ThrowIfCancellationRequested();
        Authorize(grant, scope);
        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.Flush();
    }

    private void WriteOffline(Principal grant, AccountArchive scope, long chat, ChatExportSelection selection,
        Stream output, string stagingDirectory, CancellationToken cancellation)
    {
        selection.Validate();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumZipBytes);
        using var bounded = new LimitedZipOutput(output, maximumZipBytes);
        using (var zip = new ZipArchive(bounded, ZipArchiveMode.Create, leaveOpen: true))
        using (var page = OpenStagingFile(stagingDirectory, Guid.NewGuid()))
        using (var media = OpenStagingFile(stagingDirectory, Guid.NewGuid()))
        using (var offline = new OfflineChatZip(zip, page, media, selection, originals!, grant, scope, cancellation, offlinePageSize))
        {
            archive.VisitChatExport(scope, chat, selection, maximumMessages, header =>
            {
                Authorize(grant, scope);
                offline.WriteIndex(header);
            }, offline.WriteMessage, cancellation, offline.PlanLinks);
            offline.FinishPage();
        }
        cancellation.ThrowIfCancellationRequested();
        Authorize(grant, scope);
    }

    internal static FileStream OpenStagingFile(string directory, Guid id) =>
        new(Path.Combine(directory, id.ToString("N") + ".partial"), FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.None, 64 * 1024, FileOptions.DeleteOnClose | FileOptions.SequentialScan | FileOptions.Asynchronous);

    internal static void Authorize(Principal grant, AccountArchive scope) =>
        AccessAdmission.InAccount(grant, scope, () => true, WorkspaceRole.Owner);

    private static void WriteMessage(Utf8JsonWriter writer, ChatExportMessage item)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("message");
        JsonSerializer.Serialize(writer, item.Message, Json);
        writer.WriteStartArray("revisions");
        foreach (var revision in item.Revisions)
        {
            writer.WriteStartObject();
            writer.WritePropertyName("observation");
            JsonSerializer.Serialize(writer, revision.Observation, Json);
            if (revision.RecoveredDetail is { } recovered)
            {
                writer.WritePropertyName("recovered_detail");
                JsonSerializer.Serialize(writer, recovered, Json);
            }
            writer.WriteStartArray("media");
            foreach (var recording in revision.Media)
            {
                writer.WriteStartObject();
                writer.WritePropertyName("recording");
                JsonSerializer.Serialize(writer, recording.Media, Json);
                writer.WriteStartArray("transcripts");
                foreach (var transcript in recording.Transcripts)
                    JsonSerializer.Serialize(writer, transcript, Json);
                writer.WriteEndArray();
                writer.WriteEndObject();
                writer.Flush();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.Flush();
        }
        writer.WriteEndArray();
        writer.WriteStartArray("reactions");
        foreach (var reaction in item.Reactions)
            JsonSerializer.Serialize(writer, reaction, Json);
        writer.WriteEndArray();
        writer.WriteStartArray("polls");
        foreach (var poll in item.Polls)
            JsonSerializer.Serialize(writer, poll, Json);
        writer.WriteEndArray();
        writer.WriteEndObject();
    }
}

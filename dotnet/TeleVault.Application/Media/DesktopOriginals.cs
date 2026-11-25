using System.Buffers;
using System.Text.Json.Serialization;
using TeleVault.Contracts;
using TeleVault.Platform;
using TeleVault.Worker.Browser;
using TeleVault.Worker.Storage;

namespace TeleVault.Application;

internal enum DesktopOriginalAction { CopyPath, Open, Reveal }
internal sealed record DesktopOriginalCommand([property: JsonRequired] DesktopOriginalAction Action);
internal sealed record DesktopOriginalResult(string? Path);

internal sealed class DesktopOriginals(OriginalOperations originals, IArchiveDesktopShell shell)
{
    internal bool Available(Principal principal, AccountArchive scope)
    {
        try { return Demand(principal, scope); }
        catch (KeyNotFoundException) { return false; }
    }

    internal async Task<DesktopOriginalResult> RunAsync(Principal principal, AccountArchive scope, ReaderAnchor anchor,
        MediaRevisionId revision, DesktopOriginalAction action, CancellationToken cancellation)
    {
        if (anchor.Chat <= 0 || anchor.Message <= 0 || !Enum.IsDefined(action))
            throw new ArgumentException("Invalid local original request.");
        Demand(principal, scope);
        var reference = originals.Locate(principal, scope, revision, anchor) ?? throw Missing();
        using var active = principal.OpenStream();
        using var admission = CancellationTokenSource.CreateLinkedTokenSource(cancellation, active.Revoked);
        var token = admission.Token;
        using var file = originals.Open(principal, reference);
        string path = file.ManagedPath ?? throw Missing();
        if (!Path.IsPathFullyQualified(path))
            throw Missing();

        var format = action == DesktopOriginalAction.Open ? VerifyOpenFormat(principal, file, reference.Original) : null;
        Demand(principal, scope);
        try
        {
            token.ThrowIfCancellationRequested();
            switch (action)
            {
                case DesktopOriginalAction.CopyPath: return new(path);
                case DesktopOriginalAction.Reveal: await shell.RevealAsync(path, token); break;
                case DesktopOriginalAction.Open when format is { } kind: await shell.OpenAsync(path, kind, token); break;
                default: throw new ArgumentException("This original has no supported desktop association.");
            }
        }
        catch (OperationCanceledException) when (active.Revoked.IsCancellationRequested && !cancellation.IsCancellationRequested)
        {
            throw new BrowserAccessExpiredException();
        }
        return new(null);
    }

    private static bool Demand(Principal principal, AccountArchive scope) =>
        AccessAdmission.InAccount(principal, scope, () => true, WorkspaceRole.Owner);

    private static ArchiveOpenFormat? VerifyOpenFormat(Principal principal, OriginalOperations.OpenOriginal file, ReaderOriginal original)
    {
        if (original.Length <= 0 || original.Preview is null)
            return null;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(MediaChunk.MaximumLength);
        try
        {
            var chunk = file.ReadBlock(principal, 0, buffer);
            var observed = OriginalPreviewTypes.FromPrefix(buffer.AsSpan(0, chunk.Length));
            if (observed != original.Preview)
                return null;
            return observed switch
            {
                OriginalPreviewType.Jpeg => ArchiveOpenFormat.Jpeg,
                OriginalPreviewType.Png => ArchiveOpenFormat.Png,
                OriginalPreviewType.Gif => ArchiveOpenFormat.Gif,
                OriginalPreviewType.Webp => ArchiveOpenFormat.Webp,
                OriginalPreviewType.Wav => ArchiveOpenFormat.Wav,
                OriginalPreviewType.Ogg => ArchiveOpenFormat.Ogg,
                OriginalPreviewType.Mp3 => ArchiveOpenFormat.Mp3,
                OriginalPreviewType.Mp4 => ArchiveOpenFormat.Mp4,
                OriginalPreviewType.M4a => ArchiveOpenFormat.M4a,
                OriginalPreviewType.Webm => ArchiveOpenFormat.Webm,
                _ => null,
            };
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    private static KeyNotFoundException Missing() => new("The requested archive target was not found.");
}

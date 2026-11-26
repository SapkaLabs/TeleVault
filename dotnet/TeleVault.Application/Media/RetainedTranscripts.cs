using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Application;

internal sealed class RetainedTranscripts(IArchiveMetadata archive)
{
    internal long? Admit(Principal principal, LiveCaptureAuthority authority, MediaRevisionId revision, Guid delivery, long? expected, TranscriptResult result) =>
        AccessAdmission.InRuntime(principal, authority, () => archive.TryRetainTranscript(authority, revision, delivery, expected, result));
}

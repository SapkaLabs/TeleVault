using System.Collections.Immutable;

namespace TeleVault.Worker.Storage;

/// <summary>The digest is SHA-256 of the file bytes, independent of transfer chunk boundaries.</summary>
internal sealed class OriginalContentIdentity
{
    internal OriginalContentIdentity(long length, ImmutableArray<byte> sha256)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        if (sha256.IsDefault || sha256.Length != 32)
            throw new ArgumentException("Expected a SHA-256 digest.", nameof(sha256));
        Length = length;
        Sha256 = sha256;
    }

    internal long Length { get; }
    internal ImmutableArray<byte> Sha256 { get; }

    internal bool Matches(OriginalContentIdentity other) =>
        Length == other.Length && Sha256.AsSpan().SequenceEqual(other.Sha256.AsSpan());
}

internal sealed record VerifiedOriginalPublication(
    MediaManifest Source, OriginalContentIdentity Content, MediaManifest? VerifiedSurvivor);

internal sealed record CanonicalOriginal(MediaObjectKey Key, long VerificationRevision, MediaManifest? Manifest);

internal enum OriginalPublicationResult { Superseded, Attached, CanonicalChanged }

internal sealed record RetiredOriginal(AccountArchive Scope, long Blob, MediaObjectKey Key);

internal readonly record struct OriginalFileRemoval(bool Complete, int Paths, long Bytes);

internal sealed record OriginalReclaimPage(long After, int Considered, int Deferred, int ReclaimedPaths, long ReclaimedBytes);

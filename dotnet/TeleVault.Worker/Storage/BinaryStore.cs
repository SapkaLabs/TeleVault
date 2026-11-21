using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace TeleVault.Worker.Storage;

internal interface IBinaryStore
{
    long AvailableBytes { get; }
    void Stage(MediaObjectKey key, MediaChunk chunk, ReadOnlySpan<byte> bytes);
    void Publish(MediaManifest manifest);
    void VerifyPublished(MediaManifest manifest);
    void VerifyRecovery(MediaManifest manifest, MediaRecoveryPhase phase);
    void MoveVerifiedStage(MediaObjectKey key, long length);
    void VerifyTransferChunk(MediaObjectKey key, long length, MediaChunk? chunk, bool published);
    IPublishedOriginal OpenPublishedOriginal(MediaObjectKey key, long length);
    Task CopyPublishedRangeAsync(MediaManifest manifest, long start, long length, Stream destination, CancellationToken cancellationToken);
}

internal interface IPublishedOriginal : IDisposable
{
    void ReadVerified(MediaChunk chunk, Span<byte> destination);
}

internal enum MediaRecoveryPhase { Receiving = 1, VerifyStage = 2, Publish = 3, VerifyPublished = 4, Available = 5 }

internal sealed record MediaObjectKey
{
    internal MediaObjectKey(string value) => Value = new ArchiveIdentity(value).Value;

    internal string Value { get; }

    internal static MediaObjectKey Create() =>
        new(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)));
}

internal sealed record MediaChunk
{
    internal const int MaximumLength = 512 * 1024;

    internal MediaChunk(long offset, int length, ImmutableArray<byte> sha256)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, MaximumLength);
        if (sha256.IsDefault || sha256.Length != 32)
            throw new ArgumentException("Expected a SHA-256 digest.", nameof(sha256));

        Offset = offset;
        Length = length;
        Sha256 = sha256;
    }

    internal long Offset { get; }
    internal int Length { get; }
    internal ImmutableArray<byte> Sha256 { get; }

    internal static MediaChunk FromBytes(long offset, ReadOnlySpan<byte> bytes) =>
        new(offset, bytes.Length, ImmutableArray.Create(SHA256.HashData(bytes)));
}

internal sealed class MediaManifest
{
    internal MediaManifest(MediaObjectKey key, long length, ImmutableArray<MediaChunk> chunks)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        if (chunks.IsDefault)
            throw new ArgumentException("Expected a chunk list.", nameof(chunks));

        long end = 0;
        // Preserve the rolling SHA-256 manifest used by existing Rust archives.
        Span<byte> chain = stackalloc byte[80];
        chain[..32].Clear();
        foreach (var chunk in chunks)
        {
            if (chunk.Offset != end || chunk.Length > length - end)
                throw new InvalidDataException("Media chunks are not contiguous or exceed the declared length.");

            ExtendDigest(chain, chunk);
            end += chunk.Length;
        }
        if (end != length)
            throw new InvalidDataException("Media chunks do not cover the declared length.");

        Key = key;
        Length = length;
        Chunks = chunks;
        Digest = ImmutableArray.Create(chain[..32].ToArray());
    }

    internal MediaObjectKey Key { get; }
    internal long Length { get; }
    internal ImmutableArray<MediaChunk> Chunks { get; }
    internal ImmutableArray<byte> Digest { get; }

    internal static ImmutableArray<byte> AppendDigest(ImmutableArray<byte> previous, MediaChunk chunk)
    {
        Span<byte> chain = stackalloc byte[80];
        previous.AsSpan().CopyTo(chain[..32]);
        ExtendDigest(chain, chunk);
        return ImmutableArray.Create(chain[..32].ToArray());
    }

    private static void ExtendDigest(Span<byte> chain, MediaChunk chunk)
    {
        BinaryPrimitives.WriteInt64LittleEndian(chain[32..40], chunk.Offset);
        BinaryPrimitives.WriteInt64LittleEndian(chain[40..48], chunk.Length);
        chunk.Sha256.AsSpan().CopyTo(chain[48..]);
        SHA256.HashData(chain).CopyTo(chain[..32]);
    }
}

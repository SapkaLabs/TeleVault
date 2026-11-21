using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace TeleVault.Worker.Storage;

internal sealed class LocalMediaStore : IBinaryStore
{
    private readonly ArchiveIdentity _identity;
    private readonly string _root;
    private readonly string _media;
    private readonly string _staging;
    private readonly string _originals;
    private readonly DriveInfo _volume;

    private LocalMediaStore(string root, ArchiveIdentity identity)
    {
        _root = root;
        _identity = identity;
        _media = Path.Combine(root, "media");
        _staging = Path.Combine(_media, "staging");
        _originals = Path.Combine(_media, "originals");
        string drive = Path.GetPathRoot(root) ?? throw new IOException("Expected a local archive drive.");
        if (drive.Length != 3 || !char.IsAsciiLetter(drive[0]) || drive[1] != ':' || drive[2] != '\\')
            throw new IOException("Expected a local archive drive.");

        _volume = new DriveInfo(drive);
        if (_volume.DriveType is not (DriveType.Fixed or DriveType.Removable) ||
            !_volume.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
            throw new IOException("The Windows media store requires a local NTFS drive.");
    }

    internal static LocalMediaStore Open(string root, ArchiveIdentity identity, bool create)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The local media store requires Windows file semantics.");

        var store = new LocalMediaStore(Path.GetFullPath(root), identity);
        using var pins = store.Pin(create);
        return store;
    }

    public long AvailableBytes
    {
        get
        {
            using var pins = Pin();
            return _volume.AvailableFreeSpace;
        }
    }

    public void Stage(MediaObjectKey key, MediaChunk chunk, ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != chunk.Length || !SHA256.HashData(bytes).AsSpan().SequenceEqual(chunk.Sha256.AsSpan()))
            throw new InvalidDataException("The received media does not match its chunk digest.");

        using var pins = Pin();
        using var file = WindowsMediaFiles.OpenFile(
            Path.Combine(_staging, key.Value), FileAccess.ReadWrite, FileShare.None,
            chunk.Offset == 0 ? FileMode.OpenOrCreate : FileMode.Open);

        if (file.Length < chunk.Offset)
            throw new InvalidDataException("The staged file is shorter than the committed media progress.");

        // A crashed or fenced transfer may have flushed extra bytes after its last committed offset.
        file.SetLength(chunk.Offset);
        file.Position = chunk.Offset;
        file.Write(bytes);
        file.Flush(flushToDisk: true);
    }

    public void Publish(MediaManifest manifest)
    {
        using var pins = Pin();
        string staged = Path.Combine(_staging, manifest.Key.Value);
        string published = Path.Combine(_originals, manifest.Key.Value);

        if (!File.Exists(published))
        {
            if (manifest.Length == 0 && !File.Exists(staged))
            {
                using var empty = WindowsMediaFiles.OpenFile(staged, FileAccess.ReadWrite, FileShare.None, FileMode.CreateNew);
                empty.Flush(flushToDisk: true);
            }

            // Keep the staged file protected from writers through verification and rename.
            using var source = OpenOriginal(staged, manifest, FileShare.Read | FileShare.Delete);
            Verify(source, manifest);
            WindowsMediaFiles.TryPublish(staged, published);
        }

        using var destination = OpenOriginal(published, manifest);
        Verify(destination, manifest);
    }

    public void VerifyPublished(MediaManifest manifest)
    {
        using var pins = Pin();
        using var file = OpenOriginal(Path.Combine(_originals, manifest.Key.Value), manifest);
        Verify(file, manifest);
    }

    public IPublishedOriginal OpenPublishedOriginal(MediaObjectKey key, long length)
    {
        var pins = Pin();
        try
        {
            return new PinnedOriginal(OpenOriginal(Path.Combine(_originals, key.Value), length), pins);
        }
        catch
        {
            pins.Dispose();
            throw;
        }
    }

    public void MoveVerifiedStage(MediaObjectKey key, long length)
    {
        using var pins = Pin();
        string staged = Path.Combine(_staging, key.Value);
        string original = Path.Combine(_originals, key.Value);
        if (File.Exists(original))
            return;
        if (length == 0 && !File.Exists(staged))
        {
            using var empty = WindowsMediaFiles.OpenFile(staged, FileAccess.ReadWrite, FileShare.None, FileMode.CreateNew);
            empty.Flush(flushToDisk: true);
        }

        using var file = WindowsMediaFiles.OpenFile(staged, FileAccess.Read, FileShare.Read | FileShare.Delete, FileMode.Open);
        if (file.Length != length)
            throw new InvalidDataException("The staged file changed length before publication.");
        WindowsMediaFiles.TryPublish(staged, original);
    }

    public void VerifyTransferChunk(MediaObjectKey key, long length, MediaChunk? chunk, bool published)
    {
        using var pins = Pin();
        string path = Path.Combine(published ? _originals : _staging, key.Value);
        if (!published && length == 0 && !File.Exists(path))
            return;

        using var file = WindowsMediaFiles.OpenFile(path, FileAccess.Read, FileShare.Read, FileMode.Open);
        if (file.Length != length)
            throw new InvalidDataException("The original does not match the committed transfer length.");
        if (chunk is null)
            return;

        byte[] buffer = ArrayPool<byte>.Shared.Rent(chunk.Length);
        try { ReadVerifiedChunk(file, chunk, buffer); }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    public void VerifyRecovery(MediaManifest manifest, MediaRecoveryPhase phase)
    {
        using var pins = Pin();
        string published = Path.Combine(_originals, manifest.Key.Value);
        if (phase is MediaRecoveryPhase.Available or MediaRecoveryPhase.VerifyPublished ||
            phase == MediaRecoveryPhase.Publish && File.Exists(published))
        {
            using var original = OpenOriginal(published, manifest);
            Verify(original, manifest);
            return;
        }

        string staged = Path.Combine(_staging, manifest.Key.Value);
        if (phase == MediaRecoveryPhase.Receiving && manifest.Length == 0 && !File.Exists(staged))
            return;

        using var file = WindowsMediaFiles.OpenFile(staged, FileAccess.Read, FileShare.Read, FileMode.Open);
        if (file.Length < manifest.Length ||
            phase != MediaRecoveryPhase.Receiving && file.Length != manifest.Length)
            throw new InvalidDataException("The staged file does not match the committed recovery length.");

        Verify(file, manifest);
    }

    public async Task CopyPublishedRangeAsync(
        MediaManifest manifest, long start, long length, Stream destination, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        if (start > manifest.Length || length > manifest.Length - start)
            throw new ArgumentOutOfRangeException(nameof(length), "The range extends past the original.");

        using var pins = Pin();
        using var file = OpenOriginal(Path.Combine(_originals, manifest.Key.Value), manifest);
        if (length == 0)
            return;

        long end = start + length;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(MediaChunk.MaximumLength);
        try
        {
            foreach (var chunk in manifest.Chunks)
            {
                long chunkEnd = chunk.Offset + chunk.Length;
                if (chunkEnd <= start)
                    continue;
                if (chunk.Offset >= end)
                    break;

                cancellationToken.ThrowIfCancellationRequested();
                ReadVerifiedChunk(file, chunk, buffer);
                int skip = (int)(Math.Max(start, chunk.Offset) - chunk.Offset);
                int count = (int)(Math.Min(end, chunkEnd) - chunk.Offset) - skip;
                await destination.WriteAsync(buffer.AsMemory(skip, count), cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    private static FileStream OpenOriginal(string path, MediaManifest manifest, FileShare share = FileShare.Read) =>
        OpenOriginal(path, manifest.Length, share);

    private static FileStream OpenOriginal(string path, long length, FileShare share = FileShare.Read)
    {
        var file = WindowsMediaFiles.OpenFile(path, FileAccess.Read, share, FileMode.Open);
        try
        {
            if (file.Length != length)
                throw new InvalidDataException("The original length does not match the committed media manifest.");

            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private sealed class PinnedOriginal(FileStream file, StorePins pins) : IPublishedOriginal
    {
        public void ReadVerified(MediaChunk chunk, Span<byte> destination) => ReadVerifiedChunk(file, chunk, destination);

        public void Dispose()
        {
            try { file.Dispose(); }
            finally { pins.Dispose(); }
        }
    }

    private static void Verify(FileStream file, MediaManifest manifest)
    {
        if (manifest.Chunks.IsEmpty)
            return;

        byte[] buffer = ArrayPool<byte>.Shared.Rent(MediaChunk.MaximumLength);
        try
        {
            foreach (var chunk in manifest.Chunks)
                ReadVerifiedChunk(file, chunk, buffer);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    private static void ReadVerifiedChunk(FileStream file, MediaChunk chunk, Span<byte> buffer)
    {
        var bytes = buffer[..chunk.Length];
        file.Position = chunk.Offset;
        file.ReadExactly(bytes);
        if (!SHA256.HashData(bytes).AsSpan().SequenceEqual(chunk.Sha256.AsSpan()))
            throw new InvalidDataException("The original bytes do not match the committed media chunk.");
    }

    private StorePins Pin(bool create = false)
    {
        var pins = new StorePins();
        try
        {
            var parents = new Stack<string>();
            for (DirectoryInfo? parent = new(_root); parent is not null; parent = parent.Parent)
                parents.Push(parent.FullName);

            while (parents.TryPop(out string? parent))
                pins.Add(WindowsMediaFiles.PinDirectory(parent));

            PinMarker(pins, Path.Combine(_root, "store.id"), create: false);
            uint mediaVolume = PinMediaDirectory(pins, _media, create);
            if (PinMediaDirectory(pins, _staging, create) != mediaVolume ||
                PinMediaDirectory(pins, _originals, create) != mediaVolume)
                throw new InvalidDataException("Media staging and publication must use the same volume.");

            PinMarker(pins, Path.Combine(_media, "media.id"), create);
            return pins;
        }
        catch
        {
            pins.Dispose();
            throw;
        }
    }

    private static uint PinMediaDirectory(StorePins pins, string path, bool create)
    {
        if (create)
            Directory.CreateDirectory(path);
        var handle = WindowsMediaFiles.PinDirectory(path);
        pins.Add(handle);
        return WindowsMediaFiles.Volume(handle);
    }

    private void PinMarker(StorePins pins, string path, bool create)
    {
        if (create && !File.Exists(path))
        {
            string temporary = path + "." + MediaObjectKey.Create().Value;
            try
            {
                using (var marker = WindowsMediaFiles.OpenFile(temporary, FileAccess.ReadWrite, FileShare.None, FileMode.CreateNew))
                {
                    marker.Write(Encoding.ASCII.GetBytes(_identity.Value));
                    marker.Flush(flushToDisk: true);
                }
                WindowsMediaFiles.TryPublish(temporary, path);
            }
            finally
            {
                File.Delete(temporary);
            }
        }

        var file = WindowsMediaFiles.OpenFile(path, FileAccess.Read, FileShare.Read, FileMode.Open);
        pins.Add(file);
        Span<byte> bytes = stackalloc byte[33];
        if (file.ReadAtLeast(bytes, bytes.Length, false) != 32 ||
            Encoding.ASCII.GetString(bytes[..32]) != _identity.Value)
            throw new InvalidDataException("The media store has the wrong archive identity.");
    }

    private sealed class StorePins : IDisposable
    {
        private readonly List<IDisposable> _handles = [];

        internal void Add(IDisposable handle) => _handles.Add(handle);

        public void Dispose()
        {
            for (int index = _handles.Count - 1; index >= 0; index--)
                _handles[index].Dispose();
        }
    }
}

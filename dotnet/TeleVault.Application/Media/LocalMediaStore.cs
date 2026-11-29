using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using TeleVault.Platform;

namespace TeleVault.Worker.Storage;

internal sealed class LocalMediaStore : IBinaryStore
{
    private readonly ArchiveIdentity _identity;
    private readonly string _root;
    private readonly string _media;
    private readonly string _staging;
    private readonly string _originals;
    private readonly DriveInfo _volume;
    private readonly IArchiveFiles _files;
    private readonly Lock _originalGate = new();
    private readonly Dictionary<MediaObjectKey, int> _originalUsers = [];

    private LocalMediaStore(string root, ArchiveIdentity identity, IArchiveFiles files)
    {
        _root = root;
        _files = files;
        _identity = identity;
        _media = Path.Combine(root, "media");
        _staging = Path.Combine(_media, "staging");
        _originals = Path.Combine(_media, "originals");
        _volume = new DriveInfo(Path.GetPathRoot(root)!);
    }

    internal static LocalMediaStore Open(string root, ArchiveIdentity identity, bool create, IArchiveFiles files)
    {
        var store = new LocalMediaStore(files.LocalPath(root), identity, files);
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
        using var file = _files.OpenFile(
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
                using var empty = _files.OpenFile(staged, FileAccess.ReadWrite, FileShare.None, FileMode.CreateNew);
                empty.Flush(flushToDisk: true);
            }

            // Keep the staged file protected from writers through verification and rename.
            using var source = OpenOriginal(staged, manifest, FileShare.Read | FileShare.Delete);
            Verify(source, manifest);
            _files.TryPublish(staged, published);
        }

        using var destination = OpenOriginal(published, manifest);
        Verify(destination, manifest);
    }

    public void VerifyPublished(MediaManifest manifest)
    {
        using var use = HoldOriginalObject(manifest.Key);
        using var pins = Pin();
        using var file = OpenOriginal(Path.Combine(_originals, manifest.Key.Value), manifest);
        Verify(file, manifest);
    }

    public IPublishedOriginal OpenPublishedOriginal(MediaObjectKey key, long length)
    {
        var use = HoldOriginalObject(key);
        try
        {
            var pins = Pin();
            try
            {
                string path = Path.Combine(_originals, key.Value);
                return new PinnedOriginal(OpenOriginal(path, length), pins, use, path);
            }
            catch
            {
                pins.Dispose();
                throw;
            }
        }
        catch
        {
            use.Dispose();
            throw;
        }
    }

    public IDisposable HoldOriginalObject(MediaObjectKey key)
    {
        lock (_originalGate)
            _originalUsers[key] = checked(_originalUsers.GetValueOrDefault(key) + 1);
        return new OriginalUse(this, key);
    }

    private void ReleaseOriginalObject(MediaObjectKey key)
    {
        lock (_originalGate)
        {
            int remaining = _originalUsers[key] - 1;
            if (remaining == 0)
                _originalUsers.Remove(key);
            else
                _originalUsers[key] = remaining;
        }
    }

    public OriginalFileRemoval DeleteRetiredOriginal(MediaObjectKey key)
    {
        lock (_originalGate)
        {
            if (_originalUsers.ContainsKey(key))
                return default;
            using var pins = Pin();
            int paths = 0;
            long bytes = 0;
            foreach (string directory in new[] { _originals, _staging })
            {
                string path = Path.Combine(directory, key.Value);
                try
                {
                    using var file = _files.OpenFile(path, FileAccess.Read, FileShare.Read | FileShare.Delete, FileMode.Open);
                    long length = file.Length;
                    File.Delete(path);
                    paths++;
                    bytes += length;
                }
                catch (FileNotFoundException) { }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                { return new(false, paths, bytes); }
            }
            return new(true, paths, bytes);
        }
    }

    public void DeleteErasedObject(MediaObjectKey key)
    {
        lock (_originalGate)
        {
            if (_originalUsers.ContainsKey(key))
                throw new IOException("The original is still in use.");
            using var pins = Pin();
            File.Delete(Path.Combine(_staging, key.Value));
            File.Delete(Path.Combine(_originals, key.Value));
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
            using var empty = _files.OpenFile(staged, FileAccess.ReadWrite, FileShare.None, FileMode.CreateNew);
            empty.Flush(flushToDisk: true);
        }

        using var file = _files.OpenFile(staged, FileAccess.Read, FileShare.Read | FileShare.Delete, FileMode.Open);
        if (file.Length != length)
            throw new InvalidDataException("The staged file changed length before publication.");
        _files.TryPublish(staged, original);
    }

    public void VerifyTransferChunk(MediaObjectKey key, long length, MediaChunk? chunk, bool published)
    {
        using var pins = Pin();
        string path = Path.Combine(published ? _originals : _staging, key.Value);
        if (!published && length == 0 && !File.Exists(path))
            return;

        using var file = _files.OpenFile(path, FileAccess.Read, FileShare.Read, FileMode.Open);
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

        using var file = _files.OpenFile(staged, FileAccess.Read, FileShare.Read, FileMode.Open);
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

        using var file = OpenPublishedOriginal(manifest.Key, manifest.Length);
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
                file.ReadVerified(chunk, buffer);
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

    private FileStream OpenOriginal(string path, MediaManifest manifest, FileShare share = FileShare.Read) =>
        OpenOriginal(path, manifest.Length, share);

    private FileStream OpenOriginal(string path, long length, FileShare share = FileShare.Read)
    {
        var file = _files.OpenFile(path, FileAccess.Read, share, FileMode.Open);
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

    private sealed class OriginalUse(LocalMediaStore store, MediaObjectKey key) : IDisposable
    {
        private LocalMediaStore? _store = store;

        public void Dispose() => Interlocked.Exchange(ref _store, null)?.ReleaseOriginalObject(key);
    }

    private sealed class PinnedOriginal(FileStream file, StorePins pins, IDisposable use, string path) : ILocalPublishedOriginal
    {
        public string ManagedPath => path;

        public void ReadVerified(MediaChunk chunk, Span<byte> destination) => ReadVerifiedChunk(file, chunk, destination);

        public void Dispose()
        {
            try { file.Dispose(); }
            finally
            {
                try { pins.Dispose(); }
                finally { use.Dispose(); }
            }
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
                pins.Add(_files.PinDirectory(parent));

            pins.Add(_files.PinDirectory(Path.Combine(_root, "database")));
            PinMarker(pins, Path.Combine(_root, "database", "store.id"), create: false);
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

    private uint PinMediaDirectory(StorePins pins, string path, bool create)
    {
        if (create)
            Directory.CreateDirectory(path);
        var handle = _files.PinDirectory(path);
        pins.Add(handle);
        return handle.Volume;
    }

    private void PinMarker(StorePins pins, string path, bool create)
    {
        if (create && !File.Exists(path))
        {
            string temporary = path + "." + MediaObjectKey.Create().Value;
            try
            {
                using (var marker = _files.OpenFile(temporary, FileAccess.ReadWrite, FileShare.None, FileMode.CreateNew))
                {
                    marker.Write(Encoding.ASCII.GetBytes(_identity.Value));
                    marker.Flush(flushToDisk: true);
                }
                _files.TryPublish(temporary, path);
            }
            finally
            {
                File.Delete(temporary);
            }
        }

        var file = _files.OpenFile(path, FileAccess.Read, FileShare.Read, FileMode.Open);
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

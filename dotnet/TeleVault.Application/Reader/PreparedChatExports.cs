using System.Buffers;
using TeleVault.Contracts;
using TeleVault.Worker.Browser;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Application;

internal sealed class PreparedChatExports : IDisposable
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    private readonly ChatExportWriter _writer;
    private readonly string _directory;
    private readonly TimeProvider _clock;
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, OpenChatExport> _ready = [];
    private readonly Dictionary<AccountArchive, int> _inUse = [];
    private readonly HashSet<AccountArchive> _fileMaintenance = [];
    private readonly SemaphoreSlim _slots = new(2, 2);
    private readonly CancellationTokenSource _stopped = new();
    private readonly CancellationToken _stopping;
    private int _disposed;

    internal PreparedChatExports(ChatExportWriter writer, string dataDirectory, TimeProvider? clock = null)
    {
        _writer = writer;
        _clock = clock ?? TimeProvider.System;
        _stopping = _stopped.Token;
        _directory = Path.Combine(Path.GetFullPath(dataDirectory), "viewer-exports");
        var folder = Directory.CreateDirectory(_directory);
        if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("The Viewer export folder must be a local directory.");
        foreach (var path in Directory.EnumerateFiles(_directory, "*.partial"))
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _))
                File.Delete(path);
    }

    internal ChatExportOptions Options(Principal grant, AccountArchive scope, long chat) => _writer.Options(grant, scope, chat);

    internal ChatExportReceipt Stage(Principal grant, AccountArchive scope, long chat, ChatExportSelection selection, CancellationToken cancellation)
    {
        ChatExportWriter.Authorize(grant, scope);
        _stopping.ThrowIfCancellationRequested();
        lock (_gate)
        {
            EnsureAvailable(scope);
            if (!_slots.Wait(0))
                throw new BrowserAccessCapacityException();
            AddUse(scope);
        }
        var id = Guid.NewGuid();
        PrincipalStreamLease? lease = null;
        FileStream? staged = null;
        bool transferred = false;
        try
        {
            lease = grant.OpenStream();
            using var interrupted = CancellationTokenSource.CreateLinkedTokenSource(cancellation, lease.Revoked, _stopping);
            staged = ChatExportWriter.OpenStagingFile(_directory, id);
            _writer.Write(grant, scope, chat, selection, staged, interrupted.Token, _directory);
            staged.Flush();
            staged.Position = 0;
            string extension = selection.Format == ChatExportFormat.HtmlZip ? "zip" : "json";
            var receipt = new ChatExportReceipt(id, FormattableString.Invariant($"chat-{chat}.{extension}"), staged.Length, selection.Format);
            ChatExportWriter.Authorize(grant, scope);
            OpenChatExport prepared;
            lock (_gate)
            {
                interrupted.Token.ThrowIfCancellationRequested();
                prepared = new OpenChatExport(scope, chat, grant, lease, staged, receipt, _clock.GetUtcNow() + Lifetime, _slots, _stopping);
                _ready.Add(id, prepared);
                transferred = true;
            }
            _ = RemoveWhenExpiredAsync(prepared);
            return receipt;
        }
        catch (OperationCanceledException) when (lease?.Revoked.IsCancellationRequested == true)
        {
            throw new BrowserAccessExpiredException();
        }
        finally
        {
            try
            {
                if (!transferred)
                {
                    try { staged?.Dispose(); }
                    finally
                    {
                        lease?.Dispose();
                        _slots.Release();
                    }
                }
            }
            finally { EndUse(scope); }
        }
    }

    internal OpenChatExport Take(Principal grant, AccountArchive scope, long chat, Guid id)
    {
        ChatExportWriter.Authorize(grant, scope);
        OpenChatExport entry;
        lock (_gate)
        {
            EnsureAvailable(scope);
            entry = Find(grant, scope, chat, id);
            _ready.Remove(id);
            AddUse(scope);
            entry.Released = () => EndUse(scope);
        }
        try
        {
            ChatExportWriter.Authorize(entry.Creator, scope);
            return entry;
        }
        catch
        {
            entry.Dispose();
            throw;
        }
    }

    internal void Check(Principal grant, AccountArchive scope, long chat, Guid id)
    {
        ChatExportWriter.Authorize(grant, scope);
        Principal creator;
        lock (_gate)
            creator = Find(grant, scope, chat, id).Creator;
        ChatExportWriter.Authorize(creator, scope);
    }

    internal void Discard(Principal grant, AccountArchive scope, long chat, Guid id)
    {
        using var export = Take(grant, scope, chat, id);
    }

    internal T DuringArchiveFileMaintenance<T>(AccountArchive scope, Func<T> maintain)
    {
        lock (_gate)
        {
            if (_inUse.ContainsKey(scope) || !_fileMaintenance.Add(scope))
                throw new TelegramAccountConflictException();
        }
        try { return maintain(); }
        finally { lock (_gate) _fileMaintenance.Remove(scope); }
    }

    internal void DiscardForErasedArchive(AccountArchive scope)
    {
        OpenChatExport[] matches;
        lock (_gate)
        {
            matches = _ready.Values.Where(entry => entry.Scope == scope).ToArray();
            foreach (var entry in matches)
                _ready.Remove(entry.Receipt.Id);
        }
        foreach (var entry in matches)
            entry.Dispose();
    }

    private void EnsureAvailable(AccountArchive scope)
    {
        if (_fileMaintenance.Contains(scope))
            throw new TelegramAccountConflictException();
    }

    private void AddUse(AccountArchive scope) => _inUse[scope] = _inUse.GetValueOrDefault(scope) + 1;

    private void EndUse(AccountArchive scope)
    {
        lock (_gate)
        {
            if (_inUse[scope] == 1)
                _inUse.Remove(scope);
            else
                _inUse[scope]--;
        }
    }

    private OpenChatExport Find(Principal grant, AccountArchive scope, long chat, Guid id)
    {
        if (!_ready.TryGetValue(id, out var found) || found.Scope != scope || found.Chat != chat ||
            found.Creator.ApplicationUser != grant.ApplicationUser || found.Expires <= _clock.GetUtcNow())
            throw new KeyNotFoundException("The requested export is unavailable.");
        return found;
    }

    private async Task RemoveWhenExpiredAsync(OpenChatExport entry)
    {
        if (entry.IsClosed)
            return;
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(entry.Revoked, entry.Closed, _stopping);
        try { await Task.Delay(Lifetime, _clock, canceled.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (canceled.IsCancellationRequested) { }
        finally
        {
            bool removed;
            lock (_gate)
                removed = _ready.Remove(entry.Receipt.Id);
            if (removed)
                entry.Dispose();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _stopped.Cancel();
        OpenChatExport[] abandoned;
        lock (_gate)
        {
            abandoned = _ready.Values.ToArray();
            _ready.Clear();
        }
        foreach (var entry in abandoned)
            entry.Dispose();
        _stopped.Dispose();
    }

    internal sealed class OpenChatExport : IDisposable
    {
        private readonly FileStream _file;
        private readonly PrincipalStreamLease _lease;
        private readonly SemaphoreSlim _slots;
        private readonly CancellationToken _stopping;
        private readonly CancellationTokenSource _closed = new();
        private int _disposed;

        internal OpenChatExport(AccountArchive scope, long chat, Principal creator, PrincipalStreamLease lease,
            FileStream file, ChatExportReceipt receipt, DateTimeOffset expires, SemaphoreSlim slots, CancellationToken stopping)
        {
            Scope = scope;
            Chat = chat;
            Creator = creator;
            _lease = lease;
            _file = file;
            Receipt = receipt;
            Expires = expires;
            _slots = slots;
            _stopping = stopping;
            Closed = _closed.Token;
        }

        internal AccountArchive Scope { get; }
        internal long Chat { get; }
        internal Principal Creator { get; }
        internal ChatExportReceipt Receipt { get; }
        internal DateTimeOffset Expires { get; }
        internal CancellationToken Revoked => _lease.Revoked;
        internal CancellationToken Closed { get; }
        internal bool IsClosed => Volatile.Read(ref _disposed) != 0;
        internal Action? Released { private get; set; }

        internal async Task DeliverAsync(Principal grant, Stream output, CancellationToken cancellation)
        {
            using var download = grant.OpenStream();
            using var stopped = CancellationTokenSource.CreateLinkedTokenSource(cancellation, Revoked, download.Revoked, _stopping);
            byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                for (long remaining = Receipt.Length; remaining > 0;)
                {
                    stopped.Token.ThrowIfCancellationRequested();
                    ChatExportWriter.Authorize(Creator, Scope);
                    ChatExportWriter.Authorize(grant, Scope);
                    int read = await _file.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), stopped.Token);
                    if (read == 0)
                        throw new EndOfStreamException("The prepared export ended prematurely.");
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopped.Token);
                    deadline.CancelAfter(TimeSpan.FromSeconds(15));
                    await output.WriteAsync(buffer.AsMemory(0, read), deadline.Token);
                    remaining -= read;
                }
                stopped.Token.ThrowIfCancellationRequested();
                ChatExportWriter.Authorize(Creator, Scope);
                ChatExportWriter.Authorize(grant, Scope);
            }
            finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            try
            {
                _closed.Cancel();
                _file.Dispose();
            }
            finally
            {
                try
                {
                    _closed.Dispose();
                    _lease.Dispose();
                    _slots.Release();
                }
                finally { Released?.Invoke(); }
            }
        }
    }
}

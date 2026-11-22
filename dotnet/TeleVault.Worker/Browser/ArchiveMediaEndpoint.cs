using TeleVault.Contracts;
using System.Buffers;
using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Browser;

/// <summary>Serves verified archive bytes through the existing authorized media contract.</summary>
internal sealed class ArchiveMediaEndpoint(SqliteArchiveMetadata archive, IBinaryStore store, OwnerBrowserAccess access)
{
    private readonly SemaphoreSlim _streams = new(4);
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(15);

    internal void Map(WebApplication app) => app.MapMethods("/api/v1/accounts/{account:long}/media/{media:long}",
        [HttpMethods.Get, HttpMethods.Head], OpenAsync)
        .WithName("ReadArchivedOriginal").WithSummary("Read a verified original or single byte range");

    private async Task OpenAsync(HttpContext context, long account, long media, CancellationToken cancellationToken)
    {
        var request = context.Request;
        var grant = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
        var scope = new AccountArchive(grant.Workspace, account);
        var revision = new MediaRevisionId(media);
        bool preview = WantsPreview(request);
        var original = archive.ReadReaderOriginal(scope, revision);
        grant.Admit(() => true);
        if (original is null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        string etag = "\"" + Convert.ToHexStringLower(original.Digest.AsSpan()) + "\"";
        if (!TryReadRange(request.Headers, original.Length, etag, out var selected))
        {
            context.Response.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
            context.Response.Headers.ContentRange = FormattableString.Invariant($"bytes */{original.Length}");
            context.Response.Headers.AcceptRanges = "bytes";
            return;
        }

        if (!_streams.Wait(0))
            throw new BrowserAccessCapacityException();
        try
        {
            using var active = grant.OpenStream();
            using var stopped = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, active.Revoked);
            try
            {
                using var file = OpenOriginal(scope, revision, original);
                var range = selected ?? new ByteRange(0, original.Length);
                if (HttpMethods.IsHead(request.Method) || range.Start == range.End)
                {
                    grant.Admit(() => SetHeaders(context.Response, original, selected, etag, preview));
                    return;
                }
                await StreamAsync(context, grant, scope, revision, original, file, range, selected, etag, preview, stopped.Token);
            }
            catch (OriginalIntegrityException)
            {
                if (context.Response.HasStarted)
                    context.Abort();
                else
                    context.Response.StatusCode = StatusCodes.Status409Conflict;
            }
            catch (OperationCanceledException) when (stopped.IsCancellationRequested)
            {
                if (context.Response.HasStarted || cancellationToken.IsCancellationRequested)
                    context.Abort();
                else
                {
                    context.Response.ContentLength = null;
                    context.Response.ContentType = null;
                    context.Response.Headers.Remove(HeaderNames.ContentDisposition);
                    context.Response.Headers.Remove(HeaderNames.ETag);
                    context.Response.Headers.Remove(HeaderNames.ContentRange);
                    context.Response.Headers.Remove(HeaderNames.AcceptRanges);
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                }
            }
            catch (Exception error) when (context.Response.HasStarted &&
                error is IOException or TimeoutException or BrowserAccessExpiredException)
            {
                context.Abort();
            }
        }
        finally
        {
            _streams.Release();
        }
    }

    private IPublishedOriginal OpenOriginal(AccountArchive scope, MediaRevisionId revision, ReaderOriginal original)
    {
        try { return store.OpenPublishedOriginal(original.Key, original.Length); }
        catch (Exception error) when (error is FileNotFoundException or InvalidDataException)
        {
            archive.MarkOriginalDamaged(scope, revision);
            throw new OriginalIntegrityException();
        }
    }

    private async Task StreamAsync(HttpContext context, Principal grant, AccountArchive scope, MediaRevisionId revision,
        ReaderOriginal original, IPublishedOriginal file, ByteRange range, ByteRange? selected, string etag, bool preview,
        CancellationToken cancellationToken)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(MediaChunk.MaximumLength);
        try
        {
            long offset = range.Start;
            while (offset < range.End)
            {
                cancellationToken.ThrowIfCancellationRequested();
                grant.Admit(() => true);
                var chunk = ReadBlock(scope, revision, original, file, offset, buffer);
                int skip = checked((int)(offset - chunk.Offset));
                int count = (int)Math.Min(range.End - offset, chunk.Length - skip);
                if (offset == range.Start)
                    grant.Admit(() => SetHeaders(context.Response, original, selected, etag, preview));
                else
                    grant.Admit(() => true);
                await WriteBlockAsync(context.Response, buffer.AsMemory(skip, count), cancellationToken);
                offset += count;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    private MediaChunk ReadBlock(AccountArchive scope, MediaRevisionId revision, ReaderOriginal original, IPublishedOriginal file,
        long offset, Span<byte> buffer)
    {
        try
        {
            var chunk = archive.ReadReaderOriginalChunk(scope, revision, original, offset);
            file.ReadVerified(chunk, buffer);
            return chunk;
        }
        catch (Exception error) when (error is FileNotFoundException or EndOfStreamException or InvalidDataException)
        {
            archive.MarkOriginalDamaged(scope, revision);
            throw new OriginalIntegrityException();
        }
    }

    private static async Task WriteBlockAsync(HttpResponse response, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(WriteTimeout);
        try
        {
            await response.Body.WriteAsync(bytes, deadline.Token);
            await response.Body.FlushAsync(deadline.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The browser stopped accepting original bytes.");
        }
    }

    private static bool SetHeaders(HttpResponse response, ReaderOriginal original, ByteRange? range, string etag, bool preview)
    {
        string? mime = preview ? original.Preview?.Mime() : null;
        response.StatusCode = range.HasValue ? StatusCodes.Status206PartialContent : StatusCodes.Status200OK;
        response.Headers.AcceptRanges = "bytes";
        response.Headers.ETag = etag;
        response.Headers.ContentDisposition = Disposition(mime is not null, original.FileName);
        response.ContentType = mime ?? "application/octet-stream";
        response.ContentLength = range is { } part ? part.End - part.Start : original.Length;
        if (range is { } selected)
            response.Headers.ContentRange = FormattableString.Invariant($"bytes {selected.Start}-{selected.End - 1}/{original.Length}");
        return true;
    }

    private static string Disposition(bool inline, string? fileName)
    {
        var disposition = new ContentDispositionHeaderValue(inline ? "inline" : "attachment") { FileName = "original" };
        if (fileName is null)
            return disposition.ToString();
        string leaf = fileName[(Math.Max(fileName.LastIndexOf('/'), fileName.LastIndexOf('\\')) + 1)..];
        string name = string.Concat(leaf.EnumerateRunes().Where(rune => !Rune.IsControl(rune)).Take(100).Select(rune => rune.ToString())).Trim();
        if (name is not ("" or "." or ".."))
            disposition.FileNameStar = name;
        return disposition.ToString();
    }

    private static bool WantsPreview(HttpRequest request)
    {
        if (request.Query.Count == 0)
            return false;
        if (request.Query.Count == 1 && request.Query["preview"] is { Count: 1 } preview && preview[0] == "1")
            return true;
        throw new ArgumentException("Invalid original preview option.");
    }

    private static bool TryReadRange(IHeaderDictionary headers, long length, string etag, out ByteRange? range)
    {
        range = null;
        var values = headers.Range;
        if (values.Count == 0)
            return true;
        if (values.Count != 1)
            return false;
        if (headers.ContainsKey(HeaderNames.IfRange) &&
            (headers.IfRange.Count != 1 || !string.Equals(headers.IfRange[0], etag, StringComparison.Ordinal)))
            return true;
        if (length == 0 || values[0] is not { } text || !text.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
            return false;

        var interval = text.AsSpan(6);
        int dash = interval.IndexOf('-');
        if (dash < 0)
            return false;
        var first = interval[..dash];
        var last = interval[(dash + 1)..];
        if (first.IsEmpty)
        {
            if (!Unsigned(last, out ulong suffix) || suffix == 0)
                return false;
            range = new ByteRange(length - (long)Math.Min(suffix, (ulong)length), length);
            return true;
        }
        if (!Unsigned(first, out ulong start) || start >= (ulong)length)
            return false;
        ulong end = (ulong)length;
        if (!last.IsEmpty)
        {
            if (!Unsigned(last, out ulong inclusive))
                return false;
            end = inclusive >= end ? end : inclusive + 1;
        }
        if (start >= end)
            return false;
        range = new ByteRange((long)start, (long)end);
        return true;
    }

    private static bool Unsigned(ReadOnlySpan<char> text, out ulong result) =>
        ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out result);

    private readonly record struct ByteRange(long Start, long End);
    private sealed class OriginalIntegrityException : IOException;
}

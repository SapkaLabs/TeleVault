using TeleVault.Worker.Storage;

namespace TeleVault.Application;

/// <summary>Counts the actual ZIP bytes, including entry descriptors and the central directory.</summary>
internal sealed class LimitedZipOutput(Stream output, long limit) : Stream
{
    private long _written;

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => output.CanWrite;
    public override long Length => _written;
    public override long Position { get => _written; set => throw new NotSupportedException(); }

    public override void Flush() => output.Flush();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length > limit - _written)
            throw new ChatExportLimitException(FormattableString.Invariant(
                $"The offline ZIP exceeds the {limit:N0}-byte size limit. Narrow the date range or media selection."));
        output.Write(buffer);
        _written += buffer.Length;
    }
}

// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

namespace StorageFerry.Core.Services;

/// <summary>
/// A stream that gives at most a number of bytes in all, wherever in the source they are read; more is an
/// <see cref="InvalidDataException"/>. For a reader that would go through as much of a forged file as the file says
/// (docs/rozbor_m4c.md, 11, answer 7). The source is closed with it.
/// </summary>
internal sealed class CappedReadStream(Stream source, long maxBytes) : Stream
{
    private long _read;

    public override bool CanRead => true;

    public override bool CanSeek => source.CanSeek;

    public override bool CanWrite => false;

    public override long Length => source.Length;

    public override long Position
    {
        get => source.Position;
        set => source.Position = value;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (_read >= maxBytes && buffer.Length > 0)
            throw new InvalidDataException("More would have to be read than is allowed.");

        var read = source.Read(buffer[..(int)Math.Min(buffer.Length, maxBytes - _read)]);
        _read += read;
        return read;
    }

    public override long Seek(long offset, SeekOrigin origin) => source.Seek(offset, origin);

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            source.Dispose();
        base.Dispose(disposing);
    }
}

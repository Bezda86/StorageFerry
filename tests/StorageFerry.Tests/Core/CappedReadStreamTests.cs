// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Services;

namespace StorageFerry.Tests.Core;

/// <summary>The limit of what is read from a document of somebody else (docs/rozbor_m4c.md, 11, answer 7).</summary>
public sealed class CappedReadStreamTests
{
    [Fact]
    public void GivesTheBytesOfTheSource_FromAnyPlace()
    {
        using var stream = new CappedReadStream(new MemoryStream([1, 2, 3, 4, 5, 6]), maxBytes: 100);
        var buffer = new byte[4];

        stream.Seek(-2, SeekOrigin.End);
        Assert.Equal(2, stream.Read(buffer, 0, 4));
        Assert.Equal(new byte[] { 5, 6, 0, 0 }, buffer);
        Assert.Equal(0, stream.Read(buffer, 0, 4));
        stream.Position = 1;
        Assert.Equal(3, stream.Read(buffer, 1, 3));
        Assert.Equal(new byte[] { 5, 2, 3, 4 }, buffer);
        Assert.Equal((6L, 4L, true, false), (stream.Length, stream.Position, stream.CanSeek, stream.CanWrite));
    }

    /// <summary>What was read counts wherever it was, also when the same bytes are read again; the source is never asked for more.</summary>
    [Fact]
    public void MoreThanTheLimit_IsRefused()
    {
        var source = new MemoryStream(new byte[100]);
        using var stream = new CappedReadStream(source, maxBytes: 10);
        var buffer = new byte[8];

        Assert.Equal(8, stream.Read(buffer, 0, 8));
        stream.Position = 0;
        Assert.Equal(2, stream.Read(buffer, 0, 8));
        Assert.Equal(2, source.Position);
        Assert.Throws<InvalidDataException>(() => stream.Read(buffer, 0, 8));
        Assert.Equal(2, source.Position);
    }

    [Fact]
    public void ClosesTheSource()
    {
        var source = new MemoryStream([1]);

        new CappedReadStream(source, maxBytes: 10).Dispose();

        Assert.False(source.CanRead);
    }
}

// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Text;

namespace StorageFerry.Tests.TestSupport;

/// <summary>A file of the application that another program has open: alone, or just writing it with others allowed to read.</summary>
internal sealed class HeldFile : IDisposable
{
    private readonly FileStream _stream;

    private HeldFile(FileStream stream) => _stream = stream;

    /// <summary>Nobody else can open the file.</summary>
    public static HeldFile Alone(string path) => new(new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None));

    /// <summary>The program has written this much of the file and keeps it open; the others may read and write it too.</summary>
    public static HeldFile Writing(string path, string content)
    {
        var stream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        var file = new HeldFile(stream);
        file.Write(content);
        return file;
    }

    public void Write(string content)
    {
        _stream.Write(Encoding.UTF8.GetBytes(content));
        _stream.Flush();
    }

    public void Dispose() => _stream.Dispose();
}

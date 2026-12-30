// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

namespace StorageFerry.Core.Services;

/// <summary>
/// The folder of the temporary files of the application on this computer (%TEMP%\StorageFerry; in the tests a folder of
/// the TempWorkspace): the version read from the server during a download and the snapshot of the working copy during an
/// upload (docs/rozbor_m3.md, 3 and 4.1). Only one instance of the application runs, so whatever lies there at the start
/// of an operation is a leftover of an interrupted one and is deleted (6.2 B, approved 30 November 2026).
/// </summary>
internal sealed class LocalTemp(string folder)
{
    public string Folder { get; } = folder;

    /// <summary>Creates the folder and deletes the temporary files of the application that are left in it.</summary>
    public void Prepare()
    {
        Directory.CreateDirectory(Folder);
        foreach (var file in Directory.EnumerateFiles(Folder))
        {
            if (TempFiles.IsTempFileName(Path.GetFileName(file)))
                FileWriting.TryDeleteOwn(file);
        }
    }

    /// <summary>Copies the file (read with shared access) with its mark into a new temporary file of this folder; the copies made of it have the mark from here.</summary>
    public async Task<WrittenTemp> CopyInAsync(string source, WriteSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var path = Path.Combine(Folder, TempFiles.NameFor(Path.GetFileName(source)));
        var mark = await settings.Marks.OfAsync(source, Folder, cancellationToken).ConfigureAwait(false);
        await using var input = FileOps.OpenShared(source, useAsync: true);

        // Without the log: what stays in this folder the next operation deletes by itself.
        return await FileWriting.WriteNewAsync(input, path, File.GetLastWriteTimeUtc(source), mark, settings.NoProgress, log: null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The SHA-256 of the temporary file read back must be the one computed while it was written.</summary>
    public static Task VerifyAsync(WrittenTemp temp, TimeSpan noProgress, CancellationToken cancellationToken) =>
        FileWriting.VerifyAsync(temp.Path, temp.Hash, noProgress, cancellationToken);

    /// <summary>Deletes a temporary file of this folder; a failure only leaves it for the next operation.</summary>
    public static void Discard(WrittenTemp? temp)
    {
        if (temp is not null)
            FileWriting.TryDeleteOwn(temp.Path);
    }
}

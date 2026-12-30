// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using StorageFerry.Core.Models;
using StorageFerry.Localization;

namespace StorageFerry.Core.Services;

/// <summary>
/// The writes to the company server in one managed folder (CLAUDE.md, rules 1 and 2; docs/rozbor_m3b.md, 7.3 and 17).
/// Only the upload creates it, after the confirmation of the user – a test of the source code checks that. It writes only
/// under the managed folder on the server and never the folder itself: a subfolder of one level (its parent must exist,
/// so neither the managed nor the main folder is ever created), a temporary file next to its target, the rename of the
/// temporary file onto the target – with or without the overwrite – and the deletion of its own temporary file. Nothing
/// else is ever deleted or moved. Nothing is written through a link: before each write the managed folder and the
/// subfolders down to the target are looked at (rule 10). A file that is never transferred is refused (rule 11). The
/// order, the checks right before the write and the attempts belong to the upload.
/// </summary>
internal sealed class ServerFolderWriter
{
    private readonly AppLog _log;
    private readonly WriteSettings _settings;
    private readonly LinkGuard _links;

    public ServerFolderWriter(FolderCheckItem item, AppLog log, WriteSettings settings)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!item.HasValidPaths)
            throw new ArgumentException("The folders of the group cannot be derived.", nameof(item));

        Folder = PathRules.Normalize(item.ServerFolder!);
        _log = log;
        _settings = settings;
        _links = new LinkGuard(item.ServerMainFolder!, settings);
    }

    /// <summary>The managed folder on the server.</summary>
    public string Folder { get; }

    /// <summary>
    /// The file is transferred, otherwise <see cref="NotTransferredException"/> (CLAUDE.md, rule 11); every write of a file
    /// asks by itself, the upload also before it creates the subfolders for the file.
    /// </summary>
    public void EnsureTransferred(string target) => TransferRules.EnsureFile(Folder, target);

    /// <summary>
    /// Creates one subfolder of the managed folder – the folder above it must exist, otherwise Windows refuses and nothing
    /// is created. Each created folder goes to the log (docs/rozbor_m3b.md, 10). Returns false when it was there already.
    /// </summary>
    public async Task<bool> CreateSubfolderAsync(string path, CancellationToken cancellationToken)
    {
        Guard(path);
        TransferRules.EnsureFolder(Folder, path);
        _settings.Checkpoint?.Invoke(OperationPoint.FolderCreate, path);
        await _links.EnsureNoLinkAsync(path, cancellationToken).ConfigureAwait(false);
        if (!FileWriting.CreateSingleFolder(path))
            return false;

        _log.Info(TextFormat.Format(Strings.Log_FolderCreated, PathRules.Normalize(path)));
        return true;
    }

    /// <summary>The copy on the PC, read with shared access, into a new temporary file next to the target on the server with the mark and the time of the copy.</summary>
    public async Task<WrittenTemp> WriteTempAsync(string source, string target, DateTime lastWriteUtc, CancellationToken cancellationToken)
    {
        Guard(target);
        EnsureTransferred(target);
        var temporary = TempFiles.PathNextTo(target);
        var mark = await _settings.Marks.OfAsync(source, Folder, cancellationToken).ConfigureAwait(false);
        WrittenTemp written;
        await using (var input = FileOps.OpenShared(source, useAsync: true))
        {
            await _links.EnsureNoLinkAsync(Path.GetDirectoryName(target)!, cancellationToken).ConfigureAwait(false);
            written = await FileWriting.WriteNewAsync(input, temporary, lastWriteUtc, mark, _settings.NoProgress, _log, cancellationToken).ConfigureAwait(false);
        }
        StepIn(temporary);
        return written;
    }

    /// <summary>The SHA-256 of the temporary file read back from the server.</summary>
    public Task VerifyAsync(WrittenTemp temporary, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(temporary);
        Guard(temporary.Path);
        return FileWriting.VerifyAsync(temporary.Path, temporary.Hash, _settings.NoProgress, cancellationToken);
    }

    /// <summary>
    /// Renames the temporary file onto the target next to it: a new file without the overwrite – a file of a colleague that
    /// appeared meanwhile is never replaced –, a changed one with it. Whole or not at all.
    /// </summary>
    public async Task CommitAsync(WrittenTemp temporary, string target, bool overwrite, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(temporary);
        Guard(temporary.Path);
        Guard(target);
        EnsureTransferred(target);
        if (!string.Equals(Path.GetDirectoryName(PathRules.Normalize(temporary.Path)), Path.GetDirectoryName(PathRules.Normalize(target)), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"The temporary file does not lie next to the target: {temporary.Path}"));

        await _links.EnsureNoLinkAsync(Path.GetDirectoryName(target)!, cancellationToken).ConfigureAwait(false);
        FileWriting.Rename(temporary.Path, target, overwrite);
    }

    /// <summary>Deletes a temporary file of this upload; when it cannot be deleted, the log says where it is.</summary>
    public bool TryDelete(WrittenTemp? temporary)
    {
        if (temporary is null || FileWriting.TryDeleteOwn(temporary.Path))
            return true;

        _log.Warning(TextFormat.Format(Strings.Log_TempNotDeleted, temporary.Path));
        return false;
    }

    /// <summary>The test point after a temporary file was written; when a test makes it fail, the file is deleted again.</summary>
    private void StepIn(string temporary)
    {
        try
        {
            _settings.Checkpoint?.Invoke(OperationPoint.TempWritten, temporary);
        }
        catch
        {
            FileWriting.TryDeleteOwn(temporary);
            throw;
        }
    }

    /// <summary>Every write lies under the managed folder on the server and is not the folder itself (CLAUDE.md, rule 2).</summary>
    private void Guard(string path)
    {
        var normalized = PathRules.Normalize(path);
        if (!normalized.StartsWith(Folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"A write outside the managed folder on the server was refused: {path}"));
    }
}

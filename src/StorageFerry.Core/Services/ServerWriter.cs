// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Localization;

namespace StorageFerry.Core.Services;

/// <summary>
/// The only writes to the company server (CLAUDE.md, rules 1 and 2; docs/rozbor_m3.md, 4.1 and 7.2). Only
/// <see cref="ServerSyncService"/> creates it, in the upload after the confirmation of the user – a test of the source
/// code checks that. It writes only these files of one managed file: the folder Backup in the main folder (only it,
/// never the main folder), temporary files directly in the main folder, the rename of a temporary file into the Backup
/// (never over a file) and the rename onto the file itself. Nothing goes into a Backup that is a link (rule 10); the main
/// folder may be one, it is the path from Settings. The order, the checks right before the write and the attempts belong
/// to the upload.
/// </summary>
internal sealed class ServerWriter
{
    private readonly AppLog _log;
    private readonly WriteSettings _settings;
    private readonly LinkGuard _links;

    public ServerWriter(CheckItem item, AppLog log, WriteSettings settings)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!item.HasValidPaths)
            throw new ArgumentException("The folders of the group cannot be derived.", nameof(item));

        MainFolder = item.ServerFolder!;
        BackupFolder = item.ServerBackupFolder!;
        Target = item.ServerFile!;
        _log = log;
        _settings = settings;
        _links = new LinkGuard(MainFolder, settings);
    }

    public string MainFolder { get; }

    public string BackupFolder { get; }

    /// <summary>The managed file on the server.</summary>
    public string Target { get; }

    /// <summary>The folder Backup on the server is no link, otherwise <see cref="LinkedFolderException"/>; it may be missing.</summary>
    public Task EnsureBackupIsNoLinkAsync(CancellationToken cancellationToken) => _links.EnsureNoLinkAsync(BackupFolder, cancellationToken);

    /// <summary>Creates the folder Backup on the server when it is missing – only it; returns true when it was created.</summary>
    public async Task<bool> EnsureBackupFolderAsync(CancellationToken cancellationToken)
    {
        await EnsureBackupIsNoLinkAsync(cancellationToken).ConfigureAwait(false);
        if (Directory.Exists(BackupFolder))
            return false;

        _settings.Checkpoint?.Invoke(OperationPoint.FolderCreate, BackupFolder);
        if (!FileWriting.CreateSingleFolder(BackupFolder))
            return false;

        _log.Info(TextFormat.Format(Strings.Log_FolderCreated, BackupFolder));
        return true;
    }

    /// <summary>The file on the server, read with shared access, into a new temporary file next to it with the mark and the time of this version.</summary>
    public async Task<WrittenTemp> CopyCurrentToTempAsync(DateTime lastWriteUtc, CancellationToken cancellationToken)
    {
        var temporary = TempFiles.PathNextTo(Target);
        var mark = await _settings.Marks.OfAsync(Target, MainFolder, cancellationToken).ConfigureAwait(false);
        WrittenTemp written;
        await using (var input = FileOps.OpenShared(Target, useAsync: true))
            written = await FileWriting.WriteNewAsync(input, temporary, lastWriteUtc, mark, _settings.NoProgress, _log, cancellationToken).ConfigureAwait(false);
        StepIn(temporary);
        return written;
    }

    /// <summary>The new version from the snapshot of the working copy into a new temporary file next to the target, with the mark and the time of the working copy.</summary>
    public async Task<WrittenTemp> WriteNewVersionAsync(string snapshot, DateTime lastWriteUtc, CancellationToken cancellationToken)
    {
        var temporary = TempFiles.PathNextTo(Target);
        var mark = await _settings.Marks.OfAsync(snapshot, MainFolder, cancellationToken).ConfigureAwait(false);
        WrittenTemp written;
        await using (var input = FileOps.OpenShared(snapshot, useAsync: true))
            written = await FileWriting.WriteNewAsync(input, temporary, lastWriteUtc, mark, _settings.NoProgress, _log, cancellationToken).ConfigureAwait(false);
        StepIn(temporary);
        return written;
    }

    /// <summary>The SHA-256 of the temporary file read back from the server (docs/rozbor_m3.md, 6.3).</summary>
    public Task VerifyAsync(WrittenTemp temporary, string expectedHash, CancellationToken cancellationToken) =>
        FileWriting.VerifyAsync(temporary.Path, expectedHash, _settings.NoProgress, cancellationToken);

    /// <summary>Renames the temporary file into the folder Backup on the server – never over an existing file.</summary>
    public async Task MoveIntoBackupAsync(WrittenTemp temporary, string backupPath, CancellationToken cancellationToken)
    {
        if (!PathRules.IsDirectlyIn(BackupFolder, backupPath))
            throw new InvalidOperationException($"A backup outside the folder Backup on the server was refused: {backupPath}");

        await EnsureBackupIsNoLinkAsync(cancellationToken).ConfigureAwait(false);
        FileWriting.Rename(temporary.Path, backupPath, overwrite: false);
    }

    /// <summary>Renames the temporary file onto the file on the server: with the overwrite, or – a new file – without it.</summary>
    public void Replace(WrittenTemp temporary, bool overwrite)
    {
        if (!PathRules.IsDirectlyIn(MainFolder, temporary.Path))
            throw new InvalidOperationException($"A temporary file outside the main folder was refused: {temporary.Path}");
        FileWriting.Rename(temporary.Path, Target, overwrite);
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

    /// <summary>Deletes a temporary file of this upload (docs/rozbor_m3.md, 6.2 A); when it cannot be deleted, the log says where it is.</summary>
    public bool TryDelete(WrittenTemp? temporary)
    {
        if (temporary is null || FileWriting.TryDeleteOwn(temporary.Path))
            return true;

        _log.Warning(TextFormat.Format(Strings.Log_TempNotDeleted, temporary.Path));
        return false;
    }
}

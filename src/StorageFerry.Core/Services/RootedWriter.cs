// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using StorageFerry.Core.Models;
using StorageFerry.Localization;

namespace StorageFerry.Core.Services;

/// <summary>
/// Limits, the fresh reads, the test points and the marks of the writes of one operation (docs/rozbor_m3.md, 5.3 and 11);
/// each operation makes one for all its writers.
/// </summary>
/// <param name="NoProgress">A copy that transfers no block for this long is stopped.</param>
/// <param name="RenameAttempts">Attempts of a rename onto a target that another program holds open.</param>
/// <param name="RenamePause">Pause between the attempts.</param>
/// <param name="ReadTimeout">Limit of one look at a folder or at a name in Backup (CLAUDE.md, rule 6).</param>
/// <param name="FreshReader">Whether a folder is a link, right before a write (<see cref="LinkGuard"/>).</param>
/// <param name="Checkpoint">The tests step in here; null in the application.</param>
/// <param name="Log">The log of the operation.</param>
internal sealed record WriteSettings(TimeSpan NoProgress, int RenameAttempts, TimeSpan RenamePause, TimeSpan ReadTimeout, IFreshReader FreshReader, Action<OperationPoint, string>? Checkpoint, AppLog Log)
{
    /// <summary>The marks "file from the internet" the copies get from their sources (CLAUDE.md, rule 13).</summary>
    public InternetMarks Marks { get; } = new(FreshReader, ReadTimeout, Log, Checkpoint);
}

/// <summary>
/// What the writers of the working folders (<see cref="WorkingWriter"/>) and of the NAS (<see cref="NasWriter"/>) share
/// (docs/rozbor_m3.md, 5.3 and 6; docs/rozbor_m4.md, 14): a temporary file next to its target, its SHA-256 read back, the
/// rename onto the target – tried again while another program holds it open – and the deletion of the own temporary file.
/// Every path lies under the root folder of the group – with an area under it –, anything else is refused, and no folder on
/// the way from the root folder is a link (<see cref="EnsureNoLinkAsync"/>), so these writes never reach the company server
/// (CLAUDE.md, rules 1 and 10). A file of a managed folder that is never transferred is refused (rule 11).
/// </summary>
internal abstract class RootedWriter
{
    private readonly string _area;
    private readonly string? _managedFolder;

    /// <param name="root">The root folder of the group.</param>
    /// <param name="log">The log of the operation.</param>
    /// <param name="settings">Limits, the fresh reads and the test points.</param>
    /// <param name="area">The folder under the root folder these writes do not leave – a managed folder; null = the root folder.</param>
    protected RootedWriter(string root, AppLog log, WriteSettings settings, string? area = null)
    {
        Root = PathRules.Normalize(root);
        _managedFolder = area is null ? null : PathRules.Normalize(area);
        _area = _managedFolder ?? Root;
        Log = log;
        Settings = settings;
        Links = new LinkGuard(Root, settings);
    }

    /// <summary>The root folder of the group these writes belong to.</summary>
    protected string Root { get; }

    protected AppLog Log { get; }

    protected WriteSettings Settings { get; }

    protected LinkGuard Links { get; }

    /// <summary>
    /// No folder from the root folder of the group down to this one is a link, otherwise <see cref="LinkedFolderException"/>;
    /// every write asks right before it (CLAUDE.md, rule 10).
    /// </summary>
    public abstract Task EnsureNoLinkAsync(string folder, CancellationToken cancellationToken);

    /// <summary>
    /// The file is transferred, otherwise <see cref="NotTransferredException"/> (CLAUDE.md, rule 11); every write of a file
    /// asks by itself, an operation also before it creates the folders for the file.
    /// </summary>
    public void EnsureTransferred(string target)
    {
        if (ManagedFolderOf(target) is { } folder)
            TransferRules.EnsureFile(folder, target);
    }

    /// <summary>
    /// Creates the folder and the missing folders above it and reports each one as soon as it is there; none through a link.
    /// </summary>
    public abstract Task CreateFoldersAsync(string folder, Action<string> created, CancellationToken cancellationToken);

    /// <summary>The same; each created folder goes to the log.</summary>
    public Task EnsureFolderAsync(string folder, CancellationToken cancellationToken) =>
        CreateFoldersAsync(folder, path => Log.Info(TextFormat.Format(Strings.Log_FolderCreated, path)), cancellationToken);

    /// <summary>
    /// The first half of a copy: the source read with shared access (CLAUDE.md, rule 4) into a new temporary file next to
    /// the target with its mark, the given time and the SHA-256 of what was written. The target is not touched;
    /// <see cref="CommitAsync"/> or <see cref="Discard"/> follows.
    /// </summary>
    public async Task<WrittenTemp> WriteTempAsync(string source, string target, DateTime lastWriteUtc, CancellationToken cancellationToken)
    {
        var temporary = TempFiles.PathNextTo(target);
        Guard(target);
        Guard(temporary);
        EnsureTransferred(target);
        var mark = await Settings.Marks.OfAsync(source, _area, cancellationToken).ConfigureAwait(false);
        await using var input = FileOps.OpenShared(source, useAsync: true);
        await EnsureNoLinkAsync(FolderOf(target), cancellationToken).ConfigureAwait(false);
        return await FileWriting.WriteNewAsync(input, temporary, lastWriteUtc, mark, Settings.NoProgress, Log, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The temporary file read back: its SHA-256 must be what was written.</summary>
    public Task VerifyAsync(WrittenTemp temporary, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(temporary);
        Guard(temporary.Path);
        return FileWriting.VerifyAsync(temporary.Path, temporary.Hash, Settings.NoProgress, cancellationToken);
    }

    /// <summary>
    /// The temporary file onto the target: a new file without an overwrite – a file that appeared meanwhile is never
    /// replaced –, a changed one with it; tried again when another program holds the target open. Whole or not at all.
    /// </summary>
    public Task CommitAsync(WrittenTemp temporary, string target, bool overwrite, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(temporary);
        Guard(temporary.Path);
        Guard(target);
        EnsureTransferred(target);
        if (!string.Equals(FolderOf(temporary.Path), FolderOf(target), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"The temporary file does not lie next to the target: {temporary.Path}"));
        return RenameAsync(temporary.Path, target, overwrite, cancellationToken);
    }

    /// <summary>Deletes the own temporary file after an error or a skip; a warning when it stays (the check reports it later).</summary>
    public void Discard(WrittenTemp? temporary)
    {
        if (temporary is not null && !FileWriting.TryDeleteOwn(temporary.Path))
            Log.Warning(TextFormat.Format(Strings.Log_TempNotDeleted, temporary.Path));
    }

    /// <summary>The target is open in another program: access denied, or a sharing or lock violation.</summary>
    internal static bool IsInUse(Exception error) =>
        error is UnauthorizedAccessException
        || (error is IOException io && (io.HResult & 0xFFFF) is 32 or 33);

    /// <summary>The whole copy at once for a source with a known SHA-256: the temporary file, the check and the rename.</summary>
    protected async Task WriteViaTempAsync(string source, string target, DateTime lastWriteUtc, string expectedHash, bool overwrite, CancellationToken cancellationToken)
    {
        var temporary = TempFiles.PathNextTo(target);
        Guard(target);
        Guard(temporary);
        WrittenTemp? written = null;
        try
        {
            var mark = await Settings.Marks.OfAsync(source, _area, cancellationToken).ConfigureAwait(false);
            await using (var input = FileOps.OpenShared(source, useAsync: true))
            {
                await EnsureNoLinkAsync(FolderOf(target), cancellationToken).ConfigureAwait(false);
                written = await FileWriting.WriteNewAsync(input, temporary, lastWriteUtc, mark, Settings.NoProgress, Log, cancellationToken).ConfigureAwait(false);
            }

            // The source changed between its hash and the copy, or the copy is not what was written.
            if (!string.Equals(written.Hash, expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new HashMismatchException(source);
            await FileWriting.VerifyAsync(temporary, expectedHash, Settings.NoProgress, cancellationToken).ConfigureAwait(false);

            Settings.Checkpoint?.Invoke(OperationPoint.TempWritten, temporary);
            await RenameAsync(temporary, target, overwrite, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            Discard(written);
            throw;
        }
    }

    /// <summary>What the yearly move in Backup did (docs/slozky.md): the moved items and those that could not be moved.</summary>
    protected void LogYearlyMove(YearlyArchiveResult archive)
    {
        ArgumentNullException.ThrowIfNull(archive);
        foreach (var move in archive.Moved)
            Log.Info(TextFormat.Format(Strings.Log_MovedToArchive, move.From, move.To));
        foreach (var skip in archive.Skipped)
            Log.Warning(TextFormat.Format(Strings.Log_NotMovedToArchive, skip.Path, skip.Reason));
    }

    /// <summary>The managed folder the path lies in, or null: rule 11 of CLAUDE.md is only about the managed folders.</summary>
    protected virtual string? ManagedFolderOf(string path) => _managedFolder;

    /// <summary>The same as <see cref="EnsureTransferred"/> for a folder that is going to be created.</summary>
    protected void EnsureFolderTransferred(string path)
    {
        if (ManagedFolderOf(path) is { } folder)
            TransferRules.EnsureFolder(folder, path);
    }

    /// <summary>Every write lies under the root folder of the group, or under its area there (CLAUDE.md, rules 1 and 5).</summary>
    protected void Guard(string path)
    {
        var normalized = PathRules.Normalize(path);
        var inside = string.Equals(normalized, _area, StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith(_area.EndsWith(Path.DirectorySeparatorChar) ? _area : _area + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        if (!inside)
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"A write outside the folder {_area} was refused: {path}"));
    }

    private static string FolderOf(string path) => Path.GetDirectoryName(PathRules.Normalize(path))!;

    /// <summary>
    /// The rename, tried again after a pause when another program holds the target open (an antivirus, the preview of
    /// Explorer); a document open in LibreOffice or Excel keeps failing and the target stays as it was (docs/rozbor_m3.md, 5.3).
    /// </summary>
    private async Task RenameAsync(string temporary, string target, bool overwrite, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            await EnsureNoLinkAsync(FolderOf(target), cancellationToken).ConfigureAwait(false);
            try
            {
                FileWriting.Rename(temporary, target, overwrite);
                return;
            }
            catch (Exception ex) when (attempt < Settings.RenameAttempts && IsInUse(ex))
            {
                await Task.Delay(Settings.RenamePause, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}

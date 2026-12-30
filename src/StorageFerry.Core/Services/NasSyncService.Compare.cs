// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using StorageFerry.Core.Models;
using StorageFerry.Localization;

namespace StorageFerry.Core.Services;

/// <summary>
/// The comparison of the PC with the NAS (docs/rozbor_m4.md, 3.1, steps 1–4): the roots once with their limit, the
/// listings of the folders on both sides, the decisions of <see cref="NasComparer"/> and the SHA-256 only where the time
/// and the size do not settle it. It only reads, always shared (CLAUDE.md, rule 4); the lock files are found by their
/// names in the listings and their content is never read.
/// </summary>
public sealed partial class NasSyncService
{
    /// <summary>Compares every group with a root folder on the NAS; an empty plan in the temporary mode. Nothing is written.</summary>
    /// <param name="settings">The settings with the groups.</param>
    /// <param name="state">The state of the copies on the NAS and the baselines of the managed folders.</param>
    /// <param name="progress">Which file or folder is compared.</param>
    /// <param name="cancellationToken">Ends the comparison.</param>
    internal async Task<NasPlan> CompareAsync(AppSettings settings, SyncStateData state, IProgress<NasSyncProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(state);

        var groups = NasGroup.Of(settings);
        var round = new ReadRound(NewRound(ProbeTimeout), Reader, ReadTimeout);

        // All roots at once: with the NAS off the synchronization waits once for the limit, not once per group.
        await Task.WhenAll(groups.Where(group => group.HasValidPaths).SelectMany(group => new[]
        {
            round.IsRootReachableAsync(group.NasRoot, RootPlace.Nas),
            round.IsRootReachableAsync(group.PcRoot, RootPlace.WorkingFolders),
        })).ConfigureAwait(false);

        var count = groups.Sum(group => group.ItemCount);
        var before = 0;
        var plans = new List<NasGroupPlan>(groups.Count);
        foreach (var group in groups)
        {
            var number = before;
            plans.Add(await CompareGroupAsync(group, state, round, () => progress?.Report(new NasSyncProgress(NasSyncPhase.Comparing, ++number, count)), cancellationToken).ConfigureAwait(false));
            before += group.ItemCount;
        }

        return new NasPlan(plans, round);
    }

    private async Task<NasGroupPlan> CompareGroupAsync(NasGroup group, SyncStateData state, ReadRound round, Action next, CancellationToken cancellationToken)
    {
        if (!group.HasValidPaths)
            return NasGroupPlan.Skipped(group, NotCopied(LogLevel.Error, group.Name, group.Group.NasRoot, Strings.Check_FoldersInvalid));
        if (!await round.IsRootReachableAsync(group.NasRoot, RootPlace.Nas).ConfigureAwait(false))
            return NasGroupPlan.Unavailable(group);
        if (!await round.IsRootReachableAsync(group.PcRoot, RootPlace.WorkingFolders).ConfigureAwait(false))
            return NasGroupPlan.Skipped(group, PcUnavailable(group));

        try
        {
            if (await RootOnNasAsync(group, round).ConfigureAwait(false) is not { } root)
                return NasGroupPlan.Skipped(group, new NasProblem(LogLevel.Error, TextFormat.Format(Strings.Log_NasParentMissing, group.Name, Path.GetDirectoryName(group.NasRoot))));
            if (root.Error is not null)
                return NasGroupPlan.Skipped(group, NotCopied(LogLevel.Error, group.Name, group.NasRoot, root.Error));

            var plan = new NasGroupPlan(group);
            await CompareFilesAsync(plan, root, state.Nas, round, next, cancellationToken).ConfigureAwait(false);
            await CompareBackupsAsync(plan, root, round, cancellationToken).ConfigureAwait(false);
            foreach (var folder in group.Group.ManagedFolders)
            {
                cancellationToken.ThrowIfCancellationRequested();
                next();
                await CompareFolderAsync(plan, folder, root, state, round, cancellationToken).ConfigureAwait(false);
            }
            return plan;
        }
        catch (NoAnswerException)
        {
            return round.StoppedAnswering(group.NasRoot, RootPlace.Nas)
                ? NasGroupPlan.Unavailable(group)
                : NasGroupPlan.Skipped(group, PcUnavailable(group));
        }
    }

    /// <summary>
    /// The root folder of the group on the NAS: its listing, which shows the folders that are links; <see cref="Side.Missing"/>
    /// = it will be created; null = the folder above it is missing too, probably a typing error in Settings – nothing is
    /// created (docs/rozbor_m4.md, 3.1).
    /// </summary>
    private async Task<Side?> RootOnNasAsync(NasGroup group, ReadRound round)
    {
        if (await ExistsAsync(group.NasRoot).ConfigureAwait(false))
            return await ListAsync(group.NasRoot, RootPlace.Nas, round).ConfigureAwait(false);

        return Path.GetDirectoryName(group.NasRoot) is { } parent && await ExistsAsync(parent).ConfigureAwait(false) ? Side.Missing : null;

        async Task<bool> ExistsAsync(string folder)
        {
            var found = await round.ProbeFolderAsync(folder).ConfigureAwait(false);
            if (found != DirectoryState.Unavailable)
                return found == DirectoryState.Exists;

            round.StopAnswering(folder, RootPlace.Nas);
            throw new NoAnswerException();
        }
    }

    // ------------------------------------------------------------------ Managed files (docs/rozbor_m4.md, 5.1)

    private async Task CompareFilesAsync(NasGroupPlan plan, Side root, NasSyncState state, ReadRound round, Action next, CancellationToken cancellationToken)
    {
        var group = plan.Group;
        var sides = new List<(FolderKind Kind, string Name, Side Pc, Side Nas)>();
        foreach (var (kind, name) in new[] { (FolderKind.Working, group.Names.Working.Trim()), (FolderKind.Current, group.Names.Current.Trim()) })
        {
            var linked = root.IsLink(name);
            var pc = await ListAsync(group.FolderOf(FolderPlace.Pc, kind), RootPlace.WorkingFolders, round).ConfigureAwait(false);
            var nas = root.Listing is null || linked ? Side.Missing : await ListAsync(group.FolderOf(FolderPlace.Nas, kind), RootPlace.Nas, round).ConfigureAwait(false);
            if (pc.Error is not null)
                plan.Problems.Add(NotCopied(LogLevel.Error, group.Name, group.FolderOf(FolderPlace.Pc, kind), pc.Error));
            else if (linked)
                AddLinked(plan, name, group.ActiveFiles.Any(file => pc.FactsOf(file.FileName.Trim()).Exists));
            else if (nas.Error is not null)
                plan.Problems.Add(NotCopied(LogLevel.Error, group.Name, group.FolderOf(FolderPlace.Nas, kind), nas.Error));
            else
                sides.Add((kind, name, pc, nas));
        }

        foreach (var file in group.ActiveFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            next();
            var filePlan = new NasFilePlan(file);
            plan.Files.Add(filePlan);
            if (!PathRules.IsValidName(file.FileName))
            {
                filePlan.Problems.Add(NotCopied(LogLevel.Error, filePlan.Name, file.FileName, Strings.Check_FoldersInvalid));
                continue;
            }

            foreach (var (kind, name, pc, nas) in sides)
            {
                var source = Path.Combine(group.FolderOf(FolderPlace.Pc, kind), filePlan.FileName);
                var target = Path.Combine(group.FolderOf(FolderPlace.Nas, kind), filePlan.FileName);
                var record = state.Find(file.Id, kind, target);
                var onNas = nas.FactsOf(filePlan.FileName);
                var (decision, problem) = await DecideAsync(filePlan.Name, name, source, target, pc.FactsOf(filePlan.FileName), onNas, record, nas.Listing, round, cancellationToken).ConfigureAwait(false);
                if (problem is not null)
                    filePlan.Problems.Add(problem);
                else if (decision == NasDecision.NotOnPc && onNas.Exists)
                    filePlan.MissingOnPc.Add(name);
                else if (decision is not (NasDecision.NotOnPc or NasDecision.Unchanged))
                    filePlan.Copies.Add(new NasCopyPlan(kind, name, source, target, decision, onNas, record is not null));
            }
        }
    }

    /// <summary>
    /// The decision about one copy (5.1 and 6.1), with the SHA-256 where it is needed; a copy on the NAS that is open or
    /// cannot be read gives a problem instead. The lock matters only for a copy that would be overwritten.
    /// </summary>
    private async Task<(NasDecision Decision, NasProblem? Problem)> DecideAsync(string name, string part, string source, string target, FileFacts pc, FileFacts nas, NasCopyFacts? record, FolderListing? listing, ReadRound round, CancellationToken cancellationToken, bool overwritesForeign = true)
    {
        var decision = NasComparer.ByFacts(pc, nas, record);
        var overwrites = decision is NasDecision.Overwrite or NasDecision.CompareContent || (decision == NasDecision.ChangedElsewhere && overwritesForeign);
        if (overwrites && listing is not null && LockDetector.Find(Path.GetFileName(target), listing.Names) is { } found)
            return (decision, NotCopied(LogLevel.Warning, name, part, TextFormat.Format(Strings.Reason_NasCopyLocked, found.Name)));
        if (decision != NasDecision.CompareContent)
            return (decision, null);

        try
        {
            var nasHash = await HashAsync(target, RootPlace.Nas, round, cancellationToken).ConfigureAwait(false);
            var pcHash = NasComparer.NeedsPcHash(pc, nas) ? await HashAsync(source, RootPlace.WorkingFolders, round, cancellationToken).ConfigureAwait(false) : null;
            return (NasComparer.ByContent(nasHash, pcHash, record), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (decision, NotCopied(LogLevel.Error, name, part, ReasonOf(ex)));
        }
    }

    // ------------------------------------------------------------------ Missing backups (docs/rozbor_m4.md, 5.4)

    /// <summary>
    /// The backups of the active files in Backup and Archive\yyyy on the PC that the NAS does not have: there a backup of
    /// the same file with the same time in its name, the same size and the same time of the last change – or, when only
    /// that time differs, the same SHA-256 – counts as the same; its number " (2)" may differ.
    /// </summary>
    private async Task CompareBackupsAsync(NasGroupPlan plan, Side root, ReadRound round, CancellationToken cancellationToken)
    {
        var group = plan.Group;
        var archive = group.FolderOf(FolderPlace.Pc, FolderKind.Archive);
        var years = await ListAsync(archive, RootPlace.WorkingFolders, round).ConfigureAwait(false);
        if (years.Error is not null)
        {
            plan.Problems.Add(NotCopied(LogLevel.Error, group.Name, archive, years.Error));
            return;
        }

        var pcFolders = (years.Listing?.Subfolders ?? [])
            .Where(folder => !FolderTreeFilter.SkipsFolder(folder) && IsYear(folder.Name))
            .Select(folder => Path.Combine(archive, folder.Name))
            .Prepend(group.FolderOf(FolderPlace.Pc, FolderKind.Backup));
        var onPc = await ReadBackupsAsync(plan, pcFolders, RootPlace.WorkingFolders, round).ConfigureAwait(false);
        if (onPc is null || onPc.Count == 0)
            return;

        // On the NAS a backup lies in Backup, or – after the yearly move there – in Archive of its year.
        var nasArchive = group.FolderOf(FolderPlace.Nas, FolderKind.Archive);
        var nasFolders = onPc.Select(backup => backup.SavedLocal.Year).Distinct().Order()
            .Select(year => Path.Combine(nasArchive, year.ToString("0000", CultureInfo.InvariantCulture)))
            .Prepend(group.FolderOf(FolderPlace.Nas, FolderKind.Backup));
        var onNas = root.Listing is null ? [] : await ReadBackupsAsync(plan, nasFolders, RootPlace.Nas, round).ConfigureAwait(false);
        if (onNas is null)
            return;

        foreach (var backup in onPc.OrderBy(backup => backup.SavedLocal).ThenBy(backup => backup.Number))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (!await IsOnNasAsync(backup, onNas, round, cancellationToken).ConfigureAwait(false))
                    backup.Plan.Backups.Add(new NasBackupPlan(backup.FilePath, BackupName.At(backup.Plan.FileName, backup.SavedLocal), backup.SavedLocal));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                backup.Plan.Problems.Add(NotCopied(LogLevel.Error, backup.Plan.Name, Path.GetFileName(backup.FilePath), ReasonOf(ex)));
            }
        }

        // The missing ones would go through the link, and so would the yearly move before them.
        if (new[] { group.Names.Backup.Trim(), group.Names.Archive.Trim() }.FirstOrDefault(root.IsLink) is { } linked)
        {
            AddLinked(plan, linked, plan.Files.Exists(file => file.Backups.Count > 0));
            plan.Files.ForEach(file => file.Backups.Clear());
        }
    }

    /// <summary>The backups of the files of the plan in the folders; null when a folder cannot be read (a line for the group).</summary>
    private async Task<List<FoundBackup>?> ReadBackupsAsync(NasGroupPlan plan, IEnumerable<string> folders, RootPlace place, ReadRound round)
    {
        var files = plan.Files.Where(file => PathRules.IsValidName(file.FileName)).ToList();
        var found = new List<FoundBackup>();
        foreach (var folder in folders)
        {
            var side = await ListAsync(folder, place, round).ConfigureAwait(false);
            if (side.Error is not null)
            {
                plan.Problems.Add(NotCopied(LogLevel.Error, plan.Group.Name, folder, side.Error));
                return null;
            }

            foreach (var entry in (side.Listing?.Files ?? []).Where(entry => !FolderTreeFilter.SkipsFile(entry)))
            {
                foreach (var file in files)
                {
                    if (!BackupName.TryParse(entry.Name, file.FileName, out var savedLocal, out var number))
                        continue;

                    found.Add(new FoundBackup(file, Path.Combine(folder, entry.Name), savedLocal, number, FactsOf(entry)));
                    break;
                }
            }
        }
        return found;
    }

    private async Task<bool> IsOnNasAsync(FoundBackup backup, IEnumerable<FoundBackup> onNas, ReadRound round, CancellationToken cancellationToken)
    {
        var candidates = onNas.Where(other => other.Plan == backup.Plan && other.SavedLocal == backup.SavedLocal && other.Facts.Length == backup.Facts.Length).ToList();
        if (candidates.Count == 0)
            return false;
        if (candidates.Exists(other => NasComparer.Same(backup.Facts, other.Facts)))
            return true;

        var hash = await HashAsync(backup.FilePath, RootPlace.WorkingFolders, round, cancellationToken).ConfigureAwait(false);
        foreach (var other in candidates)
        {
            if (string.Equals(hash, await HashAsync(other.FilePath, RootPlace.Nas, round, cancellationToken).ConfigureAwait(false), StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool IsYear(string name) => name.Length == 4 && name.All(char.IsAsciiDigit);

    // ------------------------------------------------------------------ Managed folders (docs/rozbor_m4.md, 6.1)

    private async Task CompareFolderAsync(NasGroupPlan plan, ManagedFolder folder, Side root, SyncStateData state, ReadRound round, CancellationToken cancellationToken)
    {
        var group = plan.Group;
        if (group.ManagedFolder(FolderPlace.Pc, folder) is not { } source || group.ManagedFolder(FolderPlace.Nas, folder) is not { } target)
        {
            plan.Problems.Add(NotCopied(LogLevel.Error, group.Name, folder.Name, Strings.Check_FoldersInvalid));
            return;
        }

        var folderPlan = new NasFolderPlan(folder, source, target);
        plan.Folders.Add(folderPlan);
        var (pc, pcError) = await ReadTreeAsync(source, RootPlace.WorkingFolders, round, cancellationToken).ConfigureAwait(false);
        var linked = root.IsLink(folderPlan.Name);
        var (nas, nasError) = root.Listing is null || linked
            ? (FolderTree.MissingFolder(target), null)
            : await ReadTreeAsync(target, RootPlace.Nas, round, cancellationToken).ConfigureAwait(false);
        if (pc is null || nas is null)
        {
            folderPlan.Problems.Add(NotCopied(LogLevel.Error, folderPlan.Name, pc is null ? source : target, pcError ?? nasError ?? string.Empty));
            return;
        }
        if (linked)
        {
            AddLinked(plan, folderPlan.Name, pc.Files.Count > 0);
            return;
        }
        if (pc.Missing)
        {
            folderPlan.MissingOnPc = nas.Files.Count > 0;
            return;
        }

        foreach (var path in pc.InvalidNames)
            folderPlan.Problems.Add(NotCopied(LogLevel.Warning, folderPlan.Name, path, Strings.Reason_InvalidName));

        var records = state.Nas.FindFolder(folder.Id, target);
        var skippedOnNas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var known = 0;
        foreach (var file in pc.Files.Values.OrderBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = file.RelativePath;
            if (TransferRules.IsBlocked(path))
            {
                folderPlan.NotTransferred.Add(path);
                continue;
            }

            // A link on the NAS may lead out of the root folder (rule 5) and a hidden file is nobody's copy: one line per item.
            if (nas.SkippedOnTheWayTo(path) is { } skipped)
            {
                if (skippedOnNas.Add(skipped))
                    folderPlan.Problems.Add(NotCopied(LogLevel.Warning, folderPlan.Name, skipped, Strings.Reason_NasItemSkipped));
                continue;
            }

            var onPc = FactsOf(file.Entry);
            var onNas = FactsOf(nas.Find(path)?.Entry);
            var record = records?.Find(path);
            var (decision, problem) = await DecideAsync(folderPlan.Name, path, pc.FullPath(path), nas.FullPath(path), onPc, onNas, record, nas.ListingOf(file.RelativeFolder), round, cancellationToken, overwritesForeign: false).ConfigureAwait(false);
            if (onNas.Exists && (record is not null || decision is NasDecision.Adopt or NasDecision.SameContent))
                known++;
            if (problem is not null)
                folderPlan.Problems.Add(problem);
            else if (decision == NasDecision.ChangedElsewhere)
                folderPlan.Problems.Add(NotCopied(LogLevel.Warning, folderPlan.Name, path, TextFormat.Format(Strings.Reason_NasCopyChangedElsewhere, LocalTime(onNas.LastWriteTimeUtc))));
            else if (decision != NasDecision.Unchanged)
                folderPlan.Files.Add(new NasFolderFilePlan(path, decision, onNas, onPc));
        }

        await FindMassChangeAsync(folderPlan, known, state.FindFolder(folder.Id), round, cancellationToken).ConfigureAwait(false);
        folderPlan.OnlyOnNas = nas.Files.Keys
            .Where(path => !IsThere(pc, path) && records?.Find(path) is null)
            .Order(StringComparer.OrdinalIgnoreCase)
            .Concat(nas.InvalidNames)
            .ToList();
        folderPlan.Gone = records?.Files.Keys.Where(path => !IsThere(pc, path) && !IsThere(nas, path)).ToList() ?? [];

        // A file that is only left out (hidden, a link) is there too.
        static bool IsThere(FolderTree tree, string path) => tree.Find(path) is not null || tree.SkippedOnTheWayTo(path) is not null;
    }

    /// <summary>
    /// Whether so many copies would be overwritten at once that the folder waits for the user (CLAUDE.md, rule 12;
    /// docs/rozbor_m4c.md, 3.2). A copy on the PC that matches its baseline does not count: a download wrote it there or the
    /// user confirmed it in an upload. The baselines are looked at only when enough copies would be overwritten.
    /// </summary>
    /// <param name="plan">The compared folder.</param>
    /// <param name="known">The files known on both sides: with a record of the last synchronization, or the same now.</param>
    /// <param name="baselines">The baselines of the folder, or null.</param>
    /// <param name="round">The round of reads.</param>
    /// <param name="cancellationToken">Ends the comparison.</param>
    private async Task FindMassChangeAsync(NasFolderPlan plan, int known, FolderSyncState? baselines, ReadRound round, CancellationToken cancellationToken)
    {
        var overwritten = plan.Files.Where(file => file.Overwrites).ToList();
        if (MassChange.Of(overwritten.Count, known) is null)
            return;

        foreach (var file in overwritten)
        {
            cancellationToken.ThrowIfCancellationRequested();
            file.MatchesBaseline = await MatchesBaselineAsync(Path.Combine(plan.Source, file.RelativePath), file.Pc, baselines?.Find(file.RelativePath), round, cancellationToken).ConfigureAwait(false);
        }
        plan.MassChange = MassChange.Of(overwritten.Count(file => !file.MatchesBaseline), known);
    }

    /// <summary>As in the check (docs/rozbor_m3b.md, 4.4): the size and the time of the baseline, or its content saved again with another time.</summary>
    private async Task<bool> MatchesBaselineAsync(string path, FileFacts copy, FolderFileBaseline? baseline, ReadRound round, CancellationToken cancellationToken)
    {
        if (baseline is null || copy.Length != baseline.PcLength)
            return false;
        if (FileOps.TimesEqual(copy.LastWriteTimeUtc, baseline.PcLastWriteUtc!.Value))
            return true;

        try
        {
            var hash = await HashAsync(path, RootPlace.WorkingFolders, round, cancellationToken).ConfigureAwait(false);
            return string.Equals(hash, baseline.Hash, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nobody knows what is in it, so it counts as changed.
            return false;
        }
    }

    /// <summary>The tree of a managed folder on one side; a missing folder is an empty tree, a folder that cannot be read an error.</summary>
    private async Task<(FolderTree? Tree, string? Error)> ReadTreeAsync(string folder, RootPlace place, ReadRound round, CancellationToken cancellationToken)
    {
        var top = await ListAsync(folder, place, round).ConfigureAwait(false);
        if (top.Error is not null)
            return (null, top.Error);
        if (top.Listing is null)
            return (FolderTree.MissingFolder(folder), null);

        try
        {
            return (await FolderTree.ReadAsync(folder, path => round.ListDirectoryAsync(path, place), cancellationToken).ConfigureAwait(false), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Access denied or a subfolder deleted meanwhile: a half tree is never compared, the folder waits for the next time.
            await EnsureAnswersAsync(folder, place, round).ConfigureAwait(false);
            return (null, ex.Message);
        }
    }

    // ------------------------------------------------------------------ Reads

    /// <summary>The listing of a folder, once per round with the read limit; a folder that does not exist is <see cref="Side.Missing"/>.</summary>
    private async Task<Side> ListAsync(string folder, RootPlace place, ReadRound round)
    {
        try
        {
            return new Side(await round.ListDirectoryAsync(folder, place).ConfigureAwait(false), null);
        }
        catch (DirectoryNotFoundException)
        {
            return Side.Missing;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await EnsureAnswersAsync(folder, place, round).ConfigureAwait(false);
            return new Side(null, ex.Message);
        }
    }

    /// <summary>SHA-256 read with shared access and the limit on every block; after an error the root must still answer.</summary>
    private async Task<string> HashAsync(string path, RootPlace place, ReadRound round, CancellationToken cancellationToken)
    {
        try
        {
            Checkpoint?.Invoke(OperationPoint.NasHash, path);
            return await FileOps.ComputeHashAsync(path, NoProgressTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await EnsureAnswersAsync(path, place, round).ConfigureAwait(false);
            throw;
        }
    }

    private static FileFacts FactsOf(FolderEntry? entry) =>
        entry is null ? FileFacts.Missing : new FileFacts(true, entry.Length, entry.LastWriteTimeUtc);

    // ------------------------------------------------------------------ Texts

    private static NasProblem NotCopied(LogLevel level, string name, string part, string reason) =>
        new(level, TextFormat.Format(Strings.Log_NasNotCopied, name, part, reason));

    /// <summary>
    /// A folder directly in the root folder on the NAS that is a link: it may lead out of the root folder, so nothing is
    /// written there (CLAUDE.md, rule 10; docs/rozbor_m4.md, 5.6) and one line says it – when there is something to copy.
    /// </summary>
    private static void AddLinked(NasGroupPlan plan, string folderName, bool somethingToCopy)
    {
        if (somethingToCopy)
            plan.Problems.Add(NotCopied(LogLevel.Warning, plan.Group.Name, folderName, TextFormat.Format(Strings.Reason_FolderIsLink, Path.Combine(plan.Group.NasRoot, folderName))));
    }

    private NasProblem PcUnavailable(NasGroup group) =>
        NotCopied(LogLevel.Error, group.Name, group.PcRoot, TextFormat.Format(Strings.Check_WorkingFoldersUnavailable_Disk, group.PcRoot, ServerSyncService.Seconds(ProbeTimeout)));

    private static string LocalTime(DateTime utc) => utc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    /// <summary>A readable reason of an error for the log.</summary>
    private string ReasonOf(Exception error) => error switch
    {
        NoProgressException stalled => TextFormat.Format(Strings.Reason_NoProgress, ServerSyncService.Seconds(stalled.Limit)),
        TimeoutException => TextFormat.Format(Strings.Reason_NoProgress, ServerSyncService.Seconds(ReadTimeout)),
        HashMismatchException => Strings.Reason_HashMismatch,
        _ => error.Message,
    };

    /// <summary>A folder on one side: its listing, null when it does not exist, or why it cannot be read.</summary>
    private sealed record Side(FolderListing? Listing, string? Error)
    {
        public static readonly Side Missing = new(null, null);

        public FileFacts FactsOf(string fileName) => NasSyncService.FactsOf(Listing?.Find(fileName));

        /// <summary>The folder of the name directly in this one is a link (a junction or a symbolic link).</summary>
        public bool IsLink(string folderName) =>
            Listing?.Subfolders.Any(folder => folder.IsLink && string.Equals(folder.Name, folderName, StringComparison.OrdinalIgnoreCase)) == true;
    }

    /// <summary>A backup of a managed file found in Backup or Archive\yyyy on one side.</summary>
    private sealed record FoundBackup(NasFilePlan Plan, string FilePath, DateTime SavedLocal, int Number, FileFacts Facts);
}

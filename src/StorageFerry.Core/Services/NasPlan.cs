// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;

namespace StorageFerry.Core.Services;

/// <summary>
/// One folder group with a root folder on the NAS (docs/rozbor_m4.md, 3.1): its folders on the PC and on the NAS. Only
/// text: nothing is checked or created.
/// </summary>
internal sealed class NasGroup
{
    private readonly GroupFolders _folders;

    private NasGroup(FolderGroup group, FolderNames names)
    {
        Group = group;
        Names = names;
        _folders = GroupFolders.For(group, names);
    }

    public FolderGroup Group { get; }

    public FolderNames Names { get; }

    public string Name => AppSettings.NameOf(Group);

    /// <summary>Root folder of the group on the PC; only with <see cref="HasValidPaths"/>.</summary>
    public string PcRoot => FolderOf(FolderPlace.Pc, FolderKind.Root);

    /// <summary>Root folder of the group on the NAS; every write of the synchronization lies under it (CLAUDE.md, rule 5).</summary>
    public string NasRoot => FolderOf(FolderPlace.Nas, FolderKind.Root);

    /// <summary>All folders on the PC and on the NAS could be derived; otherwise the settings were edited by hand.</summary>
    public bool HasValidPaths => _folders.All.All(folder => folder.Place == FolderPlace.Server || folder.Path is not null);

    /// <summary>The active files; only these are synced (as they are the only ones checked).</summary>
    public IEnumerable<TrackedFile> ActiveFiles => Group.Files.Where(file => file.IsActive);

    /// <summary>How many managed files and folders the group has for the progress.</summary>
    public int ItemCount => ActiveFiles.Count() + Group.ManagedFolders.Count;

    /// <summary>Current, Working, Backup, Archive or the root folder on the PC or the NAS.</summary>
    public string FolderOf(FolderPlace place, FolderKind kind) =>
        _folders.PathOf(place, kind) ?? throw new InvalidOperationException($"The folder cannot be derived: {place} {kind}");

    /// <summary>A managed folder on the PC or on the NAS; null when its name is not valid.</summary>
    public string? ManagedFolder(FolderPlace place, ManagedFolder folder) => _folders.ManagedFolderPath(place, folder.Name);

    /// <summary>
    /// The groups with a root folder on the NAS in the order of the settings; none in the temporary mode – there the
    /// working folders lie on the NAS and it is no mirror (CLAUDE.md, rule 5).
    /// </summary>
    public static IReadOnlyList<NasGroup> Of(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.WorkingFoldersOnNas)
            return [];

        var names = settings.EffectiveFolderNames;
        return settings.Groups.Where(group => group.HasNasRoot).Select(group => new NasGroup(group, names)).ToList();
    }
}

/// <summary>
/// Something that was not copied, as a line of the log. The text names the file and the reason, so the same text is the
/// same problem – the automatic synchronization shows it once (docs/rozbor_m4.md, 10).
/// </summary>
internal sealed record NasProblem(LogLevel Level, string Text);

/// <summary>One copy of a managed file in Working or Current that the synchronization writes or adopts (5.1).</summary>
/// <param name="Kind">Working or Current.</param>
/// <param name="FolderName">Name of the folder for the log.</param>
/// <param name="Source">The copy on the PC.</param>
/// <param name="Target">The copy on the NAS.</param>
/// <param name="Decision">What happens; never <see cref="NasDecision.NotOnPc"/>, Unchanged or CompareContent.</param>
/// <param name="Nas">The copy on the NAS at the comparison; right before the overwrite it must be the same.</param>
/// <param name="HasState">The application synced this copy before (the text of the safety net).</param>
internal sealed record NasCopyPlan(FolderKind Kind, string FolderName, string Source, string Target, NasDecision Decision, FileFacts Nas, bool HasState);

/// <summary>A backup on the PC that the NAS does not have (5.4): its path, its name without a number and the local time in the name.</summary>
internal sealed record NasBackupPlan(string Source, string Name, DateTime SavedLocal);

/// <summary>What the synchronization does with one managed file: its copies, its missing backups and what cannot be copied.</summary>
internal sealed class NasFilePlan(TrackedFile file)
{
    public TrackedFile File { get; } = file;

    /// <summary>The name for the log.</summary>
    public string Name => File.EffectiveName;

    public string FileName => File.FileName.Trim();

    public List<NasCopyPlan> Copies { get; } = [];

    public List<NasBackupPlan> Backups { get; } = [];

    public List<NasProblem> Problems { get; } = [];

    /// <summary>Names of the folders (Working, Current) where the copy is only on the NAS; it stays there.</summary>
    public List<string> MissingOnPc { get; } = [];

    /// <summary>Something will be written to the NAS (an adopted copy changes only state.json).</summary>
    public bool HasWork => Backups.Count > 0 || Copies.Any(copy => copy.Decision != NasDecision.Adopt);
}

/// <summary>One file of a managed folder that the synchronization copies or adopts (6.1).</summary>
/// <param name="RelativePath">The path relative to the managed folder.</param>
/// <param name="Decision">What happens; never <see cref="NasDecision.NotOnPc"/>, Unchanged, ChangedElsewhere or CompareContent.</param>
/// <param name="Nas">The copy on the NAS at the comparison; right before the overwrite it must be the same.</param>
/// <param name="Pc">The copy on the PC at the comparison.</param>
internal sealed record NasFolderFilePlan(string RelativePath, NasDecision Decision, FileFacts Nas, FileFacts Pc)
{
    /// <summary>The copy replaces an older one on the NAS, without a backup.</summary>
    public bool Overwrites => Decision is NasDecision.Overwrite or NasDecision.SameContent;

    /// <summary>
    /// The copy on the PC matches its baseline: a download wrote it there or the user confirmed it in an upload, so a mass
    /// change does not count it (CLAUDE.md, rule 12). Then only this very copy is copied to the NAS.
    /// </summary>
    public bool MatchesBaseline { get; set; }
}

/// <summary>What the synchronization does with one managed folder.</summary>
internal sealed class NasFolderPlan(ManagedFolder folder, string source, string target)
{
    public ManagedFolder Folder { get; } = folder;

    public string Name => Folder.Name.Trim();

    /// <summary>The managed folder on the PC.</summary>
    public string Source { get; } = source;

    /// <summary>The managed folder on the NAS.</summary>
    public string Target { get; } = target;

    public List<NasFolderFilePlan> Files { get; } = [];

    /// <summary>Files that were not copied, or one line for a folder that cannot be read.</summary>
    public List<NasProblem> Problems { get; } = [];

    /// <summary>Files on the PC that are never transferred (CLAUDE.md, rule 11); one line of the log names them, they do not count as not copied.</summary>
    public List<string> NotTransferred { get; } = [];

    /// <summary>The folder is on the NAS, but not on the PC (before the first download); it stays as it is.</summary>
    public bool MissingOnPc { get; set; }

    /// <summary>Files on the NAS that are not on the PC and were not copied there by the application (6.4); they stay.</summary>
    public IReadOnlyList<string> OnlyOnNas { get; set; } = [];

    /// <summary>Records of the state whose files are neither on the PC nor on the NAS any more; they are removed.</summary>
    public IReadOnlyList<string> Gone { get; set; } = [];

    /// <summary>So many copies would be overwritten at once that the whole folder waits for the user (CLAUDE.md, rule 12); or null.</summary>
    public MassChange? MassChange { get; set; }

    /// <summary>The user answered Yes to the question about <see cref="MassChange"/>; only Sync now asks it.</summary>
    public bool MassChangeConfirmed { get; set; }

    /// <summary>Something will be written to the NAS (an adopted copy changes only state.json).</summary>
    public bool HasWork => (MassChange is null || MassChangeConfirmed) && Files.Any(file => file.Decision != NasDecision.Adopt);
}

/// <summary>What the synchronization does with one group.</summary>
internal sealed class NasGroupPlan(NasGroup group)
{
    public NasGroup Group { get; } = group;

    /// <summary>The root on the NAS did not answer, at the start or during the comparison: the group waits for the next synchronization.</summary>
    public bool NasUnavailable { get; private init; }

    /// <summary>Why the whole group or one of its folders is skipped.</summary>
    public List<NasProblem> Problems { get; } = [];

    public List<NasFilePlan> Files { get; } = [];

    public List<NasFolderPlan> Folders { get; } = [];

    /// <summary>Something will be written to the NAS.</summary>
    public bool HasWork => Files.Any(file => file.HasWork) || Folders.Any(folder => folder.HasWork);

    public static NasGroupPlan Unavailable(NasGroup group) => new(group) { NasUnavailable = true };

    public static NasGroupPlan Skipped(NasGroup group, NasProblem problem)
    {
        var plan = new NasGroupPlan(group);
        plan.Problems.Add(problem);
        return plan;
    }
}

/// <summary>The comparison of the PC and the NAS (docs/rozbor_m4.md, 3.1, steps 1–4) and the round of reads behind it; nothing was written.</summary>
internal sealed record NasPlan(IReadOnlyList<NasGroupPlan> Groups, ReadRound Round)
{
    /// <summary>Something will be written to the NAS.</summary>
    public bool HasWork => Groups.Any(group => group.HasWork);
}

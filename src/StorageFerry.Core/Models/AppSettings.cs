// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Text.Json.Serialization;
using StorageFerry.Core.Updates;
using StorageFerry.Localization;

namespace StorageFerry.Core.Models;

/// <summary>
/// Settings of the application, saved in settings.json (version 3 of the schema, docs/rozbor_m3b.md 3.6): the folder
/// groups with their files and managed folders, the folder names, the automatic synchronization, the temporary mode with
/// the working folders on the NAS (docs/rozbor_m1c.md) and the language.
/// </summary>
public sealed class AppSettings
{
    /// <summary>
    /// Version of the schema of settings.json. Version 2 (0.1.1–0.3.0) is converted (AppDataStore keeps a copy of it);
    /// version 1 (0.1.0) is set aside, not converted.
    /// </summary>
    public const int CurrentSchemaVersion = 3;

    public const int MinAutoSyncDelayMinutes = 1;
    public const int MaxAutoSyncDelayMinutes = 240;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>
    /// Code of the language of the user interface (en, de, cs). It applies from the next start; an unknown code
    /// means English (<see cref="AppLanguage.FromCode"/>).
    /// </summary>
    public string Language { get; set; } = AppLanguage.Default.Code;

    /// <summary>
    /// Names of the subfolders, the same for all groups. Null until the settings are saved for the first time; until then
    /// the default names of the language apply (<see cref="EffectiveFolderNames"/>).
    /// </summary>
    public FolderNames? FolderNames { get; set; }

    /// <summary>Folder groups with their managed files, in the order of the lists.</summary>
    public List<FolderGroup> Groups { get; set; } = [];

    public bool AutoSyncToNas { get; set; }

    public int AutoSyncDelayMinutes { get; set; } = 5;

    /// <summary>
    /// Temporary mode for the whole application on this computer (docs/slozky.md, Přechodný režim): the working folders
    /// of the groups – the root folder on the PC and its subfolders – lie on the NAS. The root folder on the PC may then
    /// lie on the network, but not on the server of a main folder; the NAS as a mirror and the automatic synchronization
    /// are not used. Missing in settings.json (0.1.1) = off; the schema stays version 2.
    /// </summary>
    public bool WorkingFoldersOnNas { get; set; }

    /// <summary>
    /// After the start look for a new version, at most once a day (docs/rozbor_m5.md, 5.1). Missing in settings.json (up to
    /// 0.4.2) = on; the schema stays version 3.
    /// </summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>The saved language, English when it is unknown.</summary>
    [JsonIgnore]
    public AppLanguage LanguageOrDefault => AppLanguage.FromCode(Language) ?? AppLanguage.Default;

    /// <summary>The saved folder names, or the default names of the saved language before the first save.</summary>
    [JsonIgnore]
    public FolderNames EffectiveFolderNames => FolderNames ?? Models.FolderNames.Defaults(LanguageOrDefault);

    public AppSettings Clone()
    {
        var copy = (AppSettings)MemberwiseClone();
        copy.FolderNames = FolderNames?.Clone();
        copy.Groups = Groups.Select(g => g.Clone()).ToList();
        return copy;
    }

    /// <summary>Folders of the group with the effective folder names.</summary>
    public GroupFolders FoldersOf(FolderGroup group) => GroupFolders.For(group, EffectiveFolderNames);

    /// <summary>
    /// Checks the settings and returns the errors in the language of the application (an empty list = all right).
    /// Only the texts of the paths are checked; of the drives only what Windows knows without the network – the type of
    /// a drive and the UNC path of a network drive (docs/rozbor_m1c.md, 3). The tests give their own drives.
    /// </summary>
    public IReadOnlyList<string> Validate(IDriveLookup drives)
    {
        ArgumentNullException.ThrowIfNull(drives);

        var lookup = new DriveLookupCache(drives);
        var errors = new List<string>();
        ValidateGroups(errors, lookup);
        ValidateFiles(errors);
        ValidateManagedFolders(errors);
        ValidateFolderNames(errors);

        if (AutoSyncDelayMinutes is < MinAutoSyncDelayMinutes or > MaxAutoSyncDelayMinutes)
            errors.Add(TextFormat.Format(Strings.Settings_Error_AutoSyncDelayRange, MinAutoSyncDelayMinutes, MaxAutoSyncDelayMinutes));

        // The temporary mode does not use the NAS as a mirror (rule 15 of docs/rozbor_m1c.md, 3).
        if (WorkingFoldersOnNas && AutoSyncToNas)
            errors.Add(Strings.Settings_Error_AutoSyncInTemporaryMode);

        return errors;
    }

    /// <summary>
    /// The rules of <see cref="Validate"/> for settings read from settings.json, which may be damaged or edited by hand: with
    /// an error nothing is downloaded, uploaded or synchronized (docs/bezpecnost.md, finding 9). Every drive letter counts as
    /// a disk of this PC, so <see cref="Validate"/> finds the same errors whatever is connected, and settings the window
    /// Settings has accepted never stop anything – not even without the VPN or with the NAS switched off. Where a drive
    /// letter leads now is checked right before the first write (<see cref="ValidateWorkingFolders"/>,
    /// <see cref="ValidateNasRoots"/>).
    /// </summary>
    public IReadOnlyList<string> ValidateLoaded() => Validate(new LocalDrives());

    /// <summary>Name of a group for the texts: trimmed, or "(no name)".</summary>
    public static string NameOf(FolderGroup group) =>
        string.IsNullOrWhiteSpace(group.Name) ? Strings.Settings_Error_Unnamed : group.Name.Trim();

    /// <summary>
    /// Makes settings read from a hand-edited settings.json safe to use: null lists and texts become empty,
    /// a missing language becomes the default one.
    /// </summary>
    internal void Normalize()
    {
        Language ??= AppLanguage.Default.Code;
        FolderNames?.Normalize();
        Groups ??= [];
        Groups.RemoveAll(g => g is null);
        foreach (var group in Groups)
            group.Normalize();
    }

    /// <summary>
    /// Checks the root folders of the working folders of the given groups again right before the first write of a
    /// download or an upload (docs/rozbor_m3.md, 10.1): in the temporary mode rules 5a and 5b (not on the server of any
    /// main folder, the server known), otherwise rule 5 (on a disk of this PC, not on the network). A drive letter may
    /// have been mapped elsewhere since the settings were saved. Returns the errors in the language of the application.
    /// </summary>
    public IReadOnlyList<string> ValidateWorkingFolders(IEnumerable<FolderGroup> groups, IDriveLookup drives)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(drives);

        var lookup = new DriveLookupCache(drives);
        var errors = new List<string>();
        var mainFolders = MainFoldersOf(lookup);
        var workingOnServer = false;

        foreach (var group in groups.Distinct())
        {
            var name = NameOf(group);
            if (!PathRules.IsFullPath(group.PcRoot))
                errors.Add(TextFormat.Format(Strings.Settings_Error_PcRootNotFull, name));
            else if (WorkingFoldersOnNas)
                workingOnServer |= ValidateWorkingRoot(errors, name, group.PcRoot, mainFolders, lookup);
            else if (PathRules.IsOnNetwork(group.PcRoot, lookup))
                errors.Add(TextFormat.Format(Strings.Settings_Error_PcRootOnNetwork, name, group.PcRoot.Trim()));
        }

        if (workingOnServer)
            AddUnknownMainFolders(errors, mainFolders, Strings.Settings_Error_ServerOfPathUnknown);

        return errors;
    }

    /// <summary>
    /// Checks the root folders on the NAS of the given groups again right before the first write of a synchronization
    /// PC → NAS (docs/rozbor_m4.md, 11; CLAUDE.md, rule 5): not in the temporary mode, a full path, on no server of the
    /// main folder of any group – with the server of every path on the network known –, and not overlapping any other root
    /// folder. A drive letter may have been mapped elsewhere since the settings were saved, and settings.json may have been
    /// edited by hand. Only the texts of the paths and what Windows knows of the drives without the network. Returns the
    /// errors in the language of the application; with any of them nothing is written to the NAS.
    /// </summary>
    public IReadOnlyList<string> ValidateNasRoots(IEnumerable<FolderGroup> groups, IDriveLookup drives)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(drives);

        var lookup = new DriveLookupCache(drives);
        var errors = new List<string>();
        var mainFolders = MainFoldersOf(lookup);
        var chosen = groups.Distinct().ToList();
        var nasOnServer = false;

        foreach (var group in chosen)
            nasOnServer |= ValidateNasRoot(errors, group, NameOf(group), mainFolders, lookup);

        if (nasOnServer)
        {
            // A main folder that is not a full path has no server to compare with.
            foreach (var group in Groups.Where(g => !PathRules.IsFullPath(g.ServerRoot)))
                errors.Add(TextFormat.Format(Strings.Settings_Error_ServerRootNotFull, NameOf(group)));
            AddUnknownMainFolders(errors, mainFolders, Strings.Settings_Error_NasServerUnknown);
        }

        ValidateOverlaps(errors, (a, b) => IsNasRootOf(chosen, a) || IsNasRootOf(chosen, b));
        return errors;

        static bool IsNasRootOf(List<FolderGroup> groups, RootFolder root) => root.IsNas && groups.Contains(root.Group);
    }

    /// <summary>
    /// No root folder lies in the folder of the application (docs/rozbor_m5.md, 2.4): an update or uninstalling would
    /// delete the files there. Only for what the window Settings saves.
    /// </summary>
    public IReadOnlyList<string> ValidateProgramFolder(ProgramFolder program)
    {
        ArgumentNullException.ThrowIfNull(program);

        return Groups
            .SelectMany(group => new[] { group.ServerRoot, group.PcRoot, group.NasRoot }
                .Where(path => PathRules.IsFullPath(path) && program.Contains(path))
                .Select(path => TextFormat.Format(Strings.Settings_Error_FolderInProgram, NameOf(group), path.Trim())))
            .ToList();
    }

    /// <summary>
    /// The main folders of all groups with their servers, against which the working folders on the NAS (the temporary mode)
    /// and the root folders on the NAS are checked. Windows is asked only when one of those lies on the network.
    /// </summary>
    private Lazy<IReadOnlyList<MainFolder>> MainFoldersOf(IDriveLookup drives) =>
        new(() => Groups.Where(g => PathRules.IsFullPath(g.ServerRoot))
            .Select(g => new MainFolder(NameOf(g), g.ServerRoot.Trim(), PathRules.ServerOf(g.ServerRoot, drives)))
            .ToList());

    private void ValidateGroups(List<string> errors, IDriveLookup drives)
    {
        var mainFolders = MainFoldersOf(drives);
        var workingOnServer = false;
        var nasOnServer = false;

        for (var index = 0; index < Groups.Count; index++)
        {
            var group = Groups[index];
            var name = NameOf(group);

            if (string.IsNullOrWhiteSpace(group.Name))
                errors.Add(TextFormat.Format(Strings.Settings_Error_GroupNameMissing, index + 1));

            if (!PathRules.IsFullPath(group.ServerRoot))
                errors.Add(TextFormat.Format(Strings.Settings_Error_ServerRootNotFull, name));

            if (!PathRules.IsFullPath(group.PcRoot))
                errors.Add(TextFormat.Format(Strings.Settings_Error_PcRootNotFull, name));
            else if (WorkingFoldersOnNas)
                workingOnServer |= ValidateWorkingRoot(errors, name, group.PcRoot, mainFolders, drives);
            else if (PathRules.IsOnNetwork(group.PcRoot, drives))
                errors.Add(TextFormat.Format(Strings.Settings_Error_PcRootOnNetwork, name, group.PcRoot.Trim()));

            if (group.HasNasRoot)
                nasOnServer |= ValidateNasRoot(errors, group, name, mainFolders, drives);
        }

        // A main folder whose server is unknown matters only when some working folders (the temporary mode, rule 5b) or a
        // root folder on the NAS lie on a server.
        if (workingOnServer)
            AddUnknownMainFolders(errors, mainFolders, Strings.Settings_Error_ServerOfPathUnknown);
        if (nasOnServer)
            AddUnknownMainFolders(errors, mainFolders, Strings.Settings_Error_NasServerUnknown);

        var duplicates = Groups
            .Where(g => !string.IsNullOrWhiteSpace(g.Name))
            .GroupBy(g => g.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(same => same.Count() > 1);
        foreach (var same in duplicates)
            errors.Add(TextFormat.Format(Strings.Settings_Error_GroupNameDuplicate, same.Key));

        ValidateOverlaps(errors, (_, _) => true);
    }

    /// <summary>
    /// All root folders of all groups against each other – also the server against the PC: if the folders on the PC lay on
    /// the server, the download (M3) would write to the server outside the upload (CLAUDE.md, rule 1). Only the pairs
    /// <paramref name="concerned"/> chooses are reported.
    /// </summary>
    private void ValidateOverlaps(List<string> errors, Func<RootFolder, RootFolder, bool> concerned)
    {
        var roots = Groups
            .SelectMany(g => new[] { new RootFolder(g, g.ServerRoot, false), new RootFolder(g, g.PcRoot, false), new RootFolder(g, g.NasRoot, true) })
            .Where(root => PathRules.IsFullPath(root.Path))
            .ToList();
        for (var i = 0; i < roots.Count; i++)
        {
            for (var j = i + 1; j < roots.Count; j++)
            {
                if (concerned(roots[i], roots[j]) && PathRules.Overlap(roots[i].Path, roots[j].Path))
                    errors.Add(TextFormat.Format(Strings.Settings_Error_RootsOverlap, NameOf(roots[i].Group), roots[i].Path.Trim(), NameOf(roots[j].Group), roots[j].Path.Trim()));
            }
        }
    }

    /// <summary>
    /// Temporary mode (docs/rozbor_m1c.md, 3): the root folder on the PC – the root of the working folders – may lie on
    /// the network, but not on the server of the main folder of any group, because the download writes into the working
    /// folders (CLAUDE.md, rule 1). When its server cannot be found out, it cannot be checked (rule 5b).
    /// </summary>
    private static bool ValidateWorkingRoot(List<string> errors, string name, string path, Lazy<IReadOnlyList<MainFolder>> mainFolders, IDriveLookup drives) =>
        ValidateServerOf(errors, name, path, mainFolders, drives, Strings.Settings_Error_WorkingRootOnServer, Strings.Settings_Error_ServerOfPathUnknown);

    /// <summary>
    /// The root folder on the NAS (docs/rozbor_m4.md, 11; CLAUDE.md, rule 5): empty in the temporary mode; otherwise a full
    /// path that does not lie on the server of the main folder of any group, because the synchronization copies there
    /// without asking. A disk of this computer is all right (a USB disk, the trials).
    /// </summary>
    private bool ValidateNasRoot(List<string> errors, FolderGroup group, string name, Lazy<IReadOnlyList<MainFolder>> mainFolders, IDriveLookup drives)
    {
        if (WorkingFoldersOnNas)
        {
            errors.Add(TextFormat.Format(Strings.Settings_Error_NasRootInTemporaryMode, name, group.NasRoot.Trim()));
            return false;
        }

        if (!PathRules.IsFullPath(group.NasRoot))
        {
            errors.Add(TextFormat.Format(Strings.Settings_Error_NasRootNotFull, name));
            return false;
        }

        return ValidateServerOf(errors, name, group.NasRoot, mainFolders, drives, Strings.Settings_Error_NasRootOnServer, Strings.Settings_Error_NasServerUnknown);
    }

    /// <summary>
    /// The path must not lie on the server of the main folder of any group (<paramref name="onServer"/>), and its server
    /// must be known (<paramref name="unknown"/>). Returns whether it lies on a server, so the main folders with an unknown
    /// server are reported too (<see cref="AddUnknownMainFolders"/>).
    /// </summary>
    private static bool ValidateServerOf(List<string> errors, string name, string path, Lazy<IReadOnlyList<MainFolder>> mainFolders, IDriveLookup drives, string onServer, string unknown)
    {
        var where = PathRules.ServerOf(path, drives);
        switch (where.Location)
        {
            case PathLocation.Unknown:
                errors.Add(TextFormat.Format(unknown, name, path.Trim()));
                return false;

            case PathLocation.Server:
                var same = mainFolders.Value.FirstOrDefault(m => m.Where.Server is { } server && PathRules.SameServer(where.Server!, server));
                if (same is not null)
                    errors.Add(TextFormat.Format(onServer, name, path.Trim(), where.Server, same.Group));
                return true;

            default:
                return false;
        }
    }

    /// <summary>Each main folder whose server cannot be found out: nothing on a server can be checked against it.</summary>
    private static void AddUnknownMainFolders(List<string> errors, Lazy<IReadOnlyList<MainFolder>> mainFolders, string unknown)
    {
        foreach (var main in mainFolders.Value.Where(m => m.Where.Location == PathLocation.Unknown))
            errors.Add(TextFormat.Format(unknown, main.Group, main.Path));
    }

    /// <summary>Main folder of a group and where it lies.</summary>
    private sealed record MainFolder(string Group, string Path, PathServer Where);

    /// <summary>A root folder of a group on the server, on the PC or on the NAS.</summary>
    private sealed record RootFolder(FolderGroup Group, string Path, bool IsNas);

    /// <summary>Only active files are checked (as in M1); the same file name in two groups is all right.</summary>
    private void ValidateFiles(List<string> errors)
    {
        foreach (var group in Groups)
        {
            var groupName = NameOf(group);
            var active = group.Files.Where(f => f.IsActive).ToList();

            foreach (var file in active)
            {
                var fileName = string.IsNullOrWhiteSpace(file.EffectiveName) ? Strings.Settings_Error_Unnamed : file.EffectiveName;
                if (string.IsNullOrWhiteSpace(file.FileName))
                    errors.Add(TextFormat.Format(Strings.Settings_Error_FileNameMissing, groupName, fileName));
                else if (!PathRules.IsValidName(file.FileName))
                    errors.Add(TextFormat.Format(Strings.Settings_Error_FileNameInvalid, groupName, fileName));
            }

            var duplicates = active
                .Where(f => PathRules.IsValidName(f.FileName))
                .GroupBy(f => f.FileName.Trim(), StringComparer.OrdinalIgnoreCase)
                .Where(same => same.Count() > 1);
            foreach (var same in duplicates)
                errors.Add(TextFormat.Format(Strings.Settings_Error_FileDuplicate, groupName, same.Key));
        }
    }

    /// <summary>
    /// Managed folders (docs/rozbor_m3b.md, 3.3): one folder directly in the main folder on the server, so one valid name;
    /// not the Backup on the server, where StorageFerry keeps backups; not the name of Current, Working, Backup or Archive,
    /// with which it would coincide in the root folder on the PC and the NAS; no name twice in a group. Root folders of
    /// groups never overlap, so the folders of two groups cannot either.
    /// </summary>
    private void ValidateManagedFolders(List<string> errors)
    {
        var names = EffectiveFolderNames;
        var side = new (string Name, string Label)[]
        {
            (names.Current, Strings.Folder_Current),
            (names.Working, Strings.Folder_Working),
            (names.Backup, Strings.Folder_Backup),
            (names.Archive, Strings.Folder_Archive),
        };

        foreach (var group in Groups)
        {
            var groupName = NameOf(group);
            foreach (var folder in group.ManagedFolders)
            {
                var name = folder.Name.Trim();
                if (name.Length == 0)
                    errors.Add(TextFormat.Format(Strings.Settings_Error_ManagedFolderEmpty, groupName));
                else if (!PathRules.IsValidName(name))
                    errors.Add(TextFormat.Format(Strings.Settings_Error_ManagedFolderName, groupName, name));
                else if (SameName(name, names.ServerBackup))
                    errors.Add(TextFormat.Format(Strings.Settings_Error_ManagedFolderIsServerBackup, groupName, name));
                else if (side.FirstOrDefault(f => SameName(name, f.Name)) is { Label: { } label })
                    errors.Add(TextFormat.Format(Strings.Settings_Error_ManagedFolderCollides, groupName, name, label));
            }

            var duplicates = group.ManagedFolders
                .Where(f => PathRules.IsValidName(f.Name))
                .GroupBy(f => f.Name.Trim(), StringComparer.OrdinalIgnoreCase)
                .Where(same => same.Count() > 1);
            foreach (var same in duplicates)
                errors.Add(TextFormat.Format(Strings.Settings_Error_ManagedFolderDuplicate, groupName, same.Key));
        }
    }

    private static bool SameName(string a, string? b) => string.Equals(a.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

    private void ValidateFolderNames(List<string> errors)
    {
        var names = EffectiveFolderNames;
        var folders = new (string Name, string Label)[]
        {
            (names.ServerBackup, Strings.Folder_ServerBackupOnServer),
            (names.Current, Strings.Folder_Current),
            (names.Working, Strings.Folder_Working),
            (names.Backup, Strings.Folder_Backup),
            (names.Archive, Strings.Folder_Archive),
        };

        foreach (var (name, label) in folders)
        {
            if (string.IsNullOrWhiteSpace(name))
                errors.Add(TextFormat.Format(Strings.Settings_Error_FolderNameMissing, label));
            else if (!PathRules.IsValidName(name))
                errors.Add(TextFormat.Format(Strings.Settings_Error_FolderNameInvalid, label));
        }

        // Current, Working, Backup and Archive lie side by side on the PC and the NAS; Backup on the server may have the
        // same name as Backup there (the default names are the same).
        var side = folders.Skip(1).Where(f => PathRules.IsValidName(f.Name)).ToList();
        for (var i = 0; i < side.Count; i++)
        {
            for (var j = i + 1; j < side.Count; j++)
            {
                if (string.Equals(side[i].Name.Trim(), side[j].Name.Trim(), StringComparison.OrdinalIgnoreCase))
                    errors.Add(TextFormat.Format(Strings.Settings_Error_FolderNamesSame, side[i].Label, side[j].Label));
            }
        }
    }
}

// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;

namespace StorageFerry.Core.Services;

/// <summary>
/// Check before the first write of a download or an upload (docs/rozbor_m3.md, 10.1, approved 30 November 2026): when the
/// root folder of the working folders of some group would now lie on the server of a main folder (the temporary mode) or on
/// the network (outside it) – a drive letter may have been mapped elsewhere –, the operation does not start and nothing is
/// written (CLAUDE.md, rule 1). Neither does it with settings the window Settings would refuse, from a damaged settings.json
/// or one edited by hand (docs/bezpecnost.md, finding 9).
/// </summary>
public static class WorkingFoldersGuard
{
    /// <summary>The errors that stop the operation, in the language of the application; empty when it may start.</summary>
    public static IReadOnlyList<string> Check(AppSettings settings, IEnumerable<CheckItem> items, IDriveLookup drives)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(items);
        return Check(settings, items.Select(item => item.Group), drives);
    }

    /// <summary>The same for the groups of the files and of the managed folders of the operation (docs/rozbor_m3b.md, 6.3 and 7.3).</summary>
    public static IReadOnlyList<string> Check(AppSettings settings, IEnumerable<FolderGroup> groups, IDriveLookup drives)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(groups);
        return settings.ValidateLoaded().Union(settings.ValidateWorkingFolders(groups.Distinct(), drives)).ToList();
    }
}

// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

namespace StorageFerry.Core.Models;

/// <summary>
/// So many files of one managed folder changed at once – or are about to be overwritten at once – that the user has to know
/// it and to confirm it (CLAUDE.md, rule 12; docs/rozbor_m4c.md, 3): the managed folders have no backups, so after
/// ransomware on one side a single transfer would leave no good copy anywhere.
/// </summary>
/// <param name="Changed">The files that changed, or the ones about to be overwritten.</param>
/// <param name="Known">The files of the folder the application knows on both sides; new files are not among them.</param>
public sealed record MassChange(int Changed, int Known)
{
    /// <summary>So many files always count.</summary>
    public const int Many = 20;

    /// <summary>So many files count when they are more than a half of the known ones, so small folders are guarded too.</summary>
    public const int Several = 5;

    /// <summary>The mass change, or null when so few files are no reason to ask.</summary>
    public static MassChange? Of(int changed, int known) =>
        changed >= Many || (changed >= Several && changed * 2 > known) ? new MassChange(changed, known) : null;
}

/// <summary>A managed folder with a mass change on the PC: the synchronization asks before it overwrites its copies on the NAS.</summary>
/// <param name="FolderName">Name of the managed folder.</param>
/// <param name="Change">How many copies would be overwritten and how many files are known on both sides.</param>
/// <param name="Target">The managed folder on the NAS.</param>
public sealed record NasMassChange(string FolderName, MassChange Change, string Target);

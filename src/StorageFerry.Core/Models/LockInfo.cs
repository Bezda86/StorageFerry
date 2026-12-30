// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using StorageFerry.Core.Services;
using StorageFerry.Localization;

namespace StorageFerry.Core.Models;

/// <summary>Program that left the lock file next to a document.</summary>
public enum LockApplication
{
    /// <summary>LibreOffice: .~lock.name# with the user, the computer and the time.</summary>
    LibreOffice,

    /// <summary>Microsoft Office: ~$name with the user only.</summary>
    MicrosoftOffice,
}

/// <summary>
/// Who has the file open (reference: LockInfo): the program, the user, the computer (LibreOffice only) and since when
/// (local time: from the lock of LibreOffice, otherwise the time of the lock file). The application never deletes a lock.
/// </summary>
public sealed record LockInfo(LockApplication Application, string? User, string? Host, DateTime Since, string LockFilePath)
{
    /// <summary>A lock older than this may have been left behind by a crash.</summary>
    public static readonly TimeSpan OldAfter = TimeSpan.FromDays(1);

    /// <summary>Names of the processes of LibreOffice on Windows (the main program and its starter).</summary>
    public static readonly IReadOnlyList<string> LibreOfficeProcesses = ["soffice.bin", "soffice"];

    /// <summary>Name of the lock file, e.g. ".~lock.Seznam.ods#" – the user deletes it by hand when it is left behind.</summary>
    public string LockFileName => Path.GetFileName(LockFilePath);

    /// <summary>The lock was written on this computer (LibreOffice writes the name of the computer, Office does not).</summary>
    public bool IsThisComputer => Host is not null && PathRules.SameServer(Host, Environment.MachineName);

    /// <summary>Name of the program for the texts.</summary>
    public string ApplicationName => Application == LockApplication.LibreOffice ? Strings.Lock_App_LibreOffice : Strings.Lock_App_MicrosoftOffice;

    /// <summary>
    /// Who, where and since when, as part of a sentence in the language of the application: "Kája Novák on the computer
    /// PC-SKLEP (LibreOffice), since 29/11/2026 14:10" or "on this computer (LibreOffice), since …".
    /// </summary>
    public string Describe()
    {
        var since = Since.ToString("g", CultureInfo.CurrentCulture);
        if (IsThisComputer)
            return TextFormat.Format(Strings.Lock_OnThisComputer, ApplicationName, since);

        var user = string.IsNullOrWhiteSpace(User) ? Strings.Lock_UnknownUser : User;
        return Host is null
            ? TextFormat.Format(Strings.Lock_ByUser, user, ApplicationName, since)
            : TextFormat.Format(Strings.Lock_ByUserOnComputer, user, Host, ApplicationName, since);
    }

    /// <summary>
    /// Advice when the lock was probably left behind by a crash (docs/rozbor_m2.md, 5), or null: a lock of LibreOffice
    /// from this computer while LibreOffice does not run here, or any other lock older than a day.
    /// </summary>
    public string? StaleAdvice(IProcessList processes, DateTime nowLocal)
    {
        ArgumentNullException.ThrowIfNull(processes);

        if (Application == LockApplication.LibreOffice && IsThisComputer)
        {
            return LibreOfficeProcesses.Any(processes.IsRunning)
                ? null
                : TextFormat.Format(Strings.Lock_LeftAfterCrash, ApplicationName, LockFileName);
        }

        return nowLocal - Since > OldAfter ? TextFormat.Format(Strings.Lock_Old, LockFileName) : null;
    }
}

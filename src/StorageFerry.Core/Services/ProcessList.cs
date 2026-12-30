// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Diagnostics;

namespace StorageFerry.Core.Services;

/// <summary>Whether a program runs on this computer; the tests give a list of their own.</summary>
public interface IProcessList
{
    /// <summary>A process of the name runs ("soffice.bin" – without ".exe").</summary>
    bool IsRunning(string processName);
}

/// <summary>Processes of this computer from Windows; only the list is read.</summary>
public sealed class SystemProcessList : IProcessList
{
    public bool IsRunning(string processName)
    {
        var processes = Process.GetProcessesByName(processName);
        try
        {
            return processes.Length > 0;
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
    }
}

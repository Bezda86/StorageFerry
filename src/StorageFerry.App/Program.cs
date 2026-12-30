// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.IO;
using StorageFerry.App.Services;
using StorageFerry.Core.Updates;
using Velopack;

namespace StorageFerry.App;

/// <summary>
/// Start of StorageFerry.exe. Velopack goes before everything else – the settings, the language, the lock of the single
/// instance –, because Setup.exe and Update.exe start the program with parameters of their own and expect it to end at
/// once (docs/rozbor_m5.md, 2.3). It is not called where the application cannot be updated, and it never installs
/// anything by itself at the start (CLAUDE.md, rule 14).
/// </summary>
internal static class Program
{
    /// <summary>--veloapp-install, --veloapp-updated, --veloapp-obsolete and --veloapp-uninstall.</summary>
    private const string InstallerParameter = "--veloapp-";

    [STAThread]
    private static int Main(string[] args)
    {
        var folder = ProgramFolder.Of(Environment.ProcessPath, new WindowsDriveLookup());
        if (folder.CanBeUpdated)
        {
            try
            {
                VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                folder = folder.AsNotWritable();
            }
        }

        // Velopack has ended the program already; where it was not called, the installer must not get a window either.
        if (args.Length > 0 && args[0].StartsWith(InstallerParameter, StringComparison.OrdinalIgnoreCase))
            return 0;

        var app = new App { ProgramFolder = folder };
        app.InitializeComponent();
        return app.Run();
    }
}

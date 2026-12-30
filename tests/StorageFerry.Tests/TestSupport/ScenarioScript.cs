// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Diagnostics;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;

namespace StorageFerry.Tests.TestSupport;

/// <summary>
/// Runs the script of the test states (tools/zkusebni_stavy.ps1) into a temporary folder and reads its data as the
/// application does. The server and the NAS that never answer are UNC paths: here they "do not answer" without any network.
/// The script sees its own %APPDATA% in the temporary folder, so not even a broken check could reach the real data.
/// </summary>
public abstract class ScenarioScript : IDisposable
{
    private protected TempWorkspace Ws { get; } = new();

    /// <summary>The folder of the parameter -Slozka.</summary>
    private protected string Target => Path.Combine(Ws.Root, "zkouska");

    public virtual void Dispose()
    {
        Ws.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>%APPDATA% as the script sees it.</summary>
    private protected string AppData => Path.Combine(Ws.Root, "script-appdata");

    private protected (int ExitCode, string Output) RunScript(params string[] arguments)
    {
        var start = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(Repository.Root, "tools", "zkusebni_stavy.ps1") }.Concat(arguments))
            start.ArgumentList.Add(argument);
        start.Environment["APPDATA"] = AppData;

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    private protected static ServerSyncService WithoutNetwork() => new()
    {
        Processes = new FakeProcessList(),
        NewRound = timeout => new ReachabilityCache(timeout, path => !path.StartsWith(@"\\", StringComparison.Ordinal) && Directory.Exists(path)),
    };

    /// <summary>A service for the download and the upload: without the network, the gap and the local temporary folder in the workspace.</summary>
    private protected ServerSyncService OperationService() => new()
    {
        Processes = new FakeProcessList(),
        NewRound = timeout => new ReachabilityCache(timeout, path => !path.StartsWith(@"\\", StringComparison.Ordinal) && Directory.Exists(path)),
        FinalCheckGap = TimeSpan.Zero,
        LocalTempFolder = Path.Combine(Ws.Root, "localtemp"),
    };

    /// <summary>The data of the script as the application reads them: valid, without errors.</summary>
    private protected (AppSettings Settings, SyncStateData State) Load()
    {
        var store = new AppDataStore(Path.Combine(Target, "data"));
        var settings = store.LoadSettings(out var settingsError);
        var state = store.LoadState(out var stateError);
        Assert.Null(settingsError);
        Assert.Null(stateError);
        Assert.Empty(settings.Validate(new FakeDriveLookup()));
        return (settings, state);
    }
}

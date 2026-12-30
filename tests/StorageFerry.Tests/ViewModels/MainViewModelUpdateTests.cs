// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Security.Cryptography;
using System.Text;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Core.Updates;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;
using StorageFerry.ViewModels;

namespace StorageFerry.Tests.ViewModels;

/// <summary>
/// New versions in the main window (docs/rozbor_m5.md, 5 and 10; CLAUDE.md, rule 14): after the start the application only
/// finds out whether there is one, at most once a day; the download and the installation need a click and an answer, never
/// run beside another operation and nothing starts after them. The releases are in the memory of the test.
/// </summary>
public sealed class MainViewModelUpdateTests : NasWindowTests, IDisposable
{
    private const string Old = "0.4.0";
    private const string New = "0.4.1";

    private readonly UpdateFixture _updates;

    public MainViewModelUpdateTests() => _updates = new UpdateFixture(Ws, Clock);

    void IDisposable.Dispose()
    {
        Dispose();
        _updates.Dispose();
    }

    private UpdateState SavedState => Store.LoadState(out _).Updates;

    private string[] Requests => [.. _updates.Source.Requests];

    private static string Available => Format(Strings.Log_UpdateAvailable, New);

    /// <summary>The application starts and the check in the background ends.</summary>
    private async Task<MainViewModel> StartAsync(string version = Old, NasSyncService? nas = null, ServerSyncService? server = null)
    {
        var vm = await CreateAndInitializeAsync(nas, server, _updates.Build(), version);
        await EndOf(vm.LastUpdateCheck);
        return vm;
    }

    private void SaveUpdates(UpdateState updates) => Store.SaveState(new SyncStateData { Updates = updates });

    private static List<LogEntryViewModel> Problems(MainViewModel vm) => vm.LogEntries.Where(entry => entry.Level is LogLevel.Warning or LogLevel.Error).ToList();

    // ------------------------------------------------------------------ After the start

    [Fact]
    public async Task ANewVersion_IsOffered_AndNothingIsDownloaded()
    {
        _updates.Publish(New);

        var vm = await StartAsync();

        Assert.True(vm.ShowsUpdate);
        Assert.True(vm.UpdateCommand.CanExecute(null));
        Assert.Equal(Format(Strings.Main_Update, New), vm.UpdateText);
        Assert.Equal(1, Log(vm).Count(line => line == Available));
        Assert.Equal([FakeReleases.ListName], Requests);
        Assert.Equal((Now.UtcDateTime, New, (string?)null, Old), (SavedState.LastCheckUtc, SavedState.KnownVersion, SavedState.Installing, SavedState.LastRun));
        Assert.Empty(Dialogs.Confirmations);
        Assert.Empty(Dialogs.WhatsNewWindows);
        Assert.Empty(_updates.Installer.FilesInFolder);
    }

    /// <summary>With the latest version nothing is said; that is known until tomorrow.</summary>
    [Fact]
    public async Task WithTheLatestVersion_ThereIsNoButtonAndNoLine()
    {
        _updates.Publish(Old);

        var vm = await StartAsync();

        Assert.False(vm.ShowsUpdate);
        Assert.False(vm.UpdateCommand.CanExecute(null));
        Assert.DoesNotContain(Log(vm), line => line.Contains(Old, StringComparison.Ordinal) && line != vm.LogEntries[^1].Message);
        Assert.Empty(Problems(vm));
        Assert.Equal((Now.UtcDateTime, (string?)null), (SavedState.LastCheckUtc, SavedState.KnownVersion));
    }

    /// <summary>The second start of the day shows the button from state.json without the network; tomorrow the list is read again.</summary>
    [Fact]
    public async Task ItIsLookedForOnceADay()
    {
        _updates.Publish(New);
        await StartAsync();

        var again = await StartAsync();
        Assert.Single(Requests);
        Assert.True(again.ShowsUpdate);
        Assert.Equal(1, Log(again).Count(line => line == Available));

        Clock.Advance(TimeSpan.FromDays(1));
        _updates.Withdraw(New);
        var tomorrow = await StartAsync();
        Assert.Equal(2, Requests.Length);
        Assert.False(tomorrow.ShowsUpdate);
        Assert.Null(SavedState.KnownVersion);
    }

    /// <summary>Without the internet or a release the window says nothing, only log.txt, and the next start tries it again.</summary>
    [Fact]
    public async Task ACheckThatFailed_IsOnlyInTheLogFile_AndIsRepeated()
    {
        var vm = await StartAsync();

        Assert.False(vm.ShowsUpdate);
        Assert.Empty(Problems(vm));
        Assert.Contains(File.ReadAllLines(Store.LogPath), line => line.EndsWith(Format(Strings.Log_UpdateCheckFailed, "404 (Not Found)"), StringComparison.Ordinal));
        Assert.False(File.Exists(Store.StatePath));

        await StartAsync();
        Assert.Equal(2, Requests.Length);
    }

    /// <summary>Somebody else signed the list: the user has to know that, also without a click.</summary>
    [Fact]
    public async Task AListWithAWrongSignature_IsAnErrorInTheLog()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        _updates.Publish(New, signedBy: other);

        var vm = await StartAsync();

        Assert.False(vm.ShowsUpdate);
        var problem = Assert.Single(Problems(vm));
        Assert.Equal((LogLevel.Error, Format(Strings.Log_UpdateCheckFailed, Strings.Update_BadSignature)), (problem.Level, problem.Message));
        Assert.Equal([FakeReleases.ListName], Requests);
        Assert.False(File.Exists(Store.StatePath));
    }

    /// <summary>Switched off in Settings: no network after the start; Check now works anyway.</summary>
    [Fact]
    public async Task SwitchedOff_NothingIsCalledUntilTheClick()
    {
        Store.SaveSettings(new AppSettings { CheckForUpdates = false });
        _updates.Publish(New);

        var vm = await StartAsync();
        Assert.Empty(Requests);
        Assert.False(vm.ShowsUpdate);

        await vm.UpdateCheck.CheckNowCommand.ExecuteAsync();
        Assert.Equal([FakeReleases.ListName], Requests);
        Assert.True(vm.ShowsUpdate);
    }

    /// <summary>
    /// Without the keys of the author or outside the installation nothing is called and nothing offered, not even a version
    /// known from before – and the block in Settings says why.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhereItCannotBeUpdated_NothingIsCalledAndNothingOffered(bool withoutKeys)
    {
        _updates.Publish(New);
        SaveUpdates(new UpdateState { KnownVersion = New, LastRun = Old });
        if (withoutKeys)
            _updates.PublicKeys = [];
        else
            _updates.Folder = ProgramFolder.NotPackaged;

        var vm = await StartAsync();

        Assert.False(vm.ShowsUpdate);
        Assert.False(vm.UpdateCommand.CanExecute(null));
        Assert.DoesNotContain(Available, Log(vm));
        Assert.False(vm.UpdateCheck.IsAvailable);
        Assert.False(vm.UpdateCheck.CheckNowCommand.CanExecute(null));
        Assert.Equal((withoutKeys ? Strings.Update_NoKeys : Strings.Update_NotPackaged, false), (vm.UpdateCheck.Text, vm.UpdateCheck.IsProblem));
        await vm.UpdateCommand.ExecuteAsync();
        await vm.UpdateCheck.CheckNowCommand.ExecuteAsync();
        Assert.Empty(Requests);
        Assert.Empty(Problems(vm));
    }

    /// <summary>
    /// The state could not be read and its file is still there: what is found out about versions is not written over it.
    /// </summary>
    [Fact]
    public async Task AStateThatCouldNotBeRead_IsNotOverwritten()
    {
        _updates.Publish(New);
        const string damaged = "{ tohle není JSON";
        File.WriteAllText(Store.StatePath, damaged);

        var vm = await StartAsync();
        await vm.UpdateCheck.CheckNowCommand.ExecuteAsync();

        Assert.True(vm.ShowsUpdate);
        Assert.False(File.Exists(Store.StatePath));
        Assert.Equal(damaged, File.ReadAllText(Assert.Single(Directory.GetFiles(Ws.AppData, "state*"))));
    }

    [Fact]
    public async Task ClosedDuringTheCheck_NothingIsSaidNorSaved()
    {
        _updates.Publish(New);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _updates.Source.Answer = async (_, _, token) =>
        {
            asked.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Stream.Null;
        };
        var vm = await CreateAndInitializeAsync(updates: _updates.Build());
        await EndOf(asked.Task);
        var lines = vm.LogEntries.Count;

        vm.Dispose();
        await EndOf(vm.LastUpdateCheck);

        Assert.Equal(lines, vm.LogEntries.Count);
        Assert.False(File.Exists(Store.StatePath));
        Assert.DoesNotContain(File.ReadAllLines(Store.LogPath), line => line.Contains("WARN", StringComparison.Ordinal) || line.Contains("ERROR", StringComparison.Ordinal));
    }

    /// <summary>
    /// The check ends while a download saves state.json from another thread: the file is left to the download, and its last
    /// save takes what the check found out.
    /// </summary>
    [Fact]
    public async Task TheCheckEndsDuringADownload_TheStateIsSavedOnlyByTheDownload()
    {
        SaveGroup(0, "Seznam.ods");
        _updates.Publish(New);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _updates.Source.Answer = async (_, content, _) =>
        {
            await answer.Task;
            return new MemoryStream(content);
        };
        var vm = await CreateAndInitializeAsync(updates: _updates.Build());
        var before = File.ReadAllText(Store.StatePath);
        string? during = null;
        OnServerPoint = (_, _) =>
        {
            if (during is not null)
                return;
            answer.SetResult();
            Assert.True(vm.LastUpdateCheck.Wait(TimeSpan.FromSeconds(10)));
            during = File.ReadAllText(Store.StatePath);
        };

        await vm.DownloadCommand.ExecuteAsync();

        Assert.Equal(before, during);
        Assert.Equal((Now.UtcDateTime, New), (SavedState.LastCheckUtc, SavedState.KnownVersion));
        Assert.Contains(Available, Log(vm));
        Assert.True(vm.ShowsUpdate);
    }

    // ------------------------------------------------------------------ Check now in Settings

    [Fact]
    public async Task CheckNow_SaysWhatItFound()
    {
        _updates.Publish(Old);
        var vm = await StartAsync();
        var texts = new List<string>();
        vm.UpdateCheck.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(UpdateCheckViewModel.Text))
                texts.Add(vm.UpdateCheck.Text);
        };
        Assert.Equal((string.Empty, false), (vm.UpdateCheck.Text, vm.UpdateCheck.IsProblem));

        await vm.UpdateCheck.CheckNowCommand.ExecuteAsync();
        _updates.Publish(New);
        await vm.UpdateCheck.CheckNowCommand.ExecuteAsync();

        Assert.Equal([Strings.Main_Busy_CheckingUpdate, Format(Strings.Update_Latest, Old), Strings.Main_Busy_CheckingUpdate, Available], texts);
        Assert.False(vm.UpdateCheck.IsProblem);
        Assert.True(vm.ShowsUpdate);
        Assert.Equal(1, Log(vm).Count(line => line == Available));
        Assert.Empty(Problems(vm));
    }

    [Theory]
    [InlineData(true, LogLevel.Error)]
    [InlineData(false, LogLevel.Warning)]
    public async Task CheckNow_SaysWhatFailed(bool wrongSignature, LogLevel level)
    {
        Store.SaveSettings(new AppSettings { CheckForUpdates = false });
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        if (wrongSignature)
            _updates.Publish(New, signedBy: other);
        var vm = await StartAsync();

        await vm.UpdateCheck.CheckNowCommand.ExecuteAsync();

        var text = Format(Strings.Log_UpdateCheckFailed, wrongSignature ? Strings.Update_BadSignature : "404 (Not Found)");
        Assert.Equal((text, true), (vm.UpdateCheck.Text, vm.UpdateCheck.IsProblem));
        var problem = Assert.Single(Problems(vm));
        Assert.Equal((level, text), (problem.Level, problem.Message));
        Assert.True(vm.UpdateCheck.CheckNowCommand.CanExecute(null));
    }

    /// <summary>The window Settings gets both blocks of the main window: a found version is on its button too, and the version is the same.</summary>
    [Fact]
    public async Task Settings_HaveTheBlocksOfTheMainWindow()
    {
        var vm = await StartAsync();

        await vm.OpenSettingsCommand.ExecuteAsync();

        Assert.Same(vm.UpdateCheck, Dialogs.Updates);
        Assert.Same(vm.About, Dialogs.About);
    }

    // ------------------------------------------------------------------ Update to …

    /// <summary>The answer No, which is the default one: only the list was read.</summary>
    [Fact]
    public async Task WithoutTheAnswerYes_NothingIsDownloaded()
    {
        _updates.Publish(New, new string('a', 1_600_000));
        Dialogs.OnConfirm = (_, _) => false;
        var vm = await StartAsync();
        var lines = vm.LogEntries.Count;

        await vm.UpdateCommand.ExecuteAsync();

        Assert.Equal([Format(Strings.Update_Question, Strings.App_Name, Old, New, 2)], Dialogs.Confirmations);
        Assert.Equal([FakeReleases.ListName, FakeReleases.ListName], Requests);
        Assert.Empty(_updates.Installer.FilesInFolder);
        Assert.Empty(_updates.Installer.Started);
        Assert.Equal(0, Shell.Closed);
        Assert.Equal(lines, vm.LogEntries.Count);
        Assert.True(vm.ShowsUpdate);
        Assert.False(vm.IsBusy);
    }

    /// <summary>
    /// The whole way: the progress, the installed version in state.json before Update.exe starts, and the end of the
    /// application without a question.
    /// </summary>
    [Fact]
    public async Task AfterTheAnswerYes_ItIsDownloadedInstalledAndTheApplicationEnds()
    {
        var release = _updates.Publish(New, new string('a', 3_000_000));
        _updates.Source.Answer = (name, content, _) => Task.FromResult<Stream>(name == FakeReleases.ListName ? new MemoryStream(content) : new StreamInPieces(content, 100_000, (_, _) => Task.CompletedTask));
        var vm = await StartAsync();
        var busy = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.BusyText))
                busy.Add($"{vm.BusyText} {vm.ProgressValue}/{vm.ProgressMaximum}");
        };
        UpdateState? whenStarted = null;
        _updates.Installer.OnStart = () => whenStarted = SavedState;
        bool? closes = null;
        Shell.OnClose = () => closes = vm.IsBusy && vm.ConfirmClose();

        await vm.UpdateCommand.ExecuteAsync();

        Assert.Equal([release.Package.FileName], _updates.Installer.FilesInFolder);
        Assert.Equal(new Version(New), Assert.Single(_updates.Installer.Started).Version);
        Assert.Equal((New, Old), (whenStarted?.Installing, whenStarted?.LastRun));
        Assert.Equal([0], Shell.ExitCodes);
        Assert.True(closes);
        Assert.Single(Dialogs.Confirmations);
        Assert.Equal(
            [
                $"{Strings.Main_Busy_CheckingUpdate} 0/0",
                .. Enumerable.Range(0, 4).Select(megabytes => $"{Format(Strings.Main_Busy_DownloadingUpdate, New, megabytes, 3)} {megabytes}/3"),
                " 3/3",
            ],
            busy);
        Assert.Empty(Problems(vm));
        Assert.Equal(New, SavedState.Installing);
    }

    /// <summary>From the start of Update.exe the application only ends: neither a waiting synchronization nor a button starts anything.</summary>
    [Fact]
    public async Task AfterUpdateExeStarted_NoOtherOperationRuns()
    {
        var settings = SaveGroup(1, "Seznam.ods");
        settings.AutoSyncToNas = true;
        settings.AutoSyncDelayMinutes = 5;
        Store.SaveSettings(settings);
        _updates.Publish(New);
        var vm = await StartAsync();
        _updates.Installer.OnStart = () => Clock.Advance(TimeSpan.FromMinutes(5));

        await vm.UpdateCommand.ExecuteAsync();
        await EndOf(vm.LastAutoSync);
        await vm.CheckServerCommand.ExecuteAsync();
        await vm.SyncNasCommand.ExecuteAsync();

        Assert.Equal([0], Shell.ExitCodes);
        Assert.False(Directory.Exists(Group.NasRoot));
        Assert.Equal(Available, vm.LogEntries[0].Message);
    }

    /// <summary>The automatic synchronization waits for an update that fails, and then it runs.</summary>
    [Fact]
    public async Task AfterAnUpdateThatFailed_TheWaitingSynchronizationRuns()
    {
        var settings = SaveGroup(1, "Seznam.ods");
        settings.AutoSyncToNas = true;
        settings.AutoSyncDelayMinutes = 5;
        Store.SaveSettings(settings);
        _updates.Publish(New);
        var vm = await StartAsync();
        _updates.Installer.OnStart = () =>
        {
            Clock.Advance(TimeSpan.FromMinutes(5));
            Assert.False(Directory.Exists(Group.NasRoot));
            throw new FileNotFoundException("Update.exe chybí");
        };

        await vm.UpdateCommand.ExecuteAsync();
        await EndOf(vm.LastAutoSync);

        Assert.True(File.Exists(Nas("Working", "Seznam.ods")));
        Assert.Equal(0, Shell.Closed);
    }

    /// <summary>During an operation the button is hidden and nothing starts; after it the button is back.</summary>
    [Fact]
    public async Task DuringAnotherOperation_ItDoesNotStart()
    {
        SaveGroup(0, "Seznam.ods");
        _updates.Publish(New);
        var vm = await StartAsync();
        (bool Shown, bool CanUpdate)? during = null;
        var requests = Requests.Length;
        OnServerPoint = (_, _) => during ??= (vm.ShowsUpdate, vm.UpdateCommand.CanExecute(null));

        await vm.DownloadCommand.ExecuteAsync();

        Assert.Equal((false, false), during);
        Assert.Equal(requests, Requests.Length);
        Assert.True(vm.ShowsUpdate);
        Assert.True(vm.UpdateCommand.CanExecute(null));
    }

    /// <summary>While the package is downloaded, no button with files works and the window asks before it closes.</summary>
    [Fact]
    public async Task DuringTheUpdate_NoOtherOperationStarts()
    {
        SaveGroup(1, "Seznam.ods");
        _updates.Publish(New);
        MainViewModel? vm = null;
        bool[]? during = null;
        _updates.Source.Answer = (name, content, _) =>
        {
            if (name != FakeReleases.ListName)
                during = [vm!.CheckServerCommand.CanExecute(null), vm.DownloadCommand.CanExecute(null), vm.UploadCommand.CanExecute(null), vm.SyncNasCommand.CanExecute(null), vm.ShowsUpdate, vm.UpdateCommand.CanExecute(null)];
            return Task.FromResult<Stream>(new MemoryStream(content));
        };
        vm = await StartAsync();
        Assert.True(vm.CheckServerCommand.CanExecute(null));

        await vm.UpdateCommand.ExecuteAsync();

        Assert.NotNull(during);
        Assert.DoesNotContain(true, during);
    }

    public static TheoryData<string> Failures => ["balíček", "spojení", "Update.exe", "seznam"];

    /// <summary>
    /// Whatever fails is one line in the log. The application goes on, the installation is not reported by the next start
    /// and the button can be used again.
    /// </summary>
    [Theory]
    [MemberData(nameof(Failures))]
    public async Task WhenItFails_TheApplicationGoesOn(string what)
    {
        var release = _updates.Publish(New);
        var vm = await StartAsync();
        var content = _updates.Source.Packages[release.Package.FileName];
        var list = _updates.Source.List;
        string reason;
        switch (what)
        {
            case "balíček":
                _updates.Source.Packages[release.Package.FileName] = Encoding.UTF8.GetBytes("podvržená");
                reason = Strings.Update_BadPackage;
                break;
            case "spojení":
                _updates.Source.Packages.Clear();
                reason = "404 (Not Found)";
                break;
            case "Update.exe":
                _updates.Installer.OnStart = () => throw new InvalidOperationException("obal", new FileNotFoundException("Update.exe chybí"));
                reason = "Update.exe chybí";
                break;
            default:
                _updates.Source.List = [];
                reason = Strings.Update_BadSignature;
                break;
        }

        await vm.UpdateCommand.ExecuteAsync();

        var problem = Assert.Single(Problems(vm));
        Assert.Equal((LogLevel.Error, Format(Strings.Log_UpdateFailed, New, reason)), (problem.Level, problem.Message));
        Assert.Empty(_updates.Installer.Started);
        Assert.Equal(0, Shell.Closed);
        Assert.Null(SavedState.Installing);
        Assert.True(vm.ShowsUpdate);
        Assert.False(vm.IsBusy);
        Assert.Equal((0, 0), (vm.ProgressValue, vm.ProgressMaximum));

        _updates.Source.Packages[release.Package.FileName] = content;
        _updates.Source.List = list;
        _updates.Installer.OnStart = () => { };
        await vm.UpdateCommand.ExecuteAsync();
        Assert.Single(_updates.Installer.Started);
        Assert.Equal([0], Shell.ExitCodes);
    }

    /// <summary>The version was taken back since the check: nothing to ask about.</summary>
    [Fact]
    public async Task AVersionTakenBack_IsNotInstalled()
    {
        _updates.Publish(New);
        var vm = await StartAsync();
        _updates.Withdraw(New);

        await vm.UpdateCommand.ExecuteAsync();

        Assert.Equal(Format(Strings.Update_Latest, Old), vm.LogEntries[0].Message);
        Assert.False(vm.ShowsUpdate);
        Assert.Empty(Dialogs.Confirmations);
        Assert.Empty(_updates.Installer.FilesInFolder);
    }

    /// <summary>A still newer version came since the check: the question is about that one.</summary>
    [Fact]
    public async Task AStillNewerVersion_IsTheOneTheQuestionIsAbout()
    {
        _updates.Publish(New);
        var vm = await StartAsync();
        _updates.Publish("0.5.0");

        await vm.UpdateCommand.ExecuteAsync();

        Assert.Equal([Format(Strings.Update_Question, Strings.App_Name, Old, "0.5.0", 0)], Dialogs.Confirmations);
        Assert.Equal(new Version(0, 5, 0), Assert.Single(_updates.Installer.Started).Version);
        Assert.Equal("0.5.0", SavedState.Installing);
    }

    [Fact]
    public async Task ClosedDuringTheDownload_NothingIsInstalled()
    {
        _updates.Publish(New);
        var vm = await StartAsync();
        var lines = vm.LogEntries.Count;
        _updates.Source.Answer = async (name, content, token) =>
        {
            if (name == FakeReleases.ListName)
                return new MemoryStream(content);
            vm.Dispose();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Stream.Null;
        };

        await EndOf(vm.UpdateCommand.ExecuteAsync());

        Assert.Equal(lines, vm.LogEntries.Count);
        Assert.Empty(_updates.Installer.FilesInFolder);
        Assert.Empty(_updates.Installer.Started);
        Assert.Equal(0, Shell.Closed);
        Assert.Null(SavedState.Installing);
    }

    // ------------------------------------------------------------------ The first start after an update

    [Fact]
    public async Task AfterTheUpdate_TheLogSaysSo_AndWhatsNewComesOnce()
    {
        SaveUpdates(new UpdateState { LastRun = Old, Installing = New, KnownVersion = New, LastCheckUtc = Now.UtcDateTime });

        var vm = await StartAsync(New);

        Assert.Contains(vm.LogEntries, entry => entry.Level == LogLevel.Success && entry.Message == Format(Strings.Log_Updated, Old, New));
        var version = Assert.Single(Assert.Single(Dialogs.WhatsNewWindows).Versions);
        Assert.Equal((Format(Strings.WhatsNew_Version, New), $"od {Old}"), (version.Header, Assert.Single(version.Changes)));
        Assert.Equal((New, (string?)null), (SavedState.LastRun, SavedState.Installing));
        Assert.False(vm.ShowsUpdate);

        var again = await StartAsync(New);
        Assert.Single(Dialogs.WhatsNewWindows);
        Assert.DoesNotContain(Format(Strings.Log_Updated, Old, New), Log(again));
    }

    /// <summary>A version without a text for its changes: only the line in the log, no empty window.</summary>
    [Fact]
    public async Task WithoutChanges_ThereIsNoWindow()
    {
        SaveUpdates(new UpdateState { LastRun = Old });

        var vm = await CreateAndInitializeAsync(updates: null, version: "0.4.1");

        Assert.Contains(Format(Strings.Log_Updated, Old, New), Log(vm));
        Assert.Equal(WhatsNew.Since(new Version(Old), new Version(New)).Count, Dialogs.WhatsNewWindows.Count);
    }

    /// <summary>The old version started again, because another program had a file of the application open: the log says where to look.</summary>
    [Fact]
    public async Task AnUpdateThatDidNotHappen_IsReportedOnce()
    {
        SaveUpdates(new UpdateState { LastRun = Old, Installing = New, KnownVersion = New, LastCheckUtc = Now.UtcDateTime });

        var vm = await StartAsync();

        var problem = Assert.Single(Problems(vm));
        Assert.Equal((LogLevel.Warning, Format(Strings.Log_UpdateNotInstalled, New, Old, _updates.Installer.LogPath)), (problem.Level, problem.Message));
        Assert.Empty(Dialogs.WhatsNewWindows);
        Assert.True(vm.ShowsUpdate);
        Assert.Null(SavedState.Installing);

        Assert.Empty(Problems(await StartAsync()));
    }

    /// <summary>The first start after an installation and a return to an older version have nothing new to show.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("0.5.0")]
    [InlineData("nesmysl")]
    public async Task WithoutAnOlderVersionBefore_ThereIsNoWindow(string? last)
    {
        SaveUpdates(new UpdateState { LastRun = last, LastCheckUtc = Now.UtcDateTime });

        var vm = await StartAsync();

        Assert.Empty(Dialogs.WhatsNewWindows);
        Assert.Empty(Problems(vm));
        Assert.DoesNotContain(vm.LogEntries, entry => entry.Level == LogLevel.Success);
    }

    /// <summary>The window is modal: the check of the files and the check for a version go on behind it.</summary>
    [Fact]
    public async Task WhatsNew_HoldsNothing()
    {
        var settings = SaveGroup(1, "Seznam.ods");
        Store.SaveSettings(settings);
        var state = Store.LoadState(out _);
        state.Updates = new UpdateState { LastRun = "0.3.0" };
        Store.SaveState(state);
        _updates.Publish(New);
        using var listRead = new ManualResetEventSlim();
        using var filesChecked = new ManualResetEventSlim();
        _updates.Source.Answer = (_, content, _) =>
        {
            listRead.Set();
            return Task.FromResult<Stream>(new MemoryStream(content));
        };
        var behind = false;
        Dialogs.OnShowWhatsNew = _ => behind = IsSet(listRead) && IsSet(filesChecked);

        var vm = await StartAsync(server: ServerService(path =>
        {
            filesChecked.Set();
            return Directory.Exists(path);
        }));

        Assert.True(behind);
        Assert.True(vm.ShowsUpdate);
    }
}

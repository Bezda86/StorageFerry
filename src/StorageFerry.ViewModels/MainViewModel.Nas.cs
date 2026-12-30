// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.ViewModels.Infrastructure;

namespace StorageFerry.ViewModels;

/// <summary>
/// The block PC and NAS of the main window (docs/rozbor_m4.md, 3 and 10): Sync now, the synchronization after a download
/// and an upload, the automatic one some minutes after the last save, and the texts of the block. The work itself does
/// <see cref="NasSyncService"/>, the time of the automatic one measures <see cref="ChangeWatcher"/>. In the temporary
/// mode the NAS is no mirror and nothing of it runs (CLAUDE.md, rule 5).
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>The next try after the NAS did not answer, its disks may only be starting; the further ones come after the minutes of the settings.</summary>
    private static readonly TimeSpan FirstRetry = TimeSpan.FromMinutes(1);

    private readonly NasSyncService _nas;
    private readonly ChangeWatcher _watcher;

    /// <summary>The folders that cannot be watched, written to the log in this run – each with its reason only once.</summary>
    private readonly HashSet<string> _loggedWatchFailures = new(StringComparer.Ordinal);

    /// <summary>Both texts are empty until the settings and the state are loaded: nothing is known about the NAS yet.</summary>
    private string _nasStatusText = string.Empty;
    private string _nasLastSyncText = string.Empty;
    private bool _nasNeedsAttention;

    /// <summary>The automatic synchronization that waits for the answer of the NAS or for its turn; null when none does.</summary>
    private object? _waitingAutoSync;

    /// <summary>How many times in a row the NAS did not answer.</summary>
    private int _unanswered;

    private bool _disposed;

    /// <summary>
    /// Sync now: copies to the NAS what is different on the PC (docs/rozbor_m4.md, 3.2). It asks only about a managed folder
    /// with a mass change (CLAUDE.md, rule 12).
    /// </summary>
    public AsyncRelayCommand SyncNasCommand { get; }

    /// <summary>Tooltip of the button Sync now with the names of the folders from the settings, or why it is inactive.</summary>
    public string SyncNasToolTip
    {
        get
        {
            if (!SyncsToNas)
                return Strings.Main_NasStatus_NoGroups;

            var names = _settings.EffectiveFolderNames;
            return TextFormat.Format(Strings.Main_SyncNas_ToolTip, names.Current.Trim(), names.Working.Trim());
        }
    }

    /// <summary>First line of the block PC and NAS: when the next automatic synchronization starts, or whether it is on and what it covers.</summary>
    public string NasStatusText
    {
        get => _nasStatusText;
        private set => SetProperty(ref _nasStatusText, value);
    }

    /// <summary>Second line: the last finished synchronization, what it did not copy and since when the NAS does not answer.</summary>
    public string NasLastSyncText
    {
        get => _nasLastSyncText;
        private set => SetProperty(ref _nasLastSyncText, value);
    }

    /// <summary>Something is missing on the NAS: the second line is orange (docs/rozbor_m4.md, 10).</summary>
    public bool NasNeedsAttention
    {
        get => _nasNeedsAttention;
        private set => SetProperty(ref _nasNeedsAttention, value);
    }

    /// <summary>At least one group has a root folder on the NAS and the NAS is a mirror (not the temporary mode).</summary>
    private bool SyncsToNas => !_settings.WorkingFoldersOnNas && _settings.Groups.Any(group => group.HasNasRoot);

    /// <summary>Never with errors in the settings (docs/bezpecnost.md, finding 9): nothing is watched and nothing waits.</summary>
    private bool SyncsAutomatically => SyncsToNas && _settings.AutoSyncToNas && _settingsErrors.Count == 0;

    private TimeSpan AutoSyncDelay => TimeSpan.FromMinutes(_settings.AutoSyncDelayMinutes);

    /// <summary>For the tests: the last automatic synchronization, also while it waits for its turn.</summary>
    internal Task LastAutoSync { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// One synchronization as an operation of its own (CLAUDE.md, rule 7; docs/rozbor_m4.md, 3). Without a group on the NAS
    /// and in the temporary mode nothing happens, not even a line in the log. A problem with the NAS is only in the log and
    /// in the block, never a window.
    /// </summary>
    private async Task SyncNasAsync(NasSyncTrigger trigger, bool waitForTurn)
    {
        if (!SyncsToNas)
            return;

        await RunExclusiveAsync(TextFormat.Format(Strings.Main_Busy_ComparingNas, 0, NasItems().Files + NasItems().Folders), async () =>
        {
            // From now on a save needs a synchronization of its own; the waiting one copies everything saved before.
            if (trigger == NasSyncTrigger.Automatic)
                _waitingAutoSync = null;

            // The settings of this moment: a request that waited for its turn may come after the window Settings.
            if (trigger == NasSyncTrigger.Automatic ? !SyncsAutomatically : !SyncsToNas)
                return;

            await WatchSavesAsync();
            var saves = _watcher.Saves;
            var result = await _nas.SyncAsync(_settings, _state, _drives, _log, SaveState, trigger, new UiProgress<NasSyncProgress>(_ui, ShowNasProgress), ConfirmMassChangeAsync);
            LogLeftovers(result.LeftoverTemps);
            SetNextAutoSync(result.Outcome, trigger, saves);
            UpdateNasTexts();
        }, waitForTurn, savesState: true);
    }

    /// <summary>
    /// The question of Sync now about one managed folder with a mass change (CLAUDE.md, rule 12), in the window from the
    /// thread of the synchronization, which waits for the answer. The default answer is No, and No leaves the folder out.
    /// </summary>
    private Task<bool> ConfirmMassChangeAsync(NasMassChange folder)
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ui.Post(() =>
        {
            try
            {
                answer.SetResult(_dialogs.Confirm(Strings.Main_SyncNas, MassChangeTexts.Question(folder.FolderName, folder.Change, folder.Target)));
            }
            catch (Exception ex)
            {
                // The synchronization must not wait forever; the error ends it as any other one.
                answer.SetException(ex);
            }
        });
        return answer.Task;
    }

    // ------------------------------------------------------------------ The automatic synchronization (3.4)

    /// <summary>
    /// After the start and after the settings were saved: the saves on the PC are watched and the first synchronization
    /// comes after the minutes of the settings – it copies what was saved while the application did not run.
    /// </summary>
    private async Task StartAutoSyncAsync()
    {
        _unanswered = 0;
        await WatchSavesAsync();
        if (SyncsAutomatically)
            _watcher.Schedule(AutoSyncDelay);
    }

    /// <summary>
    /// Watches the folders of the settings anew, off the thread of the window; before every synchronization too, because
    /// a download may have created them. With the automatic synchronization off and in the temporary mode nothing is
    /// watched and nothing waits.
    /// </summary>
    private async Task WatchSavesAsync()
    {
        if (!SyncsAutomatically)
        {
            _watcher.Stop();
            return;
        }

        var (settings, delay) = (_settings, AutoSyncDelay);
        foreach (var failure in await Task.Run(() => _watcher.Watch(ChangeWatcher.FoldersOf(settings), delay)))
            LogWatchFailure(failure);
    }

    private void LogWatchFailure(WatchFailure failure)
    {
        var text = TextFormat.Format(Strings.Log_NasWatchFailed, failure.Folder, failure.Reason);
        if (_loggedWatchFailures.Add(text))
            _log.Warning(text);
    }

    /// <summary>
    /// The end of any synchronization decides about the next automatic one: when everything answered, nothing waits – except
    /// for what was saved meanwhile –, otherwise it is tried again.
    /// </summary>
    private void SetNextAutoSync(NasSyncOutcome outcome, NasSyncTrigger trigger, long savesAtStart)
    {
        if (outcome == NasSyncOutcome.Finished)
        {
            _unanswered = 0;
            _watcher.CancelUnlessSavedSince(savesAtStart);
        }
        else if (outcome == NasSyncOutcome.NasUnavailable)
        {
            TryNasAgain(first: trigger != NasSyncTrigger.Automatic);
        }
    }

    /// <summary>The NAS did not answer: again in a minute, then always after the minutes of the settings.</summary>
    private void TryNasAgain(bool first)
    {
        _unanswered = first ? 1 : _unanswered + 1;
        if (SyncsAutomatically)
            _watcher.Schedule(_unanswered == 1 ? FirstRetry : AutoSyncDelay);
    }

    /// <summary>
    /// The time of the automatic synchronization has come. Whether the NAS answers is found out outside of an operation, so
    /// the buttons stay active meanwhile; then it waits for its turn – for the end of a download or an upload, also for
    /// their windows. One that waits is enough. The first time the NAS does not answer nothing is written to the log.
    /// </summary>
    private async Task AutoSyncAsync()
    {
        if (_disposed || _waitingAutoSync is not null || !SyncsAutomatically)
            return;

        var request = new object();
        _waitingAutoSync = request;
        try
        {
            var answers = await _nas.AnyNasAnswersAsync(_settings);
            if (_disposed)
                return;
            if (answers)
            {
                await SyncNasAsync(NasSyncTrigger.Automatic, waitForTurn: true);
                return;
            }

            if (_unanswered > 0)
                await ReportNasUnavailableAsync();
            TryNasAgain(first: false);
        }
        catch (Exception ex) when (!_disposed)
        {
            // An automatic operation must never take the application down; the user sees the error in the log.
            _log.Unexpected(ex);
        }
        finally
        {
            if (ReferenceEquals(_waitingAutoSync, request))
                _waitingAutoSync = null;
        }
    }

    /// <summary>The NAS does not answer again: into the log and the block, as a short operation because the state changes (rule 7).</summary>
    private Task ReportNasUnavailableAsync() =>
        RunExclusiveAsync(TextFormat.Format(Strings.Main_Busy_ComparingNas, 0, NasItems().Files + NasItems().Folders), () =>
        {
            if (SyncsAutomatically)
            {
                _nas.ReportUnavailable(_settings, _state, _log);
                UpdateNasTexts();
            }
            return Task.CompletedTask;
        }, waitForTurn: true, savesState: true);

    private void OnAutoSyncElapsed(object? sender, EventArgs e) => _ui.Post(() => LastAutoSync = AutoSyncAsync());

    /// <summary>Only the first line of the block: a running synchronization is changing the state for the second one.</summary>
    private void OnNextAutoSyncChanged(object? sender, EventArgs e) => _ui.Post(() =>
    {
        if (!_disposed && !_settings.WorkingFoldersOnNas)
            NasStatusText = NasStatus();
    });

    private void OnWatchFailed(object? sender, WatchFailure failure) => _ui.Post(() =>
    {
        if (!_disposed)
            LogWatchFailure(failure);
    });

    // ------------------------------------------------------------------ The bottom bar and the block

    /// <summary>The bottom bar: "Comparing with the NAS… 3 of 14", "Syncing to the NAS… Originals 35 of 120".</summary>
    private void ShowNasProgress(NasSyncProgress progress)
    {
        // A report that arrives after the end of the synchronization changes nothing.
        if (!IsBusy)
            return;

        ProgressMaximum = progress.Count;
        ProgressValue = progress.Number;
        BusyText = (progress.Phase, progress.Folder) switch
        {
            (NasSyncPhase.Comparing, _) => TextFormat.Format(Strings.Main_Busy_ComparingNas, progress.Number, progress.Count),
            (_, { } folder) => TextFormat.Format(Strings.Main_SyncingNasFolder, folder, progress.Number, progress.Count),
            _ => TextFormat.Format(Strings.Main_Busy_SyncingNas, progress.Number, progress.Count),
        };
    }

    /// <summary>The active files and the managed folders of the groups with a root folder on the NAS.</summary>
    private (int Files, int Folders) NasItems()
    {
        var groups = _settings.Groups.Where(group => group.HasNasRoot).ToList();
        return (groups.Sum(group => group.Files.Count(file => file.IsActive)), groups.Sum(group => group.ManagedFolders.Count));
    }

    /// <summary>
    /// The block PC and NAS from the settings and the state (docs/rozbor_m4.md, 10; reference: UpdateNasTexts). In the
    /// temporary mode it says that the working folders are on the NAS and the synchronization is not used; the headers and
    /// the button follow the mode too.
    /// </summary>
    private void UpdateNasTexts()
    {
        OnPropertyChanged(nameof(ServerSectionHeader));
        OnPropertyChanged(nameof(NasSectionHeader));
        OnPropertyChanged(nameof(VersionsHeader));
        OnPropertyChanged(nameof(ShowsSyncButton));
        OnPropertyChanged(nameof(SyncNasToolTip));
        SyncNasCommand.RaiseCanExecuteChanged();

        var temporaryMode = _settings.WorkingFoldersOnNas;
        NasStatusText = temporaryMode ? Strings.Main_NasStatus_WorkingOnNas : NasStatus();
        NasLastSyncText = temporaryMode ? Strings.Main_NasStatus_SyncNotUsed : NasLastSync();
        NasNeedsAttention = SyncsToNas && (_state.Nas.UnavailableSinceUtc is not null || (_state.Nas.LastSyncUtc is not null && _state.Nas.NotCopied > 0));
    }

    private string NasStatus()
    {
        if (!SyncsToNas)
            return Strings.Main_NasStatus_NoGroups;
        if (_settingsErrors.Count > 0)
            return Strings.Main_NasStatus_SettingsInvalid;

        if (_settings.AutoSyncToNas && _watcher.Next is { } next)
            return TextFormat.Format(Strings.Main_NasStatus_Next, next.ToLocalTime().ToString("t", CultureInfo.CurrentCulture));

        var (files, folders) = NasItems();
        if (_settings.AutoSyncToNas)
        {
            return folders == 0
                ? TextFormat.Format(Strings.Main_NasStatus_AutoOn, _settings.AutoSyncDelayMinutes, files)
                : TextFormat.Format(Strings.Main_NasStatus_AutoOn_Folders, _settings.AutoSyncDelayMinutes, files, folders);
        }

        return folders == 0
            ? TextFormat.Format(Strings.Main_NasStatus_AutoOff, files)
            : TextFormat.Format(Strings.Main_NasStatus_AutoOff_Folders, files, folders);
    }

    /// <summary>
    /// The last finished synchronization. Since when the NAS does not answer is only a time when it was on the same day –
    /// the date stands right before it –, otherwise with the date, so the line is right also the next day.
    /// </summary>
    private string NasLastSync()
    {
        var nas = _state.Nas;
        if (nas.LastSyncUtc?.ToLocalTime() is not { } last)
        {
            return SyncsToNas && nas.UnavailableSinceUtc?.ToLocalTime() is { } never
                ? TextFormat.Format(Strings.Main_NasLastSync_NeverUnavailable, never.ToString("g", CultureInfo.CurrentCulture))
                : Strings.Main_NasLastSync_Never;
        }

        var time = last.ToString("g", CultureInfo.CurrentCulture);
        if (SyncsToNas && nas.UnavailableSinceUtc?.ToLocalTime() is { } since)
            return TextFormat.Format(Strings.Main_NasLastSync_Unavailable, time, since.ToString(since.Date == last.Date ? "t" : "g", CultureInfo.CurrentCulture));
        if (SyncsToNas && nas.NotCopied > 0)
            return TextFormat.Format(Strings.Main_NasLastSync_NotCopied, time, nas.NotCopied);
        return TextFormat.Format(Strings.Main_NasLastSync, time);
    }
}

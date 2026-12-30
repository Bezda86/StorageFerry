// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Core.Updates;
using StorageFerry.Localization;
using StorageFerry.ViewModels.Infrastructure;

namespace StorageFerry.ViewModels;

/// <summary>
/// New versions of the application (docs/rozbor_m5.md, 5; CLAUDE.md, rule 14): after the start the application only finds
/// out whether there is one. It is downloaded and installed after a click and a question, as an operation of its own, so
/// nothing else runs meanwhile (rule 7). The work itself does <see cref="UpdateService"/>.
/// </summary>
public sealed partial class MainViewModel
{
    private readonly UpdateService? _updates;

    /// <summary>The version that runs; null when it is no released one, then nothing is offered.</summary>
    private readonly Version? _running;

    /// <summary>Ends a check and a download when the window closes.</summary>
    private readonly CancellationTokenSource _closing = new();

    /// <summary>The new version the button offers; null when there is none.</summary>
    private Version? _newVersion;

    /// <summary>Update.exe waits for the end of the application: no other operation may start any more.</summary>
    private bool _endsForUpdate;

    /// <summary>state.json could not be read and may still be there: what is known about versions is never written over it.</summary>
    private bool _keepsStateFile;

    /// <summary>Update to 1.0.1…: downloads and installs the new version after a question.</summary>
    public AsyncRelayCommand UpdateCommand { get; }

    /// <summary>Text of the button with the new version.</summary>
    public string UpdateText => TextFormat.Format(Strings.Main_Update, _newVersion);

    public string UpdateToolTip => TextFormat.Format(Strings.Main_Update_ToolTip, Strings.App_Name);

    /// <summary>The button is hidden during every operation, so its progress has as much place as before.</summary>
    public bool ShowsUpdate => _newVersion is not null && !IsBusy;

    /// <summary>The block Updates of the window Settings.</summary>
    public UpdateCheckViewModel UpdateCheck { get; }

    /// <summary>For the tests: the check after the start, which nothing waits for.</summary>
    internal Task LastUpdateCheck { get; private set; } = Task.CompletedTask;

    private string? UpdatesUnavailable => _running is null || _updates is null ? Strings.Update_NotPackaged : _updates.UnavailableReason;

    // ------------------------------------------------------------------ After the start

    /// <summary>
    /// Compares the version that runs with the last one: writes to the log what an update did and returns the changes for
    /// the window What's new – none after a new installation, which knows no last version, or after a return to an older
    /// one. state.json is saved only when something changed; otherwise the version comes there with its next save.
    /// </summary>
    private IReadOnlyList<VersionNews> CompareWithLastRun()
    {
        if (_running is null)
            return [];

        var known = _state.Updates;
        var last = ReleaseList.VersionOf(known.LastRun);
        var installing = ReleaseList.VersionOf(known.Installing);
        _state.Updates = known with { LastRun = _running.ToString(), Installing = null };

        var isNewer = last is not null && last < _running;
        if (isNewer)
            _log.Success(TextFormat.Format(Strings.Log_Updated, last, _running));
        else if (installing is not null && installing > _running)
            _log.Warning(TextFormat.Format(Strings.Log_UpdateNotInstalled, installing, _running, _updates?.Installer.LogPath));

        if (!_keepsStateFile && (known.Installing is not null || (last is not null && last != _running)))
            SaveState();
        return isNewer ? (_updates?.NewsSince ?? WhatsNew.Since)(last!, _running) : [];
    }

    /// <summary>
    /// In the background, at most once a day; only a check that succeeded counts. The version it found the last time is
    /// shown at once. A problem is only in log.txt – except for a list with a wrong signature, which the user must see.
    /// </summary>
    private async Task LookForUpdateAsync()
    {
        if (UpdatesUnavailable is not null)
            return;

        if (ReleaseList.VersionOf(_state.Updates.KnownVersion) is { } known && known > _running)
            OfferUpdate(known);
        if (!_settings.CheckForUpdates || _updates!.WasToday(_state.Updates.LastCheckUtc))
            return;

        try
        {
            await FindUpdateAsync();
        }
        catch (Exception) when (_disposed)
        {
            // The user closed the window meanwhile.
        }
        catch (UntrustedReleaseException ex)
        {
            _log.Error(TextFormat.Format(Strings.Log_UpdateCheckFailed, ex.Message));
        }
        catch (Exception ex)
        {
            // Whatever it is – no internet, no release yet –, the application works without it.
            _log.FileOnly(LogLevel.Warning, TextFormat.Format(Strings.Log_UpdateCheckFailed, ReasonOf(ex)));
        }
    }

    /// <summary>Check now in the window Settings: whatever comes out of it is next to the button, a problem also in the log.</summary>
    private async Task<(string Text, bool IsProblem)> CheckNowAsync()
    {
        try
        {
            var release = await FindUpdateAsync();
            return (TextFormat.Format(release is null ? Strings.Update_Latest : Strings.Log_UpdateAvailable, release?.Version ?? _running), false);
        }
        catch (Exception ex)
        {
            var text = TextFormat.Format(Strings.Log_UpdateCheckFailed, ReasonOf(ex));
            if (!_disposed)
                _log.Add(ex is UntrustedReleaseException ? LogLevel.Error : LogLevel.Warning, text);
            return (text, true);
        }
    }

    /// <summary>
    /// Reads and verifies the list and remembers what is in it. state.json is not saved while an operation saves it from
    /// another thread; the last save of the operation takes it.
    /// </summary>
    private async Task<Release?> FindUpdateAsync()
    {
        var closing = _closing.Token;
        var release = await Task.Run(() => _updates!.FindAsync(_running!, closing), closing);
        closing.ThrowIfCancellationRequested();

        _state.Updates = _state.Updates with { LastCheckUtc = _updates!.Clock.GetUtcNow().UtcDateTime, KnownVersion = release?.Version.ToString() };
        if (!_operationSavesState && !_keepsStateFile)
            SaveState();
        OfferUpdate(release?.Version);
        return release;
    }

    /// <summary>Shows the button and one line in the log, or hides the button when the version is not offered any more.</summary>
    private void OfferUpdate(Version? version)
    {
        if (version == _newVersion)
            return;

        _newVersion = version;
        OnPropertyChanged(nameof(UpdateText));
        OnPropertyChanged(nameof(ShowsUpdate));
        UpdateCommand.RaiseCanExecuteChanged();
        if (version is not null)
            _log.Info(TextFormat.Format(Strings.Log_UpdateAvailable, version));
    }

    // ------------------------------------------------------------------ Update to …

    /// <summary>
    /// The list is read and verified again, then the question with the default answer No, the download, and the end of the
    /// application: Update.exe waits for it, replaces the program and starts the new version. A problem is in the log and
    /// this version goes on.
    /// </summary>
    private async Task UpdateAsync()
    {
        if (_newVersion is not { } version)
            return;

        await RunExclusiveAsync(Strings.Main_Busy_CheckingUpdate, async () =>
        {
            var closing = _closing.Token;
            try
            {
                if (await FindUpdateAsync() is not { } release)
                {
                    _log.Info(TextFormat.Format(Strings.Update_Latest, _running));
                    return;
                }

                version = release.Version;
                var size = Megabytes(release.Package.Size);
                if (!_dialogs.Confirm(Strings.App_Name, TextFormat.Format(Strings.Update_Question, Strings.App_Name, _running, version, size)))
                    return;

                ProgressMaximum = size;
                ShowDownloaded(0);
                await Task.Run(() => _updates!.DownloadAsync(release, new DownloadProgress(megabytes => _ui.Post(() => ShowDownloaded(megabytes))), closing), closing);
                closing.ThrowIfCancellationRequested();

                // Before Update.exe starts: from then on the application only ends.
                _state.Updates = _state.Updates with { Installing = version.ToString() };
                SaveState();
                await Task.Run(() => _updates!.Install(release, closing), closing);
                _endsForUpdate = true;
                _shell.CloseApplication(exitCode: 0);

                void ShowDownloaded(int megabytes)
                {
                    if (!IsBusy)
                        return;
                    ProgressValue = megabytes;
                    BusyText = TextFormat.Format(Strings.Main_Busy_DownloadingUpdate, version, megabytes, size);
                }
            }
            catch (Exception) when (_disposed)
            {
                // The user closed the window and answered that it may end; nothing has changed.
            }
            catch (Exception ex)
            {
                // Whatever it is, this version goes on; the installation, which has not started, is not reported after the next start.
                _state.Updates = _state.Updates with { Installing = null };
                _log.Error(TextFormat.Format(Strings.Log_UpdateFailed, version, ReasonOf(ex)));
            }
        }, waitForTurn: false, savesState: true);
    }

    /// <summary>What was wrong first: the network wraps it in an error that only says that the connection failed.</summary>
    private static string ReasonOf(Exception error) => error.GetBaseException().Message;

    /// <summary>Megabytes as GitHub and docs/vydani.md count them (1 000 000 bytes).</summary>
    private static int Megabytes(long bytes) => (int)((bytes + 500_000) / 1_000_000);

    /// <summary>The download reports every piece; the window gets only whole megabytes.</summary>
    private sealed class DownloadProgress(Action<int> show) : IProgress<long>
    {
        private int _shown;

        public void Report(long value)
        {
            var megabytes = Megabytes(value);
            if (megabytes == _shown)
                return;

            _shown = megabytes;
            show(megabytes);
        }
    }
}

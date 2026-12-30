// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;

namespace StorageFerry.ViewModels.Infrastructure;

/// <summary>Runs an action on the thread of the window (events such as new log entries may come from other threads).</summary>
public interface IUiDispatcher
{
    void Post(Action action);
}

/// <summary>Dialogs the view models need. The implementation is in the WPF project, the tests use fakes.</summary>
public interface IDialogService
{
    /// <summary>Question with the answers Yes and No; true = Yes.</summary>
    bool Confirm(string title, string message);

    void ShowError(string title, string message);

    void ShowInfo(string title, string message);

    /// <summary>
    /// Opens the window Download from company – selection (docs/rozbor_m3.md, 2.1). Returns true when the user chose
    /// Download selected (the files are in <see cref="DownloadViewModel.Result"/>), false when the user cancelled.
    /// </summary>
    bool ChooseDownload(DownloadViewModel viewModel);

    /// <summary>
    /// Opens the window Upload to company – confirmation (docs/rozbor_m3.md, 2.2; reference: ConfirmUpload). Returns true
    /// when the user chose Upload selected (the files are in <see cref="UploadConfirmViewModel.Result"/>).
    /// </summary>
    bool ConfirmUpload(UploadConfirmViewModel viewModel);

    /// <summary>
    /// Opens the window Folder files of a managed folder (docs/rozbor_m3b.md, 5.3) and returns when it is closed. The
    /// window is only for reading.
    /// </summary>
    void ShowFolderFiles(ManagedFolderViewModel viewModel);

    /// <summary>Opens the window What's new and returns when it is closed.</summary>
    void ShowWhatsNew(WhatsNewViewModel viewModel);

    /// <summary>
    /// Opens the window Settings with the given values and, after a save that failed, with its error.
    /// Returns the new settings, or null when the user cancels.
    /// </summary>
    /// <param name="updates">Check now for a new version, which does not wait for Save.</param>
    /// <param name="about">Version, license and source code of the application.</param>
    AppSettings? EditSettings(AppSettings current, string? error, UpdateCheckViewModel updates, AboutViewModel about);
}

/// <summary>Actions of the operating system: a restart and the end of the application, folders in Explorer and the page of the source code.</summary>
public interface IShellService
{
    /// <summary>
    /// Starts a new instance of the application, which uses the language saved in the settings, and ends this one.
    /// When the new instance cannot be started, the user is told and this one keeps running.
    /// </summary>
    void RestartApplication();

    /// <summary>
    /// Ends the application: without its data it cannot work (exit code 1; the user has been told), and an update replaces
    /// it only when it has ended (0).
    /// </summary>
    void CloseApplication(int exitCode);

    /// <summary>Opens the folder in Explorer; the caller has found out with a time limit that it exists (CLAUDE.md, rule 6).</summary>
    void OpenFolder(string folderPath);

    /// <summary>Opens the folder of the file in Explorer with the file selected.</summary>
    void SelectFile(string filePath);

    /// <summary>Opens the page of the source code (<see cref="Core.Updates.ReleaseAddress.SourceCode"/>) in the browser; no other page can be asked for.</summary>
    void OpenSourceCode();
}

/// <summary>Choice of files and folders in the dialogs of Windows.</summary>
public interface IPickerService
{
    /// <summary>Returns the chosen files, or null when the user cancels.</summary>
    IReadOnlyList<string>? PickFiles(string title, string? initialDirectory, bool multiselect);

    /// <summary>Returns the chosen folder, or null when the user cancels.</summary>
    string? PickFolder(string title, string? initialDirectory);
}

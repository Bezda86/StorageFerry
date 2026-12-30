// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using StorageFerry.App.Views;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Core.Updates;
using StorageFerry.Localization;
using StorageFerry.ViewModels;
using StorageFerry.ViewModels.Infrastructure;

namespace StorageFerry.App.Services;

/// <summary>Window the dialogs belong to: the active one, otherwise the main window.</summary>
internal static class DialogOwner
{
    public static Window? Current =>
        Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
        ?? Application.Current?.MainWindow;
}

/// <summary>Runs actions on the thread of the windows.</summary>
public sealed class WpfUiDispatcher(Dispatcher dispatcher) : IUiDispatcher
{
    /// <summary>
    /// An error of the action comes to App.OnDispatcherUnhandledException like any other on the thread of the window;
    /// InvokeAsync would keep it in a task nobody looks at (docs/bezpecnost.md, finding 10).
    /// </summary>
    public void Post(Action action) => dispatcher.BeginInvoke(action);
}

/// <summary>Actions of the operating system; the restart and the end are done by the class App, which owns the lock of the instance.</summary>
public sealed class WpfShellService(Action restartApplication, Action<int> closeApplication) : IShellService
{
    private static readonly string WindowsFolder = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    /// <summary>
    /// Explorer by its full path: a program given only by its name is looked for first in the folder of the application
    /// and in the current folder, so a foreign explorer.exe there would run under the account of the user
    /// (docs/bezpecnost.md, finding 1).
    /// </summary>
    private static readonly string ExplorerPath = Path.Combine(WindowsFolder, "explorer.exe");

    private const int FileNotFound = 2;

    public void RestartApplication() => restartApplication();

    public void CloseApplication(int exitCode) => closeApplication(exitCode);

    public void OpenFolder(string folderPath) => StartExplorer($"\"{folderPath}\"");

    // Explorer has its own parser of the command line: the quotes go around the path, after "/select,".
    public void SelectFile(string filePath) => StartExplorer($"/select,\"{filePath}\"");

    // Explorer hands the address over to the browser of the user. It is fixed in the code (docs/rozbor_m5.md, 6.5).
    public void OpenSourceCode() => StartExplorer($"\"{ReleaseAddress.SourceCode}\"");

    /// <summary>
    /// Explorer is a program of Windows: StorageFerry only gives it the path and does not wait for it. A path on the
    /// network has been checked with a time limit before (CLAUDE.md, rule 6). A path never contains quotes. Its current
    /// folder is the one of Windows: with the folder of the application it would keep it in use and an update could not
    /// replace it (docs/rozbor_m5.md, 2.4).
    /// </summary>
    private static void StartExplorer(string arguments)
    {
        try
        {
            // Windows did not tell its folder: only the name would be left and that is never started.
            if (!Path.IsPathFullyQualified(ExplorerPath))
                throw new Win32Exception(FileNotFound);

            Process.Start(new ProcessStartInfo(ExplorerPath, arguments) { UseShellExecute = false, WorkingDirectory = WindowsFolder })?.Dispose();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(ex.Message, Strings.App_Name, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}

/// <summary>Message boxes and the window Settings.</summary>
public sealed class WpfDialogService(string settingsFilePath, IPickerService picker, IUiDispatcher ui, ProgramFolder programFolder) : IDialogService
{
    public bool Confirm(string title, string message) =>
        Show(title, message, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    public void ShowError(string title, string message) =>
        Show(title, message, MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.OK);

    public void ShowInfo(string title, string message) =>
        Show(title, message, MessageBoxButton.OK, MessageBoxImage.Information, MessageBoxResult.OK);

    public bool ChooseDownload(DownloadViewModel viewModel) =>
        new DownloadWindow(viewModel) { Owner = DialogOwner.Current }.ShowDialog() == true;

    public bool ConfirmUpload(UploadConfirmViewModel viewModel) =>
        new UploadConfirmWindow(viewModel) { Owner = DialogOwner.Current }.ShowDialog() == true;

    public void ShowFolderFiles(ManagedFolderViewModel viewModel) =>
        new ManagedFolderWindow(viewModel) { Owner = DialogOwner.Current }.ShowDialog();

    public void ShowWhatsNew(WhatsNewViewModel viewModel) =>
        new WhatsNewWindow(viewModel) { Owner = DialogOwner.Current }.ShowDialog();

    public AppSettings? EditSettings(AppSettings current, string? error, UpdateCheckViewModel updates, AboutViewModel about)
    {
        var services = new SettingsServices { Picker = picker, Dialogs = this, Ui = ui, Drives = new WindowsDriveLookup(), ProgramFolder = programFolder, Updates = updates, About = about };
        var viewModel = new SettingsViewModel(current, services, settingsFilePath, error);
        var window = new SettingsWindow(viewModel) { Owner = DialogOwner.Current };
        return window.ShowDialog() == true ? viewModel.Result : null;
    }

    private static MessageBoxResult Show(string title, string message, MessageBoxButton buttons, MessageBoxImage image, MessageBoxResult defaultResult)
    {
        var caption = string.IsNullOrWhiteSpace(title) ? Strings.App_Name : title;
        var owner = DialogOwner.Current;
        return owner is null
            ? MessageBox.Show(message, caption, buttons, image, defaultResult)
            : MessageBox.Show(owner, message, caption, buttons, image, defaultResult);
    }
}

/// <summary>
/// Dialogs of Windows for files and folders. Only the dialog itself browses the server and the NAS; the application
/// only checks the starting folder, with a time limit (CLAUDE.md, rule 6).
/// </summary>
public sealed class WpfPickerService : IPickerService
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(2);

    public IReadOnlyList<string>? PickFiles(string title, string? initialDirectory, bool multiselect)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Multiselect = multiselect,
            CheckFileExists = true,
        };

        if (DirectoryExists(initialDirectory))
            dialog.InitialDirectory = initialDirectory;

        return ShowDialog(dialog) ? dialog.FileNames : null;
    }

    public string? PickFolder(string title, string? initialDirectory)
    {
        var dialog = new OpenFolderDialog
        {
            Title = title,
            Multiselect = false,
        };

        if (DirectoryExists(initialDirectory))
            dialog.InitialDirectory = initialDirectory;

        return ShowDialog(dialog) ? dialog.FolderName : null;
    }

    private static bool ShowDialog(CommonDialog dialog)
    {
        var owner = DialogOwner.Current;
        return (owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner)) == true;
    }

    /// <summary>
    /// Check with a time limit: a server without VPN would block the window for tens of seconds. The window waits
    /// at most two seconds; an unreachable folder means the dialog starts where Windows chooses.
    /// </summary>
    private static bool DirectoryExists([NotNullWhen(true)] string? directory) =>
        !string.IsNullOrWhiteSpace(directory)
        && FileOps.DirectoryExistsAsync(directory, ProbeTimeout).GetAwaiter().GetResult();
}

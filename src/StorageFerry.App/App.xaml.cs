// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using StorageFerry.App.Services;
using StorageFerry.Core;
using StorageFerry.Core.Services;
using StorageFerry.Core.Updates;
using StorageFerry.Localization;
using StorageFerry.ViewModels;
using StorageFerry.ViewModels.Infrastructure;

namespace StorageFerry.App;

public partial class App : Application
{
    // Only one running instance: two would watch and synchronize the same files and overwrite each other's state.
    private const string SingleInstanceName = @"Local\" + Distribution.Name;

    // A restarted instance waits this long for the old one to end and release the lock.
    private static readonly TimeSpan RestartWait = TimeSpan.FromSeconds(30);

    private readonly string[] _args;
    private readonly string? _dataFolderArgument;
    private readonly AppLanguage _language;
    private readonly UnexpectedErrors _unexpectedErrors = new(message => ShowMessage(message, MessageBoxImage.Error));
    private SingleInstanceLock? _singleInstance;
    private AppLog? _log;
    private MainViewModel? _viewModel;

    public App()
    {
        _args = Environment.GetCommandLineArgs().Skip(1).ToArray();
        _dataFolderArgument = StartupArguments.DataFolder(_args);

        // The language is set before any XAML is loaded, so all texts and formats use it (App.xaml too). The saved
        // language is only read here – this instance may still turn out to be a second one, which must not change
        // any file of the first one.
        var savedLanguage = HasValidDataFolder ? new AppDataStore(DataDirectory).TryReadLanguage() : null;
        _language = LanguageSelector.Resolve(_args, savedLanguage);
        LanguageSelector.Apply(_language);

        // WPF bindings format dates and numbers by FrameworkElement.Language (en-US by default), not by the culture.
        FrameworkElement.LanguageProperty.OverrideMetadata(
            typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(_language.Culture.IetfLanguageTag)));
    }

    /// <summary>Where the application runs from and whether it can be updated there; Program finds it out before everything else.</summary>
    internal ProgramFolder ProgramFolder { get; init; } = ProgramFolder.NotPackaged;

    /// <summary>
    /// Folder of settings.json, state.json and log.txt: %APPDATA%\StorageFerry, or the folder of --data for trials.
    /// Only the application knows it – the tests give the classes of Core a temporary folder.
    /// </summary>
    private string DataDirectory => _dataFolderArgument
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Distribution.Name);

    private bool HasValidDataFolder => _dataFolderArgument is null || StartupArguments.IsValidDataFolder(_dataFolderArgument);

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;

        // A wrong --data never falls back to the real data in %APPDATA%\StorageFerry.
        if (!HasValidDataFolder)
        {
            ShowMessage(TextFormat.Format(Strings.App_DataFolderInvalid, StartupArguments.DataParameter, _dataFolderArgument), MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        // An update or uninstalling would delete the data there (docs/rozbor_m5.md, 2.4).
        if (_dataFolderArgument is not null && ProgramFolder.Contains(_dataFolderArgument))
        {
            ShowMessage(TextFormat.Format(Strings.App_DataFolderInProgram, StartupArguments.DataParameter, ProgramFolder.Root), MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        _singleInstance = SingleInstanceLock.TryAcquire(SingleInstanceName, StartupArguments.IsRestart(_args) ? RestartWait : TimeSpan.Zero);
        if (_singleInstance is null)
        {
            ShowMessage(TextFormat.Format(Strings.App_AlreadyRunning, Strings.App_Name), MessageBoxImage.Information);
            Shutdown();
            return;
        }

        var store = new AppDataStore(DataDirectory);
        _log = new AppLog(store.LogPath);
        var ui = new WpfUiDispatcher(Dispatcher);
        var dialogs = new WpfDialogService(store.SettingsPath, new WpfPickerService(), ui, ProgramFolder);

        var updates = new UpdateService
        {
            Folder = ProgramFolder,
            PublicKeys = Distribution.PublicKeys,
            PackageId = Distribution.Name,
            Source = Distribution.Source,
            Installer = new VelopackInstaller(Distribution.Name, StartupArguments.ForUpdate(_args)),
            NewsSince = Distribution.NewsSince,
        };

        _viewModel = new MainViewModel(
            AppVersion.FromAssembly(typeof(App).Assembly),
            _language,
            store,
            _log,
            dialogs,
            new WpfShellService(RestartApplication, Shutdown),
            ui,
            new WindowsDriveLookup(),
            dataFolder: _dataFolderArgument,
            updates: updates);

        var window = new MainWindow(_viewModel);
        MainWindow = window;
        window.Show();

        await _viewModel.InitializeAsync();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _viewModel?.Dispose();

        // Released last: a restarted instance waits for exactly this.
        _singleInstance?.Dispose();

        base.OnExit(e);
    }

    /// <summary>
    /// Starts StorageFerry.exe again with the same parameters, without --lang (the language just chosen applies) and
    /// with --restart, then ends this instance. The new one waits for the lock of this one, so the two never work
    /// at the same time. When the start fails, this instance keeps running.
    /// </summary>
    private void RestartApplication()
    {
        try
        {
            var processPath = Environment.ProcessPath ?? throw new InvalidOperationException("The path of the application is not known.");
            var start = new ProcessStartInfo(processPath) { UseShellExecute = false };

            // Started as "dotnet StorageFerry.dll": the new instance needs the dll again. Its path comes from the folder
            // of the application – Assembly.Location is empty when the application is published as one file.
            if (string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, typeof(App).Assembly.GetName().Name + ".dll"));

            foreach (var argument in StartupArguments.ForRestart(_args))
                start.ArgumentList.Add(argument);

            Process.Start(start)?.Dispose();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            ShowMessage(TextFormat.Format(Strings.App_RestartFailed, ex.Message), MessageBoxImage.Warning);
            return;
        }

        Shutdown();
    }

    private static void ShowMessage(string message, MessageBoxImage image) =>
        MessageBox.Show(message, Strings.App_Name, MessageBoxButton.OK, image);

    /// <summary>
    /// An error nobody expected on the thread of the window: its type and call stack go to log.txt before the message box,
    /// which shows only its message – one at a time (docs/bezpecnost.md, finding 10). The application goes on.
    /// </summary>
    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        _unexpectedErrors.Report(_log, e.Exception);
    }

    /// <summary>On another thread it ends the application without any window; at least log.txt says why.</summary>
    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception error)
            _log?.Unexpected(error, inWindow: false);
    }
}

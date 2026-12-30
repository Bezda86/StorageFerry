// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using StorageFerry.App.Controls;
using StorageFerry.App.Services;
using StorageFerry.ViewModels;

namespace StorageFerry.App.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _viewModel;
    private bool _closeHandled;

    public SettingsWindow(SettingsViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        WindowPlacement.KeepOnWorkArea(this);

        _viewModel.CloseRequested += OnCloseRequested;
        _viewModel.GroupAdded += OnGroupAdded;
        _viewModel.EmptyFileAdded += OnEmptyFileAdded;
        _viewModel.EmptyManagedFolderAdded += OnEmptyManagedFolderAdded;
        Closed += (_, _) =>
        {
            _viewModel.CloseRequested -= OnCloseRequested;
            _viewModel.GroupAdded -= OnGroupAdded;
            _viewModel.EmptyFileAdded -= OnEmptyFileAdded;
            _viewModel.EmptyManagedFolderAdded -= OnEmptyManagedFolderAdded;
            _viewModel.Dispose();
        };
    }

    /// <summary>The view model asks to close the window: true = saved, false = cancelled.</summary>
    private void OnCloseRequested(object? sender, bool save)
    {
        if (_closeHandled)
            return;

        _closeHandled = true;
        DialogResult = save;
    }

    /// <summary>Clicking or tabbing into the check box of a row selects the row too (for Remove selected).</summary>
    private void OnRowGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is DataGridRow { IsSelected: false } row && ItemsControl.ItemsControlFromItemContainer(row) is DataGrid grid)
            grid.SelectedItem = row.Item;
    }

    /// <summary>F2 in a list starts editing the text of the selected row: in the current column, or the first one.</summary>
    private void OnListPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F2
            && e.OriginalSource is not TextBox
            && sender is DataGrid grid
            && InlineTextEdit.BeginEditInRow(grid, grid.SelectedItem, grid.CurrentColumn))
        {
            e.Handled = true;
        }
    }

    /// <summary>A new group: its name is edited right away.</summary>
    private void OnGroupAdded(object? sender, FolderGroupViewModel group) => EditNewRow(GroupsTab, FolderGroupsGrid, group, column: null);

    /// <summary>A new empty row of a file: its file name is edited right away (the name may stay empty).</summary>
    private void OnEmptyFileAdded(object? sender, TrackedFileRowViewModel file) => EditNewRow(FilesTab, TrackedFilesGrid, file, FileColumn);

    /// <summary>A new empty row of a managed folder: its name is edited right away.</summary>
    private void OnEmptyManagedFolderAdded(object? sender, ManagedFolderSettingsRow folder) =>
        EditNewRow(ManagedFoldersTab, ManagedFoldersGrid, folder, column: null);

    private void EditNewRow(TabItem tab, DataGrid grid, object item, DataGridColumn? column)
    {
        SettingsTabs.SelectedItem = tab;
        grid.ScrollIntoView(item);

        // The row of the new item exists only after the next layout pass.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => InlineTextEdit.BeginEditInRow(grid, item, column));
    }
}

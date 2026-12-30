// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using StorageFerry.App.Services;
using StorageFerry.ViewModels;

namespace StorageFerry.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        WindowPlacement.KeepOnWorkArea(this);
    }

    /// <summary>A double-click on the row of a managed folder opens the window Folder files (docs/rozbor_m3b.md, 5.2).</summary>
    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || !_viewModel.FolderFilesCommand.CanExecute(null))
            return;

        e.Handled = true;
        _viewModel.FolderFilesCommand.Execute(null);
    }

    /// <summary>
    /// The list and the log share what the bottom bar, the row PC and NAS and the splitter leave of the height of the
    /// window. The view model computes the height of the log from it; the window is laid out again before it is drawn.
    /// </summary>
    private void OnFreeHeightChanged(object sender, SizeChangedEventArgs e) =>
        _viewModel.LogSplitter.FreeHeight = BlocksRow.ActualHeight - NasRow.ActualHeight - SplitterRow.ActualHeight;

    private void OnSplitterDragDelta(object sender, DragDeltaEventArgs e) => _viewModel.LogSplitter.Drag(e.VerticalChange);

    private void OnSplitterDragCompleted(object sender, DragCompletedEventArgs e) => _viewModel.LogSplitter.EndDrag();

    /// <summary>
    /// The second click ends here (Preview and Handled), so it does not start another drag: a hand that moves by a pixel
    /// before it lets the button go would change the default height again.
    /// </summary>
    private void OnSplitterDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        e.Handled = true;
        _viewModel.LogSplitter.Reset();
    }

    /// <summary>While an operation runs, the cross of the window asks first (reference: ConfirmClose).</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_viewModel.ConfirmClose())
            e.Cancel = true;

        base.OnClosing(e);
    }
}

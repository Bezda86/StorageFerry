// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Windows;
using StorageFerry.App.Services;
using StorageFerry.ViewModels;

namespace StorageFerry.App.Views;

/// <summary>Window Download from company – selection (docs/rozbor_m3.md, 2.1).</summary>
public partial class DownloadWindow : Window
{
    private readonly DownloadViewModel _viewModel;
    private bool _closeHandled;

    public DownloadWindow(DownloadViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        WindowPlacement.KeepOnWorkArea(this);

        _viewModel.CloseRequested += OnCloseRequested;
        Closed += (_, _) => _viewModel.CloseRequested -= OnCloseRequested;
    }

    /// <summary>The view model asks to close the window: true = download the checked files, false = cancel.</summary>
    private void OnCloseRequested(object? sender, bool confirm)
    {
        if (_closeHandled)
            return;

        _closeHandled = true;
        DialogResult = confirm;
    }
}

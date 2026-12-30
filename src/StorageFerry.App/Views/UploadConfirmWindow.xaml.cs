// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Windows;
using StorageFerry.App.Services;
using StorageFerry.ViewModels;

namespace StorageFerry.App.Views;

/// <summary>Window Upload to company – confirmation (reference: UploadConfirmWindow).</summary>
public partial class UploadConfirmWindow : Window
{
    private readonly UploadConfirmViewModel _viewModel;
    private bool _closeHandled;

    public UploadConfirmWindow(UploadConfirmViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        WindowPlacement.KeepOnWorkArea(this);

        _viewModel.CloseRequested += OnCloseRequested;
        Closed += (_, _) => _viewModel.CloseRequested -= OnCloseRequested;
    }

    /// <summary>The view model asks to close the window: true = upload the checked files, false = cancel.</summary>
    private void OnCloseRequested(object? sender, bool confirm)
    {
        if (_closeHandled)
            return;

        _closeHandled = true;
        DialogResult = confirm;
    }
}

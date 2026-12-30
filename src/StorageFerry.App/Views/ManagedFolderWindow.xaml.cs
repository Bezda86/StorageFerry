// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Windows;
using StorageFerry.App.Services;
using StorageFerry.ViewModels;

namespace StorageFerry.App.Views;

/// <summary>Window Folder files – the files of a managed folder with their status, only for reading (docs/rozbor_m3b.md, 5.3).</summary>
public partial class ManagedFolderWindow : Window
{
    public ManagedFolderWindow(ManagedFolderViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        WindowPlacement.KeepOnWorkArea(this);
    }
}

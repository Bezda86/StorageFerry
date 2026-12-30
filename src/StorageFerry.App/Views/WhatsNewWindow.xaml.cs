// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Windows;
using StorageFerry.App.Services;
using StorageFerry.ViewModels;

namespace StorageFerry.App.Views;

/// <summary>Window What's new – the changes of a new version after its first start, only for reading (docs/rozbor_m5.md, 6.3).</summary>
public partial class WhatsNewWindow : Window
{
    public WhatsNewWindow(WhatsNewViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        WindowPlacement.KeepOnWorkArea(this);
    }
}

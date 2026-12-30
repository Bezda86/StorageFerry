// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Collections.ObjectModel;
using StorageFerry.Core.Models;
using StorageFerry.Localization;
using StorageFerry.ViewModels.Infrastructure;

namespace StorageFerry.ViewModels;

/// <summary>Editable folder group in the window Settings: its name, root folders, managed files and managed folders.</summary>
public sealed class FolderGroupViewModel : ViewModelBase
{
    private readonly Guid _id;
    private string _name;
    private string _serverRoot;
    private string _pcRoot;
    private string _nasRoot;

    public FolderGroupViewModel(FolderGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);

        _id = group.Id;
        _name = group.Name;
        _serverRoot = group.ServerRoot;
        _pcRoot = group.PcRoot;
        _nasRoot = group.NasRoot;
        Files = new ObservableCollection<TrackedFileRowViewModel>(group.Files.Select(f => new TrackedFileRowViewModel(f)));
        Files.CollectionChanged += (_, _) => OnPropertyChanged(nameof(FileCount));
        ManagedFolders = new ObservableCollection<ManagedFolderSettingsRow>(group.ManagedFolders.Select(f => new ManagedFolderSettingsRow(f)));
        ManagedFolders.CollectionChanged += (_, _) => OnPropertyChanged(nameof(ManagedFolderCount));
    }

    public Guid Id => _id;

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value ?? string.Empty))
                OnPropertyChanged(nameof(DisplayName));
        }
    }

    /// <summary>Name for headers and questions: trimmed, or "(no name)".</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Strings.Settings_Error_Unnamed : Name.Trim();

    /// <summary>Main folder on the server.</summary>
    public string ServerRoot
    {
        get => _serverRoot;
        set => SetProperty(ref _serverRoot, value ?? string.Empty);
    }

    public string PcRoot
    {
        get => _pcRoot;
        set => SetProperty(ref _pcRoot, value ?? string.Empty);
    }

    /// <summary>Optional root folder on the NAS.</summary>
    public string NasRoot
    {
        get => _nasRoot;
        set => SetProperty(ref _nasRoot, value ?? string.Empty);
    }

    public ObservableCollection<TrackedFileRowViewModel> Files { get; }

    public int FileCount => Files.Count;

    /// <summary>Managed folders of the group (M3b) in the order of the list.</summary>
    public ObservableCollection<ManagedFolderSettingsRow> ManagedFolders { get; }

    public int ManagedFolderCount => ManagedFolders.Count;

    /// <summary>The group with trimmed texts; the Ids stay, so the state of the files and folders is kept.</summary>
    public FolderGroup ToModel() => new()
    {
        Id = _id,
        Name = Name.Trim(),
        ServerRoot = ServerRoot.Trim(),
        PcRoot = PcRoot.Trim(),
        NasRoot = NasRoot.Trim(),
        Files = Files.Select(f => f.ToModel()).ToList(),
        ManagedFolders = ManagedFolders.Select(f => f.ToModel()).ToList(),
    };
}

/// <summary>Editable row of the list of managed folders of a group in the window Settings (docs/rozbor_m3b.md, 3.2).</summary>
public sealed class ManagedFolderSettingsRow : ViewModelBase
{
    private readonly Guid _id;
    private string _name;

    public ManagedFolderSettingsRow(ManagedFolder folder)
    {
        ArgumentNullException.ThrowIfNull(folder);

        _id = folder.Id;
        _name = folder.Name;
    }

    public Guid Id => _id;

    /// <summary>Name of the folder directly in the main folder on the server.</summary>
    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value ?? string.Empty))
                OnPropertyChanged(nameof(DisplayName));
        }
    }

    /// <summary>Name for headers and questions: trimmed, or "(no name)".</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Strings.Settings_Error_Unnamed : Name.Trim();

    /// <summary>The row as a managed folder with a trimmed name; the Id stays, so the baselines of its files are kept.</summary>
    public ManagedFolder ToModel() => new() { Id = _id, Name = Name.Trim() };
}

/// <summary>Editable row of the list of managed files of a group in the window Settings.</summary>
public sealed class TrackedFileRowViewModel : ViewModelBase
{
    private readonly Guid _id;
    private bool _isActive;
    private string _displayName;
    private string _fileName;

    public TrackedFileRowViewModel(TrackedFile file)
    {
        ArgumentNullException.ThrowIfNull(file);

        _id = file.Id;
        _isActive = file.IsActive;
        _displayName = file.DisplayName;
        _fileName = file.FileName;
    }

    public Guid Id => _id;

    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }

    public string DisplayName
    {
        get => _displayName;
        set => SetProperty(ref _displayName, value ?? string.Empty);
    }

    /// <summary>Name of the file with its extension, as on the server.</summary>
    public string FileName
    {
        get => _fileName;
        set => SetProperty(ref _fileName, value ?? string.Empty);
    }

    /// <summary>The row as a managed file with trimmed texts; the Id stays, so the state of the file is kept.</summary>
    public TrackedFile ToModel() => new()
    {
        Id = _id,
        IsActive = IsActive,
        DisplayName = DisplayName.Trim(),
        FileName = FileName.Trim(),
    };
}

/// <summary>One language in the block LanguageSection; exactly one is selected.</summary>
public sealed class LanguageOptionViewModel : ViewModelBase
{
    private readonly Action<LanguageOptionViewModel> _onSelected;
    private bool _isSelected;

    internal LanguageOptionViewModel(AppLanguage language, string name, bool isSelected, Action<LanguageOptionViewModel> onSelected)
    {
        Language = language;
        Name = name;
        _isSelected = isSelected;
        _onSelected = onSelected;
    }

    public AppLanguage Language { get; }

    /// <summary>Name of the language in the language itself: English, Deutsch, Čeština.</summary>
    public string Name { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value) && value)
                _onSelected(this);
        }
    }

    internal void Deselect() => SetProperty(ref _isSelected, false, nameof(IsSelected));
}

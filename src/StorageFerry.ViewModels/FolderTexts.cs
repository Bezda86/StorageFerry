// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Localization;

namespace StorageFerry.ViewModels;

/// <summary>Names of the places and of the folders of a group in the language of the application.</summary>
public static class FolderTexts
{
    public static string Place(FolderPlace place) => place switch
    {
        FolderPlace.Server => Strings.Folder_Place_Server,
        FolderPlace.Pc => Strings.Folder_Place_Pc,
        _ => Strings.Folder_Place_Nas,
    };

    public static string Folder(FolderKind kind) => kind switch
    {
        FolderKind.ServerMain => Strings.Folder_ServerMain,
        FolderKind.ServerBackup => Strings.Folder_ServerBackup,
        FolderKind.Root => Strings.Folder_Root,
        FolderKind.Current => Strings.Folder_Current,
        FolderKind.Working => Strings.Folder_Working,
        FolderKind.Backup => Strings.Folder_Backup,
        _ => Strings.Folder_Archive,
    };
}

/// <summary>One line of a list of folders: the place (only at the first folder of the place), the folder and its full path.</summary>
public sealed class FolderLineViewModel
{
    public FolderLineViewModel(string placeText, string folderText, string path)
    {
        PlaceText = placeText;
        FolderText = folderText;
        Path = path;
    }

    public string PlaceText { get; }

    public string FolderText { get; }

    public string Path { get; }
}

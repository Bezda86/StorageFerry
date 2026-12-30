// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

namespace StorageFerry.Core.Services;

/// <summary>
/// Points of the download, the upload and the synchronization to the NAS where the tests step in (docs/rozbor_m3.md,
/// 17): an error in a chosen step, or a colleague who opens or saves the file between two steps. The application itself
/// does nothing there.
/// </summary>
public enum OperationPoint
{
    // Download (docs/rozbor_m3.md, 3)
    DownloadRecheck,
    DownloadReadServer,
    DownloadServerRead,
    DownloadBackupWorking,
    DownloadBackupCurrent,
    DownloadBackupServerVersion,
    DownloadReplaceCurrent,
    DownloadReplaceWorking,
    DownloadBaseline,

    // Upload (docs/rozbor_m3.md, 4.1)
    UploadSnapshot,
    UploadRecheck,
    UploadBackupWorking,
    UploadServerBackup,
    UploadServerBackupRename,
    UploadNewVersion,
    UploadFinalCheck,
    UploadRename,
    UploadBaseline,
    UploadCurrent,

    // Download of a file of a managed folder (docs/rozbor_m3b.md, 6.3)
    FolderDownloadFolders,
    FolderDownloadRecheck,
    FolderDownloadReadServer,
    FolderDownloadServerRead,
    FolderDownloadVerify,
    FolderDownloadFinalCheck,
    FolderDownloadRename,
    FolderDownloadBaseline,

    // Upload of a file of a managed folder (docs/rozbor_m3b.md, 7.3)
    FolderUploadFolders,
    FolderUploadRecheck,
    FolderUploadReadPc,
    FolderUploadPcRead,
    FolderUploadVerify,
    FolderUploadFinalCheck,
    FolderUploadRename,
    FolderUploadBaseline,

    // Download and upload of a managed folder: whether the working folders and the server still answer after a file that
    // was not copied (M5)
    FolderRootCheck,

    // Synchronization to the NAS (docs/rozbor_m4.md, 3.1, 5 and 6)
    NasHash,
    NasRootCheck,
    NasFolder,
    NasKeepCopy,
    NasReadPc,
    NasPcRead,
    NasVerify,
    NasFinalCheck,
    NasRename,
    NasState,
    NasBackup,

    // Writes of the writers
    FolderCreate,
    InternetMark,
    TempWritten,
}

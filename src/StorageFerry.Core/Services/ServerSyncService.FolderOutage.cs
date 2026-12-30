// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;

namespace StorageFerry.Core.Services;

/// <summary>
/// Whether the server and the working folders answer during the download and the upload of the managed folders (M5): before
/// the first file of a folder, and again after every file that was not copied – the problem may be the file alone, or the
/// VPN, the NAS or the disk is gone. Then the rest is left out (<see cref="FolderOutage"/>) instead of waiting for the
/// limit of every file. The preparation of the download asks the same after a file whose content it could not compare.
/// Only reads.
/// </summary>
public sealed partial class ServerSyncService
{
    /// <summary>
    /// Before the first file of a folder: why nothing of it can be copied, or null. A root that did not answer earlier in
    /// the operation is not asked again.
    /// </summary>
    private async Task<string?> UnavailableAsync(FolderCheckItem item, ReachabilityCache probe, FolderOutage outage)
    {
        if (outage.ReasonFor(item) is { } known)
            return known;
        if (!await probe.IsRootReachableAsync(item.WorkingRoot!).ConfigureAwait(false))
            return outage.DoesNotAnswer(item.WorkingRoot!, RootPlace.WorkingFolders, WorkingFoldersUnavailable(item));
        return await probe.IsRootReachableAsync(item.ServerFolder!).ConfigureAwait(false)
            ? null
            : outage.DoesNotAnswer(item.ServerFolder!, RootPlace.Server, ServerUnavailable());
    }

    /// <summary>
    /// After a file that was not copied, or not compared: why the rest of the folder cannot be copied either, or null when
    /// both roots answer and the problem is the file alone. Not only after an error – without the server a lock that cannot
    /// be opened looks like a document open by an unknown user.
    /// </summary>
    private async Task<string?> StoppedAnsweringAsync(FolderCheckItem item, SilentRoots silent)
    {
        if (!await StillAnswersAsync(item.WorkingRoot!).ConfigureAwait(false))
            return silent.DoesNotAnswer(item.WorkingRoot!, RootPlace.WorkingFolders, WorkingFoldersUnavailable(item));
        return await StillAnswersAsync(item.ServerFolder!).ConfigureAwait(false)
            ? null
            : silent.DoesNotAnswer(item.ServerFolder!, RootPlace.Server, ServerUnavailable());
    }

    /// <summary>
    /// The root of the path answers within the limit (CLAUDE.md, rule 6). It is opened for reading: whether it only exists
    /// the SMB client of Windows may say from its cache for up to 10 s after the connection was lost (docs/rozbor_m3.md, 5.2).
    /// </summary>
    private Task<bool> StillAnswersAsync(string path)
    {
        Checkpoint?.Invoke(OperationPoint.FolderRootCheck, path);
        return FileOps.DirectoryExistsAsync(ReachabilityCache.RootOf(path), ProbeTimeout, RootAnswers);
    }

    /// <summary>
    /// Only a network error and a missing root – a disk that is not connected – mean no answer. Access denied is one: the
    /// user need not have the right to list the root of the shared folder to work in the folders below it.
    /// </summary>
    private bool RootAnswers(string root)
    {
        try
        {
            return FreshReader.ReadFolderAttributes(root) is not null;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
        catch (IOException ex)
        {
            return !IsOutage(ex);
        }
    }

    /// <summary>The errors of Windows that say the server, the network or the disk is not there; any other one came from the root itself.</summary>
    private static bool IsOutage(IOException error) => (error.HResult & 0xFFFF) switch
    {
        // ERROR_REM_NOT_LIST, BAD_NETPATH, NETWORK_BUSY, DEV_NOT_EXIST, ADAP_HDW_ERR, UNEXP_NET_ERR, NETNAME_DELETED, BAD_NET_NAME
        51 or 53 or 54 or 55 or 57 or 59 or 64 or 67 => true,

        // ERROR_SEM_TIMEOUT, VC_DISCONNECTED, TIMEOUT
        121 or 240 or 1460 => true,

        // ERROR_CONNECTION_UNAVAIL, NO_NET_OR_BAD_PATH, NO_NETWORK, CONNECTION_REFUSED, GRACEFUL_DISCONNECT, NOT_CONNECTED
        1201 or 1203 or 1222 or 1225 or 1226 or 2250 => true,

        // ERROR_NETWORK_UNREACHABLE, HOST_UNREACHABLE, PROTOCOL_UNREACHABLE, PORT_UNREACHABLE, REQUEST_ABORTED, CONNECTION_ABORTED, HOST_DOWN
        (>= 1231 and <= 1236) or 1256 => true,

        // The disk: ERROR_NOT_READY, NO_SUCH_DEVICE, NO_MEDIA_IN_DRIVE, DEVICE_NOT_CONNECTED, DEVICE_REMOVED
        21 or 433 or 1112 or 1167 or 1617 => true,

        _ => false,
    };
}

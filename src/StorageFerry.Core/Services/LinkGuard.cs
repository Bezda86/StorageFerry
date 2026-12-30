// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using StorageFerry.Core.Models;
using StorageFerry.Localization;

namespace StorageFerry.Core.Services;

/// <summary>A writer refused the target and nothing was written there; the message is the reason for the log.</summary>
internal abstract class RefusedWriteException(string reason) : IOException(reason)
{
}

/// <summary>A folder on the way to a target is a link (CLAUDE.md, rule 10).</summary>
internal sealed class LinkedFolderException(string folder) : RefusedWriteException(TextFormat.Format(Strings.Reason_FolderIsLink, folder))
{
}

/// <summary>The target is a file of a managed folder that is never transferred (CLAUDE.md, rule 11; <see cref="TransferRules"/>).</summary>
internal sealed class NotTransferredException(string reason) : RefusedWriteException(reason)
{
}

/// <summary>
/// Looks for links on the way to a write (CLAUDE.md, rule 10; docs/rozbor_m4b.md, 3.4). A link – a junction, a mounted
/// volume or a symbolic link in place of a folder – may lead anywhere, even to the company server, so nothing is written,
/// created or moved through it. Every writer has one and asks it right before each write. The root folder of the group
/// (on the server the main folder) and what is above it is not looked at: it is the path the user gave in Settings. It
/// only reads, every look with the read limit (rule 6).
/// </summary>
internal sealed class LinkGuard(string root, WriteSettings settings)
{
    private readonly string _root = PathRules.Normalize(root);

    /// <summary>
    /// No folder under the root folder down to this one is a link. A missing folder is fine: it is going to be created, or
    /// Windows refuses the write. A link ends with <see cref="LinkedFolderException"/>; when it cannot be found out, the
    /// error stops the write too.
    /// </summary>
    public async Task EnsureNoLinkAsync(string folder, CancellationToken cancellationToken)
    {
        // All looks start at once – one after another they would add up over the VPN – and are read from the top.
        foreach (var look in WayTo(folder).Select(path => ExistsAsync(path, cancellationToken)).ToList())
        {
            if (!await look.ConfigureAwait(false))
                return;
        }
    }

    /// <summary>The same without waiting, for the yearly move.</summary>
    public void EnsureNoLink(string folder)
    {
        foreach (var path in WayTo(folder))
        {
            if (!Look(path))
                return;
        }
    }

    /// <summary>Whether this one folder is there; a link in its place ends with <see cref="LinkedFolderException"/>. The root folder may be a link.</summary>
    public Task<bool> ExistsAsync(string folder, CancellationToken cancellationToken) =>
        FileOps.WithTimeoutAsync(() => IsRoot(folder) ? Directory.Exists(folder) : Look(folder), settings.ReadTimeout, cancellationToken);

    /// <summary>The folders under the root folder down to this one, from the top; none for the root folder itself.</summary>
    public IReadOnlyList<string> WayTo(string folder)
    {
        var way = new Stack<string>();
        for (var path = PathRules.Normalize(folder); !IsRoot(path); path = Path.GetDirectoryName(path) ?? throw Outside(folder))
            way.Push(path);
        return way.ToArray();
    }

    private InvalidOperationException Outside(string folder) =>
        new(string.Create(CultureInfo.InvariantCulture, $"The folder does not lie under {_root}: {folder}"));

    private bool IsRoot(string folder) => string.Equals(folder, _root, StringComparison.OrdinalIgnoreCase);

    private bool Look(string folder)
    {
        FileAttributes? attributes;
        try
        {
            attributes = settings.FreshReader.ReadFolderAttributes(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It may be a link. Not passed on as it is: access denied would look like a target open in another program.
            throw new IOException(ex.Message, ex);
        }

        if (attributes is not { } found)
            return false;
        if ((found & FileAttributes.ReparsePoint) != 0)
            throw new LinkedFolderException(folder);
        return (found & FileAttributes.Directory) != 0;
    }
}

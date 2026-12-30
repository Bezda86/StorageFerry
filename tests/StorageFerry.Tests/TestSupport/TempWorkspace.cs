// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Diagnostics;
using System.Globalization;
using System.Text;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;

namespace StorageFerry.Tests.TestSupport;

/// <summary>
/// Temporary folders that stand for the company server, the PC, the NAS and the data of the application in the tests
/// (CLAUDE.md, rule 8). Nothing outside them is ever touched.
/// </summary>
internal sealed class TempWorkspace : IDisposable
{
    public TempWorkspace()
    {
        Root = Path.Combine(Path.GetTempPath(), "storageferry-tests-" + Guid.NewGuid().ToString("N"));
        Server = CreateDirectory("server");
        Pc = CreateDirectory("pc");
        Nas = CreateDirectory("nas");
        AppData = CreateDirectory("appdata");
    }

    public string Root { get; }

    public string Server { get; }

    public string Pc { get; }

    public string Nas { get; }

    /// <summary>Folder of settings.json, state.json and log.txt – instead of %APPDATA%\StorageFerry.</summary>
    public string AppData { get; }

    /// <summary>
    /// A folder group "name" with its main folder on the "server" (created, with the files in it) and root folders on
    /// the PC and the NAS (not created). The files get the name without the extension as their display name.
    /// </summary>
    public FolderGroup CreateGroup(string name, bool withNas = true, params string[] fileNames)
    {
        var serverRoot = Path.Combine(Server, name);
        Directory.CreateDirectory(serverRoot);
        foreach (var fileName in fileNames)
            WriteFile(Path.Combine(serverRoot, fileName), "obsah " + fileName, DateTime.UtcNow.AddHours(-2));

        return new FolderGroup
        {
            Name = name,
            ServerRoot = serverRoot,
            PcRoot = Path.Combine(Pc, name),
            NasRoot = withNas ? Path.Combine(Nas, name) : string.Empty,
            Files = fileNames.Select(fileName => new TrackedFile
            {
                DisplayName = Path.GetFileNameWithoutExtension(fileName),
                FileName = fileName,
            }).ToList(),
        };
    }

    public static AppSettings CreateSettings(params FolderGroup[] groups) => new() { Groups = groups.ToList() };

    public static void WriteFile(string path, string content, DateTime? lastWriteUtc = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        if (lastWriteUtc is { } time)
            File.SetLastWriteTimeUtc(path, time);
    }

    /// <summary>
    /// The mark "file from the internet" of Windows as a browser writes it, with the address the file came from; the time
    /// of the file stays. It is a stream of NTFS, so elsewhere than on Windows the test is skipped.
    /// </summary>
    public static void MarkFromInternet(string path, int zone = 3) =>
        WriteMark(path, Encoding.UTF8.GetBytes($"[ZoneTransfer]\r\nZoneId={zone}\r\nReferrerUrl=https://example.com/katalog\r\nHostUrl=https://example.com/katalog/tajne.xlsx\r\n"));

    /// <summary>A mark with this content, whole or damaged.</summary>
    public static void WriteMark(string path, byte[] content)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The mark is a stream of NTFS.");

        var time = File.GetLastWriteTimeUtc(path);
        File.WriteAllBytes(path + ":Zone.Identifier", content);
        File.SetLastWriteTimeUtc(path, time);
    }

    /// <summary>The whole mark of the file as text, or null without one.</summary>
    public static string? MarkOf(string path)
    {
        Assert.True(File.Exists(path), path);
        try
        {
            return File.ReadAllText(path + ":Zone.Identifier");
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Simulates that somebody has the file open in LibreOffice (reference: CreateLibreOfficeLock); returns the path of the lock.</summary>
    public static string CreateLibreOfficeLock(string filePath, string user, string host, DateTime? openedLocal = null)
    {
        var opened = (openedLocal ?? new DateTime(2026, 11, 22, 14, 10, 0)).ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
        var lockPath = Path.Combine(Path.GetDirectoryName(filePath)!, LockDetector.LibreOfficeLockName(Path.GetFileName(filePath)));
        File.WriteAllText(lockPath, $"{user},sysuser,{host},{opened},file:///home/{host}/.config/libreoffice/4;");
        return lockPath;
    }

    /// <summary>
    /// Simulates that somebody has the file open in Microsoft Office: the owner file ~$name in the layout written by Excel
    /// of Microsoft 365 (checked 30 November 2026) – the length and the name in Windows-1250 in bytes 0–54, the length and
    /// the name in UTF-16 from byte 55. Without the UTF-16 part as in the sample of the reference. Returns its path.
    /// </summary>
    public static string CreateOfficeOwnerFile(string filePath, string user, bool withUnicode = true, string? ownerName = null)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var ansi = Encoding.GetEncoding(1250).GetBytes(user);
        var bytes = new List<byte> { (byte)ansi.Length };
        bytes.AddRange(ansi);
        bytes.AddRange(Enumerable.Repeat((byte)' ', 54 - ansi.Length));
        if (withUnicode)
        {
            bytes.AddRange(BitConverter.GetBytes((ushort)user.Length));
            bytes.AddRange(Encoding.Unicode.GetBytes(user.PadRight(54)));
        }
        else
        {
            bytes.AddRange(new byte[162 - bytes.Count]);
        }

        var ownerPath = Path.Combine(Path.GetDirectoryName(filePath)!, ownerName ?? "~$" + Path.GetFileName(filePath));
        File.WriteAllBytes(ownerPath, [.. bytes]);
        File.SetAttributes(ownerPath, FileAttributes.Hidden | FileAttributes.Archive);
        return ownerPath;
    }

    /// <summary>
    /// A real link to a folder: a junction, which – unlike a symbolic link – needs no rights of an administrator. .NET
    /// cannot create one, so the command mklink of Windows does it.
    /// </summary>
    public static void CreateJunction(string link, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        Directory.CreateDirectory(target);
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        Assert.True((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0, link);
    }

    /// <summary>Where the links of <see cref="MoveElsewhereAndLink"/> lead: outside the folders of every group.</summary>
    public string Elsewhere => Path.Combine(Root, "elsewhere");

    /// <summary>
    /// The folder moves elsewhere with all it has and a link stays in its place – like somebody who needs space on a disk
    /// does it. A folder that is missing gets a link to a new empty one. Returns where the link leads.
    /// </summary>
    public string MoveElsewhereAndLink(string folder)
    {
        var target = Path.Combine(Elsewhere, Path.GetRelativePath(Root, folder).Replace(Path.DirectorySeparatorChar, '_'));
        Directory.CreateDirectory(Elsewhere);
        if (Directory.Exists(folder))
            Directory.Move(folder, target);
        CreateJunction(folder, target);
        return target;
    }

    /// <summary>A link in place of the folder that leads nowhere: its target was deleted.</summary>
    public void LinkToNowhere(string folder) => Directory.Delete(MoveElsewhereAndLink(folder), recursive: true);

    /// <summary>
    /// Every file and folder under the given folders with all that a write could change: the relative path, the size,
    /// the times of the last change and of the creation, the attributes and the SHA-256 of the content
    /// (docs/rozbor_m2.md, 10.3). The time of the last access is left out – reading may change it.
    /// </summary>
    public List<string> DetailedSnapshot(params string[] folders) =>
        folders
            .SelectMany(folder => Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories).Append(folder))
            .Select(path =>
            {
                var relative = Path.GetRelativePath(Root, path);
                if (Directory.Exists(path))
                {
                    var directory = new DirectoryInfo(path);
                    return $"{relative}\\ {directory.Attributes} {directory.CreationTimeUtc:O}";
                }

                var file = new FileInfo(path);
                return $"{relative} {file.Length} {file.LastWriteTimeUtc:O} {file.CreationTimeUtc:O} {file.Attributes} {FileOps.ComputeHash(path)}";
            })
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>All files and folders under the root, relative – the same list before and after means nothing was created.</summary>
    public List<string> Snapshot() =>
        Directory.GetFileSystemEntries(Root, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(Root, path))
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Deletes the folder with everything in it. Something may still have a file or a folder in it open – a read that the
    /// test left hanging, the watcher of the changes, the antivirus: then it is deleted after all the tests
    /// (<see cref="WorkspaceLeftovers"/>). Cleaning up does not matter for the result of the test.
    /// </summary>
    public void Dispose()
    {
        if (!WorkspaceLeftovers.TryDelete(Root))
            WorkspaceLeftovers.Add(Root);
    }

    private string CreateDirectory(string name)
    {
        var path = Path.Combine(Root, name);
        Directory.CreateDirectory(path);
        return path;
    }
}

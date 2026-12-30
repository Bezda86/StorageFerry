# StorageFerry

StorageFerry is a Windows desktop application that carries a chosen set of files between a **company file server**, your **PC** and your **NAS** – and never overwrites anything behind your back.

It is made for one person who works on shared documents that live on a server behind a VPN: download them, edit them on the PC, upload them back, and keep a mirror with backups on the NAS. It works with any files; for LibreOffice and Microsoft Office documents it also shows who has them open and which version they are.

- **Nothing runs on the server.** It is an ordinary shared folder. StorageFerry reads it with shared access, so it does not block anybody.
- **Nothing is written to the server without your confirmation.** The upload window lists every write before it happens.
- **Your files are never deleted** – not on the server, not on the PC, not on the NAS.
- The application is in English, German and Czech.

Versions below 1.0 are still being tried out on real files. Keep your own backups.

## How it works

Files that share the same folders form a **folder group**. The group has a main folder on the server and a root folder on the PC and, optionally, on the NAS. StorageFerry works with fixed subfolders in them:

| Place | Folder | What is in it |
|---|---|---|
| server | main folder | the managed files, as everybody uses them |
| server | Backup | the previous version of a file before each upload; it only grows |
| PC, NAS | Current | a copy of the latest version from the server; it is not edited |
| PC, NAS | Working | the copy you open and edit |
| PC, NAS | Backup, Archive | backups from the newest year, and older years in subfolders |

The names of the subfolders can be changed. After every download and upload StorageFerry remembers a **baseline** of the file – its time, size and SHA-256 –, so it always knows which side has changed since.

| Button | What it does |
|---|---|
| *Check server* (`F5`) | Compares the server and the PC with the baselines: unchanged, changed on the server, ready to upload, conflict, in use and by whom. It only reads. |
| *Download from company* | Shows what can be downloaded. A working copy with changes that are not on the server is overwritten only when you say so, and it is backed up first. |
| *Upload to company* | Shows every write first: the backup of the version on the server and the new version. A file that somebody has open or has changed since your download cannot be uploaded. |
| *Sync now* | Copies the folders of the PC to the NAS, one way. It can also run by itself a few minutes after you save a file. |

**Managed folders** are whole subfolders of the main folder, for example with pictures or PDF files. They are transferred with their subfolders and without backups; the upload window says so. A file there that has changed on both sides is never overwritten.

## Safety rules

1. Only the upload writes to the server, only after you have confirmed the list of writes, and never in the background.
2. Right before a file on the server is replaced, StorageFerry checks again that nobody has it open and that it has not changed since your download. The previous version of a managed file is copied to Backup and verified. The new one is written to a temporary file next to the target, verified with SHA-256 and only then renamed. When anything fails before that, the file on the server stays as it was.
3. A file changed on both sides is a conflict and cannot be uploaded. A download replaces your copy only when you confirm it, after a backup.
4. The NAS is a one-way mirror. A copy on the NAS that something else has changed is backed up first; in a managed folder it is not touched at all, only reported.
5. Nothing is written through a link (junction, mounted volume, symbolic link) that could lead somewhere else.
6. Many files at once are suspicious: when an unusual number of files in a managed folder would be overwritten, StorageFerry asks first.
7. The mark *file from the internet* is copied with every file, so Office still opens it in Protected View.

### Files that are not transferred

In managed folders, StorageFerry does not transfer files that can run something – in no direction. The end of the name decides: `invoice.pdf.exe` is not transferred, `invoice.exe.pdf` is.

<!-- blocked-extensions -->

| Kind | Extensions |
|---|---|
| Programs and installers | `.exe .com .scr .pif .cpl .dll .ocx .msi .msp .mst .msu .msix .msixbundle .appx .appxbundle .appinstaller .application .gadget .ppkg .xbap .jar .jnlp .xll .wll .vsto .oxt` |
| Scripts | `.bat .cmd .ps1 .ps1xml .psm1 .psd1 .psc1 .pssc .cdxml .vb .vbs .vbe .js .jse .ws .wsf .wsh .wsc .sct .hta .htc .pl .py .pyc .pyo .pyw .pyz .pyzw` |
| Shortcuts and links | `.lnk .url .website .scf .library-ms .search-ms .searchconnector-ms .appref-ms .appcontent-ms .settingcontent-ms .rdp` |
| Help, settings, data queries | `.chm .hlp .msc .reg .inf .theme .themepack .deskthemepack .diagcab .diagpkg .printerexport .webpnp .wsb .iqy .oqy .rqy .dqy .odc .udl .slk` |
| Disk images | `.iso .img .vhd .vhdx` |

A file with an invisible character in its name that changes the direction of writing (U+202A–U+202E, U+2066–U+2069) is not transferred either: a program can look like a document that way.

## Installation

You need 64-bit Windows 10 or 11 and no administrator rights. .NET is included. Download one of the two files from the [latest release](https://github.com/Bezda86/StorageFerry/releases/latest):

| | Installer | Portable |
|---|---|---|
| File | `StorageFerry-win-Setup.exe` | `StorageFerry-win-Portable.zip` |
| Folder | `%LOCALAPPDATA%\StorageFerry` | wherever you unpack it, e.g. `%LOCALAPPDATA%\Programs\StorageFerry` |
| Removal | *Settings* → *Apps* → *Installed apps* | close the application and delete the folder |

1. Compare the file with the SHA-256 on the page of the release:

   ```powershell
   Get-FileHash .\StorageFerry-win-Setup.exe
   ```

2. The program has no code-signing certificate, so Windows (SmartScreen) asks before the first start: *More info* → *Run anyway*. With Smart App Control switched on, Windows will probably not start it.
3. Put the portable version into a folder in your profile. Not into a folder right on drive `C:` (by default every account on the computer can write there), not on the network and not into Downloads.

The settings and the baselines are in `%APPDATA%\StorageFerry` and stay there after the application is removed.

## Updates and privacy

- After the start, at most once a day, StorageFerry reads the list of versions from this repository. GitHub is the only place on the internet it contacts. It sees your IP address, as with any download; nothing about your files or settings is sent. You can switch the check off in *Settings* → *Language and updates*.
- A new version is downloaded and installed only after you click the button and confirm it.
- The list of versions is signed (ECDSA P-256) and the application knows only the public keys. A list with another signature, or a package that does not match the list, is refused. Somebody who got into the GitHub account could hold new versions back, but the application would not install a version of theirs. The first download is not checked by the application; [SECURITY.md](SECURITY.md#checking-a-release) says how to check it yourself.

## Building from source

You need Windows and the .NET SDK 10.0.405 or a newer 10.0.x, alone or with Visual Studio 2026:

```powershell
dotnet build
dotnet test
dotnet run --project src/StorageFerry.App
```

| Folder | Content |
|---|---|
| `src/StorageFerry.Core` | models, settings, comparison, download, upload, NAS, locks, updates |
| `src/StorageFerry.Localization` | texts in English, German and Czech |
| `src/StorageFerry.ViewModels` | view models without WPF |
| `src/StorageFerry.App` | the WPF application |
| `tests/` | automatic tests; they work only in temporary folders |
| `tools/` | the icon, trial folders with every state of a file, the release script and the signing tool |

The parameters `--lang en|de|cs` and `--data <folder>` start the application in another language and with other data, for example for trials.

The application is developed by one person with the help of Claude Code. Comments in the code refer to working notes such as `docs/rozbor_m5.md` or `CLAUDE.md`; they are in Czech and are not part of this repository.

## Questions and problems

Write to [Issues](https://github.com/Bezda86/StorageFerry/issues), in English, German or Czech. Before you attach `log.txt`, look through it: it contains names of your files and folders. For a security problem see [SECURITY.md](SECURITY.md).

Pull requests are not accepted for now, so that the whole code has a single author. Ideas are welcome.

## License

Copyright (C) 2026 Bezda86. StorageFerry is free software under the [GNU General Public License, version 3](LICENSE), with an [additional permission](NOTICE.txt) to distribute it together with .NET, the Microsoft libraries that belong to it, and Velopack. There is no warranty.

Installation and updates use [Velopack](https://github.com/velopack/velopack) (MIT License).

# Security

StorageFerry writes to a company file server, so its safety rules are the most important part of it. They are in the [README](README.md#safety-rules).

## Reporting a problem

Please do not write about a security problem in Issues. Use [*Report a vulnerability*](https://github.com/Bezda86/StorageFerry/security/advisories/new) on the *Security* tab of this repository; only the author sees the report. Write which version it is, what happens and how to repeat it. Leave out names of your company, servers and files.

The application is developed by one person in their free time, so an answer can take a few days.

## Supported versions

Only the latest release. Fixes come as a new version, which the application offers by itself.

## What to report

- a write to the server that the upload window did not show, or any write to the server without a confirmation,
- a file that was overwritten or deleted against the rules in the README,
- a file, a file name or a document on the server or on the NAS that makes the application do something it should not,
- an update that the application accepts although the author has not signed it.

A program that already runs under your Windows account can change the folder of the application or your files directly. StorageFerry cannot prevent that.

## Checking a release

The hashes of both files for the first installation are on the page of each release. They are also in the signed list `StorageFerry-releases.json` of the release. With a clone of this repository and the .NET SDK you can check them against the signature:

```powershell
powershell -ExecutionPolicy Bypass -File tools\vydani.ps1 -Overit -Slozka C:\path\to\a\new\folder
```

The script downloads the latest release, verifies the signature with the public keys in `src/StorageFerry.Core/Updates/ReleaseKeys.cs` and compares every file with the list. Its messages are in Czech; it ends with an error when something does not match.

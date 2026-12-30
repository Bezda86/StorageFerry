// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Services;
using StorageFerry.Localization;

namespace StorageFerry.Core.Updates;

/// <summary>
/// Finds, downloads and installs a new version of the application (CLAUDE.md, rule 14; docs/rozbor_m5.md, 5). Each step
/// checks what the one before it did not: the signature before anything in the list is read, the package after the
/// download and again right before Update.exe starts. The user is asked between the steps by the main window.
/// </summary>
public sealed class UpdateService
{
    private const int BufferSize = 128 * 1024;

    /// <summary>Where the application runs from; it is updated only from a folder of its own on this computer.</summary>
    public required ProgramFolder Folder { get; init; }

    /// <summary>The keys of the author (<see cref="ReleaseKeys.All"/>); without them nothing is looked for.</summary>
    public required IReadOnlyList<string> PublicKeys { get; init; }

    /// <summary>Name of the application in the list of releases.</summary>
    public required string PackageId { get; init; }

    public required IReleaseSource Source { get; init; }

    public required IUpdateInstaller Installer { get; init; }

    /// <summary>The changes between two versions for the window What's new.</summary>
    public Func<Version, Version, IReadOnlyList<VersionNews>> NewsSince { get; init; } = WhatsNew.Since;

    /// <summary>For the day of the last check and for both limits.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>For the whole list, with the redirects.</summary>
    public TimeSpan ListTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>A download ends when nothing comes for this long.</summary>
    public TimeSpan SilenceTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Why the application cannot be updated, for the user; null when it can. Then nothing is ever looked for.</summary>
    public string? UnavailableReason => Folder.Obstacle switch
    {
        UpdateObstacle.NotPackaged => Strings.Update_NotPackaged,
        UpdateObstacle.OnNetwork => TextFormat.Format(Strings.Update_OnNetwork, Folder.Root),
        UpdateObstacle.NotWritable => TextFormat.Format(Strings.Update_NotWritable, Folder.Root),
        _ => PublicKeys.Count == 0 ? Strings.Update_NoKeys : null,
    };

    /// <summary>The time is today by the calendar of the user: another check by itself comes tomorrow at the earliest.</summary>
    public bool WasToday(DateTime? utc) =>
        utc is { } time && TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(time, DateTimeKind.Utc), Clock.LocalTimeZone).Date == Clock.GetLocalNow().Date;

    /// <summary>The highest released version above the running one, or null. Only the signed list is downloaded.</summary>
    /// <exception cref="UntrustedReleaseException">The list has no valid signature.</exception>
    /// <exception cref="TimeoutException">The source did not answer in time.</exception>
    public async Task<Release?> FindAsync(Version running, CancellationToken cancellationToken)
    {
        ThrowIfUnavailable();
        var file = await ReadListAsync(cancellationToken).ConfigureAwait(false);
        return ReleaseList.Parse(SignedReleaseList.Verify(file, PublicKeys), PackageId).NewerThan(running);
    }

    /// <summary>
    /// Downloads the package of the release and checks it. A file of the same name from before is used only when it is the
    /// signed one: the installer would take any.
    /// </summary>
    /// <param name="progress">Downloaded bytes.</param>
    /// <exception cref="UntrustedReleaseException">The package is not the signed one; it was deleted.</exception>
    public async Task DownloadAsync(Release release, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(release);
        ThrowIfUnavailable();

        var path = Installer.PathOf(release.Package);
        if (File.Exists(path) && !release.Package.Matches(path))
            File.Delete(path);

        await Installer.PrepareAsync(release, target => DownloadToAsync(target, release, progress, cancellationToken), cancellationToken).ConfigureAwait(false);
        ThrowIfNotSigned(path, release);
    }

    /// <summary>
    /// Starts the installation of a downloaded package, which begins when the application ends. The package is checked once
    /// more, because the installer does not do it.
    /// </summary>
    /// <exception cref="UntrustedReleaseException">The package is not the signed one; it was deleted.</exception>
    public void Install(Release release, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(release);
        ThrowIfUnavailable();
        ThrowIfNotSigned(Installer.PathOf(release.Package), release);
        cancellationToken.ThrowIfCancellationRequested();
        Installer.Start(release);
    }

    private void ThrowIfUnavailable()
    {
        if (UnavailableReason is { } reason)
            throw new InvalidOperationException(reason);
    }

    /// <summary>At most one byte more than the list may have: then it is refused without its signature.</summary>
    private async Task<byte[]> ReadListAsync(CancellationToken cancellationToken)
    {
        using var limit = new CancellationTokenSource(ListTimeout, Clock);
        using var end = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        try
        {
            var file = new byte[SignedReleaseList.MaxBytes + 1];
            var stream = await Source.OpenListAsync(end.Token).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                var length = await stream.ReadAtLeastAsync(file, file.Length, throwOnEndOfStream: false, end.Token).ConfigureAwait(false);
                return file[..length];
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw NoAnswer(ListTimeout);
        }
    }

    /// <summary>Never more bytes than the list says; what is not whole or not the signed package does not stay on the disk.</summary>
    private async Task DownloadToAsync(string target, Release release, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        var isWhole = false;
        try
        {
            using var silence = new CancellationTokenSource(SilenceTimeout, Clock);
            using var end = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, silence.Token);
            try
            {
                await CopyAsync(target, release, progress, silence, end.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw NoAnswer(SilenceTimeout);
            }

            ThrowIfNotSigned(target, release);
            isWhole = true;
        }
        finally
        {
            if (!isWhole)
                TryDelete(target);
        }
    }

    /// <param name="silence">Ends the copy when nothing comes; every piece starts its time again.</param>
    /// <param name="end">The end by <paramref name="silence"/> or because the window closes.</param>
    private async Task CopyAsync(string target, Release release, IProgress<long>? progress, CancellationTokenSource silence, CancellationToken end)
    {
        var from = await Source.OpenPackageAsync(release, end).ConfigureAwait(false);
        await using (from.ConfigureAwait(false))
        {
            var to = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 1, FileOptions.Asynchronous);
            await using (to.ConfigureAwait(false))
            {
                var buffer = new byte[BufferSize];
                long total = 0;
                while (true)
                {
                    silence.CancelAfter(SilenceTimeout);
                    var read = await from.ReadAsync(buffer, end).ConfigureAwait(false);
                    if (read == 0)
                        return;

                    total += read;
                    if (total > release.Package.Size)
                        throw new UntrustedReleaseException(Strings.Update_BadPackage);

                    await to.WriteAsync(buffer.AsMemory(0, read), end).ConfigureAwait(false);
                    progress?.Report(total);
                }
            }
        }
    }

    private static void ThrowIfNotSigned(string path, Release release)
    {
        if (release.Package.Matches(path))
            return;

        TryDelete(path);
        throw new UntrustedReleaseException(Strings.Update_BadPackage);
    }

    /// <summary>The next download deletes or replaces what stays here now.</summary>
    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Another program has it open; the reason of the failure is more important.
        }
    }

    private TimeoutException NoAnswer(TimeSpan limit) =>
        new(TextFormat.Format(Strings.Update_NoAnswer, Source.Name, ServerSyncService.Seconds(limit)));
}

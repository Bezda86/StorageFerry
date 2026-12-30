// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Security.Cryptography;
using System.Text;
using StorageFerry.Core.Updates;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// Finding, downloading and installing a new version (docs/rozbor_m5.md, 5 and 10; CLAUDE.md, rule 14): nothing is
/// downloaded without a valid signature, nothing is installed that is not the signed package, and nothing is looked for
/// where the application cannot be updated. No test waits: the clock moves the limits.
/// </summary>
public sealed class UpdateServiceTests : IDisposable
{
    private static readonly Version Running = new(1, 0, 0);

    private readonly TempWorkspace _ws = new();
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.FromHours(1)));
    private readonly UpdateFixture _updates;

    public UpdateServiceTests() => _updates = new UpdateFixture(_ws, _clock);

    public void Dispose()
    {
        _updates.Dispose();
        _ws.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Task<Release?> FindAsync() => _updates.Build().FindAsync(Running, Token);

    private Task DownloadAsync(Release release) => _updates.Build().DownloadAsync(release, null, Token);

    private static string Seconds(int limit) => TextFormat.Format(Strings.Update_NoAnswer, "GitHub", limit);

    /// <summary>The package comes as the stream of the test gives it.</summary>
    private void AnswerPackage(Func<byte[], Stream> stream) =>
        _updates.Source.Answer = (name, content, _) => Task.FromResult(name == FakeReleases.ListName ? new MemoryStream(content) : stream(content));

    // ------------------------------------------------------------------ Finding a new version

    [Fact]
    public async Task TheHighestNewVersion_IsFound_AndNothingIsDownloaded()
    {
        _updates.Publish("1.0.1");
        var highest = _updates.Publish("1.10.0");
        _updates.Publish("1.9.0");

        Assert.Equal(highest, await FindAsync());

        Assert.Equal([FakeReleases.ListName], _updates.Source.Requests);
        Assert.Empty(_updates.Installer.FilesInFolder);
    }

    [Theory]
    [InlineData("1.0.0")]
    [InlineData("0.9.9")]
    public async Task TheSameOrAnOlderVersion_IsNotFound(string released)
    {
        _updates.Publish(released);

        Assert.Null(await FindAsync());
    }

    [Fact]
    public async Task AListWithoutAValidSignature_IsRefused()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        _updates.Publish("1.0.1", signedBy: other);

        var error = await Assert.ThrowsAsync<UntrustedReleaseException>(FindAsync);

        Assert.Equal(Strings.Update_BadSignature, error.Message);
        Assert.Equal([FakeReleases.ListName], _updates.Source.Requests);
    }

    /// <summary>A server that sends data for ever: one byte over the limit is enough to refuse it.</summary>
    [Fact]
    public async Task AListOverTheLimit_IsNotReadToItsEnd()
    {
        _updates.Publish("1.0.1");
        var endless = new StreamInPieces(new byte[1000], 1000, (_, _) => Task.CompletedTask, endless: true);
        _updates.Source.Answer = (_, _, _) => Task.FromResult<Stream>(endless);

        await Assert.ThrowsAsync<UntrustedReleaseException>(FindAsync);

        Assert.Equal(SignedReleaseList.MaxBytes + 1, endless.BytesRead);
        Assert.True(endless.IsDisposed);
    }

    /// <summary>The limit is for the whole list: for an answer that does not come and for one that comes too slowly.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithoutTheListInTime_ItIsNoAnswer(bool slowly)
    {
        _updates.Publish("1.0.1");
        _updates.Source.Answer = async (_, content, token) =>
        {
            if (!slowly)
                await WaitAsync(TimeSpan.FromSeconds(10), token);
            return new StreamInPieces(content, 50, (_, end) => WaitAsync(TimeSpan.FromSeconds(4), end));
        };

        Assert.Equal(Seconds(10), (await Assert.ThrowsAsync<TimeoutException>(FindAsync)).Message);
    }

    /// <summary>The time passes; whoever waits for it is stopped by the limit like a real connection.</summary>
    private Task WaitAsync(TimeSpan time, CancellationToken token)
    {
        _clock.Advance(time);
        token.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task WithoutAnAnswer_TheReasonIsTheOneOfTheNetwork()
    {
        Assert.Equal("404 (Not Found)", (await Assert.ThrowsAsync<HttpRequestException>(FindAsync)).Message);
    }

    [Fact]
    public async Task TheWindowCloses_TheCheckEnds()
    {
        _updates.Publish("1.0.1");
        using var closing = new CancellationTokenSource();
        _updates.Source.Answer = async (_, _, token) =>
        {
            closing.Cancel();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Stream.Null;
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _updates.Build().FindAsync(Running, closing.Token));
    }

    // ------------------------------------------------------------------ Where the application cannot be updated

    public static TheoryData<string> Obstacles => ["klíče", "nezabaleno", "síť", "bez zápisu"];

    /// <summary>No network, no folder of the packages and no Update.exe: every step refuses to start.</summary>
    [Theory]
    [MemberData(nameof(Obstacles))]
    public async Task WhereItCannotBeUpdated_NothingIsCalled(string obstacle)
    {
        var release = _updates.Publish("1.0.1");
        string reason;
        switch (obstacle)
        {
            case "klíče":
                _updates.PublicKeys = [];
                reason = Strings.Update_NoKeys;
                break;
            case "nezabaleno":
                _updates.Folder = ProgramFolder.NotPackaged;
                reason = Strings.Update_NotPackaged;
                break;
            case "síť":
                _updates.Folder = ProgramFolder.Of(Path.Combine(_updates.Folder.Root!, "current", "StorageFerry.exe"), new FakeDriveLookup().Network(_ws.Root[..1], @"\\NAS\Data"));
                reason = TextFormat.Format(Strings.Update_OnNetwork, _updates.Folder.Root);
                break;
            default:
                _updates.Folder = _updates.Folder.AsNotWritable();
                reason = TextFormat.Format(Strings.Update_NotWritable, _updates.Folder.Root);
                break;
        }

        var service = _updates.Build();
        Assert.Equal(reason, service.UnavailableReason);
        Assert.Equal(reason, (await Assert.ThrowsAsync<InvalidOperationException>(() => service.FindAsync(Running, Token))).Message);
        Assert.Equal(reason, (await Assert.ThrowsAsync<InvalidOperationException>(() => service.DownloadAsync(release, null, Token))).Message);
        Assert.Equal(reason, Assert.Throws<InvalidOperationException>(() => service.Install(release, Token)).Message);

        Assert.Empty(_updates.Source.Requests);
        Assert.Empty(_updates.Installer.FilesInFolder);
        Assert.Empty(_updates.Installer.Started);
    }

    /// <summary>What the application is built with: it looks for new versions and takes none that the author has not signed.</summary>
    [Fact]
    public async Task WithTheKeysOfTheApplication_ItIsAvailable_AndRefusesAnotherSignature()
    {
        _updates.Publish("1.0.1");
        _updates.PublicKeys = ReleaseKeys.All;

        Assert.Null(_updates.Build().UnavailableReason);
        await Assert.ThrowsAsync<UntrustedReleaseException>(FindAsync);
        Assert.Equal([FakeReleases.ListName], _updates.Source.Requests);
    }

    // ------------------------------------------------------------------ Once a day

    /// <summary>The day of the user, not of UTC; a time in the future comes from a clock that was wrong.</summary>
    [Fact]
    public void TheDayOfTheLastCheck_IsTheOneOfTheUser()
    {
        var service = _updates.Build();
        var midnight = _clock.GetLocalNow().Date;

        Assert.True(service.WasToday(Utc(midnight)));
        Assert.True(service.WasToday(Utc(midnight.AddHours(12))));
        Assert.False(service.WasToday(Utc(midnight.AddSeconds(-1))));
        Assert.False(service.WasToday(Utc(midnight.AddDays(1))));
        Assert.False(service.WasToday(Utc(midnight.AddYears(1))));
        Assert.False(service.WasToday(null));

        static DateTime Utc(DateTime local) => TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), TimeZoneInfo.Local);
    }

    // ------------------------------------------------------------------ The download

    [Fact]
    public async Task TheSignedPackage_IsDownloaded()
    {
        var release = _updates.Publish("1.0.1", "obsah nové verze");
        AnswerPackage(content => new StreamInPieces(content, 5, (_, _) => Task.CompletedTask));
        var progress = new RecordedProgress();

        await _updates.Build().DownloadAsync(release, progress, Token);

        Assert.Equal([release.Package.FileName], _updates.Installer.FilesInFolder);
        Assert.Equal("obsah nové verze", File.ReadAllText(_updates.Installer.PathOf(release.Package)));
        Assert.Equal([5, 10, 15, release.Package.Size], progress.Values);
        Assert.Empty(_updates.Installer.Started);
    }

    /// <summary>The same size and another content, a shorter and a longer file: refused, and nothing of it stays.</summary>
    [Theory]
    [InlineData("OBSAH")]
    [InlineData("obsa")]
    [InlineData("")]
    [InlineData("obsah a ještě něco")]
    public async Task AnotherPackage_IsRefusedAndDeleted(string sent)
    {
        var release = _updates.Publish("1.0.1", "obsah");
        _updates.Source.Packages[release.Package.FileName] = Encoding.UTF8.GetBytes(sent);

        var error = await Assert.ThrowsAsync<UntrustedReleaseException>(() => DownloadAsync(release));

        Assert.Equal(Strings.Update_BadPackage, error.Message);
        Assert.Empty(_updates.Installer.FilesInFolder);
    }

    /// <summary>A file without an end does not fill the disk: the download stops with the first byte over the signed size.</summary>
    [Fact]
    public async Task APackageWithoutAnEnd_IsNotDownloadedOverItsSize()
    {
        var release = _updates.Publish("1.0.1", new string('a', 1000));
        StreamInPieces? endless = null;
        AnswerPackage(content => endless = new StreamInPieces(content, 100, (_, _) => Task.CompletedTask, endless: true));

        await Assert.ThrowsAsync<UntrustedReleaseException>(() => DownloadAsync(release));

        Assert.Equal(1100, endless!.BytesRead);
        Assert.True(endless.IsDisposed);
        Assert.Empty(_updates.Installer.FilesInFolder);
    }

    /// <summary>A package from before – perhaps somebody else put it there – is used only when it is the signed one.</summary>
    [Theory]
    [InlineData("obsah", 0)]
    [InlineData("OBSAH", 1)]
    [InlineData("obsah a ještě něco", 1)]
    public async Task APackageThatIsAlreadyThere_IsCheckedToo(string there, int downloads)
    {
        var release = _updates.Publish("1.0.1", "obsah");
        File.WriteAllText(_updates.Installer.PathOf(release.Package), there);

        await DownloadAsync(release);

        Assert.Equal(downloads, _updates.Source.Requests.Count);
        Assert.Equal("obsah", File.ReadAllText(_updates.Installer.PathOf(release.Package)));
    }

    [Fact]
    public async Task TheConnectionIsLost_NothingStays()
    {
        var release = _updates.Publish("1.0.1", "obsah nové verze");
        AnswerPackage(content => new StreamInPieces(content, 5, (piece, _) => piece < 2 ? Task.CompletedTask : throw new IOException("spojení skončilo")));

        Assert.Equal("spojení skončilo", (await Assert.ThrowsAsync<IOException>(() => DownloadAsync(release))).Message);

        Assert.Empty(_updates.Installer.FilesInFolder);
    }

    /// <summary>The limit is for each piece, not for the whole package: a slow connection is no reason to end.</summary>
    [Theory]
    [InlineData(29, true)]
    [InlineData(30, false)]
    public async Task OnlySilence_EndsTheDownload(int secondsBeforeEachPiece, bool downloaded)
    {
        var release = _updates.Publish("1.0.1", "obsah nové verze");
        AnswerPackage(content => new StreamInPieces(content, 5, (_, end) => WaitAsync(TimeSpan.FromSeconds(secondsBeforeEachPiece), end)));

        if (downloaded)
        {
            await DownloadAsync(release);
            Assert.Equal([release.Package.FileName], _updates.Installer.FilesInFolder);
            return;
        }

        Assert.Equal(Seconds(30), (await Assert.ThrowsAsync<TimeoutException>(() => DownloadAsync(release))).Message);
        Assert.Empty(_updates.Installer.FilesInFolder);
    }

    [Fact]
    public async Task TheWindowCloses_TheDownloadEnds()
    {
        var release = _updates.Publish("1.0.1", "obsah nové verze");
        using var closing = new CancellationTokenSource();
        AnswerPackage(content => new StreamInPieces(content, 5, (piece, _) =>
        {
            if (piece == 2)
                closing.Cancel();
            return Task.CompletedTask;
        }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _updates.Build().DownloadAsync(release, null, closing.Token));

        Assert.Empty(_updates.Installer.FilesInFolder);
    }

    // ------------------------------------------------------------------ The installation

    [Fact]
    public async Task TheDownloadedPackage_IsInstalled()
    {
        var release = _updates.Publish("1.0.1", "obsah");
        await DownloadAsync(release);

        _updates.Build().Install(release, Token);

        Assert.Equal([(new Version(1, 0, 1), "obsah")], _updates.Installer.Started);
    }

    /// <summary>Between the download and the installation another program replaced or deleted the package.</summary>
    [Theory]
    [InlineData("OBSAH")]
    [InlineData(null)]
    public async Task APackageChangedAfterTheDownload_IsNotInstalled(string? changed)
    {
        var release = _updates.Publish("1.0.1", "obsah");
        await DownloadAsync(release);
        var path = _updates.Installer.PathOf(release.Package);
        File.Delete(path);
        if (changed is not null)
            File.WriteAllText(path, changed);

        var error = Assert.Throws<UntrustedReleaseException>(() => _updates.Build().Install(release, Token));

        Assert.Equal(Strings.Update_BadPackage, error.Message);
        Assert.Empty(_updates.Installer.Started);
        Assert.Empty(_updates.Installer.FilesInFolder);
    }

    [Fact]
    public async Task TheWindowCloses_NothingIsInstalled()
    {
        var release = _updates.Publish("1.0.1");
        await DownloadAsync(release);

        Assert.Throws<OperationCanceledException>(() => _updates.Build().Install(release, new CancellationToken(canceled: true)));

        Assert.Empty(_updates.Installer.Started);
    }

    private sealed class RecordedProgress : IProgress<long>
    {
        public List<long> Values { get; } = [];

        public void Report(long value) => Values.Add(value);
    }
}

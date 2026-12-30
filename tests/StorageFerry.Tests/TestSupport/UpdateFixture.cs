// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using StorageFerry.Core.Updates;

namespace StorageFerry.Tests.TestSupport;

/// <summary>
/// Updates without the internet and without Velopack: the releases are in the memory, signed by a key of the test, and the
/// program is "installed" in the temporary folder (CLAUDE.md, rule 8). The limits go by the clock of the test.
/// </summary>
internal sealed class UpdateFixture : IDisposable
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly Dictionary<string, JsonObject> _entries = [];

    public UpdateFixture(TempWorkspace ws, TimeProvider clock)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The paths are those of Windows.");

        Clock = clock;
        var root = Path.Combine(ws.Root, "program");
        var program = Path.Combine(root, "current", "StorageFerry.exe");
        foreach (var file in new[] { program, Path.Combine(root, "current", "sq.version"), Path.Combine(root, "Update.exe") })
            TempWorkspace.WriteFile(file, Path.GetFileName(file));
        Folder = ProgramFolder.Of(program, new FakeDriveLookup());
        Assert.True(Folder.CanBeUpdated);

        Installer = new FakeInstaller(Path.Combine(root, "packages"));
        PublicKeys = [PublicPart(_key)];
    }

    public TimeProvider Clock { get; }

    public FakeReleases Source { get; } = new();

    public FakeInstaller Installer { get; }

    /// <summary>Where the application runs from; default: a folder where it can be updated.</summary>
    public ProgramFolder Folder { get; set; }

    public IReadOnlyList<string> PublicKeys { get; set; }

    public void Dispose() => _key.Dispose();

    public static string PublicPart(ECDsa key) => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());

    public UpdateService Build() => new()
    {
        Folder = Folder,
        PublicKeys = PublicKeys,
        PackageId = "StorageFerry",
        Source = Source,
        Installer = Installer,
        Clock = Clock,
        NewsSince = (last, running) => [new(running, [$"od {last}"])],
    };

    /// <summary>The version is on "GitHub", in the list signed by the key of the test.</summary>
    /// <param name="content">What is in the package.</param>
    public Release Publish(string version, string content = "nová verze", ECDsa? signedBy = null)
    {
        var package = Encoding.UTF8.GetBytes(content);
        var release = new Release(Version.Parse(version), new ReleaseFile($"StorageFerry-{version}-full.nupkg", package.Length, Convert.ToHexString(SHA256.HashData(package))));
        _entries[version] = new JsonObject
        {
            ["PackageId"] = "StorageFerry",
            ["Version"] = version,
            ["Type"] = "Full",
            ["FileName"] = release.Package.FileName,
            ["SHA256"] = release.Package.Sha256,
            ["Size"] = release.Package.Size,
        };
        Source.Packages[release.Package.FileName] = package;
        Sign(signedBy ?? _key);
        return release;
    }

    /// <summary>The version is taken back: it is not in the list any more.</summary>
    public void Withdraw(string version)
    {
        _entries.Remove(version);
        Sign(_key);
    }

    private void Sign(ECDsa key)
    {
        var list = Encoding.UTF8.GetBytes(new JsonObject { ["Assets"] = new JsonArray([.. _entries.Values.Select(entry => entry.DeepClone())]) }.ToJsonString());
        Source.List = SignedReleaseList.Write(list, key.SignData(list, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }
}

/// <summary>GitHub in the memory; without the list or the package it answers that it is not there.</summary>
internal sealed class FakeReleases : IReleaseSource
{
    public const string ListName = "seznam";

    public string Name => "GitHub";

    public byte[]? List { get; set; }

    public ConcurrentDictionary<string, byte[]> Packages { get; } = new();

    /// <summary>What was asked for, in order: <see cref="ListName"/> or the name of the package.</summary>
    public ConcurrentQueue<string> Requests { get; } = new();

    /// <summary>How the content of a file comes; default: all at once.</summary>
    public Func<string, byte[], CancellationToken, Task<Stream>> Answer { get; set; } = (_, content, _) => Task.FromResult<Stream>(new MemoryStream(content, writable: false));

    public Task<Stream> OpenListAsync(CancellationToken cancellationToken) => OpenAsync(ListName, List, cancellationToken);

    public Task<Stream> OpenPackageAsync(Release release, CancellationToken cancellationToken) =>
        OpenAsync(release.Package.FileName, Packages.GetValueOrDefault(release.Package.FileName), cancellationToken);

    private Task<Stream> OpenAsync(string name, byte[]? content, CancellationToken cancellationToken)
    {
        Requests.Enqueue(name);
        return content is null ? Task.FromException<Stream>(new HttpRequestException("404 (Not Found)")) : Answer(name, content, cancellationToken);
    }
}

/// <summary>
/// A stream that gives its content in pieces and does what the test wants before each of them – the clock moves, the
/// connection ends, or nothing comes any more.
/// </summary>
/// <param name="content">Read again and again when <paramref name="endless"/>.</param>
/// <param name="beforePiece">Gets the number of the piece from 0; the piece after the last one is the end of the stream.</param>
internal sealed class StreamInPieces(byte[] content, int pieceLength, Func<int, CancellationToken, Task> beforePiece, bool endless = false) : Stream
{
    /// <summary>Whoever reads an endless stream over this has no limit; the test must not fill the disk.</summary>
    private const int FarOverEveryLimit = 10_000_000;

    private int _piece;

    /// <summary>Bytes that were read.</summary>
    public long BytesRead { get; private set; }

    public bool IsDisposed { get; private set; }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position { get => BytesRead; set => throw new NotSupportedException(); }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await beforePiece(_piece++, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (BytesRead > FarOverEveryLimit)
            throw new InvalidOperationException("Nobody stopped reading.");
        var from = (int)(endless ? BytesRead % content.Length : BytesRead);
        var length = Math.Min(Math.Min(pieceLength, buffer.Length), content.Length - from);
        content.AsMemory(from, length).CopyTo(buffer);
        BytesRead += length;
        return length;
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override void Flush() => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        IsDisposed = true;
        base.Dispose(disposing);
    }
}

/// <summary>
/// An installer that behaves like Velopack 1.2.161: a package that is already in its folder is taken without a check, a new
/// one is downloaded to a .partial file and renamed. Instead of Update.exe it only records what would be installed.
/// </summary>
internal sealed class FakeInstaller(string packagesFolder) : IUpdateInstaller
{
    public string PackagesFolder { get; } = Directory.CreateDirectory(packagesFolder).FullName;

    public string LogPath => @"C:\Test\velopack.log";

    /// <summary>What happens when Update.exe should start, e.g. an error; default: nothing.</summary>
    public Action OnStart { get; set; } = () => { };

    /// <summary>The version and the content of each package that would be installed.</summary>
    public List<(Version Version, string Content)> Started { get; } = [];

    public IEnumerable<string?> FilesInFolder => Directory.GetFiles(PackagesFolder).Select(Path.GetFileName);

    public string PathOf(ReleaseFile package) => Path.Combine(PackagesFolder, package.FileName);

    public async Task PrepareAsync(Release release, Func<string, Task> download, CancellationToken cancellationToken)
    {
        var path = PathOf(release.Package);
        if (File.Exists(path))
            return;

        await download(path + ".partial");
        File.Move(path + ".partial", path);
    }

    public void Start(Release release)
    {
        OnStart();
        Started.Add((release.Version, File.ReadAllText(PathOf(release.Package))));
    }
}

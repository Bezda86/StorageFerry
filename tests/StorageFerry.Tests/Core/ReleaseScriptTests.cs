// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using StorageFerry.Core.Services;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The release script (tools/vydani.ps1; docs/rozbor_m5.md, 8.1 and 10) over a stand-in of the repository in a temporary
/// folder: what it refuses before it builds anything, and what it finds in a published program. Nothing is built,
/// downloaded or uploaded here. PowerShell loses accents in its output, so the tests look for words without them.
/// </summary>
public sealed class ReleaseScriptTests : IDisposable
{
    private const string MainKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE/hlavni+/=";
    private const string BackupKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE/zalozni+/=";

    private static readonly string[] Licenses =
        ["LICENSE", "NOTICE.txt", @"licenses\Velopack.txt", @"licenses\dotnet.txt", @"licenses\dotnet-third-party-notices.txt", @"licenses\dotnet-library-license.txt"];

    private readonly TempWorkspace _ws = new();
    private readonly string _repository;
    private readonly string _target;
    private readonly string _tools;

    public ReleaseScriptTests()
    {
        _repository = Path.Combine(_ws.Root, "repo");
        _target = Path.Combine(_ws.Root, "vysledek");
        _tools = Path.Combine(_ws.Root, "nastroje");
        foreach (var file in new[]
        {
            "tools/vydani.ps1", ".config/dotnet-tools.json", "src/StorageFerry.Core/Updates/ReleaseKeys.cs", "src/StorageFerry.Core/Updates/ReleaseAddress.cs",
            "src/StorageFerry.Localization/Strings.resx", "src/StorageFerry.Localization/Strings.de.resx", "src/StorageFerry.Localization/Strings.cs.resx",
        })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_repository, file))!);
            File.Copy(Path.Combine(Repository.Root, file), Path.Combine(_repository, file));
        }
        File.WriteAllText(Path.Combine(_repository, "CHANGELOG.md"), "# Historie\n\n## 7.8.90 – jiná verze\n");
        SetVersion("7.8.9");
        SetKeys(MainKey, BackupKey);
        Run("git", ["init", "--quiet", _repository]);
    }

    public void Dispose() => _ws.Dispose();

    /// <summary>Decision of the user: until both keys of the author are in the code, a real release is refused. The same key twice is no backup.</summary>
    [Theory]
    [InlineData("", "")]
    [InlineData(MainKey, "")]
    [InlineData("", BackupKey)]
    [InlineData(MainKey, MainKey)]
    public void WithoutBothKeys_ARealReleaseIsRefused(string main, string backup)
    {
        SetKeys(main, backup);

        var (exitCode, output) = RunScript("-Slozka", _target, "-Klic", KeyFile());

        Assert.Equal(1, exitCode);
        Assert.Contains("ReleaseKeys.cs", output, StringComparison.Ordinal);
        AssertNothingHappened();
    }

    /// <summary>With the keys the script names everything else that is missing at once, and still starts nothing.</summary>
    [Fact]
    public void EverythingThatIsMissing_IsNamedBeforeTheBuild()
    {
        var (exitCode, output) = RunScript("-Slozka", _target, "-Klic", Path.Combine(_ws.Root, "neni.pem"));

        Assert.Equal(1, exitCode);
        Assert.DoesNotContain("ReleaseKeys.cs", output, StringComparison.Ordinal);
        foreach (var missing in new[] { "neni.pem", "v7.8.9", "https://github.com/Bezda86/StorageFerry", "CHANGELOG.md", "Strings.resx", "Strings.de.resx", "Strings.cs.resx" })
            Assert.Contains(missing, output, StringComparison.Ordinal);
        AssertNothingHappened();
    }

    /// <summary>The result never lands among other files, in the repository or in the data of the application.</summary>
    [Theory]
    [InlineData("repo/vydani")]
    [InlineData("plna")]
    [InlineData("appdata/StorageFerry/vydani")]
    [InlineData("appdata/StorageFerryTest")]
    [InlineData(null)]
    public void TheResult_GoesOnlyToANewFolderOfItsOwn(string? folder)
    {
        TempWorkspace.WriteFile(Path.Combine(_ws.Root, "plna", "Román A1.txt"), "cizí");
        var before = Entries();

        var (exitCode, output) = RunScript("-Zkouska", "-Slozka", folder is null ? "vydani" : Path.Combine(_ws.Root, folder.Replace('/', '\\')));

        Assert.Equal(1, exitCode);
        Assert.Contains(folder is null ? "vydani" : Path.GetFileName(folder), output, StringComparison.Ordinal);
        Assert.Equal(before, Entries());
        Assert.False(File.Exists(Calls));
    }

    /// <summary>NuGet has no locked hash for a tool, so the script has its own: another vpk never runs.</summary>
    [Fact]
    public void AnotherVpkThanTheKnownOne_StopsTheScriptBeforeItRuns()
    {
        var packages = Path.Combine(_ws.Root, "balicky");
        var version = Regex.Match(File.ReadAllText(Path.Combine(_repository, ".config", "dotnet-tools.json")), "\"version\": \"([0-9.]+)\"").Groups[1].Value;
        TempWorkspace.WriteFile(Path.Combine(packages, "vpk", version, $"vpk.{version}.nupkg"), "podvržený nástroj");

        var (exitCode, output) = RunScript("-Zkouska", "-Slozka", _target);

        Assert.Equal(1, exitCode);
        Assert.Contains($"vpk {version}", output, StringComparison.Ordinal);
        var calls = File.ReadAllLines(Calls);
        Assert.Equal(["restore StorageFerry.slnx --locked-mode", "tool restore", "nuget locals global-packages --list"], calls.Select(call => call.Split(" --artifacts-path")[0]));
    }

    [Fact]
    public void AProgramWithEverything_PassesTheCheck()
    {
        var (exitCode, output) = RunScript("-JenKontrola", "-Slozka", CreateProgram());

        Assert.True(exitCode == 0, output);
        Assert.False(File.Exists(Calls));
    }

    /// <summary>A missing license, a path from the computer of the author or anything of the trial stops the release.</summary>
    [Fact]
    public void WhatDoesNotBelongInARelease_IsFoundInTheProgram()
    {
        var program = CreateProgram();
        File.Delete(Path.Combine(program, "NOTICE.txt"));
        File.WriteAllText(Path.Combine(program, "licenses", "dotnet.txt"), string.Empty);
        File.WriteAllText(Path.Combine(program, "StorageFerry.Core.pdb"), "ladicí informace");
        Append(program, "StorageFerry.exe", Encoding.UTF8, Path.Combine(_repository, @"src\StorageFerry.App\obj\StorageFerry.pdb"));
        Append(program, "StorageFerry.dll", Encoding.Unicode, UserProfile.Replace('\\', '/').ToUpperInvariant() + "/klice");
        Append(program, "StorageFerry.ViewModels.dll", Encoding.Unicode, "StorageFerryTest");
        Append(program, "StorageFerry.Localization.dll", Encoding.UTF8, "TrialKeyMain");

        var (exitCode, output) = RunScript("-JenKontrola", "-Slozka", program);

        Assert.Equal(1, exitCode);
        AssertProblems(
            output,
            "NOTICE.txt", @"licenses\dotnet.txt", "StorageFerry.Core.pdb", $"StorageFerry.exe * {_repository}", "StorageFerry.dll * " + UserProfile.Replace('\\', '/'),
            "StorageFerry.ViewModels.dll * StorageFerryTest", "StorageFerry.Localization.dll * TrialKey");
    }

    /// <summary>Another commit, another version and a key that is not in the program.</summary>
    [Fact]
    public void AProgramFromAnotherSource_IsRefused()
    {
        var program = CreateProgram();
        SetVersion("7.8.9");
        SetKeys(MainKey, "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE/jiny+/=");

        var (exitCode, output) = RunScript("-JenKontrola", "-Slozka", program);

        Assert.Equal(1, exitCode);
        AssertProblems(output, "StorageFerry.exe * 7.8.9+", "V programu nejsou");
    }

    /// <summary>
    /// The order in the source code: a real release starts with the obstacles, only a checked program is packed, and only
    /// the answer of the user uploads it – as a draft, which the author publishes in the browser.
    /// </summary>
    [Fact]
    public void ARelease_IsCheckedBeforeItIsPackedAndUploadedOnlyAfterTheQuestion()
    {
        var source = File.ReadAllText(Path.Combine(Repository.Root, "tools", "vydani.ps1"));
        var release = Function("New-Release");
        var steps = new[]
        {
            "Get-Obstacles", "throw", "Get-TargetFolder", "Restore-Packages", "Invoke-Tests", "Publish-Program", "Assert-Program", "New-Packages", "Invoke-Signer @('podepis'",
            "Read-Host", "return", "Invoke-Program gh",
        };
        var positions = steps.Select(step => release.IndexOf(step, StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(-1, positions);
        Assert.Equal(positions.Order(), positions);
        Assert.Contains("'release', 'create', \"v$version\", '--repo', (Get-Repository), '--draft'", release, StringComparison.Ordinal);

        // gh only creates the draft and reads whether the repository is public; the trial does not know it at all.
        Assert.Equal(["gh api \"repos/$repository\" --jq .visibility", "gh (@('release', 'create'"], Regex.Matches(source, @"(?<=(?:& |Invoke-Program ))gh .*?(?= \}|, ""v)").Select(match => match.Value));
        Assert.DoesNotMatch(@"\bgh\b", Function("New-Trial"));

        // Nothing that was built is started.
        Assert.DoesNotContain("Start-Process", source, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(@"& .*(Setup|StorageFerry\.exe)", source);

        string Function(string name) => Regex.Match(source, $@"function {name}\b.*?\n\}}", RegexOptions.Singleline).Value;
    }

    // ---------------------------------------------------------------- The stand-in

    /// <summary>Home folder of the user as the script sees it.</summary>
    private string UserProfile => Path.Combine(_ws.Root, "profil");

    /// <summary>What the script called the dotnet command with.</summary>
    private string Calls => Path.Combine(_tools, "volani.txt");

    private string KeyFile()
    {
        var file = Path.Combine(_ws.Root, "klic.pem");
        TempWorkspace.WriteFile(file, "není klíč");
        return file;
    }

    private void SetVersion(string version) =>
        File.WriteAllText(Path.Combine(_repository, "Directory.Build.props"), $"<Project><PropertyGroup><Version>{version}</Version></PropertyGroup></Project>");

    private void SetKeys(string main, string backup)
    {
        var file = Path.Combine(_repository, "src", "StorageFerry.Core", "Updates", "ReleaseKeys.cs");
        var source = File.ReadAllText(file);
        source = Regex.Replace(source, "(?<=const string Main = \")[^\"]*", main);
        source = Regex.Replace(source, "(?<=const string Backup = \")[^\"]*", backup);
        File.WriteAllText(file, source);
        Assert.Contains($"const string Main = \"{main}\";", source, StringComparison.Ordinal);
        Assert.Contains($"const string Backup = \"{backup}\";", source, StringComparison.Ordinal);
    }

    /// <summary>
    /// A folder like the published program. StorageFerry.exe is a library of the application, because it has to carry a version
    /// with a commit; the repository then stands on that commit.
    /// </summary>
    private string CreateProgram()
    {
        var program = Path.Combine(_ws.Root, "program");
        foreach (var license in Licenses)
            TempWorkspace.WriteFile(Path.Combine(program, license), "licence");
        foreach (var library in new[] { "StorageFerry.dll", "StorageFerry.ViewModels.dll", "StorageFerry.Localization.dll" })
            TempWorkspace.WriteFile(Path.Combine(program, library), "MZ");
        var exe = Path.Combine(program, "StorageFerry.exe");
        File.Copy(typeof(FileOps).Assembly.Location, exe);
        Append(program, "StorageFerry.dll", Encoding.Unicode, MainKey + "|" + BackupKey);

        var version = FileVersionInfo.GetVersionInfo(exe).ProductVersion!.Split('+');
        Assert.SkipUnless(version.Length == 2, "The build has no commit, it does not come from a repository.");
        SetVersion(version[0]);
        File.WriteAllText(Path.Combine(_repository, ".git", "HEAD"), version[1] + "\n");
        return program;
    }

    private static void Append(string program, string file, Encoding encoding, string text)
    {
        using var stream = new FileStream(Path.Combine(program, file), FileMode.Append);
        stream.Write(encoding.GetBytes("\0" + text + "\0"));
    }

    private (int ExitCode, string Output) RunScript(params string[] arguments)
    {
        // The dotnet command only writes down what it was called with.
        Directory.CreateDirectory(_tools);
        File.WriteAllText(
            Path.Combine(_tools, "dotnet.cmd"),
            $"@echo off\r\necho %*>>\"{Calls}\"\r\nif \"%1\"==\"nuget\" echo global-packages: {Path.Combine(_ws.Root, "balicky")}\\\r\nexit /b 0\r\n");
        return Run("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(_repository, "tools", "vydani.ps1"), .. arguments]);
    }

    private (int ExitCode, string Output) Run(string program, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = _ws.Root,
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        start.Environment["PATH"] = _tools + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        start.Environment["APPDATA"] = _ws.AppData;
        start.Environment["USERPROFILE"] = UserProfile;

        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var errors = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        var output = process.StandardOutput.ReadToEnd() + errors.GetAwaiter().GetResult();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    /// <summary>Neither the folder for the result nor a build appeared and no tool was called.</summary>
    private void AssertNothingHappened()
    {
        Assert.False(Directory.Exists(_target));
        Assert.False(Directory.Exists(Path.Combine(_repository, "publish")));
        Assert.False(File.Exists(Calls));
    }

    private List<string> Entries() =>
        Directory.EnumerateFileSystemEntries(_ws.Root, "*", SearchOption.AllDirectories)
            .Where(entry => !entry.StartsWith(_tools, StringComparison.Ordinal) && !entry.StartsWith(UserProfile, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>Exactly these problems, one line each; * stands for any text (words with accents).</summary>
    private static void AssertProblems(string output, params string[] expected)
    {
        var problems = output.Split('\n').Where(line => line.StartsWith("  ", StringComparison.Ordinal)).Select(line => line.Trim()).ToList();
        foreach (var problem in expected)
            Assert.Single(problems, line => Regex.IsMatch(line, Regex.Escape(problem).Replace(@"\*", ".*", StringComparison.Ordinal), RegexOptions.IgnoreCase));
        Assert.Equal(expected.Length, problems.Count);
    }
}

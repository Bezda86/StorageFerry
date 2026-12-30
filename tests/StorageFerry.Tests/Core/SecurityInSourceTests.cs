// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using StorageFerry.Core;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// The fixes of docs/bezpecnost.md in the source code: the tests do not reference the WPF project, so what is fixed there
/// is read from its source.
/// </summary>
public sealed class SecurityInSourceTests
{
    /// <summary>
    /// Finding 1: Windows looks for a program given only by its name first in the folder of the application and in the
    /// current folder. So every program is started by its full path – Explorer from the folder of Windows and StorageFerry
    /// itself after a change of the language – and never through the shell, which looks for it elsewhere too.
    /// </summary>
    [Fact]
    public void Programs_AreStartedOnlyByTheirFullPath()
    {
        var sources = Repository.CSharpSources();
        var starts = sources
            .SelectMany(file => file.Source.Split('\n')
                .Select(line => line.Trim())
                .Where(line => line.Contains("Process.Start(", StringComparison.Ordinal) || line.Contains("ProcessStartInfo", StringComparison.Ordinal))
                .Select(line => $"{file.Relative}: {line}"));

        Assert.Equal(
            new[]
            {
                "StorageFerry.App/App.xaml.cs: var start = new ProcessStartInfo(processPath) { UseShellExecute = false };",
                "StorageFerry.App/App.xaml.cs: Process.Start(start)?.Dispose();",
                "StorageFerry.App/Services/WpfServices.cs: Process.Start(new ProcessStartInfo(ExplorerPath, arguments) { UseShellExecute = false, WorkingDirectory = WindowsFolder })?.Dispose();",
            },
            starts);
        Assert.Contains("var processPath = Environment.ProcessPath ?? throw ", SourceOf("StorageFerry.App/App.xaml.cs"), StringComparison.Ordinal);
        foreach (var path in new[]
        {
            "private static readonly string WindowsFolder = Environment.GetFolderPath(Environment.SpecialFolder.Windows);",
            """private static readonly string ExplorerPath = Path.Combine(WindowsFolder, "explorer.exe");""",
        })
        {
            Assert.Contains(path, SourceOf("StorageFerry.App/Services/WpfServices.cs"), StringComparison.Ordinal);
        }

        foreach (var other in new[] { "new Process(", "new Process {", ".StartInfo", "ShellExecuteEx", "ShellExecuteW", "CreateProcess", "WinExec" })
            Assert.DoesNotContain(sources, file => file.Source.Contains(other, StringComparison.Ordinal));

        string SourceOf(string relative) => sources.Single(file => file.Relative == relative).Source;
    }

    /// <summary>
    /// Explorer gets only a folder, a file to select, or the page of the source code (docs/rozbor_m5.md, 6.5). That address
    /// is fixed: nobody can ask for another page, and the application has no other address than the two of ReleaseAddress
    /// (the one in DocumentInfoReader is only the name of an XML namespace). A link in a window has only its command,
    /// because WPF would open an address by itself.
    /// </summary>
    [Fact]
    public void Explorer_OpensNoOtherPageThanTheSourceCode()
    {
        var sources = Repository.CSharpSources();
        var explorer = sources.SelectMany(file => file.Source.Split('\n')
            .Where(line => line.Contains("StartExplorer(", StringComparison.Ordinal))
            .Select(line => $"{file.Relative}: {line.Trim()}"));
        Assert.Equal(
            new[]
            {
                """StorageFerry.App/Services/WpfServices.cs: public void OpenFolder(string folderPath) => StartExplorer($"\"{folderPath}\"");""",
                """StorageFerry.App/Services/WpfServices.cs: public void SelectFile(string filePath) => StartExplorer($"/select,\"{filePath}\"");""",
                """StorageFerry.App/Services/WpfServices.cs: public void OpenSourceCode() => StartExplorer($"\"{ReleaseAddress.SourceCode}\"");""",
                "StorageFerry.App/Services/WpfServices.cs: private static void StartExplorer(string arguments)",
            },
            explorer);

        var addresses = sources.SelectMany(file => Regex.Matches(file.Source, "[a-z]+://[^\\s\"<]+").Select(match => $"{file.Relative}: {match.Value}"));
        Assert.Equal(
            new[]
            {
                "StorageFerry.Core/Services/DocumentInfoReader.cs: http://purl.org/dc/elements/1.1/",
                "StorageFerry.Core/Updates/ReleaseAddress.cs: https://github.com/Bezda86/StorageFerry",
                "StorageFerry.Core/Updates/ReleaseAddress.cs: https://github.com/Bezda86/StorageFerry/releases/",
            },
            addresses);

        Assert.All(Repository.XamlFiles(), file => Assert.DoesNotContain("NavigateUri", File.ReadAllText(file), StringComparison.Ordinal));
    }

    /// <summary>
    /// Finding 10: an error nobody expected is in log.txt with its type and call stack before the window shows its message,
    /// and also when it ends the application from another thread. An action for the thread of the window goes there so that
    /// its error comes to the same place: InvokeAsync would keep it in a task nobody looks at.
    /// </summary>
    [Fact]
    public void UnexpectedErrors_AreInTheLogFile()
    {
        var sources = Repository.CSharpSources();
        var app = SourceOf("StorageFerry.App/App.xaml.cs");

        Assert.Equal(["StorageFerry.Core/Services/AppLog.cs"], sources.Where(file => file.Source.Contains("Strings.Log_UnexpectedError", StringComparison.Ordinal)).Select(file => file.Relative));
        Assert.Equal(["StorageFerry.ViewModels/Infrastructure/UnexpectedErrors.cs"], sources.Where(file => file.Source.Contains("Strings.App_UnexpectedError", StringComparison.Ordinal)).Select(file => file.Relative));
        Assert.Contains("DispatcherUnhandledException += OnDispatcherUnhandledException;", app, StringComparison.Ordinal);
        Assert.Contains("AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;", app, StringComparison.Ordinal);

        // The class writes the error to the file first and shows only one message box at a time (UnexpectedErrorsTests).
        var onWindowThread = BodyOf(app, "void OnDispatcherUnhandledException(");
        Assert.Contains("_unexpectedErrors.Report(_log, e.Exception);", onWindowThread, StringComparison.Ordinal);
        Assert.DoesNotContain("ShowMessage(", onWindowThread, StringComparison.Ordinal);
        Assert.Contains("_log?.Unexpected(error, inWindow: false);", BodyOf(app, "void OnUnhandledException("), StringComparison.Ordinal);

        Assert.Contains("public void Post(Action action) => dispatcher.BeginInvoke(action);", SourceOf("StorageFerry.App/Services/WpfServices.cs"), StringComparison.Ordinal);
        Assert.DoesNotContain(sources, file => file.Source.Contains(".InvokeAsync(", StringComparison.Ordinal));

        string SourceOf(string relative) => sources.Single(file => file.Relative == relative).Source;

        // From the name of the method to the brace that closes it at the level of the class.
        static string BodyOf(string source, string method)
        {
            var start = source.IndexOf(method, StringComparison.Ordinal);
            Assert.True(start >= 0, method);
            return source[start..source.IndexOf("\n    }", start, StringComparison.Ordinal)];
        }
    }

    /// <summary>
    /// Finding 7: .NET looks for a library first next to the application, so somebody could put an own mpr.dll there. Both
    /// projects that call Windows take its libraries only from System32; no call has another way and none is loaded by hand.
    /// </summary>
    [Fact]
    public void LibrariesOfWindows_AreLoadedOnlyFromSystem32()
    {
        var sources = Repository.CSharpSources();
        var calling = sources
            .Where(file => file.Source.Contains("[DllImport(", StringComparison.Ordinal) || file.Source.Contains("[LibraryImport(", StringComparison.Ordinal))
            .Select(file => file.Relative.Split('/')[0])
            .Distinct();
        var search = sources
            .SelectMany(file => file.Source.Split('\n')
                .Where(line => line.Contains("DllImportSearchPath", StringComparison.Ordinal))
                .Select(line => $"{file.Relative}: {line.Trim()}"));

        Assert.Equal(["StorageFerry.App", "StorageFerry.Core"], calling);
        Assert.Equal(
            new[]
            {
                "StorageFerry.App/AssemblyInfo.cs: [assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]",
                "StorageFerry.Core/AssemblyInfo.cs: [assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]",
            },
            search);
        Assert.Equal(DllImportSearchPath.System32, typeof(AppVersion).Assembly.GetCustomAttribute<DefaultDllImportSearchPathsAttribute>()?.Paths);

        foreach (var other in new[] { "NativeLibrary", "LoadLibrary", "Assembly.Load" })
            Assert.DoesNotContain(sources, file => file.Source.Contains(other, StringComparison.Ordinal));
    }

    /// <summary>
    /// The only external package of the application is Velopack, only in the WPF project and exactly the version of the
    /// tool that packs the release (docs/rozbor_m5.md, 10; CLAUDE.md, Knihovny). Its hash is in the file of the lock.
    /// </summary>
    [Fact]
    public void Velopack_IsTheOnlyPackageAndOnlyInTheApplication()
    {
        var references = Directory.GetFiles(Path.Combine(Repository.Root, "src"), "*.csproj", SearchOption.AllDirectories)
            .SelectMany(project => XDocument.Load(project).Descendants("PackageReference").Select(reference => $"{Path.GetFileName(project)}: {reference.Attribute("Include")?.Value}"));
        Assert.Equal(["StorageFerry.App.csproj: Velopack"], references);

        var version = XDocument.Load(Path.Combine(Repository.Root, "Directory.Packages.props")).Descendants("PackageVersion")
            .Single(package => package.Attribute("Include")?.Value == "Velopack").Attribute("Version")!.Value;
        Assert.Matches(@"^\[\d+\.\d+\.\d+\]$", version);

        using var tools = JsonDocument.Parse(File.ReadAllText(Path.Combine(Repository.Root, ".config", "dotnet-tools.json")));
        Assert.Equal(version.Trim('[', ']'), tools.RootElement.GetProperty("tools").GetProperty("vpk").GetProperty("version").GetString());

        using var locked = JsonDocument.Parse(File.ReadAllText(Path.Combine(Repository.Root, "src", "StorageFerry.App", "packages.lock.json")));
        var package = locked.RootElement.GetProperty("dependencies").GetProperty("net10.0-windows7.0").GetProperty("Velopack");
        Assert.Equal(version.Trim('[', ']'), package.GetProperty("resolved").GetString());
        Assert.Equal(64, Convert.FromBase64String(package.GetProperty("contentHash").GetString()!).Length);

        Assert.DoesNotContain(Repository.CSharpSources(), file => file.Source.Contains("using Velopack", StringComparison.Ordinal) && !file.Relative.StartsWith("StorageFerry.App/", StringComparison.Ordinal));
    }

    /// <summary>
    /// Rule 14 of CLAUDE.md: Velopack starts at a single place, only where the application can be updated – never from the
    /// network –, before everything else, and it installs nothing by itself.
    /// </summary>
    [Fact]
    public void Velopack_StartsOnlyWhereTheApplicationCanBeUpdated()
    {
        var starts = Repository.CSharpSources()
            .SelectMany(file => file.Source.Split('\n').Where(line => line.Contains("VelopackApp", StringComparison.Ordinal)).Select(line => $"{file.Relative}: {line.Trim()}"));
        Assert.Equal(["StorageFerry.App/Program.cs: VelopackApp.Build().SetAutoApplyOnStartup(false).Run();"], starts);

        var program = Repository.CSharpSources().Single(file => file.Relative == "StorageFerry.App/Program.cs").Source;
        var steps = new[] { "ProgramFolder.Of(Environment.ProcessPath,", "if (folder.CanBeUpdated)", "VelopackApp.Build()", "return 0;", "new App {" }
            .Select(step => program.IndexOf(step, StringComparison.Ordinal))
            .ToList();
        Assert.DoesNotContain(-1, steps);
        Assert.Equal(steps.Order(), steps);
    }

    /// <summary>
    /// Rule 14 of CLAUDE.md: Velopack only installs the package it gets. Its own check for updates, which would send the
    /// version, the system and a number of the installation, is never called, and nothing else installs anything.
    /// </summary>
    [Fact]
    public void Velopack_OnlyInstallsThePackageItGets()
    {
        var sources = Repository.CSharpSources();
        Assert.Equal(["StorageFerry.App/Program.cs", "StorageFerry.App/Services/VelopackInstaller.cs"], sources.Where(file => file.Source.Contains("using Velopack", StringComparison.Ordinal)).Select(file => file.Relative));
        Assert.DoesNotContain(sources, file => file.Source.Contains("Velopack.", StringComparison.Ordinal) && !file.Relative.StartsWith("StorageFerry.App/", StringComparison.Ordinal));

        foreach (var other in new[] { ".CheckForUpdates(", ".CheckForUpdatesAsync(", "GithubSource", "SimpleWebSource", "SimpleFileSource", "VelopackFlow", "HttpClientFileDownloader", "ApplyUpdatesAndRestart(", "ApplyUpdatesAndExit(", "SetAutoApplyOnStartup(true)" })
            Assert.DoesNotContain(sources, file => file.Source.Contains(other, StringComparison.Ordinal));

        var installer = sources.Single(file => file.Relative == "StorageFerry.App/Services/VelopackInstaller.cs").Source;
        Assert.Equal(2, installer.Split("new UpdateManager(new OnePackage(").Length - 1);
        Assert.Equal(2, installer.Split("new UpdateManager(").Length - 1);
    }

    /// <summary>
    /// Rule 14: a single class calls the internet (GitHubReleasesTests), it only reads, and the application uses it with the
    /// keys of the author.
    /// </summary>
    [Fact]
    public void TheInternet_IsCalledByASingleClass()
    {
        // PathRules only recognizes an IP address in a path; it calls nothing.
        const string caller = "StorageFerry.Core/Updates/GitHubReleases.cs";
        var sources = Repository.CSharpSources();
        Assert.Equal(["StorageFerry.Core/Models/PathRules.cs", caller], sources.Where(file => file.Source.Contains("System.Net", StringComparison.Ordinal)).Select(file => file.Relative));
        Assert.DoesNotContain("System.Net.", SourceOf("StorageFerry.Core/Models/PathRules.cs"), StringComparison.Ordinal);
        foreach (var network in new[] { "HttpClient", "HttpMessageHandler", "WebRequest", "WebClient", "Socket", "TcpClient", "UdpClient", "Dns.", "SmtpClient", "BitsTransfer", "URLDownloadToFile", "WinHttp" })
        {
            Assert.All(
                sources.Where(file => file.Source.Contains(network, StringComparison.Ordinal)).Select(file => file.Relative),
                file => Assert.Equal(caller, file));
        }

        var source = SourceOf(caller);
        foreach (var sending in new[] { "PostAsync", "PutAsync", "PatchAsync", "SendAsync", "HttpContent(", "StringContent", "DefaultRequestHeaders.Add", "Authorization" })
            Assert.DoesNotContain(sending, source, StringComparison.Ordinal);

        var distribution = SourceOf("StorageFerry.App/Distribution.cs");
        Assert.Contains("PublicKeys => ReleaseKeys.All;", distribution, StringComparison.Ordinal);
        Assert.Contains("Source => new GitHubReleases();", distribution, StringComparison.Ordinal);
        var app = SourceOf("StorageFerry.App/App.xaml.cs");
        Assert.Contains("PublicKeys = Distribution.PublicKeys,", app, StringComparison.Ordinal);
        Assert.Contains("Source = Distribution.Source,", app, StringComparison.Ordinal);
        Assert.Equal(["StorageFerry.App/App.xaml.cs"], sources.Where(file => file.Source.Contains("new UpdateService", StringComparison.Ordinal)).Select(file => file.Relative));

        string SourceOf(string relative) => sources.Single(file => file.Relative == relative).Source;
    }

    /// <summary>
    /// Rule 14: the released application has no exception and no key of the trial. Everything of the trial is in a single
    /// file, which only the script compiles in; the other build has the real values instead (docs/rozbor_m5.md, 9.1).
    /// </summary>
    [Fact]
    public void TheTrial_IsInASingleFileThatOnlyTheScriptCompiles()
    {
        const string trial = "StorageFerry.App/Distribution.Trial.cs";
        var sources = Repository.CSharpSources();
        Assert.Equal([trial], sources.Where(file => file.Source.Contains("StorageFerryTest", StringComparison.Ordinal) || file.Source.Contains("ValueOf(\"Trial", StringComparison.Ordinal)).Select(file => file.Relative));
        Assert.DoesNotContain(sources, file => file.Source.Contains("#if", StringComparison.Ordinal));

        var project = XDocument.Load(Path.Combine(Repository.Root, "src", "StorageFerry.App", "StorageFerry.App.csproj"));
        var removed = project.Descendants("Compile").ToDictionary(item => item.Attribute("Remove")!.Value, item => item.Parent!.Attribute("Condition")!.Value);
        Assert.Equal(
            new Dictionary<string, string> { ["Distribution.Trial.cs"] = "'$(StorageFerryTrial)' != 'true'", ["Distribution.cs"] = "'$(StorageFerryTrial)' == 'true'" },
            removed);
        Assert.All(project.Descendants("AssemblyMetadata"), item => Assert.Equal("'$(StorageFerryTrial)' == 'true'", item.Parent!.Attribute("Condition")?.Value));

        // Nothing in the repository sets the switch, only the script with -Zkouska.
        var setting = Directory.EnumerateFiles(Repository.Root, "*", SearchOption.TopDirectoryOnly)
            .Concat(Directory.EnumerateFiles(Path.Combine(Repository.Root, "tools")))
            .Concat(Directory.EnumerateFiles(Path.Combine(Repository.Root, "src", "StorageFerry.App", "Properties"), "*", SearchOption.AllDirectories))
            .Where(file => File.ReadAllText(file).Contains("StorageFerryTrial", StringComparison.Ordinal))
            .Select(Path.GetFileName);
        Assert.Equal(["vydani.ps1"], setting);
    }

    /// <summary>All security rules of .NET stop the build in every project (finding 7), and nothing turns one of them off.</summary>
    [Fact]
    public void Build_ChecksAllSecurityRules()
    {
        var settings = XDocument.Load(Path.Combine(Repository.Root, "Directory.Build.props")).Descendants().ToLookup(element => element.Name.LocalName, element => element.Value);

        Assert.Equal("All", Assert.Single(settings["AnalysisModeSecurity"]));
        Assert.Equal("true", Assert.Single(settings["TreatWarningsAsErrors"]));

        var projects = Directory.GetFiles(Path.Combine(Repository.Root, "src"), "*.csproj", SearchOption.AllDirectories);
        Assert.Equal(4, projects.Length);
        foreach (var project in projects.Select(File.ReadAllText).Append(File.ReadAllText(Path.Combine(Repository.Root, "Directory.Build.props"))))
        {
            foreach (var off in new[] { "NoWarn", "WarningsNotAsErrors", "EnableNETAnalyzers", "RunAnalyzers", "<AnalysisLevel" })
                Assert.DoesNotContain(off, project, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("dotnet_diagnostic.CA", File.ReadAllText(Path.Combine(Repository.Root, ".editorconfig")), StringComparison.Ordinal);
        Assert.DoesNotContain(Repository.CSharpSources(), file => file.Source.Contains("#pragma warning disable", StringComparison.Ordinal) || file.Source.Contains("SuppressMessage", StringComparison.Ordinal));
    }
}

// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Text.RegularExpressions;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// Every published source file says at its start whose it is and under which license (LICENSE, NOTICE.txt). In the C# files
/// of the projects the build watches it (IDE0073 in .editorconfig); here are the files it does not see: XAML, the scripts,
/// and tools/podpis.cs, which belongs to no project.
/// </summary>
public sealed class LicenseHeaderTests
{
    private const string Author = "Copyright (C) 2026 Bezda86";
    private const string License = "SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception";

    [Fact]
    public void EveryFileOutsideTheProjects_StartsWithTheHeader()
    {
        var files = SourceFiles();
        Assert.Contains("src/StorageFerry.App/App.xaml", files);
        Assert.Contains("tools/ikona.py", files);
        Assert.Contains("tools/podpis.cs", files);
        Assert.Contains("tools/vydani.ps1", files);

        var without = files.Where(file => !Read(file).StartsWith(HeaderOf(file), StringComparison.Ordinal)).ToList();
        Assert.Empty(without);
    }

    [Fact]
    public void TheBuild_WatchesTheHeaderOfTheProjects()
    {
        var rules = Read(".editorconfig");

        Assert.Contains(
            $"\n[{{src,tests,tools}}/**.cs]\nfile_header_template = {Author}\\n{License}\ndotnet_diagnostic.IDE0073.severity = warning\n",
            rules, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(rules, "IDE0073\\.severity"));
        Assert.Single(Regex.Matches(rules, "file_header_template ="));
    }

    private static string HeaderOf(string file) => Path.GetExtension(file) switch
    {
        ".xaml" => $"<!--\n  {Author}\n  {License}\n-->\n",
        ".py" => $"#!/usr/bin/env python3\n# {Author}\n# {License}\n",
        ".ps1" => $"# {Author}\n# {License}\n\n",
        _ => $"// {Author}\n// {License}\n\n",
    };

    /// <summary>The files with their path from the root of the repository, without the build outputs bin/ and obj/.</summary>
    private static List<string> SourceFiles() =>
        new[] { "src", "tests", "tools" }
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(Repository.Root, folder), "*", SearchOption.AllDirectories))
            .Select(file => Path.GetRelativePath(Repository.Root, file).Replace('\\', '/'))
            .Where(file => Path.GetExtension(file) is ".xaml" or ".ps1" or ".py" || (file.StartsWith("tools/", StringComparison.Ordinal) && file.EndsWith(".cs", StringComparison.Ordinal)))
            .Where(file => !file.Split('/').Any(part => part is "bin" or "obj"))
            .Except(UnpublishedTools())
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// The author has a few tools more in the repository where the application is developed. They are not published and have no
    /// header; one of them knows which they are. Nowhere else does this file exist.
    /// </summary>
    private static IEnumerable<string> UnpublishedTools()
    {
        const string Check = "tools/zverejneni.py";
        if (!File.Exists(Path.Combine(Repository.Root, Check)))
            return [];

        var list = Regex.Match(Read(Check), @"^PRIVATE_TOOLS = \((.+?)\)$", RegexOptions.Multiline | RegexOptions.Singleline);
        Assert.True(list.Success);
        return Regex.Matches(list.Groups[1].Value, "\"([^\"]+)\"").Select(match => match.Groups[1].Value).ToList();
    }

    private static string Read(string file) => File.ReadAllText(Path.Combine(Repository.Root, file)).ReplaceLineEndings("\n");
}

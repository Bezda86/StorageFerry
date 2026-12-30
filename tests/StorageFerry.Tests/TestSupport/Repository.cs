// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

namespace StorageFerry.Tests.TestSupport;

/// <summary>Source files of the repository, for tests that check conventions of the code (read only).</summary>
internal static class Repository
{
    /// <summary>Root of the repository: the folder with StorageFerry.slnx above the folder of the tests.</summary>
    public static string Root { get; } = FindRoot();

    /// <summary>All XAML files of the application in src/, without the build outputs bin/ and obj/.</summary>
    public static IReadOnlyList<string> XamlFiles() => SourceFiles("*.xaml");

    /// <summary>All C# files of the application in src/ with their path from it ("StorageFerry.App/App.xaml.cs") and their text.</summary>
    public static IReadOnlyList<(string Relative, string Source)> CSharpSources() =>
        SourceFiles("*.cs")
            .Select(file => (Path.GetRelativePath(Path.Combine(Root, "src"), file).Replace('\\', '/'), File.ReadAllText(file)))
            .ToList();

    private static List<string> SourceFiles(string pattern) =>
        Directory.EnumerateFiles(Path.Combine(Root, "src"), pattern, SearchOption.AllDirectories)
            .Where(file => !Path.GetRelativePath(Root, file)
                .Split(Path.DirectorySeparatorChar)
                .Any(part => part is "bin" or "obj"))
            .Order(StringComparer.Ordinal)
            .ToList();

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "StorageFerry.slnx")))
                return directory.FullName;
        }

        throw new InvalidOperationException($"StorageFerry.slnx was not found above {AppContext.BaseDirectory}.");
    }
}

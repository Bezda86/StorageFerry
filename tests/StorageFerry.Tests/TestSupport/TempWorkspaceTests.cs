// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

namespace StorageFerry.Tests.TestSupport;

/// <summary>The tests leave nothing in %TEMP% (docs/rozbor_m4c.md, 10).</summary>
public sealed class TempWorkspaceTests
{
    [Fact]
    public void Dispose_DeletesTheFolder()
    {
        var ws = new TempWorkspace();
        TempWorkspace.WriteFile(Path.Combine(ws.Server, "UKÁZKA 1", "a.txt"), "a");

        ws.Dispose();

        Assert.False(Directory.Exists(ws.Root));
        Assert.DoesNotContain(ws.Root, WorkspaceLeftovers.Waiting);
    }

    [Fact]
    public void AFolderWithAnOpenFile_IsDeletedAfterTheTests()
    {
        var ws = new TempWorkspace();
        var path = Path.Combine(ws.Pc, "a.txt");
        TempWorkspace.WriteFile(path, "a");
        using (HeldFile.Alone(path))
        {
            ws.Dispose();
            Assert.Contains(ws.Root, WorkspaceLeftovers.Waiting);
            Assert.Equal(new[] { ws.Root }, WorkspaceLeftovers.DeleteAll([ws.Root], TimeSpan.FromMilliseconds(100)));
        }

        Assert.Empty(WorkspaceLeftovers.DeleteAll([ws.Root], TimeSpan.FromSeconds(10)));
        Assert.False(Directory.Exists(ws.Root));
    }
}

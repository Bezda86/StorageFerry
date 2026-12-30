// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Globalization;
using System.Text;
using StorageFerry.Core.Models;
using StorageFerry.Core.Services;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>Locks of LibreOffice and Microsoft Office (reference: LockDetectorTests), only in a temporary folder.</summary>
public sealed class LockDetectorTests : IDisposable
{
    private readonly TempWorkspace _ws = new();

    public void Dispose() => _ws.Dispose();

    private string Document(string name)
    {
        var path = Path.Combine(_ws.Server, name);
        File.WriteAllText(path, "obsah");
        return path;
    }

    private static string Since(DateTime local) => local.ToString("g", CultureInfo.CurrentCulture);

    [Fact]
    public void LibreOfficeLock_ParsesUserHostAndTime()
    {
        var path = Document("Seznam nářadí.ods");
        File.WriteAllText(Path.Combine(_ws.Server, LockDetector.LibreOfficeLockName("Seznam nářadí.ods")),
            "Novák\\, Kája,jnovak,PC-SKLEP,22.11.2026 14:10,file:///C:/Users/jnovak/AppData/Roaming/LibreOffice/4;");

        var info = LockDetector.Detect(path);

        Assert.NotNull(info);
        Assert.Equal(LockApplication.LibreOffice, info.Application);
        Assert.Equal("Novák, Kája", info.User);
        Assert.Equal("PC-SKLEP", info.Host);
        Assert.Equal(new DateTime(2026, 11, 22, 14, 10, 0), info.Since);
        Assert.Equal(".~lock.Seznam nářadí.ods#", info.LockFileName);
        Assert.Equal(
            TextFormat.Format(Strings.Lock_ByUserOnComputer, "Novák, Kája", "PC-SKLEP", Strings.Lock_App_LibreOffice, Since(info.Since)),
            info.Describe());
    }

    [Fact]
    public void LibreOfficeLock_WithoutName_UsesSystemUser()
    {
        var path = Document("Seznam.ods");
        File.WriteAllText(Path.Combine(_ws.Server, LockDetector.LibreOfficeLockName("Seznam.ods")), ",jnovak,PC-SKLEP,22.11.2026 14:10,file:///home/jnovak;");

        Assert.Equal("jnovak", LockDetector.Detect(path)?.User);
    }

    [Fact]
    public void LibreOfficeLock_OnThisComputer_IsDescribedAsThisComputer()
    {
        var path = Document("Seznam.ods");
        TempWorkspace.CreateLibreOfficeLock(path, "Karel", Environment.MachineName);

        var info = LockDetector.Detect(path);

        Assert.NotNull(info);
        Assert.True(info.IsThisComputer);
        Assert.Equal(TextFormat.Format(Strings.Lock_OnThisComputer, Strings.Lock_App_LibreOffice, Since(info.Since)), info.Describe());
    }

    [Theory]
    [InlineData("pc-sklep", "PC-SKLEP", true)]
    [InlineData("PC-SKLEP.firma.local", "PC-SKLEP", true)]
    [InlineData("PC-KANCELAR", "PC-SKLEP", false)]
    public void LibreOfficeLock_HostIsComparedLikeAServerName(string host, string machine, bool same) =>
        Assert.Equal(same, PathRules.SameServer(host, machine));

    [Fact]
    public void LibreOfficeLock_TimeThatCannotBeRead_IsTimeOfTheLockFile()
    {
        var fileTime = new DateTime(2026, 11, 29, 8, 30, 0);
        var content = Encoding.UTF8.GetBytes("Karel,karel,PC-SKLEP,zítra,file:///home;");

        var info = LockDetector.ParseLibreOffice(@"C:\x\.~lock.Seznam.ods#", content, fileTime);

        Assert.Equal(fileTime, info.Since);
    }

    [Fact]
    public void LockThatCannotBeRead_StillCountsWithUnknownUser()
    {
        var fileTime = new DateTime(2026, 11, 29, 8, 30, 0);

        var info = LockDetector.Parse(LockApplication.LibreOffice, @"C:\x\.~lock.Seznam.ods#", null, fileTime);

        Assert.Null(info.User);
        Assert.Null(info.Host);
        Assert.Equal(fileTime, info.Since);
        Assert.Equal(TextFormat.Format(Strings.Lock_ByUser, Strings.Lock_UnknownUser, Strings.Lock_App_LibreOffice, Since(fileTime)), info.Describe());
    }

    // Anyone who writes to the server can forge a lock (docs/bezpecnost.md, finding 5).

    private const string ForgedRecord = "2026-12-24 10:00:00 OK    Nahráno do firmy";

    /// <summary>
    /// LibreOffice escapes with a backslash, so a line break behind one is a part of the name: it put a forged record of its
    /// own into log.txt. Characters that change the direction of writing make another name of it.
    /// </summary>
    [Theory]
    [InlineData("Karel\\\n" + ForgedRecord, "Karel" + ForgedRecord)]
    [InlineData("Karel\\\r\\\n\t\u0007" + ForgedRecord, "Karel" + ForgedRecord)]
    [InlineData("Karel\u0085\u2028\u2029Novák", "KarelNovák")]
    [InlineData("\u202EakriJ\u202C \u2066\u2069\u200E\u200F\u061C", "akriJ")]
    public void LibreOfficeLock_NameAndComputer_HaveNoControlCharacters(string forged, string expected)
    {
        var content = Encoding.UTF8.GetBytes($"{forged},jnovak,{forged},22.11.2026 14:10,file:///home;");

        var info = LockDetector.ParseLibreOffice(@"C:\x\.~lock.Seznam.ods#", content, DateTime.Now);

        Assert.Equal((expected, expected), (info.User, info.Host));
        Assert.Equal(new DateTime(2026, 11, 22, 14, 10, 0), info.Since);
    }

    [Fact]
    public void LibreOfficeLock_LongNameAndComputer_AreShortenedTo100Characters()
    {
        var content = Encoding.UTF8.GetBytes($"{new string('ř', 20_000)},jnovak,{new string('P', 20_000)},22.11.2026 14:10,file:///home;");

        var info = LockDetector.ParseLibreOffice(@"C:\x\.~lock.Seznam.ods#", content, DateTime.Now);

        Assert.Equal((new string('ř', 100), new string('P', 100)), (info.User, info.Host));
    }

    [Fact]
    public void LibreOfficeLock_NameOfControlCharactersOnly_UsesSystemUser()
    {
        var content = Encoding.UTF8.GetBytes("\u202E\\\n,jnovak,\u200F,22.11.2026 14:10,file:///home;");

        var info = LockDetector.ParseLibreOffice(@"C:\x\.~lock.Seznam.ods#", content, DateTime.Now);

        Assert.Equal(("jnovak", null), (info.User, info.Host));
    }

    [Theory]
    [InlineData("Karel\n" + ForgedRecord, false, "Karel" + ForgedRecord)]
    [InlineData("\u202EakriJ", true, "akriJ")]
    [InlineData("\n\r\t", false, null)]
    public void OfficeOwnerFile_NameHasNoControlCharacters(string forged, bool withUnicode, string? expected)
    {
        var path = Document("Evidence klíčů.xlsx");
        TempWorkspace.CreateOfficeOwnerFile(path, forged, withUnicode: withUnicode);

        Assert.Equal(expected, LockDetector.Detect(path)?.User);
    }

    [Fact]
    public void OfficeOwnerFile_ReadsUserFromTheUnicodePart()
    {
        var path = Document("Evidence klíčů.xlsx");
        TempWorkspace.CreateOfficeOwnerFile(path, "Kája Dvořáček");

        var info = LockDetector.Detect(path);

        Assert.NotNull(info);
        Assert.Equal(LockApplication.MicrosoftOffice, info.Application);
        Assert.Equal("Kája Dvořáček", info.User);
        Assert.Null(info.Host);
        Assert.Equal(TextFormat.Format(Strings.Lock_ByUser, "Kája Dvořáček", Strings.Lock_App_MicrosoftOffice, Since(info.Since)), info.Describe());
    }

    /// <summary>The start of the owner file Excel of Microsoft 365 wrote on 30 November 2026 (the rest are UTF-16 spaces).</summary>
    [Fact]
    public void OfficeOwnerFile_SampleWrittenByExcel()
    {
        var start = Convert.FromHexString(
            "0D4BE16A612044766FF8E1E8656B" + string.Concat(Enumerable.Repeat("20", 41)) +
            "0D004B00E1006A0061002000440076006F005901E1000D0165006B00".Replace(" ", string.Empty, StringComparison.Ordinal));
        var content = start.Concat(Enumerable.Repeat(new byte[] { 0x20, 0x00 }, 41).SelectMany(pair => pair)).ToArray();

        var info = LockDetector.ParseOffice(@"C:\x\~$Zkouška.xlsx", content, DateTime.Now);

        Assert.Equal(165, content.Length);
        Assert.Equal("Kája Dvořáček", info.User);
    }

    [Fact]
    public void OfficeOwnerFile_WithoutUnicodePart_ReadsTheAnsiPart()
    {
        var path = Document("Evidence klíčů.xlsx");
        TempWorkspace.CreateOfficeOwnerFile(path, "jnovak", withUnicode: false);

        Assert.Equal("jnovak", LockDetector.Detect(path)?.User);
    }

    [Fact]
    public void OfficeOwnerFile_OfLongName_WithoutItsFirstTwoCharacters()
    {
        var path = Document("Nabídky materiálu.docx");
        TempWorkspace.CreateOfficeOwnerFile(path, "Kája", ownerName: "~$bídky materiálu.docx");

        Assert.Equal("Kája", LockDetector.Detect(path)?.User);
    }

    [Fact]
    public void OfficeOwnerFile_SinceIsTimeOfTheOwnerFile()
    {
        var path = Document("Evidence klíčů.xlsx");
        var owner = TempWorkspace.CreateOfficeOwnerFile(path, "Kája");
        var time = new DateTime(2026, 11, 30, 5, 23, 0);
        File.SetLastWriteTime(owner, time);

        Assert.Equal(time, LockDetector.Detect(path)?.Since);
    }

    [Fact]
    public void NoLockFile_ReturnsNull() => Assert.Null(LockDetector.Detect(Document("Seznam.ods")));

    [Fact]
    public void Find_LibreOfficeFirstAndCaseDoesNotMatter()
    {
        var found = LockDetector.Find("Seznam.ods", ["~$Seznam.ods", ".~LOCK.seznam.ods#", "Seznam.ods"]);

        Assert.Equal(new LockFile(LockApplication.LibreOffice, ".~LOCK.seznam.ods#"), found);
        Assert.Equal(new LockFile(LockApplication.MicrosoftOffice, "~$Seznam.ods"), LockDetector.Find("Seznam.ods", ["~$Seznam.ods"]));
        Assert.Null(LockDetector.Find("Seznam.ods", ["Seznam.ods", ".~lock.Jiný.ods#"]));
    }

    [Theory]
    [InlineData(".~lock.Seznam.ods#", true)]
    [InlineData("~$Evidence klíčů.xlsx", true)]
    [InlineData("Seznam.ods", false)]
    [InlineData(".~lock.Seznam.ods", false)]
    public void IsLockFileName(string name, bool expected) => Assert.Equal(expected, LockDetector.IsLockFileName(name));

    // ---------- Locks left behind by a crash (docs/rozbor_m2.md, 5) ----------

    private static readonly DateTime Now = new(2026, 11, 30, 10, 0, 0);

    private static LockInfo LibreOfficeLock(string host, DateTime since) =>
        new(LockApplication.LibreOffice, "Karel", host, since, @"C:\x\.~lock.Seznam.ods#");

    [Fact]
    public void StaleAdvice_ThisComputerWithoutLibreOffice_SaysItWasLeftBehind() =>
        Assert.Equal(
            TextFormat.Format(Strings.Lock_LeftAfterCrash, Strings.Lock_App_LibreOffice, ".~lock.Seznam.ods#"),
            LibreOfficeLock(Environment.MachineName, Now.AddMinutes(-5)).StaleAdvice(new FakeProcessList(), Now));

    [Theory]
    [InlineData("soffice.bin")]
    [InlineData("soffice")]
    public void StaleAdvice_ThisComputerWithLibreOfficeRunning_IsNone(string process) =>
        Assert.Null(LibreOfficeLock(Environment.MachineName, Now.AddDays(-3)).StaleAdvice(new FakeProcessList(process), Now));

    [Fact]
    public void StaleAdvice_OtherComputer_OnlyWhenOlderThanADay()
    {
        var processes = new FakeProcessList();

        Assert.Null(LibreOfficeLock("PC-SKLEP", Now.AddHours(-23)).StaleAdvice(processes, Now));
        Assert.Equal(TextFormat.Format(Strings.Lock_Old, ".~lock.Seznam.ods#"), LibreOfficeLock("PC-SKLEP", Now.AddHours(-25)).StaleAdvice(processes, Now));
    }

    [Fact]
    public void StaleAdvice_Office_OnlyWhenOlderThanADay()
    {
        var recent = new LockInfo(LockApplication.MicrosoftOffice, "Kája", null, Now.AddHours(-2), @"C:\x\~$Karty.xlsx");
        var old = recent with { Since = Now.AddDays(-2) };

        Assert.Null(recent.StaleAdvice(new FakeProcessList(), Now));
        Assert.Equal(TextFormat.Format(Strings.Lock_Old, "~$Karty.xlsx"), old.StaleAdvice(new FakeProcessList(), Now));
    }
}

/// <summary>The description of a lock in the three languages and their formats of date and time.</summary>
[Collection(CultureCollection.Name)]
public sealed class LockDetectorLanguageTests : CultureTestBase
{
    [Theory]
    [InlineData("en", "Kája Novák on the computer PC-SKLEP (LibreOffice), since 22/11/2026 14:10")]
    [InlineData("de", "Kája Novák auf dem Computer PC-SKLEP (LibreOffice), seit 22.11.2026 14:10")]
    [InlineData("cs", "Kája Novák na počítači PC-SKLEP (LibreOffice), od 22.11.2026 14:10")]
    public void Describe_IsInLanguageOfApplication(string language, string expected)
    {
        LanguageSelector.Apply(AppLanguage.FromCode(language)!);
        var info = new LockInfo(LockApplication.LibreOffice, "Kája Novák", "PC-SKLEP", new DateTime(2026, 11, 22, 14, 10, 0), @"C:\x\.~lock.Seznam.ods#");

        Assert.Equal(expected, info.Describe());
    }
}

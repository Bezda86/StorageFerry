// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Core.Models;
using StorageFerry.Localization;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>
/// Checks of the settings of M1b (docs/rozbor_m1b.md, 4): groups, root folders, files and folder names. The paths are only
/// text here; the type of a drive is given by the test. The texts are compared through their keys.
/// </summary>
public sealed class AppSettingsTests
{
    private static FolderGroup Group(string name, string server, string pc, string nas = "", params string[] files) => new()
    {
        Name = name,
        ServerRoot = server,
        PcRoot = pc,
        NasRoot = nas,
        Files = files.Select(file => new TrackedFile { DisplayName = Path.GetFileNameWithoutExtension(file), FileName = file }).ToList(),
    };

    private static FolderGroup Sklep(params string[] files) =>
        Group("UKÁZKA 1", @"\\server\Sklep\UKÁZKA 1", @"D:\Úkoly\UKÁZKA 1", @"\\NAS\Kopie\UKÁZKA 1", files);

    /// <summary>Settings read from settings.json are judged by the same rules as in the window (docs/bezpecnost.md, finding 9).</summary>
    private static IReadOnlyList<string> Validate(AppSettings settings)
    {
        var errors = settings.Validate(new FakeDriveLookup());
        Assert.Equal(errors, settings.ValidateLoaded());
        return errors;
    }

    private static IReadOnlyList<string> Validate(params FolderGroup[] groups) => Validate(TempWorkspace.CreateSettings(groups));

    private static string Format(string text, params object[] arguments) => TextFormat.Format(text, arguments);

    [Fact]
    public void ValidSettings_HaveNoErrors() =>
        Assert.Empty(Validate(Sklep("Seznam nářadí.ods", "Seznam nářadí - záznam změn.txt"),
            Group("Kancelář", @"\\server\Sklep\Kancelář", @"D:\Úkoly\Kancelář")));

    [Fact]
    public void EmptySettings_HaveNoErrors() => Assert.Empty(Validate(new AppSettings()));

    [Fact]
    public void GroupWithoutName_ReportsItsNumber()
    {
        var errors = Validate(Sklep(), Group("  ", @"\\server\Sklep\Kancelář", @"D:\Úkoly\Kancelář"));

        Assert.Equal(Format(Strings.Settings_Error_GroupNameMissing, 2), Assert.Single(errors));
    }

    [Fact]
    public void GroupNameTwice_IgnoringCaseAndSpaces()
    {
        var errors = Validate(Sklep(), Group(" ukázka 1 ", @"\\server\Sklep\Jiný", @"D:\Úkoly\Jiný"));

        Assert.Equal(Format(Strings.Settings_Error_GroupNameDuplicate, "UKÁZKA 1"), Assert.Single(errors));
    }

    [Fact]
    public void RootFoldersMissing_ReportErrorsWithNameOfGroup()
    {
        var errors = Validate(Group("UKÁZKA 1", "", "Úkoly"));

        Assert.Equal(
            new[]
            {
                Format(Strings.Settings_Error_ServerRootNotFull, "UKÁZKA 1"),
                Format(Strings.Settings_Error_PcRootNotFull, "UKÁZKA 1"),
            },
            errors);
    }

    [Fact]
    public void GroupWithoutNameAndFolders_UsesUnnamed()
    {
        var errors = Validate(Group("", "", ""));

        Assert.Contains(Format(Strings.Settings_Error_ServerRootNotFull, Strings.Settings_Error_Unnamed), errors);
    }

    [Theory]
    [InlineData("Úkoly")]
    [InlineData(@"\Úkoly")]
    [InlineData("D:Úkoly")]
    [InlineData(@"\\server")]
    [InlineData(@"\\server\")]
    [InlineData(@"\\?\D:\Úkoly")]
    [InlineData(@"\\.\D:\Úkoly")]
    [InlineData("//?/D:/Úkoly")]
    public void PathsThatAreNotFull_ReportErrors(string path)
    {
        var errors = Validate(Group("UKÁZKA 1", path, path, path));

        Assert.Equal(
            new[]
            {
                Format(Strings.Settings_Error_ServerRootNotFull, "UKÁZKA 1"),
                Format(Strings.Settings_Error_PcRootNotFull, "UKÁZKA 1"),
                Format(Strings.Settings_Error_NasRootNotFull, "UKÁZKA 1"),
            },
            errors);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void NasRootEmpty_IsAllRight(string nas) =>
        Assert.Empty(Validate(Group("UKÁZKA 1", @"\\server\Sklep\UKÁZKA 1", @"D:\Úkoly\UKÁZKA 1", nas)));

    [Fact]
    public void PcRootOnUncPath_ReportsNetwork()
    {
        var errors = Validate(Group("UKÁZKA 1", @"\\server\Sklep\UKÁZKA 1", @"\\server\Data\Úkoly\UKÁZKA 1"));

        Assert.Equal(Format(Strings.Settings_Error_PcRootOnNetwork, "UKÁZKA 1", @"\\server\Data\Úkoly\UKÁZKA 1"), Assert.Single(errors));
    }

    [Fact]
    public void PcRootOnNetworkDrive_ReportsNetwork()
    {
        var settings = TempWorkspace.CreateSettings(Group("UKÁZKA 1", @"U:\Sklep\UKÁZKA 1", @"P:\Úkoly\UKÁZKA 1"));

        var errors = settings.Validate(new FakeDriveLookup().Network("P", @"\\server\Data"));

        Assert.Equal(Format(Strings.Settings_Error_PcRootOnNetwork, "UKÁZKA 1", @"P:\Úkoly\UKÁZKA 1"), Assert.Single(errors));
    }

    [Fact]
    public void PcRootOnNetworkDriveWithoutUncPath_ReportsNetwork()
    {
        var settings = TempWorkspace.CreateSettings(Group("UKÁZKA 1", @"\\server\Sklep\UKÁZKA 1", @"P:\Úkoly\UKÁZKA 1"));

        var errors = settings.Validate(new FakeDriveLookup().Network("P", null));

        Assert.Equal(Format(Strings.Settings_Error_PcRootOnNetwork, "UKÁZKA 1", @"P:\Úkoly\UKÁZKA 1"), Assert.Single(errors));
    }

    /// <summary>
    /// A remembered network drive that is not connected now has the type NoRootDirectory as a disconnected USB disk; the
    /// UNC path Windows tells for it shows it is the network (docs/rozbor_m1c.md, 3.1; until M1c it passed).
    /// </summary>
    [Fact]
    public void PcRootOnRememberedNetworkDriveNotConnectedNow_ReportsNetwork()
    {
        var settings = TempWorkspace.CreateSettings(Group("UKÁZKA 1", @"\\server\Sklep\UKÁZKA 1", @"Z:\Úkoly\UKÁZKA 1"));

        var errors = settings.Validate(new FakeDriveLookup().Disconnected("Z", @"\\server\Data"));

        Assert.Equal(Format(Strings.Settings_Error_PcRootOnNetwork, "UKÁZKA 1", @"Z:\Úkoly\UKÁZKA 1"), Assert.Single(errors));
    }

    [Theory]
    [InlineData(DriveType.Fixed)]
    [InlineData(DriveType.Removable)]
    [InlineData(DriveType.NoRootDirectory)]
    public void PcRootOnLocalDiskOrDisconnectedUsbDisk_IsAllRight(DriveType type) =>
        Assert.Empty(TempWorkspace.CreateSettings(Sklep()).Validate(new FakeDriveLookup().Drive("D", type)));

    [Fact]
    public void ServerAndNasMayLieOnNetworkDrives() =>
        Assert.Empty(TempWorkspace.CreateSettings(Group("UKÁZKA 1", @"U:\Sklep\UKÁZKA 1", @"D:\Úkoly\UKÁZKA 1", @"N:\Kopie\UKÁZKA 1"))
            .Validate(new FakeDriveLookup().Network("U", @"\\server\Sklep").Network("N", @"\\NAS\Kopie")));

    [Fact]
    public void SameMainFolderInTwoGroups_Overlaps()
    {
        var errors = Validate(Sklep(), Group("Kancelář", @"\\SERVER\sklep\ukázka 1\", @"D:\Úkoly\Kancelář"));

        Assert.Equal(
            Format(Strings.Settings_Error_RootsOverlap, "UKÁZKA 1", @"\\server\Sklep\UKÁZKA 1", "Kancelář", @"\\SERVER\sklep\ukázka 1\"),
            Assert.Single(errors));
    }

    [Fact]
    public void PcRootInsidePcRootOfOtherGroup_Overlaps()
    {
        var errors = Validate(Sklep(), Group("Kancelář", @"\\server\Sklep\Kancelář", @"D:\Úkoly\UKÁZKA 1\Kancelář"));

        Assert.Equal(
            Format(Strings.Settings_Error_RootsOverlap, "UKÁZKA 1", @"D:\Úkoly\UKÁZKA 1", "Kancelář", @"D:\Úkoly\UKÁZKA 1\Kancelář"),
            Assert.Single(errors));
    }

    [Fact]
    public void ServerAndPcOfOneGroupTheSame_Overlap()
    {
        var errors = Validate(Group("UKÁZKA 1", @"D:\Sklep\UKÁZKA 1", @"D:\Sklep\UKÁZKA 1"));

        Assert.Equal(
            Format(Strings.Settings_Error_RootsOverlap, "UKÁZKA 1", @"D:\Sklep\UKÁZKA 1", "UKÁZKA 1", @"D:\Sklep\UKÁZKA 1"),
            Assert.Single(errors));
    }

    [Fact]
    public void PcRootOfOneGroupInsideMainFolderOfOther_Overlaps()
    {
        var errors = Validate(
            Group("UKÁZKA 1", @"U:\Sklep\UKÁZKA 1", @"D:\Úkoly\UKÁZKA 1"),
            Group("Kancelář", @"D:\Úkoly", @"C:\Kancelář"));

        Assert.Equal(
            Format(Strings.Settings_Error_RootsOverlap, "UKÁZKA 1", @"D:\Úkoly\UKÁZKA 1", "Kancelář", @"D:\Úkoly"),
            Assert.Single(errors));
    }

    [Theory]
    [InlineData(@"d:\ÚKOLY\ukázka 1")]
    [InlineData(@"D:\Úkoly\UKÁZKA 1\")]
    [InlineData("D:/Úkoly/UKÁZKA 1")]
    [InlineData(@"D:\Úkoly\\UKÁZKA 1")]
    [InlineData(@"D:\Úkoly\X\..\UKÁZKA 1")]
    [InlineData(@"D:\Úkoly\.\UKÁZKA 1")]
    [InlineData(@"D:\Úkoly\UKÁZKA 1.")]
    [InlineData(@"D:\")]
    [InlineData(@"D:\Úkoly")]
    public void OtherSpellingsOfTheSameOrOuterFolder_Overlap(string pc)
    {
        var errors = Validate(Sklep(), Group("Kancelář", @"\\server\Sklep\Kancelář", pc));

        Assert.Contains(Format(Strings.Settings_Error_RootsOverlap, "UKÁZKA 1", @"D:\Úkoly\UKÁZKA 1", "Kancelář", pc), errors);
    }

    [Theory]
    [InlineData(@"D:\Úkoly\UKÁZKA")]
    [InlineData(@"D:\Úkoly\UKÁZKA 1 2")]
    [InlineData(@"E:\Úkoly\UKÁZKA 1")]
    public void SimilarButDifferentFolders_DoNotOverlap(string pc) =>
        Assert.Empty(Validate(Sklep(), Group("Kancelář", @"\\server\Sklep\Kancelář", pc)));

    [Fact]
    public void ActiveFileWithoutName_ReportsError()
    {
        var group = Sklep();
        group.Files.Add(new TrackedFile { DisplayName = "Nový seznam" });
        group.Files.Add(new TrackedFile());

        var errors = Validate(group);

        Assert.Equal(
            new[]
            {
                Format(Strings.Settings_Error_FileNameMissing, "UKÁZKA 1", "Nový seznam"),
                Format(Strings.Settings_Error_FileNameMissing, "UKÁZKA 1", Strings.Settings_Error_Unnamed),
            },
            errors);
    }

    [Theory]
    [InlineData(@"Sklep\Seznam.ods")]
    [InlineData("Seznam?.ods")]
    [InlineData("Seznam|1.ods")]
    [InlineData("Seznam.")]
    [InlineData("..")]
    [InlineData(".")]
    public void InvalidFileName_ReportsError(string fileName)
    {
        var errors = Validate(Group("UKÁZKA 1", @"\\server\Sklep\UKÁZKA 1", @"D:\Úkoly\UKÁZKA 1", "", fileName));

        Assert.Equal(
            Format(Strings.Settings_Error_FileNameInvalid, "UKÁZKA 1", Path.GetFileNameWithoutExtension(fileName) is { Length: > 0 } name ? name : fileName),
            Assert.Single(errors));
    }

    [Fact]
    public void FileTwiceInGroup_IgnoringCase()
    {
        var errors = Validate(Sklep("Seznam.ods", "SEZNAM.ODS"));

        Assert.Equal(Format(Strings.Settings_Error_FileDuplicate, "UKÁZKA 1", "Seznam.ods"), Assert.Single(errors));
    }

    [Fact]
    public void SameFileNameInTwoGroups_IsAllRight() =>
        Assert.Empty(Validate(Sklep("Seznam.ods"), Group("Kancelář", @"\\server\Sklep\Kancelář", @"D:\Úkoly\Kancelář", "", "Seznam.ods")));

    [Fact]
    public void InactiveFiles_AreNotChecked()
    {
        var group = Sklep("Seznam.ods");
        group.Files.Add(new TrackedFile { IsActive = false });
        group.Files.Add(new TrackedFile { IsActive = false, FileName = "Seznam.ods" });
        group.Files.Add(new TrackedFile { IsActive = false, FileName = "Špatný?.ods" });

        Assert.Empty(Validate(group));
    }

    [Fact]
    public void WithoutFolderNames_DefaultNamesOfTheLanguageAreChecked()
    {
        var settings = new AppSettings { Language = "cs" };

        Assert.Null(settings.FolderNames);
        Assert.Equal("Aktuální", settings.EffectiveFolderNames.Current);
        Assert.Empty(Validate(settings));
    }

    [Fact]
    public void FolderNameMissing_ReportsTheFolder()
    {
        var settings = new AppSettings { FolderNames = Names(serverBackup: " ", archive: "") };

        Assert.Equal(
            new[]
            {
                Format(Strings.Settings_Error_FolderNameMissing, Strings.Folder_ServerBackupOnServer),
                Format(Strings.Settings_Error_FolderNameMissing, Strings.Folder_Archive),
            },
            Validate(settings));
    }

    [Theory]
    [InlineData("Akt/uální")]
    [InlineData("Aktuální:")]
    [InlineData("Aktuální.")]
    [InlineData("..")]
    public void InvalidFolderName_ReportsError(string name) =>
        Assert.Equal(
            Format(Strings.Settings_Error_FolderNameInvalid, Strings.Folder_Current),
            Assert.Single(Validate(new AppSettings { FolderNames = Names(current: name) })));

    [Fact]
    public void SameFolderNamesOnPcAndNas_ReportError() =>
        Assert.Equal(
            Format(Strings.Settings_Error_FolderNamesSame, Strings.Folder_Backup, Strings.Folder_Archive),
            Assert.Single(Validate(new AppSettings { FolderNames = Names(backup: "Archiv", archive: "ARCHIV") })));

    [Fact]
    public void BackupOnServerMayHaveTheNameOfBackup() =>
        Assert.Empty(Validate(new AppSettings { FolderNames = Names(serverBackup: "Záloha", backup: "Záloha") }));

    [Theory]
    [InlineData(0)]
    [InlineData(241)]
    public void AutoSyncDelayOutOfRange_ReportsError(int minutes) =>
        Assert.Equal(
            Format(Strings.Settings_Error_AutoSyncDelayRange, AppSettings.MinAutoSyncDelayMinutes, AppSettings.MaxAutoSyncDelayMinutes),
            Assert.Single(Validate(new AppSettings { AutoSyncDelayMinutes = minutes })));

    [Fact]
    public void ErrorsComeInOrderGroupsFilesManagedFoldersNamesSynchronization()
    {
        var group = Group("", @"\\server\Sklep\UKÁZKA 1", @"D:\Úkoly\UKÁZKA 1", "", "Špatný?.ods");
        group.ManagedFolders.Add(new ManagedFolder());
        var settings = new AppSettings
        {
            Groups = [group],
            FolderNames = Names(current: ""),
            AutoSyncDelayMinutes = 0,
        };

        var errors = Validate(settings);

        Assert.Equal(
            new[]
            {
                Format(Strings.Settings_Error_GroupNameMissing, 1),
                Format(Strings.Settings_Error_FileNameInvalid, Strings.Settings_Error_Unnamed, "Špatný?"),
                Format(Strings.Settings_Error_ManagedFolderEmpty, Strings.Settings_Error_Unnamed),
                Format(Strings.Settings_Error_FolderNameMissing, Strings.Folder_Current),
                Format(Strings.Settings_Error_AutoSyncDelayRange, AppSettings.MinAutoSyncDelayMinutes, AppSettings.MaxAutoSyncDelayMinutes),
            },
            errors);
    }

    // ---------- Settings read from settings.json (docs/bezpecnost.md, finding 9) ----------

    /// <summary>
    /// The company server on P: and the NAS on U:, saved while both were connected. Without them the window would refuse the
    /// same settings, because Windows does not know where the letters lead; read from settings.json they are all right, so
    /// nothing stops without the VPN or with the NAS switched off.
    /// </summary>
    [Theory]
    [InlineData(@"D:\Úkoly\UKÁZKA 1", @"U:\UKÁZKA 1", false)]
    [InlineData(@"U:\UKÁZKA 1", "", true)]
    public void Loaded_WithoutTheVpnAndTheNas_HaveNoErrors(string pc, string nas, bool workingFoldersOnNas)
    {
        var settings = TempWorkspace.CreateSettings(Group("UKÁZKA 1", @"P:\UKÁZKA 1", pc, nas, "Seznam.ods"));
        settings.WorkingFoldersOnNas = workingFoldersOnNas;
        Assert.Empty(settings.Validate(new FakeDriveLookup().Network("P", @"\\server\Sklep").Network("U", @"\\NAS\Kopie")));
        Assert.NotEmpty(settings.Validate(new FakeDriveLookup().Drive("P", DriveType.NoRootDirectory).Drive("U", DriveType.NoRootDirectory)));

        Assert.Empty(settings.ValidateLoaded());
    }

    /// <summary>A UNC path tells its server by itself: a mistake in it is found also without the network.</summary>
    [Theory]
    [InlineData(@"\\NAS\Prace\UKÁZKA 1", "", false)]
    [InlineData(@"D:\Úkoly\UKÁZKA 1", @"\\server\Zrcadlo", false)]
    [InlineData(@"\\server\Prace\UKÁZKA 1", "", true)]
    public void Loaded_WithAUncPathWhereItMustNotBe_ReportsError(string pc, string nas, bool workingFoldersOnNas)
    {
        var settings = TempWorkspace.CreateSettings(Group("UKÁZKA 1", @"\\server\Sklep\UKÁZKA 1", pc, nas, "Seznam.ods"));
        settings.WorkingFoldersOnNas = workingFoldersOnNas;

        Assert.Single(Validate(settings));
    }

    // ---------- Managed folders (docs/rozbor_m3b.md, 3.3) ----------

    [Fact]
    public void ManagedFolders_Valid_HaveNoErrors() =>
        Assert.Empty(Validate(WithFolders(Sklep("Seznam.ods"), "Originals", "Nabídky 2026", " Výkresy ")));

    [Fact]
    public void ManagedFolderWithoutName_ReportsError()
    {
        var errors = Validate(WithFolders(Sklep(), "", "   "));

        var error = Format(Strings.Settings_Error_ManagedFolderEmpty, "UKÁZKA 1");
        Assert.Equal(new[] { error, error }, errors);
    }

    [Theory]
    [InlineData(@"Fotky\2026")]
    [InlineData("Fotky/2026")]
    [InlineData(@"..\Jinde")]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("Fotky.")]
    [InlineData("Fo:tky")]
    [InlineData("Fotky?")]
    public void ManagedFolderThatIsNotOneFolderDirectlyInMainFolder_ReportsError(string name)
    {
        var errors = Validate(WithFolders(Sklep(), name));

        Assert.Equal(Format(Strings.Settings_Error_ManagedFolderName, "UKÁZKA 1", name), Assert.Single(errors));
    }

    [Fact]
    public void ManagedFolderWithNameOfBackupOnServer_ReportsError()
    {
        var settings = TempWorkspace.CreateSettings(WithFolders(Sklep(), " ZÁLOHY FIRMY "));
        settings.FolderNames = Names(serverBackup: "Zálohy firmy");

        Assert.Equal(Format(Strings.Settings_Error_ManagedFolderIsServerBackup, "UKÁZKA 1", "ZÁLOHY FIRMY"), Assert.Single(Validate(settings)));
    }

    public static TheoryData<string, string> NamesOfFoldersOnPc => new()
    {
        { "aktuální", nameof(Strings.Folder_Current) },
        { "PRACOVNÍ", nameof(Strings.Folder_Working) },
        { "Záloha", nameof(Strings.Folder_Backup) },
        { " Archiv ", nameof(Strings.Folder_Archive) },
    };

    [Theory]
    [MemberData(nameof(NamesOfFoldersOnPc))]
    public void ManagedFolderWithNameOfFolderOnPc_ReportsError(string name, string folderKey)
    {
        var settings = TempWorkspace.CreateSettings(WithFolders(Sklep(), name));
        settings.FolderNames = Names(serverBackup: "Zálohy firmy");

        var folder = typeof(Strings).GetProperty(folderKey)!.GetValue(null);
        Assert.Equal(Format(Strings.Settings_Error_ManagedFolderCollides, "UKÁZKA 1", name.Trim(), folder!), Assert.Single(Validate(settings)));
    }

    /// <summary>The folder names are checked against the managed folders at every save, also after they change (3.3).</summary>
    [Fact]
    public void FolderArchiveRenamedToManagedFolder_ReportsError()
    {
        var settings = TempWorkspace.CreateSettings(WithFolders(Sklep(), "Originals"));
        settings.FolderNames = Names(archive: "originals");

        Assert.Equal(Format(Strings.Settings_Error_ManagedFolderCollides, "UKÁZKA 1", "Originals", Strings.Folder_Archive), Assert.Single(Validate(settings)));
    }

    [Fact]
    public void WithoutFolderNames_ManagedFoldersAreCheckedAgainstDefaultNames()
    {
        var settings = TempWorkspace.CreateSettings(WithFolders(Sklep(), "Working"));

        Assert.Null(settings.FolderNames);
        Assert.Equal(Format(Strings.Settings_Error_ManagedFolderCollides, "UKÁZKA 1", "Working", Strings.Folder_Working), Assert.Single(Validate(settings)));
    }

    [Fact]
    public void ManagedFolderTwiceInGroup_IgnoringCaseAndSpaces()
    {
        var errors = Validate(WithFolders(Sklep(), "Originals", " originals "));

        Assert.Equal(Format(Strings.Settings_Error_ManagedFolderDuplicate, "UKÁZKA 1", "Originals"), Assert.Single(errors));
    }

    [Fact]
    public void SameManagedFolderInTwoGroups_IsAllRight() =>
        Assert.Empty(Validate(WithFolders(Sklep(), "Originals"), WithFolders(Group("Kancelář", @"\\server\Sklep\Kancelář", @"D:\Úkoly\Kancelář"), "Originals")));

    [Fact]
    public void Clone_CopiesGroupsFilesAndFolderNames()
    {
        var settings = TempWorkspace.CreateSettings(WithFolders(Sklep("Seznam.ods"), "Originals"));
        settings.FolderNames = Names();
        settings.Language = "de";
        settings.WorkingFoldersOnNas = true;

        var copy = settings.Clone();
        copy.Groups[0].Name = "Jiná";
        copy.Groups[0].Files[0].DisplayName = "Jiný";
        copy.Groups[0].Files.Add(new TrackedFile());
        copy.Groups[0].ManagedFolders[0].Name = "Fotky";
        copy.Groups[0].ManagedFolders.Add(new ManagedFolder());
        copy.Groups.Add(new FolderGroup());
        copy.FolderNames!.Current = "Jinde";

        Assert.Equal("UKÁZKA 1", Assert.Single(settings.Groups).Name);
        Assert.Equal("Seznam", Assert.Single(settings.Groups[0].Files).DisplayName);
        Assert.Equal("Originals", Assert.Single(settings.Groups[0].ManagedFolders).Name);
        Assert.Equal("Aktuální", settings.FolderNames.Current);
        Assert.Equal("de", copy.Language);
        Assert.True(copy.WorkingFoldersOnNas);
        Assert.Equal(settings.Groups[0].Id, copy.Groups[0].Id);
        Assert.Equal(settings.Groups[0].Files[0].Id, copy.Groups[0].Files[0].Id);
        Assert.Equal(settings.Groups[0].ManagedFolders[0].Id, copy.Groups[0].ManagedFolders[0].Id);
    }

    [Fact]
    public void NewSettings_UseEnglishAndVersionThree()
    {
        var settings = new AppSettings();

        Assert.Equal(AppLanguage.Default.Code, settings.Language);
        Assert.Equal(3, settings.SchemaVersion);
        Assert.Empty(settings.Groups);
        Assert.False(settings.WorkingFoldersOnNas);
        Assert.Empty(new FolderGroup().ManagedFolders);
    }

    private static FolderGroup WithFolders(FolderGroup group, params string[] names)
    {
        group.ManagedFolders = names.Select(name => new ManagedFolder { Name = name }).ToList();
        return group;
    }

    private static FolderNames Names(
        string serverBackup = "Záloha", string current = "Aktuální", string working = "Pracovní", string backup = "Záloha", string archive = "Archiv") =>
        new() { ServerBackup = serverBackup, Current = current, Working = working, Backup = backup, Archive = archive };
}

/// <summary>The errors of the settings and the default folder names are in the language of the application.</summary>
[Collection(CultureCollection.Name)]
public sealed class AppSettingsLanguageTests : CultureTestBase
{
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("cs")]
    public void Validate_ErrorsAreInLanguageOfApplication(string language)
    {
        var appLanguage = AppLanguage.FromCode(language)!;
        LanguageSelector.Apply(appLanguage);
        var settings = new AppSettings { Groups = [new FolderGroup { Name = "UKÁZKA 1", PcRoot = @"D:\Úkoly\UKÁZKA 1" }] };

        var errors = settings.Validate(new FakeDriveLookup());

        var texts = ResourceTexts.Read(language);
        Assert.Equal(string.Format(appLanguage.Culture, texts[nameof(Strings.Settings_Error_ServerRootNotFull)], "UKÁZKA 1"), Assert.Single(errors));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("cs")]
    public void Validate_ErrorsOfTemporaryModeAreInLanguageOfApplication(string language)
    {
        var appLanguage = AppLanguage.FromCode(language)!;
        LanguageSelector.Apply(appLanguage);
        var settings = new AppSettings
        {
            WorkingFoldersOnNas = true,
            Groups = [new FolderGroup { Name = "UKÁZKA 1", ServerRoot = @"\\server\Sklep\UKÁZKA 1", PcRoot = @"\\server\Data\UKÁZKA 1" }],
        };

        var errors = settings.Validate(new FakeDriveLookup());

        var texts = ResourceTexts.Read(language);
        Assert.Equal(
            string.Format(appLanguage.Culture, texts[nameof(Strings.Settings_Error_WorkingRootOnServer)], "UKÁZKA 1", @"\\server\Data\UKÁZKA 1", "server", "UKÁZKA 1"),
            Assert.Single(errors));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("cs")]
    public void DefaultFolderNames_AreTheTextsOfTheLanguageAndValid(string language)
    {
        var names = FolderNames.Defaults(AppLanguage.FromCode(language)!);

        var texts = ResourceTexts.Read(language);
        Assert.Equal(texts[nameof(Strings.Folder_ServerBackup)], names.ServerBackup);
        Assert.Equal(texts[nameof(Strings.Folder_Current)], names.Current);
        Assert.Equal(texts[nameof(Strings.Folder_Working)], names.Working);
        Assert.Equal(texts[nameof(Strings.Folder_Backup)], names.Backup);
        Assert.Equal(texts[nameof(Strings.Folder_Archive)], names.Archive);
        Assert.Empty(new AppSettings { FolderNames = names }.Validate(new FakeDriveLookup()));
    }

    [Fact]
    public void DefaultFolderNames_AsInTheAssignment()
    {
        Assert.Equal(new[] { "Záloha", "Aktuální", "Pracovní", "Záloha", "Archiv" }, All(FolderNames.Defaults(AppLanguage.Czech)));
        Assert.Equal(new[] { "Backup", "Current", "Working", "Backup", "Archive" }, All(FolderNames.Defaults(AppLanguage.English)));
        Assert.Equal(new[] { "Sicherung", "Aktuell", "Arbeit", "Sicherung", "Archiv" }, All(FolderNames.Defaults(AppLanguage.German)));

        static string[] All(FolderNames names) => [names.ServerBackup, names.Current, names.Working, names.Backup, names.Archive];
    }
}

public sealed class SyncStateDataTests
{
    [Fact]
    public void Get_CreatesEmptyStateOnce()
    {
        var state = new SyncStateData();
        var id = Guid.NewGuid();

        var first = state.Get(id);
        first.BaseHash = "ABC";

        Assert.Same(first, state.Get(id));
        Assert.False(first.HasBase);
    }

    [Fact]
    public void HasBase_NeedsHashTimeAndLength()
    {
        var file = new FileSyncState { BaseHash = "ABC", ServerLastWriteUtc = DateTime.UtcNow };
        Assert.False(file.HasBase);

        file.ServerLength = 42;
        Assert.True(file.HasBase);
    }

    [Fact]
    public void RemoveUnknown_KeepsOnlyKnownFilesAndFolders()
    {
        var state = new SyncStateData();
        var kept = Guid.NewGuid();
        var removed = Guid.NewGuid();
        var keptFolder = Guid.NewGuid();
        var removedFolder = Guid.NewGuid();
        state.Get(kept);
        state.Get(removed);
        state.GetFolder(keptFolder);
        state.GetFolder(removedFolder);

        state.RemoveUnknown([kept, keptFolder]);

        Assert.Equal(new[] { kept }, state.Files.Keys);
        Assert.Equal(new[] { keptFolder }, state.Folders.Keys);
    }

    [Fact]
    public void KnownIds_AreTheFilesAndManagedFoldersOfAllGroups()
    {
        var first = new FolderGroup { Files = [new TrackedFile(), new TrackedFile { IsActive = false }], ManagedFolders = [new ManagedFolder()] };
        var second = new FolderGroup { ManagedFolders = [new ManagedFolder(), new ManagedFolder()] };
        var settings = new AppSettings { Groups = [first, second] };

        var expected = new[] { first.Files[0].Id, first.Files[1].Id, first.ManagedFolders[0].Id, second.ManagedFolders[0].Id, second.ManagedFolders[1].Id };
        Assert.Equal(expected.Order(), SyncStateData.KnownIds(settings).Order());
    }

    [Fact]
    public void GetFolder_CreatesEmptyStateOnceAndFindFolderAddsNothing()
    {
        var state = new SyncStateData();
        var id = Guid.NewGuid();

        Assert.Null(state.FindFolder(id));
        Assert.Empty(state.Folders);
        var folder = state.GetFolder(id);

        Assert.Same(folder, state.GetFolder(id));
        Assert.Same(folder, state.FindFolder(id));
        Assert.Empty(folder.Files);
    }

    [Fact]
    public void FolderBaseline_IsFoundWithoutCaseAndOnlyWhenComplete()
    {
        var folder = new FolderSyncState();
        folder.Files[@"Fotky\Rozcestí.jpg"] = Baseline();
        folder.Files["Neúplný.pdf"] = Baseline();
        folder.Files["Neúplný.pdf"].PcLength = null;

        Assert.NotNull(folder.Find(@"FOTKY\rozcestí.JPG"));
        Assert.Null(folder.Find("Neúplný.pdf"));
        Assert.Null(folder.Find("Jiný.pdf"));
    }

    [Theory]
    [InlineData(nameof(FolderFileBaseline.ServerLastWriteUtc))]
    [InlineData(nameof(FolderFileBaseline.ServerLength))]
    [InlineData(nameof(FolderFileBaseline.PcLastWriteUtc))]
    [InlineData(nameof(FolderFileBaseline.PcLength))]
    [InlineData(nameof(FolderFileBaseline.Hash))]
    public void FolderBaseline_WithoutAnyValue_IsNotComplete(string property)
    {
        var baseline = Baseline();
        Assert.True(baseline.IsComplete);

        typeof(FolderFileBaseline).GetProperty(property)!.SetValue(baseline, null);

        Assert.False(baseline.IsComplete);
    }

    [Fact]
    public void NewState_IsVersionThree() => Assert.Equal(3, new SyncStateData().SchemaVersion);

    private static FolderFileBaseline Baseline() => new()
    {
        ServerLastWriteUtc = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc),
        ServerLength = 1200,
        PcLastWriteUtc = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc),
        PcLength = 1200,
        Hash = "ABC",
    };
}

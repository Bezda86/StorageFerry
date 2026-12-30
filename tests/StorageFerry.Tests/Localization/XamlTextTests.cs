// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Localization;

/// <summary>
/// No text for the user is written directly in XAML; all of them come from Strings*.resx (CLAUDE.md, Jazyky UI).
/// </summary>
public sealed class XamlTextTests
{
    [Fact]
    public void XamlOfApplicationHasNoHardcodedText()
    {
        var files = Repository.XamlFiles();
        Assert.Contains(files, file => Path.GetFileName(file) == "MainWindow.xaml");

        var findings = files
            .SelectMany(file => XamlTextScanner.Scan(File.ReadAllText(file), Path.GetRelativePath(Repository.Root, file)))
            .ToList();

        Assert.True(
            findings.Count == 0,
            "Texts written directly in XAML; take them from Strings*.resx:" + Environment.NewLine + string.Join(Environment.NewLine, findings));
    }

    [Theory]
    [InlineData("""<TextBlock Text="Hello" />""")]
    [InlineData("""<TextBlock>Hello</TextBlock>""")]
    [InlineData("""<TextBlock><Run>Hello</Run></TextBlock>""")]
    [InlineData("""<TextBlock><Run Text="Hello" /></TextBlock>""")]
    [InlineData("""<Button Content="Save" />""")]
    [InlineData("""<Button ToolTip="Saves the file." />""")]
    [InlineData("""<Button><Button.Content>Save</Button.Content></Button>""")]
    [InlineData("""<Button Content="{}{Save}" />""")]
    [InlineData("""<GroupBox Header="Files" />""")]
    [InlineData("""<Window Title="Settings" />""")]
    [InlineData("""<TextBlock AutomationProperties.Name="Status" />""")]
    [InlineData("""<TextBlock Text="{Binding Count, StringFormat='{}{0} files'}" />""")]
    [InlineData("""<TextBlock Text="{Binding Count, StringFormat=Files: {0}}" />""")]
    [InlineData("""<TextBlock Text="{Binding Name, FallbackValue=Unknown}" />""")]
    [InlineData("""<TextBlock Text="{Binding Name, TargetNullValue='None'}" />""")]
    [InlineData("""<ContentControl ContentStringFormat="{}{0} files" />""")]
    [InlineData("""<TextBlock><TextBlock.Text><Binding Path="Name" FallbackValue="Unknown" /></TextBlock.Text></TextBlock>""")]
    [InlineData("""<TextBlock><TextBlock.Text><MultiBinding StringFormat="{}{0} of {1}"><Binding Path="Done" /><Binding Path="All" /></MultiBinding></TextBlock.Text></TextBlock>""")]
    [InlineData("""<Grid.Resources><Style TargetType="Button"><Setter Property="Content" Value="Save" /></Style></Grid.Resources>""")]
    [InlineData("""<Grid.Resources><Style TargetType="Button"><Setter Property="ToolTip"><Setter.Value>Saves the file.</Setter.Value></Setter></Style></Grid.Resources>""")]
    [InlineData("""<Grid.Resources><sys:String x:Key="Greeting">Hello</sys:String></Grid.Resources>""")]
    public void ScannerFindsHardcodedText(string snippet) => Assert.Single(ScanSnippet(snippet));

    [Theory]
    [InlineData("""<TextBlock Text="{x:Static l:Strings.Main_Settings}" />""")]
    [InlineData("""<Button Content="{x:Static l:Strings.Main_Settings}" ToolTip="{Binding SettingsToolTip, Mode=OneWay}" />""")]
    [InlineData("""<StackPanel><Button Content="…" /><TextBlock Text="·" /><TextBlock Text="✓" /><TextBlock Text="!" /><TextBlock Text="✗" /></StackPanel>""")]
    [InlineData("""<Grid.Resources><Style TargetType="Button"><Setter Property="Content" Value="…" /></Style></Grid.Resources>""")]
    [InlineData("""<TextBlock d:Text="Sample text" Text="{Binding Message, Mode=OneWay}" />""")]
    [InlineData("""<TextBlock Text="{Binding Time, StringFormat={}{0:HH:mm}}" />""")]
    [InlineData("""<TextBlock Text="{Binding Time, StringFormat='{}{0:d. M. yyyy}'}" />""")]
    [InlineData("""<TextBlock Text="{Binding Size, StringFormat=N0}" />""")]
    [InlineData("""<TextBlock Text="{Binding Count, StringFormat={x:Static l:Strings.Main_Settings}}" />""")]
    [InlineData("""<Border Visibility="{Binding IsBusy, Converter={StaticResource BoolToVisibility}, FallbackValue=Collapsed}" />""")]
    [InlineData("""<Border><Border.Visibility><Binding Path="IsBusy" FallbackValue="Collapsed" /></Border.Visibility></Border>""")]
    [InlineData("""<TextBlock FontFamily="Segoe UI" Foreground="#5F5E5A" Tag="Sample" Text="{Binding Message}" />""")]
    [InlineData("""<!-- Texts for the user come from Strings.resx. --><TextBlock Text="{Binding Message}" />""")]
    public void ScannerAcceptsResourcesSymbolsAndDesignerTexts(string snippet) => Assert.Empty(ScanSnippet(snippet));

    private static IReadOnlyList<string> ScanSnippet(string snippet) => XamlTextScanner.Scan(
        $"""
        <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
              xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
              xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
              xmlns:sys="clr-namespace:System;assembly=System.Runtime"
              mc:Ignorable="d">
          {snippet}
        </Grid>
        """,
        "Snippet.xaml");
}

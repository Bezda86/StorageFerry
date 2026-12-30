// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace StorageFerry.Tests.TestSupport;

/// <summary>
/// Finds texts for the user written directly in XAML instead of taken from Strings*.resx (CLAUDE.md, Jazyky UI):
/// literal values of text properties (Content, Text, Header, ToolTip, Title, …) also in a Setter, text inside elements
/// (TextBlock, Run, …) and texts carried by bindings (StringFormat outside its placeholders, FallbackValue and
/// TargetNullValue of a text property). Attributes of the designer (d:, mc:) and symbols without letters
/// (…, ·, ✓, !, ✗) are ignored.
/// </summary>
internal static class XamlTextScanner
{
    private static readonly XNamespace Designer = "http://schemas.microsoft.com/expression/blend/2008";
    private static readonly XNamespace MarkupCompatibility = "http://schemas.openxmlformats.org/markup-compatibility/2006";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    /// <summary>Properties the user reads as text, also with an owner type (Button.Content).</summary>
    private static readonly HashSet<string> TextProperties =
    [
        "Content", "Text", "Header", "ToolTip", "Title",
        "ToolTipService.ToolTip", "AutomationProperties.Name", "AutomationProperties.HelpText",
    ];

    /// <summary>Format strings: the user reads their text outside the placeholders.</summary>
    private static readonly HashSet<string> FormatProperties =
        ["StringFormat", "ContentStringFormat", "HeaderStringFormat", "ItemStringFormat"];

    /// <summary>Values a binding shows instead of the bound value.</summary>
    private static readonly HashSet<string> FallbackProperties = ["FallbackValue", "TargetNullValue"];

    private static readonly HashSet<string> BindingElements = ["Binding", "MultiBinding", "PriorityBinding"];

    /// <summary>Hardcoded texts of the XAML document, each as "file:line: property: text".</summary>
    public static IReadOnlyList<string> Scan(string xaml, string file)
    {
        var document = XDocument.Parse(xaml, LoadOptions.SetLineInfo);
        var findings = new List<string>();

        foreach (var element in document.Descendants())
        {
            foreach (var attribute in element.Attributes())
            {
                if (attribute.IsNamespaceDeclaration || IsIgnoredNamespace(attribute.Name.Namespace))
                    continue;

                foreach (var text in TextsOfAttribute(element, attribute))
                    findings.Add($"{file}:{Line(attribute)}: {element.Name.LocalName}.{attribute.Name.LocalName}: {text}");
            }

            if (element.Name == Xaml + "Code")
                continue;

            foreach (var text in element.Nodes().OfType<XText>().Where(node => HasLetter(node.Value)))
                findings.Add($"{file}:{Line(text)}: text in {element.Name.LocalName}: {text.Value.Trim()}");
        }

        return findings;
    }

    private static List<string> TextsOfAttribute(XElement element, XAttribute attribute)
    {
        var texts = new List<string>();
        var name = attribute.Name.LocalName;

        if (BindingElements.Contains(element.Name.LocalName))
        {
            // <Binding Path="…" StringFormat="…" FallbackValue="…" /> written as an element
            if (FormatProperties.Contains(name))
                AddFormatText(attribute.Value, texts);
            else if (FallbackProperties.Contains(name) && IsTextProperty(BoundProperty(element)))
                AddLiteralText(attribute.Value, texts);
        }
        else if (element.Name.LocalName == "Setter" && name == "Value")
        {
            // <Setter Property="Content" Value="…" />
            AddTextsOfValue(element.Attribute("Property")?.Value ?? string.Empty, attribute.Value, texts);
        }
        else
        {
            AddTextsOfValue(name, attribute.Value, texts);
        }

        return texts;
    }

    /// <summary>Texts in the value of a property: a literal, or the texts a markup extension such as {Binding} carries.</summary>
    private static void AddTextsOfValue(string property, string value, List<string> texts)
    {
        if (IsMarkupExtension(value))
        {
            foreach (var (name, argument) in MarkupArguments(value))
            {
                if (FormatProperties.Contains(name))
                    AddFormatText(argument, texts);
                else if (FallbackProperties.Contains(name) && IsTextProperty(property))
                    AddLiteralText(argument, texts);
            }
        }
        else if (FormatProperties.Contains(LastPart(property)))
        {
            AddFormatText(value, texts);
        }
        else if (IsTextProperty(property))
        {
            AddLiteralText(value, texts);
        }
    }

    private static void AddLiteralText(string value, List<string> texts)
    {
        if (IsMarkupExtension(value))
            return;

        var text = Unescape(value);
        if (HasLetter(text))
            texts.Add(text);
    }

    private static void AddFormatText(string format, List<string> texts)
    {
        if (IsMarkupExtension(format))
            return;

        // Without braces the format applies to the value itself (N0, HH:mm) and is no text for the user.
        var text = Unescape(format);
        if (!text.Contains('{'))
            return;

        var outsidePlaceholders = FormatPlaceholders.Pattern().Replace(text.Replace("{{", "").Replace("}}", ""), string.Empty);
        if (HasLetter(outsidePlaceholders))
            texts.Add(text);
    }

    /// <summary>
    /// Named arguments of a markup extension: {Binding Count, StringFormat='{}{0} files', Converter={StaticResource X}}
    /// gives ("", Count), (StringFormat, {}{0} files) and (Converter, {StaticResource X}). Quotes are removed,
    /// a backslash escapes the next character, nested extensions stay whole.
    /// </summary>
    private static List<(string Name, string Value)> MarkupArguments(string markup)
    {
        var arguments = new List<(string Name, string Value)>();
        var current = new StringBuilder();
        string? currentName = null;
        var depth = 0;
        var atValueStart = true;

        // Skip "{" and the name of the extension.
        var index = 1;
        while (index < markup.Length && !char.IsWhiteSpace(markup[index]) && markup[index] is not (',' or '}'))
            index++;

        for (; index < markup.Length; index++)
        {
            var c = markup[index];
            if (atValueStart && char.IsWhiteSpace(c))
                continue;

            if (atValueStart && c is '\'' or '"')
            {
                for (index++; index < markup.Length && markup[index] != c; index++)
                {
                    if (markup[index] == '\\' && index + 1 < markup.Length)
                        index++;
                    current.Append(markup[index]);
                }

                atValueStart = false;
                continue;
            }

            atValueStart = false;
            if (c == '\\' && index + 1 < markup.Length)
            {
                current.Append(markup[++index]);
            }
            else if (c == '{')
            {
                depth++;
                current.Append(c);
            }
            else if (c == '}' && depth == 0)
            {
                break;
            }
            else if (c == '}')
            {
                depth--;
                current.Append(c);
            }
            else if (c == ',' && depth == 0)
            {
                arguments.Add((currentName ?? string.Empty, current.ToString().Trim()));
                currentName = null;
                current.Clear();
                atValueStart = true;
            }
            else if (c == '=' && depth == 0 && currentName is null)
            {
                currentName = current.ToString().Trim();
                current.Clear();
                atValueStart = true;
            }
            else
            {
                current.Append(c);
            }
        }

        if (currentName is not null || current.Length > 0)
            arguments.Add((currentName ?? string.Empty, current.ToString().Trim()));

        return arguments;
    }

    /// <summary>The property a Binding element sets: its property element (TextBlock.Text) or the Property of a Setter.</summary>
    private static string BoundProperty(XElement binding)
    {
        foreach (var ancestor in binding.Ancestors())
        {
            if (BindingElements.Contains(ancestor.Name.LocalName))
                continue;

            if (ancestor.Name.LocalName == "Setter.Value")
                return ancestor.Parent?.Attribute("Property")?.Value ?? string.Empty;

            return ancestor.Name.LocalName.Contains('.') ? ancestor.Name.LocalName : string.Empty;
        }

        return string.Empty;
    }

    private static bool IsTextProperty(string property) =>
        TextProperties.Contains(property) || TextProperties.Contains(LastPart(property));

    private static string LastPart(string property) => property[(property.LastIndexOf('.') + 1)..];

    /// <summary>{Binding …}, {x:Static …}; a value starting with the escape {} is a literal.</summary>
    private static bool IsMarkupExtension(string value) => value.StartsWith('{') && !value.StartsWith("{}", StringComparison.Ordinal);

    private static string Unescape(string value) => value.StartsWith("{}", StringComparison.Ordinal) ? value[2..] : value;

    private static bool HasLetter(string text) => text.Any(char.IsLetter);

    private static bool IsIgnoredNamespace(XNamespace ns) => ns == Designer || ns == MarkupCompatibility || ns == Xaml;

    private static int Line(XObject node) => node is IXmlLineInfo info && info.HasLineInfo() ? info.LineNumber : 0;
}

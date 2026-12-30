// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.IO.Compression;
using System.Text;
using System.Xml;

namespace StorageFerry.Core.Services;

/// <summary>
/// Reads the document property Subject, which marks the version of a file (reference: DocumentInfoReader). Formats ODF
/// (ods, odt, odg, odp) and Office Open XML (xlsx, xlsm, docx, docm, pptx); other files – TXT and labels of P-touch
/// (.lbx) among them – have no version and are not opened at all: the extension decides, as in the reference.
/// </summary>
public static class DocumentInfoReader
{
    /// <summary>The part with the properties is small; a bigger one is not read (a damaged or strange file).</summary>
    private const long MaxPropertiesLength = 1024 * 1024;

    /// <summary>
    /// The most that is read from the file. .NET reads the whole list of the items of a ZIP before it finds one of them: a
    /// million items are 90 MB, over the VPN more than the time limit of a read, and the server then looks unavailable
    /// (docs/rozbor_m4c.md, 11, answer 7). 2 MB are enough for a document with 20 000 pictures; the usual ones need about 5 kB.
    /// </summary>
    private const long MaxRead = 2 * 1024 * 1024;

    /// <summary>The deepest level of the properties that is read; the usual ones have three.</summary>
    private const int MaxPropertiesDepth = 32;

    /// <summary>A longer Subject is shortened: it is a version for the table and the windows, not a text.</summary>
    private const int MaxSubjectLength = 100;

    private const string DublinCore = "http://purl.org/dc/elements/1.1/";

    /// <summary>
    /// Anyone who writes to the server can forge a document (docs/bezpecnost.md, finding 2): no document type – so no
    /// entities that grow and nothing read from elsewhere – and a limit of the length.
    /// </summary>
    private static readonly XmlReaderSettings PropertiesSettings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = MaxPropertiesLength,
        IgnoreWhitespace = true,
    };

    /// <summary>The file has a format whose Subject can be read.</summary>
    public static bool HasSubject(string path) => PropertiesEntry(path) is not null;

    /// <summary>
    /// The Subject of the document, or null: another format or no Subject. When the document cannot be read (not a ZIP,
    /// damaged, being saved, locked, gone, too long a list of items), the error comes out: the check then shows no version
    /// and does not remember the answer, so the next check reads it again (docs/rozbor_m3.md, 22.8). The file is read with
    /// shared access (CLAUDE.md, rule 4); of the ZIP only its directory and the small part with the properties, not the
    /// whole document and never more than <see cref="MaxRead"/> – that matters over the VPN. On a network path only with a
    /// time limit (rule 6). Somebody else wrote the Subject, so
    /// it is cleaned like the names from the locks (<see cref="ForeignText.Clean"/>) and shortened to 100 characters.
    /// </summary>
    public static string? ReadSubject(string path)
    {
        var entryName = PropertiesEntry(path);
        if (entryName is null)
            return null;

        using var stream = new CappedReadStream(FileOps.OpenShared(path), MaxRead);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var entry = zip.GetEntry(entryName);
        if (entry is null || entry.Length > MaxPropertiesLength)
            return null;

        using var entryStream = entry.Open();
        return ForeignText.Clean(ReadSubject(entryStream), MaxSubjectLength);
    }

    /// <summary>
    /// The text of the first dc:subject, or an empty one. The properties are read piece by piece, never as a whole tree:
    /// a tree of deeply nested elements takes minutes. They are read to their end, so damaged ones are an error.
    /// </summary>
    private static string ReadSubject(Stream properties)
    {
        using var reader = XmlReader.Create(properties, PropertiesSettings);
        var text = new StringBuilder();
        int? subject = null;
        var finished = false;
        while (reader.Read())
        {
            if (reader.Depth > MaxPropertiesDepth)
                throw new InvalidDataException("The properties of the document are nested too deep.");
            if (finished)
                continue;

            switch (reader.NodeType)
            {
                case XmlNodeType.Element when subject is null && reader.LocalName == "subject" && reader.NamespaceURI == DublinCore:
                    subject = reader.Depth;
                    finished = reader.IsEmptyElement;
                    break;
                case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace when subject is not null:
                    text.Append(reader.Value);
                    break;
                case XmlNodeType.EndElement:
                    finished = reader.Depth == subject;
                    break;
            }
        }

        return text.ToString();
    }

    private static string? PropertiesEntry(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".ods" or ".odt" or ".odg" or ".odp" => "meta.xml",
        ".xlsx" or ".xlsm" or ".docx" or ".docm" or ".pptx" => "docProps/core.xml",
        _ => null,
    };
}

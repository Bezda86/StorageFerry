// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using StorageFerry.Core.Services;
using StorageFerry.Tests.TestSupport;

namespace StorageFerry.Tests.Core;

/// <summary>Version from the document property Subject (reference: DocumentInfoReaderTests), only in a temporary folder.</summary>
public sealed class DocumentInfoReaderTests : IDisposable
{
    private const string OdfMeta =
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
        "<office:document-meta xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\">" +
        "<office:meta><dc:subject>{0}</dc:subject></office:meta></office:document-meta>";

    private const string OoxmlCore =
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
        "<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\">" +
        "<dc:subject>{0}</dc:subject></cp:coreProperties>";

    private readonly TempWorkspace _ws = new();

    public void Dispose() => _ws.Dispose();

    /// <summary>A document with the Subject in the part where its format keeps it.</summary>
    internal static void CreateDocument(string path, string subject)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var (entry, template) = extension is ".ods" or ".odt" or ".odg" or ".odp" ? ("meta.xml", OdfMeta) : ("docProps/core.xml", OoxmlCore);
        CreateZip(path, entry, template.Replace("{0}", subject, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Seznam.ods", "2.3")]
    [InlineData("Postup.odt", "verze 7")]
    [InlineData("Evidence klíčů.xlsx", "1.0")]
    [InlineData("Nabídky.xlsm", "2026-11")]
    [InlineData("Návod.docx", "3")]
    public void ReadsSubject(string name, string subject)
    {
        var path = Path.Combine(_ws.Pc, name);
        CreateDocument(path, subject);

        Assert.True(DocumentInfoReader.HasSubject(path));
        Assert.Equal(subject, DocumentInfoReader.ReadSubject(path));
    }

    [Fact]
    public void SubjectIsTrimmed()
    {
        var path = Path.Combine(_ws.Pc, "Seznam.ods");
        CreateDocument(path, "  2.3 ");

        Assert.Equal("2.3", DocumentInfoReader.ReadSubject(path));
    }

    [Fact]
    public void EmptySubject_IsNull()
    {
        var path = Path.Combine(_ws.Pc, "Seznam.ods");
        CreateDocument(path, " ");

        Assert.Null(DocumentInfoReader.ReadSubject(path));
    }

    // A document that cannot be read gives an error, not null: the check then shows no version and reads the document
    // again next time instead of remembering "no Subject" (docs/rozbor_m3.md, 22.8; the check: ServerCheckTests).

    [Fact]
    public void NotZip_Throws()
    {
        var path = Path.Combine(_ws.Pc, "Rozbitý.ods");
        File.WriteAllText(path, "tohle není zip");

        Assert.Throws<InvalidDataException>(() => DocumentInfoReader.ReadSubject(path));
    }

    [Fact]
    public void ZipWithoutProperties_IsNull()
    {
        var path = Path.Combine(_ws.Pc, "Seznam.ods");
        CreateZip(path, "content.xml", "<x/>");

        Assert.Null(DocumentInfoReader.ReadSubject(path));
    }

    [Fact]
    public void MissingFile_Throws() =>
        Assert.Throws<FileNotFoundException>(() => DocumentInfoReader.ReadSubject(Path.Combine(_ws.Pc, "Chybí.ods")));

    [Theory]
    [InlineData("Export.txt")]
    [InlineData("Seznam nářadí - záznam změn.txt")]
    [InlineData("Štítek románu.lbx")]
    public void FilesWithoutVersion_AreNotOpenedEvenWhenTheyAreZip(string name)
    {
        // A label of P-touch is a ZIP too; it has no version, the extension decides as in the reference (30 November 2026).
        var path = Path.Combine(_ws.Pc, name);
        CreateZip(path, "meta.xml", OdfMeta.Replace("{0}", "9", StringComparison.Ordinal));

        Assert.False(DocumentInfoReader.HasSubject(path));
        Assert.Null(DocumentInfoReader.ReadSubject(path));
    }

    [Fact]
    public void FileOpenForWritingByOthers_IsRead()
    {
        var path = Path.Combine(_ws.Server, "Seznam.ods");
        CreateDocument(path, "2.3");
        // Like a colleague who has the file open and lets others read it (CLAUDE.md, rule 4).
        using var colleague = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);

        Assert.Equal("2.3", DocumentInfoReader.ReadSubject(path));
    }

    [Fact]
    public void FileLockedWithoutSharing_Throws()
    {
        var path = Path.Combine(_ws.Server, "Seznam.ods");
        CreateDocument(path, "2.3");
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Assert.Throws<IOException>(() => DocumentInfoReader.ReadSubject(path));
    }

    // Documents of a colleague may be forged: a small file must not keep the check busy (docs/bezpecnost.md, finding 2).

    /// <summary>The properties as LibreOffice 26.8 and Excel write them, whole – a usual document gives the same Subject as before the limits.</summary>
    [Theory]
    [InlineData("Seznam.ods", "meta.xml", """
        <?xml version="1.0" encoding="UTF-8"?>
        <office:document-meta xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:ooo="http://openoffice.org/2004/office" xmlns:xlink="http://www.w3.org/1999/xlink" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:meta="urn:oasis:names:tc:opendocument:xmlns:meta:1.0" xmlns:grddl="http://www.w3.org/2003/g/data-view#" office:version="1.4"><office:meta><dc:title>Seznam</dc:title><dc:description>Poznámka</dc:description><dc:subject>verze 7 – říjen &amp; „nová“ &lt;b&gt;</dc:subject><meta:keyword>sklep</meta:keyword><meta:document-statistic meta:table-count="1" meta:cell-count="1" meta:object-count="0"/><meta:user-defined meta:name="Info 1"/><meta:generator>LibreOffice/26.8.3.1$Windows_X86_64</meta:generator></office:meta></office:document-meta>
        """, "verze 7 – říjen & „nová“ <b>")]
    [InlineData("Karty.xlsx", "docProps/core.xml", """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:dcterms="http://purl.org/dc/terms/" xmlns:dcmitype="http://purl.org/dc/dcmitype/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"><dc:title></dc:title><dc:subject>1.0</dc:subject><dc:creator>Jan Novák</dc:creator><cp:lastModifiedBy>Jan Novák</cp:lastModifiedBy><dcterms:created xsi:type="dcterms:W3CDTF">2026-12-24T15:52:22Z</dcterms:created><dcterms:modified xsi:type="dcterms:W3CDTF">2026-12-24T15:52:23Z</dcterms:modified></cp:coreProperties>
        """, "1.0")]
    [InlineData("Bez.xlsx", "docProps/core.xml", """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties" xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:subject/><dc:creator>Jan Novák</dc:creator></cp:coreProperties>
        """, null)]
    [InlineData("Rozdělený.ods", "meta.xml", """<m xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:subject>2<!-- x -->.<![CDATA[3]]><b> beta</b></dc:subject><dc:subject>9</dc:subject></m>""", "2.3 beta")]
    public void SubjectOfWholeProperties(string name, string entry, string properties, string? subject)
    {
        var path = Path.Combine(_ws.Pc, name);
        CreateZip(path, entry, properties);

        Assert.Equal(subject, DocumentInfoReader.ReadSubject(path));
    }

    /// <summary>40 000 levels are 2 kB in the ZIP; a whole tree of them took seconds, more levels minutes.</summary>
    [Fact]
    public void DeeplyNestedProperties_AreRefused()
    {
        var path = Path.Combine(_ws.Server, "Podvržený.ods");
        CreateDeeplyNested(path, 40_000);

        Assert.Throws<InvalidDataException>(() => DocumentInfoReader.ReadSubject(path));
    }

    /// <summary>
    /// The list of the items is read whole before the properties are found: the limit ends it after 2 MB
    /// (docs/rozbor_m4c.md, 11, answer 7). The Subject is there, so without the limit it would be read.
    /// </summary>
    [Fact]
    public void TooLongAListOfItems_IsRefused()
    {
        var path = Path.Combine(_ws.Server, "Podvržený.ods");
        CreateWithPictures(path, 30_000);

        Assert.Throws<InvalidDataException>(() => DocumentInfoReader.ReadSubject(path));
    }

    /// <summary>A large document of a colleague: thousands of pictures and properties of nearly 1 MB.</summary>
    [Fact]
    public void LargeDocument_GivesItsSubject()
    {
        var path = Path.Combine(_ws.Server, "Katalog.ods");
        CreateWithPictures(path, 10_000, description: Convert.ToHexString(RandomNumberGenerator.GetBytes(450_000)));

        Assert.Equal("2.3", DocumentInfoReader.ReadSubject(path));
    }

    /// <summary>
    /// Packed data may be long and give nothing: here 3 MB of empty blocks in front of properties of a few bytes. The
    /// limit counts what is read from the file, so it ends this too.
    /// </summary>
    [Fact]
    public void PackedPropertiesOfEmptyBlocks_AreRefused()
    {
        var path = Path.Combine(_ws.Server, "Podvržený.ods");
        var properties = Encoding.UTF8.GetBytes(OdfMeta.Replace("{0}", "2.3", StringComparison.Ordinal));
        CreateWithEmptyBlocks(path, properties, blocks: 10);
        Assert.Equal("2.3", DocumentInfoReader.ReadSubject(path));

        CreateWithEmptyBlocks(path, properties, blocks: 600_000);
        Assert.Throws<InvalidDataException>(() => DocumentInfoReader.ReadSubject(path));
    }

    /// <summary>A document type could grow the Subject to millions of characters; no format of documents uses it.</summary>
    [Fact]
    public void PropertiesWithADocumentType_AreRefused()
    {
        var path = Path.Combine(_ws.Server, "Podvržený.ods");
        CreateZip(path, "meta.xml", """<!DOCTYPE m [<!ENTITY a "2.3">]><m xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:subject>&a;</dc:subject></m>""");

        Assert.Throws<XmlException>(() => DocumentInfoReader.ReadSubject(path));
    }

    [Theory]
    [InlineData(100, "", 100)]
    [InlineData(101, "", 100)]
    [InlineData(500_000, "", 100)]
    [InlineData(99, "🔧 oprava", 99)]
    [InlineData(98, "🔧 oprava", 100)]
    public void LongSubject_IsShortenedTo100Characters(int count, string end, int length)
    {
        var path = Path.Combine(_ws.Server, "Seznam.ods");
        var subject = new string('x', count) + end;
        CreateDocument(path, "  " + subject);

        Assert.Equal(subject[..length], DocumentInfoReader.ReadSubject(path));
    }

    /// <summary>
    /// The Subject gets to the window and to the log like the names from the locks: without control characters and without
    /// the characters that change the direction of writing (the assignment of 26 December 2026).
    /// </summary>
    [Theory]
    [InlineData("2.3\u202E beta", "2.3 beta")]
    [InlineData("\u200F\u20672.3\u2069 ", "2.3")]
    [InlineData("2.3\u061C\u2028\u0085", "2.3")]
    [InlineData("2.3 \nOK", "2.3 OK")]
    [InlineData("\t\u202B\n", null)]
    public void Subject_IsCleanedLikeTheNamesOfLocks(string subject, string? clean)
    {
        var path = Path.Combine(_ws.Server, "Seznam.ods");
        CreateDocument(path, subject);

        Assert.Equal(clean, DocumentInfoReader.ReadSubject(path));
    }

    /// <summary>The characters left out do not count into the 100.</summary>
    [Fact]
    public void Subject_IsCleanedBeforeItIsShortened()
    {
        var path = Path.Combine(_ws.Server, "Seznam.ods");
        CreateDocument(path, new string('\u202E', 500) + "2.3");

        Assert.Equal("2.3", DocumentInfoReader.ReadSubject(path));
    }

    /// <summary>A small document whose properties are nested many times, with a Subject behind them.</summary>
    internal static void CreateDeeplyNested(string path, int levels)
    {
        var nested = new StringBuilder(levels * 7).Insert(0, "<a>", levels).Insert(levels * 3, "</a>", levels);
        CreateZip(path, "meta.xml", $"""<m xmlns:dc="http://purl.org/dc/elements/1.1/">{nested}<dc:subject>2.3</dc:subject></m>""");
    }

    /// <summary>A document with the Subject 2.3 and many empty items named like the pictures of LibreOffice.</summary>
    internal static void CreateWithPictures(string path, int count, string description = "")
    {
        CreateZip(path, "meta.xml", $"""<m xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:description>{description}</dc:description><dc:subject>2.3</dc:subject></m>""");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Update);
        for (var number = 0; number < count; number++)
            zip.CreateEntry($"Originals/10000201000002D0000001E0{number:X8}.png");
    }

    /// <summary>
    /// A document whose packed properties begin with empty blocks of 5 bytes. No program packs so: the item is saved as it
    /// is and its record in the list is then changed to a packed one with the real length.
    /// </summary>
    private static void CreateWithEmptyBlocks(string path, byte[] properties, int blocks)
    {
        File.Delete(path);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        using (var item = zip.CreateEntry("meta.xml", CompressionLevel.NoCompression).Open())
        {
            var empty = Enumerable.Repeat(new byte[] { 0, 0, 0, 0xFF, 0xFF }, blocks).SelectMany(block => block).ToArray();
            item.Write(empty);
            using var packed = new DeflateStream(item, CompressionLevel.Fastest);
            packed.Write(properties);
        }

        var file = File.ReadAllBytes(path);
        var record = file.AsSpan().LastIndexOf("PK\u0001\u0002"u8);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(record + 10), 8);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(record + 24), (uint)properties.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(record + 16), Crc32(properties));
        File.WriteAllBytes(path, file);
    }

    private static uint Crc32(byte[] data)
    {
        var crc = uint.MaxValue;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }
        return ~crc;
    }

    private static void CreateZip(string path, string entryName, string content)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        var entry = zip.CreateEntry(entryName);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(content);
    }
}

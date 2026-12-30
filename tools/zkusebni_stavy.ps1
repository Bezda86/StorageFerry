# Copyright (C) 2026 Bezda86
# SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

#Requires -Version 5.1

<#
.SYNOPSIS
    Zkušební složky se všemi stavy StorageFerry (M2 až M4c) – jen v nové prázdné složce na místním disku.

.DESCRIPTION
    Založí ve složce -Slozka simulovaný server, pracovní složky a zkušební složku dat (settings.json a state.json
    ve verzi 3 s výchozími body), takže StorageFerry spuštěný s --data ukáže všechny stavy, i ty, které potřebují
    stažení (M3), a spravované složky Labels, Originals, Nabídky, Fotky a Podklady (M3b, docs/rozbor_m3b.md, 19.1)
    s malými skutečnými obrázky JPG a PNG a soubory PDF. Složka nas v ní zastupuje NAS s kopiemi pro první
    Synchronizovat teď (M4, docs/rozbor_m4.md, 16.1); v přechodném režimu není, tam se na NAS nesynchronizuje.
    Mimo tuto složku nic nezapisuje: skutečnou složku dat %APPDATA%\StorageFerry ani skutečný server a NAS nečte
    a nemění. Jen s -SlozkaNas zapíše kopie pro NAS do té jedné složky na skutečném NAS. Nedostupný server a NAS
    míří na adresy 192.0.2.1 a 192.0.2.2 z rozsahu pro dokumentaci (RFC 5737), které nepatří žádnému počítači
    a nikdy neodpoví (docs/rozbor_m2.md, oddíl 15.1).
    S -Odkazy založí místo toho tři skupiny s odkazy na místě některých složek (M4b, docs/rozbor_m4b.md, 8.1),
    s -Zabezpeceni skupinu Zabezpečení se soubory, které se nepřenášejí, a s hromadnou změnou (M4c,
    docs/rozbor_m4c.md, 8.1).

.PARAMETER Slozka
    Nová nebo prázdná složka na místním disku, např. C:\Test\M4. S -OveritJinam složka připravená s -Odkazy.

.PARAMETER SlozkaNas
    Nová nebo prázdná složka na skutečném NAS, např. U:\Kopie\M4-zkouska, místo složky nas v -Slozka. Složka nad
    ní musí existovat. Nesmí to být kořen disku ani sdílené složky. S -PrechodnyRezim použít nejde.

.PARAMETER PrechodnyRezim
    Zkušební data v přechodném režimu (pracovní složky na NAS): texty s NAS a k tomu skupina s pracovními složkami
    na \\192.0.2.2\… (NAS nedostupný) se spravovanou složkou Výkresy.

.PARAMETER Odkazy
    Místo běžných stavů skupiny Odkazy server, Odkazy PC a Odkazy pracovní, ve kterých je na místě některých složek
    odkaz (spojení složek). Všechny odkazy vedou do složky jinam uvnitř -Slozka; skript si uloží seznam jejích souborů
    s otisky. Jde spojit s -PrechodnyRezim, s -SlozkaNas ne.

.PARAMETER Zabezpeceni
    Místo běžných stavů skupina Zabezpečení: složka Programy se soubory, které se nepřenášejí, složky Fotky a Výkresy
    s hromadnou změnou na serveru a na PC, složka Ikony se změnou pod mezí a Ceník.xlsx se značkou souboru z internetu.
    Programy jsou jen textové soubory s příponou programu a nic nespustí. Jde spojit s -PrechodnyRezim, nebo
    s -SlozkaNas; s -Odkazy ne.

.PARAMETER OveritJinam
    Po zkoušce s -Odkazy porovná složku jinam s uloženým seznamem: buď je beze změny, nebo vypíše, co v ní přibylo,
    chybí nebo se změnilo. Jen čte, ostatní přepínače se neberou v úvahu.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\zkusebni_stavy.ps1 -Slozka C:\Test\M4

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\zkusebni_stavy.ps1 -Slozka C:\Test\M4 -SlozkaNas "U:\Kopie\M4-zkouska"

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\zkusebni_stavy.ps1 -Slozka C:\Test\M4b -Odkazy

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\zkusebni_stavy.ps1 -Slozka C:\Test\M4b -OveritJinam

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\zkusebni_stavy.ps1 -Slozka C:\Test\M4c-zabezpeceni -Zabezpeceni
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string] $Slozka,

    [string] $SlozkaNas = '',

    [switch] $PrechodnyRezim,

    [switch] $Odkazy,

    [switch] $Zabezpeceni,

    [switch] $OveritJinam
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem, System.Drawing

$Utf8 = New-Object System.Text.UTF8Encoding $false

# Addresses of the range for documentation (RFC 5737): no computer has them, a check never gets an answer.
$UnreachableServer = '\\192.0.2.1\firma'
$UnreachableNas = '\\192.0.2.2\prace'

# Folder names as the Czech defaults of StorageFerry; they go to settings.json, so the language of the window does not matter.
$Names = [ordered]@{ ServerBackup = 'Záloha'; Current = 'Aktuální'; Working = 'Pracovní'; Backup = 'Záloha'; Archive = 'Archiv' }

# ---------------------------------------------------------------- Target folder

# Whether one of the folders is the other one or lies in it.
function Test-Overlap([string] $first, [string] $second) {
    $a = $first.TrimEnd('\') + '\'
    $b = $second.TrimEnd('\') + '\'
    return $a.StartsWith($b, [StringComparison]::OrdinalIgnoreCase) -or $b.StartsWith($a, [StringComparison]::OrdinalIgnoreCase)
}

function Assert-NotRealData([string] $full) {
    $realData = Join-Path $env:APPDATA 'StorageFerry'
    if (Test-Overlap $full $realData) {
        throw "Složka $full by zasáhla skutečná data StorageFerry ($realData). Zvolte jinou."
    }
}

function Assert-NewOrEmpty([string] $full) {
    if (Test-Path -LiteralPath $full) {
        if (-not (Test-Path -LiteralPath $full -PathType Container)) {
            throw "$full je soubor, ne složka."
        }
        if (@(Get-ChildItem -LiteralPath $full -Force).Count -gt 0) {
            throw "Složka $full není prázdná. Skript zapisuje jen do nové nebo prázdné složky."
        }
    }
}

function Get-TargetFolder([string] $path) {
    if (-not [System.IO.Path]::IsPathRooted($path) -or $path.StartsWith('\\')) {
        throw "Zadejte úplnou cestu ke složce na místním disku (např. C:\Test\M2), ne $path."
    }

    $full = [System.IO.Path]::GetFullPath($path).TrimEnd('\')
    if ($full.Length -lt 3 -or $full[1] -ne ':') {
        throw "Zadejte úplnou cestu ke složce na místním disku (např. C:\Test\M2), ne $path."
    }

    $drive = New-Object System.IO.DriveInfo ($full.Substring(0, 3))
    if ($drive.DriveType -ne [System.IO.DriveType]::Fixed) {
        throw "Složka $full není na místním pevném disku (typ jednotky: $($drive.DriveType)). Zkušební data patří jen na disk tohoto počítače."
    }

    Assert-NotRealData $full
    Assert-NewOrEmpty $full
    return $full
}

# The folder of -SlozkaNas on the real NAS. Only this one folder is created and written to: the folder above it has to
# exist, so a typing mistake creates nothing, and the root of a disk or of a shared folder is refused even when empty.
function Get-NasFolder([string] $path, [string] $target) {
    if ($path -notmatch '^([A-Za-z]:\\|\\\\[^\\?.][^\\]*\\[^\\]+)') {
        throw "Zadejte úplnou cestu ke složce na NAS (např. U:\Kopie\M4-zkouska), ne $path."
    }

    $full = [System.IO.Path]::GetFullPath($path).TrimEnd('\')
    if ($full -eq [System.IO.Path]::GetPathRoot($full + '\').TrimEnd('\')) {
        throw "$full je kořen disku nebo sdílené složky. Zvolte v něm novou složku, např. $full\M4-zkouska."
    }
    if (Test-Overlap $full $target) {
        throw "Složka na NAS ($full) a zkušební složka ($target) musí ležet mimo sebe."
    }
    Assert-NotRealData $full

    $above = Split-Path $full
    if (-not (Test-Path -LiteralPath $above -PathType Container)) {
        throw "Složka $above neexistuje nebo NAS neodpovídá. Skript na NAS vytvoří jen zkušební složku, ne složky nad ní."
    }
    Assert-NewOrEmpty $full
    return $full
}

# ---------------------------------------------------------------- Files

function New-Folder([string] $path) {
    New-Item -ItemType Directory -Force -Path $path | Out-Null
}

function Add-ZipEntry($zip, [string] $name, [string] $content, [bool] $stored = $false) {
    $level = if ($stored) { [System.IO.Compression.CompressionLevel]::NoCompression } else { [System.IO.Compression.CompressionLevel]::Optimal }
    $entry = $zip.CreateEntry($name, $level)
    $writer = New-Object System.IO.StreamWriter ($entry.Open(), $Utf8)
    try { $writer.Write($content) } finally { $writer.Dispose() }
}

function Escape-Xml([string] $text) { [System.Security.SecurityElement]::Escape($text) }

# A small spreadsheet of LibreOffice (ODF) with the Subject; LibreOffice opens it.
function New-Ods([string] $path, [string] $subject, [string] $text) {
    New-Folder (Split-Path $path)
    $zip = [System.IO.Compression.ZipFile]::Open($path, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        Add-ZipEntry $zip 'mimetype' 'application/vnd.oasis.opendocument.spreadsheet' $true
        Add-ZipEntry $zip 'META-INF/manifest.xml' ('<?xml version="1.0" encoding="UTF-8"?>' +
            '<manifest:manifest xmlns:manifest="urn:oasis:names:tc:opendocument:xmlns:manifest:1.0" manifest:version="1.2">' +
            '<manifest:file-entry manifest:full-path="/" manifest:version="1.2" manifest:media-type="application/vnd.oasis.opendocument.spreadsheet"/>' +
            '<manifest:file-entry manifest:full-path="content.xml" manifest:media-type="text/xml"/>' +
            '<manifest:file-entry manifest:full-path="meta.xml" manifest:media-type="text/xml"/>' +
            '</manifest:manifest>')
        Add-ZipEntry $zip 'content.xml' ('<?xml version="1.0" encoding="UTF-8"?>' +
            '<office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0" xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0" office:version="1.2">' +
            '<office:body><office:spreadsheet><table:table table:name="List1"><table:table-row><table:table-cell office:value-type="string"><text:p>' +
            (Escape-Xml $text) +
            '</text:p></table:table-cell></table:table-row></table:table></office:spreadsheet></office:body></office:document-content>')
        Add-ZipEntry $zip 'meta.xml' ('<?xml version="1.0" encoding="UTF-8"?>' +
            '<office:document-meta xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:dc="http://purl.org/dc/elements/1.1/" office:version="1.2">' +
            '<office:meta><dc:subject>' + (Escape-Xml $subject) + '</dc:subject></office:meta></office:document-meta>')
    }
    finally { $zip.Dispose() }
}

# A small workbook of Excel (Office Open XML) with the Subject; Excel and LibreOffice open it.
function New-Xlsx([string] $path, [string] $subject, [string] $text) {
    New-Folder (Split-Path $path)
    $zip = [System.IO.Compression.ZipFile]::Open($path, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        Add-ZipEntry $zip '[Content_Types].xml' ('<?xml version="1.0" encoding="UTF-8" standalone="yes"?>' +
            '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">' +
            '<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>' +
            '<Default Extension="xml" ContentType="application/xml"/>' +
            '<Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>' +
            '<Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>' +
            '<Override PartName="/docProps/core.xml" ContentType="application/vnd.openxmlformats-package.core-properties+xml"/>' +
            '</Types>')
        Add-ZipEntry $zip '_rels/.rels' ('<?xml version="1.0" encoding="UTF-8" standalone="yes"?>' +
            '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">' +
            '<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>' +
            '<Relationship Id="rId2" Type="http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties" Target="docProps/core.xml"/>' +
            '</Relationships>')
        Add-ZipEntry $zip 'xl/workbook.xml' ('<?xml version="1.0" encoding="UTF-8" standalone="yes"?>' +
            '<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">' +
            '<sheets><sheet name="List1" sheetId="1" r:id="rId1"/></sheets></workbook>')
        Add-ZipEntry $zip 'xl/_rels/workbook.xml.rels' ('<?xml version="1.0" encoding="UTF-8" standalone="yes"?>' +
            '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">' +
            '<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>' +
            '</Relationships>')
        Add-ZipEntry $zip 'xl/worksheets/sheet1.xml' ('<?xml version="1.0" encoding="UTF-8" standalone="yes"?>' +
            '<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData><row r="1"><c r="A1" t="inlineStr"><is><t>' +
            (Escape-Xml $text) + '</t></is></c></row></sheetData></worksheet>')
        Add-ZipEntry $zip 'docProps/core.xml' ('<?xml version="1.0" encoding="UTF-8" standalone="yes"?>' +
            '<cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties" xmlns:dc="http://purl.org/dc/elements/1.1/">' +
            '<dc:subject>' + (Escape-Xml $subject) + '</dc:subject></cp:coreProperties>')
    }
    finally { $zip.Dispose() }
}

function New-Document([string] $path, [string] $subject, [string] $text, [datetime] $savedUtc) {
    New-Folder (Split-Path $path)
    # A new version replaces the file (only inside the new test folder).
    if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
    switch ([System.IO.Path]::GetExtension($path).ToLowerInvariant()) {
        '.ods' { New-Ods $path $subject $text }
        '.xlsx' { New-Xlsx $path $subject $text }
        default { [System.IO.File]::WriteAllText($path, $text, $Utf8) }
    }
    [System.IO.File]::SetLastWriteTimeUtc($path, $savedUtc)
}

# Like the download of M3: the version from the server into Current and Working with its time.
function Copy-Download([string] $server, [string] $current, [string] $working) {
    foreach ($copy in @($current, $working)) {
        New-Folder (Split-Path $copy)
        Copy-Item -LiteralPath $server -Destination $copy -Force
        [System.IO.File]::SetLastWriteTimeUtc($copy, [System.IO.File]::GetLastWriteTimeUtc($server))
    }
}

# Lock of LibreOffice as LibreOffice writes it: user, user of the system, computer, time of opening, profile.
function New-LibreOfficeLock([string] $document, [string] $user, [string] $computer, [datetime] $openedLocal) {
    $lock = Join-Path (Split-Path $document) ('.~lock.' + (Split-Path $document -Leaf) + '#')
    $line = '{0},{1},{2},{3},file:///C:/Users/{1}/AppData/Roaming/LibreOffice/4;' -f $user, 'uzivatel', $computer, $openedLocal.ToString('dd.MM.yyyy HH:mm')
    [System.IO.File]::WriteAllText($lock, $line, $Utf8)
}

# Owner file of Microsoft Office (~$name) in the layout of Excel of Microsoft 365: the name in Windows-1250 and in UTF-16.
function New-OfficeOwner([string] $document, [string] $user) {
    $owner = Join-Path (Split-Path $document) ('~$' + (Split-Path $document -Leaf))
    $ansi = [System.Text.Encoding]::GetEncoding(1250).GetBytes($user)
    $bytes = New-Object System.Collections.Generic.List[byte]
    $bytes.Add([byte]$ansi.Length)
    $bytes.AddRange([byte[]]$ansi)
    while ($bytes.Count -lt 55) { $bytes.Add([byte]32) }
    $bytes.AddRange([byte[]][BitConverter]::GetBytes([uint16]$user.Length))
    $bytes.AddRange([byte[]][System.Text.Encoding]::Unicode.GetBytes($user.PadRight(54)))
    [System.IO.File]::WriteAllBytes($owner, $bytes.ToArray())
    [System.IO.File]::SetAttributes($owner, [System.IO.FileAttributes]::Hidden -bor [System.IO.FileAttributes]::Archive)
}

function Get-Utc([string] $path) { [System.IO.File]::GetLastWriteTimeUtc($path).ToString('o') }

# Baseline as the download of M3 records it: the server (time, size, SHA-256) and both copies read back from their folders.
function New-Baseline([string] $server, [string] $current, [string] $working, [datetime] $downloadedUtc) {
    $baseline = [ordered]@{
        ServerLastWriteUtc  = Get-Utc $server
        ServerLength        = (Get-Item -LiteralPath $server).Length
        BaseHash            = (Get-FileHash -LiteralPath $server -Algorithm SHA256).Hash
        PcLastWriteUtc      = $null
        PcLength            = $null
        CurrentLastWriteUtc = $null
        CurrentLength       = $null
        LastDownloadUtc     = $downloadedUtc.ToString('o')
        LastUploadUtc       = $null
        LastArchivePath     = $null
    }
    if (Test-Path -LiteralPath $working) {
        $baseline.PcLastWriteUtc = Get-Utc $working
        $baseline.PcLength = (Get-Item -LiteralPath $working).Length
    }
    if (Test-Path -LiteralPath $current) {
        $baseline.CurrentLastWriteUtc = Get-Utc $current
        $baseline.CurrentLength = (Get-Item -LiteralPath $current).Length
    }
    return $baseline
}

function New-File([string] $name) {
    [ordered]@{ Id = [guid]::NewGuid().ToString(); IsActive = $true; DisplayName = ''; FileName = $name }
}

function New-Group([string] $name, [string] $serverRoot, [string] $pcRoot, $files) {
    [ordered]@{
        Id             = [guid]::NewGuid().ToString()
        Name           = $name
        ServerRoot     = $serverRoot
        PcRoot         = $pcRoot
        NasRoot        = ''
        Files          = @($files)
        ManagedFolders = [System.Collections.ArrayList]::new()
    }
}

# ---------------------------------------------------------------- Files of the managed folders (M3b)

# The text without diacritics: the standard font of a PDF has no Czech letters.
function Get-Ascii([string] $text) {
    $builder = New-Object System.Text.StringBuilder
    foreach ($c in $text.Normalize([System.Text.NormalizationForm]::FormD).ToCharArray()) {
        if ([System.Globalization.CharUnicodeInfo]::GetUnicodeCategory($c) -eq [System.Globalization.UnicodeCategory]::NonSpacingMark) { continue }
        [void]$builder.Append($(if ([int]$c -lt 128) { $c } else { '?' }))
    }
    $builder.ToString()
}

# A small real PDF: one page with a few lines of text (any PDF reader opens it).
function New-Pdf([string] $path, [string[]] $lines) {
    $text = ($lines | ForEach-Object { '(' + ((Get-Ascii $_) -replace '([\\()])', '\$1') + ") '" }) -join "`n"
    $stream = "BT /F1 16 Tf 72 790 Td 24 TL`n$text`nET"
    $objects = @(
        '<< /Type /Catalog /Pages 2 0 R >>',
        '<< /Type /Pages /Kids [3 0 R] /Count 1 >>',
        '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>',
        '<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>',
        "<< /Length $($stream.Length) >>`nstream`n$stream`nendstream"
    )
    $pdf = New-Object System.Text.StringBuilder
    [void]$pdf.Append("%PDF-1.4`n")
    $offsets = @()
    for ($i = 0; $i -lt $objects.Count; $i++) {
        $offsets += $pdf.Length
        [void]$pdf.Append("$($i + 1) 0 obj`n$($objects[$i])`nendobj`n")
    }
    $xref = $pdf.Length
    [void]$pdf.Append("xref`n0 $($objects.Count + 1)`n0000000000 65535 f `n")
    foreach ($offset in $offsets) { [void]$pdf.Append(("{0:D10} 00000 n `n" -f $offset)) }
    [void]$pdf.Append("trailer`n<< /Size $($objects.Count + 1) /Root 1 0 R >>`nstartxref`n$xref`n%%EOF`n")
    [System.IO.File]::WriteAllText($path, $pdf.ToString(), [System.Text.Encoding]::ASCII)
}

# A small real picture with its name and version (Paint opens it); -Larger gives another size of the file.
function New-Picture([string] $path, [string] $label, [bool] $larger, [System.Drawing.Imaging.ImageFormat] $format) {
    $width = if ($larger) { 480 } else { 320 }
    $height = if ($larger) { 300 } else { 200 }
    $digest = [System.Security.Cryptography.MD5]::Create().ComputeHash($Utf8.GetBytes($label))
    $background = [System.Drawing.Color]::FromArgb(40 + $digest[0] % 120, 40 + $digest[1] % 120, 40 + $digest[2] % 120)
    $bitmap = New-Object System.Drawing.Bitmap $width, $height
    try {
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        try {
            $graphics.Clear($background)
            $font = New-Object System.Drawing.Font 'Segoe UI', 16
            try { $graphics.DrawString($label, $font, [System.Drawing.Brushes]::White, 12, 12) } finally { $font.Dispose() }
        }
        finally { $graphics.Dispose() }
        $bitmap.Save($path, $format)
    }
    finally { $bitmap.Dispose() }
}

# A file of a managed folder in its version: JPG and PNG pictures, PDF, ODS, otherwise text; the given time of the last save.
function New-SampleFile([string] $path, [string] $version, [datetime] $savedUtc, [switch] $Larger) {
    New-Folder (Split-Path $path)
    # A new version replaces the file (only inside the new test folder).
    if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
    $name = Split-Path $path -Leaf
    switch ([System.IO.Path]::GetExtension($path).ToLowerInvariant()) {
        '.jpg' { New-Picture $path "$name`n$version" $Larger.IsPresent ([System.Drawing.Imaging.ImageFormat]::Jpeg) }
        '.png' { New-Picture $path "$name`n$version" $Larger.IsPresent ([System.Drawing.Imaging.ImageFormat]::Png) }
        '.pdf' { New-Pdf $path @($name, "Verze $version", 'Zkusebni data StorageFerry') }
        '.ods' { New-Ods $path $version "$name – verze $version" }
        default { [System.IO.File]::WriteAllText($path, "$name – verze $version", $Utf8) }
    }
    [System.IO.File]::SetLastWriteTimeUtc($path, $savedUtc)
}

# A copy with the time of its source, as the download and the upload make it.
function Copy-WithTime([string] $source, [string] $target) {
    New-Folder (Split-Path $target)
    Copy-Item -LiteralPath $source -Destination $target -Force
    [System.IO.File]::SetLastWriteTimeUtc($target, [System.IO.File]::GetLastWriteTimeUtc($source))
}

# Baseline of a file of a managed folder as the download and the upload record it (docs/rozbor_m3b.md, 4.1).
function New-FolderBaseline([string] $server, [string] $pc) {
    [ordered]@{
        ServerLastWriteUtc = Get-Utc $server
        ServerLength       = (Get-Item -LiteralPath $server).Length
        PcLastWriteUtc     = Get-Utc $pc
        PcLength           = (Get-Item -LiteralPath $pc).Length
        Hash               = (Get-FileHash -LiteralPath $pc -Algorithm SHA256).Hash
    }
}

# The managed folder of a group: directly in the main folder on the server and directly in the root folder of the
# working folders (in the temporary mode on the NAS). The helpers below fill in its files and baselines.
function Use-ManagedFolder($group, [string] $name, [string] $serverMain, [string] $workRootOfGroup) {
    $folder = [ordered]@{ Id = [guid]::NewGuid().ToString(); Name = $name }
    [void]$group.ManagedFolders.Add($folder)
    $script:folderId = $folder.Id
    $script:folderState = [ordered]@{ LastDownloadUtc = $null; LastUploadUtc = $null; Files = [ordered]@{} }
    $script:onServer = "$serverMain\$name"
    $script:onWork = "$workRootOfGroup\$name"
}

function ServerFile([string] $relative) { "$onServer\$relative" }

function WorkFile([string] $relative) { "$onWork\$relative" }

# Records the baseline of a file as the download yesterday did (the folder gets its state with the first baseline).
function Add-FolderBaseline([string] $relative, [string] $serverCopy, [string] $workCopy) {
    $folderState.Files[$relative] = New-FolderBaseline $serverCopy $workCopy
    $folderState.LastDownloadUtc = $downloaded.ToString('o')
    $folderStates[$folderId] = $folderState
}

# A file synchronized by the download yesterday: the same version on the server and on the PC with its baseline.
function Add-SyncedFile([string] $relative) {
    $serverCopy = ServerFile $relative
    $workCopy = WorkFile $relative
    New-SampleFile $serverCopy 'v1' $savedOnServer
    Copy-WithTime $serverCopy $workCopy
    Add-FolderBaseline $relative $serverCopy $workCopy
}

# How the last synchronization left a copy on the NAS: its time and size read back from there, and the SHA-256.
function New-NasFacts([string] $copy) {
    [ordered]@{
        LastWriteUtc = Get-Utc $copy
        Length       = (Get-Item -LiteralPath $copy).Length
        Hash         = (Get-FileHash -LiteralPath $copy -Algorithm SHA256).Hash
    }
}

# The state of the NAS after the synchronization yesterday, five minutes after the download, still without any copies.
function New-NasState {
    [ordered]@{
        LastSyncUtc         = $downloaded.AddMinutes(5).ToString('o')
        NotCopied           = 0
        UnavailableSinceUtc = $null
        Files               = [ordered]@{}
        Folders             = [ordered]@{}
    }
}

# ---------------------------------------------------------------- Data of StorageFerry and how to start it

# settings.json and state.json in the test folder of the data.
function Save-Data($groups, $nasState) {
    $settings = [ordered]@{
        SchemaVersion        = 3
        Language             = 'cs'
        FolderNames          = $Names
        Groups               = $groups.ToArray()
        AutoSyncToNas        = $false
        AutoSyncDelayMinutes = 5
        WorkingFoldersOnNas  = $mode
    }
    $stateFile = [ordered]@{ SchemaVersion = 3; Files = $state; Folders = $folderStates }
    if ($nasState) { $stateFile.Nas = $nasState }

    [System.IO.File]::WriteAllText((Join-Path $data 'settings.json'), ($settings | ConvertTo-Json -Depth 10), $Utf8)
    [System.IO.File]::WriteAllText((Join-Path $data 'state.json'), ($stateFile | ConvertTo-Json -Depth 10), $Utf8)
}

function Write-HowToStart([string] $what) {
    Write-Host "$what ve složce $root$(if ($mode) { ' (přechodný režim)' })."
    Write-Host ''
    Write-Host 'Spusťte StorageFerry se zkušební složkou dat, například:'
    Write-Host "  dotnet run --project src\StorageFerry.App -- --data `"$data`""
    Write-Host 'Na počítači bez zdrojového kódu založte zástupce s umístěním:'
    Write-Host "  `"%LOCALAPPDATA%\Programs\StorageFerry\StorageFerry.exe`" --data `"$data`""
    Write-Host ''
}

# A heading with its lines and an empty line after them.
function Write-Lines([string] $heading, $lines) {
    Write-Host $heading
    foreach ($line in $lines) { Write-Host "  - $line" }
    Write-Host ''
}

function Write-Cleanup {
    if ($SlozkaNas) {
        Write-Host "Po zkoušce můžete celé smazat složky $root a $nasRoot (na NAS); nic jiného skript nezměnil."
    }
    else {
        Write-Host "Složku $root můžete po zkoušce celou smazat; nic jiného skript nezměnil."
    }
}

# ---------------------------------------------------------------- Links (M4b, docs/rozbor_m4b.md, 8.1)

# A link (junction) in place of a folder. What the folder has moves with it into the folder jinam – as when somebody
# moves a folder elsewhere and leaves a link behind.
function Set-Link([string] $folder, [string] $name) {
    New-Folder $elsewhere
    $target = Join-Path $elsewhere $name
    Move-Item -LiteralPath $folder -Destination $target
    New-Item -ItemType Junction -Path $folder -Target $target | Out-Null
}

# The paths of a managed file of the group: on the server, in Current and in Working.
function Get-FilePaths($group, [string] $name) {
    @{
        Server  = Join-Path $group.ServerRoot $name
        Current = Join-Path (Join-Path $group.PcRoot $Names.Current) $name
        Working = Join-Path (Join-Path $group.PcRoot $Names.Working) $name
    }
}

# A managed file of the group as the download yesterday left it; returns its paths.
function Add-DownloadedTo($group, [string] $name, [string] $subject) {
    $file = New-File $name
    $group.Files += $file
    $paths = Get-FilePaths $group $name
    New-Document $paths.Server $subject "Obsah: $name" $savedOnServer
    Copy-Download $paths.Server $paths.Current $paths.Working
    $state[$file.Id] = New-Baseline $paths.Server $paths.Current $paths.Working $downloaded
    return $paths
}

# One line for each file and folder where the links lead: the path, and for a file its size, time and SHA-256.
function Get-ElsewhereList([string] $folder) {
    foreach ($item in Get-ChildItem -LiteralPath $folder -Recurse -Force) {
        $relative = $item.FullName.Substring($folder.Length + 1)
        if ($item.PSIsContainer) { "$relative\" }
        else { $relative, $item.Length, (Get-Utc $item.FullName), (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash -join ' | ' }
    }
}

# Compares the folder jinam with the list saved by -Odkazy; it only reads. Returns the number of differences.
function Test-Elsewhere([string] $folder, [string] $list) {
    if (-not (Test-Path -LiteralPath $list -PathType Leaf) -or -not (Test-Path -LiteralPath $folder -PathType Container)) {
        throw "Ve složce $(Split-Path $list) není složka jinam se seznamem. Nejdřív ji připravte s -Odkazy."
    }

    $before = @{}
    foreach ($line in [System.IO.File]::ReadAllLines($list, $Utf8)) { $before[($line -split ' \| ')[0]] = $line }
    $after = @{}
    foreach ($line in Get-ElsewhereList $folder) { $after[($line -split ' \| ')[0]] = $line }

    $differences = @(
        $after.Keys | Where-Object { -not $before.ContainsKey($_) } | Sort-Object | ForEach-Object { "přibylo: $_" }
        $before.Keys | Where-Object { -not $after.ContainsKey($_) } | Sort-Object | ForEach-Object { "chybí: $_" }
        $before.Keys | Where-Object { $after.ContainsKey($_) -and $after[$_] -ne $before[$_] } | Sort-Object | ForEach-Object { "změnilo se: $_" }
    )
    if ($differences.Count -eq 0) {
        Write-Host "Složka $folder je beze změny ($($before.Count) souborů a složek): přes odkazy se nic nezapsalo."
    }
    else {
        Write-Host "Složka $folder se ZMĚNILA, přestože přes odkazy se nemá nic zapsat:"
        foreach ($line in $differences) { Write-Host "  - $line" }
    }
    return $differences.Count
}

# ---------------------------------------------------------------- The states

if ($OveritJinam) {
    $prepared = [System.IO.Path]::GetFullPath($Slozka).TrimEnd('\')
    if ((Test-Elsewhere (Join-Path $prepared 'jinam') (Join-Path $prepared 'jinam.txt')) -gt 0) { exit 1 }
    exit 0
}
if ($SlozkaNas -and $PrechodnyRezim) {
    throw 'V přechodném režimu se na NAS nesynchronizuje, proto -SlozkaNas s -PrechodnyRezim použít nejde.'
}
if ($SlozkaNas -and $Odkazy) {
    throw 'Zkušební stavy s odkazy jsou jen na místním disku, proto -SlozkaNas s -Odkazy použít nejde.'
}
if ($Odkazy -and $Zabezpeceni) {
    throw 'Každé zkušební stavy patří do vlastní složky, proto -Odkazy s -Zabezpeceni použít nejde.'
}

# Both folders are checked before anything is written.
$root = Get-TargetFolder $Slozka
$nasRoot = if ($SlozkaNas) { Get-NasFolder $SlozkaNas $root } else { Join-Path $root 'nas' }
$data = Join-Path $root 'data'
$serverRoot = Join-Path $root 'server'
$workRoot = Join-Path $root 'prace'
New-Folder $data

$now = (Get-Date).ToUniversalTime()
$savedOnServer = $now.AddDays(-2).Date.AddHours(13).AddMinutes(20)
$downloaded = $now.AddDays(-1).Date.AddHours(7).AddMinutes(5)
$lastYear = (Get-Date).Year - 1
$state = [ordered]@{}
$folderStates = [ordered]@{}
$expected = New-Object System.Collections.Generic.List[string]
$mode = [bool]$PrechodnyRezim
$onPc = if ($mode) { 'NAS' } else { 'PC' }

if ($Odkazy) {
    $elsewhere = Join-Path $root 'jinam'
    $groups = New-Object System.Collections.ArrayList
    $inUpload = New-Object System.Collections.Generic.List[string]
    $inDownload = New-Object System.Collections.Generic.List[string]

    # Links on the server: Backup, a managed folder and a subfolder of another one.
    $group = New-Group 'Odkazy server' (Join-Path $serverRoot 'Odkazy server') (Join-Path $workRoot 'Odkazy server') @()
    [void]$groups.Add($group)
    $p = Add-DownloadedTo $group 'Seznam materiálu.ods' '2.3'
    New-Document $p.Working '2.4' 'Upraveno v pracovní kopii' $now.AddHours(-1)
    $group.Files += New-File 'Nový soupis.ods'
    New-Document (Get-FilePaths $group 'Nový soupis.ods').Working '1' 'Nový soupis' $now.AddHours(-2)
    $p = Add-DownloadedTo $group 'Přehled materiálu.ods' '11'
    New-Document $p.Server '12' 'Kolega doplnil přehled' $now.AddHours(-3)
    $backupOnServer = Join-Path $group.ServerRoot $Names.ServerBackup
    New-SampleFile (Join-Path $backupOnServer 'Cizí soubor.txt') 'v1' $savedOnServer
    Set-Link $backupOnServer 'Záloha na serveru'
    $expected.Add("Seznam materiálu.ods – Připraveno k nahrání; odkaz $backupOnServer")
    $expected.Add("Nový soupis.ods – Nový – jen na $onPc; týž odkaz")
    $expected.Add('Přehled materiálu.ods – Změněn na serveru; týž odkaz')
    $inUpload.Add("Seznam materiálu.ods – šedě: $($Names.ServerBackup) na serveru je odkaz")
    $inUpload.Add('Nový soupis.ods – jde nahrát, na serveru ještě není a nic se nezálohuje')
    $inDownload.Add('Přehled materiálu.ods – jde stáhnout, na server se při stažení nezapisuje')

    Use-ManagedFolder $group 'Obrázky' $group.ServerRoot $group.PcRoot
    New-SampleFile (ServerFile 'Rozcestí.jpg') 'v1' $now.AddHours(-6)
    New-SampleFile (WorkFile 'Jímka.jpg') 'v1' $now.AddHours(-2)
    Set-Link $onServer 'Obrázky'
    $expected.Add("Obrázky – Stáhnout i nahrát; odkaz $onServer")
    $inUpload.Add('Obrázky – šedě celá složka: na serveru je odkaz')
    $inDownload.Add('Obrázky – Rozcestí.jpg jde stáhnout, čte se i přes odkaz')

    Use-ManagedFolder $group 'Výkresy' $group.ServerRoot $group.PcRoot
    Add-SyncedFile 'Sklep\Poezie.pdf'
    New-SampleFile (WorkFile 'Sklep\Román.pdf') 'v1' $now.AddHours(-2)
    New-SampleFile (WorkFile 'Hala.pdf') 'v1' $now.AddHours(-2)
    New-SampleFile (WorkFile 'Nové\Schéma.pdf') 'v1' $now.AddHours(-1)
    Set-Link (ServerFile 'Sklep') 'Sklep'
    $expected.Add("Výkresy – K nahrání, chyby: 2; v okně Soubory složky Sklep\Poezie.pdf a Sklep\Román.pdf Chyba: odkaz $(ServerFile 'Sklep')")
    $inUpload.Add('Výkresy – Hala.pdf a Nové\Schéma.pdf jdou nahrát; Sklep\Poezie.pdf a Sklep\Román.pdf šedě a mezi novými podsložkami Sklep není')

    # Links on the PC: Backup with items of somebody else from earlier years, and a subfolder of a managed folder.
    $group = New-Group 'Odkazy PC' (Join-Path $serverRoot 'Odkazy PC') (Join-Path $workRoot 'Odkazy PC') @()
    [void]$groups.Add($group)
    $p = Add-DownloadedTo $group 'Ceník.ods' '5'
    New-Document $p.Server '6' 'Kolega doplnil ceny' $now.AddHours(-4)
    New-Document $p.Working '5a' 'Rozpracovaný ceník' $now.AddHours(-1)
    $p = Add-DownloadedTo $group 'Instrukce.ods' '1'
    New-Document $p.Server '2' 'Kolega doplnil instrukce' $now.AddHours(-5)
    $backup = Join-Path $group.PcRoot $Names.Backup
    New-Document (Join-Path $backup "Cizí zápis $lastYear-03-12-09-30.ods") '1' 'Cizí zápis' (Get-Date -Year $lastYear -Month 3 -Day 12 -Hour 9 -Minute 30 -Second 0).ToUniversalTime()
    New-Document (Join-Path (Join-Path $backup "$($lastYear - 1)-10-15") 'Cizí seznam.ods') '1' 'Cizí seznam' (Get-Date -Year ($lastYear - 1) -Month 10 -Day 15 -Hour 9 -Minute 0 -Second 0).ToUniversalTime()
    Set-Link $backup 'Záloha na PC'
    $expected.Add("Ceník.ods – Konflikt; odkaz $backup")
    $expected.Add('Instrukce.ods – Změněn na serveru; týž odkaz')
    $inDownload.Add("Ceník.ods a Instrukce.ods – šedě: verze ze serveru se ukládá do složky $($Names.Backup) a ta je odkaz")
    $inUpload.Add("Ceník.ods – šedě: $($Names.Backup) na $onPc je odkaz")

    Use-ManagedFolder $group 'Fotky' $group.ServerRoot $group.PcRoot
    New-SampleFile (ServerFile 'Stavba\Hala.jpg') 'v1' $now.AddHours(-6)
    New-SampleFile (ServerFile 'Dvůr.jpg') 'v1' $now.AddHours(-6)
    New-SampleFile (WorkFile 'Stavba\Cizí fotka.png') 'v1' $now.AddDays(-9)
    Set-Link (WorkFile 'Stavba') 'Stavba'
    $expected.Add("Fotky – Ke stažení, chyby: 1; v okně Soubory složky Stavba\Hala.jpg Chyba: odkaz $(WorkFile 'Stavba')")
    $inDownload.Add('Fotky – Dvůr.jpg jde stáhnout, Stavba\Hala.jpg šedě')

    # Links in the working folders: Working, and the last year in Archive where the backup of the last year belongs.
    $group = New-Group 'Odkazy pracovní' (Join-Path $serverRoot 'Odkazy pracovní') (Join-Path $workRoot 'Odkazy pracovní') @()
    [void]$groups.Add($group)
    $p = Add-DownloadedTo $group 'Stav sklepu.ods' '1.7'
    New-Document $p.Working '1.8' 'Upraveno v pracovní kopii' $now.AddHours(-1)
    New-Document (Join-Path (Join-Path $group.PcRoot $Names.Backup) "Stav sklepu $lastYear-12-15-10-20.ods") '1.0' 'Loňská záloha' (Get-Date -Year $lastYear -Month 12 -Day 15 -Hour 10 -Minute 20 -Second 0).ToUniversalTime()
    $working = Join-Path $group.PcRoot $Names.Working
    $year = Join-Path (Join-Path $group.PcRoot $Names.Archive) "$lastYear"
    New-SampleFile (Join-Path $year 'Cizí soubor.txt') 'v1' $savedOnServer
    Set-Link $working 'Pracovní'
    Set-Link $year "Archiv $lastYear"
    $expected.Add("Stav sklepu.ods – Připraveno k nahrání; odkaz $working (o roku ve složce $($Names.Archive) se F5 nezmíní)")
    $inUpload.Add("Stav sklepu.ods – jde nahrát, z odkazu $($Names.Working) se jen čte; loňská záloha zůstane ve složce $($Names.Backup) a Výpis to ohlásí")
    $inDownload.Add("Stav sklepu.ods – šedě: $($Names.Working) je odkaz")

    Save-Data $groups $null
    [System.IO.File]::WriteAllLines((Join-Path $root 'jinam.txt'), [string[]]@(Get-ElsewhereList $elsewhere), $Utf8)

    Write-HowToStart 'Zkušební stavy s odkazy jsou připravené'
    Write-Lines 'Zkontrolovat server (F5) ukáže stav a v Podrobnostech odkaz; ve Výpisu bude každý odkaz jednou:' $expected
    Write-Lines 'Okno Nahrát do firmy:' $inUpload
    Write-Lines 'Okno Stáhnout z firmy:' $inDownload
    Write-Host "Všechny odkazy vedou do složky $elsewhere. Po zkoušce ověřte, že se v ní nic nezměnilo:"
    Write-Host "  powershell -ExecutionPolicy Bypass -File tools\zkusebni_stavy.ps1 -Slozka `"$root`" -OveritJinam"
    Write-Host ''
    Write-Cleanup
    exit 0
}

if ($Zabezpeceni) {
    $name = 'Zabezpečení'
    $groups = New-Object System.Collections.ArrayList
    $group = New-Group $name (Join-Path $serverRoot $name) (Join-Path $workRoot $name) @()
    [void]$groups.Add($group)
    $nasState = $null
    if (-not $mode) {
        $group.NasRoot = Join-Path $nasRoot $name
        $nasState = New-NasState
    }
    $photo = 'Stavba {0:00}.jpg'
    $drawing = 'Výkres {0:00}.pdf'
    $icon = 'Ikona {0:00}.png'
    $harmless = 'Zkušební soubor StorageFerry, nic nespouští.'

    # Thirty files of a managed folder as the download yesterday and the synchronization after it left them: the same on
    # the server, on the PC and on the NAS.
    function Add-SyncedFolder([string] $folder, [string] $pattern) {
        Use-ManagedFolder $group $folder $group.ServerRoot $group.PcRoot
        $copies = [ordered]@{}
        foreach ($number in 1..30) {
            $file = $pattern -f $number
            Add-SyncedFile $file
            if (-not $mode) {
                $copy = Join-Path (Join-Path $group.NasRoot $folder) $file
                Copy-WithTime (WorkFile $file) $copy
                $copies[$file] = New-NasFacts $copy
            }
        }
        if (-not $mode) { $nasState.Folders[$folderId] = [ordered]@{ Path = Join-Path $group.NasRoot $folder; Files = $copies } }
    }

    # A new price list on the server with the mark of Windows as a browser writes it, with the address it came from.
    $priceList = Add-DownloadedTo $group 'Ceník.xlsx' '1'
    if (-not $mode) {
        $copies = [ordered]@{}
        foreach ($place in 'Working', 'Current') {
            $copy = Join-Path (Join-Path $group.NasRoot $Names[$place]) 'Ceník.xlsx'
            Copy-WithTime $priceList[$place] $copy
            $copies[$place] = New-NasFacts $copy
            $copies[$place].Insert(0, 'Path', $copy)
        }
        $nasState.Files[$group.Files[0].Id] = $copies
    }
    New-Document $priceList.Server '2' 'Nový ceník z internetu' $now.AddHours(-2)
    Set-Content -LiteralPath $priceList.Server -Stream Zone.Identifier -Value '[ZoneTransfer]', 'ZoneId=3', 'HostUrl=https://example.com/cenik.xlsx'
    [System.IO.File]::SetLastWriteTimeUtc($priceList.Server, $now.AddHours(-2))

    # Text files with the extensions of programs, scripts and links, their text is a comment. A character that turns the
    # direction of the text is only in the name of a text file: Windows Defender removes such a program.
    Use-ManagedFolder $group 'Programy' $group.ServerRoot $group.PcRoot
    New-SampleFile (ServerFile 'Dvůr.jpg') 'v1' $now.AddHours(-6)
    # A date copied from the window Properties has marks of the writing from left to right (U+200E). They turn nothing.
    New-SampleFile (ServerFile ('Hala {0}12. {0}října {0}2026.jpg' -f [char]0x200E)) 'v1' $now.AddHours(-6)
    New-SampleFile (ServerFile "Výkres$([char]0x202E)fdp.txt") 'v1' $now.AddHours(-6)
    [System.IO.File]::WriteAllText((ServerFile 'nastroj.exe'), $harmless, $Utf8)
    [System.IO.File]::WriteAllText((ServerFile 'skript.vbs'), "' $harmless", $Utf8)
    [System.IO.File]::WriteAllText((ServerFile 'Zástupce.lnk'), $harmless, $Utf8)
    [System.IO.File]::WriteAllText((ServerFile 'Web.url'), "; $harmless", $Utf8)
    New-Folder $onWork
    [System.IO.File]::WriteAllText((WorkFile 'spustit.cmd'), "rem $harmless", $Utf8)

    # A mass change on the server and one on the PC, and a change below the limit.
    Add-SyncedFolder 'Fotky' $photo
    foreach ($number in 1..30) { New-SampleFile (ServerFile ($photo -f $number)) 'v2' $now.AddHours(-3) }
    foreach ($number in 31, 32) { New-SampleFile (ServerFile ($photo -f $number)) 'v1' $now.AddHours(-3) }
    Add-SyncedFolder 'Výkresy' $drawing
    foreach ($number in 1..25) { New-SampleFile (WorkFile ($drawing -f $number)) 'v2' $now.AddHours(-1) }
    Add-SyncedFolder 'Ikony' $icon
    foreach ($number in 1..4) { New-SampleFile (ServerFile ($icon -f $number)) 'v2' $now.AddHours(-4) }

    Save-Data $groups $nasState

    Write-HowToStart 'Zkušební stavy pro zabezpečení jsou připravené'
    # (The quotation marks „ “ end a string in double quotes in PowerShell, hence -f.)
    Write-Lines 'Zkontrolovat server (F5) ukáže; ke složkám Programy, Fotky a Výkresy bude ve Výpisu po jednom upozornění:' @(
        'Ceník.xlsx – Změněn na serveru'
        'Programy – Ke stažení, v Podrobnostech „nepřenáší se: 6“; v okně Soubory složky je šest souborů Nepřenáší se s důvodem'
        'Fotky – Ke stažení, v Podrobnostech „hromadná změna: Server“ (30 změněných, 2 nové)'
        ('Výkresy – K nahrání, v Podrobnostech „hromadná změna: {0}“ (25 změněných z 30), hned po spuštění' -f $onPc)
        'Ikony – Ke stažení, jen 4 změněné z 30'
    )
    Write-Lines 'Okno Stáhnout z firmy:' @(
        'zaškrtnuté jsou Ceník.xlsx, obě fotky v Programy, dvě nové fotky ve Fotky a čtyři změněné v Ikony'
        'Fotky – 30 změněných nezaškrtnutých s vysvětlením; když je zaškrtnete, přijde před stažením dotaz'
        'Programy – šedě pod Nelze stáhnout nastroj.exe, skript.vbs, Zástupce.lnk, Web.url a Výkres[U+202E]fdp.txt'
    )
    Write-Lines 'Okno Nahrát do firmy:' @(
        'Výkresy – 25 změněných nezaškrtnutých s vysvětlením; když je zaškrtnete, přijde před nahráním dotaz'
        'Programy – šedě pod Nelze nahrát spustit.cmd'
    )
    if (-not $mode) {
        Write-Lines "Synchronizace zapisuje jen do $nasRoot, které zastupuje NAS:" @(
            'po stažení vynechá Výkresy a blok PC a NAS zoranžoví (nezkopírováno: 1)'
            'Synchronizovat teď se na Výkresy zeptá; po Ano je zkopíruje a oranžová zmizí'
        )
    }
    Write-Host 'Značka souboru z internetu u staženého ceníku (ZoneId=3, bez adresy):'
    Write-Host "  Get-Content -LiteralPath `"$($priceList.Working)`" -Stream Zone.Identifier"
    Write-Host ''
    Write-Cleanup
    exit 0
}

# Group UKÁZKA 1: the server and the working folders on this disk.
$sklep = 'UKÁZKA 1'
$server = Join-Path $serverRoot $sklep
$work = Join-Path $workRoot $sklep
$current = Join-Path $work $Names.Current
$working = Join-Path $work $Names.Working
New-Folder $server
New-Folder $current
New-Folder $working

function Paths([string] $name) {
    @{ Server = Join-Path $server $name; Current = Join-Path $current $name; Working = Join-Path $working $name }
}

$files = New-Object System.Collections.ArrayList
function Add-Downloaded([string] $name, [string] $subject) {
    $file = New-File $name
    [void]$files.Add($file)
    $p = Paths $name
    New-Document $p.Server $subject "Obsah: $name" $savedOnServer
    Copy-Download $p.Server $p.Current $p.Working
    $state[$file.Id] = New-Baseline $p.Server $p.Current $p.Working $downloaded
    return $p
}

# Unchanged; the copy in Current was edited by mistake.
$p = Add-Downloaded 'Seznam nářadí.ods' '2.3'
New-Document $p.Current '2.3' 'Omylem upraveno v Aktuální' $now.AddHours(-5)
$expected.Add("Seznam nářadí.ods – Beze změny; v Podrobnostech upravená kopie v $($Names.Current)")

# Ready to upload.
$p = Add-Downloaded 'Stav sklepu nářadí.ods' '1.7'
New-Document $p.Working '1.8' 'Upraveno v pracovní kopii' $now.AddHours(-1)
$expected.Add('Stav sklepu nářadí.ods – Připraveno k nahrání (verze 1.8 / 1.7)')

# Changed on the server.
$p = Add-Downloaded 'Měsíční přehled 2026-11.ods' '11'
New-Document $p.Server '11b' 'Kolega doplnil přehled' $now.AddHours(-3)
$expected.Add('Měsíční přehled 2026-11.ods – Změněn na serveru')

# Conflict; the working copy is open in Office on this computer.
$p = Add-Downloaded 'Ceník dodavatele.xlsx' '4.2'
New-Document $p.Server '4.3' 'Kolega upravil na serveru' $now.AddHours(-4)
New-Document $p.Working '4.2a' 'Rozpracováno v pracovní kopii' $now.AddMinutes(-30)
New-OfficeOwner $p.Working $env:USERNAME
$expected.Add('Ceník dodavatele.xlsx – Konflikt; v Podrobnostech otevřená pracovní kopie (Microsoft Office)')

# Open on the server by a colleague.
$p = Add-Downloaded 'Evidence klíčů.xlsx' '1.0'
New-LibreOfficeLock $p.Server 'Jana Dvořáková' 'PC-SKLEP' ((Get-Date).Date.AddHours(7).AddMinutes(45))
$expected.Add('Evidence klíčů.xlsx – Otevřený: Jana Dvořáková na počítači PC-SKLEP (LibreOffice)')

# Unchanged; a lock of LibreOffice of this computer from yesterday (left behind when LibreOffice does not run).
$p = Add-Downloaded 'Seznam nářadí - záznam změn.txt' ''
New-LibreOfficeLock $p.Working $env:USERNAME $env:COMPUTERNAME ((Get-Date).AddDays(-1).Date.AddHours(16))
$expected.Add('Seznam nářadí - záznam změn.txt – Beze změny; otevřená pracovní kopie na tomto počítači, s radou po pádu, když LibreOffice neběží')

# Not downloaded: the working copy was copied by hand.
$file = New-File 'Nabídky materiálu.ods'
[void]$files.Add($file)
$p = Paths $file.FileName
New-Document $p.Server '0.9' 'Nabídky' $savedOnServer
New-Document $p.Working '0.9' 'Ruční kopie' $now.AddDays(-3)
$expected.Add('Nabídky materiálu.ods – Nestaženo (pracovní kopie existuje)')

# New: only the working copy, no file on the server.
$file = New-File 'Štítek románu.lbx'
[void]$files.Add($file)
$p = Paths $file.FileName
New-Document $p.Working '' 'Štítek P-touch' $now.AddHours(-2)
$expected.Add("Štítek románu.lbx – Nový – jen na $onPc (verze – / –)")

# Missing on the server after the download.
$p = Add-Downloaded 'Ceník květin.ods' '5'
Remove-Item -LiteralPath $p.Server
$expected.Add('Ceník květin.ods – Na serveru chybí')

# Missing working copy after the download.
$p = Add-Downloaded 'Instrukce 2026.ods' '1'
Remove-Item -LiteralPath $p.Working
$expected.Add("Instrukce 2026.ods – Na $onPc chybí")

# Unmanaged files (one entry of the log per folder, once per run).
New-Document (Join-Path $working 'Seznam nářadí (1).ods') '2.3' 'Kopie' $now.AddDays(-4)
New-Document (Join-Path $current 'Souhrn přehledu 2026-10.ods') '10' 'Minulý měsíc' $now.AddDays(-30)
$expected.Add("Výpis: nespravované soubory v $($Names.Working) a v $($Names.Current)")

# ---------------------------------------------------------------- Backups for the download and the upload (M3)

# Name of a backup: the name, the local time of the last save, the extension (docs/slozky.md, Název zálohy).
function Get-BackupName([string] $name, [datetime] $savedUtc) {
    [System.IO.Path]::GetFileNameWithoutExtension($name) + ' ' + $savedUtc.ToLocalTime().ToString('yyyy-MM-dd-HH-mm') + [System.IO.Path]::GetExtension($name)
}

$backup = Join-Path $work $Names.Backup
$expectedM3 = New-Object System.Collections.Generic.List[string]

# A backup of last year and an older subfolder: the first backup of the download moves them to Archiv\<last year>.
New-Document (Join-Path $backup "Seznam nářadí $lastYear-12-15-10-20.ods") '2.0' 'Loňská záloha' (Get-Date -Year $lastYear -Month 12 -Day 15 -Hour 10 -Minute 20 -Second 0).ToUniversalTime()
New-Document (Join-Path (Join-Path $backup "$lastYear-10-15") 'Seznam nářadí.ods') '1.9' 'Starší ruční záloha' (Get-Date -Year $lastYear -Month 10 -Day 15 -Hour 9 -Minute 0 -Second 0).ToUniversalTime()
$expectedM3.Add("Stažení: první záloha přesune ze $($Names.Backup) do $($Names.Archive)\$lastYear loňskou zálohu a složku $lastYear-10-15")

# Měsíční přehled 2026-11.ods (changed on the server): its version from the server is already in Backup – not copied twice.
$p = Paths 'Měsíční přehled 2026-11.ods'
$same = Join-Path $backup (Get-BackupName 'Měsíční přehled 2026-11.ods' ([System.IO.File]::GetLastWriteTimeUtc($p.Server)))
Copy-Item -LiteralPath $p.Server -Destination $same
[System.IO.File]::SetLastWriteTimeUtc($same, [System.IO.File]::GetLastWriteTimeUtc($p.Server))
$expectedM3.Add('Stažení: Měsíční přehled 2026-11.ods – záloha se stejným obsahem už je, nová kopie nevznikne')

# Instrukce 2026.ods (missing working copy): another content under the name of its backup – the download adds " (2)".
$p = Paths 'Instrukce 2026.ods'
New-Document (Join-Path $backup (Get-BackupName 'Instrukce 2026.ods' $savedOnServer)) '0' 'Jiný obsah' $savedOnServer
$expectedM3.Add('Stažení: Instrukce 2026.ods – záloha verze ze serveru dostane „ (2)“')

# A temporary file of StorageFerry left by an interrupted operation (older than 10 minutes): the check reports it.
$leftover = Join-Path $working 'Stav sklepu nářadí.ods.sf-0a1b2c3d.tmp'
[System.IO.File]::WriteAllText($leftover, 'Přerušené nahrání', $Utf8)
[System.IO.File]::SetLastWriteTimeUtc($leftover, $now.AddHours(-2))
$expected.Add("Výpis: dočasný soubor StorageFerry v $($Names.Working) po přerušené operaci (aplikace ho nemaže)")

$groups = New-Object System.Collections.ArrayList
$sklepGroup = New-Group $sklep $server $work $files.ToArray()
[void]$groups.Add($sklepGroup)

# Group Kancelář: the server on an address that never answers (no VPN); the working copy was edited after the download.
$office = 'Kancelář'
$officeWork = Join-Path $workRoot $office
$officeFile = New-File 'Docházka.ods'
$officeCurrent = Join-Path (Join-Path $officeWork $Names.Current) $officeFile.FileName
$officeWorking = Join-Path (Join-Path $officeWork $Names.Working) $officeFile.FileName
New-Document $officeCurrent '3' 'Docházka' $savedOnServer
Copy-Item -LiteralPath $officeCurrent -Destination (New-Item -ItemType Directory -Force (Split-Path $officeWorking)).FullName -Force
$state[$officeFile.Id] = New-Baseline $officeCurrent $officeCurrent $officeWorking $downloaded
New-Document $officeWorking '3a' 'Docházka – rozpracováno' $now.AddMinutes(-45)
$officeGroup = New-Group $office "$UnreachableServer\$office" $officeWork @($officeFile)
[void]$groups.Add($officeGroup)
$expected.Add("Docházka.ods – po spuštění Upraveno na $onPc, po F5 Server nedostupný (do 5 s)")

# Group Dílna (M3): the Backup on the server already has the same backup of the version on the server – the upload does
# not copy it again. (UKÁZKA 1 has no Backup on the server: its first upload creates it.)
$workshop = 'Dílna'
$workshopServer = Join-Path $serverRoot $workshop
$workshopWork = Join-Path $workRoot $workshop
$workshopFile = New-File 'Nářadí.ods'
$wp = @{
    Server  = Join-Path $workshopServer 'Nářadí.ods'
    Current = Join-Path (Join-Path $workshopWork $Names.Current) 'Nářadí.ods'
    Working = Join-Path (Join-Path $workshopWork $Names.Working) 'Nářadí.ods'
}
New-Document $wp.Server '3.1' 'Nářadí dílny' $savedOnServer
Copy-Download $wp.Server $wp.Current $wp.Working
$state[$workshopFile.Id] = New-Baseline $wp.Server $wp.Current $wp.Working $downloaded
$workshopServerBackup = Join-Path $workshopServer $Names.ServerBackup
New-Folder $workshopServerBackup
$sameOnServer = Join-Path $workshopServerBackup (Get-BackupName 'Nářadí.ods' $savedOnServer)
Copy-Item -LiteralPath $wp.Server -Destination $sameOnServer
[System.IO.File]::SetLastWriteTimeUtc($sameOnServer, $savedOnServer)
New-Document $wp.Working '3.2' 'Nářadí dílny – doplněno' $now.AddMinutes(-20)
$workshopGroup = New-Group $workshop $workshopServer $workshopWork @($workshopFile)
[void]$groups.Add($workshopGroup)
$expected.Add('Nářadí.ods – Připraveno k nahrání (verze 3.2 / 3.1)')
$expectedM3.Add('Nahrání: Nářadí.ods – záloha se stejným obsahem už na serveru je, nová kopie nevznikne')
$expectedM3.Add("Nahrání: Stav sklepu nářadí.ods – na zkušebním serveru vznikne složka $($Names.ServerBackup) se zálohou dosavadní verze")

# Group Revize (M3): its main folder on the server does not exist – nothing can be downloaded or uploaded, nothing is created.
$revision = 'Revize'
$revisionWork = Join-Path $workRoot $revision
$revisionFile = New-File 'Revize 2026.ods'
New-Document (Join-Path (Join-Path $revisionWork $Names.Working) 'Revize 2026.ods') '1' 'Revize' $now.AddHours(-3)
$revisionGroup = New-Group $revision (Join-Path $serverRoot $revision) $revisionWork @($revisionFile)
[void]$groups.Add($revisionGroup)
$expected.Add('Revize 2026.ods – Na serveru chybí (hlavní složka skupiny neexistuje)')
$expectedM3.Add('Stažení i nahrání: Revize 2026.ods zablokovaný – hlavní složka chybí a aplikace ji nevytvoří')

if ($mode) {
    # Group Sklep NAS: the working folders on an address of a NAS that never answers.
    $nasGroup = 'Sklep NAS'
    $nasServer = Join-Path $serverRoot $nasGroup
    New-Document (Join-Path $nasServer 'Revize rozcestí.ods') '2' 'Revize' $savedOnServer
    $nasGroupEntry = New-Group $nasGroup $nasServer "$UnreachableNas\$nasGroup" @((New-File 'Revize rozcestí.ods'))
    [void]$groups.Add($nasGroupEntry)
    $expected.Add('Revize rozcestí.ods – NAS nedostupný (do 5 s)')
}

# ---------------------------------------------------------------- Managed folders (M3b, docs/rozbor_m3b.md, 19.1)

$expectedFolders = New-Object System.Collections.Generic.List[string]
$expectedM3b = New-Object System.Collections.Generic.List[string]

# Two different versions must differ in their size too (the status Conflict of 4.4 and 4.5).
function Assert-OtherSize([string] $first, [string] $second) {
    if ((Get-Item -LiteralPath $first).Length -eq (Get-Item -LiteralPath $second).Length) {
        throw "Zkušební soubory $first a $second mají stejnou velikost; spusťte skript znovu do jiné prázdné složky."
    }
}

# UKÁZKA 1 \ Labels: three icons with their baselines, unchanged.
Use-ManagedFolder $sklepGroup 'Labels' $server $work
foreach ($icon in 'Zvonek.png', 'Vážka.png', 'Jablko.png') { Add-SyncedFile $icon }
$expectedFolders.Add('Labels (UKÁZKA 1) – po spuštění Neověřeno, po F5 Beze změny')

# UKÁZKA 1 \ Originals: every status of a file in a managed folder.
Use-ManagedFolder $sklepGroup 'Originals' $server $work
Add-SyncedFile 'Román A1.jpg'
Add-SyncedFile 'Román A2.jpg'
New-SampleFile (ServerFile 'Román A2.jpg') 'v2' $now.AddHours(-3)
Add-SyncedFile 'Román A3.jpg'
New-SampleFile (WorkFile 'Román A3.jpg') 'v2' $now.AddHours(-1)
Add-SyncedFile 'Román A4.jpg'
New-SampleFile (ServerFile 'Román A4.jpg') 'v2' $now.AddHours(-4)
New-SampleFile (WorkFile 'Román A4.jpg') "jiná v2 na $onPc" $now.AddHours(-2) -Larger
Assert-OtherSize (ServerFile 'Román A4.jpg') (WorkFile 'Román A4.jpg')
Add-SyncedFile 'Román A5.jpg'
New-SampleFile (ServerFile 'Román A5.jpg') 'v2' $now.AddHours(-5)
Copy-WithTime (ServerFile 'Román A5.jpg') (WorkFile 'Román A5.jpg')
New-SampleFile (ServerFile 'Román B1.jpg') 'v1' $now.AddHours(-6)
New-SampleFile (ServerFile 'Sklep 2027\Román D1.jpg') 'v1' $now.AddHours(-6)
New-SampleFile (WorkFile 'Román B2.jpg') 'v1' $now.AddHours(-2)
Add-SyncedFile 'Román C1.jpg'
Remove-Item -LiteralPath (ServerFile 'Román C1.jpg')
Add-SyncedFile 'Román C2.jpg'
Remove-Item -LiteralPath (WorkFile 'Román C2.jpg')
# Without a baseline: the same content and time, the same content with another time, another content and size.
New-SampleFile (ServerFile 'Román E1.jpg') 'v1' $savedOnServer
Copy-WithTime (ServerFile 'Román E1.jpg') (WorkFile 'Román E1.jpg')
New-SampleFile (ServerFile 'Román E2.jpg') 'v1' $savedOnServer
Copy-WithTime (ServerFile 'Román E2.jpg') (WorkFile 'Román E2.jpg')
[System.IO.File]::SetLastWriteTimeUtc((WorkFile 'Román E2.jpg'), $now.AddDays(-1))
New-SampleFile (ServerFile 'Román E3.jpg') 'v1' $savedOnServer
New-SampleFile (WorkFile 'Román E3.jpg') "jiná v1 na $onPc" $now.AddDays(-1) -Larger
Assert-OtherSize (ServerFile 'Román E3.jpg') (WorkFile 'Román E3.jpg')
# Skipped (4.3): the thumbnails and the settings of Windows on both sides, a temporary file of an interrupted operation.
foreach ($side in $onServer, $onWork) {
    $thumbs = Join-Path $side 'Thumbs.db'
    [System.IO.File]::WriteAllBytes($thumbs, [byte[]](1..64))
    [System.IO.File]::SetAttributes($thumbs, [System.IO.FileAttributes]::Hidden -bor [System.IO.FileAttributes]::System)
    $ini = Join-Path $side 'desktop.ini'
    [System.IO.File]::WriteAllText($ini, "[ViewState]`r`nMode=`r`nVid=`r`nFolderType=Originals`r`n", $Utf8)
    [System.IO.File]::SetAttributes($ini, [System.IO.FileAttributes]::Hidden)
}
$leftoverInFolder = WorkFile 'Román A1.jpg.sf-0a1b2c3d.tmp'
[System.IO.File]::WriteAllText($leftoverInFolder, 'Přerušené stažení', $Utf8)
[System.IO.File]::SetLastWriteTimeUtc($leftoverInFolder, $now.AddHours(-2))
$expectedFolders.Add("Originals (UKÁZKA 1) – po spuštění Upraveno na $onPc, po F5 Konflikt; Souborů: 13 · ze serveru: 4 · z $($onPc): 2 · konflikty: 2 · smazané: 2")
$expectedFolders.Add('Originals – v okně Soubory složky Vynecháno: 3 (Thumbs.db, desktop.ini a dočasný soubor); Výpis: dočasný soubor StorageFerry v Originals po přerušené operaci')

# UKÁZKA 1 \ Nabídky: subfolders, a new subfolder on each side and a file open on the server by a colleague.
Use-ManagedFolder $sklepGroup 'Nabídky' $server $work
Add-SyncedFile 'Pohádky\Nabídka 2026-031.pdf'
Add-SyncedFile 'Pohádky\Nabídka 2026-033.pdf'
New-SampleFile (WorkFile 'Pohádky\Nabídka 2026-033.pdf') 'v2 s doplněnými položkami' $now.AddHours(-1)
Add-SyncedFile 'SKLEP\Nabídka 2026-040.pdf'
New-SampleFile (ServerFile 'SKLEP\2027\Nabídka 2027-001.pdf') 'v1' $now.AddHours(-7)
New-Folder (ServerFile 'Rýmy')
New-SampleFile (WorkFile 'Rýmy\Nová\Nabídka R-12.pdf') 'v1' $now.AddHours(-2)
Add-SyncedFile 'Souhrn nabídek.ods'
New-SampleFile (WorkFile 'Souhrn nabídek.ods') 'v2' $now.AddMinutes(-40)
New-LibreOfficeLock (ServerFile 'Souhrn nabídek.ods') 'Jana Dvořáková' 'PC-SKLEP' ((Get-Date).Date.AddHours(8).AddMinutes(10))
$expectedFolders.Add("Nabídky (UKÁZKA 1) – po spuštění Upraveno na $onPc, po F5 Stáhnout i nahrát; Souborů: 6 · ze serveru: 1 · z $($onPc): 2 · otevřené: 1 (Souhrn nabídek.ods: Jana Dvořáková, PC-SKLEP)")

# Dílna \ Fotky: the managed folder is missing on the server – nothing can be downloaded or uploaded, nothing is created.
Use-ManagedFolder $workshopGroup 'Fotky' $workshopServer $workshopWork
New-SampleFile (WorkFile 'Hoblík.jpg') 'v1' $now.AddHours(-3)
New-SampleFile (WorkFile 'Pila.jpg') 'v1' $now.AddHours(-3)
$expectedFolders.Add("Fotky (Dílna) – po spuštění Upraveno na $onPc, po F5 Na serveru chybí")

# Kancelář \ Podklady: the server on an address that never answers; the copy matches its baseline.
Use-ManagedFolder $officeGroup 'Podklady' "$UnreachableServer\$office" $officeWork
New-SampleFile (WorkFile 'Ceník práce.pdf') 'v1' $savedOnServer
Add-FolderBaseline 'Ceník práce.pdf' (WorkFile 'Ceník práce.pdf') (WorkFile 'Ceník práce.pdf')
$expectedFolders.Add('Podklady (Kancelář) – po spuštění Neověřeno, po F5 Server nedostupný (do 5 s)')

if ($mode) {
    # Sklep NAS \ Výkresy: the working folders on the NAS that never answers.
    Use-ManagedFolder $nasGroupEntry 'Výkresy' $nasServer "$UnreachableNas\$nasGroup"
    New-SampleFile (ServerFile 'Rozcestí R1.pdf') 'v1' $savedOnServer
    $expectedFolders.Add('Výkresy (Sklep NAS) – NAS nedostupný (do 5 s)')
}

# (The quotation marks „ “ end a string in double quotes in PowerShell, hence -f.)
$expectedM3b.Add(('Stažení, Originals: Román A2.jpg ze serveru, nové Román B1.jpg a Sklep 2027\Román D1.jpg (na {0} vznikne složka Sklep 2027); Román A5.jpg, E1 a E2 jen výchozí bod; konflikty A4 a E3 šedě; Román C2.jpg jen po zaškrtnutí „vrátit na {0}“' -f $onPc))
$expectedM3b.Add("Stažení, Nabídky: SKLEP\2027\Nabídka 2027-001.pdf (na $onPc vznikne složka SKLEP\2027)")
$expectedM3b.Add('Nahrání, Originals: nový Román B2.jpg, přepsaný bez zálohy Román A3.jpg; Román C1.jpg jen po zaškrtnutí „vrátit na server“; konflikty A4 a E3 šedě')
$expectedM3b.Add('Nahrání, Nabídky: nový Rýmy\Nová\Nabídka R-12.pdf s novou podsložkou Rýmy\Nová na serveru, přepsaný bez zálohy Pohádky\Nabídka 2026-033.pdf; Souhrn nabídek.ods šedě (otevřený na serveru)')
$expectedM3b.Add('Fotky a Podklady: stažení i nahrání zablokované; na serveru nic nevznikne a do Zálohy na serveru nic nepřibude')

# ---------------------------------------------------------------- Copies on the NAS (M4, docs/rozbor_m4.md, 16.1)

$nasState = $null
$expectedM4 = New-Object System.Collections.Generic.List[string]

# The state of the copy of a managed file in Working on the NAS, as the last synchronization recorded it.
function Add-NasState([string] $name) {
    $copy = Join-Path $nasWorking $name
    $facts = New-NasFacts $copy
    $facts.Insert(0, 'Path', $copy)
    $nasState.Files[($files | Where-Object { $_.FileName -eq $name }).Id] = [ordered]@{ Working = $facts; Current = $null }
}

if (-not $mode) {
    # Dílna: the root folder is missing on the NAS and the synchronization creates it. Revize: the folder above it is
    # missing too, so the group is skipped. Kancelář has no NAS.
    $sklepNas = Join-Path $nasRoot $sklep
    $nasWorking = Join-Path $sklepNas $Names.Working
    $nasBackup = Join-Path $sklepNas $Names.Backup
    $sklepGroup.NasRoot = $sklepNas
    $workshopGroup.NasRoot = Join-Path $nasRoot $workshop
    $revisionGroup.NasRoot = Join-Path (Join-Path $nasRoot 'chybí') $revision
    New-Folder $nasWorking
    New-Folder $nasBackup
    $nasState = New-NasState

    # The same copy without a state: adopted, nothing is copied.
    $name = 'Seznam nářadí.ods'
    Copy-WithTime (Join-Path $working $name) (Join-Path $nasWorking $name)
    $expectedM4.Add("$name – kopie v $($Names.Working) je stejná, jen se převezme")

    # As the last synchronization left it, the PC has a newer version: overwritten without a backup.
    $name = 'Stav sklepu nářadí.ods'
    Copy-WithTime (Join-Path $server $name) (Join-Path $nasWorking $name)
    Add-NasState $name
    $expectedM4.Add("$name – verze 1.7 z poslední synchronizace se přepíše verzí 1.8 bez zálohy")

    # Saved on the notebook after the last synchronization: to Backup on the NAS, then overwritten.
    $name = 'Měsíční přehled 2026-11.ods'
    Copy-WithTime (Join-Path $working $name) (Join-Path $nasWorking $name)
    Add-NasState $name
    New-Document (Join-Path $nasWorking $name) '11n' 'Doplněno na notebooku přímo na NAS' $now.AddHours(-6)
    $expectedM4.Add(('{0} – kopii na NAS změnil notebook: uloží se do složky {1} na NAS a pak se přepíše' -f $name, $Names.Backup))

    # Different and never synchronized: the same.
    $name = 'Nabídky materiálu.ods'
    New-Document (Join-Path $nasWorking $name) '0.8' 'Jiná verze na NAS' $now.AddDays(-5)
    $expectedM4.Add(('{0} – jiná kopie, ještě nesynchronizovaná: také se uloží do složky {1} na NAS a přepíše se' -f $name, $Names.Backup))

    # Different, but its backup is already there: overwritten, no second backup.
    $name = 'Ceník květin.ods'
    New-Document (Join-Path $nasWorking $name) '4' 'Starší ceník na NAS' $now.AddDays(-8)
    Copy-WithTime (Join-Path $nasWorking $name) (Join-Path $nasBackup (Get-BackupName $name (Get-Item -LiteralPath (Join-Path $nasWorking $name)).LastWriteTimeUtc))
    $expectedM4.Add("$name – jiná kopie, její záloha už na NAS je: přepíše se, druhá záloha nevznikne")

    # The same content with another time: overwritten without a backup.
    $name = 'Štítek románu.lbx'
    Copy-Item -LiteralPath (Join-Path $working $name) -Destination (Join-Path $nasWorking $name)
    [System.IO.File]::SetLastWriteTimeUtc((Join-Path $nasWorking $name), $now.AddDays(-1))
    $expectedM4.Add("$name – stejný obsah, jen jiný čas: přepíše se bez zálohy")

    # An older version that is open on the notebook.
    $name = 'Evidence klíčů.xlsx'
    New-Document (Join-Path $nasWorking $name) '0.9' 'Starší verze na NAS' $now.AddDays(-6)
    Add-NasState $name
    New-LibreOfficeLock (Join-Path $nasWorking $name) $env:USERNAME 'NOTEBOOK' ((Get-Date).AddHours(-1))
    $expectedM4.Add("$name – kopie v $($Names.Working) na NAS je otevřená: NEZKOPÍRUJE SE")

    $expectedM4.Add("Ceník dodavatele.xlsx – na NAS není, na PC je otevřený: zkopíruje se naposledy uložená verze")

    # Missing on the PC: the copy on the NAS stays.
    $name = 'Instrukce 2026.ods'
    Copy-WithTime (Join-Path $server $name) (Join-Path $nasWorking $name)
    Add-NasState $name
    $expectedM4.Add("$name – v $($Names.Working) na PC chybí: kopie na NAS zůstane")

    # One backup is there already, the others are missing; a folder of last year moves to Archive on the NAS.
    $there = Get-BackupName 'Instrukce 2026.ods' $savedOnServer
    Copy-WithTime (Join-Path $backup $there) (Join-Path $nasBackup $there)
    New-Document (Join-Path (Join-Path $nasBackup "$lastYear-10-15") 'Seznam nářadí.ods') '1.9' 'Starší ruční záloha na NAS' (Get-Date -Year $lastYear -Month 10 -Day 15 -Hour 9 -Minute 0 -Second 0).ToUniversalTime()
    $expectedM4.Add("$($Names.Backup) na NAS – chybějící zálohy z PC přibudou, loňská rovnou do $($Names.Archive)\$lastYear; tam se přesune i složka $lastYear-10-15")

    # Managed folders: Labels and Nabídky are missing on the NAS as a whole.
    $expectedM4.Add('Labels a Nabídky – na NAS nejsou: vytvoří se i se soubory')
    $nasPictures = Join-Path $sklepNas 'Originals'
    $facts = [ordered]@{}
    New-SampleFile (Join-Path $nasPictures 'Román A3.jpg') 'v1' $savedOnServer
    $facts['Román A3.jpg'] = New-NasFacts (Join-Path $nasPictures 'Román A3.jpg')
    New-SampleFile (Join-Path $nasPictures 'Román A4.jpg') 'v1' $savedOnServer
    $facts['Román A4.jpg'] = New-NasFacts (Join-Path $nasPictures 'Román A4.jpg')
    New-SampleFile (Join-Path $nasPictures 'Román A4.jpg') 'upraveno na NAS' $now.AddHours(-3)
    New-SampleFile (Join-Path $nasPictures 'Román E3.jpg') 'jiná v1 na NAS' $now.AddDays(-2)
    Assert-OtherSize (Join-Path $nasPictures 'Román E3.jpg') (Join-Path (Join-Path $work 'Originals') 'Román E3.jpg')
    New-SampleFile (Join-Path $nasPictures 'Román Z1.jpg') 'v1' $now.AddDays(-9)
    $picturesId = ($sklepGroup.ManagedFolders | Where-Object { $_.Name -eq 'Originals' }).Id
    $nasState.Folders[$picturesId] = [ordered]@{ Path = $nasPictures; Files = $facts }
    $expectedM4.Add('Originals – Román A3.jpg se přepíše bez zálohy, chybějící soubory přibudou')
    $expectedM4.Add('Originals – Román A4.jpg a Román E3.jpg změnilo na NAS něco jiného: NEPŘEPÍŠÍ SE')
    $expectedM4.Add('Originals – Román Z1.jpg je jen na NAS: zůstane a Výpis ho uvede')
    $expectedM4.Add('Dílna – kořenová složka na NAS chybí: vytvoří se')
    $expectedM4.Add('Revize – na NAS chybí i složka nad kořenovou: SKUPINA SE PŘESKOČÍ')
    $expectedM4.Add('Blok PC a NAS: Naposledy teď, nezkopírováno: 4 (Evidence klíčů.xlsx, Román A4.jpg, Román E3.jpg a skupina Revize)')
}

Save-Data $groups $nasState

# ---------------------------------------------------------------- What to do now

Write-HowToStart 'Zkušební stavy jsou připravené'
Write-Lines 'Po spuštění se zkontrolují jen pracovní složky; Zkontrolovat server (F5) pak ukáže:' $expected
Write-Lines 'Spravované složky (M3b) – řádky za soubory svých skupin:' $expectedFolders
Write-Lines 'Stáhnout z firmy a Nahrát do firmy (M3) zapisují jen do této zkušební složky:' $expectedM3
Write-Lines 'Spravované složky ve stejných oknech (M3b), s výchozím výběrem:' $expectedM3b
if ($mode) {
    Write-Host 'V přechodném režimu se na NAS nesynchronizuje: tlačítko Synchronizovat teď není vidět.'
    Write-Host ''
}
else {
    Write-Lines "První Synchronizovat teď (M4) zapisuje jen do $nasRoot, které zastupuje NAS:" $expectedM4
}
Write-Host 'Skutečný otevřený soubor: otevřete některý .ods v LibreOffice ve složce server, F5 ukáže Otevřený na tomto počítači.'
Write-Cleanup

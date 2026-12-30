# Copyright (C) 2026 Bezda86
# SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

#Requires -Version 5.1

<#
.SYNOPSIS
    Vydání StorageFerry: sestaví a zkontroluje program, zabalí instalátor, portable a balíček pro aktualizaci
    a podepíše seznam vydání (docs/rozbor_m5.md, oddíl 8).

.DESCRIPTION
    Zastaví se na první chybě. Podpisový klíč otevírá jen tools/podpis.cs a heslo se píše do okna. Na GitHub se nahraje
    jen koncept, a to až po potvrzení; zveřejňuje se v prohlížeči.

    S -Zkouska vytvoří verze 0.0.1 až 0.0.3 aplikace StorageFerryTest: má vlastní název, data, zámek i klíče a místo
    GitHubu čte složku github v -Slozka. Skutečné aplikace ani jejích dat se nedotkne a na GitHub nic neposílá.

    Skript zapisuje do -Slozka a do nové složky publish\vydani-… v repozitáři, kterou na konci smaže; balíčky a
    mezisoubory si .NET ukládá tam, kam vždycky. Nic neinstaluje a vytvořené programy nespouští.

.PARAMETER Slozka
    Nová nebo prázdná složka mimo repozitář, kam přijde výsledek. S -JenKontrola složka s publikovaným programem.

.PARAMETER Klic
    Soubor s podpisovým klíčem (.pem) pro ostré vydání.

.PARAMETER Zkouska
    Zkušební verze místo ostrého vydání.

.PARAMETER Overit
    Stáhne zveřejněné vydání stejnou cestou jako aplikace a porovná všechny soubory s podepsaným seznamem.

.PARAMETER JenKontrola
    Jen zkontroluje složku s programem, který by se vydal: verzi, licence, klíče a cesty z tohoto počítače.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\vydani.ps1 -Zkouska -Slozka SLOZKA

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\vydani.ps1 -Slozka SLOZKA -Klic KLIC.pem

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\vydani.ps1 -Overit -Slozka SLOZKA
#>
[CmdletBinding(DefaultParameterSetName = 'Vydani')]
param(
    [Parameter(Mandatory = $true)]
    [string] $Slozka,

    [Parameter(Mandatory = $true, ParameterSetName = 'Vydani')]
    [string] $Klic,

    [Parameter(Mandatory = $true, ParameterSetName = 'Zkouska')]
    [switch] $Zkouska,

    [Parameter(Mandatory = $true, ParameterSetName = 'Overit')]
    [switch] $Overit,

    [Parameter(Mandatory = $true, ParameterSetName = 'Kontrola')]
    [switch] $JenKontrola
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$Root = Split-Path $PSScriptRoot
$Utf8 = New-Object System.Text.UTF8Encoding $false
$TrialName = 'StorageFerryTest'

# SHA-256 of vpk.1.2.161.nupkg from nuget.org. NuGet locks only the packages of the projects, not the tools; a change of
# the version in .config/dotnet-tools.json needs the hash of the new package here.
$VpkSha256 = 'AC9BE73846D9A7A76483F8684ABD1503CD50703B992727429DCDC045589C5E08'

# ---------------------------------------------------------------- Common

function Write-Step([string] $text) {
    Write-Host ''
    Write-Host "== $text" -ForegroundColor Cyan
}

# Runs a program with its output on the screen and stops when it fails.
function Invoke-Program([string] $program, [string[]] $arguments) {
    & $program $arguments | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "$program $($arguments[0]) skončil s chybou $LASTEXITCODE."
    }
}

# The tool with the keys and the signature. Only a trial gives it the password; otherwise it asks in the window.
function Invoke-Signer([string[]] $arguments, [string] $password = '') {
    $all = @('run', 'tools/podpis.cs', '--') + $arguments
    if ($password -eq '') { & dotnet $all } else { $password | & dotnet $all }
    if ($LASTEXITCODE -ne 0) {
        throw 'Nástroj pro podpis skončil s chybou.'
    }
}

function Test-Inside([string] $path, [string] $folder) {
    return ($path.TrimEnd('\') + '\').StartsWith($folder.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)
}

# The result goes to a new or empty folder outside the repository and outside the data of the application.
function Get-TargetFolder([string] $path) {
    if (-not [System.IO.Path]::IsPathRooted($path)) {
        throw "Zadejte úplnou cestu ke složce, ne $path."
    }
    $full = [System.IO.Path]::GetFullPath($path).TrimEnd('\')
    if (Test-Inside $full $Root) {
        throw "Složka $full je v repozitáři. Zvolte jinou, mimo něj."
    }
    foreach ($name in 'StorageFerry', $TrialName) {
        if (Test-Inside $full (Join-Path $env:APPDATA $name)) {
            throw "Ve složce $full jsou data aplikace. Zvolte jinou."
        }
    }
    if ((Test-Path -LiteralPath $full) -and @(Get-ChildItem -LiteralPath $full -Force).Count -gt 0) {
        throw "Složka $full není prázdná. Skript zapisuje jen do nové nebo prázdné složky."
    }
    New-Item -ItemType Directory -Force -Path $full | Out-Null
    return $full
}

function Read-Xml([string] $path) {
    $xml = New-Object System.Xml.XmlDocument
    $xml.Load((Join-Path $Root $path))
    return $xml
}

function Get-ProjectVersion {
    return (Read-Xml 'Directory.Build.props').SelectSingleNode('//Version').InnerText
}

# The public parts of the keys in the code; an empty one is left out.
function Get-PublicKeys {
    $source = [System.IO.File]::ReadAllText((Join-Path $Root 'src\StorageFerry.Core\Updates\ReleaseKeys.cs'))
    foreach ($name in 'Main', 'Backup') {
        if ($source -match "const string $name = `"([^`"]+)`";") { $Matches[1] }
    }
}

# owner/name of the repository the application takes new versions from.
function Get-Repository {
    $source = [System.IO.File]::ReadAllText((Join-Path $Root 'src\StorageFerry.Core\Updates\ReleaseAddress.cs'))
    if ($source -notmatch '"https://github\.com/([^/"]+/[^/"]+)/releases/"') {
        throw 'V ReleaseAddress.cs není adresa vydání.'
    }
    return $Matches[1]
}

# The changes of the version for the window What's new, one on each line.
function Get-News([string] $version, [string] $file = 'Strings.resx') {
    $name = 'WhatsNew_' + $version.Replace('.', '_')
    $text = (Read-Xml "src\StorageFerry.Localization\$file").SelectSingleNode("/root/data[@name='$name']/value")
    if ($text) { $text.InnerText.Trim() } else { '' }
}

# ---------------------------------------------------------------- 1. What a real release needs

# Everything that is missing, one line each; nothing = the release can start.
function Get-Obstacles([string] $version, [string] $key) {
    if (@(Get-PublicKeys | Select-Object -Unique).Count -ne 2) {
        'V ReleaseKeys.cs nejsou obě veřejné části klíčů (tools/podpis.cs, příkaz klic).'
    }
    if (-not (Test-Path -LiteralPath $key -PathType Leaf)) {
        "Soubor s klíčem $key neexistuje."
    }

    if (@(& git status --porcelain).Count -gt 0) {
        'V repozitáři jsou neuložené změny.'
    }
    if (@(& git tag --points-at HEAD) -cnotcontains "v$version") {
        "Commit nemá tag v$version (verze v Directory.Build.props)."
    }
    $repository = Get-Repository
    $origin = "$(& git config --get remote.origin.url)"
    if ($origin -notmatch ('^https://github\.com/' + [regex]::Escape($repository) + '(\.git)?$')) {
        "Vydává se z místní kopie https://github.com/$repository, tahle má origin '$origin'."
    }
    else {
        & git fetch --quiet origin main
        if ($LASTEXITCODE -eq 0) { & git merge-base --is-ancestor HEAD origin/main }
        if ($LASTEXITCODE -ne 0) { 'Commit není v origin/main, nebo se ho nepodařilo načíst z GitHubu.' }

        $visibility = if (Get-Command gh -ErrorAction SilentlyContinue) { & gh api "repos/$repository" --jq .visibility }
        if ($visibility -ne 'public') {
            "Program gh chybí, není přihlášený, nebo $repository není veřejný a aplikace by v něm vydání nenašla."
        }
    }

    $changes = [System.IO.File]::ReadAllText((Join-Path $Root 'CHANGELOG.md'))
    if ($changes -notmatch ('(?m)^## ' + [regex]::Escape($version) + '\b')) {
        "V CHANGELOG.md chybí oddíl verze $version."
    }
    foreach ($file in 'Strings.resx', 'Strings.de.resx', 'Strings.cs.resx') {
        if ((Get-News $version $file) -eq '') { "V $file chybí text Co je nového pro verzi $version." }
    }
}

# ---------------------------------------------------------------- 2 and 3. Packages, build and tests

function Restore-Packages {
    Write-Step 'Balíčky podle zapsaných otisků'
    Invoke-Program dotnet @('restore', 'StorageFerry.slnx', '--locked-mode', '--artifacts-path', (Join-Path $Work 'testy'), '--disable-build-servers')
    Invoke-Program dotnet @('tool', 'restore')

    $version = (Get-Content -Raw '.config\dotnet-tools.json' | ConvertFrom-Json).tools.vpk.version
    $folder = "$(& dotnet nuget locals global-packages --list)" -replace '^global-packages:\s*', ''
    $hash = (Get-FileHash -LiteralPath (Join-Path $folder "vpk\$version\vpk.$version.nupkg") -Algorithm SHA256).Hash
    if ($hash -ne $VpkSha256) {
        throw "Balíček vpk $version má jiný otisk, než je v tomto skriptu ($hash)."
    }
}

function Invoke-Tests {
    Write-Step 'Sestavení a testy'
    $tests = Join-Path $Work 'testy'
    Invoke-Program dotnet @('build', 'StorageFerry.slnx', '-c', 'Release', '-p:RestoreLockedMode=true', '--artifacts-path', $tests, '--disable-build-servers', '-v', 'quiet')
    Invoke-Program (Join-Path $tests 'bin\StorageFerry.Tests\release\StorageFerry.Tests.exe') @('--progress', 'off')
}

# ---------------------------------------------------------------- 4 and 5. The program and its check

# With ContinuousIntegrationBuild the paths of the source code are only /_/ in the program. Every version is built in
# a folder of its own: a program that backs the repository up to a cloud holds new files for a while and a build over
# them would fail.
function Publish-Program([string] $version, [string] $target, [string[]] $trial = @()) {
    Write-Step "Program verze $version"
    Invoke-Program dotnet (@('publish', 'src\StorageFerry.App\StorageFerry.App.csproj', '-p:PublishProfile=Release', '-p:ContinuousIntegrationBuild=true', "-p:Version=$version",
        '-p:RestoreLockedMode=true', '--artifacts-path', (Join-Path $Work $version), '-o', $target, '--disable-build-servers', '-v', 'quiet') + $trial)
}

# A text as a program has it inside: in UTF-8 or UTF-16, each byte as one character.
$Bytes = [System.Text.Encoding]::GetEncoding(28591)
function Get-Encoded([string] $text) {
    $Bytes.GetString([System.Text.Encoding]::UTF8.GetBytes($text))
    $Bytes.GetString([System.Text.Encoding]::Unicode.GetBytes($text))
}

# The latest .NET of the channel by the list of Microsoft.
function Get-LatestDotnet([string] $channel) {
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    $index = Invoke-RestMethod -UseBasicParsing 'https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json'
    return ($index.'releases-index' | Where-Object { $_.'channel-version' -eq $channel }).'latest-runtime'
}

function Get-DotnetOf([string] $program) {
    $config = Get-Content -Raw -LiteralPath (Join-Path $program 'StorageFerry.runtimeconfig.json') | ConvertFrom-Json
    return $config.runtimeOptions.includedFrameworks.version | Select-Object -Unique
}

# What is wrong with a published program, one line each. Neither a path nor a name from this computer may be in it.
function Get-ProgramProblems([string] $program, [string] $version, [string[]] $keys, [string] $trialReleases = '') {
    $exe = Join-Path $program 'StorageFerry.exe'
    if (-not (Test-Path -LiteralPath $exe)) {
        "Ve složce $program není StorageFerry.exe."
        return
    }

    $expected = "$version+$(& git rev-parse HEAD)"
    $actual = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($exe).ProductVersion
    if ($actual -cne $expected) {
        "StorageFerry.exe je verze $actual, ne $expected."
    }
    foreach ($license in 'LICENSE', 'NOTICE.txt', 'licenses\Velopack.txt', 'licenses\dotnet.txt', 'licenses\dotnet-third-party-notices.txt', 'licenses\dotnet-library-license.txt') {
        $file = Get-Item -LiteralPath (Join-Path $program $license) -ErrorAction SilentlyContinue
        if (-not $file -or $file.Length -eq 0) { "Chybí licence $license." }
    }
    foreach ($symbols in Get-ChildItem -LiteralPath $program -Recurse -Filter '*.pdb') {
        "Ladicí informace $($symbols.Name) do vydání nepatří."
    }

    # The folder that stands for GitHub is in the trial on purpose; the rest is checked like in a release.
    $contents = [ordered]@{}
    foreach ($file in Get-ChildItem -LiteralPath $program -Recurse -File | Where-Object { $_.Name -match '^StorageFerry.*\.(exe|dll)$' }) {
        $content = $Bytes.GetString([System.IO.File]::ReadAllBytes($file.FullName))
        if ($trialReleases -ne '') {
            foreach ($text in Get-Encoded $trialReleases) { $content = $content.Replace($text, '') }
        }
        $contents[$file.FullName.Substring($program.Length + 1)] = $content
    }

    $forbidden = [ordered]@{ 'cesta ke zdrojovému kódu' = @($Root); 'složka uživatele' = @($env:USERPROFILE) }
    if ($trialReleases -eq '') { $forbidden['zkušební hodnota'] = @($TrialName, 'TrialReleases', 'TrialKey') }
    foreach ($kind in $forbidden.Keys) {
        foreach ($text in $forbidden[$kind] | ForEach-Object { $_; $_.Replace('\', '/') } | Select-Object -Unique) {
            foreach ($name in $contents.Keys) {
                if (Get-Encoded $text | Where-Object { $contents[$name].IndexOf($_, [StringComparison]::OrdinalIgnoreCase) -ge 0 }) {
                    "V $name je ${kind}: $text"
                }
            }
        }
    }

    $found = @($keys | Where-Object { $key = $_; Get-Encoded $key | Where-Object { @($contents.Values) -clike "*$([WildcardPattern]::Escape($_))*" } })
    if ($found.Count -ne 2) {
        'V programu nejsou oba veřejné klíče.'
    }
}

function Assert-Program([string] $program, [string] $version, [string[]] $keys, [string] $trialReleases = '') {
    $problems = @(Get-ProgramProblems $program $version $keys $trialReleases)

    $dotnet = "$(Get-DotnetOf $program)"
    $latest = try { Get-LatestDotnet ($dotnet -replace '^(\d+\.\d+).*$', '$1') } catch { "nezjištěno, $($_.Exception.Message)" }
    if ($dotnet -cne $latest) {
        $text = "V programu je .NET $dotnet, poslední je $latest."
        if ($trialReleases -eq '') { $problems += $text } else { Write-Host $text -ForegroundColor Yellow }
    }
    if ($problems.Count -gt 0) {
        throw "Program se vydat nedá:`n  " + ($problems -join "`n  ")
    }
    Write-Host "Kontrola programu: v pořádku, .NET $dotnet."
}

# ---------------------------------------------------------------- 6 and 7. The packages and the signature

function New-Packages([string] $program, [string] $name, [string] $version, [string] $target) {
    Write-Step "Instalátor, portable a balíček $name $version"
    Invoke-Program dotnet @('vpk', 'pack', '--packId', $name, '--packVersion', $version, '--packDir', $program, '--mainExe', 'StorageFerry.exe', '--packTitle', $name,
        '--packAuthors', 'Bezda86', '--icon', 'design\ikona\StorageFerry.ico', '--delta', 'None', '--runtime', 'win-x64', '--outputDir', $target, '--skip-updates', '--yes')
}

# ---------------------------------------------------------------- 8 to 10. The release

# The text for the page of the release and the names of its files. The hashes come from the signed list, which the tool
# has just verified.
function New-ReleasePage([string] $files, [string] $name, [string] $version, [string] $page) {
    $signed = Get-Content -Raw -LiteralPath (Join-Path $files "$name-releases.json") | ConvertFrom-Json
    $list = $Utf8.GetString([Convert]::FromBase64String($signed.List)) | ConvertFrom-Json
    $lines = @((Get-News $version) -split "`n" | Where-Object { $_.Trim() } | ForEach-Object { "- $($_.Trim())" }) + @('', '| File | SHA-256 |', '|---|---|') +
        @($list.Downloads | ForEach-Object { "| ``$($_.FileName)`` | ``$($_.SHA256.ToLowerInvariant())`` |" }) +
        @('', 'Setup.exe installs the application, Portable.zip is a folder that runs without an installation. The application updates both.')
    [System.IO.File]::WriteAllLines($page, [string[]] $lines, $Utf8)
    return @($list.Assets.FileName) + "$name-releases.json" + @($list.Downloads.FileName) | ForEach-Object { Join-Path $files $_ }
}

function New-Release([string] $target, [string] $key) {
    $version = Get-ProjectVersion
    $obstacles = @(Get-Obstacles $version $key)
    if ($obstacles.Count -gt 0) {
        throw "Verzi $version zatím vydat nejde:`n  " + ($obstacles -join "`n  ")
    }

    $target = Get-TargetFolder $target
    $program = Join-Path $target 'program'
    $files = Join-Path $target 'vydani'
    Restore-Packages
    Invoke-Tests
    Publish-Program $version $program
    Assert-Program $program $version @(Get-PublicKeys)
    $symbols = (New-Item -ItemType Directory -Path (Join-Path $target 'ladici-informace')).FullName
    Copy-Item (Join-Path $Work "$version\bin\StorageFerry.App\release_win-x64\StorageFerry*.pdb") $symbols

    New-Packages $program 'StorageFerry' $version $files
    Write-Step 'Podpis seznamu'
    Invoke-Signer @('podepis', $files, $key)

    $page = Join-Path $target 'stranka-vydani.md'
    $uploaded = New-ReleasePage $files 'StorageFerry' $version $page

    Write-Step 'Koncept vydání na GitHubu'
    Write-Host "Program ke kontrole je v $program, text stránky v $page."
    if ((Read-Host "Nahrát koncept vydání v$version do $(Get-Repository)? Napište ano") -cne 'ano') {
        Write-Host 'Nic se nenahrálo. Hotové soubory zůstaly ve složce.'
        return
    }
    Invoke-Program gh (@('release', 'create', "v$version", '--repo', (Get-Repository), '--draft', '--verify-tag', '--title', "StorageFerry $version", '--notes-file', $page) + $uploaded)
    Write-Host 'Zveřejněte koncept v prohlížeči, potom spusťte skript s -Overit a otisky zapište do CHANGELOG.md.'
}

# ---------------------------------------------------------------- The trial

# Special characters of MSBuild in a value on the command line.
function Get-Property([string] $name, [string] $value) {
    return "-p:$name=" + [regex]::Replace($value, '[%$@'';?*(),]', { param($match) '%{0:X2}' -f [int][char] $match.Value })
}

function New-Trial([string] $target) {
    $target = Get-TargetFolder $target
    $releases = Join-Path $target 'github'
    New-Item -ItemType Directory -Path $releases | Out-Null
    Restore-Packages
    Invoke-Tests

    Write-Step 'Zkušební klíče'
    # The password is nowhere else than here, so nobody can sign with these keys when the script ends.
    $password = [guid]::NewGuid().ToString('N')
    $public = [ordered]@{}
    foreach ($name in 'hlavni', 'zalozni', 'cizi') {
        $public[$name] = Invoke-Signer @('klic', (Join-Path $target "klice\$name.pem"), '--zkouska') $password | Select-Object -Last 1
    }
    $keys = @($public.hlavni, $public.zalozni)
    $trial = @('-p:StorageFerryTrial=true', (Get-Property 'TrialReleases' $releases), (Get-Property 'TrialKeyMain' $keys[0]), (Get-Property 'TrialKeyBackup' $keys[1]))
    $list = "$TrialName-releases.json"

    foreach ($version in '0.0.1', '0.0.2', '0.0.3') {
        $program = Join-Path $Work "$version\program"
        $files = Join-Path $target $version
        Publish-Program $version $program $trial
        Assert-Program $program $version $keys $releases
        New-Packages $program $TrialName $version $files

        $signing = @('podepis', $files, '', '--zkouska', '--balicek', $TrialName, '--klice', '')
        if ($version -eq '0.0.3') {
            # Signed by a key the application does not know.
            $signing[2] = Join-Path $target 'klice\cizi.pem'
            $signing[7] = $public.cizi
            Invoke-Signer $signing $password
            $badList = (New-Item -ItemType Directory -Path (Join-Path $target '0.0.3-spatny-podpis')).FullName
            Move-Item -LiteralPath (Join-Path $files $list) $badList
        }

        # The last version is signed by the backup key: the application takes both.
        $signing[2] = Join-Path $target ('klice\' + $(if ($version -eq '0.0.3') { 'zalozni' } else { 'hlavni' }) + '.pem')
        $signing[7] = $keys -join ','
        Invoke-Signer $signing $password
        New-ReleasePage $files $TrialName $version (Join-Path $files 'stranka-vydani.md') | Out-Null
    }

    Write-Step 'Složka místo GitHubu a pokažená vydání'
    Copy-Item -LiteralPath (Join-Path $target "0.0.2\$list"), (Join-Path $target "0.0.2\$TrialName-0.0.2-full.nupkg") $releases

    # The right list and another package of the same size.
    $bad = (New-Item -ItemType Directory -Path (Join-Path $target '0.0.3-spatny-balicek')).FullName
    Copy-Item -LiteralPath (Join-Path $target "0.0.3\$list") $bad
    $package = [System.IO.File]::ReadAllBytes((Join-Path $target "0.0.3\$TrialName-0.0.3-full.nupkg"))
    $package[$package.Length / 2] = $package[$package.Length / 2] -bxor 1
    [System.IO.File]::WriteAllBytes((Join-Path $bad "$TrialName-0.0.3-full.nupkg"), $package)

    # Data of a later version of the application (docs/rozbor_m5.md, 7).
    $data = (New-Item -ItemType Directory -Path (Join-Path $target 'data-z-novejsi-verze')).FullName
    foreach ($name in 'settings.json', 'state.json') {
        [System.IO.File]::WriteAllText((Join-Path $data $name), '{ "SchemaVersion": 99, "Language": "cs" }', $Utf8)
    }

    Write-Host ''
    Write-Host "Hotovo v $target`:" -ForegroundColor Green
    Write-Host '  0.0.1, 0.0.2, 0.0.3     instalátor, portable, balíček a podepsaný seznam každé verze'
    Write-Host '  github                  místo GitHubu: vydaná je verze 0.0.2'
    Write-Host '  0.0.3-spatny-podpis     seznam podepsaný cizím klíčem'
    Write-Host '  0.0.3-spatny-balicek    platný seznam a změněný balíček'
    Write-Host '  data-z-novejsi-verze    složka dat s vyšší verzí schématu'
}

# ---------------------------------------------------------------- Start

# In the repository: only the paths in it are shortened to /_/ in the program and the tests look for the source code above them.
$Work = Join-Path $Root "publish\vydani-$(Get-Date -Format 'yyyyMMdd-HHmmss')"
$exitCode = 0
Push-Location $Root
try {
    switch ($PSCmdlet.ParameterSetName) {
        'Zkouska' { New-Trial $Slozka }
        'Overit' { Invoke-Signer @('stahni', (Get-TargetFolder $Slozka)) }
        'Kontrola' {
            $problems = @(Get-ProgramProblems ([System.IO.Path]::GetFullPath($Slozka).TrimEnd('\')) (Get-ProjectVersion) @(Get-PublicKeys))
            if ($problems.Count -gt 0) { throw "Program se vydat nedá:`n  " + ($problems -join "`n  ") }
            Write-Host 'Program je v pořádku.'
        }
        default { New-Release $Slozka $Klic }
    }
}
catch {
    Write-Host ''
    Write-Host "Zastaveno: $($_.Exception.Message)" -ForegroundColor Red
    $exitCode = 1
}
finally {
    Pop-Location
    if (Test-Path -LiteralPath $Work) {
        try { Remove-Item -LiteralPath $Work -Recurse -Force }
        catch { Write-Host "Pracovní složku $Work drží jiný program. Smažte ji ručně." -ForegroundColor Yellow }
    }
}
exit $exitCode

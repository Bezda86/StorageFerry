// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

#:project ../src/StorageFerry.Core/StorageFerry.Core.csproj
#:property PublishAot=false

// The keys and the signature of the list of releases (docs/rozbor_m5.md, 3 and 8.1). Runs only on the computer of the
// author: dotnet run tools/podpis.cs. The password is typed into the console, never into a command. The signed list is
// verified by the same class of StorageFerry.Core as in the application.
//
// Only a trial (--zkouska, used by tools/vydani.ps1 -Zkouska) takes the password from the standard input and other keys and
// another name of the package than those in the code. Such a list the released application refuses.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StorageFerry.Core.Updates;

const int MinPasswordLength = 16;
const string Usage = """
    Klíče a podpis seznamu vydání (docs/rozbor_m5.md, oddíl 3):

      dotnet run tools/podpis.cs -- klic SOUBOR.pem
          vytvoří podpisový klíč pod heslem a vypíše jeho veřejnou část pro ReleaseKeys.cs
      dotnet run tools/podpis.cs -- klic-over SOUBOR.pem
          ověří soubor s klíčem a heslo a vypíše, jestli je to hlavní, nebo záložní klíč aplikace; nic nezapisuje
      dotnet run tools/podpis.cs -- podepis SLOZKA KLIC.pem
          doplní do seznamu z vpk soubory pro první instalaci, seznam podepíše a hotový soubor ověří
      dotnet run tools/podpis.cs -- over SLOZKA
          ověří podpis seznamu a podle něj velikost a SHA-256 všech souborů vydání ve složce
      dotnet run tools/podpis.cs -- stahni SLOZKA
          stáhne poslední vydání z GitHubu stejnou třídou jako aplikace a ověří ho

    Jen pro zkoušku (tools/vydani.ps1 -Zkouska): --zkouska --balicek NAZEV --klice VEREJNY1,VEREJNY2
    """;

try
{
    var options = Options.Parse(args);
    return (options?.Command, options?.Paths) switch
    {
        ("klic", [var file]) => CreateKey(file, options),
        ("klic-over", [var file]) => CheckKey(file, options),
        ("podepis", [var folder, var key]) => Sign(folder, key, options),
        ("over", [var folder]) => Check(folder, options),
        ("stahni", [var folder]) => await DownloadAsync(folder, options),
        _ => Fail(Usage, 2),
    };
}
catch (UntrustedReleaseException)
{
    return Fail("Seznam nemá platný podpis klíčem, který zná aplikace.");
}
catch (CryptographicException)
{
    return Fail("Klíč se nepodařilo otevřít: heslo nesedí, nebo soubor není klíč z tohoto nástroje.");
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or HttpRequestException)
{
    return Fail(ex.Message);
}

static int CreateKey(string file, Options options)
{
    var path = Path.GetFullPath(file);
    for (var folder = Path.GetDirectoryName(path); folder is not null; folder = Path.GetDirectoryName(folder))
    {
        if (Path.Exists(Path.Combine(folder, ".git")))
            return Fail($"Klíč nepatří do repozitáře ({folder}). Zvolte složku mimo něj a mimo složky, které se synchronizují.");
    }
    if (Path.Exists(path))
        return Fail($"{path} už existuje, nepřepíšu ho.");

    var password = ReadPassword($"Heslo ke klíči (aspoň {MinPasswordLength} znaků): ", options);
    if (password.Length < MinPasswordLength)
        return Fail($"Heslo má jen {password.Length} znaků. Klíč nevznikl.");
    if (!options.IsTrial && ReadPassword("Heslo ještě jednou: ", options) != password)
        return Fail("Hesla se liší. Klíč nevznikl.");

    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var pem = key.ExportEncryptedPkcs8PrivateKeyPem(password, new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 600_000));
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    using (var output = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write)))
        output.WriteLine(pem);

    Console.Error.WriteLine($"Klíč je v {path}. Veřejná část:");
    Console.WriteLine(Convert.ToBase64String(OpenKey(path, password).ExportSubjectPublicKeyInfo()));
    return 0;
}

// Says which key of the application the file holds. Only a signature that the application accepts proves it, so a wrong
// password, a damaged copy and a foreign key are all found. Writes nothing.
static int CheckKey(string file, Options options)
{
    if (options.Keys.Count == 0)
        return Fail("V ReleaseKeys.cs nejsou obě veřejné části klíčů, není s čím klíč porovnat.");
    if (!File.Exists(file))
        return Fail($"Soubor {Path.GetFullPath(file)} neexistuje.");

    using var key = OpenKey(file, ReadPassword("Heslo ke klíči: ", options));
    var signed = SignedBy(key, "Zkouška podpisu"u8.ToArray());
    foreach (var (publicKey, name) in options.Keys.Zip(["hlavní klíč (Main)", "záložní klíč (Backup)"]))
    {
        if (!IsAccepted(signed, publicKey))
            continue;
        Console.WriteLine($"Heslo sedí a zkušební podpis platí. Je to {name}.");
        return 0;
    }
    return Fail("Heslo sedí, ale tenhle klíč aplikace nezná: není to hlavní ani záložní klíč z ReleaseKeys.cs. Vydání jím nepodepisujte.");
}

static int Sign(string folder, string keyFile, Options options)
{
    if (options.Keys.Count == 0)
        return Fail("V ReleaseKeys.cs nejsou obě veřejné části klíčů, ostré vydání nejde podepsat.");

    var target = Path.Combine(folder, options.ListFile);
    if (Path.Exists(target))
        return Fail($"{target} už existuje, nepřepíšu ho.");

    // What vpk wrote about the package has to be true, and both files for the first installation have to be there.
    var written = File.ReadAllBytes(Path.Combine(folder, "releases.win.json"));
    if (ReleaseList.Parse(written, options.Package).Releases is not [var release])
        return Fail($"V releases.win.json není právě jeden úplný balíček {options.Package}.");
    if (!release.Package.Matches(Path.Combine(folder, release.Package.FileName)))
        return Fail($"{release.Package.FileName} chybí, nebo nesedí s tím, co o něm zapsal vpk.");
    var downloads = options.Downloads.Select(name => Path.Combine(folder, name)).ToList();
    if (downloads.Find(path => !File.Exists(path)) is { } missing)
        return Fail($"Chybí {missing}.");

    var list = ReleaseList.AddDownloads(written, downloads.Select(ReleaseFile.Of));
    using var key = OpenKey(keyFile, ReadPassword("Heslo ke klíči: ", options));
    var file = SignedBy(key, list);
    SignedReleaseList.Verify(file, options.Keys);
    File.WriteAllBytes(target, file);
    return Check(folder, options);
}

static int Check(string folder, Options options)
{
    if (options.Keys.Count == 0)
        return Fail("V ReleaseKeys.cs nejsou obě veřejné části klíčů, není čím podpis ověřit.");

    var signed = SignedReleaseList.Verify(File.ReadAllBytes(Path.Combine(folder, options.ListFile)), options.Keys);
    var list = ReleaseList.Parse(signed, options.Package);
    if (list.Releases is not [var release] || !options.Downloads.ToHashSet().SetEquals(list.Downloads.Select(file => file.FileName)))
        return Fail("V podepsaném seznamu není právě jeden balíček a k němu Setup.exe a Portable.zip.");

    Console.WriteLine($"Podpis platí, verze {release.Version}.");
    var wrong = 0;
    foreach (var file in list.Downloads.Append(release.Package))
    {
        var matches = file.Matches(Path.Combine(folder, file.FileName));
        wrong += matches ? 0 : 1;
        Console.WriteLine($"{(matches ? "sedí  " : "NESEDÍ")}  {file.Sha256.ToLowerInvariant()}  {file.FileName} ({file.Size.ToString("N0", CultureInfo.GetCultureInfo("cs-CZ"))} B)");
    }
    return wrong == 0 ? 0 : Fail($"Souborů, které chybí nebo neodpovídají podepsanému seznamu: {wrong}. Nepoužívejte je.");
}

// Nothing is downloaded before the signature is verified, like in the application.
static async Task<int> DownloadAsync(string folder, Options options)
{
    if (options.Keys.Count == 0)
        return Fail("V ReleaseKeys.cs nejsou obě veřejné části klíčů, není čím podpis ověřit.");

    var source = new GitHubReleases();
    var signed = new byte[SignedReleaseList.MaxBytes + 1];
    await using (var from = await source.OpenListAsync(CancellationToken.None))
        signed = signed[..await from.ReadAtLeastAsync(signed, signed.Length, throwOnEndOfStream: false)];
    var list = ReleaseList.Parse(SignedReleaseList.Verify(signed, options.Keys), options.Package);
    if (list.Releases is not [var release])
        return Fail($"V podepsaném seznamu není právě jeden balíček {options.Package}.");

    Directory.CreateDirectory(folder);
    await using (var to = new FileStream(Path.Combine(folder, options.ListFile), FileMode.CreateNew))
        await to.WriteAsync(signed);
    foreach (var file in list.Downloads.Append(release.Package))
    {
        Console.Error.WriteLine($"Stahuji {file.FileName}…");
        await using var from = await source.OpenPackageAsync(release with { Package = file }, CancellationToken.None);
        await using var to = new FileStream(Path.Combine(folder, file.FileName), FileMode.CreateNew);
        await from.CopyToAsync(to);
    }
    return Check(folder, options);
}

static byte[] SignedBy(ECDsa key, byte[] list) =>
    SignedReleaseList.Write(list, key.SignData(list, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

static bool IsAccepted(byte[] signed, string publicKey)
{
    try
    {
        SignedReleaseList.Verify(signed, [publicKey]);
        return true;
    }
    catch (UntrustedReleaseException)
    {
        return false;
    }
}

static ECDsa OpenKey(string file, string password)
{
    var key = ECDsa.Create();
    try
    {
        key.ImportFromEncryptedPem(File.ReadAllText(file), password);
        return key;
    }
    catch (ArgumentException ex)
    {
        key.Dispose();
        throw new CryptographicException("No encrypted key in the file.", ex);
    }
}

static string ReadPassword(string prompt, Options options)
{
    if (options.IsTrial)
        return Console.In.ReadLine() ?? string.Empty;
    if (Console.IsInputRedirected)
        throw new IOException("Heslo se zadává jen v okně, ne příkazem ani ze souboru.");

    Console.Error.Write(prompt);
    var password = new StringBuilder();
    while (Console.ReadKey(intercept: true) is { Key: not ConsoleKey.Enter } pressed)
    {
        if (pressed.Key == ConsoleKey.Backspace)
            password.Length = Math.Max(0, password.Length - 1);
        else if (!char.IsControl(pressed.KeyChar))
            password.Append(pressed.KeyChar);
    }
    Console.Error.WriteLine();
    return password.ToString();
}

static int Fail(string message, int code = 1)
{
    Console.Error.WriteLine(message);
    return code;
}

/// <summary>The command, its paths and what a trial changes: the name of the package and the public keys.</summary>
internal sealed record Options(string Command, string[] Paths, bool IsTrial, string Package, IReadOnlyList<string> Keys)
{
    public string ListFile => Package + "-releases.json";

    public IReadOnlyList<string> Downloads => [Package + "-win-Setup.exe", Package + "-win-Portable.zip"];

    /// <summary>Null when the command line makes no sense.</summary>
    public static Options? Parse(string[] args)
    {
        var words = new List<string>();
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < args.Length; index++)
        {
            if (args[index] == "--zkouska")
                values[args[index]] = string.Empty;
            else if (args[index] is "--balicek" or "--klice" && index + 1 < args.Length)
                values[args[index]] = args[++index];
            else if (args[index].StartsWith("--", StringComparison.Ordinal))
                return null;
            else
                words.Add(args[index]);
        }

        var isTrial = values.ContainsKey("--zkouska");
        if (words.Count == 0 || (values.Count > 0 && !isTrial))
            return null;
        return new Options(
            words[0],
            [.. words.Skip(1)],
            isTrial,
            values.GetValueOrDefault("--balicek", "StorageFerry"),
            values.TryGetValue("--klice", out var keys) ? keys.Split(',') : isTrial ? [] : ReleaseKeys.All);
    }
}

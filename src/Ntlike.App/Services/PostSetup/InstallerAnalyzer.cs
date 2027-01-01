using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.PostSetup;

/// <summary>Ce que l'on sait d'un installateur d'après son nom et son contenu.</summary>
/// <param name="Arguments">Arguments silencieux de sa technologie ou du catalogue ; null s'ils sont inconnus ou inutiles.</param>
/// <param name="Technology">Outil qui a produit l'installateur (Inno Setup, NSIS…), ou null.</param>
/// <param name="CatalogId">Entrée du catalogue reconnue, ou null.</param>
/// <param name="ProductCode">Code de produit d'un .msi, ou null.</param>
/// <param name="Version">Version annoncée par le fichier, ou null.</param>
/// <param name="IsPerUser">Paquet .msi qui s'installe pour un seul utilisateur.</param>
public sealed record InstallerInfo(
    SoftwareKind Kind,
    string Name,
    string? Arguments = null,
    string? Technology = null,
    string? CatalogId = null,
    string? ProductCode = null,
    string? Version = null,
    bool IsPerUser = false);

/// <summary>
/// Reconnaît un installateur : type d'après l'extension, arguments silencieux d'après sa technologie ou le catalogue, nom et code
/// de produit d'un .msi. Un fichier illisible garde ce que dit son nom.
/// </summary>
public sealed partial class InstallerAnalyzer
{
    /// <summary>Début du fichier examiné : le programme, ses ressources et son manifeste précèdent les données de l'installateur.</summary>
    private const int ScannedLength = 8 * 1024 * 1024;

    /// <summary>Marques laissées par les outils de création d'installateurs, et arguments documentés par chacun.</summary>
    private static readonly (string Marker, string Technology, string Arguments)[] Technologies =
    [
        ("Inno Setup", "Inno Setup", "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART"),
        (".wixburn", "WiX Burn", "/quiet /norestart"),
        ("Nullsoft", "NSIS", "/S"),
        ("Advanced Installer", "Advanced Installer", "/exenoui /qn /norestart"),
        ("InstallShield", "InstallShield", "/s /v\"/qn /norestart\""),
    ];

    private readonly ILocalFiles _files;

    public InstallerAnalyzer(ILocalFiles files)
    {
        _files = files ?? throw new ArgumentNullException(nameof(files));
    }

    /// <summary>Type d'après l'extension ; un type inconnu est confié à cmd.exe.</summary>
    public static SoftwareKind KindOf(string fileName) => WinPath.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".msi" or ".msp" => SoftwareKind.Msi,
        ".exe" => SoftwareKind.Exe,
        ".msix" or ".msixbundle" or ".appx" or ".appxbundle" => SoftwareKind.Msix,
        ".ps1" => SoftwareKind.PowerShell,
        ".reg" => SoftwareKind.Registry,
        _ => SoftwareKind.Command,
    };

    /// <summary>Extensions des installateurs cherchés dans un dossier ; un script ou un .reg y accompagne souvent un installateur.</summary>
    private static readonly string[] InstallerExtensions = [".msi", ".msp", ".exe", ".msix", ".msixbundle", ".appx", ".appxbundle", ".msu"];

    /// <summary>
    /// Installateurs d'un dossier et de ses sous-dossiers, dans l'ordre des chemins. Un sous-dossier qui contient
    /// <c>setup.exe</c> ou <c>install.exe</c> est un seul logiciel : le reste lui appartient.
    /// </summary>
    /// <returns>Chemin, et vrai si tout son dossier doit être copié.</returns>
    public static IReadOnlyList<(string Path, bool WholeFolder)> FindInstallers(string folder, IPlanInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(inputs);
        var files = inputs.EnumerateFiles(folder, "*", recurse: true)
            .Where(f => InstallerExtensions.Contains(WinPath.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (files is [var only] && IsMainProgram(only))
        {
            return [(only, true)];
        }

        var programs = files.Where(f => IsMainProgram(f) && !WinPath.EqualsPath(WinPath.GetDirectoryName(f), folder))
            .GroupBy(f => WinPath.GetDirectoryName(f) ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Folder: g.Key, File: g.OrderBy(f => WinPath.GetFileName(f).StartsWith("setup", StringComparison.OrdinalIgnoreCase) ? 0 : 1).First()))
            .ToList();
        var found = new List<(string, bool)>();
        foreach (var file in files)
        {
            var owners = programs.Where(p => WinPath.IsUnder(file, p.Folder)).ToList();
            if (owners.Count == 0)
            {
                found.Add((file, false));
            }
            else if (owners.MinBy(p => p.Folder.Length).File == file)
            {
                found.Add((file, true));
            }
        }

        return found;
    }

    private static bool IsMainProgram(string path) =>
        WinPath.GetFileName(path) is var name && (name.Equals("setup.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("install.exe", StringComparison.OrdinalIgnoreCase));

    /// <summary>Informations tirées du seul nom du fichier ou de l'adresse.</summary>
    public static InstallerInfo FromName(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var file = Uri.TryCreate(source, UriKind.Absolute, out var uri) && !uri.IsFile && uri.Scheme.Length > 1
            ? Uri.UnescapeDataString(uri.Segments[^1].TrimEnd('/'))
            : WinPath.GetFileName(source);
        var kind = KindOf(file);
        var name = WinPath.GetFileNameWithoutExtension(file);
        var info = new InstallerInfo(kind, name.Length == 0 ? source : name);
        if (WinPath.GetExtension(file).Equals(".msu", StringComparison.OrdinalIgnoreCase))
        {
            return info with { Arguments = "/quiet /norestart" };
        }

        var entry = kind == SoftwareKind.Exe
            ? KnownFiles.Where(k => k.Name.IsMatch(file)).Select(k => SoftwareCatalog.Find(k.CatalogId)).FirstOrDefault(e => e is { InstallerKind: SoftwareKind.Exe })
            : null;
        return entry is null
            ? info
            : info with { Name = entry.Name, Arguments = entry.SilentArguments, CatalogId = entry.Id };
    }

    /// <summary>Informations du nom, complétées par le contenu du fichier.</summary>
    /// <param name="source">Chemin écrit dans le preset, ou adresse.</param>
    /// <param name="path">Fichier à lire ; null s'il n'est pas accessible maintenant.</param>
    public InstallerInfo Analyze(string source, string? path)
    {
        var info = FromName(source);
        if (path is null || info.Kind is not (SoftwareKind.Msi or SoftwareKind.Exe))
        {
            return info;
        }

        try
        {
            using var stream = _files.OpenRead(path);
            return info.Kind == SoftwareKind.Msi ? ReadMsi(info, stream) : ReadExe(info, stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return info;
        }
    }

    /// <summary>Empreinte SHA-256, en majuscules.</summary>
    public async Task<string> ComputeSha256Async(string path, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        await using var stream = _files.OpenRead(path);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1024 * 1024];
        var total = Math.Max(1, stream.Length);
        long done = 0;
        for (var read = 1; read > 0;)
        {
            read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            hash.AppendData(buffer, 0, read);
            done += read;
            progress?.Report(100d * done / total);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static InstallerInfo ReadMsi(InstallerInfo info, Stream stream)
    {
        var properties = MsiDatabase.ReadProperties(stream);
        return info with
        {
            Name = Value("ProductName") ?? info.Name,
            ProductCode = Value("ProductCode"),
            Version = Value("ProductVersion"),
            IsPerUser = MsiDatabase.IsPerUser(properties, info.Arguments),
        };

        string? Value(string name) => properties.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
    }

    private static InstallerInfo ReadExe(InstallerInfo info, Stream stream)
    {
        var bytes = new byte[(int)Math.Min(ScannedLength, stream.Length)];
        var head = bytes.AsSpan(0, stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false));
        if (!head.StartsWith("MZ"u8))
        {
            return info;
        }

        var technology = default((string Marker, string Technology, string Arguments)?);
        foreach (var candidate in Technologies)
        {
            if (head.IndexOf(Encoding.ASCII.GetBytes(candidate.Marker)) >= 0 || head.IndexOf(Encoding.Unicode.GetBytes(candidate.Marker)) >= 0)
            {
                technology = candidate;
                break;
            }
        }

        return info with
        {
            Name = info.CatalogId is null ? VersionString(head, "ProductName") ?? info.Name : info.Name,
            Arguments = info.Arguments ?? technology?.Arguments,
            Technology = technology?.Technology,
            Version = VersionString(head, "ProductVersion"),
        };
    }

    /// <summary>Valeur d'une chaîne de la ressource de version : clé, remplissage de zéros, valeur terminée par un zéro.</summary>
    private static string? VersionString(ReadOnlySpan<byte> file, string key)
    {
        var start = file.IndexOf(Encoding.Unicode.GetBytes(key + "\0"));
        if (start < 0)
        {
            return null;
        }

        var text = new StringBuilder();
        for (var i = start + ((key.Length + 1) * 2); i + 1 < file.Length && text.Length < 200; i += 2)
        {
            var c = (char)(file[i] | (file[i + 1] << 8));
            if (c != '\0')
            {
                text.Append(c);
            }
            else if (text.Length > 0 || i > start + ((key.Length + 3) * 2))
            {
                break;
            }
        }

        var value = text.ToString().Trim();
        return value.Length == 0 || value.Any(char.IsControl) ? null : value;
    }

    /// <summary>Noms des installateurs officiels dont la recette du catalogue est plus précise que celle de leur technologie.</summary>
    private static readonly (Regex Name, string CatalogId)[] KnownFiles =
    [
        (SevenZip(), "7-zip"),
        (Git(), "git"),
        (Firefox(), "firefox"),
        (Vlc(), "vlc"),
        (AcrobatReader(), "adobe-acrobat-reader"),
    ];

    [GeneratedRegex(@"^7z\d+(-x64|-arm64)?\.exe$", RegexOptions.IgnoreCase)]
    private static partial Regex SevenZip();

    [GeneratedRegex(@"^Git-\d[\d.]*-(64-bit|32-bit|arm64)\.exe$", RegexOptions.IgnoreCase)]
    private static partial Regex Git();

    [GeneratedRegex(@"^Firefox Setup \d[\d.]*\.exe$", RegexOptions.IgnoreCase)]
    private static partial Regex Firefox();

    [GeneratedRegex(@"^vlc-\d[\d.]*-win(32|64)\.exe$", RegexOptions.IgnoreCase)]
    private static partial Regex Vlc();

    [GeneratedRegex(@"^AcroRdr\w*\.exe$", RegexOptions.IgnoreCase)]
    private static partial Regex AcrobatReader();
}

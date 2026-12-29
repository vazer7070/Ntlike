using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Drivers;

/// <summary>
/// Métadonnées d'un pilote lues dans son fichier INF (section <c>[Version]</c> et décorations de <c>[Manufacturer]</c>),
/// pour l'affichage et le filtrage par architecture.
/// </summary>
public sealed record InfDriverInfo
{
    /// <summary>Chemin Windows du fichier .inf.</summary>
    public required string Path { get; init; }

    public string FileName => WinPath.GetFileName(Path);

    /// <summary>Le fichier a pu être lu et contient au moins une section.</summary>
    public bool IsReadable { get; init; } = true;

    /// <summary>Signature (<c>$Windows NT$</c>).</summary>
    public string? Signature { get; init; }

    /// <summary>Classe d'installation (ex. <c>Net</c>, <c>SCSIAdapter</c>, <c>Extension</c>).</summary>
    public string? Class { get; init; }

    public string? ClassGuid { get; init; }

    /// <summary>Éditeur (<c>Provider</c>, jetons <c>%clé%</c> remplacés).</summary>
    public string? Provider { get; init; }

    /// <summary>Date de <c>DriverVer</c> (format du fichier, ex. <c>06/21/2024</c>).</summary>
    public string? DriverDate { get; init; }

    /// <summary>Version de <c>DriverVer</c> (ex. <c>10.0.26100.1</c>).</summary>
    public string? DriverVersion { get; init; }

    /// <summary>Identifiant d'extension (<c>ExtensionId</c>) d'un .inf qui complète le pilote d'un autre ; null pour un pilote ordinaire.</summary>
    public string? ExtensionId { get; init; }

    /// <summary>.inf de classe <c>Extension</c> : il s'ajoute au pilote du périphérique et ne le remplace pas.</summary>
    public bool IsExtension => string.Equals(Class, "Extension", StringComparison.OrdinalIgnoreCase);

    /// <summary>Catalogues de signature déclarés (<c>CatalogFile</c>, <c>CatalogFile.NTamd64</c>…).</summary>
    public IReadOnlyList<string> CatalogFiles { get; init; } = [];

    /// <summary>
    /// Architectures déclarées : décorations <c>NTamd64</c>, <c>NTx86</c>, <c>NTarm64</c> des modèles de
    /// <c>[Manufacturer]</c> (une section de modèles sans décoration, ou <c>NT</c> seul, ne vaut que pour x86), ou à défaut
    /// des sections <c>[DefaultInstall.NTxxx]</c>. Vide si rien ne permet de le savoir.
    /// </summary>
    public IReadOnlyList<ImageArchitecture> Architectures { get; init; } = [];

    /// <summary>Le fichier déclare des modèles (<c>[Manufacturer]</c>) : pilote Plug-and-Play.</summary>
    public bool HasManufacturerSection { get; init; }

    /// <summary>Anomalies relevées (français), sans incidence sur l'intégration sauf l'architecture.</summary>
    public IReadOnlyList<string> Problems { get; init; } = [];

    /// <summary>Vrai/faux si le fichier déclare ou non l'architecture ; null si elle est inconnue (fichier illisible ou sans décoration exploitable).</summary>
    public bool? SupportsArchitecture(ImageArchitecture architecture)
    {
        if (architecture == ImageArchitecture.Unknown || Architectures.Count == 0)
        {
            return null;
        }

        return Architectures.Contains(architecture);
    }

    /// <summary>Lit les métadonnées d'un document INF analysé.</summary>
    public static InfDriverInfo FromDocument(string path, InfDocument document)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(document);
        var problems = new List<string>();
        if (document.SectionNames.Count == 0)
        {
            return Unreadable(path, "aucune section INF reconnue");
        }

        if (!document.HasSection("Version"))
        {
            problems.Add("section [Version] absente");
        }

        var signature = document.GetValue("Version", "Signature");
        if (signature is not null
            && !signature.Equals("$Windows NT$", StringComparison.OrdinalIgnoreCase)
            && !signature.Equals("$Chicago$", StringComparison.OrdinalIgnoreCase))
        {
            problems.Add($"signature inattendue {signature}");
        }

        var driverVer = document.GetValues("Version", "DriverVer");
        var catalogs = document.GetSection("Version")
            .Where(l => l.Key is not null && l.Key.StartsWith("CatalogFile", StringComparison.OrdinalIgnoreCase) && l.Values.Count > 0)
            .Select(l => document.Substitute(l.Values[0]))
            .Where(v => v.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (catalogs.Count == 0)
        {
            problems.Add("aucun catalogue de signature (CatalogFile)");
        }

        var architectures = new HashSet<ImageArchitecture>();
        var manufacturer = document.GetSection("Manufacturer");
        foreach (var line in manufacturer)
        {
            if (line.Values.Count == 0 || line.Values[0].Length == 0)
            {
                continue;
            }

            var models = line.Values[0];
            var decorations = line.Values.Skip(1).Where(d => d.Length > 0).ToList();
            if (decorations.Count == 0)
            {
                architectures.Add(ImageArchitecture.X86);
                if (!document.HasSection(models))
                {
                    problems.Add($"section de modèles [{models}] absente");
                }

                continue;
            }

            foreach (var decoration in decorations)
            {
                if (ParseDecoration(decoration) is { } architecture)
                {
                    architectures.Add(architecture);
                }

                if (!document.HasSection(models + "." + decoration))
                {
                    problems.Add($"section de modèles [{models}.{decoration}] absente");
                }
            }
        }

        if (manufacturer.Count == 0)
        {
            foreach (var name in document.SectionNames.Where(n => n.StartsWith("DefaultInstall.", StringComparison.OrdinalIgnoreCase)))
            {
                if (ParseDecoration(name["DefaultInstall.".Length..]) is { } architecture)
                {
                    architectures.Add(architecture);
                }
            }

            problems.Add("aucune section [Manufacturer] : pilote non Plug-and-Play");
        }

        return new InfDriverInfo
        {
            Path = WinPath.Normalize(path),
            Signature = signature,
            Class = document.GetValue("Version", "Class"),
            ClassGuid = document.GetValue("Version", "ClassGuid"),
            Provider = document.GetValue("Version", "Provider"),
            DriverDate = driverVer.Count > 0 && driverVer[0].Length > 0 ? driverVer[0] : null,
            DriverVersion = driverVer.Count > 1 && driverVer[1].Length > 0 ? driverVer[1] : null,
            ExtensionId = document.GetValue("Version", "ExtensionId"),
            CatalogFiles = catalogs,
            Architectures = architectures.Order().ToList(),
            HasManufacturerSection = manufacturer.Count > 0,
            Problems = problems,
        };
    }

    /// <summary>Fichier illisible : architecture inconnue (il n'est jamais écarté pour cette raison).</summary>
    public static InfDriverInfo Unreadable(string path, string problem) => new()
    {
        Path = WinPath.Normalize(path),
        IsReadable = false,
        Problems = [problem],
    };

    /// <summary>
    /// Architecture d'une décoration <c>NT[architecture][.version…]</c> : <c>NTamd64.10.0...19041</c> donne x64,
    /// <c>NT</c> ou <c>NT.6.1</c> (sans architecture) donne x86 ; null pour une autre plateforme (ia64, arm) ou une décoration invalide.
    /// </summary>
    public static ImageArchitecture? ParseDecoration(string decoration)
    {
        ArgumentNullException.ThrowIfNull(decoration);
        var value = decoration.Trim();
        if (!value.StartsWith("NT", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var dot = value.IndexOf('.');
        var platform = (dot < 0 ? value[2..] : value[2..dot]).ToLowerInvariant();
        return platform switch
        {
            "" or "x86" => ImageArchitecture.X86,
            "amd64" => ImageArchitecture.Amd64,
            "arm64" => ImageArchitecture.Arm64,
            _ => null,
        };
    }
}

/// <summary>Résultat de l'inspection d'une source de pilotes.</summary>
/// <param name="Path">Chemin inspecté.</param>
/// <param name="Exists">Le fichier ou le dossier existe.</param>
/// <param name="IsDirectory">Le chemin est un dossier.</param>
/// <param name="Drivers">Pilotes trouvés (fichiers .inf), triés par chemin.</param>
public sealed record DriverScanResult(string Path, bool Exists, bool IsDirectory, IReadOnlyList<InfDriverInfo> Drivers);

/// <summary>Inspection des sources de pilotes par <see cref="IPlanInputs"/> (aucun accès direct au disque).</summary>
public static class DriverScanner
{
    /// <summary>
    /// Lit un fichier .inf, ou tous les .inf d'un dossier (sous-dossiers compris si <paramref name="recurse"/>). Un chemin
    /// qui n'est ni un fichier ni un dossier donne <see cref="DriverScanResult.Exists"/> faux.
    /// </summary>
    public static DriverScanResult Scan(IPlanInputs inputs, string path, bool recurse)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var normalized = WinPath.TrimTrailingSeparator(WinPath.Normalize(path));
        if (inputs.FileExists(normalized))
        {
            return new DriverScanResult(normalized, Exists: true, IsDirectory: false, [ReadInf(inputs, normalized)]);
        }

        if (!inputs.DirectoryExists(normalized))
        {
            return new DriverScanResult(normalized, Exists: false, IsDirectory: false, []);
        }

        var drivers = inputs.EnumerateFiles(normalized, "*.inf", recurse)
            .Where(f => WinPath.GetExtension(f).Equals(".inf", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .Select(f => ReadInf(inputs, f))
            .ToList();
        return new DriverScanResult(normalized, Exists: true, IsDirectory: true, drivers);
    }

    /// <summary>Lit et analyse un fichier .inf (UTF-16 ou ANSI/UTF-8).</summary>
    public static InfDriverInfo ReadInf(IPlanInputs inputs, string path)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        var bytes = inputs.TryReadBytes(path);
        if (bytes is null || bytes.Length == 0)
        {
            return InfDriverInfo.Unreadable(path, "fichier illisible ou vide");
        }

        return InfDriverInfo.FromDocument(path, InfParser.Parse(InfParser.Decode(bytes)));
    }
}

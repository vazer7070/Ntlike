using System.Globalization;
using Ntlike.Core.Imaging;

namespace Ntlike.Core.Drivers;

/// <summary>Windows auquel un fichier INF est comparé.</summary>
/// <param name="Architecture">Architecture ; <see cref="ImageArchitecture.Unknown"/> vaut x64.</param>
/// <param name="Major">Version majeure (10 pour Windows 10 et 11).</param>
/// <param name="Minor">Version mineure.</param>
/// <param name="Build">Build ; null s'il est inconnu : toute condition de build est alors tenue pour remplie.</param>
/// <param name="ProductType">1 = poste de travail, 2 = contrôleur de domaine, 3 = serveur.</param>
/// <param name="SuiteMask">Suites (<c>VER_SUITE_…</c>).</param>
public sealed record DriverPlatform(ImageArchitecture Architecture, int Major = 10, int Minor = 0, int? Build = null, int ProductType = 1, int SuiteMask = 0)
{
    /// <summary>Plateforme d'une image, d'après son build.</summary>
    public static DriverPlatform Of(ImageArchitecture architecture, int? build, bool isServer = false)
    {
        var (major, minor) = build switch
        {
            null or >= 10240 => (10, 0),
            >= 9600 => (6, 3),
            >= 9200 => (6, 2),
            >= 7600 => (6, 1),
            _ => (6, 0),
        };
        return new DriverPlatform(architecture == ImageArchitecture.Unknown ? ImageArchitecture.Amd64 : architecture, major, minor, build, isServer ? 3 : 1);
    }

    internal string ArchitectureTag => Architecture switch
    {
        ImageArchitecture.X86 => "x86",
        ImageArchitecture.Arm64 => "arm64",
        _ => "amd64",
    };
}

/// <summary>Ligne d'une section de modèles : ce qu'un pilote sait piloter.</summary>
/// <param name="Description">Nom du périphérique.</param>
/// <param name="InstallSection">Section d'installation, sans décoration.</param>
/// <param name="HardwareId">Identifiant matériel ; vide si la ligne n'a que des compatibles.</param>
/// <param name="CompatibleIds">Identifiants compatibles, dans l'ordre.</param>
/// <param name="FeatureScore">Score de fonction (<c>FeatureScore</c>), 255 par défaut ; le plus faible gagne.</param>
public sealed record InfModel(string Description, string InstallSection, string HardwareId, IReadOnlyList<string> CompatibleIds, int FeatureScore = InfModels.DefaultFeatureScore)
{
    public IEnumerable<string> Ids => HardwareId.Length > 0 ? CompatibleIds.Prepend(HardwareId) : CompatibleIds;
}

/// <summary>
/// Modèles qu'un fichier INF offre à un Windows donné, selon les règles de SetupAPI pour les décorations de <c>[Manufacturer]</c> :
/// <c>NT[architecture][.[majeure][.[mineure][.[type de produit][.[suite][.[build]]]]]]</c>.
/// </summary>
/// <remarks>
/// Source : « INF Manufacturer Section » (learn.microsoft.com). Une seule section sert par fabricant : la version la plus haute qui ne dépasse pas
/// celle de Windows, puis la décoration la plus précise. Une section vide exclut ce Windows.
/// </remarks>
public static class InfModels
{
    public const int DefaultFeatureScore = 0xFF;

    /// <summary>Modèles valables pour cette plateforme.</summary>
    public static IReadOnlyList<InfModel> Read(InfDocument document, DriverPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(platform);
        var models = new List<InfModel>();
        var scores = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in document.GetSection("Manufacturer"))
        {
            // « %Nom%=Section, décorations » ou « Nom » seul, qui est aussi le nom de la section.
            var section = line.Values.Count > 0 && line.Values[0].Length > 0 ? line.Values[0] : line.Key;
            if (string.IsNullOrEmpty(section) || SelectDecoration(line.Values.Skip(1), platform) is not { } decoration)
            {
                continue;
            }

            foreach (var entry in document.GetSection(decoration.Length == 0 ? section : section + "." + decoration))
            {
                if (entry.Values.Count < 2)
                {
                    continue;
                }

                var ids = entry.Values.Skip(1).Select(v => document.Substitute(v).Trim()).ToList();
                if (ids.TrueForAll(i => i.Length == 0))
                {
                    continue;
                }

                if (!scores.TryGetValue(entry.Values[0], out var score))
                {
                    score = scores[entry.Values[0]] = FeatureScore(document, entry.Values[0], platform);
                }

                models.Add(new InfModel(document.Substitute(entry.Key ?? string.Empty), entry.Values[0], ids[0], [.. ids.Skip(1).Where(i => i.Length > 0)], score));
            }
        }

        return models;
    }

    /// <summary>
    /// Décoration retenue pour cette plateforme ; chaîne vide = section sans décoration, null = aucune ne convient.
    /// </summary>
    public static string? SelectDecoration(IEnumerable<string> decorations, DriverPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(decorations);
        ArgumentNullException.ThrowIfNull(platform);
        var declared = decorations.Select(d => d.Trim()).Where(d => d.Length > 0).ToList();
        var best = declared
            .Select(d => (Text: d, Target: Target.Parse(d)))
            .Where(d => d.Target is not null && d.Target.Accepts(platform))
            .OrderByDescending(d => d.Target!.Major)
            .ThenByDescending(d => d.Target!.Minor)
            .ThenByDescending(d => d.Target!.Build)
            .ThenByDescending(d => d.Target!.ProductType is not null)
            .ThenByDescending(d => d.Target!.SuiteMask is not null)
            .ThenByDescending(d => d.Target!.Architecture is not null)
            .Select(d => d.Text)
            .FirstOrDefault();

        // Depuis Windows Server 2003 SP1, une section sans architecture ne vaut que pour x86.
        return best ?? (platform.Architecture == ImageArchitecture.X86 ? string.Empty : null);
    }

    /// <summary>Section d'installation réellement employée (<c>[Install.NTamd64]</c>, <c>[Install.NT]</c>, <c>[Install]</c>) ; null si elle est absente.</summary>
    public static string? InstallSectionName(InfDocument document, string section, DriverPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(platform);
        return new[] { $"{section}.NT{platform.ArchitectureTag}", section + ".NT", section }.FirstOrDefault(document.HasSection);
    }

    private static int FeatureScore(InfDocument document, string section, DriverPlatform platform)
    {
        var text = InstallSectionName(document, section, platform) is { } name ? document.GetValue(name, "FeatureScore")?.Trim() : null;
        text = text?.StartsWith("0x", StringComparison.OrdinalIgnoreCase) == true ? text[2..] : text;
        return int.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var score) && score is >= 0 and <= 0xFF ? score : DefaultFeatureScore;
    }

    /// <summary>Champs d'une décoration ; null = non précisé.</summary>
    private sealed record Target(string? Architecture, int Major, int Minor, int? ProductType, int? SuiteMask, int Build)
    {
        public static Target? Parse(string decoration)
        {
            var fields = decoration.Split('.');
            if (!fields[0].StartsWith("NT", StringComparison.OrdinalIgnoreCase) || fields.Length > 6)
            {
                return null;
            }

            var numbers = new int?[5];
            for (var i = 1; i < fields.Length; i++)
            {
                if (fields[i].Trim() is { Length: > 0 } field)
                {
                    if (Number(field) is not { } number)
                    {
                        return null;
                    }

                    numbers[i - 1] = number;
                }
            }

            return new Target(fields[0].Length > 2 ? fields[0][2..].Trim() : null, numbers[0] ?? 0, numbers[1] ?? 0, numbers[2], numbers[3], numbers[4] ?? 0);
        }

        public bool Accepts(DriverPlatform platform)
        {
            if (!(Architecture?.Equals(platform.ArchitectureTag, StringComparison.OrdinalIgnoreCase) ?? platform.Architecture == ImageArchitecture.X86))
            {
                return false;
            }

            var version = (Major, Minor).CompareTo((platform.Major, platform.Minor));

            // Le build ne compte que si la version est exactement celle de Windows.
            return version <= 0
                && (version < 0 || platform.Build is null || Build <= platform.Build)
                && (ProductType is null || ProductType == platform.ProductType)
                && (SuiteMask is null || (SuiteMask & platform.SuiteMask) == SuiteMask);
        }

        private static int? Number(string text)
        {
            var isHex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
            return int.TryParse(isHex ? text[2..] : text, isHex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;
        }
    }
}

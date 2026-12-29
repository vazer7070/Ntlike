using System.Text.RegularExpressions;

namespace Ntlike.Core.Unattend;

/// <summary>Noms français des éditions de Windows, et retours que Microsoft permet.</summary>
public static partial class WindowsEditions
{
    /// <summary>Éditions sans clé générique publiée.</summary>
    private static readonly (string Id, string Name)[] Home =
    [
        ("Core", "Famille"),
        ("CoreN", "Famille N"),
        ("CoreSingleLanguage", "Famille Unilingue"),
    ];

    /// <summary>Éditions du catalogue pour un poste, un serveur, ou les deux si l'édition visée est inconnue.</summary>
    public static IReadOnlyList<(string Id, string Name)> All(bool? isServer) =>
    [
        .. (isServer == true ? [] : Home)
            .Concat(ProductKeyCatalog.All
                .Where(e => isServer is null || e.IsServer == isServer)
                .SelectMany(e => e.EditionIds.Select(id => (Id: id, Name: ShortName(e))))
                .DistinctBy(c => c.Id)),
    ];

    /// <summary>Nom d'une édition (« Professionnel »), ou null si elle est inconnue.</summary>
    public static string? Describe(string edition) =>
        All(null).FirstOrDefault(c => c.Id.Equals(edition, StringComparison.OrdinalIgnoreCase)).Name;

    /// <summary>Nom complet d'une édition installée : « Windows 11 Professionnel » ; l'identifiant si elle est inconnue.</summary>
    public static string ProductName(string edition, int build) => Describe(edition) switch
    {
        null => edition,
        var label when label.StartsWith("Windows", StringComparison.Ordinal) => label,
        var label => $"Windows {(build >= 22000 ? "11" : "10")} {label}",
    };

    /// <summary>Vrai si Microsoft permet de passer ensuite de <paramref name="to"/> à <paramref name="from"/> sans réinstaller.</summary>
    /// <remarks>Tableaux « Edition upgrade » et « Supported Windows downgrade paths » de Microsoft ; les éditions N suivent les mêmes règles.</remarks>
    public static bool CanReturn(string from, string to)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        var isN = from.EndsWith('N');
        if (isN != to.EndsWith('N'))
        {
            return false;
        }

        (from, to) = isN ? (from[..^1], to[..^1]) : (from, to);
        return to switch
        {
            "Enterprise" => from is "Professional" or "ProfessionalWorkstation" or "ProfessionalEducation" or "Education",
            "Education" => from is "Professional" or "ProfessionalWorkstation" or "ProfessionalEducation",
            "Professional" => from is "ProfessionalWorkstation" or "ProfessionalEducation" or "Education" or "Enterprise",
            "ProfessionalWorkstation" => from is "ProfessionalEducation" or "Education" or "Enterprise",
            "ProfessionalEducation" => from is "Education",
            "Core" => from is "Professional" or "ProfessionalWorkstation" or "ProfessionalEducation" or "Education",
            _ => false,
        };
    }

    private static string ShortName(ProductKeyEntry entry)
    {
        // Une même édition existe pour plusieurs versions de Windows : l'année n'en fait pas partie.
        var name = entry.IsServer ? YearRegex().Replace(entry.Name, string.Empty) : LtscYearsRegex().Replace(entry.Name, "$1");
        return name.Replace("Windows 11/10 ", string.Empty, StringComparison.Ordinal).Trim();
    }

    [GeneratedRegex(@"(?<=Server) 20\d\d", RegexOptions.CultureInvariant)]
    private static partial Regex YearRegex();

    [GeneratedRegex(@"^Windows (?:10 )?(.*LTS[BC]).*$", RegexOptions.CultureInvariant)]
    private static partial Regex LtscYearsRegex();
}

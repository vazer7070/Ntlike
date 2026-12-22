using Ntlike.Core.Imaging;
using Ntlike.Core.Registry;

namespace Ntlike.App.Services.Registry;

/// <summary>
/// Édition visée par les pages de configuration : l'image montée, sinon l'édition choisie sur la page « Source ».
/// Elle détermine les réglages applicables et les modes de démarrage par défaut des services.
/// </summary>
public static class TargetEdition
{
    /// <summary>Informations de l'édition visée, ou null si aucune n'est connue.</summary>
    public static WimImageInfo? Of(ProjectSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Mounted?.Info ?? session.SelectedEdition;
    }

    /// <summary>Nom et build de l'édition visée (ex. « Windows 11 Professionnel, build 26100 »), ou null.</summary>
    public static string? Describe(ProjectSession session)
    {
        if (Of(session) is not { } edition)
        {
            return null;
        }

        var name = string.IsNullOrWhiteSpace(edition.Name) ? WindowsEditions.Describe(edition) : edition.Name.Trim();
        return edition.Build is { } build ? $"{name}, build {build}" : name;
    }

    /// <summary>Nom français d'un jeton d'édition du catalogue (ex. <c>Education</c> → « Éducation »).</summary>
    public static string EditionLabel(string token) => token switch
    {
        WindowsEditions.Home => "Famille",
        WindowsEditions.Professional => "Professionnel",
        WindowsEditions.Enterprise => "Entreprise",
        WindowsEditions.Education => "Éducation",
        WindowsEditions.Server => "Windows Server",
        WindowsEditions.Client => "Windows 10/11 (postes clients)",
        _ => token,
    };

    /// <summary>Liste lisible de jetons d'édition (ex. « Entreprise, Éducation »).</summary>
    public static string EditionList(IEnumerable<string> tokens) => string.Join(", ", tokens.Select(EditionLabel));

    /// <summary>Intervalle de builds en français (ex. « builds 22000 à 22631 »), ou null si aucune limite.</summary>
    public static string? BuildRange(int? minBuild, int? maxBuild) => (minBuild, maxBuild) switch
    {
        ({ } min, { } max) => $"builds {min} à {max}",
        ({ } min, null) => $"build {min} ou ultérieure",
        (null, { } max) => $"build {max} ou antérieure",
        _ => null,
    };
}

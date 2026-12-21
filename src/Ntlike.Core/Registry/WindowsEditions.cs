using Ntlike.Core.Imaging;

namespace Ntlike.Core.Registry;

/// <summary>
/// Familles d'éditions Windows utilisées par les catalogues (restrictions et variantes d'un réglage), déterminées d'après
/// <see cref="WimImageInfo.EditionId"/> et <see cref="WimImageInfo.InstallationType"/>.
/// Un jeton est soit une famille (<see cref="Home"/>, <see cref="Professional"/>, <see cref="Enterprise"/>,
/// <see cref="Education"/>, <see cref="Server"/>, <see cref="Client"/>), soit un EditionId exact (ex. <c>EnterpriseS</c>).
/// </summary>
public static class WindowsEditions
{
    /// <summary>Famille (EditionId <c>Core*</c>).</summary>
    public const string Home = "Home";

    /// <summary>Professionnel (EditionId <c>Professional*</c> : Pro, Pro N, Pro for Workstations, Pro Éducation).</summary>
    public const string Professional = "Professional";

    /// <summary>Entreprise (EditionId <c>Enterprise*</c>, <c>IoTEnterprise*</c>, Enterprise multi-session <c>ServerRdsh</c>).</summary>
    public const string Enterprise = "Enterprise";

    /// <summary>Éducation (EditionId <c>Education*</c> ; Pro Éducation appartient à <see cref="Professional"/>).</summary>
    public const string Education = "Education";

    /// <summary>Windows Server (InstallationType <c>Server</c> ou <c>Server Core</c>, ou EditionId <c>Server*</c>).</summary>
    public const string Server = "Server";

    /// <summary>Toute édition cliente (non serveur, hors Windows PE).</summary>
    public const string Client = "Client";

    /// <summary>Familles reconnues.</summary>
    public static IReadOnlyList<string> Families { get; } = [Home, Professional, Enterprise, Education, Server, Client];

    /// <summary>Vrai si le jeton est syntaxiquement valide (famille ou EditionId : lettres et chiffres).</summary>
    public static bool IsValidToken(string? token) =>
        !string.IsNullOrWhiteSpace(token) && token.All(char.IsAsciiLetterOrDigit);

    /// <summary>
    /// Indique si l'image correspond au jeton : vrai, faux, ou null si les informations d'édition sont insuffisantes.
    /// </summary>
    public static bool? Matches(string token, WimImageInfo? info)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        var editionId = string.IsNullOrWhiteSpace(info?.EditionId) ? null : info!.EditionId!.Trim();
        var installationType = string.IsNullOrWhiteSpace(info?.InstallationType) ? null : info!.InstallationType!.Trim();
        var isServer = IsServer(editionId, installationType);

        if (token.Equals(Server, StringComparison.OrdinalIgnoreCase))
        {
            return isServer;
        }

        if (token.Equals(Client, StringComparison.OrdinalIgnoreCase))
        {
            if (installationType is not null && installationType.Equals("WindowsPE", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return isServer is null ? null : !isServer.Value;
        }

        var family = Families.FirstOrDefault(f => f.Equals(token, StringComparison.OrdinalIgnoreCase));
        if (family is not null)
        {
            if (editionId is null)
            {
                // Une édition serveur n'appartient à aucune famille cliente ; sinon l'édition est inconnue.
                return isServer == true ? false : null;
            }

            return FamilyOf(editionId) == family;
        }

        return editionId is null ? null : editionId.Equals(token, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Vrai si l'un des jetons correspond, faux si aucun, null si l'information manque pour conclure.</summary>
    public static bool? MatchesAny(IEnumerable<string> tokens, WimImageInfo? info)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var unknown = false;
        foreach (var token in tokens)
        {
            switch (Matches(token, info))
            {
                case true:
                    return true;
                case null:
                    unknown = true;
                    break;
            }
        }

        return unknown ? null : false;
    }

    /// <summary>Famille d'un EditionId connu (ex. <c>Professional</c> pour <c>ProfessionalWorkstation</c>), ou null si non classé.</summary>
    public static string? FamilyOf(string? editionId)
    {
        if (string.IsNullOrWhiteSpace(editionId))
        {
            return null;
        }

        var id = editionId.Trim();
        if (id.Equals("ServerRdsh", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("Enterprise", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("IoTEnterprise", StringComparison.OrdinalIgnoreCase))
        {
            return Enterprise;
        }

        if (id.StartsWith("Server", StringComparison.OrdinalIgnoreCase))
        {
            return Server;
        }

        if (id.StartsWith("Education", StringComparison.OrdinalIgnoreCase))
        {
            return Education;
        }

        if (id.StartsWith("Professional", StringComparison.OrdinalIgnoreCase))
        {
            return Professional;
        }

        if (id.StartsWith("Core", StringComparison.OrdinalIgnoreCase))
        {
            return Home;
        }

        return null;
    }

    /// <summary>Libellé de l'édition pour les messages (ex. « Professional », « édition inconnue »).</summary>
    public static string Describe(WimImageInfo? info)
    {
        if (!string.IsNullOrWhiteSpace(info?.EditionId))
        {
            return info!.EditionId!;
        }

        return string.IsNullOrWhiteSpace(info?.InstallationType) ? "édition inconnue" : info!.InstallationType!;
    }

    private static bool? IsServer(string? editionId, string? installationType)
    {
        if (installationType is not null)
        {
            return installationType.StartsWith("Server", StringComparison.OrdinalIgnoreCase);
        }

        if (editionId is null)
        {
            return null;
        }

        return FamilyOf(editionId) == Server;
    }
}

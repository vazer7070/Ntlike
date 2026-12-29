using Ntlike.Core.Presets;

namespace Ntlike.Core.Unattend;

/// <summary>Comptes fournis par un fichier de réponses.</summary>
public static class UnattendAccounts
{
    /// <summary>Nom du compte Administrateur intégré dans un fichier de réponses, dans toutes les langues.</summary>
    internal const string BuiltInAdministrator = "Administrator";

    /// <summary>Nom du compte Administrateur intégré dans un Windows de cette langue ; null si c'est le nom anglais.</summary>
    internal static string? BuiltInAdministratorIn(string? language) => language?.Trim().Split('-')[0].ToUpperInvariant() switch
    {
        "FR" => "Administrateur",
        "ES" or "PT" => "Administrador",
        "SV" => "Administratör",
        "FI" => "Järjestelmänvalvoja",
        "HU" => "Rendszergazda",
        "RU" => "Администратор",
        _ => null,
    };

    /// <summary>
    /// Un compte permet d'ouvrir une session à la fin de l'installation : compte local, Administrateur intégré ou compte du domaine
    /// joint avant le premier démarrage. L'installation se termine alors sans personne devant le poste.
    /// </summary>
    public static bool AreProvided(UnattendOptions options, DomainJoinOptions domain, bool isServer)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(domain);
        return (options.LocalAccounts ?? []).Any(a => !string.IsNullOrWhiteSpace(a?.Name))
            || Domain.DomainPlanner.EffectiveJoin(options, domain).Mode is DomainJoinMode.Unattend or DomainJoinMode.OfflineBlob
            || (options.AdministratorPassword is not null && (isServer || options.EnableBuiltInAdministrator));
    }

    /// <summary>Administrateur de ce poste dont le fichier de réponses de NTLike ouvre la session automatiquement ; null sinon.</summary>
    public static string? AutomaticAdministrator(UnattendOptions? options)
    {
        var name = options?.AutoLogon?.Username?.Trim();
        if (options is not { Enabled: true, AutoLogon: { Enabled: true } autoLogon } || string.IsNullOrEmpty(name)
            || !string.IsNullOrWhiteSpace(options.CustomAnswerFile) || !string.IsNullOrWhiteSpace(autoLogon.Domain))
        {
            return null;
        }

        return string.Equals(name, BuiltInAdministrator, StringComparison.OrdinalIgnoreCase)
            || (options.LocalAccounts ?? []).Any(a => a is { IsAdministrator: true } && string.Equals(a.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase))
                ? name
                : null;
    }
}

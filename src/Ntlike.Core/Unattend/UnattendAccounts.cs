using Ntlike.Core.Presets;

namespace Ntlike.Core.Unattend;

/// <summary>Comptes fournis par un fichier de réponses.</summary>
public static class UnattendAccounts
{
    /// <summary>
    /// Un compte permet d'ouvrir une session à la fin de l'installation : compte local, Administrateur intégré ou compte du domaine
    /// joint avant le premier démarrage. L'installation se termine alors sans personne devant le poste.
    /// </summary>
    public static bool AreProvided(UnattendOptions options, DomainJoinOptions domain, bool isServer)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(domain);
        return (options.LocalAccounts ?? []).Any(a => !string.IsNullOrWhiteSpace(a?.Name))
            || domain.Mode is DomainJoinMode.Unattend or DomainJoinMode.OfflineBlob
            || (options.AdministratorPassword is not null && (isServer || options.EnableBuiltInAdministrator));
    }
}

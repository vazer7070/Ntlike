using Ntlike.Core.Security;

namespace Ntlike.Core.Presets;

/// <summary>Méthode de jonction au domaine.</summary>
public enum DomainJoinMode
{
    /// <summary>Aucune configuration.</summary>
    None,

    /// <summary>Groupe de travail (<c>JoinWorkgroup</c>).</summary>
    Workgroup,

    /// <summary>Jonction pendant la passe specialize via <c>Microsoft-Windows-UnattendedJoin</c> (identifiants en clair dans le fichier de réponses).</summary>
    Unattend,

    /// <summary>Jonction hors ligne via un blob <c>djoin /provision</c> (un compte ordinateur par blob).</summary>
    OfflineBlob,

    /// <summary>Jonction après l'installation (SetupComplete, <c>Add-Computer</c> avec nouvelles tentatives).</summary>
    PostSetup,

    /// <summary>Déléguée au client FOG (module HostnameChanger, paramètres AD de l'hôte dans FOG).</summary>
    FogClient,
}

/// <summary>Application d'un blob de jonction hors ligne.</summary>
public enum OfflineBlobMethod
{
    /// <summary>Insertion dans le fichier de réponses (<c>Provisioning/AccountData</c>).</summary>
    Unattend,

    /// <summary><c>djoin /requestodj /windowspath</c> sur l'image montée.</summary>
    RequestOdj,
}

public sealed class DomainJoinOptions
{
    public DomainJoinMode Mode { get; set; } = DomainJoinMode.None;

    public string? Workgroup { get; set; } = "WORKGROUP";

    /// <summary>Nom DNS du domaine (ex. <c>corp.contoso.local</c>).</summary>
    public string? Domain { get; set; }

    /// <summary>Unité d'organisation (DN), ex. <c>OU=Postes,DC=corp,DC=contoso,DC=local</c>.</summary>
    public string? OrganizationalUnit { get; set; }

    /// <summary>Compte de jonction (nom seul ou UPN). Utilisez un compte délégué aux seuls droits de jonction.</summary>
    public string? Username { get; set; }

    /// <summary>Domaine du compte de jonction s'il diffère de <see cref="Domain"/>.</summary>
    public string? CredentialDomain { get; set; }

    public SecretValue? Password { get; set; }

    /// <summary>
    /// Mode Unattend : jonction à un compte ordinateur pré-créé sans identifiants de domaine (<c>UnsecureJoin</c>),
    /// avec éventuellement <see cref="MachinePassword"/>.
    /// </summary>
    public bool UnsecureJoin { get; set; }

    /// <summary>Mot de passe du compte ordinateur pré-créé (<c>MachinePassword</c>, avec <see cref="UnsecureJoin"/>), écrit en clair dans le fichier de réponses.</summary>
    public SecretValue? MachinePassword { get; set; }

    /// <summary>Fichier produit par <c>djoin /provision /savefile</c>.</summary>
    public string? OfflineBlobFile { get; set; }

    public OfflineBlobMethod BlobMethod { get; set; } = OfflineBlobMethod.Unattend;

    /// <summary>Jonction après installation : nombre de tentatives.</summary>
    public int RetryCount { get; set; } = 10;

    public int RetryDelaySeconds { get; set; } = 30;

    public bool RebootAfterJoin { get; set; } = true;

    /// <summary>
    /// Jonction après l'installation : cherche d'abord le compte de ce nom dans l'annuaire et s'arrête s'il appartient à un autre
    /// ordinateur (identifiant SMBIOS noté sur le compte). Une réinstallation du même ordinateur reprend son compte.
    /// </summary>
    public bool CheckExistingAccount { get; set; }

    /// <summary>Groupes/comptes du domaine à ajouter aux administrateurs locaux (ex. <c>CORP\Support-Postes</c>).</summary>
    public List<string> LocalAdministrators { get; set; } = new();

    /// <summary>Même configuration avec une autre méthode.</summary>
    internal DomainJoinOptions With(DomainJoinMode mode)
    {
        var copy = (DomainJoinOptions)MemberwiseClone();
        copy.Mode = mode;
        return copy;
    }
}

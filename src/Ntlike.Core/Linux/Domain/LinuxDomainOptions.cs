using Ntlike.Core.Security;

namespace Ntlike.Core.Linux.Domain;

/// <summary>Moyen de joindre le domaine.</summary>
public enum LinuxDomainMethod
{
    /// <summary>Au premier démarrage, avec un compte.</summary>
    Account,

    /// <summary>Au premier démarrage, avec le mot de passe à usage unique d'un ordinateur déjà créé.</summary>
    OneTimePassword,

    /// <summary>Hors ligne : fichier de clés (<c>.keytab</c>) déjà préparé.</summary>
    Keytab,
}

/// <summary>Jonction à un domaine Active Directory (<c>linux.domain</c>).</summary>
public sealed class LinuxDomainOptions
{
    public bool Enabled { get; set; }

    /// <summary>Domaine (<c>exemple.local</c>).</summary>
    public string Domain { get; set; } = string.Empty;

    public LinuxDomainMethod Method { get; set; } = LinuxDomainMethod.Account;

    /// <summary>Compte autorisé à joindre des ordinateurs.</summary>
    public string? Account { get; set; }

    /// <summary>Son mot de passe, ou le mot de passe à usage unique.</summary>
    public SecretValue? Password { get; set; }

    /// <summary>Fichier de clés de l'ordinateur, pour <see cref="LinuxDomainMethod.Keytab"/>.</summary>
    public string? KeytabFile { get; set; }

    /// <summary>Unité d'organisation (<c>OU=Postes,DC=exemple,DC=local</c>).</summary>
    public string? OrganizationalUnit { get; set; }

    /// <summary>Contrôleur de domaine à joindre ; null = trouvé par le DNS.</summary>
    public string? Server { get; set; }

    /// <summary>Serveurs DNS du domaine, si le réseau ne les donne pas.</summary>
    public List<string> DnsServers { get; set; } = new();

    /// <summary>Utilisateurs et groupes (<c>@groupe</c>) qui peuvent ouvrir une session ; vide = tous.</summary>
    public List<string> Allow { get; set; } = new();

    /// <summary>Utilisateurs et groupes du domaine qui administrent le poste.</summary>
    public List<string> Administrators { get; set; } = new();

    /// <summary>Noms d'utilisateurs sans le domaine (<c>dupont</c> et non <c>dupont@exemple.local</c>).</summary>
    public bool ShortNames { get; set; } = true;

    /// <summary>Crée le dossier personnel à la première ouverture de session.</summary>
    public bool CreateHomes { get; set; } = true;

    /// <summary>Applique les stratégies de groupe d'accès de Windows.</summary>
    public bool GroupPolicyAccess { get; set; }
}

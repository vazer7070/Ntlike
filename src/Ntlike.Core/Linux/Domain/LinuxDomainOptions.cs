using Ntlike.Core.Security;

namespace Ntlike.Core.Linux.Domain;

/// <summary>Moyen de joindre le domaine.</summary>
public enum LinuxDomainMethod
{
    /// <summary>Avec un compte du domaine.</summary>
    Account,

    /// <summary>Avec le mot de passe à usage unique d'un ordinateur déjà créé dans l'annuaire.</summary>
    OneTimePassword,

    /// <summary>Hors ligne : fichier de clés (<c>.keytab</c>) ou fichier de <c>djoin /provision</c>.</summary>
    Keytab,
}

/// <summary>Quand le domaine est joint avec un compte ou un mot de passe à usage unique.</summary>
public enum LinuxDomainTime
{
    /// <summary>Au premier démarrage de chaque poste.</summary>
    FirstBoot,

    /// <summary>À la fin de l'installation.</summary>
    Install,

    /// <summary>À la construction, pour un seul poste au nom fixe : l'image ne reçoit que les clés de l'ordinateur.</summary>
    Build,
}

/// <summary>Service qui relie le poste au domaine.</summary>
public enum LinuxDomainClient
{
    /// <summary>SSSD.</summary>
    Sssd,

    /// <summary>Winbind, de Samba.</summary>
    Winbind,
}

/// <summary>Jonction à un domaine Active Directory (<c>linux.domain</c>).</summary>
public sealed class LinuxDomainOptions
{
    public bool Enabled { get; set; }

    /// <summary>Domaine (<c>exemple.local</c>).</summary>
    public string Domain { get; set; } = string.Empty;

    /// <summary>Nom court du domaine (<c>EXEMPLE</c>) ; null = demandé au contrôleur.</summary>
    public string? NetbiosDomain { get; set; }

    public LinuxDomainMethod Method { get; set; } = LinuxDomainMethod.Account;

    /// <summary>Quand le domaine est joint, sauf pour <see cref="LinuxDomainMethod.Keytab"/>.</summary>
    public LinuxDomainTime When { get; set; } = LinuxDomainTime.FirstBoot;

    /// <summary>Compte autorisé à joindre des ordinateurs.</summary>
    public string? Account { get; set; }

    /// <summary>Son mot de passe, ou le mot de passe à usage unique (vide : celui d'un compte ordinateur réinitialisé).</summary>
    public SecretValue? Password { get; set; }

    /// <summary>Fichier de clés de l'ordinateur ou fichier de <c>djoin</c>, pour <see cref="LinuxDomainMethod.Keytab"/>.</summary>
    public string? KeytabFile { get; set; }

    /// <summary>Garde toujours le mot de passe de l'ordinateur : la même image peut être redéployée sur le même poste.</summary>
    public bool KeepPassword { get; set; }

    /// <summary>Unité d'organisation (<c>OU=Postes,DC=exemple,DC=local</c>).</summary>
    public string? OrganizationalUnit { get; set; }

    /// <summary>Contrôleur de domaine à joindre ; null = trouvé par le DNS.</summary>
    public string? Server { get; set; }

    /// <summary>Serveurs DNS du domaine, si le réseau ne les donne pas.</summary>
    public List<string> DnsServers { get; set; } = new();

    /// <summary>Service qui relie le poste au domaine.</summary>
    public LinuxDomainClient Client { get; set; } = LinuxDomainClient.Sssd;

    /// <summary>Ajoute depuis les dépôts les paquets nécessaires.</summary>
    public bool InstallPackages { get; set; } = true;

    /// <summary>Utilisateurs et groupes (<c>@groupe</c>) qui peuvent ouvrir une session ; vide = tous.</summary>
    public List<string> Allow { get; set; } = new();

    /// <summary>Utilisateurs et groupes (<c>@groupe</c>) du domaine qui administrent le poste.</summary>
    public List<string> Administrators { get; set; } = new();

    /// <summary>Ils administrent sans saisir de mot de passe.</summary>
    public bool PasswordlessSudo { get; set; }

    /// <summary>Noms d'utilisateurs sans le domaine (<c>dupont</c> et non <c>dupont@exemple.local</c>).</summary>
    public bool ShortNames { get; set; } = true;

    /// <summary>Crée le dossier personnel à la première ouverture de session.</summary>
    public bool CreateHomes { get; set; } = true;

    /// <summary>Dossier personnel, avec <c>%u</c> (utilisateur) et <c>%d</c> (domaine) ; null = <c>/home/%u</c>, ou <c>/home/%u@%d</c> avec les noms complets.</summary>
    public string? HomeFolder { get; set; }

    /// <summary>Interpréteur de commandes ; null = <c>/bin/bash</c>.</summary>
    public string? Shell { get; set; }

    /// <summary>Ouvre les sessions déjà ouvertes une fois quand le domaine est injoignable.</summary>
    public bool OfflineLogin { get; set; } = true;

    /// <summary>Prend les numéros d'utilisateurs et de groupes de l'annuaire (<c>uidNumber</c>, <c>gidNumber</c>) au lieu de les calculer.</summary>
    public bool DirectoryIds { get; set; }

    /// <summary>Applique les stratégies de groupe d'accès de Windows (SSSD).</summary>
    public bool GroupPolicyAccess { get; set; }

    /// <summary>Le poste inscrit son adresse dans le DNS du domaine.</summary>
    public bool DynamicDns { get; set; } = true;

    /// <summary>Prend l'heure des contrôleurs de domaine, sauf si <c>linux.identity.timeServers</c> en nomme d'autres.</summary>
    public bool TimeFromDomain { get; set; } = true;

    /// <summary>Lignes ajoutées à <c>sssd.conf</c> (section du domaine) ou à <c>smb.conf</c> (<c>[global]</c>) ; une ligne <c>[section]</c> en ouvre une autre.</summary>
    public List<string> ExtraLines { get; set; } = new();

    /// <summary>Arguments ajoutés à la commande de jonction (<c>--use-ldaps</c> pour adcli).</summary>
    public string? JoinArguments { get; set; }

    /// <summary>Nombre de tentatives quand le domaine ne répond pas.</summary>
    public int RetryCount { get; set; } = 10;

    /// <summary>Secondes entre deux tentatives.</summary>
    public int RetryDelaySeconds { get; set; } = 30;
}

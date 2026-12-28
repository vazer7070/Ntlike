using System.Text.Json.Serialization;
using Ntlike.Core.Security;

namespace Ntlike.Core.Linux.Domain;

/// <summary>Annuaire des comptes.</summary>
public enum LinuxDirectory
{
    /// <summary>Active Directory.</summary>
    ActiveDirectory,

    /// <summary>FreeIPA (Red Hat IdM).</summary>
    FreeIpa,

    /// <summary>Annuaire LDAP, sans jonction.</summary>
    Ldap,
}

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

/// <summary>Disposition des comptes et des groupes d'un annuaire LDAP.</summary>
public enum LinuxLdapSchema
{
    /// <summary>Membres d'un groupe désignés par leur nom (<c>memberUid</c>).</summary>
    Rfc2307,

    /// <summary>Membres d'un groupe désignés par leur entrée (<c>member</c>).</summary>
    Rfc2307bis,

    /// <summary>Comme Active Directory (<c>sAMAccountName</c>).</summary>
    ActiveDirectory,
}

/// <summary>Qui vérifie les mots de passe d'un annuaire LDAP.</summary>
public enum LinuxLdapSignIn
{
    /// <summary>L'annuaire.</summary>
    Ldap,

    /// <summary>Un domaine Kerberos.</summary>
    Kerberos,
}

/// <summary>Annuaire LDAP (<c>linux.domain.ldap</c>).</summary>
public sealed class LinuxLdapOptions
{
    /// <summary>Serveurs, du préféré au dernier : nom, ou adresse <c>ldap://</c> ou <c>ldaps://</c> ; vide = trouvés par le DNS du domaine.</summary>
    public List<string> Servers { get; set; } = new();

    /// <summary>Base de recherche (<c>dc=exemple,dc=local</c>) ; null = d'après le domaine.</summary>
    public string? SearchBase { get; set; }

    /// <summary>Disposition des comptes et des groupes.</summary>
    public LinuxLdapSchema Schema { get; set; } = LinuxLdapSchema.Rfc2307;

    /// <summary>Chiffre les connexions <c>ldap://</c> par StartTLS.</summary>
    public bool StartTls { get; set; } = true;

    /// <summary>Refuse un serveur dont le certificat n'est pas valable.</summary>
    public bool VerifyCertificate { get; set; } = true;

    /// <summary>Qui vérifie les mots de passe.</summary>
    public LinuxLdapSignIn SignIn { get; set; } = LinuxLdapSignIn.Ldap;

    /// <summary>Serveur Kerberos ; null = trouvé par le DNS.</summary>
    public string? KerberosServer { get; set; }

    /// <summary>Filtre LDAP des comptes acceptés (<c>(memberOf=cn=postes,ou=groups,dc=exemple,dc=local)</c>).</summary>
    public string? AccessFilter { get; set; }
}

/// <summary>Jonction à un domaine, ou comptes d'un annuaire (<c>linux.domain</c>).</summary>
public sealed class LinuxDomainOptions
{
    public bool Enabled { get; set; }

    /// <summary>Annuaire.</summary>
    public LinuxDirectory Directory { get; set; } = LinuxDirectory.ActiveDirectory;

    /// <summary>Domaine (<c>exemple.local</c>) ; facultatif pour LDAP quand la base de recherche le donne, ou quand les serveurs sont donnés.</summary>
    public string Domain { get; set; } = string.Empty;

    /// <summary>Nom court du domaine (<c>EXEMPLE</c>) ; null = demandé au contrôleur.</summary>
    public string? NetbiosDomain { get; set; }

    public LinuxDomainMethod Method { get; set; } = LinuxDomainMethod.Account;

    /// <summary>Quand le domaine est joint, sauf pour <see cref="LinuxDomainMethod.Keytab"/> avec Active Directory.</summary>
    public LinuxDomainTime When { get; set; } = LinuxDomainTime.FirstBoot;

    /// <summary>Compte autorisé à joindre des ordinateurs ; pour LDAP, nom complet (DN) du compte de lecture, null = anonyme.</summary>
    public string? Account { get; set; }

    /// <summary>Son mot de passe, ou le mot de passe à usage unique (vide : celui d'un compte ordinateur réinitialisé).</summary>
    public SecretValue? Password { get; set; }

    /// <summary>Fichier de clés de l'ordinateur, ou fichier de <c>djoin</c> d'Active Directory, pour <see cref="LinuxDomainMethod.Keytab"/>.</summary>
    public string? KeytabFile { get; set; }

    /// <summary>Garde toujours le mot de passe de l'ordinateur : la même image peut être redéployée sur le même poste.</summary>
    public bool KeepPassword { get; set; }

    /// <summary>Unité d'organisation (<c>OU=Postes,DC=exemple,DC=local</c>).</summary>
    public string? OrganizationalUnit { get; set; }

    /// <summary>Contrôleur de domaine ou serveur FreeIPA à joindre ; null = trouvé par le DNS.</summary>
    public string? Server { get; set; }

    /// <summary>Domaine Kerberos de FreeIPA ou de LDAP ; null = le nom du domaine en majuscules.</summary>
    public string? Realm { get; set; }

    /// <summary>Certificat de l'autorité de FreeIPA ou de LDAP ; null = celui que donne FreeIPA, ou les autorités du système.</summary>
    public string? CertificateAuthority { get; set; }

    /// <summary>Annuaire LDAP.</summary>
    public LinuxLdapOptions Ldap { get; set; } = new();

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

    /// <summary>
    /// Dossier personnel, avec <c>%u</c> (utilisateur) et <c>%d</c> (domaine) ; null = <c>/home/%u</c>, ou <c>/home/%u@%d</c> avec les noms
    /// complets. Avec FreeIPA et LDAP, il remplace celui de l'annuaire.
    /// </summary>
    public string? HomeFolder { get; set; }

    /// <summary>Interpréteur de commandes ; null = <c>/bin/bash</c>. Avec FreeIPA et LDAP, il remplace celui de l'annuaire.</summary>
    public string? Shell { get; set; }

    /// <summary>Ouvre les sessions déjà ouvertes une fois quand le domaine est injoignable.</summary>
    public bool OfflineLogin { get; set; } = true;

    /// <summary>Prend les numéros d'utilisateurs et de groupes de l'annuaire (<c>uidNumber</c>, <c>gidNumber</c>) au lieu de les calculer.</summary>
    public bool DirectoryIds { get; set; }

    /// <summary>Applique les règles sudo de FreeIPA ou de LDAP.</summary>
    public bool SudoRules { get; set; } = true;

    /// <summary>Accepte dans SSH les clés publiques de FreeIPA ou de LDAP.</summary>
    public bool SshKeys { get; set; } = true;

    /// <summary>Emplacement FreeIPA dont le poste monte les dossiers (<c>default</c>) ; null = aucun.</summary>
    public string? AutomountLocation { get; set; }

    /// <summary>Inscrit dans FreeIPA un poste qui y est déjà, après un redéploiement.</summary>
    public bool ForceJoin { get; set; } = true;

    /// <summary>Applique les stratégies de groupe d'accès de Windows (SSSD).</summary>
    public bool GroupPolicyAccess { get; set; }

    /// <summary>Le poste inscrit son adresse dans le DNS du domaine.</summary>
    public bool DynamicDns { get; set; } = true;

    /// <summary>Prend l'heure des contrôleurs de domaine ou des serveurs FreeIPA, sauf si <c>linux.identity.timeServers</c> en nomme d'autres.</summary>
    public bool TimeFromDomain { get; set; } = true;

    /// <summary>Lignes ajoutées à <c>sssd.conf</c> (section du domaine) ou à <c>smb.conf</c> (<c>[global]</c>) ; une ligne <c>[section]</c> en ouvre une autre.</summary>
    public List<string> ExtraLines { get; set; } = new();

    /// <summary>Arguments ajoutés à la commande de jonction (<c>--use-ldaps</c> pour adcli, <c>--ssh-trust-dns</c> pour ipa-client-install).</summary>
    public string? JoinArguments { get; set; }

    /// <summary>Nombre de tentatives quand le domaine ne répond pas.</summary>
    public int RetryCount { get; set; } = 10;

    /// <summary>Secondes entre deux tentatives.</summary>
    public int RetryDelaySeconds { get; set; } = 30;

    /// <summary>Domaine du DNS ; pour LDAP, celui de la base de recherche quand aucun n'est donné. Vide si rien ne le dit.</summary>
    [JsonIgnore]
    public string DnsDomain => Directory == LinuxDirectory.Ldap ? LinuxLdapDirectory.Domain(this) ?? string.Empty : Domain;

    /// <summary>Le poste reçoit des tickets Kerberos.</summary>
    [JsonIgnore]
    public bool HasKerberos => Enabled && (Directory != LinuxDirectory.Ldap || Ldap.SignIn == LinuxLdapSignIn.Kerberos);
}

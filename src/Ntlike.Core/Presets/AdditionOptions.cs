using Ntlike.Core.Security;

namespace Ntlike.Core.Presets;

/// <summary>
/// Éléments ajoutés à Windows : certificats, réseau, services, tâches, raccourcis, polices, stratégies et alimentation. Ce
/// qui peut l'être est écrit hors ligne ; le reste s'exécute pendant la post-installation, avant les logiciels.
/// </summary>
public sealed class AdditionOptions
{
    /// <summary>Certificats importés dans les magasins de l'ordinateur.</summary>
    public List<CertificateAddition> Certificates { get; set; } = new();

    /// <summary>Profils Wi-Fi disponibles pour tous les utilisateurs.</summary>
    public List<WifiProfileAddition> WifiProfiles { get; set; } = new();

    /// <summary>Lignes ajoutées au fichier <c>hosts</c>.</summary>
    public List<HostsEntry> Hosts { get; set; } = new();

    /// <summary>Règles du pare-feu Windows.</summary>
    public List<FirewallRuleAddition> FirewallRules { get; set; } = new();

    /// <summary>Variables d'environnement de l'ordinateur.</summary>
    public List<EnvironmentVariableAddition> EnvironmentVariables { get; set; } = new();

    /// <summary>Services Windows créés dans l'image ; leur programme est copié par <c>settings.files</c>.</summary>
    public List<ServiceAddition> Services { get; set; } = new();

    /// <summary>Tâches planifiées.</summary>
    public List<ScheduledTaskAddition> Tasks { get; set; } = new();

    /// <summary>Raccourcis du bureau, du menu Démarrer ou du démarrage.</summary>
    public List<ShortcutAddition> Shortcuts { get; set; } = new();

    /// <summary>Polices (.ttf, .otf, .ttc) ou dossiers de polices.</summary>
    public List<string> Fonts { get; set; } = new();

    /// <summary>Imprimantes installées pour tous les utilisateurs.</summary>
    public List<PrinterAddition> Printers { get; set; } = new();

    /// <summary>Stratégies de groupe locales importées.</summary>
    public List<GroupPolicyAddition> Policies { get; set; } = new();

    /// <summary>Alimentation.</summary>
    public PowerOptions Power { get; set; } = new();
}

/// <summary>Magasin de certificats de l'ordinateur.</summary>
public enum CertificateStoreKind
{
    /// <summary>Autorités de certification racines de confiance (<c>Root</c>).</summary>
    Root,

    /// <summary>Autorités intermédiaires (<c>CA</c>).</summary>
    IntermediateAuthority,

    /// <summary>Éditeurs approuvés (<c>TrustedPublisher</c>).</summary>
    TrustedPublisher,

    /// <summary>Personnes autorisées (<c>TrustedPeople</c>).</summary>
    TrustedPeople,

    /// <summary>Certificats non autorisés (<c>Disallowed</c>).</summary>
    Disallowed,

    /// <summary>Personnel (<c>My</c>), avec clé privée : fichier .pfx.</summary>
    Personal,
}

public sealed class CertificateAddition
{
    /// <summary>Fichier .cer, .crt, .pem, .p7b (chaîne) ou .pfx.</summary>
    public string Path { get; set; } = string.Empty;

    public CertificateStoreKind Store { get; set; } = CertificateStoreKind.Root;

    /// <summary>Mot de passe d'un fichier .pfx.</summary>
    public SecretValue? Password { get; set; }

    public bool Enabled { get; set; } = true;
}

public enum WifiSecurity
{
    Open,

    /// <summary>WPA2 personnel (clé partagée, AES).</summary>
    Wpa2Personal,

    /// <summary>WPA3 personnel (SAE).</summary>
    Wpa3Personal,
}

public sealed class WifiProfileAddition
{
    /// <summary>Profil exporté par <c>netsh wlan export profile key=clear</c> ; remplace les propriétés suivantes (802.1X, etc.).</summary>
    public string? ProfileFile { get; set; }

    public string Ssid { get; set; } = string.Empty;

    public WifiSecurity Security { get; set; } = WifiSecurity.Wpa2Personal;

    public SecretValue? Key { get; set; }

    /// <summary>Réseau qui ne diffuse pas son nom.</summary>
    public bool Hidden { get; set; }

    public bool AutoConnect { get; set; } = true;

    public bool Enabled { get; set; } = true;
}

public sealed class HostsEntry
{
    /// <summary>Adresse IPv4 ou IPv6.</summary>
    public string Address { get; set; } = string.Empty;

    /// <summary>Noms associés à l'adresse.</summary>
    public List<string> Names { get; set; } = new();

    public bool Enabled { get; set; } = true;
}

public enum FirewallDirection
{
    Inbound,
    Outbound,
}

public enum FirewallAction
{
    Allow,
    Block,
}

public enum FirewallProtocol
{
    Any,
    Tcp,
    Udp,
    IcmpV4,
    IcmpV6,
}

[Flags]
public enum FirewallProfiles
{
    None = 0,
    Domain = 1,
    Private = 2,
    Public = 4,
    All = Domain | Private | Public,
}

public sealed class FirewallRuleAddition
{
    public string Name { get; set; } = string.Empty;

    public FirewallDirection Direction { get; set; } = FirewallDirection.Inbound;

    public FirewallAction Action { get; set; } = FirewallAction.Allow;

    public FirewallProtocol Protocol { get; set; } = FirewallProtocol.Tcp;

    /// <summary>Ports locaux (ex. <c>3389</c>, <c>5000-5010,8080</c>) ; null = tous.</summary>
    public string? LocalPorts { get; set; }

    /// <summary>Ports distants ; null = tous.</summary>
    public string? RemotePorts { get; set; }

    /// <summary>Adresses distantes (ex. <c>192.168.0.0/16</c>, <c>LocalSubnet</c>), séparées par des virgules ; null = toutes.</summary>
    public string? RemoteAddresses { get; set; }

    /// <summary>Programme concerné (ex. <c>%ProgramFiles%\Contoso\app.exe</c>) ; null = tous.</summary>
    public string? Program { get; set; }

    /// <summary>Service concerné (nom court) ; null = tous.</summary>
    public string? Service { get; set; }

    public FirewallProfiles Profiles { get; set; } = FirewallProfiles.All;

    public bool Enabled { get; set; } = true;
}

public enum EnvironmentVariableMode
{
    /// <summary>Crée ou remplace la variable.</summary>
    Set,

    /// <summary>Ajoute la valeur à la fin d'une liste séparée par des points-virgules (ex. <c>Path</c>).</summary>
    Append,

    /// <summary>Supprime la variable.</summary>
    Remove,
}

public sealed class EnvironmentVariableAddition
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Valeur ; écrite en chaîne extensible si elle contient une variable (<c>%SystemRoot%</c>).</summary>
    public string? Value { get; set; }

    public EnvironmentVariableMode Mode { get; set; } = EnvironmentVariableMode.Set;

    public bool Enabled { get; set; } = true;
}

public enum ServiceAccount
{
    LocalSystem,
    LocalService,
    NetworkService,
}

public sealed class ServiceAddition
{
    /// <summary>Nom court du service.</summary>
    public string Name { get; set; } = string.Empty;

    public string? DisplayName { get; set; }

    public string? Description { get; set; }

    /// <summary>Ligne de commande du service (ex. <c>"C:\Program Files\Contoso\service.exe" --service</c>).</summary>
    public string CommandLine { get; set; } = string.Empty;

    public ServiceStartMode StartMode { get; set; } = ServiceStartMode.Automatic;

    public ServiceAccount Account { get; set; } = ServiceAccount.LocalSystem;

    /// <summary>Services qui doivent démarrer avant lui.</summary>
    public List<string> DependsOn { get; set; } = new();

    public bool Enabled { get; set; } = true;
}

public enum TaskTriggerKind
{
    /// <summary>Au démarrage de l'ordinateur.</summary>
    Startup,

    /// <summary>À l'ouverture de session de tout utilisateur.</summary>
    Logon,

    /// <summary>Tous les jours à <see cref="ScheduledTaskAddition.Time"/>.</summary>
    Daily,

    /// <summary>Une fois par semaine, le lundi, à <see cref="ScheduledTaskAddition.Time"/>.</summary>
    Weekly,
}

public enum TaskPrincipalKind
{
    /// <summary>Compte SYSTEM.</summary>
    System,

    /// <summary>Utilisateur dont la session est ouverte.</summary>
    InteractiveUser,
}

public sealed class ScheduledTaskAddition
{
    /// <summary>Chemin et nom de la tâche (ex. <c>\Contoso\Inventaire</c>).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Tâche exportée en XML ; remplace les propriétés suivantes.</summary>
    public string? XmlFile { get; set; }

    public string? Program { get; set; }

    public string? Arguments { get; set; }

    public TaskTriggerKind Trigger { get; set; } = TaskTriggerKind.Startup;

    /// <summary>Heure locale (<c>HH:mm</c>) des déclencheurs quotidien et hebdomadaire.</summary>
    public string Time { get; set; } = "12:00";

    public TaskPrincipalKind RunAs { get; set; } = TaskPrincipalKind.System;

    /// <summary>Exécute avec les privilèges les plus élevés.</summary>
    public bool HighestPrivileges { get; set; } = true;

    public bool Enabled { get; set; } = true;
}

public enum ShortcutLocation
{
    PublicDesktop,
    StartMenu,

    /// <summary>Lancé à chaque ouverture de session.</summary>
    Startup,
}

public sealed class ShortcutAddition
{
    /// <summary>Nom affiché ; un sous-dossier est accepté dans le menu Démarrer (<c>Contoso\Portail</c>).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Programme, dossier ou adresse web (raccourci .url).</summary>
    public string Target { get; set; } = string.Empty;

    public string? Arguments { get; set; }

    public string? WorkingDirectory { get; set; }

    /// <summary>Icône sur le poste (ex. <c>%SystemRoot%\System32\shell32.dll,13</c>).</summary>
    public string? Icon { get; set; }

    public ShortcutLocation Location { get; set; } = ShortcutLocation.PublicDesktop;

    public bool Enabled { get; set; } = true;
}

public sealed class PrinterAddition
{
    /// <summary>Nom de l'imprimante ; pour une imprimante partagée, son chemin (<c>\\serveur\imprimante</c>).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Adresse IP ou nom d'une imprimante réseau ; null pour une imprimante partagée.</summary>
    public string? Host { get; set; }

    /// <summary>Nom du pilote tel que l'annonce son .inf.</summary>
    public string? DriverName { get; set; }

    /// <summary>Fichier .inf du pilote, copié dans l'image avec son dossier ; null = pilote déjà présent.</summary>
    public string? DriverInf { get; set; }

    public bool Enabled { get; set; } = true;
}

public enum GroupPolicyScope
{
    Computer,
    User,
}

public sealed class GroupPolicyAddition
{
    /// <summary>Fichier <c>Registry.pol</c>, dossier <c>GroupPolicy</c> ou sauvegarde d'une GPO (<c>{GUID}</c>).</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>Partie concernée, pour un fichier <c>Registry.pol</c> seul.</summary>
    public GroupPolicyScope Scope { get; set; } = GroupPolicyScope.Computer;

    public bool Enabled { get; set; } = true;
}

public enum PowerPlanKind
{
    /// <summary>Mode de Windows conservé.</summary>
    Keep,
    Balanced,
    HighPerformance,
    PowerSaver,

    /// <summary>Performances optimales.</summary>
    Ultimate,
}

/// <summary>Alimentation : mode, veille et veille prolongée. Une durée null est conservée, 0 = jamais.</summary>
public sealed class PowerOptions
{
    public PowerPlanKind Plan { get; set; } = PowerPlanKind.Keep;

    /// <summary>Mode exporté par <c>powercfg /export</c> (.pow), importé et activé à la place de <see cref="Plan"/>.</summary>
    public string? PlanFile { get; set; }

    /// <summary>Extinction de l'écran sur secteur, en minutes.</summary>
    public int? DisplayTimeoutAc { get; set; }

    /// <summary>Extinction de l'écran sur batterie, en minutes.</summary>
    public int? DisplayTimeoutDc { get; set; }

    /// <summary>Mise en veille sur secteur, en minutes.</summary>
    public int? SleepTimeoutAc { get; set; }

    /// <summary>Mise en veille sur batterie, en minutes.</summary>
    public int? SleepTimeoutDc { get; set; }

    /// <summary>Veille prolongée ; null = inchangée.</summary>
    public bool? Hibernate { get; set; }
}

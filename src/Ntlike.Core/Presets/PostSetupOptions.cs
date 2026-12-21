namespace Ntlike.Core.Presets;

/// <summary>Moment d'exécution d'une action de post-installation.</summary>
public enum PostSetupPhase
{
    /// <summary>SetupComplete.cmd : une fois, en SYSTEM, après l'installation et avant la première ouverture de session.</summary>
    SetupComplete,

    /// <summary>Première ouverture de session (FirstLogonCommands du fichier de réponses).</summary>
    FirstLogon,

    /// <summary>Une fois par utilisateur à sa première ouverture de session (Active Setup).</summary>
    EveryUserFirstLogon,
}

/// <summary>Type d'installation d'un logiciel de post-installation.</summary>
public enum SoftwareKind
{
    /// <summary>Paquet Windows Installer (msiexec /i ... /qn /norestart ; un correctif .msp utilise /p).</summary>
    Msi,

    /// <summary>Programme d'installation .exe avec arguments silencieux.</summary>
    Exe,

    /// <summary>Paquet MSIX/Appx installé pour la machine.</summary>
    Msix,

    /// <summary>Paquet winget (nécessite le réseau et App Installer).</summary>
    Winget,

    /// <summary>Paquet Chocolatey (nécessite le réseau).</summary>
    Chocolatey,

    /// <summary>Script PowerShell (.ps1) exécuté par Windows PowerShell 5.1 dans un processus distinct.</summary>
    PowerShell,

    /// <summary>
    /// Ligne de commande arbitraire (cmd.exe) : fichier .cmd/.bat/.exe de <see cref="SoftwareItem.Source"/> suivi des
    /// <see cref="SoftwareItem.Arguments"/>, ou, sans source, <see cref="SoftwareItem.Arguments"/> comme commande complète.
    /// </summary>
    Command,
}

/// <summary>Logiciel à installer après le déploiement.</summary>
public sealed class SoftwareItem
{
    /// <summary>Nom affiché dans les journaux (et base du nom de dossier dans l'image).</summary>
    public string Name { get; set; } = string.Empty;

    public SoftwareKind Kind { get; set; } = SoftwareKind.Exe;

    /// <summary>Fichier local (copié dans l'image) ou URL https (téléchargée sur le poste au déploiement).</summary>
    public string? Source { get; set; }

    /// <summary>Copie tout le dossier contenant le fichier source (installateurs à plusieurs fichiers).</summary>
    public bool CopyWholeFolder { get; set; }

    /// <summary>
    /// Arguments (silencieux) ; pour Msi, ajoutés après <c>/qn /norestart</c> (propriétés MSI) ; pour Winget et Chocolatey,
    /// ajoutés tels quels à la fin de la ligne de commande du gestionnaire de paquets.
    /// </summary>
    public string? Arguments { get; set; }

    /// <summary>Identifiant winget/Chocolatey.</summary>
    public string? PackageId { get; set; }

    /// <summary>Version exacte du paquet winget/Chocolatey ; null = dernière version.</summary>
    public string? Version { get; set; }

    public PostSetupPhase Phase { get; set; } = PostSetupPhase.SetupComplete;

    /// <summary>Codes de sortie considérés comme un succès ; 3010 et 1641 demandent en plus un redémarrage.</summary>
    public List<int> SuccessExitCodes { get; set; } = new() { 0, 3010, 1641 };

    /// <summary>Délai maximal d'exécution en minutes ; 0 ou moins = illimité.</summary>
    public int TimeoutMinutes { get; set; } = 30;

    /// <summary>Un échec n'interrompt pas la suite de la post-installation (sinon les étapes suivantes sont ignorées).</summary>
    public bool ContinueOnError { get; set; } = true;

    public bool Enabled { get; set; } = true;

    /// <summary>Ordre d'exécution (croissant) ; à égalité, l'ordre de la liste.</summary>
    public int Order { get; set; }

    /// <summary>Entrée du catalogue de logiciels d'origine, le cas échéant.</summary>
    public string? CatalogId { get; set; }

    /// <summary>
    /// Empreinte SHA-256 attendue du fichier source (64 caractères hexadécimaux), vérifiée sur le poste avant l'exécution
    /// (fichier copié ou téléchargé) ; null = aucune vérification.
    /// </summary>
    public string? Sha256 { get; set; }
}

/// <summary>Langage d'un script personnalisé.</summary>
public enum ScriptKind
{
    PowerShell,
    Cmd,
}

/// <summary>Script personnalisé exécuté après l'installation.</summary>
public sealed class ScriptItem
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Fichier source (copié dans l'image). Ignoré si <see cref="Content"/> est renseigné.</summary>
    public string? Path { get; set; }

    /// <summary>Contenu en ligne du script.</summary>
    public string? Content { get; set; }

    public ScriptKind Kind { get; set; } = ScriptKind.PowerShell;

    public PostSetupPhase Phase { get; set; } = PostSetupPhase.SetupComplete;

    /// <summary>Arguments ajoutés après le chemin du script.</summary>
    public string? Arguments { get; set; }

    /// <summary>Ordre d'exécution (croissant) ; à égalité, l'ordre de la liste.</summary>
    public int Order { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>Un échec (code de sortie non nul) n'interrompt pas la suite de la post-installation.</summary>
    public bool ContinueOnError { get; set; } = true;

    /// <summary>Délai maximal d'exécution en minutes ; 0 ou moins = illimité.</summary>
    public int TimeoutMinutes { get; set; } = 60;

    /// <summary>
    /// Le script contient un secret : écrit avec <c>Sensitive = true</c>, arguments et sortie masqués dans les journaux,
    /// et supprimé du poste juste après son exécution (sauf phase <see cref="PostSetupPhase.EveryUserFirstLogon"/>).
    /// </summary>
    public bool ContainsSecret { get; set; }
}

/// <summary>Post-installation : logiciels, scripts, attente réseau, nettoyage et redémarrage sur le poste déployé.</summary>
public sealed class PostSetupOptions
{
    public List<SoftwareItem> Software { get; set; } = new();

    public List<ScriptItem> Scripts { get; set; } = new();

    /// <summary>Attend une connexion réseau avant les étapes qui en ont besoin (winget, téléchargements, jonction).</summary>
    public bool WaitForNetwork { get; set; } = true;

    public int NetworkTimeoutSeconds { get; set; } = 300;

    /// <summary>Supprime les copies du fichier de réponses (qui peuvent contenir des secrets) à la fin.</summary>
    public bool CleanupAnswerFiles { get; set; } = true;

    /// <summary>Supprime les installateurs copiés dans l'image une fois l'installation terminée.</summary>
    public bool DeletePayloadWhenDone { get; set; } = true;

    /// <summary>Redémarre à la fin de SetupComplete (forcé si une jonction au domaine l'exige).</summary>
    public bool RebootWhenDone { get; set; }

    /// <summary>Journaux sur le poste déployé.</summary>
    public string LogDirectory { get; set; } = @"C:\Windows\Logs\NTLike";

    /// <summary>
    /// Installe les paquets winget en SYSTEM avec le module PowerShell <c>Microsoft.WinGet.Client</c> (méthode prise en charge
    /// par Microsoft en SYSTEM ; nécessite PSGallery) avant de se rabattre sur <c>winget.exe</c>.
    /// </summary>
    public bool WingetUseClientModule { get; set; }

    /// <summary>Script d'installation de Chocolatey téléchargé si choco.exe est absent du poste (https uniquement).</summary>
    public string ChocolateyBootstrapUrl { get; set; } = "https://community.chocolatey.org/install.ps1";
}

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

public enum SoftwareKind
{
    /// <summary>Paquet Windows Installer (msiexec /i ... /qn).</summary>
    Msi,

    /// <summary>Programme d'installation .exe avec arguments silencieux.</summary>
    Exe,

    /// <summary>Paquet MSIX/Appx installé pour la machine.</summary>
    Msix,

    /// <summary>Paquet winget (nécessite le réseau et App Installer).</summary>
    Winget,

    /// <summary>Paquet Chocolatey (nécessite le réseau).</summary>
    Chocolatey,

    /// <summary>Script PowerShell.</summary>
    PowerShell,

    /// <summary>Ligne de commande arbitraire (cmd.exe).</summary>
    Command,
}

/// <summary>Logiciel à installer après le déploiement.</summary>
public sealed class SoftwareItem
{
    public string Name { get; set; } = string.Empty;

    public SoftwareKind Kind { get; set; } = SoftwareKind.Exe;

    /// <summary>Fichier local (copié dans l'image) ou URL https (téléchargée sur le poste au déploiement).</summary>
    public string? Source { get; set; }

    /// <summary>Copie tout le dossier contenant le fichier source (installateurs à plusieurs fichiers).</summary>
    public bool CopyWholeFolder { get; set; }

    /// <summary>Arguments (silencieux) ; pour Msi, ajoutés après <c>/qn /norestart</c>.</summary>
    public string? Arguments { get; set; }

    /// <summary>Identifiant winget/Chocolatey.</summary>
    public string? PackageId { get; set; }

    public string? Version { get; set; }

    public PostSetupPhase Phase { get; set; } = PostSetupPhase.SetupComplete;

    public List<int> SuccessExitCodes { get; set; } = new() { 0, 3010, 1641 };

    public int TimeoutMinutes { get; set; } = 30;

    public bool ContinueOnError { get; set; } = true;

    public bool Enabled { get; set; } = true;

    public int Order { get; set; }

    /// <summary>Entrée du catalogue de logiciels d'origine, le cas échéant.</summary>
    public string? CatalogId { get; set; }
}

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

    public string? Arguments { get; set; }

    public int Order { get; set; }

    public bool Enabled { get; set; } = true;

    public bool ContinueOnError { get; set; } = true;
}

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
}

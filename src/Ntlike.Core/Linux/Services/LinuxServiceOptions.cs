namespace Ntlike.Core.Linux.Services;

/// <summary>Unités systemd (<c>linux.services</c>).</summary>
public sealed class LinuxServiceOptions
{
    /// <summary>Unités démarrées avec le système ; <c>*</c> accepté, <c>user/NOM</c> pour une unité des sessions.</summary>
    public List<string> Enable { get; set; } = new();

    /// <summary>Unités qui ne démarrent plus seules.</summary>
    public List<string> Disable { get; set; } = new();

    /// <summary>Unités impossibles à démarrer.</summary>
    public List<string> Mask { get; set; } = new();

    /// <summary>Unités de nouveau autorisées.</summary>
    public List<string> Unmask { get; set; } = new();

    /// <summary>Unités ajoutées.</summary>
    public List<LinuxUnitFile> Add { get; set; } = new();

    /// <summary>Compléments d'unités existantes (<c>override.conf</c>).</summary>
    public List<LinuxUnitFile> Override { get; set; } = new();

    /// <summary>Tâches planifiées.</summary>
    public List<LinuxTask> Tasks { get; set; } = new();

    /// <summary>Démarrage du système : <c>graphical.target</c> ou <c>multi-user.target</c> ; null = inchangé.</summary>
    public string? DefaultTarget { get; set; }
}

/// <summary>Unité ou complément d'unité.</summary>
public sealed class LinuxUnitFile
{
    /// <summary>Nom de l'unité (<c>sauvegarde.service</c>).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Contenu du fichier.</summary>
    public string Content { get; set; } = string.Empty;

    /// <summary>Démarre avec le système ; sans effet pour un complément.</summary>
    public bool Enabled { get; set; } = true;
}

/// <summary>Tâche planifiée : une minuterie systemd et son service.</summary>
public sealed class LinuxTask
{
    /// <summary>Nom (<c>sauvegarde</c>).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Moment : <c>daily</c>, <c>Mon *-*-* 03:00</c> (systemd), <c>0 3 * * 1</c> (cron) ou <c>@reboot</c>.</summary>
    public string Schedule { get; set; } = string.Empty;

    /// <summary>Commande, ou script de plusieurs lignes.</summary>
    public string Command { get; set; } = string.Empty;

    /// <summary>Compte qui l'exécute.</summary>
    public string User { get; set; } = "root";

    /// <summary>Une exécution manquée, poste éteint, a lieu au démarrage suivant.</summary>
    public bool Persistent { get; set; } = true;

    public bool Enabled { get; set; } = true;
}

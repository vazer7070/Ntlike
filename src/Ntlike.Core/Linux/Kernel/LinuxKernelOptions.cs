namespace Ntlike.Core.Linux.Kernel;

/// <summary>Noyaux, modules, pilotes et microprogrammes (<c>linux.kernel</c>).</summary>
public sealed class LinuxKernelOptions
{
    /// <summary>Paquets de noyaux à ajouter (<c>linux-generic-hwe-24.04</c>).</summary>
    public List<string> Install { get; set; } = new();

    /// <summary>Noyaux à retirer : version ou motif.</summary>
    public List<string> Remove { get; set; } = new();

    /// <summary>Paramètres du noyau du système installé.</summary>
    public List<string> Parameters { get; set; } = new();

    /// <summary>Paramètres retirés de ceux de la distribution (<c>splash</c>).</summary>
    public List<string> RemoveParameters { get; set; } = new();

    /// <summary>Modules chargés au démarrage.</summary>
    public List<string> LoadModules { get; set; } = new();

    /// <summary>Modules jamais chargés.</summary>
    public List<string> BlockModules { get; set; } = new();

    /// <summary>Options des modules.</summary>
    public List<LinuxModuleOption> ModuleOptions { get; set; } = new();

    /// <summary>Pilotes ajoutés : paquets, sources DKMS, modules compilés.</summary>
    public List<LinuxDriver> Drivers { get; set; } = new();

    /// <summary>Microprogrammes ajoutés : fichiers ou dossiers de l'ordinateur.</summary>
    public List<string> Firmware { get; set; } = new();

    /// <summary>Installe au premier démarrage les pilotes que la distribution recommande pour le matériel.</summary>
    public bool RecommendedDrivers { get; set; }
}

/// <summary>Options d'un module du noyau.</summary>
public sealed class LinuxModuleOption
{
    public string Module { get; set; } = string.Empty;

    /// <summary>Options, séparées par des espaces (<c>power_save=0</c>).</summary>
    public string Options { get; set; } = string.Empty;
}

/// <summary>Pilote ajouté.</summary>
public sealed class LinuxDriver
{
    /// <summary>Fichier ou dossier de l'ordinateur : <c>.deb</c>, <c>.rpm</c>, <c>.ko</c>, archive ou dossier de sources DKMS.</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>Charge le module dès l'initramfs (contrôleur de disque, réseau d'un démarrage PXE).</summary>
    public bool InInitramfs { get; set; }
}

using Ntlike.Core.Security;

namespace Ntlike.Core.Linux.Kernel;

/// <summary>Noyaux, modules, pilotes et microprogrammes (<c>linux.kernel</c>).</summary>
public sealed class LinuxKernelOptions
{
    /// <summary>Noyaux à ajouter : paquets des dépôts (<c>linux-generic-hwe-24.04</c>) ou fichiers de l'ordinateur (<c>.deb</c>, <c>.rpm</c>…).</summary>
    public List<string> Install { get; set; } = new();

    /// <summary>Noyaux à retirer : version, paquet ou motif (<c>*-generic</c>). Ceux que <see cref="Install"/> ajoute restent.</summary>
    public List<string> Remove { get; set; } = new();

    /// <summary>Ajoute les en-têtes de chaque noyau, pour construire des modules sur le poste.</summary>
    public bool Headers { get; set; }

    /// <summary>Paramètres du noyau du système installé ; « clé=valeur » remplace la même clé.</summary>
    public List<string> Parameters { get; set; } = new();

    /// <summary>Paramètres retirés de ceux de la distribution (<c>splash</c>) ; <c>*</c> accepté.</summary>
    public List<string> RemoveParameters { get; set; } = new();

    /// <summary>Modules chargés au démarrage.</summary>
    public List<string> LoadModules { get; set; } = new();

    /// <summary>Modules jamais chargés.</summary>
    public List<string> BlockModules { get; set; } = new();

    /// <summary>Options des modules.</summary>
    public List<LinuxModuleOption> ModuleOptions { get; set; } = new();

    /// <summary>Pilotes ajoutés : paquets, sources DKMS, modules compilés.</summary>
    public List<LinuxDriver> Drivers { get; set; } = new();

    /// <summary>Modules chargés dès l'initramfs.</summary>
    public List<string> InitramfsModules { get; set; } = new();

    /// <summary>Microprogrammes ajoutés : fichiers de l'ordinateur, ou dossiers dont le contenu rejoint <c>/usr/lib/firmware</c>.</summary>
    public List<string> Firmware { get; set; } = new();

    /// <summary>Installe au premier démarrage les pilotes que la distribution recommande pour le matériel.</summary>
    public bool RecommendedDrivers { get; set; }

    /// <summary>Signature des modules ajoutés, pour Secure Boot.</summary>
    public LinuxModuleSigning Signing { get; set; } = new();
}

/// <summary>Clé qui signe les modules ajoutés (<c>openssl req -new -x509 …</c>) et son inscription sur les postes.</summary>
public sealed class LinuxModuleSigning
{
    /// <summary>Clé privée au format PEM : fichier de l'ordinateur. Elle ne reste ni dans l'image ni sur le support.</summary>
    public string? KeyFile { get; set; }

    /// <summary>Certificat de cette clé, DER ou PEM : fichier de l'ordinateur.</summary>
    public string? CertificateFile { get; set; }

    /// <summary>
    /// Mot de passe à saisir sur le poste, au redémarrage qui suit le premier démarrage, pour y inscrire le certificat ; null = certificat
    /// non inscrit.
    /// </summary>
    public SecretValue? EnrollmentPassword { get; set; }
}

/// <summary>Options d'un module du noyau.</summary>
public sealed class LinuxModuleOption
{
    public string Module { get; set; } = string.Empty;

    /// <summary>Options, séparées par des espaces (<c>power_save=0</c>).</summary>
    public string Options { get; set; } = string.Empty;
}

/// <summary>Pilote ajouté : un fichier de l'ordinateur ou un paquet des dépôts.</summary>
public sealed class LinuxDriver
{
    /// <summary>Fichier ou dossier de l'ordinateur : <c>.deb</c>, <c>.rpm</c>, <c>.ko</c>, archive ou dossier de sources DKMS.</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>Paquet des dépôts (<c>nvidia-driver-580</c>) ; ignoré si <see cref="Path"/> est renseigné.</summary>
    public string? Package { get; set; }

    /// <summary>Charge le module dès l'initramfs (contrôleur de disque, réseau d'un démarrage PXE).</summary>
    public bool InInitramfs { get; set; }
}

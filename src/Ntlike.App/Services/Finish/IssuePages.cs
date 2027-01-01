using Ntlike.App.Services.Linux;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.Finish;

/// <summary>Page de l'interface : nom de type (navigation) et titre affiché dans la barre latérale.</summary>
public sealed record IssuePage(string PageTypeName, string Title);

/// <summary>
/// Page où se corrige un problème de validation ou de planification : d'après la propriété du preset
/// (<see cref="ValidationIssue.Path"/>), sinon d'après le domaine du code (<c>NTL-UPD-…</c> : mises à jour).
/// </summary>
public static class IssuePages
{
    public static readonly IssuePage Home = new("HomeViewModel", "Accueil");
    public static readonly IssuePage Source = new("SourceViewModel", "Source");
    public static readonly IssuePage Installed = new("InstalledViewModel", "Windows installé");
    public static readonly IssuePage Workspace = new("WorkspaceViewModel", "Espace de travail");
    public static readonly IssuePage Components = new("ComponentsViewModel", "Composants");
    public static readonly IssuePage Tasks = new("TasksViewModel", "Tâches planifiées");
    public static readonly IssuePage Files = new("FilesViewModel", "Fichiers");
    public static readonly IssuePage Updates = new("UpdatesViewModel", "Mises à jour");
    public static readonly IssuePage Drivers = new("DriversViewModel", "Pilotes");
    public static readonly IssuePage Features = new("FeaturesViewModel", "Fonctionnalités");
    public static readonly IssuePage Languages = new("LanguagesViewModel", "Langues");
    public static readonly IssuePage Additions = new("AdditionsViewModel", "Ajouts");
    public static readonly IssuePage Software = new("SoftwareViewModel", "Logiciels");
    public static readonly IssuePage Tweaks = new("TweaksViewModel", "Réglages");
    public static readonly IssuePage Services = new("ServicesViewModel", "Services");
    public static readonly IssuePage Registry = new("RegistryViewModel", "Registre");
    public static readonly IssuePage Settings = new("SettingsViewModel", "Paramètres système");
    public static readonly IssuePage Desktop = new("DesktopViewModel", "Bureau");
    public static readonly IssuePage Network = new("NetworkViewModel", "Réseau et sécurité");
    public static readonly IssuePage Unattend = new("UnattendViewModel", "Fichier de réponses");
    public static readonly IssuePage Domain = new("DomainViewModel", "Domaine");
    public static readonly IssuePage PostSetup = new("PostSetupViewModel", "Post-installation");
    public static readonly IssuePage Commands = new("CommandsViewModel", "Commandes");
    public static readonly IssuePage Fog = new("FogViewModel", "FOG");
    public static readonly IssuePage Pxe = new("PxeViewModel", "PXE");
    public static readonly IssuePage Wds = new("WdsViewModel", "WDS");
    public static readonly IssuePage NetworkKit = new("NetworkKitViewModel", "Kit réseau");
    public static readonly IssuePage BootImage = new("BootImageViewModel", "Images de démarrage");
    public static readonly IssuePage Media = new("MediaViewModel", "Support");
    public static readonly IssuePage Output = new("OutputViewModel", "Sortie");
    public static readonly IssuePage SecureBoot = new("SecureBootViewModel", "Secure Boot");
    public static readonly IssuePage Apply = new("ApplyViewModel", "Appliquer");
    public static readonly IssuePage Trial = new("TrialViewModel", "Essai");

    /// <summary>Propriétés du preset, de la plus précise à la plus générale : la première qui correspond l'emporte.</summary>
    private static readonly (string Path, IssuePage Page)[] ByPath =
    [
        ("components.removePaths", Files),
        ("components.removeTasks", Tasks),
        ("components.disableTasks", Tasks),
        ("components.enableTasks", Tasks),
        ("components.disableFeatures", Features),
        ("components.removeFeaturePayload", Features),
        ("components", Components),
        ("features.addAppx", Additions),
        ("features.addCapabilities", Additions),
        ("features.capabilitySource", Additions),
        ("features", Features),
        ("languages", Languages),
        ("updates", Updates),
        ("drivers", Drivers),
        ("registry.tweaks", Tweaks),
        ("registry", Registry),
        ("services", Services),
        ("settings.appearance", Desktop),
        ("settings.files", Files),
        ("settings.oemFolder", Files),
        ("settings", Settings),
        ("additions.shortcuts", Desktop),
        ("additions.fonts", Desktop),
        ("additions.services", Services),
        ("additions.tasks", Tasks),
        ("additions.power", Settings),
        ("additions", Network),
        ("commands", Commands),
        ("media", Media),
        ("unattend", Unattend),
        ("domain", Domain),
        ("postSetup.software", Software),
        ("postSetup", PostSetup),
        ("secureBoot", SecureBoot),
        ("bootImage", BootImage),
        ("output", Output),
        ("build", Apply),
        ("trial", Trial),
        ("deployment.fog", Fog),
        ("deployment.wds", Wds),
        ("deployment.network", NetworkKit),
        ("deployment.pxe", Pxe),
        ("deployment.upgrade", Installed),
    ];

    /// <summary>Domaines des codes, pour les problèmes sans propriété.</summary>
    private static readonly Dictionary<string, IssuePage> ByDomain = new(StringComparer.OrdinalIgnoreCase)
    {
        ["PRESET"] = Home,
        ["IMP"] = Home,
        ["MEDIA"] = Source,
        ["DISM"] = Source,
        ["IMG"] = Source,
        ["COMP"] = Components,
        ["ADD"] = Network,
        ["CMD"] = Commands,
        ["VHD"] = Output,
        ["PXE"] = Pxe,
        ["LANG"] = Languages,
        ["UPD"] = Updates,
        ["DRV"] = Drivers,
        ["REG"] = Registry,
        ["SVC"] = Services,
        ["FILE"] = Settings,
        ["UNATT"] = Unattend,
        ["DOM"] = Domain,
        ["POST"] = PostSetup,
        ["RAP"] = PostSetup,
        ["ISO"] = Output,
        ["FOG"] = Fog,
        ["WDS"] = Wds,
        ["NET"] = NetworkKit,
        ["HOST"] = Installed,
        ["SB"] = SecureBoot,
        ["VM"] = Trial,
    };

    /// <summary>Codes dont le domaine est partagé entre plusieurs pages et qui n'indiquent pas toujours de propriété.</summary>
    private static readonly Dictionary<string, IssuePage> ByCode = new(StringComparer.OrdinalIgnoreCase)
    {
        // Image déjà montée, finalisation ignorée.
        ["NTL-DISM-007"] = Workspace,

        // Renumérotation, format et emplacement de l'image finale.
        ["NTL-DISM-029"] = Output,
        ["NTL-DISM-030"] = Output,
        ["NTL-DISM-031"] = Output,
        ["NTL-DISM-033"] = Output,
    };

    /// <summary>Page où corriger le problème, ou null s'il ne se corrige pas dans une page.</summary>
    public static IssuePage? Find(ValidationIssue issue)
    {
        ArgumentNullException.ThrowIfNull(issue);
        return FromPath(issue.Path) ?? FromCode(issue.Code);
    }

    /// <summary>Page qui édite une propriété du preset (<c>drivers.sources[0].path</c>, casse ignorée), ou null.</summary>
    public static IssuePage? FromPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        foreach (var (prefix, page) in ByPath)
        {
            if (IsUnder(path, prefix))
            {
                return page;
            }
        }

        return LinuxPages.FromPath(path);
    }

    /// <summary>Page du domaine d'un code (<c>NTL-DRV-101</c>), ou null.</summary>
    public static IssuePage? FromCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        if (ByCode.TryGetValue(code, out var exact))
        {
            return exact;
        }

        var parts = code.Split('-');
        return parts.Length < 3 ? null : ByDomain.GetValueOrDefault(parts[1]) ?? LinuxPages.FromDomain(parts[1]);
    }

    /// <summary>Vrai si <paramref name="path"/> est la propriété <paramref name="prefix"/> ou l'une de ses parties.</summary>
    internal static bool IsUnder(string path, string prefix) =>
        path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
        && (path.Length == prefix.Length || path[prefix.Length] is '.' or '[');
}

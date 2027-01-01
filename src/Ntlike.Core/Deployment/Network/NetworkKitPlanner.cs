using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Dism;
using Ntlike.Core.Drivers;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Files;
using Ntlike.Core.Imaging;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.SecureBoot;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Deployment.Network;

/// <summary>Étapes du kit réseau produites à la fin du plan, et étape de publication à placer après les autres artefacts.</summary>
/// <param name="Steps">Fichiers du partage, image WinPE du kit et instructions.</param>
/// <param name="Publish">Copie de l'arborescence du partage vers <see cref="NetworkDeployOptions.SharePath"/>, ou null.</param>
internal sealed record NetworkKitArtifacts(IReadOnlyList<PlanStep> Steps, PlanStep? Publish);

/// <summary>
/// Kit de déploiement réseau : WinPE (ADK ou boot.wim du support) dont startnet.cmd se connecte au partage et lance
/// <c>Scripts\deploy.cmd</c>, qui partitionne le disque, applique l'image, ajoute les pilotes du modèle, place le fichier
/// de réponses et écrit les fichiers de démarrage. Le boot.wim du support Windows n'est jamais modifié par le kit.
/// </summary>
internal static partial class NetworkKitPlanner
{
    /// <summary>Langue des paquets de l'ADK (WinPE de base en-us).</summary>
    public const string AdkLanguage = "en-us";

    /// <summary>Nom de l'image WinPE du kit dans le WIM.</summary>
    public const string KitImageName = "NTLike WinPE";

    /// <summary>Dépendances des composants facultatifs WinPE (référence des composants facultatifs de l'ADK).</summary>
    private static readonly Dictionary<string, string[]> ComponentDependencies = new(StringComparer.OrdinalIgnoreCase)
    {
        ["WinPE-NetFx"] = ["WinPE-WMI"],
        ["WinPE-PowerShell"] = ["WinPE-WMI", "WinPE-NetFx", "WinPE-Scripting"],
        ["WinPE-DismCmdlets"] = ["WinPE-WMI", "WinPE-NetFx", "WinPE-Scripting", "WinPE-PowerShell"],
        ["WinPE-SecureBootCmdlets"] = ["WinPE-WMI", "WinPE-NetFx", "WinPE-Scripting", "WinPE-PowerShell"],
        ["WinPE-StorageWMI"] = ["WinPE-WMI", "WinPE-NetFx", "WinPE-Scripting", "WinPE-PowerShell"],
        ["WinPE-HTA"] = ["WinPE-Scripting"],
        ["WinPE-SecureStartup"] = ["WinPE-WMI"],
        ["WinPE-PlatformId"] = ["WinPE-WMI", "WinPE-SecureStartup"],
    };

    /// <summary>Ordre d'installation des composants connus (dépendances d'abord).</summary>
    private static readonly string[] ComponentOrder =
    [
        "WinPE-WMI", "WinPE-SecureStartup", "WinPE-PlatformId", "WinPE-NetFx", "WinPE-Scripting", "WinPE-HTA",
        "WinPE-PowerShell", "WinPE-StorageWMI", "WinPE-DismCmdlets", "WinPE-SecureBootCmdlets",
    ];

    /// <summary>Description du kit (sans problème consigné) : origine effective de l'image WinPE et emplacements.</summary>
    public static NetworkKitInfo Describe(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var network = context.Preset.Deployment.Network;
        var architecture = DeploymentSupport.Architecture(context);
        var adk = AdkAvailable(context, architecture);
        var media = context.MediaRoot is not null;
        var source = !network.Enabled
            ? KitBuildSource.None
            : network.KitImageSource switch
            {
                NetworkKitImageSource.Adk => adk ? KitBuildSource.Adk : KitBuildSource.None,
                NetworkKitImageSource.MediaBootImage => media ? KitBuildSource.MediaBootImage : KitBuildSource.None,
                NetworkKitImageSource.None => KitBuildSource.None,
                _ => adk ? KitBuildSource.Adk : media ? KitBuildSource.MediaBootImage : KitBuildSource.None,
            };

        return new NetworkKitInfo(
            network.Enabled,
            source,
            DeploymentLayout.NetworkKitMediaDirectory(context.Layout),
            DeploymentLayout.NetworkKitBootImage(context.Layout),
            architecture);
    }

    /// <summary>Fichiers du partage, WinPE du kit et instructions (aucune étape si le kit n'est pas demandé).</summary>
    public static NetworkKitArtifacts CreateArtifacts(PlanContext context, NetworkKitInfo kit)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(kit);
        if (!kit.Enabled)
        {
            return new NetworkKitArtifacts([], null);
        }

        var settings = Settings(context);
        if (settings is null)
        {
            return new NetworkKitArtifacts([], null);
        }

        ReportKitSource(context, kit);
        var components = Components(context, kit, settings);
        var steps = new List<PlanStep>();
        if (ShareStep(context, settings) is { } share)
        {
            steps.Add(share);
        }

        if (StageImageStep(context, settings) is { } stage)
        {
            steps.Add(stage);
        }

        var winpe = DeploymentLayout.NetworkKitWinPEFilesDirectory(context.Layout);
        steps.Add(new PlanStep
        {
            Id = context.StepId("net-winpe-files"),
            Title = "Kit réseau : fichiers à intégrer au WinPE (startnet.cmd)",
            Phase = PlanPhase.Artifacts,
            Actions =
            [
                new CreateDirectoryAction(winpe) { Description = "Dossier des fichiers du WinPE du kit" },
                StartnetAction(WinPath.Combine(winpe, DeploymentLayout.StartnetFileName), settings),
            ],
        });

        if (kit.BuildsBootImage)
        {
            steps.AddRange(BuildKit(context, kit, settings, components));
        }

        steps.Add(new PlanStep
        {
            Id = context.StepId("net-readme"),
            Title = "Kit réseau : mode d'emploi",
            Phase = PlanPhase.Artifacts,
            Actions =
            [
                new WriteTextFileAction(
                    WinPath.Combine(DeploymentLayout.NetworkKitDirectory(context.Layout), DeploymentLayout.ReadmeFileName),
                    Readme(context, kit, settings, components))
                {
                    Encoding = TextFileEncoding.Utf8Bom,
                    Description = "Mode d'emploi du kit de déploiement réseau",
                },
            ],
        });

        return new NetworkKitArtifacts(steps, PublishStep(context, HoldsSecrets(steps, DeploymentLayout.NetworkKitShareDirectory(context.Layout))));
    }

    /// <summary>
    /// Image WinPE du kit montée (<see cref="ImageTargetKind.Kit"/>) : écrit <c>Windows\System32\startnet.cmd</c>.
    /// Sans effet pour les autres cibles (le boot.wim du support n'est pas modifié par le kit).
    /// </summary>
    public static IEnumerable<PlanStep> ApplyToKit(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Target is not { Kind: ImageTargetKind.Kit } || !context.Preset.Deployment.Network.Enabled)
        {
            return [];
        }

        var settings = Settings(context);
        return settings is null ? [] : [StartnetInImage(context, settings)];
    }

    // ----- Validation -----

    /// <summary>Paramètres validés du kit ; null si une erreur bloque la génération (problèmes consignés).</summary>
    internal static KitSettings? Settings(PlanContext context)
    {
        var network = context.Preset.Deployment.Network;
        var failed = false;
        void Error(string code, string message, string path, string? detail = null)
        {
            failed = true;
            context.Report(IssueSeverity.Error, code, message, path, detail);
        }

        void Warning(string code, string message, string path, string? detail = null) => context.Report(IssueSeverity.Warning, code, message, path, detail);
        void Info(string code, string message, string path) => context.Report(IssueSeverity.Info, code, message, path);

        var share = (network.SharePath ?? string.Empty).Trim().TrimEnd('\\');
        if (!IsSharePath(share))
        {
            Error("NTL-NET-001", $"Partage du kit réseau non valide : « {network.SharePath} ».", "Deployment.Network.SharePath", "\\\\serveur\\partage : lettres sans accent, chiffres, espaces et . - _ $.");
        }

        var user = string.IsNullOrWhiteSpace(network.ShareUser) ? null : network.ShareUser.Trim();
        if (user is not null && !AccountName().IsMatch(user))
        {
            Error("NTL-NET-006", $"Compte du partage non valide : « {user} ».", "Deployment.Network.ShareUser", "Lettres sans accent, chiffres, espaces et . - _ @ \\.");
        }
        else if (user is null)
        {
            Warning("NTL-NET-005", "Le kit demandera le compte et le mot de passe du partage à chaque démarrage.", "Deployment.Network.ShareUser");
        }

        string? password = null;
        if (network.EmbedSharePassword)
        {
            if (user is null || !DeploymentSupport.HasSecret(network.SharePassword))
            {
                Warning(
                    "NTL-NET-003",
                    "Rien n'est intégré au kit sans compte et mot de passe : ils seront demandés.",
                    user is null ? "Deployment.Network.ShareUser" : "Deployment.Network.SharePassword");
            }
            else if (DeploymentSupport.TryResolveSecret(context, network.SharePassword, "Mot de passe du partage du kit réseau", "Deployment.Network.SharePassword", out var resolved))
            {
                if (string.IsNullOrEmpty(resolved))
                {
                    Warning("NTL-NET-003", "Le mot de passe du partage est vide : il sera demandé.", "Deployment.Network.SharePassword");
                }
                else if (!resolved.All(c => c is >= ' ' and <= '~'))
                {
                    Error("NTL-NET-006", "Le mot de passe du partage contient un caractère que startnet.cmd ne peut pas porter.", "Deployment.Network.SharePassword", "Caractères ASCII imprimables.");
                }
                else
                {
                    password = resolved;
                    Warning("NTL-NET-004", "Le mot de passe du partage est lisible par quiconque obtient le WinPE du kit.", "Deployment.Network.EmbedSharePassword", "Compte dédié, en lecture seule sur ce seul partage.");
                }
            }
            else
            {
                failed = true;
            }
        }
        else if (DeploymentSupport.HasSecret(network.SharePassword))
        {
            Info("NTL-NET-023", "Le mot de passe du partage n'est pas intégré au kit : il sera demandé.", "Deployment.Network.SharePassword");
        }

        if (network.DiskLayout == DiskLayoutKind.None)
        {
            Error("NTL-NET-002", "Le kit réseau a besoin d'une disposition de disque.", "Deployment.Network.DiskLayout", "UefiGpt, UefiGptWithRecovery, BiosMbr ou BiosMbrWithRecovery ; AutoDetectFirmware l'adapte au poste.");
        }

        var architecture = DeploymentSupport.Architecture(context);
        var biosLayout = network.DiskLayout is DiskLayoutKind.BiosMbr or DiskLayoutKind.BiosMbrWithRecovery;
        if (architecture == ImageArchitecture.Arm64 && biosLayout)
        {
            Error("NTL-NET-019", $"Un poste ARM64 ne démarre qu'en UEFI : disposition {network.DiskLayout} impossible.", "Deployment.Network.DiskLayout");
        }

        if (network.DiskId < 0)
        {
            Error("NTL-NET-007", "Numéro du disque : 0 ou plus attendu.", "Deployment.Network.DiskId");
        }

        if (network.ImageIndex < 1)
        {
            Error("NTL-NET-007", "Index d'image : 1 ou plus attendu.", "Deployment.Network.ImageIndex");
        }
        else
        {
            DeploymentSupport.CheckProducedIndex(context, ImagePlanner.DescribeFinalInstallImage(context), network.ImageIndex, "NTL-NET-021", "Deployment.Network.ImageIndex");
        }

        var unattend = context.Preset.Unattend;
        var efi = unattend.EfiPartitionSizeMb;
        var recovery = unattend.RecoveryPartitionSizeMb;
        var system = unattend.SystemPartitionSizeMb;
        if (EfiPartitionSizeProblem(network, efi) is { } efiProblem)
        {
            Error("NTL-NET-017", efiProblem, "Unattend.EfiPartitionSizeMb");
        }

        if (SystemPartitionSizeProblem(network, system) is { } systemProblem)
        {
            Error("NTL-NET-017", systemProblem, "Unattend.SystemPartitionSizeMb");
        }

        if (RecoveryPartitionSizeProblem(network, recovery) is { } recoveryProblem)
        {
            Error("NTL-NET-017", recoveryProblem, "Unattend.RecoveryPartitionSizeMb");
        }

        var imagePath = ImagePath(context, network, (c, m, p) => Warning(c, m, p));
        var timeout = network.NetworkTimeoutSeconds;
        if (timeout is < 10 or > 3600)
        {
            timeout = Math.Clamp(timeout, 10, 3600);
            Warning("NTL-NET-018", $"Délai du réseau ramené à {timeout} s.", "Deployment.Network.NetworkTimeoutSeconds", "10 à 3600 secondes.");
        }

        var keyboard = KeyboardLayout(context, network, (c, m, p) => Error(c, m, p));

        if (unattend.EmbedInImage && (unattend.Enabled || !string.IsNullOrWhiteSpace(unattend.CustomAnswerFile)))
        {
            Info("NTL-NET-013", "Fichier de réponses déjà intégré à l'image : le partage n'en contient pas.", "Unattend.EmbedInImage");
        }

        if (failed || imagePath is null)
        {
            return null;
        }

        var layout = network.DiskLayout;
        return new KitSettings(
            share,
            user,
            password,
            keyboard,
            timeout,
            network.DiskId,
            layout,
            network.AutoDetectFirmware,
            IncludeBiosLayout: biosLayout || (network.AutoDetectFirmware && architecture != ImageArchitecture.Arm64),
            network.ConfirmBeforeWipe,
            network.DriversByModel,
            network.AutoReboot,
            imagePath,
            network.ImageIndex,
            network.UseBootEx,
            efi,
            recovery,
            system)
        {
            Menu = Menu(context, network),
            Disk = network.TargetDisk,
            CollectHardware = network.CollectHardware,
            ForceBootEx = network.ForceBootEx,
            RequiredGb = network.StageImage
                ? TargetDiskScript.RequiredGb(DeploymentSupport.DeployedEdition(context, network.ImageIndex)?.SizeBytes, efi, HasRecovery(network) ? recovery : 0)
                : 0,
        };
    }

    /// <summary>Éditions traitées de l'image du partage, celle du preset d'abord ; une seule sans confirmation au démarrage.</summary>
    private static IReadOnlyList<(string Title, int Index)> Menu(PlanContext context, NetworkDeployOptions network)
    {
        var editions = network.StageImage ? ImagePlanner.DescribeFinalInstallImage(context).Editions : [];
        var processed = DeploymentSupport.ProcessedIndexes(context);
        return editions
            .Where(e => e.FinalIndex == network.ImageIndex || (network.ConfirmBeforeWipe && processed.Contains(e.SourceIndex)))
            .OrderBy(e => e.FinalIndex == network.ImageIndex ? 0 : 1)
            .ThenBy(e => e.FinalIndex)
            .Select(e => (e.Name ?? $"Windows {ScriptText.Int(e.FinalIndex)}", e.FinalIndex))
            .ToList();
    }

    /// <summary>Chemin UNC <c>\\serveur\partage[\dossier]</c> utilisable tel quel dans les scripts du kit (cmd.exe).</summary>
    internal static bool IsSharePath(string value) => UncPath().IsMatch(value.Trim().TrimEnd('\\'));

    /// <summary>Chemin relatif au partage, sans composant vide, « . » ni « .. ».</summary>
    internal static bool IsShareRelativePath(string value) =>
        SafeRelativePath().IsMatch(value) && !value.Split('\\').Any(p => p is "" or "." or "..");

    /// <summary>Nom de paquet d'un composant facultatif WinPE (<c>.cab</c> accepté) ; null s'il est invalide.</summary>
    internal static string? OptionalComponentName(string? value)
    {
        var name = value?.Trim() ?? string.Empty;
        if (name.EndsWith(".cab", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        return ComponentName().IsMatch(name) ? name : null;
    }

    /// <summary>Taille de la partition EFI impossible à formater ou à remplir ; null si elle convient ou n'est pas utilisée.</summary>
    internal static string? EfiPartitionSizeProblem(NetworkDeployOptions network, int size) =>
        (network.AutoDetectFirmware || network.DiskLayout is DiskLayoutKind.UefiGpt or DiskLayoutKind.UefiGptWithRecovery) && size < MinimumSystemPartitionMb
            ? $"Partition EFI de {ScriptText.Int(size)} Mo trop petite : {MinimumSystemPartitionMb} Mo au moins (260 sur un disque 4Kn)."
            : null;

    /// <summary>Taille de la partition système BIOS/MBR impossible à remplir ; null si elle convient ou n'est pas utilisée.</summary>
    internal static string? SystemPartitionSizeProblem(NetworkDeployOptions network, int size) =>
        (network.AutoDetectFirmware || network.DiskLayout is DiskLayoutKind.BiosMbr or DiskLayoutKind.BiosMbrWithRecovery) && size < MinimumSystemPartitionMb
            ? $"Partition système de {ScriptText.Int(size)} Mo trop petite : {MinimumSystemPartitionMb} Mo au moins."
            : null;

    /// <summary>Taille de la partition de récupération impossible ; null si elle convient ou n'est pas utilisée.</summary>
    internal static string? RecoveryPartitionSizeProblem(NetworkDeployOptions network, int size) =>
        HasRecovery(network) && size < MinimumNtfsMb ? $"Partition de récupération de {ScriptText.Int(size)} Mo : NTFS en demande {MinimumNtfsMb} au moins." : null;

    /// <summary>Partition de récupération où Winre.wim ne tiendra sans doute pas (Windows démarre, sans récupération).</summary>
    internal static bool RecoveryPartitionIsSmall(NetworkDeployOptions network, int size) => HasRecovery(network) && size is >= MinimumNtfsMb and < 500;

    private const int MinimumSystemPartitionMb = 100;
    private const int MinimumNtfsMb = 8;

    private static bool HasRecovery(NetworkDeployOptions network) => network.DiskLayout is DiskLayoutKind.UefiGptWithRecovery or DiskLayoutKind.BiosMbrWithRecovery;

    private static string? ImagePath(PlanContext context, NetworkDeployOptions network, Action<string, string, string> warning)
    {
        var relative = DeploymentLayout.ShareImageRelativePath(network);
        var extension = WinPath.GetExtension(relative).ToLowerInvariant();
        if (!IsShareRelativePath(relative) || extension is not (".wim" or ".esd" or ".swm"))
        {
            context.Report(IssueSeverity.Error, "NTL-NET-016", $"Fichier image du partage non valide : « {network.ImageFileName} ».", "Deployment.Network.ImageFileName", "Chemin relatif au partage, en .wim, .esd ou .swm : lettres sans accent, chiffres, espaces et . - _.");
            return null;
        }

        if (network.StageImage)
        {
            var produced = ImagePlanner.DescribeFinalInstallImage(context).Format switch
            {
                InstallImageFormat.Esd => ".esd",
                InstallImageFormat.Swm => ".swm",
                _ => ".wim",
            };
            if (produced != extension)
            {
                var adjusted = WinPath.ChangeExtension(relative, produced);
                warning("NTL-NET-020", $"L'image du partage est nommée {adjusted}, d'après son format.", "Deployment.Network.ImageFileName");
                return adjusted;
            }
        }

        return relative;
    }

    private static string? KeyboardLayout(PlanContext context, NetworkDeployOptions network, Action<string, string, string> error)
    {
        if (!string.IsNullOrWhiteSpace(network.KeyboardLayout))
        {
            var value = network.KeyboardLayout.Trim();
            if (!KeyboardLayoutId().IsMatch(value))
            {
                error("NTL-NET-012", $"Disposition de clavier non valide : « {value} » (ex. 040c:0000040c).", "Deployment.Network.KeyboardLayout");
                return null;
            }

            return value;
        }

        // Première disposition du fichier de réponses, si elle est au format attendu par wpeutil.
        var first = context.Preset.Unattend.InputLocale?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        return first is not null && KeyboardLayoutId().IsMatch(first) ? first : null;
    }

    private static void ReportKitSource(PlanContext context, NetworkKitInfo kit)
    {
        var network = context.Preset.Deployment.Network;
        switch (network.KitImageSource)
        {
            case NetworkKitImageSource.Adk when kit.Source == KitBuildSource.None:
                context.Report(IssueSeverity.Warning, "NTL-NET-014", $"WinPE de l'ADK ({AdkArchitectureLabel(kit)}) introuvable : l'image du kit n'est pas construite.", "Deployment.Network.KitImageSource", "Installez le module WinPE de l'ADK, ou suivez le mode d'emploi du dossier NetworkKit.");
                break;
            case NetworkKitImageSource.MediaBootImage when kit.Source == KitBuildSource.None:
                context.Report(IssueSeverity.Warning, "NTL-NET-015", "La source n'a pas de boot.wim : l'image du kit n'est pas construite.", "Deployment.Network.KitImageSource", "Partez d'un ISO ou d'un dossier de support, ou suivez le mode d'emploi du dossier NetworkKit.");
                break;
            case NetworkKitImageSource.None:
                context.Report(IssueSeverity.Info, NetworkKitIssueCodes.WinPENotBuilt, "Image WinPE du kit non construite, comme demandé : scripts seulement.", "Deployment.Network.KitImageSource");
                break;
            case NetworkKitImageSource.Auto when kit.Source == KitBuildSource.None:
                context.Report(IssueSeverity.Warning, NetworkKitIssueCodes.WinPENotBuilt, "Ni ADK ni support complet : l'image WinPE du kit n'est pas construite.", "Deployment.Network.KitImageSource", "Installez le module WinPE de l'ADK, ou suivez le mode d'emploi du dossier NetworkKit.");
                break;
        }

        if (kit.Source == KitBuildSource.MediaBootImage)
        {
            context.Report(IssueSeverity.Info, "NTL-NET-024", "Kit construit à partir du boot.wim du support.", "Deployment.Network.KitImageSource", "Pour WDS, préférez le WinPE de l'ADK : WDS bloque le boot.wim des supports Windows 11.");
        }
    }

    private static string AdkArchitectureLabel(NetworkKitInfo kit) => DeploymentSupport.AdkArchitecture(kit.Architecture);

    /// <summary>
    /// Composants facultatifs à ajouter (dépendances comprises, dans l'ordre d'installation), par le plan ou, si l'image n'est pas
    /// construite, par les commandes du mode d'emploi. Vide pour le boot.wim du support, qui n'en reçoit pas.
    /// </summary>
    private static IReadOnlyList<string> Components(PlanContext context, NetworkKitInfo kit, KitSettings settings)
    {
        var network = context.Preset.Deployment.Network;
        var requested = new List<string>();
        foreach (var raw in network.WinPEOptionalComponents)
        {
            if (OptionalComponentName(raw) is not { } name)
            {
                context.Report(IssueSeverity.Error, "NTL-NET-022", $"Composant WinPE non valide : « {raw} » (ex. WinPE-WMI).", "Deployment.Network.WinPEOptionalComponents");
                continue;
            }

            requested.Add(name);
        }

        // Le script du disque demande WMI et VBScript ; le type SSD, le numéro de série d'un NVMe et les partitions, WinPE-StorageWMI, qui demande PowerShell.
        var precise = !settings.ConfirmBeforeWipe || settings.Disk.KeepOtherPartitions || TargetDiskText.WithoutStorage(settings.Disk) is not null;
        if (precise || !settings.UsesDiskNumber)
        {
            foreach (var name in precise ? ["WinPE-StorageWMI"] : new[] { "WinPE-WMI", "WinPE-Scripting" })
            {
                if (!requested.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    requested.Add(name);
                }
            }

            ReportDiskCheck(context, kit, settings, precise);
        }

        if (settings.CollectHardware)
        {
            requested.AddRange(new[] { "WinPE-WMI", "WinPE-Scripting" }.Except(requested, StringComparer.OrdinalIgnoreCase).ToList());
        }

        if (settings is { UseBootEx: true, ForceBootEx: false })
        {
            if (kit.Source == KitBuildSource.Adk)
            {
                if (!requested.Contains("WinPE-SecureBootCmdlets", StringComparer.OrdinalIgnoreCase))
                {
                    requested.Add("WinPE-SecureBootCmdlets");
                    context.Report(IssueSeverity.Info, "NTL-NET-010", "PowerShell et SecureBootCmdlets sont ajoutés au kit pour les fichiers de démarrage 2023.", "Deployment.Network.UseBootEx");
                }
            }
            else
            {
                context.Report(IssueSeverity.Warning, "NTL-NET-010", "Fichiers de démarrage 2023 impossibles sans le WinPE de l'ADK : ceux d'origine sont utilisés.", "Deployment.Network.UseBootEx", "PowerShell et Get-SecureBootUEFI, qui lisent la base db du micrologiciel, viennent de l'ADK.");
            }
        }

        if (requested.Count > 0 && kit.Source == KitBuildSource.MediaBootImage)
        {
            if (network.WinPEOptionalComponents.Count > 0)
            {
                context.Report(IssueSeverity.Warning, NetworkKitIssueCodes.WinPEComponentsIgnored, "Composants WinPE ignorés : seul le WinPE de l'ADK les accepte.", "Deployment.Network.WinPEOptionalComponents");
            }

            return [];
        }

        var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string name)
        {
            if (ComponentDependencies.TryGetValue(name, out var dependencies))
            {
                foreach (var dependency in dependencies)
                {
                    Add(dependency);
                }
            }

            all.Add(name);
        }

        foreach (var name in requested)
        {
            Add(name);
        }

        var known = ComponentOrder.Where(all.Contains).ToList();
        var others = requested.Where(n => !ComponentOrder.Contains(n, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase);
        return [.. known, .. others];
    }

    private static void ReportDiskCheck(PlanContext context, NetworkKitInfo kit, KitSettings settings, bool precise)
    {
        var detail = kit.Source switch
        {
            KitBuildSource.Adk => precise ? "WinPE-StorageWMI et ses dépendances sont ajoutés au kit." : "WinPE-WMI et WinPE-Scripting sont ajoutés au kit.",
            KitBuildSource.MediaBootImage => "Le boot.wim du support ne reçoit aucun composant : utilisez le WinPE de l'ADK pour les avoir tous.",
            _ => "Le mode d'emploi du dossier NetworkKit donne les paquets à ajouter.",
        };
        if (!settings.ConfirmBeforeWipe)
        {
            context.Report(
                kit.Source == KitBuildSource.None ? IssueSeverity.Warning : IssueSeverity.Info,
                NetworkKitIssueCodes.UnattendedDiskCheck,
                "Le poste n'est interrogé que si la règle ne désigne pas un disque avec certitude.",
                "Deployment.Network.ConfirmBeforeWipe",
                detail);
        }

        if (kit.Source == KitBuildSource.MediaBootImage && TargetDiskText.WithoutStorage(settings.Disk) is { } storage)
        {
            context.Report(
                IssueSeverity.Warning,
                NetworkKitIssueCodes.DiskRuleNeedsStorage,
                storage.Message,
                "Deployment.Network.TargetDisk",
                storage.Detail is null ? detail : detail + " " + storage.Detail);
        }
    }

    // ----- Partage -----

    private static PlanStep? ShareStep(PlanContext context, KitSettings settings)
    {
        var share = DeploymentLayout.NetworkKitShareDirectory(context.Layout);
        var scripts = WinPath.Combine(share, "Scripts");
        var drivers = WinPath.Combine(share, "Drivers");
        var actions = new List<PlanAction>
        {
            new CreateDirectoryAction(scripts) { Description = "Dossier des scripts du partage" },
            new CreateDirectoryAction(WinPath.Combine(share, WinPath.GetDirectoryName(settings.ImageRelativePath) ?? "Images")) { Description = "Dossier des images du partage" },
            new CreateDirectoryAction(WinPath.Combine(drivers, NetworkKitScripts.CommonDriversFolder)) { Description = "Dossier des pilotes du partage" },
            new WriteTextFileAction(WinPath.Combine(scripts, DeploymentLayout.DeployScriptFileName), NetworkKitScripts.Deploy(settings))
            {
                Encoding = TextFileEncoding.Ascii,
                Description = "Script de déploiement (partitionnement, application, pilotes, démarrage)",
            },
        };

        actions.Add(new WriteTextFileAction(
            WinPath.Combine(scripts, TargetDiskScript.FileName),
            TargetDiskScript.Build(settings.Disk, settings.DiskId, settings.EfiSizeMb, settings.HasRecovery))
        {
            Encoding = TextFileEncoding.Ascii,
            Description = "Choix du disque cible",
        });

        if (settings.CollectHardware)
        {
            actions.Add(new CreateDirectoryAction(WinPath.Combine(share, HardwareScripts.ShareFolder)) { Description = "Dossier du matériel relevé" });
            actions.Add(new WriteTextFileAction(WinPath.Combine(scripts, HardwareScripts.WinPEFileName), HardwareScripts.WinPE())
            {
                Encoding = TextFileEncoding.Ascii,
                Description = "Relevé du matériel du poste",
            });
            context.Report(IssueSeverity.Info, DriverIssueCodes.HardwareFolder, "Le compte du partage doit pouvoir écrire dans le dossier Materiel.", "deployment.network.collectHardware");
        }

        actions.Add(new WriteTextFileAction(WinPath.Combine(scripts, NetworkKitScripts.MenuFileName), NetworkKitScripts.MenuFile(settings))
        {
            Encoding = TextFileEncoding.Ascii,
            Description = "Images proposées au démarrage du kit",
        });

        if (settings.IsUefiLayout || settings.AutoDetectFirmware)
        {
            actions.Add(new WriteTextFileAction(
                WinPath.Combine(scripts, NetworkKitScripts.UefiDiskpartFileName),
                NetworkKitScripts.DiskpartUefi(settings))
            {
                Encoding = TextFileEncoding.Ascii,
                Description = "Script diskpart UEFI/GPT",
            });
        }

        if (settings.IncludeBiosLayout)
        {
            actions.Add(new WriteTextFileAction(WinPath.Combine(scripts, NetworkKitScripts.BiosDiskpartFileName), NetworkKitScripts.DiskpartBios(settings))
            {
                Encoding = TextFileEncoding.Ascii,
                Description = "Script diskpart BIOS/MBR",
            });
        }

        actions.Add(new WriteTextFileAction(WinPath.Combine(drivers, "README.txt"), NetworkKitScripts.DriversReadme())
        {
            Encoding = TextFileEncoding.Utf8Bom,
            Description = "Mode d'emploi des pilotes par modèle",
        });

        var unattend = context.Preset.Unattend;
        if (!unattend.EmbedInImage && (unattend.Enabled || !string.IsNullOrWhiteSpace(unattend.CustomAnswerFile)))
        {
            var edition = DeploymentSupport.DeployedEdition(context, settings.ImageIndex);
            var answer = DeploymentSupport.CreateAnswerFile(context, UnattendScenario.ImageEmbedded, "NTL-NET-025", includeContributions: true, edition);
            if (answer is null)
            {
                return null;
            }

            if (answer.MayContainSecrets)
            {
                context.Report(IssueSeverity.Warning, "NTL-NET-011", $"Le fichier de réponses du partage {answer.SecretsClause}.", "Unattend", "Tout compte ayant accès au partage peut le lire : réservez le partage au compte de déploiement, ou intégrez le fichier à l'image.");
            }

            actions.Add(new CreateDirectoryAction(WinPath.Combine(share, "Unattend")) { Description = "Dossier du fichier de réponses" });
            actions.Add(answer.ToAction(WinPath.Combine(share, "Unattend", "unattend.xml"), "Fichier de réponses copié dans W:\\Windows\\Panther (specialize, oobeSystem)"));
        }

        return new PlanStep
        {
            Id = context.StepId("net-share"),
            Title = "Kit réseau : arborescence du partage de déploiement",
            Phase = PlanPhase.Artifacts,
            Actions = actions,
        };
    }

    private static PlanStep? StageImageStep(PlanContext context, KitSettings settings)
    {
        if (!context.Preset.Deployment.Network.StageImage)
        {
            return null;
        }

        var share = DeploymentLayout.NetworkKitShareDirectory(context.Layout);
        var destination = WinPath.Combine(share, settings.ImageRelativePath);
        var produced = DeploymentLayout.ProducedInstallImage(context);
        PlanAction action;
        if (settings.IsSplitImage)
        {
            var sourceDirectory = WinPath.GetDirectoryName(produced) ?? context.Layout.MediaSourcesDirectory;
            var sourceBase = WinPath.GetFileNameWithoutExtension(produced);
            var destinationDirectory = WinPath.GetDirectoryName(destination) ?? share;
            var destinationBase = WinPath.GetFileNameWithoutExtension(destination);
            var q = ScriptText.PsQuote;
            var script = new StringBuilder()
                .Append("$ErrorActionPreference = 'Stop'\r\n")
                .Append("$ntlSource = ").Append(q(sourceDirectory)).Append("\r\n")
                .Append("$ntlDestination = ").Append(q(destinationDirectory)).Append("\r\n")
                .Append("$ntlSourceBase = ").Append(q(sourceBase)).Append("\r\n")
                .Append("$ntlDestinationBase = ").Append(q(destinationBase)).Append("\r\n")
                .Append("New-Item -ItemType Directory -Path $ntlDestination -Force | Out-Null\r\n")
                .Append("$ntlParts = @(Get-ChildItem -LiteralPath $ntlSource -Filter ($ntlSourceBase + '*.swm') -File)\r\n")
                .Append("if ($ntlParts.Count -eq 0) { throw ('Aucun fichier ' + $ntlSourceBase + '*.swm dans ' + $ntlSource) }\r\n")
                .Append("foreach ($ntlPart in $ntlParts) {\r\n")
                .Append("    $ntlName = $ntlDestinationBase + $ntlPart.BaseName.Substring($ntlSourceBase.Length) + '.swm'\r\n")
                .Append("    Copy-Item -LiteralPath $ntlPart.FullName -Destination (Join-Path $ntlDestination $ntlName) -Force\r\n")
                .Append("}\r\n")
                .ToString();
            action = new PowerShellAction(script) { Description = "Copie des fichiers .swm de l'image sur le partage" };
        }
        else
        {
            action = new CopyAction(produced, destination) { Recurse = false, Description = "Copie de l'image d'installation sur le partage" };
        }

        return new PlanStep
        {
            Id = context.StepId("net-stage-image"),
            Title = "Kit réseau : copie de l'image d'installation dans le partage",
            Phase = PlanPhase.Artifacts,
            IsLongRunning = true,
            Actions = [action],
        };
    }

    /// <summary>Indique si un fichier sensible est écrit ou copié sous <paramref name="directory"/>.</summary>
    private static bool HoldsSecrets(IEnumerable<PlanStep> steps, string directory) =>
        steps.SelectMany(s => s.Actions).Any(a => a switch
        {
            WriteTextFileAction { Sensitive: true } file => WinPath.IsUnder(file.Path, directory),
            CopyAction { Sensitive: true } copy => WinPath.IsUnder(copy.Destination, directory),
            _ => false,
        });

    private static PlanStep? PublishStep(PlanContext context, bool sensitive)
    {
        var network = context.Preset.Deployment.Network;
        if (!network.PublishToShare)
        {
            return null;
        }

        var target = network.SharePath.Trim().TrimEnd('\\');
        context.Report(IssueSeverity.Info, "NTL-NET-026", $"Le compte qui lance la construction doit pouvoir écrire sur {target}.", "Deployment.Network.PublishToShare");
        return new PlanStep
        {
            Id = context.StepId("net-publish"),
            Title = "Kit réseau : publication sur le partage de déploiement",
            Phase = PlanPhase.Artifacts,
            IsLongRunning = true,
            OnFailure = FailurePolicy.Continue,
            Actions =
            [
                new CopyAction(DeploymentLayout.NetworkKitShareDirectory(context.Layout), target)
                {
                    Sensitive = sensitive,
                    Description = $"Copie de l'arborescence du partage vers {target}",
                },
            ],
        };
    }

    // ----- Image WinPE du kit -----

    private static IEnumerable<PlanStep> BuildKit(PlanContext context, NetworkKitInfo kit, KitSettings settings, IReadOnlyList<string> components)
    {
        var previous = context.Target;
        var target = kit.Target(context.Layout);
        context.Target = target;
        try
        {
            var steps = new List<PlanStep> { MediaStep(context, kit, target) };
            var mount = target.MountDirectory;

            // Hors de la portée : son retour arrière démonterait sans enregistrer une autre image restée montée dans ce dossier.
            steps.Add(ImagePlanner.VerifyMountStep(context, target, PlanPhase.Artifacts));
            steps.Add(new PlanStep
            {
                Id = context.StepId("net-kit-mount"),
                Title = "Kit réseau : montage de l'image WinPE",
                Phase = PlanPhase.Artifacts,
                TargetLabel = target.Label,
                IsLongRunning = true,
                Actions =
                [
                    new CreateDirectoryAction(mount) { Description = "Dossier de montage du kit" },
                    DismCommand.Create(context, DismArgs.MountImage(kit.BootImage, 1, mount), "Montage de l'image WinPE du kit"),
                ],
                OpensScope = new ScopeOpen(target.ScopeId, [DismCommand.Create(context, DismArgs.UnmountImage(mount, commit: false), "Démontage du kit sans enregistrer")])
                {
                    MountDirectory = mount,
                    ImageFile = kit.BootImage,
                },
            });

            if (components.Count > 0 && context.Tools.WinPEAddonPath is { } addon)
            {
                steps.Add(ComponentsStep(context, kit, target, addon, components));
            }

            // Pilotes ciblant les images de démarrage (déjà présents si le plan a traité l'index 1 du boot.wim du support).
            var bootImage = context.Preset.BootImage;
            var mediaWinPEProcessed = bootImage.Enabled && bootImage.ProcessWinPE && context.MediaRoot is not null;
            if (kit.Source == KitBuildSource.Adk || !mediaWinPEProcessed)
            {
                steps.AddRange(DriverPlanner.AddDrivers(context));
                steps.AddRange(DriverPlanner.RemoveInboxDrivers(context));
                steps.AddRange(DriverPlanner.VerifyHardware(context));
            }

            steps.Add(StartnetInImage(context, settings));
            steps.Add(new PlanStep
            {
                Id = context.StepId("net-kit-commit"),
                Title = "Kit réseau : enregistrement de l'image WinPE",
                Phase = PlanPhase.Artifacts,
                TargetLabel = target.Label,
                IsLongRunning = true,
                Actions = [ImagePlanner.Save(context, target)],
                Commits = new ScopeCommit(target.ScopeId),
            });
            steps.Add(new PlanStep
            {
                Id = context.StepId("net-kit-unmount"),
                Title = "Kit réseau : démontage de l'image WinPE",
                Phase = PlanPhase.Artifacts,
                TargetLabel = target.Label,
                IsLongRunning = true,
                Actions = [ImagePlanner.Release(context, target)],
                ClosesScope = new ScopeClose(target.ScopeId),
            });

            steps.Add(LoaderStep(context, kit, target));
            if (IsoStep(context, kit, target) is { } iso)
            {
                steps.Add(iso);
            }

            return steps;
        }
        finally
        {
            context.Target = previous;
        }
    }

    private static PlanStep MediaStep(PlanContext context, NetworkKitInfo kit, ImageTarget target)
    {
        var media = kit.MediaDirectory;
        var actions = new List<PlanAction> { new DeletePathAction(media) { Description = "Suppression de l'ancien support du kit" } };
        if (kit.Source == KitBuildSource.Adk)
        {
            var root = WinPath.Combine(context.Tools.WinPEAddonPath!, DeploymentSupport.AdkArchitecture(kit.Architecture));
            actions.Add(new CopyAction(WinPath.Combine(root, "Media"), media) { Description = "Copie du support WinPE de l'ADK (équivalent de copype)" });
            actions.Add(new CreateDirectoryAction(WinPath.Combine(media, "sources")) { Description = "Dossier sources du support" });
            actions.Add(new CopyAction(WinPath.Combine(root, AdkLanguage, "winpe.wim"), kit.BootImage) { Recurse = false, Description = "Copie de winpe.wim (boot.wim du kit)" });
        }
        else
        {
            var source = context.MediaRoot!;
            actions.Add(new CreateDirectoryAction(WinPath.Combine(media, "sources")) { Description = "Dossier sources du support" });
            actions.Add(new CopyAction(WinPath.Combine(source, "boot"), WinPath.Combine(media, "Boot")) { Description = "Copie des fichiers de démarrage BIOS du support" });
            actions.Add(new CopyAction(WinPath.Combine(source, "efi"), WinPath.Combine(media, "EFI")) { Description = "Copie des fichiers de démarrage UEFI du support" });
            actions.Add(new CopyAction(WinPath.Combine(source, "bootmgr"), WinPath.Combine(media, "bootmgr")) { Recurse = false, Description = "Copie de bootmgr" });
            actions.Add(new CopyAction(WinPath.Combine(source, "bootmgr.efi"), WinPath.Combine(media, "bootmgr.efi")) { Recurse = false, Description = "Copie de bootmgr.efi" });
            actions.Add(DismCommand.Create(
                context,
                DismArgs.ExportImage(WinPath.Combine(source, "sources", "boot.wim"), 1, kit.BootImage, CompressionKind.Maximum, KitImageName, bootable: true),
                "Export de l'index 1 (Windows PE) du boot.wim du support"));
        }

        actions.AddRange(MediaContentPlanner.ActionsFor(context, media));

        return new PlanStep
        {
            Id = context.StepId("net-kit-media"),
            Title = kit.Source == KitBuildSource.Adk ? "Kit réseau : support WinPE de l'ADK" : "Kit réseau : support WinPE tiré du boot.wim du support",
            Phase = PlanPhase.Artifacts,
            TargetLabel = target.Label,
            IsLongRunning = true,
            Actions = actions,
        };
    }

    private static PlanStep ComponentsStep(PlanContext context, NetworkKitInfo kit, ImageTarget target, string addon, IReadOnlyList<string> components)
    {
        var root = WinPath.Combine(addon, DeploymentSupport.AdkArchitecture(kit.Architecture), "WinPE_OCs");
        var image = DismImageRef.Offline(target.MountDirectory);
        var actions = new List<PlanAction>();
        foreach (var component in components)
        {
            var package = WinPath.Combine(root, component + ".cab");
            if (context.Inputs.IsAvailable && !context.Inputs.FileExists(package))
            {
                context.Report(IssueSeverity.Error, "NTL-NET-022", $"Composant WinPE introuvable dans l'ADK : {ShortText.Cut(WinPath.GetFileName(package), 60)}", "Deployment.Network.WinPEOptionalComponents", detail: package);
            }

            actions.Add(DismCommand.Create(context, DismArgs.AddPackage(image, package), $"Composant {component}", servicing: true));
            var language = WinPath.Combine(root, AdkLanguage, component + "_" + AdkLanguage + ".cab");
            if (context.Inputs.IsAvailable)
            {
                if (context.Inputs.FileExists(language))
                {
                    actions.Add(DismCommand.Create(context, DismArgs.AddPackage(image, language), $"Langue de {component}", servicing: true));
                }
            }
            else
            {
                // Certains composants n'ont pas de paquet de langue : son absence n'est pas une erreur.
                actions.Add(DismCommand.Create(context, DismArgs.AddPackage(image, language), $"Langue de {component} (si présente)", servicing: true) with { AllowFailure = true });
            }
        }

        return new PlanStep
        {
            Id = context.StepId("net-kit-components"),
            Title = "Kit réseau : composants facultatifs WinPE",
            Phase = PlanPhase.Artifacts,
            TargetLabel = target.Label,
            IsLongRunning = true,
            Actions = actions,
        };
    }

    private static PlanStep StartnetInImage(PlanContext context, KitSettings settings) => new()
    {
        Id = context.StepId("net-kit-startnet"),
        Title = "Kit réseau : startnet.cmd (connexion au partage et lancement du déploiement)",
        Phase = PlanPhase.Artifacts,
        TargetLabel = context.Target?.Label,
        Actions = [StartnetAction(context.InImage(ImagePaths.WinPEStartnet), settings)],
    };

    private static WriteTextFileAction StartnetAction(string path, KitSettings settings) =>
        new(path, NetworkKitScripts.Startnet(settings))
        {
            Encoding = TextFileEncoding.Ascii,
            Sensitive = settings.EmbeddedPassword is not null,
            Description = settings.EmbeddedPassword is not null ? "startnet.cmd (contient le mot de passe du partage)" : "startnet.cmd",
        };

    /// <summary>Chargeur UEFI choisi, tiré du boot.wim du kit, puis signature de ceux du support.</summary>
    private static PlanStep LoaderStep(PlanContext context, NetworkKitInfo kit, ImageTarget target)
    {
        var choice = context.Preset.Deployment.Network.BootCertificate;
        return new PlanStep
        {
            Id = context.StepId("net-kit-secureboot"),
            Title = "Kit réseau : chargeur UEFI",
            Phase = PlanPhase.Artifacts,
            TargetLabel = target.Label,
            OnFailure = FailurePolicy.Continue,
            Actions = [choice == IsoBootCertificate.Auto ? new VerifyBootFilesAction(kit.MediaDirectory, "Kit réseau") : new SwitchMediaLoaderAction(kit.MediaDirectory, "Kit réseau", choice)],
        };
    }

    private static PlanStep? IsoStep(PlanContext context, NetworkKitInfo kit, ImageTarget target)
    {
        if (context.Tools.OscdimgPath is not { } oscdimg)
        {
            context.Report(IssueSeverity.Info, "NTL-NET-027", "oscdimg (ADK) introuvable : pas d'ISO du kit.", "Deployment.Network", "Le support du kit reste utilisable par WDS, FOG ou clé USB.");
            return null;
        }

        string? etfsboot;
        string efisys;
        if (kit.Source == KitBuildSource.MediaBootImage)
        {
            etfsboot = WinPath.Combine(kit.MediaDirectory, "Boot", "etfsboot.com");
            efisys = WinPath.Combine(kit.MediaDirectory, "EFI", "Microsoft", "Boot", "efisys.bin");
        }
        else
        {
            var directory = WinPath.GetDirectoryName(oscdimg) ?? string.Empty;
            var architecture = DeploymentSupport.AdkArchitecture(kit.Architecture);
            var tools = WinPath.GetDirectoryName(WinPath.GetDirectoryName(directory) ?? string.Empty);
            var firmware = architecture == "amd64" || tools is null ? directory : WinPath.Combine(tools, architecture, "Oscdimg");
            etfsboot = WinPath.Combine(firmware, "etfsboot.com");
            efisys = WinPath.Combine(firmware, "efisys.bin");
        }

        if (context.Preset.Deployment.Network.BootCertificate is IsoBootCertificate.UefiCa2023 or IsoBootCertificate.Both)
        {
            // Les ADK récents ont ce fichier à côté de l'autre ; sinon l'étape précédente l'a tiré de boot.wim.
            var newer = WinPath.Combine(WinPath.GetDirectoryName(efisys)!, "efisys_EX.bin");
            efisys = context.Inputs.IsAvailable && context.Inputs.FileExists(newer) ? newer : WinPath.Combine(kit.MediaDirectory, "EFI", "Microsoft", "Boot", "efisys_EX.bin");
        }

        if (kit.Architecture == ImageArchitecture.Arm64)
        {
            etfsboot = null;
        }

        var bootData = etfsboot is null
            ? "1#pEF,e,b" + CommandLine.QuoteAlways(efisys)
            : "2#p0,e,b" + CommandLine.QuoteAlways(etfsboot) + "#pEF,e,b" + CommandLine.QuoteAlways(efisys);
        var iso = DeploymentLayout.NetworkKitIso(context.Layout);
        return new PlanStep
        {
            Id = context.StepId("net-kit-iso"),
            Title = "Kit réseau : ISO du WinPE (oscdimg)",
            Phase = PlanPhase.Artifacts,
            TargetLabel = target.Label,
            IsLongRunning = true,
            OnFailure = FailurePolicy.Continue,
            Actions =
            [
                new RunProcessAction(oscdimg, "-bootdata:" + bootData + " -u1 -udfver102 " + CommandLine.QuoteAlways(kit.MediaDirectory) + " " + CommandLine.QuoteAlways(iso))
                {
                    Description = "Création de l'ISO du kit (BIOS et UEFI)",
                    TimeoutSeconds = 3600,
                },
            ],
        };
    }

    private static bool AdkAvailable(PlanContext context, ImageArchitecture architecture)
    {
        if (context.Tools.WinPEAddonPath is not { } addon || string.IsNullOrWhiteSpace(addon))
        {
            return false;
        }

        return !context.Inputs.IsAvailable
            || context.Inputs.FileExists(WinPath.Combine(addon, DeploymentSupport.AdkArchitecture(architecture), AdkLanguage, "winpe.wim"));
    }

    // ----- Mode d'emploi -----

    private static string Readme(PlanContext context, NetworkKitInfo kit, KitSettings settings, IReadOnlyList<string> components)
    {
        var architecture = DeploymentSupport.AdkArchitecture(kit.Architecture);
        var s = new StringBuilder();
        s.Append("# Kit de déploiement réseau NTLike — ").Append(context.Preset.Name).Append("\n\n");
        s.Append("> ").Append(ScriptText.GeneratedHeader()).Append("\n\n");
        var network = context.Preset.Deployment.Network;
        var edition = ImagePlanner.DescribeFinalInstallImage(context).Editions.FirstOrDefault(e => e.FinalIndex == settings.ImageIndex)?.Name;
        s.Append("**Le kit efface ").Append(TargetDiskText.Describe(settings.Disk, settings.DiskId)).Append(settings.ConfirmBeforeWipe
            ? "** après confirmation (`OUI`).\n\n"
            : " sans confirmation.**\n\n");
        if (!settings.ConfirmBeforeWipe)
        {
            s.Append("Le poste demande le disque si la règle n'en désigne pas un avec certitude, ou si le WinPE n'a pas WMI et VBScript. ");
        }

        s.Append("Disques vus et motif du choix : `X:\\NTLike\\deploy.log`, copié dans `C:\\Windows\\Logs\\NTLike`.\n\n");

        s.Append("## Étapes\n\n");
        var step = 1;
        void Step(string text) => s.Append(ScriptText.Int(step++)).Append(". ").Append(text).Append('\n');
        Step("Créez le partage `" + settings.SharePath + "`, avec un compte dédié en lecture seule"
            + (settings.CollectHardware ? ", sauf le dossier `" + HardwareScripts.ShareFolder + "` où il doit pouvoir écrire." : "."));
        if (!network.PublishToShare)
        {
            Step("Copiez-y le contenu de `Share\\`.");
        }

        if (!network.StageImage)
        {
            Step("Copiez l'image dans `" + settings.ImageRelativePath + "` du partage.");
        }

        if (!kit.BuildsBootImage)
        {
            Step("Construisez le WinPE (ci-dessous).");
        }

        Step(kit.BuildsBootImage
            ? "Démarrez les postes sur le WinPE : WDS (dossier `WDS`), FOG (dossier `FOG\\Ipxe`), `NTLike-WinPE.iso`, ou `Media\\` copié sur une clé FAT32."
            : "Démarrez les postes sur ce WinPE (WDS, FOG, ISO ou clé USB).");
        s.Append('\n');

        s.Append("## Réglages\n\n");
        s.Append("- Image : `").Append(settings.ImageRelativePath).Append("` (index ").Append(ScriptText.Int(settings.ImageIndex))
            .Append(edition is null ? string.Empty : ", édition « " + edition + " »").Append(")\n");
        s.Append("- Disque : ").Append(TargetDiskText.Describe(settings.Disk, settings.DiskId)).Append(" ; disposition ").Append(settings.Layout switch
        {
            DiskLayoutKind.UefiGptWithRecovery => "UEFI/GPT avec partition de récupération",
            DiskLayoutKind.BiosMbr => "BIOS/MBR",
            DiskLayoutKind.BiosMbrWithRecovery => "BIOS/MBR avec partition de récupération",
            _ => "UEFI/GPT",
        });
        s.Append(settings.AutoDetectFirmware ? ", adaptée au mode de démarrage du poste\n" : " ; un poste démarré dans l'autre mode n'est pas modifié\n");
        if (settings.RequiredGb > 0)
        {
            s.Append("- Disque de ").Append(ScriptText.Int(settings.RequiredGb)).Append(" Go au moins\n");
        }

        if (settings.EmbeddedPassword is not null)
        {
            s.Append("- **Le mot de passe du partage est lisible dans startnet.cmd**, donc par quiconque obtient le WinPE\n");
        }
        else if (settings.ShareUser is not null)
        {
            s.Append("- Mot de passe du compte `").Append(settings.ShareUser).Append("` demandé au démarrage\n");
        }
        else
        {
            s.Append("- Compte du partage demandé au démarrage\n");
        }

        s.Append("- Fin : ").Append(settings.AutoReboot ? "redémarrage automatique" : "pas de redémarrage automatique").Append('\n');
        s.Append("- Journaux : `X:\\NTLike\\*.log`, copiés dans `W:\\Windows\\Logs\\NTLike`\n\n");

        s.Append("## Partage\n\n| Fichier | Contenu |\n|---|---|\n");
        s.Append("| `Drivers\\<modèle>\\`, `Drivers\\").Append(NetworkKitScripts.CommonDriversFolder).Append("\\` | Pilotes ajoutés à Windows (`Drivers\\README.txt`) |\n");
        s.Append("| `Unattend\\unattend.xml` | Fichier de réponses, facultatif |\n");
        if (settings.CollectHardware)
        {
            s.Append("| `").Append(HardwareScripts.ShareFolder).Append("\\` | Matériel de chaque poste, écrit avant l'installation |\n");
        }

        s.Append("| `Scripts\\").Append(NetworkKitScripts.MenuFileName).Append("` | Images proposées : `titre\\|fichier du partage\\|index\\|fichier de réponses` |\n");
        s.Append("| `Scripts\\").Append(NetworkKitScripts.LocalMenuFileName).Append("` | Vos images, même format ; NTLike n'y touche pas |\n\n");

        if (!kit.BuildsBootImage)
        {
            s.Append("## Construction du WinPE\n\n");
            s.Append("Invite « Environnement de déploiement et d'outils de création d'images » de l'ADK, en administrateur :\n\n");
            s.Append("```bat\n");
            s.Append("copype ").Append(architecture).Append(" C:\\WinPE_").Append(architecture).Append('\n');
            s.Append("Dism /Mount-Image /ImageFile:\"C:\\WinPE_").Append(architecture).Append("\\media\\sources\\boot.wim\" /Index:1 /MountDir:\"C:\\WinPE_").Append(architecture).Append("\\mount\"\n");
            foreach (var component in components.Count > 0 ? components : (IReadOnlyList<string>)["WinPE-WMI"])
            {
                s.Append(components.Count > 0 ? string.Empty : "rem facultatif : ");
                s.Append("Dism /Image:\"C:\\WinPE_").Append(architecture).Append("\\mount\" /Add-Package /PackagePath:\"%WinPERoot%\\").Append(architecture).Append("\\WinPE_OCs\\").Append(component).Append(".cab\"\n");
                if (components.Count > 0)
                {
                    var language = "%WinPERoot%\\" + architecture + "\\WinPE_OCs\\" + AdkLanguage + "\\" + component + "_" + AdkLanguage + ".cab";
                    s.Append("if exist \"").Append(language).Append("\" Dism /Image:\"C:\\WinPE_").Append(architecture).Append("\\mount\" /Add-Package /PackagePath:\"").Append(language).Append("\"\n");
                }
            }

            s.Append("rem pilotes réseau et de stockage : Dism /Image:\"C:\\WinPE_").Append(architecture).Append("\\mount\" /Add-Driver /Driver:DOSSIER /Recurse\n");
            s.Append("copy /y WinPE\\startnet.cmd \"C:\\WinPE_").Append(architecture).Append("\\mount\\Windows\\System32\\startnet.cmd\"\n");
            s.Append("Dism /Unmount-Image /MountDir:\"C:\\WinPE_").Append(architecture).Append("\\mount\" /Commit\n");
            s.Append("MakeWinPEMedia /ISO C:\\WinPE_").Append(architecture).Append(" C:\\NTLike-WinPE.iso\n");
            s.Append("```\n");
        }
        else
        {
            s.Append("## WinPE\n\n");
            s.Append("- Origine : ").Append(kit.Source == KitBuildSource.Adk ? "ADK" : "index 1 du boot.wim du support").Append('\n');
            foreach (var component in components)
            {
                s.Append("- `").Append(component).Append("`\n");
            }

            s.Append("- Les pilotes réseau et de stockage dont le WinPE a besoin doivent y être intégrés ; `Drivers\\` ne sert qu'à Windows.\n");
        }

        return s.ToString();
    }

    [GeneratedRegex(@"^\\\\[A-Za-z0-9._-]+(\\[A-Za-z0-9 ._$-]+)+$", RegexOptions.CultureInvariant)]
    internal static partial Regex UncPath();

    [GeneratedRegex(@"^[A-Za-z0-9 ._@\\-]+$", RegexOptions.CultureInvariant)]
    internal static partial Regex AccountName();

    [GeneratedRegex(@"^[A-Za-z0-9 ._\\-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeRelativePath();

    [GeneratedRegex(@"^[0-9A-Fa-f]{4}:[0-9A-Fa-f]{8}$", RegexOptions.CultureInvariant)]
    internal static partial Regex KeyboardLayoutId();

    [GeneratedRegex(@"^WinPE-[A-Za-z0-9-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex ComponentName();
}

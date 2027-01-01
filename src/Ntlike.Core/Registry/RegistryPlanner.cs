using System.Globalization;
using System.Text;
using Ntlike.Core.Catalog;
using Ntlike.Core.Commands;
using Ntlike.Core.Components;
using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Files;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Registry;

/// <summary>
/// Registre hors ligne (module Registre) : ensembles retirés, réglages du catalogue, fichiers .reg, opérations personnalisées, services et
/// informations OEM sur l'édition montée ; démasquage des paquets CBS ; LabConfig dans boot.wim. Planificateur pur :
/// aucune lecture disque hors de <see cref="PlanContext.Inputs"/>.
/// </summary>
/// <remarks>
/// Les clés « en ligne » sont traduites par <see cref="OfflineRegistryTranslator"/> ; les ruches nécessaires sont chargées
/// par <c>reg load</c> au début de l'étape et déchargées dans son bloc <c>Finally</c> ; toutes les écritures passent par
/// une seule <see cref="ApplyRegistryAction"/> (écriture native, privilèges de sauvegarde/restauration). Ordre
/// d'application, la dernière écriture l'emportant : ensembles, réglages, fichiers .reg, opérations personnalisées, services, OEM, puis
/// commandes libres de <see cref="BuildStage.RegistryLoaded"/>, exécutées pendant que les ruches sont chargées.
/// La partie <c>HKCU\Software\Classes</c> est confiée à <see cref="PlanContributions.UserFirstLogonHooks"/> et les parties
/// en ligne des réglages à <see cref="PlanContributions.SetupCompleteHooks"/>.
/// </remarks>
public static class RegistryPlanner
{
    /// <summary>Clé des informations OEM (Paramètres → Système → Informations).</summary>
    public const string OemInformationKey = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\OEMInformation";

    /// <summary>Emplacement du logo OEM dans l'image (copié par <see cref="Files.FilesPlanner"/>).</summary>
    public const string OemLogoImagePath = @"Windows\System32\oemlogo.bmp";

    /// <summary>Valeur <c>Logo</c> écrite dans <see cref="OemInformationKey"/> (lecteur système supposé C:).</summary>
    public const string OemLogoRuntimePath = @"C:\Windows\System32\oemlogo.bmp";

    /// <summary>Clé « en ligne » des services.</summary>
    public const string ServicesKey = @"HKLM\SYSTEM\CurrentControlSet\Services";

    /// <summary>Clé lue par le programme d'installation de Windows 11 pour ignorer les vérifications matérielles.</summary>
    public const string LabConfigKey = @"HKLM\SYSTEM\Setup\LabConfig";

    /// <summary>Valeurs LabConfig à 1 qui contournent les vérifications matérielles (boot.wim et fichier de réponses), avec ce qu'elles vérifient.</summary>
    internal static IReadOnlyList<(string Name, string Check)> LabConfigValues { get; } =
    [
        ("BypassTPMCheck", "du TPM"),
        ("BypassSecureBootCheck", "du démarrage sécurisé"),
        ("BypassRAMCheck", "de la mémoire vive"),
        ("BypassStorageCheck", "du stockage"),
        ("BypassCPUCheck", "du processeur"),
    ];

    /// <summary>Clé « en ligne » des paquets CBS.</summary>
    public const string CbsPackagesKey = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages";

    /// <summary>Portée des ruches de boot.wim (<c>HKLM\NTLIKE_PE_SYSTEM</c>), distincte de celles d'install.wim.</summary>
    public const string BootImageHiveScope = "PE";

    /// <summary>Modèle du script de démasquage des paquets CBS.</summary>
    public const string UnhidePackagesTemplate = "Registry/UnhidePackages.ps1";

    /// <summary>Ordre de base des extraits SetupComplete des réglages (ajouté à la position du réglage dans le preset).</summary>
    public const int TweakHookBaseOrder = 100;

    private const string PackagesKeyPlaceholder = "{{PackagesKey}}";

    private const string HardwareBypassPath = "bootImage.bypassHardwareRequirements";

    /// <summary>
    /// Avant la suppression des composants, si <c>Components.UnhidePackages</c> : charge la ruche SOFTWARE de l'image et
    /// rend chaque paquet CBS supprimable (<c>Visibility</c>=1, suppression de la sous-clé <c>Owners</c>) par une
    /// <see cref="UnhidePackagesAction"/>, qui énumère les paquets à l'exécution (liste inconnue à la planification).
    /// </summary>
    public static IEnumerable<PlanStep> UnhidePackages(PlanContext context) =>
        UnhidePackages(context, "unhide-packages", "Démasquer les paquets CBS (Visibility=1, suppression des Owners)");

    /// <summary>Même étape, à refaire après des ajouts : une mise à jour remet des paquets masqués.</summary>
    internal static IEnumerable<PlanStep> UnhidePackages(PlanContext context, string id, string title)
    {
        ArgumentNullException.ThrowIfNull(context);
        var target = context.Target;
        if (target is null || target.Kind != ImageTargetKind.Install || context.Preset.Components?.UnhidePackages != true)
        {
            return [];
        }

        context.AddOnce(
            IssueSeverity.Warning,
            RegistryIssueCodes.UnhidePackagesRisky,
            "Tous les paquets de Windows deviennent supprimables, au risque de bloquer les mises à jour.",
            "components.unhidePackages",
            "Paquets CBS : Visibility=1 et sous-clés Owners supprimées. Retirer un paquet nécessaire casse la maintenance de l'image.");

        return
        [
            BuildHiveStep(
                context,
                target,
                id,
                title,
                PlanPhase.RemoveComponents,
                [OfflineHiveKind.Software],
                [
                    new UnhidePackagesAction(OfflineHives.MountedRoot(OfflineHiveKind.Software))
                    {
                        Description = "Rendre les paquets CBS supprimables (privilèges de sauvegarde et de restauration)",
                    },
                ],
                scope: null),
        ];
    }

    /// <summary>Réglages, fichiers .reg, opérations, services et OEM sur l'édition montée, avec les catalogues intégrés.</summary>
    public static IEnumerable<PlanStep> ApplyRegistry(PlanContext context) =>
        ApplyRegistry(context, TweakCatalog.Default, ServiceCatalog.Default);

    /// <summary>Réglages, fichiers .reg, opérations, services et OEM sur l'édition montée, avec les catalogues fournis.</summary>
    public static IEnumerable<PlanStep> ApplyRegistry(PlanContext context, TweakCatalog tweaks, ServiceCatalog services)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(tweaks);
        ArgumentNullException.ThrowIfNull(services);
        var target = context.Target;
        if (target is null || target.Kind != ImageTargetKind.Install)
        {
            return [];
        }

        WarnIfHardwareBypassSkipped(context);
        var batch = new OperationBatch(context);
        var sources = new List<string>();
        if (batch.Add(BundleExpansion.RegistryOperations(context.Preset), "components.removeBundles") > 0)
        {
            sources.Add("ensembles");
        }

        if (AddTweaks(context, target, tweaks, batch))
        {
            sources.Add("réglages");
        }

        if (AddRegFiles(context, batch))
        {
            sources.Add("fichiers .reg");
        }

        if (AddCustomOperations(context, batch))
        {
            sources.Add("opérations personnalisées");
        }

        if (AddServices(context, services, batch))
        {
            sources.Add("services");
        }

        if (AddOem(context, batch))
        {
            sources.Add("informations OEM");
        }

        if (AddStartFolders(context, batch))
        {
            sources.Add("menu Démarrer");
        }

        if (AddAppsReturnPolicy(context, batch))
        {
            sources.Add("applications retirées");
        }

        if (context.Preset.Unattend.RemoveExisting
            && batch.Add([new RegistryOperation { Kind = RegistryOperationKind.DeleteValue, Key = ImageAnswerFiles.RegistryKey, Name = ImageAnswerFiles.RegistryValue, OnlyIfKeyExists = true }], "unattend.removeExisting") > 0)
        {
            sources.Add("ancien fichier de réponses");
        }

        if (batch.UserClasses.Count > 0)
        {
            context.Contributions.UserFirstLogonHooks.Add(UserClassesHookBuilder.CreateHook(batch.UserClasses));
            context.AddOnce(
                IssueSeverity.Info,
                RegistryIssueCodes.UserClassesDeferred,
                $"HKCU\\Software\\Classes est écrit à la première ouverture de session de chaque utilisateur ({batch.UserClasses.Count}).",
                "registry",
                "Cette partie du profil (UsrClass.dat) n'existe pas dans l'image.");
        }

        var body = new List<PlanAction>();
        var hives = new SortedSet<OfflineHiveKind>(batch.Hives);
        if (batch.Offline.Count > 0)
        {
            body.Add(new ApplyRegistryAction(batch.Offline)
            {
                Description = $"Écrire {batch.Offline.Count} opération(s) de registre dans les ruches de l'image",
            });
        }

        // Les commandes libres disposent toujours des ruches courantes, même si le preset ne modifie pas le registre.
        var commands = BuildCommandPlanner.Actions(context, BuildStage.RegistryLoaded);
        if (commands.Count > 0)
        {
            body.AddRange(commands);
            hives.UnionWith(BuildCommandPlanner.CommandHives);
            sources.Add("commandes libres");
        }

        if (body.Count == 0)
        {
            return [];
        }

        return
        [
            BuildHiveStep(
                context,
                target,
                "registry",
                "Registre hors ligne : " + string.Join(", ", sources),
                PlanPhase.Registry,
                hives,
                body,
                scope: null,
                batch.Report),
        ];
    }

    /// <summary>
    /// Opérations « en ligne » du preset, sans les services, chacune avec le chemin de l'option qui la demande. Les parties en ligne des
    /// réglages vont dans <see cref="PlanContributions.SetupCompleteHooks"/>, comme pour une image.
    /// </summary>
    internal static IReadOnlyList<(string Path, RegistryOperation Operation)> OnlineOperations(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var batch = new OperationBatch(context);
        batch.Add(BundleExpansion.RegistryOperations(context.Preset), "components.removeBundles");
        AddTweaks(context, context.RequireTarget(), TweakCatalog.Default, batch);
        AddRegFiles(context, batch);
        AddCustomOperations(context, batch);
        AddOem(context, batch);
        AddStartFolders(context, batch);
        AddAppsReturnPolicy(context, batch);
        return batch.Online;
    }

    /// <summary>
    /// Registre de boot.wim : si <c>BootImage.BypassHardwareRequirements</c>, valeurs LabConfig dans la ruche SYSTEM de
    /// l'index 2 (programme d'installation), chargée sous <c>HKLM\NTLIKE_PE_SYSTEM</c>.
    /// </summary>
    /// <remarks>
    /// <c>MoSetup\AllowUpgradesWithUnsupportedTPMOrCPU</c> n'est pas écrit ici : cette valeur n'est lue que lors d'une mise
    /// à niveau sur place, dans le registre du système mis à niveau (jamais dans boot.wim) ; elle fait l'objet du réglage
    /// <c>system.allow-upgrade-unsupported-hardware</c> pour l'image installée.
    /// </remarks>
    public static IEnumerable<PlanStep> ApplyBootImageRegistry(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var target = context.Target;
        var options = context.Preset.BootImage;
        if (target is null || options is null || !options.BypassHardwareRequirements)
        {
            return [];
        }

        if (target.Kind == ImageTargetKind.BootWinPE)
        {
            WarnIfHardwareBypassSkipped(context);
            return [];
        }

        if (target.Kind != ImageTargetKind.BootSetup)
        {
            return [];
        }

        var translation = OfflineRegistryTranslator.Translate(BuildHardwareBypassOperations(), BootImageHiveScope);
        context.AddOnce(
            IssueSeverity.Warning,
            RegistryIssueCodes.HardwareBypass,
            "Windows 11 s'installera sur du matériel non pris en charge par Microsoft.",
            HardwareBypassPath,
            "TPM, démarrage sécurisé, mémoire, stockage et processeur ne sont plus vérifiés. Depuis la 24H2, un processeur sans POPCNT ni SSE4.2 ne démarre pas.");

        return
        [
            BuildHiveStep(
                context,
                target,
                "labconfig",
                "Ignorer les vérifications matérielles de Windows 11 (LabConfig)",
                PlanPhase.BootImage,
                translation.Hives,
                [
                    new ApplyRegistryAction(translation.OfflineOperations)
                    {
                        Description = "Écrire LabConfig dans la ruche SYSTEM de boot.wim",
                    },
                ],
                BootImageHiveScope),
        ];
    }

    /// <summary>
    /// Opérations « en ligne » d'un changement de mode de démarrage : <c>Start</c> (2 pour le différé) et
    /// <c>DelayedAutostart</c> (1 pour le différé, supprimée sinon), toutes conditionnées à l'existence de la clé du service.
    /// </summary>
    /// <exception cref="ArgumentException">Nom de service invalide ou mode inconnu.</exception>
    public static IReadOnlyList<RegistryOperation> BuildServiceOperations(string serviceName, ServiceStartMode mode)
    {
        if (!ServiceCatalog.IsValidServiceName(serviceName))
        {
            throw new ArgumentException($"Nom de service invalide : « {serviceName} ».", nameof(serviceName));
        }

        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentException($"Mode de démarrage inconnu : {(int)mode}.", nameof(mode));
        }

        var key = ServicesKey + @"\" + serviceName.Trim();
        var start = mode == ServiceStartMode.AutomaticDelayed ? 2u : (uint)mode;
        var operations = new List<RegistryOperation>
        {
            new()
            {
                Key = key,
                Name = "Start",
                Type = RegistryValueType.DWord,
                Data = start.ToString(CultureInfo.InvariantCulture),
                OnlyIfKeyExists = true,
            },
        };

        operations.Add(mode == ServiceStartMode.AutomaticDelayed
            ? new RegistryOperation { Key = key, Name = "DelayedAutostart", Type = RegistryValueType.DWord, Data = "1", OnlyIfKeyExists = true }
            : new RegistryOperation { Kind = RegistryOperationKind.DeleteValue, Key = key, Name = "DelayedAutostart", OnlyIfKeyExists = true });
        return operations;
    }

    /// <summary>
    /// Opérations « en ligne » des informations OEM (valeurs non vides uniquement) ; <c>Logo</c> pointe vers
    /// <see cref="OemLogoRuntimePath"/> si un logo est fourni.
    /// </summary>
    public static IReadOnlyList<RegistryOperation> BuildOemOperations(OemInformation oem)
    {
        ArgumentNullException.ThrowIfNull(oem);
        var operations = new List<RegistryOperation>();
        void Add(string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                operations.Add(RegistryOperation.SetString(OemInformationKey, name, value.Trim()));
            }
        }

        Add("Manufacturer", oem.Manufacturer);
        Add("Model", oem.Model);
        Add("SupportURL", oem.SupportUrl);
        Add("SupportPhone", oem.SupportPhone);
        Add("SupportHours", oem.SupportHours);
        Add("SupportProvider", oem.SupportProvider);
        Add("SupportAppURL", oem.SupportAppUrl);
        if (!string.IsNullOrWhiteSpace(oem.LogoPath))
        {
            Add("Logo", OemLogoRuntimePath);
        }

        return operations;
    }

    /// <summary>
    /// Opérations « en ligne » du contournement des vérifications matérielles du programme d'installation : valeurs DWORD
    /// <c>LabConfig</c> à 1 (TPM, démarrage sécurisé, mémoire, stockage, processeur).
    /// </summary>
    public static IReadOnlyList<RegistryOperation> BuildHardwareBypassOperations()
    {
        return LabConfigValues
            .Select(v => new RegistryOperation
            {
                Key = LabConfigKey,
                Name = v.Name,
                Type = RegistryValueType.DWord,
                Data = "1",
                Comment = "Contournement des vérifications matérielles (LabConfig)",
            })
            .ToList();
    }

    /// <summary>Script PowerShell 5.1 de démasquage des paquets CBS sous <c>HKLM\</c><paramref name="packagesSubKey"/> (ruche déjà chargée).</summary>
    public static string BuildUnhidePackagesScript(string packagesSubKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagesSubKey);
        var template = PowerShellSyntax.Normalize(EmbeddedTemplates.ReadText(UnhidePackagesTemplate));
        if (!template.Contains(PackagesKeyPlaceholder, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Modèle {UnhidePackagesTemplate} invalide : marqueur {PackagesKeyPlaceholder} absent.");
        }

        return template.Replace(PackagesKeyPlaceholder, PowerShellSyntax.Quote(packagesSubKey), StringComparison.Ordinal);
    }

    /// <summary>
    /// Avertit (une seule fois par plan) si le contournement des vérifications matérielles est demandé alors que l'index 2
    /// de boot.wim ne sera pas traité : boot.wim désactivé, source sans support complet ou index 2 exclu.
    /// </summary>
    private static void WarnIfHardwareBypassSkipped(PlanContext context)
    {
        var options = context.Preset.BootImage;
        if (options is null || !options.BypassHardwareRequirements)
        {
            return;
        }

        var reason = !options.Enabled ? "boot.wim n'est pas traité"
            : context.MediaRoot is null ? "la source n'a pas de boot.wim"
            : !options.ProcessSetup ? "le programme d'installation n'est pas traité"
            : null;
        if (reason is not null)
        {
            context.AddOnce(
                IssueSeverity.Warning,
                RegistryIssueCodes.HardwareBypassNotApplied,
                $"Contournement des vérifications matérielles sans effet : {reason}.",
                HardwareBypassPath,
                "Il s'écrit dans le programme d'installation (boot.wim, index 2) : page « Images de démarrage ».");
        }
    }

    /// <summary>
    /// Étape de registre : chargement des ruches, actions, puis déchargement dans <c>Finally</c> (ordre inverse, avec
    /// nouvelles tentatives) même en cas d'échec.
    /// </summary>
    internal static PlanStep BuildHiveStep(
        PlanContext context,
        ImageTarget target,
        string name,
        string title,
        PlanPhase phase,
        IEnumerable<OfflineHiveKind> hives,
        IEnumerable<PlanAction> body,
        string? scope,
        IReadOnlyList<ReportEntry>? report = null)
    {
        var ordered = hives.Distinct().Order().ToList();
        var actions = new List<PlanAction>();
        foreach (var hive in ordered)
        {
            actions.Add(RegCommands.Load(context, OfflineHives.MountedRoot(hive, scope), context.InImage(OfflineHives.RelativeHivePath(hive))));
        }

        actions.AddRange(body);
        var cleanup = new List<PlanAction>();
        for (var i = ordered.Count - 1; i >= 0; i--)
        {
            cleanup.Add(RegCommands.Unload(context, OfflineHives.MountedRoot(ordered[i], scope)));
        }

        return new PlanStep
        {
            Id = context.StepId(name),
            Title = title,
            Phase = phase,
            TargetLabel = target.Label,
            Actions = actions,
            Finally = cleanup,
            Report = report ?? [],
        };
    }

    private static bool AddTweaks(PlanContext context, ImageTarget target, TweakCatalog catalog, OperationBatch batch)
    {
        var ids = context.Preset.Registry?.Tweaks ?? [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var applied = new List<TweakEntry>();
        var build = target.Build ?? target.Info?.Build;
        var any = false;
        for (var i = 0; i < ids.Count; i++)
        {
            var path = $"registry.tweaks[{i}]";
            var id = ids[i]?.Trim();
            if (string.IsNullOrEmpty(id))
            {
                context.AddOnce(IssueSeverity.Warning, RegistryIssueCodes.TweakEmptyId, "Identifiant de réglage vide : ignoré.", path);
                continue;
            }

            var entry = catalog.Find(id);
            if (entry is null)
            {
                context.AddOnce(IssueSeverity.Error, RegistryIssueCodes.UnknownTweak, $"Réglage inconnu : {ShortText.Quote(id, 60)}", path);
                continue;
            }

            if (!seen.Add(entry.Id))
            {
                context.AddOnce(IssueSeverity.Info, RegistryIssueCodes.TweakDuplicate, $"Réglage {ShortText.Quote(entry.Id, 60)} indiqué plusieurs fois.", path);
                continue;
            }

            var resolution = entry.Resolve(build, target.Info);
            switch (resolution.Applicability)
            {
                case TweakApplicability.BuildNotSupported:
                    context.AddOnce(
                        IssueSeverity.Warning,
                        RegistryIssueCodes.TweakBuildNotApplicable,
                        $"Réglage {ShortText.Quote(entry.Id, 44)} sans effet sur cette version de Windows.",
                        path,
                        $"{target.Label} : build {build} ; le réglage concerne {BuildRange(entry)}.");
                    continue;
                case TweakApplicability.EditionNotSupported:
                    context.AddOnce(
                        IssueSeverity.Warning,
                        RegistryIssueCodes.TweakEditionNotApplicable,
                        $"Réglage {ShortText.Quote(entry.Id, 44)} sans effet sur cette édition.",
                        path,
                        $"{target.Label} ({WindowsEditions.Describe(target.Info)}) ; éditions concernées : {string.Join(", ", entry.Editions)}.");
                    continue;
            }

            if (resolution.EditionUnknown)
            {
                var details = new List<string>();
                if (entry.Editions.Count > 0 && WindowsEditions.MatchesAny(entry.Editions, target.Info) is null)
                {
                    details.Add($"il ne concerne que {string.Join(", ", entry.Editions)} et est appliqué sans vérification");
                }

                if (entry.Variants.Count > 0 && resolution.Variant is null)
                {
                    details.Add("la variante par défaut (sûre) est appliquée");
                }

                if (details.Count > 0)
                {
                    context.AddOnce(
                        IssueSeverity.Warning,
                        RegistryIssueCodes.TweakEditionUnknown,
                        $"Édition inconnue : effet du réglage {ShortText.Quote(entry.Id, 44)} non vérifié.",
                        path,
                        $"{target.Label} : {string.Join(" ; ", details)}.");
                }
            }

            if (entry.UcpdProtected)
            {
                context.AddOnce(
                    IssueSeverity.Warning,
                    RegistryIssueCodes.TweakUcpdProtected,
                    $"Réglage {ShortText.Quote(entry.Id, 44)} : valeur protégée, Windows peut refuser son écriture.",
                    path,
                    "UCPD (Windows 11 24H2 et suivants) ne l'accepte que d'un programme de Microsoft. Un refus est signalé à la construction.");
            }

            if (!string.IsNullOrWhiteSpace(entry.ApplyWarning))
            {
                var (caveat, caveatDetail) = ShortText.Fit($"{ShortText.Cut(entry.Name, 50)} : {entry.ApplyWarning.Trim()}");
                context.AddOnce(IssueSeverity.Warning, RegistryIssueCodes.TweakCaveat, caveat, path, caveatDetail);
            }

            if (entry.Risk >= RiskLevel.Risky)
            {
                context.AddOnce(
                    IssueSeverity.Warning,
                    RegistryIssueCodes.TweakRisky,
                    $"Réglage {RiskLabel(entry.Risk)} : {ShortText.Cut(entry.Name, 80)}",
                    path,
                    $"{entry.Id} : il affaiblit la sécurité ou la maintenance du système.");
            }

            applied.Add(entry);
            if (batch.Add(resolution.Operations, path, comment: $"Réglage {entry.Id}") > 0)
            {
                any = true;
                batch.Report.Add(new ReportEntry(ReportSections.Settings, ReportStatus.Changed, entry.Name));
            }

            if (entry.HasOnlinePart)
            {
                context.Contributions.SetupCompleteHooks.Add(new PostSetupHook
                {
                    Label = $"Réglage {entry.Id} (partie en ligne)",
                    PowerShell = PowerShellSyntax.Normalize(entry.SetupCompleteScript!.Trim() + PowerShellSyntax.NewLine),
                    Stage = PostSetupHookStage.Early,
                    Order = TweakHookBaseOrder + i,
                    ContinueOnError = true,
                });
            }
        }

        for (var a = 0; a < applied.Count; a++)
        {
            for (var b = a + 1; b < applied.Count; b++)
            {
                var first = applied[a];
                var second = applied[b];
                if (first.Conflicts.Contains(second.Id, StringComparer.OrdinalIgnoreCase)
                    || second.Conflicts.Contains(first.Id, StringComparer.OrdinalIgnoreCase))
                {
                    context.AddOnce(
                        IssueSeverity.Warning,
                        RegistryIssueCodes.TweakConflict,
                        $"Réglages incompatibles : {ShortText.Cut(second.Id, 36)} l'emporte sur {ShortText.Cut(first.Id, 36)}.",
                        "registry.tweaks");
                }
            }
        }

        return any;
    }

    private static bool AddRegFiles(PlanContext context, OperationBatch batch)
    {
        var files = context.Preset.Registry?.RegFiles ?? [];
        var any = false;
        for (var i = 0; i < files.Count; i++)
        {
            var path = $"registry.regFiles[{i}]";
            if (string.IsNullOrWhiteSpace(files[i]))
            {
                context.AddOnce(IssueSeverity.Warning, RegistryIssueCodes.RegFileEmpty, "Chemin de fichier .reg vide.", path);
                continue;
            }

            var file = Files.FilesPlanner.ResolveInputPath(context, files[i]);
            var name = WinPath.GetFileName(file);
            if (!context.Inputs.IsAvailable)
            {
                context.AddOnce(
                    IssueSeverity.Error,
                    RegistryIssueCodes.RegFileInputsUnavailable,
                    $"Fichier .reg illisible pendant la planification : {ShortText.Path(file, 60)}",
                    path,
                    "Son contenu doit être lu pour traduire ses clés vers les ruches de l'image.");
                continue;
            }

            var text = context.Inputs.TryReadText(file);
            if (text is null)
            {
                context.AddOnce(IssueSeverity.Error, RegistryIssueCodes.RegFileNotFound, $"Fichier .reg introuvable : {ShortText.Path(file, 80)}", path, file);
                continue;
            }

            var result = RegFileParser.Parse(text);
            if (text.Contains('\uFFFD') && context.Inputs.TryReadBytes(file) is { } bytes && !HasByteOrderMark(bytes))
            {
                // Sans BOM, regedit lit les fichiers .reg dans la page de code ANSI : relecture en Windows-1252.
                result = RegFileParser.Parse(DecodeAnsi(bytes));
                context.AddOnce(
                    IssueSeverity.Info,
                    RegistryIssueCodes.RegFileAnsiDecoded,
                    $"{ShortText.Cut(name)} n'est pas en Unicode : lu en Windows-1252.",
                    path,
                    "regedit fait de même. Un fichier exporté au format « Windows Registry Editor Version 5.00 » est en UTF-16.");
            }

            foreach (var diagnostic in result.Diagnostics)
            {
                var (message, detail) = ShortText.Fit($"{ShortText.Cut(name, 30)}, ligne {diagnostic.Line} : {diagnostic.Message}");
                context.AddOnce(
                    diagnostic.Severity,
                    diagnostic.Severity == IssueSeverity.Error ? RegistryIssueCodes.RegFileSyntaxError : RegistryIssueCodes.RegFileWarning,
                    message,
                    path,
                    detail);
            }

            if (result.HasErrors)
            {
                continue;
            }

            if (result.Operations.Count == 0)
            {
                context.AddOnce(IssueSeverity.Warning, RegistryIssueCodes.RegFileEmpty, $"{ShortText.Cut(name, 60)} ne contient aucune clé de registre.", path);
                continue;
            }

            if (batch.Add(result.Operations, path, forwardSlashIsSeparator: false, comment: $"Fichier {name}") > 0)
            {
                any = true;
                batch.Report.Add(new ReportEntry(ReportSections.Settings, ReportStatus.Added, name));
            }
        }

        return any;
    }

    private static bool AddCustomOperations(PlanContext context, OperationBatch batch)
    {
        var operations = context.Preset.Registry?.Operations ?? [];
        var any = false;
        for (var i = 0; i < operations.Count; i++)
        {
            if (operations[i] is { } operation && batch.Add([operation], $"registry.operations[{i}]") > 0)
            {
                any = true;
                var isRemoval = operation.Kind is RegistryOperationKind.DeleteKey or RegistryOperationKind.DeleteValue;
                batch.Report.Add(new ReportEntry(
                    ReportSections.Settings,
                    isRemoval ? ReportStatus.Removed : ReportStatus.Changed,
                    operation.Kind == RegistryOperationKind.DeleteKey || string.IsNullOrEmpty(operation.Name) ? operation.Key : $"{operation.Key} : {operation.Name}"));
            }
        }

        return any;
    }

    private static bool AddServices(PlanContext context, ServiceCatalog catalog, OperationBatch batch)
    {
        var changes = context.Preset.Services?.Changes ?? [];
        var last = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < changes.Count; i++)
        {
            if (changes[i]?.Name is { } name && ServiceCatalog.IsValidServiceName(name))
            {
                last[name.Trim()] = i;
            }
        }

        var any = false;
        for (var i = 0; i < changes.Count; i++)
        {
            var change = changes[i];
            if (change is null)
            {
                continue;
            }

            var path = $"services.changes[{i}]";
            if (!ServiceCatalog.IsValidServiceName(change.Name))
            {
                context.AddOnce(
                    IssueSeverity.Error,
                    RegistryIssueCodes.InvalidServiceName,
                    $"Nom de service invalide : {ShortText.Quote(change.Name, 60)}",
                    path,
                    "Nom court attendu (ex. DiagTrack), sans « \\ » ni « / ».");
                continue;
            }

            var name = change.Name.Trim();
            if (!Enum.IsDefined(change.StartMode))
            {
                context.AddOnce(IssueSeverity.Error, RegistryIssueCodes.InvalidStartMode, $"Mode de démarrage inconnu ({(int)change.StartMode}) pour {ShortText.Quote(name, 60)}.", path);
                continue;
            }

            if (last[name] != i)
            {
                context.AddOnce(
                    IssueSeverity.Warning,
                    RegistryIssueCodes.DuplicateService,
                    $"Service {ShortText.Quote(name, 40)} modifié plusieurs fois : la dernière modification compte.",
                    path,
                    $"Modification appliquée : services.changes[{last[name]}].");
                continue;
            }

            var entry = catalog.FindByServiceName(name);
            if (entry is null)
            {
                context.AddOnce(
                    IssueSeverity.Info,
                    RegistryIssueCodes.UnknownService,
                    $"Service {ShortText.Quote(name, 40)} hors catalogue : modifié seulement s'il existe dans l'image.",
                    path);
            }
            else if (entry.Risk >= RiskLevel.Risky && change.StartMode is ServiceStartMode.Disabled or ServiceStartMode.Manual)
            {
                context.AddOnce(
                    IssueSeverity.Warning,
                    RegistryIssueCodes.SensitiveService,
                    $"Service {RiskLabel(entry.Risk)} en mode {ModeLabel(change.StartMode)} : {ShortText.Cut(entry.Name, 50)}",
                    path,
                    $"{name}. {(entry.Notes?.Trim() is { Length: > 0 } notes ? notes : "Des fonctions qui en dépendent peuvent cesser de marcher.")}");
            }

            if (change.StartMode is ServiceStartMode.Boot or ServiceStartMode.System && entry?.IsDriver != true)
            {
                context.AddOnce(
                    IssueSeverity.Warning,
                    RegistryIssueCodes.DriverStartMode,
                    $"Mode {ModeLabel(change.StartMode)} réservé aux pilotes : {ShortText.Quote(name, 40)} ne démarrera pas.",
                    path);
            }

            if (batch.Add(BuildServiceOperations(name, change.StartMode), path, comment: $"Service {name} : {ModeLabel(change.StartMode)}") > 0)
            {
                any = true;
                batch.Report.Add(new ReportEntry(ReportSections.Services, ReportStatus.Changed, name) { Detail = ModeLabel(change.StartMode) });
            }
        }

        return any;
    }

    private static bool AddStartFolders(PlanContext context, OperationBatch batch)
    {
        const string Path = "settings.startFolders";
        if (StartFolders.Operation(context.Preset.Settings?.StartFolders ?? []) is not { } operation)
        {
            return false;
        }

        var target = context.RequireTarget();
        if ((target.Build ?? target.Info?.Build) is < StartFolders.FirstBuild and var build)
        {
            context.AddOnce(
                IssueSeverity.Warning,
                RegistryIssueCodes.StartFoldersUnsupported,
                "Dossiers du menu Démarrer sans effet avant Windows 11.",
                Path,
                $"{target.Label} : build {build}.");
            return false;
        }

        if (batch.Add([operation], Path, comment: "Dossiers du menu Démarrer") == 0)
        {
            return false;
        }

        batch.Report.Add(new ReportEntry(ReportSections.Settings, ReportStatus.Changed, "Dossiers du menu Démarrer"));
        return true;
    }

    private static bool AddAppsReturnPolicy(PlanContext context, OperationBatch batch)
    {
        const string Path = "components.blockAppsReturn";
        if (context.Preset.Components?.BlockAppsReturn != true || AppsReturnPolicy.Families(context.Preset, InstalledApps(context)) is not { Count: > 0 } families)
        {
            return false;
        }

        var target = context.RequireTarget();
        var build = target.Build ?? target.Info?.Build;
        if (AppsReturnPolicy.NeedsUpdate(context.Preset, build, target.Info))
        {
            context.AddOnce(
                IssueSeverity.Warning,
                ComponentIssueCodes.AppsReturnUnsupported,
                "Windows 11 24H2 ne bloque le retour des applications qu'après sa mise à jour d'avril 2026.",
                Path,
                $"{target.Label} : {build}.{target.Info!.ServicePackBuild} ; il faut {AppsReturnPolicy.FirstBuild}.{AppsReturnPolicy.FirstRevision} ou plus récent.");
        }

        if (!AppsReturnPolicy.AppliesTo(build, target.Info))
        {
            context.AddOnce(
                IssueSeverity.Warning,
                ComponentIssueCodes.AppsReturnUnsupported,
                "Le retour des applications ne se bloque que sur Windows 11 24H2 ou plus récent, Entreprise ou Éducation.",
                Path,
                $"{target.Label} ({WindowsEditions.Describe(target.Info)}).");
            return false;
        }

        if (batch.Add(AppsReturnPolicy.Operations(families), Path, comment: "Retour des applications bloqué") == 0)
        {
            return false;
        }

        batch.Report.Add(new ReportEntry(ReportSections.Settings, ReportStatus.Changed, "Retour des applications bloqué") { Detail = string.Join(", ", families) });
        return true;
    }

    /// <summary>Noms écrits dans les paquets d'applications que le preset installe.</summary>
    private static IEnumerable<string> InstalledApps(PlanContext context) =>
        (context.Preset.Features?.AddAppx ?? []).Where(a => a is { Enabled: true }).Select(a => a.PackagePath)
            .Concat((context.Preset.PostSetup?.Software ?? []).Where(s => s is { Enabled: true, Kind: SoftwareKind.Msix }).Select(s => s.Source))
            .Select(p => PlanningSupport.ExpandPath(context, p, out _))
            .Select(p => p is null ? null : context.Inputs.ReadAppName(p))
            .OfType<string>();

    private static bool AddOem(PlanContext context, OperationBatch batch)
    {
        var oem = context.Preset.Settings?.Oem;
        if (oem is null)
        {
            return false;
        }

        var operations = BuildOemOperations(oem);
        if (operations.Count == 0 || batch.Add(operations, "settings.oem", comment: "Informations OEM") == 0)
        {
            return false;
        }

        batch.Report.Add(new ReportEntry(ReportSections.Settings, ReportStatus.Changed, "Informations OEM"));
        return true;
    }

    private static bool HasByteOrderMark(byte[] bytes) =>
        bytes is [0xEF, 0xBB, 0xBF, ..] or [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..];

    private static string DecodeAnsi(byte[] bytes)
    {
        var encoding = CodePagesEncodingProvider.Instance.GetEncoding(1252) ?? Encoding.Latin1;
        return encoding.GetString(bytes);
    }

    private static string BuildRange(CatalogEntry entry) => (entry.MinBuild, entry.MaxBuild) switch
    {
        ({ } min, { } max) => $"les builds {min} à {max}",
        ({ } min, null) => $"les builds {min} et suivantes",
        (null, { } max) => $"les builds jusqu'à {max}",
        _ => "toutes les builds",
    };

    internal static string RiskLabel(RiskLevel risk) => risk switch
    {
        RiskLevel.Safe => "sans risque",
        RiskLevel.Caution => "à utiliser avec prudence",
        RiskLevel.Risky => "risqué",
        RiskLevel.Dangerous => "dangereux",
        _ => risk.ToString(),
    };

    internal static string ModeLabel(ServiceStartMode mode) => mode switch
    {
        ServiceStartMode.Boot => "démarrage (Boot)",
        ServiceStartMode.System => "système (System)",
        ServiceStartMode.Automatic => "automatique",
        ServiceStartMode.Manual => "manuel",
        ServiceStartMode.Disabled => "désactivé",
        ServiceStartMode.AutomaticDelayed => "automatique (début différé)",
        _ => ((int)mode).ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>Opérations accumulées pour une édition : traduction, validation et signalement des problèmes.</summary>
    /// <summary>Opérations « en ligne » validées puis traduites vers les ruches de l'image.</summary>
    internal sealed class OperationBatch(PlanContext context)
    {
        public List<RegistryOperation> Offline { get; } = new();

        public List<RegistryOperation> UserClasses { get; } = new();

        /// <summary>Opérations retenues, avant leur traduction, et l'option du preset qui les demande.</summary>
        public List<(string Path, RegistryOperation Operation)> Online { get; } = new();

        public SortedSet<OfflineHiveKind> Hives { get; } = new();

        /// <summary>Lignes du rapport de construction.</summary>
        public List<ReportEntry> Report { get; } = new();

        /// <summary>Valide et traduit des opérations « en ligne » ; retourne le nombre d'opérations retenues.</summary>
        public int Add(IEnumerable<RegistryOperation> operations, string path, bool forwardSlashIsSeparator = true, string? comment = null)
        {
            var valid = new List<RegistryOperation>();
            foreach (var operation in operations)
            {
                if (RegistryValueEncoder.Validate(operation) is { } error)
                {
                    var (message, detail) = ShortText.Fit($"Opération de registre invalide : {error}", operation.ToString());
                    context.AddOnce(IssueSeverity.Error, RegistryIssueCodes.InvalidOperation, message, path, detail);
                    continue;
                }

                valid.Add(comment is null ? operation : WithComment(operation, comment));
            }

            var translation = OfflineRegistryTranslator.Translate(valid, scope: null, forwardSlashIsSeparator);
            foreach (var issue in translation.Issues)
            {
                context.AddOnce(issue with { Path = path });
            }

            Online.AddRange(valid.Select(o => (path, o)));
            Offline.AddRange(translation.OfflineOperations);
            UserClasses.AddRange(translation.UserClassesOperations);
            Hives.UnionWith(translation.Hives);
            return translation.OfflineOperations.Count + translation.UserClassesOperations.Count;
        }

        private static RegistryOperation WithComment(RegistryOperation operation, string comment)
        {
            var copy = OfflineRegistryTranslator.WithKey(operation, operation.Key);
            copy.Comment = string.IsNullOrWhiteSpace(operation.Comment) ? comment : $"{comment} — {operation.Comment.Trim()}";
            return copy;
        }
    }
}

/// <summary>Signalement de problèmes sans doublon (un même message n'est consigné qu'une fois, quelle que soit l'édition).</summary>
internal static class PlanIssueExtensions
{
    public static void AddOnce(this PlanContext context, IssueSeverity severity, string code, string message, string? path = null, string? detail = null) =>
        context.AddOnce(new ValidationIssue(severity, code, message) { Path = path, Detail = detail });

    public static void AddOnce(this PlanContext context, ValidationIssue issue)
    {
        if (!context.Issues.Contains(issue))
        {
            context.Issues.Add(issue);
        }
    }
}

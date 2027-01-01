using System.Globalization;
using Ntlike.Cli.Commands.Catalog;
using Ntlike.Core.Components;
using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Domain;
using Ntlike.Core.Execution;
using Ntlike.Core.Import;
using Ntlike.Core.Languages;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Trials;
using Ntlike.Core.Updates;

namespace Ntlike.Cli.Reports;

/// <summary>Effet d'un preset : groupe de réglages d'une section (<see cref="Items"/> vide = affirmation seule).</summary>
internal sealed record PresetSummaryGroup(string Title, IReadOnlyList<string> Items);

/// <summary>Section d'un preset qui change quelque chose. <see cref="Id"/> est le nom de la propriété JSON.</summary>
internal sealed record PresetSummarySection(string Id, string Title, IReadOnlyList<PresetSummaryGroup> Groups);

/// <summary>
/// Résumé français de ce que change un preset. Seuls les réglages actifs apparaissent ; les secrets, le contenu des
/// scripts, les lignes de commande et la clé de produit ne sont jamais repris.
/// </summary>
internal static partial class PresetSummary
{
    /// <summary>Sections actives, dans l'ordre du fichier.</summary>
    public static IReadOnlyList<PresetSummarySection> Describe(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        PresetSummarySection[] sections = preset.System == PresetSystem.Linux
            ? [.. LinuxSections(preset.Linux), Commands(preset), Build(preset), Trial(preset), .. Deployments(preset).Where(s => s.Id is "deployment.fog" or "deployment.pxe")]
            : [.. WindowsSections(preset), .. Deployments(preset)];
        return sections.Where(s => s.Groups.Count > 0).ToList();
    }

    private static PresetSummarySection[] WindowsSections(Preset preset) =>
    [
        Section("components", "Suppression de composants", DescribeComponents(preset.Components)),
        Section("features", "Fonctionnalités et applications ajoutées", DescribeFeatures(preset.Features)),
        Section("languages", "Langues", DescribeLanguages(preset.Languages)),
        Section("updates", "Mises à jour", DescribeUpdates(preset.Updates)),
        Section("drivers", "Pilotes", DescribeDrivers(preset.Drivers)),
        Section("registry", "Registre", DescribeRegistry(preset.Registry)),
        Section("services", "Services", DescribeServices(preset.Services)),
        Section("settings", "Paramètres système", DescribeSettings(preset.Settings)),
        Section("additions", "Ajouts à l'image", DescribeAdditions(preset.Additions)),
        Commands(preset),
        Section("unattend", "Fichier de réponses", DescribeUnattend(preset.Unattend, DomainPlanner.EffectiveJoin(preset.Unattend, preset.Domain))),
        Section("domain", "Domaine", DescribeDomain(DomainPlanner.EffectiveJoin(preset.Unattend, preset.Domain))),
        Section("postSetup", "Post-installation", DescribePostSetup(preset)),
        Section(
            "secureBoot",
            "Secure Boot des ordinateurs",
            [
                Statement(preset.SecureBoot.Deploy2023, "Certificats et gestionnaire de démarrage de 2023 installés"),
                Statement(preset.SecureBoot.Revoke2011, "PCA 2011 révoqué, sans retour"),
                Statement(preset.SecureBoot.ApplySvn, "SVN minimal appliqué, sans retour"),
            ]),
        Section("bootImage", "Images de démarrage et de récupération", DescribeBootImage(preset.BootImage)),
        Section("media", "Support d'installation", DescribeMedia(preset.Media)),
        Section("output", "Image et support produits", DescribeOutput(preset.Output)),
        Build(preset),
        Trial(preset),
    ];

    private static PresetSummarySection Commands(Preset preset) =>
        Section("commands", "Commandes de construction", [List("Commandes", preset.Commands.Where(c => c.Enabled).Select(c => $"{c.Name} — {StageLabel(c.Stage)}"))]);

    private static PresetSummarySection Build(Preset preset) => Section(
        "build",
        "Construction",
        [
            Statement(!preset.Build.Report, "Sans rapport"),
            Statement(preset is { System: PresetSystem.Windows, Build.Inventory: false }, "Sans inventaire avant et après"),
            Statement(!preset.Build.ImageIdentity, "Aucune trace de la construction dans l'image"),
            Statement(
                preset is { System: PresetSystem.Windows, Build.ResumePoint: not ResumePointKind.None },
                "Point de reprise après les mises à jour" + (preset.Build.ResumePoint == ResumePointKind.Copy ? ", avec une copie" : string.Empty)),
        ]);

    private static PresetSummarySection Trial(Preset preset) => Section(
        "trial",
        "Essai dans une machine virtuelle",
        [
            List("Scénarios", preset.Trial.Scenarios.Distinct().Select(TrialText.Name)),
            Value("Commutateur", preset.Trial.Switch),
            Statement(preset.Trial.KeepMachine, "Machine gardée à la fin"),
            Value("Mise à jour à essayer", preset.Trial.Update),
            Value("Capacité à essayer", preset.Trial.Capability),
            List("Contrôles ignorés", preset.Trial.IgnoredChecks),
        ]);

    private static PresetSummarySection[] Deployments(Preset preset) =>
    [
        Section("deployment.fog", "Intégration FOG", DescribeFog(preset, preset.Deployment.Fog)),
        Section("deployment.wds", "Intégration WDS", DescribeWds(preset.Deployment.Wds)),
        Section("deployment.network", "Kit de déploiement réseau", DescribeNetwork(preset.Deployment.Network)),
        Section("deployment.upgrade", "Mise à niveau sur place", DescribeUpgrade(preset.Deployment.Upgrade)),
        Section("deployment.pxe", "Démarrage réseau", DescribePxe(preset.Deployment.Pxe)),
    ];

    private static PresetSummarySection Section(string id, string title, IEnumerable<PresetSummaryGroup?> groups) =>
        new(id, title, groups.OfType<PresetSummaryGroup>().ToList());

    private static IEnumerable<PresetSummaryGroup?> DescribeComponents(ComponentOptions options)
    {
        yield return List("Ensembles supprimés", options.RemoveBundles.Select(b => BundleCatalog.Default.Find(b) is { } bundle ? $"{bundle.Id} — {bundle.Name}" : b));
        yield return List("Applications supprimées", options.RemoveAppx.Select(p => WithName(ComponentKind.Appx, p)));
        yield return List("Capacités supprimées", options.RemoveCapabilities.Select(p => WithName(ComponentKind.Capability, p)));
        yield return List(
            options.RemoveFeaturePayload ? "Fonctionnalités désactivées, fichiers supprimés" : "Fonctionnalités désactivées",
            options.DisableFeatures.Select(p => WithName(ComponentKind.Feature, p)));
        yield return List("Paquets supprimés", options.RemovePackages.Select(p => WithName(ComponentKind.Package, p)));
        yield return Statement(options.UnhidePackages && options.RemovePackages.Count > 0, "Paquets masqués rendus supprimables");
        yield return List("Applications système supprimées", options.RemoveSystemApps);
        yield return List("Tâches planifiées supprimées", options.RemoveTasks);
        yield return List("Tâches planifiées désactivées", options.DisableTasks);
        yield return List("Tâches planifiées activées", options.EnableTasks);
        yield return List("Fichiers et dossiers supprimés", options.RemovePaths);
        yield return Statement(options.TrimComponentStore, "Magasin de composants réduit : plus aucune mise à jour ni fonctionnalité ajoutable");
        yield return Statement(options.CleanApps, "Anciennes versions d'applications supprimées");
        yield return Statement(options.RemoveAgain, "Retraits refaits après une mise à jour de Windows");
        yield return Statement(options.BlockAppsReturn, "Retour des applications supprimées bloqué par stratégie");
        yield return List("Fonctions protégées", options.Protect.Select(p => ProtectionCatalog.Default.Find(p) is { } function ? $"{function.Id} — {function.Name}" : p));
        yield return Statement(options.Level != RemovalLevel.Unlimited, "Limite des retraits : " + EffectiveRemovals.LabelOf(options.Level));
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeFeatures(FeatureOptions options)
    {
        yield return List("Fonctionnalités activées", options.EnableFeatures.Select(p => WithName(ComponentKind.Feature, p)));
        yield return List("Capacités ajoutées", options.AddCapabilities.Select(p => WithName(ComponentKind.Capability, p)));
        yield return Statement(!string.IsNullOrWhiteSpace(options.NetFx3Installer), $".NET Framework 3.5 au premier démarrage : {options.NetFx3Installer}");
        yield return Statement(options.StartSysmon, "Sysmon démarré" + (string.IsNullOrWhiteSpace(options.SysmonConfiguration) ? string.Empty : $" avec {options.SysmonConfiguration}"));
        yield return List("Applications provisionnées", options.AddAppx.Where(a => a.Enabled).Select(a => a.PackagePath));
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeLanguages(LanguageOptions options)
    {
        static string Name(string tag) => LanguageCatalog.Find(tag) is { } language ? $"{language.Tag} — {language.Name}" : tag;
        yield return List("Langues ajoutées", options.Add.Select(Name));
        yield return options.Add.Count > 0 && options.Features.Count < Enum.GetValues<LanguageFeature>().Length
            ? List("Avec", options.Features.Count > 0 ? options.Features.Select(LanguageCapability.LabelOf) : ["l'interface seulement"])
            : null;
        yield return List("Langues retirées", options.Remove.Select(Name));
        yield return Statement(!string.IsNullOrWhiteSpace(options.Default), $"Langue par défaut : {Name(options.Default ?? string.Empty)}" + (options.RetailDefaults ? ", avec son fuseau horaire et son clavier" : string.Empty));
        yield return Statement(!string.IsNullOrWhiteSpace(options.Fallback), $"Langue de repli : {Name(options.Fallback ?? string.Empty)}");
        yield return List("Sources", options.Sources);
        yield return Statement(options.Download, "ISO de Microsoft téléchargés s'ils manquent");
        yield return Statement(options.Recovery, "Langues ajoutées à WinRE");
        yield return Statement(options.Setup, "Langues ajoutées au programme d'installation");
        yield return Statement(options.Layout == LanguageLayout.ImagePerLanguage, "Une édition par langue");
        yield return Statement(options.KeepUnused, "Langues inutilisées conservées");
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeUpdates(UpdateOptions options)
    {
        yield return List("Mises à jour intégrées", options.Packages.Where(p => p.Enabled).Select(p => p.Path + Targets(p.Targets) + (p.Editions.Count == 0 ? string.Empty : $" [éditions : {string.Join(", ", p.Editions)}]")));
        yield return options.Online is { Enabled: true } online
            ? List(string.IsNullOrWhiteSpace(online.Build) ? "Mises à jour cherchées en ligne" : $"Mises à jour cherchées en ligne, jusqu'à {online.Build.Trim()}", online.Kinds.Select(UpdateClassifier.KindLabel))
            : null;
        yield return Statement(options.StartComponentCleanup, options.ResetBase
            ? "Nettoyage du magasin de composants, mises à jour rendues définitives (resetBase)"
            : "Nettoyage du magasin de composants");
        yield return Statement(options.ResetBaseAtFirstStart, "Mises à jour rendues définitives par le poste, après sa première ouverture de session");
        yield return Statement(options.KeepServicedImage, "Image mise à jour gardée pour la construction suivante");
        yield return List("Microsoft Defender", new[]
        {
            options.Defender.InImage ? "à jour dans l'image" + From(options.Defender.Kit) : null,
            options.Defender.AtFirstStart ? "dernières définitions au premier démarrage" + From(options.Defender.Installer) : null,
        }.OfType<string>());
        yield return List("Composants ajoutés", ComponentUpdates.All.Where(c => options.Components.Contains(c.Component)).Select(c => c.Name + (c.IsInImage ? " (dans l'image)" : " (au premier démarrage)")));

        static string From(string? file) => string.IsNullOrWhiteSpace(file) ? string.Empty : $" ({file.Trim()})";
    }

    private static string ForHardware(bool only) => only ? ", pour le matériel importé" : string.Empty;

    private static IEnumerable<PresetSummaryGroup?> DescribeDrivers(DriverOptions options)
    {
        yield return List("Pilotes intégrés", options.Sources.Where(s => s.Enabled).Select(s =>
            s.Path + (string.IsNullOrWhiteSpace(s.Label) ? string.Empty : $" — {s.Label}") + Targets(s.Targets) + ForHardware(s.OnlyForHardware)));
        yield return List("Packs de pilotes", options.Packs.Where(p => p.Enabled).Select(p => PackName(p) + Targets(p.Targets) + ForHardware(p.OnlyForHardware)));
        yield return List("Matériel à couvrir", options.Hardware);
        yield return Statement(options.SkipDuplicates, "Un même pilote ajouté une seule fois, dans sa version la plus récente");
        yield return Statement(options.ForceUnsigned && (options.Sources.Exists(s => s.Enabled) || options.Packs.Exists(p => p.Enabled)), "Pilotes non signés acceptés");
        yield return List("Pilotes supprimés", options.RemoveDrivers.Select(d => d + Targets(options.RemoveDriverTargets)));
        yield return List("Pilotes de Windows supprimés", options.RemoveInboxDrivers);
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeRegistry(RegistryOptions options)
    {
        yield return List("Réglages du catalogue", options.Tweaks.Select(id => TweakCatalog.Default.Find(id) is { } tweak ? $"{tweak.Id} — {tweak.Name}" : $"{id} — inconnu du catalogue"));
        yield return List("Fichiers .reg", options.RegFiles);
        yield return List("Opérations personnalisées", options.Operations.Select(DescribeOperation));
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeServices(ServiceOptions options)
    {
        yield return List("Mode de démarrage", options.Changes.Select(c =>
        {
            var name = ServiceCatalog.Default.FindByServiceName(c.Name)?.Name;
            return $"{c.Name} : {CatalogShowCommand.StartModeLabel(c.StartMode)}{(name is null ? string.Empty : $" — {name}")}";
        }));
        yield return List("Services supprimés", options.Remove.Select(s => ServiceCatalog.Default.FindByServiceName(s)?.Name is { } name ? $"{s} — {name}" : s));
        yield return List("Dépendances retirées", options.RemoveDependencies.Select(r => $"{r.Name} ne dépend plus de {string.Join(", ", r.Dependencies)}"));
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeSettings(SystemSettingsOptions options)
    {
        yield return Value("Édition de l'image", options.Edition);
        yield return Statement(!string.IsNullOrWhiteSpace(options.ProductKey), "Clé de produit indiquée");
        yield return Value("Langue, région et clavier", options.AllIntl);
        yield return Value("Langue d'interface", options.UILanguage);
        yield return Value("Paramètres régionaux du système", options.SystemLocale);
        yield return Value("Paramètres régionaux de l'utilisateur", options.UserLocale);
        yield return Value("Clavier", options.InputLocale);
        yield return Value("Fuseau horaire", options.TimeZone);
        yield return Value("Associations d'applications", options.DefaultAppAssociations);
        yield return Value("Disposition du menu Démarrer", options.StartLayout);
        yield return List("Dossiers du menu Démarrer", options.StartFolders.Select(f => PresetNames.Of(f) ?? f.ToString()));
        if (options.Oem is { } oem)
        {
            var values = new[] { oem.Manufacturer, oem.Model, oem.SupportUrl, oem.SupportPhone, oem.SupportHours, oem.SupportProvider, oem.SupportAppUrl, oem.LogoPath }.Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
            yield return Statement(values.Count > 0, "Informations OEM : " + string.Join(", ", values));
        }

        yield return Value("Fond d'écran", options.Appearance.Wallpaper);
        yield return Value("Écran de verrouillage", options.Appearance.LockScreen);
        yield return Value("Image de compte", options.Appearance.UserPicture);
        yield return List("Fichiers copiés dans l'image", options.Files.Where(f => f.Enabled).Select(f => $"{f.Source} -> {f.Destination}{(f.Overwrite ? string.Empty : " (sans remplacer)")}"));
        yield return Value("Dossier $OEM$ fusionné", options.OemFolder);
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeUnattend(UnattendOptions options, DomainJoinOptions domain)
    {
        yield return Statement(options.RemoveExisting, "Ancien fichier de réponses de l'image supprimé");
        if (!options.Enabled)
        {
            yield break;
        }

        var destinations = new List<string>();
        if (options.WriteToMedia)
        {
            destinations.Add("autounattend.xml du support");
        }

        if (options.EmbedInImage)
        {
            destinations.Add("unattend.xml de l'image");
        }

        yield return Statement(true, destinations.Count == 0 ? "Fichier de réponses produit (ni dans le support, ni dans l'image)" : "Fichier de réponses : " + string.Join(", ", destinations));
        if (!string.IsNullOrWhiteSpace(options.CustomAnswerFile))
        {
            yield return Value("Fichier personnalisé utilisé tel quel", options.CustomAnswerFile);
            yield break;
        }

        yield return Statement(true, $"Langue {options.UILanguage}, clavier {options.InputLocale}, fuseau horaire {options.TimeZone}");
        yield return Value("Édition", options.EditionIndex is { } index ? "index " + Number(index) : options.EditionName);
        yield return Statement(!string.IsNullOrWhiteSpace(options.ProductKey), "Clé de produit indiquée");
        yield return Statement(options.DiskLayout != DiskLayoutKind.None, options.TargetDisk.IsNumberOnly
            ? $"Partitionnement automatique du disque {Number(options.DiskId)} : {DiskLayoutLabel(options.DiskLayout)}{(options.WipeDisk ? " (le disque est effacé)" : string.Empty)}"
            : $"Partitionnement automatique : {DiskLayoutLabel(options.DiskLayout)} ; disque effacé : {TargetDiskText.Describe(options.TargetDisk, options.DiskId)}");
        yield return Statement(options.BypassHardwareRequirements, "Contournement des vérifications matérielles de Windows 11");
        yield return Statement(options.DisableDynamicUpdate, "Sans mise à jour pendant l'installation");
        yield return List("Pilotes chargés dans Windows PE", options.WinPEDriverPaths);
        yield return Statement(true, options.ComputerNameMode switch
        {
            ComputerNameMode.Fixed => $"Nom de l'ordinateur : {options.ComputerName}",
            ComputerNameMode.Pattern => $"Nom de l'ordinateur calculé sur le poste : {options.ComputerName}",
            ComputerNameMode.Prompt => "Nom de l'ordinateur demandé pendant l'installation"
                + (string.IsNullOrWhiteSpace(options.ComputerName) ? string.Empty : $" ; nom proposé : {options.ComputerName}"),
            _ => "Nom de l'ordinateur aléatoire",
        });
        if (options.ComputerNameMode == ComputerNameMode.Pattern || (options.ComputerNameMode == ComputerNameMode.Prompt && options.ComputerName?.Contains('{') == true))
        {
            yield return Statement(options.ComputerNameAddress != ComputerNameAddress.BuiltInWiredFirst, "Nom d'après " + options.ComputerNameAddress switch
            {
                ComputerNameAddress.BuiltInWiredOnly => "la carte filaire intégrée seulement",
                ComputerNameAddress.AnyConnected => "n'importe quelle carte connectée",
                _ => "l'adresse principale de l'hôte FOG",
            });
            yield return Statement(options.ComputerNameFallback == ComputerNameFallback.None, options.ComputerNameMode == ComputerNameMode.Prompt ? "Sans nom calculé, aucun nom n'est proposé" : domain.Mode == DomainJoinMode.PostSetup ? "Sans nom calculé, le poste n'est ni renommé ni joint au domaine" : "Sans nom calculé, le poste n'est pas renommé");
        }

        yield return List("Adresses ignorées pour le nom", options.ComputerNameIgnoredAddresses);
        yield return List("Comptes locaux", options.LocalAccounts.Select(a => a.Name + (a.IsAdministrator ? " (administrateur)" : " (utilisateur)")));
        yield return Statement(options.EnableBuiltInAdministrator, "Compte Administrateur intégré activé");
        yield return Statement(options.AutoLogon.Enabled, $"Ouverture de session automatique : {options.AutoLogon.Username} ({Number(options.AutoLogon.LogonCount)} fois)");
        yield return Statement(options.EnableRemoteDesktop, "Bureau à distance activé");
        yield return Statement(options.BypassNetworkRequirement, "Installation possible sans Internet");
        yield return Statement(options.CopyProfile, "Profil Administrateur copié dans le profil par défaut");
        yield return Value("Propriétaire", options.RegisteredOwner);
        yield return Value("Organisation", options.RegisteredOrganization);
        yield return Statement(options.DisableUac, "Contrôle de compte d'utilisateur (UAC) désactivé");
        yield return Commands("Commandes de Windows PE", options.WinPECommands);
        yield return Commands("Commandes de la passe specialize", options.SpecializeCommands);
        yield return Commands("Commandes de première ouverture de session", options.FirstLogonCommands);
        yield return List("Fragments XML", options.Fragments.Where(f => f.Enabled).Select(f => $"{f.Name} ({f.Pass})"));
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeDomain(DomainJoinOptions options)
    {
        switch (options.Mode)
        {
            case DomainJoinMode.None:
                yield break;
            case DomainJoinMode.Workgroup:
                yield return Value("Groupe de travail", options.Workgroup);
                yield break;
            case DomainJoinMode.OfflineBlob:
                yield return Value("Jonction hors ligne avec le fichier", options.OfflineBlobFile);
                break;
            default:
                var method = options.Mode switch
                {
                    DomainJoinMode.Unattend => "par le fichier de réponses",
                    DomainJoinMode.FogClient => "par le client FOG",
                    _ => "après l'installation",
                };
                yield return Statement(true, $"Jonction {method}{(string.IsNullOrWhiteSpace(options.Domain) ? string.Empty : $" : {options.Domain}")}");
                break;
        }

        yield return Value("Unité d'organisation", options.OrganizationalUnit);
        yield return Statement(options.CheckExistingAccount, "Pas de jonction sur le compte d'un autre ordinateur");
        yield return List("Administrateurs locaux ajoutés", options.LocalAdministrators);
    }

    private static IEnumerable<PresetSummaryGroup?> DescribePostSetup(Preset preset)
    {
        var options = preset.PostSetup;
        yield return List("Logiciels", options.Software.Where(s => s.Enabled).OrderBy(s => s.Order).Select(s =>
            $"{s.Name} — {SoftwareSource(s)}{Suffix(s.Snapin == SoftwareSnapin.Only ? PostSetupPhase.SetupComplete : s.Phase, s.Conditions, s.RestartAfter, s.Embed, s.Snapin == SoftwareSnapin.Only)}"));
        yield return List("Scripts", options.Scripts.Where(s => s.Enabled).OrderBy(s => s.Order).Select(s =>
            $"{s.Name} — {(string.IsNullOrWhiteSpace(s.Path) ? "contenu du preset" : s.Path)}{Suffix(s.Phase, s.Conditions, s.RestartAfter)}"));
        yield return Statement(
            options.Launch != PostSetupLaunch.Automatic || options.Software.Any(s => s.Enabled) || options.Scripts.Any(s => s.Enabled)
                || DomainPlanner.EffectiveJoin(preset.Unattend, preset.Domain).Mode == DomainJoinMode.PostSetup || preset.Deployment.Fog is { Enabled: true, InstallClient: true },
            $"Lancement : {PostSetupTriggers.Label(options.Launch)}");
        yield return Statement(options.RebootWhenDone, "Redémarrage à la fin de la post-installation");
        if (options.Report is { Enabled: true } report)
        {
            var targets = new[] { report.SendToFog && preset.Deployment.Fog.Enabled ? "FOG" : null, string.IsNullOrWhiteSpace(report.Folder) ? null : report.Folder.Trim() }.OfType<string>().ToList();
            yield return Statement(true, $"Rapport de chaque ordinateur{(targets.Count == 0 ? string.Empty : " vers " + string.Join(" et ", targets))}{(report.EveryStartup ? ", refait à chaque démarrage" : string.Empty)}{(report.Compare ? ", comparé au preset" : string.Empty)}");
            yield return List("Périphériques sans effet sur le verdict", report.IgnoredDevices);
        }
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeBootImage(BootImageOptions options)
    {
        if (options.Enabled)
        {
            var images = new[] { options.ProcessWinPE ? "Windows PE (index 1)" : null, options.ProcessSetup ? "programme d'installation (index 2)" : null }.OfType<string>().ToList();
            yield return Statement(images.Count > 0, "boot.wim traité : " + string.Join(", ", images));
            yield return Statement(options.BypassHardwareRequirements && options.ProcessSetup, "Contournement des vérifications matérielles dans le programme d'installation");
        }

        yield return Statement(options.ServiceWinRE, "Environnement de récupération (Winre.wim) traité");
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeOutput(OutputOptions options)
    {
        yield return Statement(options.RebuildImage, $"Image réexportée, compression {CompressionLabel(options.Compression)}");
        yield return Statement(options.RemoveOtherEditions, "Éditions non traitées supprimées");
        yield return List("Éditions renommées", options.Renames.Select(r => $"index {Number(r.Index)} : {r.Name}"));
        yield return Statement(options.SplitImage, $"Image découpée en fichiers de {Number(options.SplitSizeMb)} Mo au plus");
        yield return Statement(options.CreateIso, $"ISO créée : {options.IsoPath ?? @"{workspace}\Output\<preset>.iso"} (étiquette {options.IsoLabel})");
        yield return Statement(options.VirtualDisk.Enabled, $"Disque virtuel créé : {options.VirtualDisk.Path ?? "dossier de sortie"} ({Number(options.VirtualDisk.SizeGb)} Go)");
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeFog(Preset preset, FogOptions options)
    {
        if (!options.Enabled)
        {
            yield break;
        }

        yield return Value("Serveur", options.ServerUrl);
        yield return Value("Image", options.ImageName);
        yield return Statement(options.InstallClient, options.ClientKind == FogClientKind.Agent ? "Agent FOG installé dans l'image" : "Client FOG historique installé dans l'image");
        yield return Statement(preset.System == PresetSystem.Windows && options.GenerateCaptureKit, "Kit de capture");
        yield return Statement(options.GenerateIpxeMenu, "Menu iPXE");
        yield return Statement(options.GenerateSnapins, "Snapins");
        if (options.Publish is { Enabled: true } publish)
        {
            var items = new[]
            {
                publish.CreateImage ? "image" : null,
                publish.UploadSnapins ? "snapins" : null,
                publish.UploadWinPE ? "WinPE" : null,
                publish.ActiveDirectoryDefaults ? "réglages Active Directory" : null,
                publish.Groups.Count > 0 ? "groupes " + string.Join(", ", publish.Groups) : null,
                FogTargetDisk.From(publish.TargetDisk) is { } disk ? "disque des postes : " + disk.Text : null,
            }.OfType<string>().ToList();
            yield return Statement(true, "Publication sur le serveur à la fin de la construction" + (items.Count == 0 ? string.Empty : " : " + string.Join(", ", items)));
        }

        yield return Statement(preset.System == PresetSystem.Linux && options.LinuxHostName, "Nom du poste donné par FOG au système Linux");
        yield return Statement(preset is { System: PresetSystem.Linux, PostSetup.Report: { Enabled: true, SendToFog: true } }, "Rapport de chaque ordinateur vers FOG");
        yield return Statement(options.Capture.Enabled, FogDirectImagePlanner.Method(preset) == FogCaptureMethod.Direct ? "Image FOG faite et envoyée à la fin de la construction" : "Capture automatique par une machine virtuelle");
        yield return Statement(options.Registration.Enabled, $"Inscription des postes inconnus : {options.Registration.NameMask}{(options.Registration.DeployImmediately ? ", déploiement immédiat" : string.Empty)}");
        if (options.Registration is { Enabled: true, Plugin: { Enabled: true } plugin })
        {
            yield return Statement(true, $"Extension d'inscription sur le serveur FOG{(plugin.JoinDomain && preset.Domain.Mode == DomainJoinMode.FogClient ? ", avec le domaine" : string.Empty)}");
            yield return Value("Disque principal des postes inscrits", plugin.PrimaryDisk);
        }

        yield return Statement(options.Registration is { Enabled: true, SmbiosIdentity: not null }, $"Reconnaissance des postes par leur firmware : {options.Registration.SmbiosIdentity?.ToString().ToLowerInvariant()}");
        yield return Statement(options.Menu.Enabled, "Menu PXE réglé");
        yield return options.ModelDrivers.Enabled ? List("Pilotes par modèle", options.ModelDrivers.Models.Where(m => m.Enabled).Select(m => $"{m.Model} — {(m.Pack is { } pack ? "pack " + PackName(pack) : m.Path)}")) : null;
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeWds(WdsOptions options)
    {
        if (!options.Enabled)
        {
            yield break;
        }

        yield return Value("Serveur", string.IsNullOrWhiteSpace(options.Server) ? "serveur local" : options.Server);
        yield return Statement(options.ImportInstallImage, $"Image d'installation importée dans le groupe {options.ImageGroup}{DescribeAnswerFile(options)}");
        yield return Statement(options.ImportBootImage, "Image de démarrage importée");
        yield return Statement(options.ConfigureClientUnattend, "Mode « mains libres » configuré");
        yield return Statement(true, options.RunImport ? "Import exécuté à la fin de la construction" : "Scripts d'import produits, sans exécution");
    }

    private static string DescribeAnswerFile(WdsOptions options) => options switch
    {
        { AttachUnattend: false } => string.Empty,
        { AttachUnattendSecrets: true } => ", avec son fichier de réponses, mots de passe compris",
        _ => ", avec son fichier de réponses",
    };

    private static IEnumerable<PresetSummaryGroup?> DescribeUpgrade(UpgradeOptions options)
    {
        if (!options.Enabled && string.IsNullOrWhiteSpace(options.Media))
        {
            yield break;
        }

        yield return Statement(options.Enabled, "Snapin FOG à lancer sur les ordinateurs choisis");
        yield return Value("Support", options.Media);
        yield return Statement(options.ApplyPreset, options.ApplyToUsers ? "Preset appliqué au nouveau Windows, comptes existants compris" : "Preset appliqué au nouveau Windows");
        yield return Statement(options.AllowUnsupportedHardware, "Ordinateurs non pris en charge acceptés");
        yield return Statement(options.IgnoreWarnings, "Avertissements de Setup ignorés");
        yield return Statement(options.Downloads != UpgradeDownloads.Enable, options.Downloads switch
        {
            UpgradeDownloads.Disable => "Sans rien télécharger",
            UpgradeDownloads.NoDrivers => "Sans télécharger de pilotes",
            UpgradeDownloads.NoLcu => "Sans télécharger la mise à jour cumulative",
            _ => "Sans télécharger pilotes ni mise à jour cumulative",
        });
        yield return Statement(options.BitLocker != UpgradeBitLocker.TryKeepActive, options.BitLocker == UpgradeBitLocker.AlwaysSuspend ? "BitLocker suspendu" : "BitLocker gardé, quitte à échouer");
        yield return Value("Arguments de Setup", options.Arguments);
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeNetwork(NetworkDeployOptions options)
    {
        if (!options.Enabled)
        {
            yield break;
        }

        yield return Value("Partage", options.SharePath);
        yield return Statement(true, $"Disque effacé et partitionné : {TargetDiskText.Describe(options.TargetDisk, options.DiskId)}, {DiskLayoutLabel(options.DiskLayout)}{(options.ConfirmBeforeWipe ? ", après confirmation" : ", sans confirmation")}");
        yield return Statement(options.CollectHardware, "Matériel de chaque poste relevé avant l'installation");
        yield return Statement(options.PublishToShare, "Kit publié sur le partage à la fin de la construction");
    }

    private static IEnumerable<PresetSummaryGroup?> DescribePxe(PxeOptions options)
    {
        yield return Statement(options.Linux.Enabled, "Installation par le réseau");
        var dhcp = options.DhcpServers & ~DhcpServerKinds.Wds;
        yield return Statement(options.Enabled && dhcp != DhcpServerKinds.None, $"Configurations DHCP produites : {dhcp}");
        yield return Statement(options.Enabled && options.DhcpServers.HasFlag(DhcpServerKinds.Wds), "iPXE servi par WDS" + (options.Wds.Iis ? ", fichiers publiés par IIS" : string.Empty));
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeAdditions(AdditionOptions options)
    {
        yield return List("Certificats", options.Certificates.Where(c => c.Enabled).Select(c => c.Path));
        yield return List("Réseaux Wi-Fi", options.WifiProfiles.Where(w => w.Enabled).Select(w => string.IsNullOrWhiteSpace(w.ProfileFile) ? w.Ssid : w.ProfileFile));
        yield return List("Cartes réseau", options.NetworkAdapters.Where(a => a.Enabled).Select(Adapter));
        yield return List("Proxy", Proxy(options.Proxy));
        yield return List("Lecteurs réseau", options.NetworkDrives.Where(d => d.Enabled).Select(d => $"{d.Letter.Trim().TrimEnd(':').ToUpperInvariant()}: {d.Path}"));
        yield return List("Fichier hosts", options.Hosts.Where(h => h.Enabled).Select(h => $"{h.Address} {string.Join(' ', h.Names)}"));
        yield return List("Règles de pare-feu", options.FirewallRules.Where(r => r.Enabled).Select(r => r.Name));
        yield return List("Variables d'environnement", options.EnvironmentVariables.Where(v => v.Enabled).Select(v => v.Name));
        yield return List("Services ajoutés", options.Services.Where(s => s.Enabled).Select(s => s.Name));
        yield return List("Tâches planifiées ajoutées", options.Tasks.Where(t => t.Enabled).Select(t => string.IsNullOrWhiteSpace(t.Name) ? t.XmlFile ?? string.Empty : t.Name));
        yield return List("Raccourcis", options.Shortcuts.Where(s => s.Enabled).Select(s => s.Name));
        yield return List("Polices", options.Fonts);
        yield return List("Imprimantes", options.Printers.Where(p => p.Enabled).Select(p => p.Name));
        yield return List("Stratégies de groupe", options.Policies.Where(p => p.Enabled).Select(p => p.Path));
        var power = options.Power;
        yield return Statement(
            power.Plan != PowerPlanKind.Keep || !string.IsNullOrWhiteSpace(power.PlanFile) || power.Hibernate is not null
            || (power.DisplayTimeoutAc ?? power.DisplayTimeoutDc ?? power.SleepTimeoutAc ?? power.SleepTimeoutDc) is not null,
            "Alimentation réglée");
    }

    private static IEnumerable<string> Proxy(ProxyAddition item)
    {
        var servers = new[] { item.Server, item.AutoConfigUrl }.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!).ToList();
        return servers.Count == 0
            ? []
            : [.. servers, .. item.Exceptions.Select(e => "sans proxy : " + e), .. item.Scope == ProxyScope.NewAccounts ? ["nouveaux comptes seulement"] : Array.Empty<string>()];
    }

    /// <summary>« Ethernet : 192.168.1.10/24 (PC-01) ».</summary>
    private static string Adapter(NetworkAdapterAddition item)
    {
        var addresses = item.Addresses.Count > 0 ? string.Join(", ", item.Addresses) : item.Dhcp ? "adresse automatique" : "aucune adresse";
        return $"{(string.IsNullOrWhiteSpace(item.Match) ? "Première carte connectée" : item.Match.Trim())} : {addresses}{(item.Computers.Count > 0 ? $" ({string.Join(", ", item.Computers)})" : string.Empty)}";
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeMedia(MediaOptions options)
    {
        yield return List("Éléments ajoutés au support", options.Files.Where(f => f.Enabled).Select(f => $"{f.Source} -> {f.Destination}"));
        yield return List("Éléments supprimés du support", options.RemovePaths);
        yield return Statement(options.EditionConfig is not null, $"ei.cfg : {(string.IsNullOrWhiteSpace(options.EditionConfig?.EditionId) ? "édition non imposée" : options.EditionConfig.EditionId)}");
        yield return Statement(!string.IsNullOrWhiteSpace(options.SetupProductKey), "Clé de produit du programme d'installation (PID.txt)");
    }

    private static string StageLabel(BuildStage stage) => stage switch
    {
        BuildStage.BeforeBuild => "avant la construction",
        BuildStage.SourceReady => "avant le montage",
        BuildStage.ImageMounted => "image montée",
        BuildStage.RegistryLoaded => "ruches chargées",
        BuildStage.BeforeUnmount => "avant le démontage",
        BuildStage.WinREMounted => "Winre.wim monté",
        BuildStage.WinPEMounted => "Windows PE monté",
        BuildStage.SetupMounted => "programme d'installation monté",
        BuildStage.MediaReady => "avant l'ISO",
        _ => "après la construction",
    };

    /// <summary>« motif — noms du catalogue ».</summary>
    private static string WithName(ComponentKind kind, string pattern)
    {
        const int shown = 3;
        var names = CatalogMatcher.FindEntries(ComponentCatalogs.EntriesFor(kind), pattern).Select(e => e.Name).ToList();
        return names.Count == 0
            ? pattern
            : $"{pattern} — {string.Join(", ", names.Take(shown))}{(names.Count > shown ? $" et {names.Count - shown} autre(s)" : string.Empty)}";
    }

    private static string DescribeOperation(RegistryOperation operation)
    {
        var target = string.IsNullOrEmpty(operation.Name) ? operation.Key : $@"{operation.Key}\{operation.Name}";
        return operation.Kind switch
        {
            RegistryOperationKind.DeleteValue => $"suppression de la valeur {target}",
            RegistryOperationKind.DeleteKey => $"suppression de la clé {operation.Key}",
            RegistryOperationKind.CreateKey => $"création de la clé {operation.Key}",
            _ => $"{target} = {(operation.Sensitive || (SecretMasker.IsSensitiveName(operation.Name) && operation.Type is not (RegistryValueType.DWord or RegistryValueType.QWord)) ? SecretMasker.Mask : Shorten(operation.Data))} ({operation.Type})",
        };
    }

    /// <summary>Constructeur et modèle d'un pack ; à défaut, ses identifiants ou son adresse.</summary>
    private static string PackName(DriverPackReference pack)
    {
        var name = string.Join(' ', new[] { pack.Manufacturer, pack.Model }.Where(t => !string.IsNullOrWhiteSpace(t)));
        return name.Length > 0 ? name : pack.Identifiers.Count > 0 ? string.Join(", ", pack.Identifiers) : pack.Address ?? string.Empty;
    }

    private static string Shorten(string? value)
    {
        var line = (value ?? string.Empty).ReplaceLineEndings(" | ");
        return line.Length > 80 ? line[..77] + "..." : line;
    }

    private static string SoftwareSource(SoftwareItem item) => item.Kind switch
    {
        SoftwareKind.Winget => $"winget {item.PackageId}",
        SoftwareKind.Chocolatey => $"Chocolatey {item.PackageId}",
        SoftwareKind.Command => "commande",
        SoftwareKind.Registry when string.IsNullOrWhiteSpace(item.Source) => "fichier .reg",
        _ => string.IsNullOrWhiteSpace(item.Source) ? item.Kind.ToString() : item.Source,
    };

    private static string Suffix(PostSetupPhase phase, DeploymentConditions? conditions, RestartBehavior restart, bool embedded = false, bool snapinOnly = false)
    {
        string?[] parts =
        [
            phase switch
            {
                PostSetupPhase.FirstLogon => "première ouverture de session",
                PostSetupPhase.EveryUserFirstLogon => "première ouverture de session de chaque utilisateur",
                _ => null,
            },
            snapinOnly ? "snapin FOG seulement" : null,
            embedded ? "récupéré pendant la construction" : null,
            conditions is { IsEmpty: false } ? "sous conditions" : null,
            restart switch
            {
                RestartBehavior.Always => "suivi d'un redémarrage",
                RestartBehavior.WhenRequested => "suivi d'un redémarrage s'il le demande",
                _ => null,
            },
        ];
        var used = parts.OfType<string>().ToList();
        return used.Count == 0 ? string.Empty : $" ({string.Join(", ", used)})";
    }

    private static string Targets(ImageTargets targets)
    {
        if (targets == ImageTargets.Install)
        {
            return string.Empty;
        }

        var names = new List<string>();
        Add(ImageTargets.Install, "installation");
        Add(ImageTargets.WinRE, "récupération");
        Add(ImageTargets.BootWinPE, "boot.wim Windows PE");
        Add(ImageTargets.BootSetup, "boot.wim installation");
        return names.Count == 0 ? " (aucune image)" : $" ({string.Join(", ", names)})";

        void Add(ImageTargets target, string name)
        {
            if (targets.HasFlag(target))
            {
                names.Add(name);
            }
        }
    }

    private static string DiskLayoutLabel(DiskLayoutKind layout) => layout switch
    {
        DiskLayoutKind.UefiGpt => "UEFI/GPT",
        DiskLayoutKind.UefiGptWithRecovery => "UEFI/GPT avec partition de récupération",
        DiskLayoutKind.BiosMbr => "BIOS/MBR",
        DiskLayoutKind.BiosMbrWithRecovery => "BIOS/MBR avec partition de récupération",
        _ => "aucun",
    };

    private static string CompressionLabel(CompressionKind compression) => compression switch
    {
        CompressionKind.None => "aucune",
        CompressionKind.Fast => "rapide",
        CompressionKind.Maximum => "maximale (WIM)",
        CompressionKind.Recovery => "récupération (ESD)",
        _ => compression.ToString(),
    };

    private static PresetSummaryGroup? Commands(string title, IReadOnlyCollection<UnattendCommand> commands) =>
        List(title, commands.Where(c => c.Enabled).OrderBy(c => c.Order).Select((c, i) => string.IsNullOrWhiteSpace(c.Description) ? $"commande {Number(i + 1)}" : c.Description));

    private static PresetSummaryGroup? List(string title, IEnumerable<string> items)
    {
        var list = items.Where(i => !string.IsNullOrWhiteSpace(i)).ToList();
        return list.Count == 0 ? null : new PresetSummaryGroup(title, list);
    }

    private static PresetSummaryGroup? Statement(bool active, string text) => active ? new PresetSummaryGroup(text, []) : null;

    private static PresetSummaryGroup? Value(string label, string? value) => Statement(!string.IsNullOrWhiteSpace(value), $"{label} : {value}");

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}

using Ntlike.App.Services.Linux;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Linux;
using Ntlike.Core.Presets;
using Ntlike.Core.Trials;

namespace Ntlike.App.Services.Finish;

/// <summary>Ce que le preset fera dans un domaine, et la page où le modifier.</summary>
/// <param name="Page">Page du domaine.</param>
/// <param name="Text">Résumé d'une phrase (« 3 applications supprimées »).</param>
public sealed record PresetSummaryLine(IssuePage Page, string Text);

/// <summary>Résumé d'un preset, dans l'ordre des pages ; les domaines sans réglage n'apparaissent pas.</summary>
public static class PresetSummary
{
    public static IReadOnlyList<PresetSummaryLine> Describe(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var lines = new List<PresetSummaryLine>();

        void Add(IssuePage page, params string?[] parts)
        {
            var text = string.Join(", ", parts.Where(p => !string.IsNullOrEmpty(p)));
            if (text.Length > 0)
            {
                lines.Add(new PresetSummaryLine(page, char.ToUpperInvariant(text[0]) + text[1..]));
            }
        }

        void AddFog()
        {
            var fog = preset.Deployment.Fog;
            Add(
                IssuePages.Fog,
                fog.Enabled ? "préparation pour FOG" : null,
                fog is { Enabled: true, InstallClient: true } ? "client FOG installé" : null,
                fog is { Enabled: true, Publish.Enabled: true } ? "publication sur le serveur" : null,
                fog is { Enabled: true, Menu.Enabled: true } ? "réglages du menu PXE" : null,
                fog is { Enabled: true, Registration.Enabled: true } ? "inscription automatique" : null,
                fog is { Enabled: true, Registration: { Enabled: true, Plugin.Enabled: true } } ? "extension d'inscription" : null,
                fog is { Enabled: true, ModelDrivers.Enabled: true } ? "pilotes par modèle" : null,
                fog is { Enabled: true, Capture.Enabled: true } ? FogDirectImagePlanner.Method(preset) == FogCaptureMethod.Direct ? "image FOG" : "capture automatique" : null,
                preset is { System: PresetSystem.Linux, PostSetup.Report: { Enabled: true, SendToFog: true }, Deployment.Fog.Enabled: true } ? "rapport de chaque ordinateur" : null);
        }

        void AddTrial() => Add(
            IssuePages.Trial,
            [
                .. preset.Trial.Scenarios.Distinct().Select((s, i) => i == 0 ? "essai : " + TrialText.Name(s).ToLowerInvariant() : TrialText.Name(s).ToLowerInvariant()),
                Count(preset.Trial.IgnoredChecks.Count, "contrôle ignoré", "contrôles ignorés"),
            ]);

        if (preset.System == PresetSystem.Linux)
        {
            foreach (var module in LinuxModules.All)
            {
                Add(LinuxPages.Find(module.Section) ?? IssuePages.Home, [.. module.Describe(preset.Linux)]);
            }

            AddFog();
            AddTrial();
            Add(IssuePages.Pxe, preset.Deployment.Pxe.Linux.Enabled ? "installation par le réseau" : null, Dhcp(preset.Deployment.Pxe), Wds(preset.Deployment.Pxe));
            return lines;
        }

        var components = preset.Components;
        var additions = preset.Additions;
        Add(
            IssuePages.Components,
            Count(Filled(components.RemoveBundles), "ensemble supprimé", "ensembles supprimés"),
            Count(Filled(components.RemoveAppx) + Filled(components.RemoveSystemApps), "application supprimée", "applications supprimées"),
            Count(Filled(components.RemoveCapabilities), "capacité supprimée", "capacités supprimées"),
            Count(Filled(components.RemovePackages), "paquet supprimé", "paquets supprimés"),
            components.UnhidePackages ? "paquets masqués rendus supprimables" : null,
            components.TrimComponentStore ? "magasin de composants réduit" : null,
            components.CleanApps ? "anciennes versions d'applications supprimées" : null,
            components.RemoveAgain ? "retraits refaits après une mise à jour" : null,
            components.BlockAppsReturn ? "retour des applications bloqué" : null,
            Count(Filled(components.Protect), "fonction protégée", "fonctions protégées"),
            components.Level is RemovalLevel.Unlimited ? null : "limite : " + EffectiveRemovals.LabelOf(components.Level));
        Add(
            IssuePages.Tasks,
            Count(Filled(components.RemoveTasks), "tâche supprimée", "tâches supprimées"),
            Count(Filled(components.DisableTasks), "tâche désactivée", "tâches désactivées"),
            Count(Filled(components.EnableTasks), "tâche activée", "tâches activées"),
            Count(additions.Tasks.Count(t => t is { Enabled: true }), "tâche ajoutée", "tâches ajoutées"));
        Add(
            IssuePages.Files,
            Count(Filled(components.RemovePaths), "fichier ou dossier supprimé", "fichiers ou dossiers supprimés"),
            Count(preset.Settings.Files.Count(f => f is { Enabled: true }), "copie de fichiers", "copies de fichiers"),
            HasText(preset.Settings.OemFolder) ? "dossier $OEM$" : null);

        var updates = preset.Updates;
        Add(
            IssuePages.Updates,
            Count(updates.Packages.Count(u => u is { Enabled: true }), "mise à jour intégrée", "mises à jour intégrées"),
            updates.Online is { Enabled: true } online ? string.IsNullOrWhiteSpace(online.Build) ? "dernières mises à jour en ligne" : $"mises à jour en ligne jusqu'à {online.Build.Trim()}" : null,
            updates.ResetBase
                ? "nettoyage du magasin de composants avec /ResetBase"
                : updates.StartComponentCleanup ? "nettoyage du magasin de composants" : null,
            updates.ResetBaseAtFirstStart ? "/ResetBase au premier démarrage" : null,
            updates.Defender is { InImage: true } or { AtFirstStart: true } ? "Microsoft Defender à jour" : null,
            Count(updates.Components?.Count ?? 0, "composant ajouté", "composants ajoutés"));

        var drivers = preset.Drivers;
        Add(
            IssuePages.Drivers,
            Count(drivers.Sources.Count(s => s is { Enabled: true }), "source de pilotes ajoutée", "sources de pilotes ajoutées"),
            Count(drivers.Packs.Count(p => p is { Enabled: true }), "pack de pilotes ajouté", "packs de pilotes ajoutés"),
            Count(Filled(drivers.Hardware), "liste de matériel à couvrir", "listes de matériel à couvrir"),
            Count(Filled(drivers.RemoveDrivers) + Filled(drivers.RemoveInboxDrivers), "pilote retiré", "pilotes retirés"));

        var features = preset.Features;
        Add(
            IssuePages.Features,
            Count(Filled(features.EnableFeatures), "fonctionnalité activée", "fonctionnalités activées"),
            Count(Filled(components.DisableFeatures), "fonctionnalité désactivée", "fonctionnalités désactivées"),
            features.StartSysmon ? "Sysmon démarré" : null);
        var languages = preset.Languages;
        Add(
            IssuePages.Languages,
            Count(Filled(languages.Add), "langue ajoutée", "langues ajoutées"),
            Filled(languages.Remove) > 0 ? "langues retirées" : null,
            HasText(languages.Default) ? "par défaut " + languages.Default : null,
            languages.Layout == LanguageLayout.ImagePerLanguage ? "une édition par langue" : null,
            Count(Filled(languages.Sources), "source de langues", "sources de langues"));
        Add(
            IssuePages.Additions,
            Count(Filled(features.AddCapabilities), "capacité ajoutée", "capacités ajoutées"),
            Count(features.AddAppx.Count(a => a is { Enabled: true }), "application ajoutée", "applications ajoutées"));
        Add(
            IssuePages.Software,
            Count(preset.PostSetup.Software.Count(s => s is { Enabled: true } and not { Snapin: SoftwareSnapin.Only }), "logiciel installé", "logiciels installés"),
            Count(preset.PostSetup.Software.Count(s => s is { Enabled: true, Snapin: SoftwareSnapin.Only }), "logiciel en snapin seulement", "logiciels en snapin seulement"));

        var registry = preset.Registry;
        Add(IssuePages.Tweaks, Count(Filled(registry.Tweaks), "réglage appliqué", "réglages appliqués"));
        Add(
            IssuePages.Services,
            Count(preset.Services.Changes.Count(c => HasText(c?.Name)), "service modifié", "services modifiés"),
            Count(Filled(preset.Services.Remove), "service supprimé", "services supprimés"),
            Count(preset.Services.RemoveDependencies.Where(r => HasText(r?.Name)).Sum(r => Math.Max(1, r.Dependencies.Count)), "dépendance retirée", "dépendances retirées"),
            Count(additions.Services.Count(s => s is { Enabled: true }), "service ajouté", "services ajoutés"));
        Add(
            IssuePages.Registry,
            Count(Filled(registry.RegFiles), "fichier .reg importé", "fichiers .reg importés"),
            Count(registry.Operations.Count(o => o is not null), "opération de registre", "opérations de registre"));
        Add(IssuePages.Settings, DescribeSettings(preset.Settings, additions.Power));

        var appearance = preset.Settings.Appearance;
        Add(
            IssuePages.Desktop,
            HasText(appearance.Wallpaper) ? "fond d'écran" : null,
            HasText(appearance.LockScreen) ? "écran de verrouillage" : null,
            HasText(appearance.UserPicture) ? "image de compte" : null,
            Count(additions.Shortcuts.Count(s => s is { Enabled: true }), "raccourci", "raccourcis"),
            Count(Filled(additions.Fonts), "source de polices", "sources de polices"));
        Add(
            IssuePages.Network,
            Count(additions.Certificates.Count(c => c is { Enabled: true }), "certificat", "certificats"),
            Count(additions.WifiProfiles.Count(w => w is { Enabled: true }), "réseau Wi-Fi", "réseaux Wi-Fi"),
            Count(additions.NetworkAdapters.Count(a => a is { Enabled: true }), "carte réseau", "cartes réseau"),
            HasText(additions.Proxy.Server) || HasText(additions.Proxy.AutoConfigUrl) ? "proxy" : null,
            Count(additions.NetworkDrives.Count(d => d is { Enabled: true }), "lecteur réseau", "lecteurs réseau"),
            Count(additions.FirewallRules.Count(r => r is { Enabled: true }), "règle de pare-feu", "règles de pare-feu"),
            Count(additions.Hosts.Count(h => h is { Enabled: true }), "ligne hosts", "lignes hosts"),
            Count(additions.EnvironmentVariables.Count(v => v is { Enabled: true }), "variable", "variables"),
            Count(additions.Printers.Count(p => p is { Enabled: true }), "imprimante", "imprimantes"),
            Count(additions.Policies.Count(p => p is { Enabled: true }), "stratégie", "stratégies"));

        var unattend = preset.Unattend;
        if (unattend.Enabled)
        {
            Add(
                IssuePages.Unattend,
                string.IsNullOrWhiteSpace(unattend.CustomAnswerFile) ? "fichier de réponses généré" : "fichier de réponses personnalisé",
                unattend.WriteToMedia ? "écrit sur le support" : null,
                unattend.EmbedInImage ? "intégré à l'image" : null,
                Count(unattend.LocalAccounts.Count(a => a is not null), "compte local", "comptes locaux"));
        }

        Add(IssuePages.Unattend, unattend.RemoveExisting ? "ancien fichier de réponses de l'image supprimé" : null);

        Add(IssuePages.Domain, DescribeDomain(preset.Domain));
        Add(IssuePages.PostSetup, Count(preset.PostSetup.Scripts.Count(s => s is { Enabled: true }), "script exécuté sur le poste", "scripts exécutés sur le poste"), preset.PostSetup.Report.Enabled ? "rapport de chaque ordinateur" : null);

        Add(
            IssuePages.SecureBoot,
            preset.SecureBoot.Deploy2023 ? "certificats 2023 installés" : null,
            preset.SecureBoot.Revoke2011 ? "2011 révoqué" : null,
            preset.SecureBoot.ApplySvn ? "SVN appliqué" : null);

        Add(IssuePages.Commands, Count(preset.Commands.Count(c => c is { Enabled: true }), "commande", "commandes"));

        var deployment = preset.Deployment;
        AddFog();
        Add(IssuePages.Pxe, Dhcp(deployment.Pxe), Wds(deployment.Pxe));
        Add(IssuePages.Wds, deployment.Wds.Enabled ? deployment.Wds.RunImport ? "importation dans WDS" : "scripts d'importation WDS" : null);
        Add(IssuePages.NetworkKit, deployment.Network.Enabled ? "kit de déploiement réseau" : null);
        Add(IssuePages.Installed, deployment.Upgrade.Enabled ? "mise à niveau sur place" : null);

        var boot = preset.BootImage;
        Add(
            IssuePages.BootImage,
            boot is { Enabled: true } && (boot.ProcessWinPE || boot.ProcessSetup) ? "image boot.wim modifiée" : null,
            boot.ServiceWinRE ? "Windows RE modifié" : null,
            boot is { Enabled: true, ProcessSetup: true, BypassHardwareRequirements: true } ? "exigences matérielles contournées" : null);
        var media = preset.Media;
        Add(
            IssuePages.Media,
            Count(media.Files.Count(f => f is { Enabled: true }), "élément ajouté au support", "éléments ajoutés au support"),
            Count(Filled(media.RemovePaths), "élément retiré du support", "éléments retirés du support"),
            media.EditionConfig is not null || HasText(media.SetupProductKey) ? "édition et clé du programme d'installation" : null);
        Add(IssuePages.Output, DescribeOutput(preset.Output));
        AddTrial();
        return lines;
    }

    private static string?[] DescribeSettings(SystemSettingsOptions settings, PowerOptions power)
    {
        var language = new[] { settings.AllIntl, settings.InputLocale, settings.SystemLocale, settings.UserLocale, settings.UILanguage };
        return
        [
            language.Any(HasText) ? "langue et clavier" : null,
            HasText(settings.TimeZone) ? "fuseau horaire" : null,
            HasText(settings.DefaultAppAssociations) ? "applications par défaut" : null,
            HasText(settings.StartLayout) || settings.StartFolders.Count > 0 ? "menu Démarrer" : null,
            settings.Oem is { } oem && new[] { oem.Manufacturer, oem.Model, oem.SupportUrl, oem.SupportPhone, oem.SupportHours, oem.SupportProvider, oem.SupportAppUrl, oem.LogoPath }.Any(HasText)
                ? "informations du fabricant"
                : null,
            HasText(settings.Edition) ? $"conversion en {settings.Edition}" : null,
            HasText(settings.ProductKey) ? "clé de produit" : null,
            power.Plan != PowerPlanKind.Keep || HasText(power.PlanFile) || power.Hibernate is not null
                || (power.DisplayTimeoutAc ?? power.DisplayTimeoutDc ?? power.SleepTimeoutAc ?? power.SleepTimeoutDc) is not null
                ? "alimentation"
                : null,
        ];
    }

    private static string? DescribeDomain(DomainJoinOptions domain) => domain.Mode switch
    {
        DomainJoinMode.None => null,
        DomainJoinMode.Workgroup => HasText(domain.Workgroup) ? $"groupe de travail {domain.Workgroup}" : "groupe de travail",
        DomainJoinMode.OfflineBlob => "jonction au domaine hors connexion",
        DomainJoinMode.FogClient => "jonction au domaine confiée au client FOG",
        _ => HasText(domain.Domain) ? $"jonction au domaine {domain.Domain}" : "jonction au domaine",
    };

    private static string?[] DescribeOutput(OutputOptions output)
    {
        var exported = output.RebuildImage || output.RemoveOtherEditions || output.Compression == CompressionKind.Recovery;
        return
        [
            output.Compression == CompressionKind.Recovery
                ? "image compressée en install.esd"
                : exported ? "image reconstruite" : "image non reconstruite",
            output.RemoveOtherEditions ? "autres éditions supprimées" : null,
            Count(output.Renames.Count(r => r is not null && (HasText(r.Name) || HasText(r.Description))), "édition renommée", "éditions renommées"),
            output.SplitImage && output.Compression != CompressionKind.Recovery ? "découpage en fichiers .swm" : null,
            output.CreateIso ? "création d'une ISO" : null,
            output.VirtualDisk.Enabled ? "création d'un disque virtuel" : null,
        ];
    }

    private static int Filled(IEnumerable<string> values) => values.Count(HasText);

    private static bool HasText(string? value) => !string.IsNullOrWhiteSpace(value);

    private static string? Count(int value, string singular, string plural) => value switch
    {
        0 => null,
        1 => "1 " + singular,
        _ => $"{value} {plural}",
    };

    private static string? Dhcp(PxeOptions pxe) => pxe.Enabled && (pxe.DhcpServers & ~DhcpServerKinds.Wds) != DhcpServerKinds.None ? "configuration DHCP" : null;

    private static string? Wds(PxeOptions pxe) => pxe.Enabled && pxe.DhcpServers.HasFlag(DhcpServerKinds.Wds) ? "iPXE par WDS" : null;
}

using Ntlike.Core.Presets;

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

        var components = preset.Components;
        Add(IssuePages.Apps, Count(Filled(components.RemoveAppx), "application supprimée", "applications supprimées"));
        Add(IssuePages.Capabilities, Count(Filled(components.RemoveCapabilities), "capacité supprimée", "capacités supprimées"));
        Add(
            IssuePages.Packages,
            Count(Filled(components.RemovePackages), "paquet supprimé", "paquets supprimés"),
            components.UnhidePackages ? "paquets masqués rendus supprimables" : null);
        Add(IssuePages.Files, Count(Filled(components.RemovePaths), "fichier ou dossier supprimé", "fichiers ou dossiers supprimés"));

        var updates = preset.Updates;
        Add(
            IssuePages.Updates,
            Count(updates.Packages.Count(u => u is { Enabled: true }), "mise à jour intégrée", "mises à jour intégrées"),
            updates.ResetBase
                ? "nettoyage du magasin de composants avec /ResetBase"
                : updates.StartComponentCleanup ? "nettoyage du magasin de composants" : null);

        var drivers = preset.Drivers;
        Add(
            IssuePages.Drivers,
            Count(drivers.Sources.Count(s => s is { Enabled: true }), "source de pilotes ajoutée", "sources de pilotes ajoutées"),
            Count(Filled(drivers.RemoveDrivers), "pilote retiré", "pilotes retirés"));

        var features = preset.Features;
        Add(
            IssuePages.Features,
            Count(Filled(features.EnableFeatures), "fonctionnalité activée", "fonctionnalités activées"),
            Count(Filled(components.DisableFeatures), "fonctionnalité désactivée", "fonctionnalités désactivées"));
        Add(
            IssuePages.Additions,
            Count(Filled(features.AddCapabilities), "capacité ajoutée", "capacités ajoutées"),
            Count(features.AddAppx.Count(a => a is { Enabled: true }), "application ajoutée", "applications ajoutées"));
        Add(IssuePages.Software, Count(preset.PostSetup.Software.Count(s => s is { Enabled: true }), "logiciel installé", "logiciels installés"));

        var registry = preset.Registry;
        Add(IssuePages.Tweaks, Count(Filled(registry.Tweaks), "réglage appliqué", "réglages appliqués"));
        Add(IssuePages.Services, Count(preset.Services.Changes.Count(c => !string.IsNullOrWhiteSpace(c?.Name)), "service modifié", "services modifiés"));
        Add(
            IssuePages.Registry,
            Count(Filled(registry.RegFiles), "fichier .reg importé", "fichiers .reg importés"),
            Count(registry.Operations.Count(o => o is not null), "opération de registre", "opérations de registre"));
        Add(IssuePages.Settings, DescribeSettings(preset.Settings));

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

        Add(IssuePages.Domain, DescribeDomain(preset.Domain));
        Add(IssuePages.PostSetup, Count(preset.PostSetup.Scripts.Count(s => s is { Enabled: true }), "script exécuté sur le poste", "scripts exécutés sur le poste"));

        var deployment = preset.Deployment;
        Add(
            IssuePages.Fog,
            deployment.Fog.Enabled ? "préparation pour FOG" : null,
            deployment.Fog is { Enabled: true, InstallClient: true } ? "client FOG installé" : null);
        Add(IssuePages.Wds, deployment.Wds.Enabled ? deployment.Wds.RunImport ? "importation dans WDS" : "scripts d'importation WDS" : null);
        Add(IssuePages.NetworkKit, deployment.Network.Enabled ? "kit de déploiement réseau" : null);

        var boot = preset.BootImage;
        Add(
            IssuePages.BootImage,
            boot is { Enabled: true } && (boot.ProcessWinPE || boot.ProcessSetup) ? "image boot.wim modifiée" : null,
            boot.ServiceWinRE ? "Windows RE modifié" : null,
            boot is { Enabled: true, ProcessSetup: true, BypassHardwareRequirements: true } ? "exigences matérielles contournées" : null);
        Add(IssuePages.Output, DescribeOutput(preset.Output));
        return lines;
    }

    private static string?[] DescribeSettings(SystemSettingsOptions settings)
    {
        var language = new[] { settings.AllIntl, settings.InputLocale, settings.SystemLocale, settings.UserLocale, settings.UILanguage };
        return
        [
            language.Any(HasText) ? "langue et clavier" : null,
            HasText(settings.TimeZone) ? "fuseau horaire" : null,
            HasText(settings.DefaultAppAssociations) ? "applications par défaut" : null,
            HasText(settings.StartLayout) ? "menu Démarrer" : null,
            settings.Oem is { } oem && new[] { oem.Manufacturer, oem.Model, oem.SupportUrl, oem.SupportPhone, oem.SupportHours, oem.LogoPath }.Any(HasText)
                ? "informations du fabricant"
                : null,
            Count(settings.Files.Count(f => f is { Enabled: true }), "copie de fichiers", "copies de fichiers"),
            HasText(settings.OemFolder) ? "dossier $OEM$" : null,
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
}

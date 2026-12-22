using System.ComponentModel;
using Ntlike.Cli.Planning;
using Ntlike.Core.Deployment;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Deploy;

/// <summary>Kit de capture, entrée de menu iPXE et snapins FOG, sans construction.</summary>
internal sealed class FogArtifactsCommand(IAnsiConsole console, ErrorConsole errors, DeploymentArtifacts generator)
    : ArtifactCommand<FogArtifactsCommand.Settings>(console, errors, generator)
{
    private const string CaptureKit = "capture-kit";
    private const string Ipxe = "ipxe";
    private const string Snapins = "snapins";

    internal sealed class Settings : ArtifactSettings
    {
        [CommandOption("--only <ARTEFACT>")]
        [Description("Artefact à générer : capture-kit, ipxe ou snapins ; option répétable. Par défaut : ceux que le preset active (deployment.fog).")]
        public string[] Only { get; set; } = [];

        public override ValidationResult Validate() =>
            Only.FirstOrDefault(o => o.Trim().ToLowerInvariant() is not (CaptureKit or Ipxe or Snapins)) is { } unknown
                ? ValidationResult.Error($"Artefact FOG inconnu : « {unknown} ». Valeurs : capture-kit, ipxe, snapins.")
                : base.Validate();
    }

    protected override ArtifactKind Kind => ArtifactKind.Fog;

    protected override void Configure(Settings settings, Preset preset, ICollection<string> notes)
    {
        var fog = preset.Deployment.Fog;
        if (!fog.Enabled)
        {
            notes.Add("L'intégration FOG n'est pas activée dans ce preset (deployment.fog.enabled) : ses réglages sont utilisés malgré tout.");
            fog.Enabled = true;
        }

        if (settings.Only.Length > 0)
        {
            var only = settings.Only.Select(o => o.Trim().ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
            fog.GenerateCaptureKit = only.Contains(CaptureKit);
            fog.GenerateIpxeMenu = only.Contains(Ipxe);
            fog.GenerateSnapins = only.Contains(Snapins);
        }

        if (!fog.GenerateCaptureKit && !fog.GenerateIpxeMenu && !fog.GenerateSnapins)
        {
            throw new CliException(
                ExitCodes.InvalidArguments,
                "Ce preset ne demande aucun artefact FOG (generateCaptureKit, generateIpxeMenu, generateSnapins).",
                "Indiquez --only capture-kit, --only ipxe ou --only snapins.");
        }
    }

    protected override IEnumerable<string> NextSteps(Settings settings, ArtifactSet artifacts, IReadOnlyList<ArtifactFile> files)
    {
        var fog = artifacts.Preset.Deployment.Fog;
        if (fog.GenerateCaptureKit)
        {
            yield return @"Capture : copier CaptureKit sur une clé USB ou un partage (jamais sur le disque à capturer), puis lancer "
                + DeploymentLayout.CaptureScriptFileName + @" sur la machine de référence (CaptureKit\README.md).";
        }

        if (fog.GenerateIpxeMenu)
        {
            yield return @"Menu iPXE : héberger le WinPE du kit réseau et créer l'entrée de menu dans FOG (Ipxe\README.md).";
        }

        if (fog.GenerateSnapins)
        {
            yield return @"Snapins : téléverser les paquets .zip dans FOG avec les champs de " + DeploymentLayout.SnapinManifestFileName + @" (Snapins\README.md).";
        }
    }
}

/// <summary>Scripts et fichiers de réponses WDS, sans construction.</summary>
internal sealed class WdsScriptsCommand(IAnsiConsole console, ErrorConsole errors, DeploymentArtifacts generator, IHostEnvironment host)
    : ArtifactCommand<WdsScriptsCommand.Settings>(console, errors, generator)
{
    internal sealed class Settings : ArtifactSettings
    {
        [CommandOption("--target-dir <DOSSIER>")]
        [Description("Dossier Windows où les fichiers seront utilisés, inscrit dans les scripts. Par défaut : le dossier de --output sous Windows, sinon celui d'une construction (C:\\NTLike\\Output\\WDS).")]
        public string? TargetDirectory { get; set; }

        public override ValidationResult Validate() => TargetDirectory is not null && !HostPaths.IsWindowsAbsolute(TargetDirectory.Trim())
            ? ValidationResult.Error("--target-dir attend un chemin Windows absolu (ex. D:\\NTLike\\WDS).")
            : base.Validate();
    }

    protected override ArtifactKind Kind => ArtifactKind.Wds;

    protected override void Configure(Settings settings, Preset preset, ICollection<string> notes)
    {
        var wds = preset.Deployment.Wds;
        if (!wds.Enabled)
        {
            notes.Add("L'intégration WDS n'est pas activée dans ce preset (deployment.wds.enabled) : ses réglages sont utilisés malgré tout.");
            wds.Enabled = true;
        }

        if (wds.RunImport)
        {
            notes.Add("L'import demandé par le preset (deployment.wds.runImport) n'est pas exécuté par cette commande : lancez les scripts vous-même.");
            wds.RunImport = false;
        }
    }

    protected override string InstalledDirectory(Settings settings, ArtifactSet artifacts, string directory) =>
        settings.TargetDirectory?.Trim() ?? (host.IsWindows && HostPaths.IsWindowsAbsolute(directory) ? directory : artifacts.Root);

    protected override IEnumerable<string> NextSteps(Settings settings, ArtifactSet artifacts, IReadOnlyList<ArtifactFile> files)
    {
        var directory = InstalledDirectory(settings, artifacts, HostPaths.ToAbsolute(settings.Output!));
        if (files.Any(f => f.RelativePath.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) && !HostPaths.ToAbsolute(settings.Output!).Equals(directory, StringComparison.OrdinalIgnoreCase))
        {
            yield return $"Copier les fichiers dans {directory} : les scripts y cherchent leurs fichiers de réponses (--target-dir pour un autre dossier).";
        }

        if (files.Any(f => f.RelativePath == DeploymentLayout.WdsInstallImageScriptFileName))
        {
            yield return $"Image importée par {DeploymentLayout.WdsInstallImageScriptFileName} : celle que produit « ntlike build » dans l'espace de travail ; paramètre -ImagePath pour une autre.";
        }

        yield return "Lancer les scripts dans Windows PowerShell 5.1, en administrateur, comme l'explique README.md.";
    }
}

/// <summary>Partage et scripts du kit de déploiement réseau, sans construction du WinPE.</summary>
internal sealed class NetworkKitCommand(IAnsiConsole console, ErrorConsole errors, DeploymentArtifacts generator)
    : ArtifactCommand<NetworkKitCommand.Settings>(console, errors, generator)
{
    internal sealed class Settings : ArtifactSettings
    {
    }

    protected override ArtifactKind Kind => ArtifactKind.NetworkKit;

    /// <summary>« KitImageSource = None » et « composants ignorés » : conséquences de <see cref="Configure"/>, pas du preset.</summary>
    protected override IReadOnlyCollection<string> HiddenIssueCodes => ["NTL-NET-008", "NTL-NET-009"];

    protected override void Configure(Settings settings, Preset preset, ICollection<string> notes)
    {
        var network = preset.Deployment.Network;
        if (!network.Enabled)
        {
            notes.Add("Le kit de déploiement réseau n'est pas activé dans ce preset (deployment.network.enabled) : ses réglages sont utilisés malgré tout.");
            network.Enabled = true;
        }

        if (network.StageImage)
        {
            // Une construction copie l'image produite sur le partage, sous son extension réelle : deploy.cmd doit l'y trouver.
            var relative = DeploymentLayout.ShareImageRelativePath(network);
            var extension = preset.Output.SplitImage ? ".swm" : preset.Output.Compression == CompressionKind.Recovery ? ".esd" : ".wim";
            if (!string.Equals(WinPath.GetExtension(relative), extension, StringComparison.OrdinalIgnoreCase))
            {
                network.ImageFileName = WinPath.ChangeExtension(relative, extension);
            }
        }

        network.StageImage = false;
        network.PublishToShare = false;
        if (network.KitImageSource != NetworkKitImageSource.None)
        {
            notes.Add("L'image WinPE du kit n'est pas construite par cette commande : « ntlike build » s'en charge (DISM, ADK) ; README.md décrit la construction manuelle.");
            network.KitImageSource = NetworkKitImageSource.None;
        }

        if (network.WinPEOptionalComponents.Count > 0)
        {
            notes.Add("Composants facultatifs demandés par le preset, à ajouter au WinPE construit à la main : " + string.Join(", ", network.WinPEOptionalComponents) + ".");
        }
    }

    protected override IEnumerable<string> NextSteps(Settings settings, ArtifactSet artifacts, IReadOnlyList<ArtifactFile> files)
    {
        var network = artifacts.Preset.Deployment.Network;
        yield return $"Copier le contenu de Share sur {network.SharePath}, puis y placer l'image : {DeploymentLayout.ShareImageRelativePath(network)}.";
        yield return @"Intégrer WinPE\startnet.cmd au WinPE démarré par les postes (README.md).";
        yield return @"Vérifier Share\Scripts\deploy.cmd sur un poste d'essai : il efface le disque cible.";
    }
}

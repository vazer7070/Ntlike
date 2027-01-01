using System.ComponentModel;
using System.Globalization;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Core.Deployment;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Deployment.Fog.Registration;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup.Embedding;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Deploy;

/// <summary>Kit de capture, entrée de menu iPXE, snapins et extension d'inscription FOG, sans construction.</summary>
internal sealed class FogArtifactsCommand(IAnsiConsole console, ErrorConsole errors, DeploymentArtifacts generator)
    : ArtifactCommand<FogArtifactsCommand.Settings>(console, errors, generator)
{
    private const string CaptureKit = "capture-kit";
    private const string Ipxe = "ipxe";
    private const string Snapins = "snapins";
    private const string Registration = "registration";

    internal sealed class Settings : ArtifactSettings
    {
        [CommandOption("--only <ARTEFACT>")]
        [Description("capture-kit, ipxe, snapins ou registration ; répétable. Par défaut : ceux du preset.")]
        public string[] Only { get; set; } = [];

        [CommandOption("--item <NUMÉRO>")]
        [Description("Seulement le snapin de ce logiciel : sa position dans le preset, à partir de 1.")]
        public int? Item { get; set; }

        public override ValidationResult Validate() =>
            Only.FirstOrDefault(o => o.Trim().ToLowerInvariant() is not (CaptureKit or Ipxe or Snapins or Registration)) is { } unknown
                ? ValidationResult.Error($"Artefact FOG inconnu : « {unknown} ». Valeurs : capture-kit, ipxe, snapins, registration.")
                : Item is < 1 ? ValidationResult.Error("--item commence à 1.") : base.Validate();
    }

    protected override ArtifactKind Kind => ArtifactKind.Fog;

    protected override bool Keeps(Settings settings, PlanStep step) =>
        settings.Item is { } item
            ? step.Actions.Any(a => a switch
            {
                DownloadSoftwareAction download => download.Download.Index == item - 1,
                FogSnapinPackAction pack => pack.SoftwareIndex == item - 1,
                _ => false,
            })
            : settings.Only.Length == 0 || settings.Only.Any(o => step.Id.Contains(StepName(o), StringComparison.Ordinal));

    /// <summary>Les valeurs de <c>--only</c> sont les noms des étapes : <c>fog-capture-kit</c>, <c>fog-snapin</c>…</summary>
    private static string StepName(string only) => ":fog-" + only.Trim().ToLowerInvariant().TrimEnd('s');

    /// <summary>Le preset demande un script à lancer sur le serveur FOG : <c>--only</c> n'est pas nécessaire pour l'obtenir.</summary>
    private static bool HasInstaller(Preset preset) =>
        FogRegistrationPlugin.IsRequested(preset)
        || (preset.System == PresetSystem.Windows && (FogWindowsHost.IsRequested(preset) || FogModelDriversPlanner.IsRequested(preset.Deployment.Fog)));

    protected override bool Concerns(Settings settings, ValidationIssue issue) =>
        settings.Item is not { } item
        || new[] { "postSetup.software", "linux.software.items" }.FirstOrDefault(l => issue.Path?.StartsWith(l + "[", StringComparison.Ordinal) == true) is not { } list
        || issue.Path!.StartsWith(string.Create(CultureInfo.InvariantCulture, $"{list}[{item - 1}]"), StringComparison.Ordinal);

    protected override void Configure(Settings settings, Preset preset, ICollection<string> notes)
    {
        var fog = preset.Deployment.Fog;
        fog.Enabled = true;
        if (settings.Item is { } item)
        {
            var count = preset.System == PresetSystem.Linux ? preset.Linux.Software.Items.Count : preset.PostSetup.Software.Count;
            if (item > count)
            {
                throw new CliException(ExitCodes.InvalidArguments, $"Logiciel {item} introuvable : ce preset en a {count}.");
            }

            settings.Only = [Snapins];
        }

        var only = settings.Only.Select(o => o.Trim().ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        if (only.Count > 0)
        {
            fog.GenerateCaptureKit = only.Contains(CaptureKit);
            fog.GenerateIpxeMenu = only.Contains(Ipxe);
            fog.GenerateSnapins = only.Contains(Snapins);
        }

        if (only.Contains(Registration) && !FogRegistrationPlugin.IsRequested(preset))
        {
            throw new CliException(
                ExitCodes.InvalidArguments,
                "Ce preset ne demande pas l'extension d'inscription.",
                "Activez deployment.fog.registration.enabled et deployment.fog.registration.plugin.enabled.");
        }

        if (only.Contains(Registration) || (only.Count == 0 && HasInstaller(preset)))
        {
            return;
        }

        if (preset.System == PresetSystem.Linux && !fog.GenerateSnapins)
        {
            throw new CliException(
                ExitCodes.InvalidArguments,
                "Ce preset Linux ne demande aucun snapin.",
                "Snapins : --only snapins. Menu et fichiers d'installation : ntlike pxe linux.");
        }

        if (!fog.GenerateCaptureKit && !fog.GenerateIpxeMenu && !fog.GenerateSnapins)
        {
            throw new CliException(
                ExitCodes.InvalidArguments,
                "Ce preset ne demande aucun artefact FOG.",
                "Indiquez --only capture-kit, --only ipxe ou --only snapins.");
        }
    }
}

/// <summary>Scripts et fichiers de réponses WDS, sans construction.</summary>
internal sealed class WdsScriptsCommand(IAnsiConsole console, ErrorConsole errors, DeploymentArtifacts generator, IHostEnvironment host, PlanRunner runner)
    : ArtifactCommand<WdsScriptsCommand.Settings>(console, errors, generator)
{
    internal sealed class Settings : ArtifactSettings
    {
        [CommandOption("--target-dir <DOSSIER>")]
        [Description("Dossier Windows inscrit dans les scripts. Par défaut : --output sous Windows, sinon {output}\\WDS.")]
        public string? TargetDirectory { get; set; }

        public override ValidationResult Validate() => TargetDirectory is not null && !HostPaths.IsWindowsAbsolute(TargetDirectory.Trim())
            ? ValidationResult.Error("--target-dir attend un chemin Windows absolu (ex. D:\\NTLike\\WDS).")
            : base.Validate();
    }

    protected override ArtifactKind Kind => ArtifactKind.Wds;

    protected override void Configure(Settings settings, Preset preset, ICollection<string> notes)
    {
        PresetFiles.RequireWindows(preset, "Un preset Linux n'a pas d'image à importer dans WDS.", "iPXE par WDS : ntlike pxe config --dhcp wds.");
        preset.Deployment.Wds.Enabled = true;
        preset.Deployment.Wds.RunImport = false;
    }

    protected override string InstalledDirectory(Settings settings, ArtifactSet artifacts, string directory) =>
        settings.TargetDirectory?.Trim() ?? (host.IsWindows && HostPaths.IsWindowsAbsolute(directory) ? directory : artifacts.Root);

    /// <summary>WDS n'importe que des .wim : l'édition d'une image .esd ou .swm est exportée ici, ou la commande qui le fait est donnée.</summary>
    protected override async Task<int> CompleteAsync(Settings settings, ArtifactSet artifacts, string directory, CancellationToken cancellationToken)
    {
        if (artifacts.Export is not { } export)
        {
            return ExitCodes.Success;
        }

        var name = WinPath.GetFileName(export.Destination);
        if (File.Exists(Path.Combine(directory, name)))
        {
            return ExitCodes.Success;
        }

        var installed = InstalledDirectory(settings, artifacts, directory);
        var target = WinPath.Combine(installed, name);
        var arguments = export.Action.Arguments.Replace(export.Destination, target, StringComparison.OrdinalIgnoreCase);
        var ready = host.IsWindows && host.Elevation.IsElevated && host.ToLocalPath(export.Source) is { } source && File.Exists(source);
        if (!ready || !installed.Equals(directory, StringComparison.OrdinalIgnoreCase))
        {
            Errors.Console.WriteError($"image à exporter vers {target} :");
            Errors.Console.WriteRawLine("dism.exe " + arguments);
            return ExitCodes.Error;
        }

        var layout = new WorkspaceLayout(HostPaths.Workspace(settings.Workspace, null, host.IsWindows));
        var plan = new BuildPlan
        {
            Title = "Export pour WDS",
            Layout = layout,
            CreatedAt = host.Now,
            Steps = [new PlanStep { Id = "wds:export", Title = $"Exporter {name}", Phase = PlanPhase.Artifacts, IsLongRunning = true, Actions = [export.Action with { Arguments = arguments }] }],
        };
        var result = await runner.RunAsync(
            plan,
            new ExecutionOptions { LogFile = runner.ResolveLogFile(null, plan, whatIf: false), LockFile = runner.LockFile },
            new ConsoleExecutionObserver(Console, verbose: false, artifacts.Masker, simulation: false),
            cancellationToken).ConfigureAwait(false);
        if (result.Success)
        {
            Console.WriteRawLine(target);
        }
        else if (result.Error is { } error)
        {
            Errors.Console.WriteError(error);
        }

        return ExecutionReport.ExitCode(result);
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
    protected override IReadOnlyCollection<string> HiddenIssueCodes => [NetworkKitIssueCodes.WinPENotBuilt, NetworkKitIssueCodes.WinPEComponentsIgnored];

    protected override void Configure(Settings settings, Preset preset, ICollection<string> notes)
    {
        PresetFiles.RequireWindows(preset, "Le kit de déploiement réseau n'installe pas Linux.", "Par le réseau : ntlike pxe linux.");
        var network = preset.Deployment.Network;
        network.Enabled = true;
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
            notes.Add("WinPE du kit : construit par « ntlike build ».");
            network.KitImageSource = NetworkKitImageSource.None;
        }
    }
}

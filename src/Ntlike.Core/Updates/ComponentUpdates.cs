using Ntlike.Core.Dism;
using Ntlike.Core.Downloads;
using Ntlike.Core.Imaging;
using Ntlike.Core.Components;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup.Embedding;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Updates;

/// <summary>Composant proposé : son paquet winget, et où il s'installe.</summary>
/// <param name="Component">Valeur du preset.</param>
/// <param name="Name">Nom affiché.</param>
/// <param name="PackageId">Paquet winget.</param>
/// <param name="IsInImage">Intégré à l'image ; sinon installé au premier démarrage.</param>
public sealed record ComponentInfo(WindowsComponent Component, string Name, string PackageId, bool IsInImage);

/// <summary>
/// Composants que Microsoft publie hors du catalogue Microsoft Update, et mises à jour faites par le poste à son premier démarrage. Ce qui
/// s'installe sur le poste passe par la post-installation, après les logiciels du preset dans la liste : récupération pendant la construction,
/// journal et codes de sortie sont les leurs.
/// </summary>
public static class ComponentUpdates
{
    /// <summary>Le composant s'installe avant les logiciels du preset, qui peuvent en dépendre.</summary>
    private const int FirstOrder = -1000;

    private const int FirstBuild = 17763;

    /// <summary>Composants proposés, dans l'ordre d'affichage.</summary>
    public static IReadOnlyList<ComponentInfo> All { get; } =
    [
        new(WindowsComponent.AppInstaller, "winget (Programme d'installation d'application)", "Microsoft.AppInstaller", IsInImage: true),
        new(WindowsComponent.Terminal, "Terminal Windows", "Microsoft.WindowsTerminal", IsInImage: true),
        new(WindowsComponent.WindowsAppRuntime, "Windows App Runtime", "Microsoft.WindowsAppRuntime.1.8", IsInImage: false),
        new(WindowsComponent.PowerShell, "PowerShell 7", "Microsoft.PowerShell", IsInImage: false),
        new(WindowsComponent.Wsl, "Sous-système Windows pour Linux", "Microsoft.WSL", IsInImage: false),
    ];

    private static IEnumerable<ComponentInfo> Wanted(Preset preset, bool inImage) =>
        All.Where(c => c.IsInImage == inImage && preset.Updates?.Components?.Contains(c.Component) == true);

    /// <summary>Fonctionnalités de Windows que demandent les composants choisis.</summary>
    internal static IReadOnlyList<string> Features(Preset preset) =>
        preset.Updates?.Components?.Contains(WindowsComponent.Wsl) == true
            && !CatalogMatcher.NormalizePatterns(preset.Features?.EnableFeatures).Contains("VirtualMachinePlatform", StringComparer.OrdinalIgnoreCase)
            ? ["VirtualMachinePlatform"]
            : [];

    /// <summary>Ce que le poste installe au premier démarrage, à la suite des logiciels du preset.</summary>
    internal static IReadOnlyList<SoftwareItem> Software(PlanContext context)
    {
        if (context.Preset.System == PresetSystem.Linux || context.Preset.Updates is not { } options)
        {
            return [];
        }

        // Toujours dans le même ordre : « software download --item » désigne un élément par son rang.
        var items = Wanted(context.Preset, inImage: false)
            .Select(c => new SoftwareItem { Name = c.Name, Kind = SoftwareKind.Winget, PackageId = c.PackageId, Embed = true, Order = FirstOrder, TimeoutMinutes = 30 })
            .ToList();
        if (options.Defender is { AtFirstStart: true } defender && HasInstaller(context, defender))
        {
            var architecture = PlanningSupport.KnownArchitecture(context) is var known && known != ImageArchitecture.Unknown ? known : ImageArchitecture.Amd64;
            items.Add(new SoftwareItem
            {
                Name = "Définitions de Microsoft Defender",
                Kind = SoftwareKind.Exe,
                Source = string.IsNullOrWhiteSpace(defender.Installer) ? DefenderPackages.InstallerAddress(architecture) : defender.Installer.Trim(),
                Embed = string.IsNullOrWhiteSpace(defender.Installer),
                Order = FirstOrder,
            });
        }

        if (context.Target is { Kind: ImageTargetKind.Install })
        {
            items.AddRange(UpdateScheduler.Compute(context).Installers.Select(f => new SoftwareItem
            {
                Name = "Sécurité Windows", Kind = SoftwareKind.Exe, Source = f.Path, Order = FirstOrder,
            }));
        }

        return items;
    }

    /// <summary>Faux si le fichier choisi ne convient pas : l'erreur est donnée sur son champ, et non sur celui d'un logiciel.</summary>
    private static bool HasInstaller(PlanContext context, DefenderUpdateOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.Installer))
        {
            return true;
        }

        if (!WinPath.GetExtension(options.Installer.Trim()).Equals(".exe", StringComparison.OrdinalIgnoreCase)
            || PlanningSupport.ExpandPath(context, options.Installer, out _) is not { } installer)
        {
            return false;
        }

        if (!PlanningSupport.CanVerify(context, installer) || context.Inputs.FileExists(installer))
        {
            return true;
        }

        PlanningSupport.AddIssueOnce(
            context, IssueSeverity.Error, UpdateIssueCodes.DefenderKit, $"Définitions de Microsoft Defender introuvables : {PlanningSupport.QuotePath(installer)}.", "updates.defender.installer");
        return false;
    }

    /// <summary>
    /// Étapes de l'édition en cours, après le point de reprise : antivirus et applications. Leur contenu change d'un jour à l'autre, il
    /// n'est donc pas gardé avec l'image mise à jour.
    /// </summary>
    public static IEnumerable<PlanStep> Apply(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Target is not { Kind: ImageTargetKind.Install } target || context.Preset.Updates is not { } options)
        {
            return [];
        }

        var steps = new List<PlanStep>();
        if (options.Defender is { InImage: true } defender && DefenderImage(context, target, defender) is { } antivirus)
        {
            steps.Add(antivirus);
        }

        var build = PlanningSupport.ResolveBuild(context);
        foreach (var component in Wanted(context.Preset, inImage: true))
        {
            if (build < FirstBuild)
            {
                Unavailable(context, $"{component.Name} demande Windows 10 1809 ou une version plus récente : ignoré.", "updates.components");
                continue;
            }

            var download = SoftwareDownloads.ForWinget(
                context, new SoftwareItem { Name = component.Name, Kind = SoftwareKind.Winget, PackageId = component.PackageId, Embed = true }, -1, component.Name);
            steps.Add(new PlanStep
            {
                Id = context.StepId("component-" + component.Component.ToString().ToLowerInvariant()),
                Title = $"{component.Name} : dernière version",
                Phase = PlanPhase.Updates,
                TargetLabel = target.Label,
                OnFailure = FailurePolicy.Continue,
                IsLongRunning = true,
                Actions =
                [
                    new ProvisionComponentAction(download, target.MountDirectory, DismCommand.Create(context, string.Empty, string.Empty, servicing: true).Arguments.Trim())
                    {
                        BuildStamp = PostSetup.PostSetupModel.Stamp(context.Timestamp),
                    },
                ],
            });
        }

        return steps;
    }

    private static PlanStep? DefenderImage(PlanContext context, ImageTarget target, DefenderUpdateOptions options)
    {
        var kit = PlanningSupport.ExpandPath(context, options.Kit, out _);
        if (kit is not null && PlanningSupport.CanVerify(context, kit) && !context.Inputs.FileExists(kit))
        {
            PlanningSupport.AddIssueOnce(context, IssueSeverity.Error, UpdateIssueCodes.DefenderKit, $"Kit de Microsoft Defender introuvable : {PlanningSupport.QuotePath(kit)}.", "updates.defender.kit");
            return null;
        }

        var architecture = PlanningSupport.KnownArchitecture(context) is var known && known != ImageArchitecture.Unknown ? known : target.Architecture;
        return new PlanStep
        {
            Id = context.StepId("defender"),
            Title = "Microsoft Defender : plateforme, moteur et définitions",
            Phase = PlanPhase.Updates,
            TargetLabel = target.Label,
            OnFailure = FailurePolicy.Continue,
            IsLongRunning = true,
            Actions =
            [
                new UpdateDefenderAction(target.MountDirectory, architecture, WinPath.Combine(context.Layout.TempDirectory, "Defender"))
                {
                    Kit = kit,
                    Folder = WinPath.Combine(context.Layout.Root, "Updates", "Defender"),
                },
            ],
        };
    }

    private static void Unavailable(PlanContext context, string message, string path) =>
        PlanningSupport.AddIssueOnce(context, IssueSeverity.Warning, UpdateIssueCodes.ComponentUnavailable, message, path);
}

/// <summary>Récupère une application par winget, avec ses dépendances, et l'intègre à l'image montée.</summary>
/// <param name="Download">Paquet winget.</param>
/// <param name="MountDirectory">Image.</param>
/// <param name="DismOptions">Options communes de DISM (journal, dossier temporaire).</param>
public sealed record ProvisionComponentAction(SoftwareDownload Download, string MountDirectory, string DismOptions) : HostedAction
{
    /// <summary>Construction en cours : la dernière version n'est cherchée qu'une fois.</summary>
    public string BuildStamp { get; init; } = string.Empty;

    public override string Summary => $"Intégrer « {Download.Name} »";

    public override IReadOnlyList<string> Details => [Download.Origin, "Dossier : " + Download.Directory];

    public override string? Command => null;

    public override bool IsProgramOnly => true;

    public override bool HasChecks => false;

    /// <summary>Une application déjà intégrée est remplacée par la même.</summary>
    public override bool CanRepeat => true;

    public override async Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            await new DownloadSoftwareAction(Download, BuildStamp).RunAsync(context, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SoftwareDownloadException or DownloadException)
        {
            Refuse(ex.Message);
        }

        var package = SoftwareDownloader.ReadPackage(Download.Directory);
        var apps = (package?.Installers ?? []).Where(i => i.Kind.Equals("Msix", StringComparison.OrdinalIgnoreCase)).ToList();
        if (package is null || apps.Find(i => i.Main) is not { } main)
        {
            Refuse("Ce paquet winget n'est pas une application : il ne s'intègre pas à une image.");
            return;
        }

        foreach (var other in package.Installers.Where(i => !i.Main && !apps.Contains(i)))
        {
            context.Warn($"{Download.Name} : la dépendance {WinPath.GetFileName(other.File)} s'installe sur le poste, pas dans l'image.");
        }

        var arguments = DismArgs.AddProvisionedAppx(
            DismImageRef.Offline(MountDirectory),
            SoftwareDownloader.LocalPath(Download.Directory, main.File),
            apps.Where(i => !i.Main).Select(i => SoftwareDownloader.LocalPath(Download.Directory, i.File)),
            regions: "all") + " " + DismOptions;
        context.Report("> dism.exe " + arguments);
        var result = await context.Processes.RunAsync(new Execution.ProcessRequest(context.Tools.DismPath, arguments) { OutputKind = ProcessOutputKind.Dism }, null, cancellationToken).ConfigureAwait(false);
        if (!DismCommand.SuccessCodes.Contains(result.ExitCode))
        {
            Refuse($"DISM a refusé l'application (0x{unchecked((uint)result.ExitCode):X8}).");
        }

        context.Contribute(new ReportEntry(ReportSections.Updates, ReportStatus.Added, Download.Name) { Detail = package.Version });

        void Refuse(string reason)
        {
            context.Contribute(new ReportEntry(ReportSections.Updates, ReportStatus.Refused, Download.Name) { Detail = reason });
            throw new InvalidOperationException($"{Download.Name} : {reason}");
        }
    }
}

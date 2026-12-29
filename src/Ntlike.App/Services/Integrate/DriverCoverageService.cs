using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ntlike.App.Messages;
using Ntlike.App.ViewModels.Integrate;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Drivers;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Integrate;

/// <summary>Services du matériel importé.</summary>
[AppServiceModule]
public static class HardwareServices
{
    public static void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IHardwareCollector>(sp => new HardwareCollector(sp.GetRequiredService<IProcessRunner>(), sp.GetService<IToolLocator>()));
        services.TryAddSingleton<DriverCoverageService>();
        services.TryAddTransient<DriverCatalogViewModel>();
        services.TryAddTransient<DriverHardwareViewModel>();
    }
}

/// <summary>Tout ce que demande une comparaison du matériel et des pilotes, lu une fois.</summary>
/// <param name="Preset">Copie du preset, packs déjà téléchargés remplacés par leur dossier.</param>
/// <param name="Request">Matériel, sources et pilotes des images déjà montées.</param>
/// <param name="Hardware">Listes de matériel et leurs remarques.</param>
/// <param name="Expand">Développe un chemin du preset.</param>
/// <param name="Notes">Packs qui ne sont pas encore sur le disque.</param>
public sealed record CoverageBasis(Preset Preset, CoverageRequest Request, HardwareLibrary Hardware, Func<string, string?> Expand, IReadOnlyList<string> Notes);

/// <summary>Réunit le preset, le matériel importé et les pilotes des images montées, pour les pages « Pilotes » et « FOG ».</summary>
public sealed class DriverCoverageService
{
    private readonly ProjectSession _session;
    private readonly BuildService _build;
    private readonly IPlanInputs _inputs;
    private readonly IImageInventory _inventory;
    private readonly Dictionary<(string File, int Index), ImageDrivers> _images = [];

    public DriverCoverageService(ProjectSession session, BuildService build, IPlanInputs inputs, IImageInventory inventory, IMessenger messenger)
    {
        ArgumentNullException.ThrowIfNull(messenger);
        _session = session;
        _build = build;
        _inputs = inputs;
        _inventory = inventory;
        messenger.Register<DriverCoverageService, ImageContentsChanged>(this, static (service, _) => service._images.Clear());
    }

    /// <summary>Fichiers lus.</summary>
    public IPlanInputs Inputs => _inputs;

    /// <summary>Lit le matériel, les sources et l'image montée. Une image montée plus tôt pendant la session compte encore.</summary>
    /// <exception cref="IOException">Ruche de l'image illisible.</exception>
    public async Task<CoverageBasis> ReadAsync(CancellationToken cancellationToken)
    {
        var preset = PresetSerializer.Load(PresetSerializer.Save(_session.Preset)).Preset;
        var paths = IntegrationPaths.FromSession(_session);
        var edition = _session.SelectedEdition ?? _session.Editions.FirstOrDefault();
        var install = _session.InstallImagePath;
        var media = _session.MediaRoot;
        var packs = await _build.ResolveDriverPacksAsync(preset, CreateRequest(), OnlineUpdateMode.Offline, cancellationToken);
        preset = packs.Preset;
        if (_session.Mounted is { } mounted && !_images.ContainsKey((mounted.ImageFile, mounted.Index))
            && await Task.Run(() => ImageDrivers.ReadAsync(_inventory, mounted.MountDirectory, cancellationToken), cancellationToken) is { } drivers)
        {
            _images[(mounted.ImageFile, mounted.Index)] = drivers;
        }

        var hardware = await Task.Run(() => HardwareLibrary.Read(_inputs, preset.Drivers.Hardware.Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => paths.Resolve(h) ?? h), cancellationToken), cancellationToken);

        // Sans édition ouverte, celle du premier ordinateur qui dit la sienne.
        var architecture = edition?.Architecture ?? ImageArchitecture.Unknown;
        var platform = DriverPlatform.Of(
            architecture != ImageArchitecture.Unknown ? architecture : hardware.List.Computers.Select(c => c.Architecture).FirstOrDefault(a => a != ImageArchitecture.Unknown),
            edition?.Build is > 0 and var build ? build : null, edition?.IsServer == true);
        var databases = new Dictionary<ImageTargets, DriverDatabase>();
        foreach (var ((file, index), image) in _images)
        {
            var target = TargetOf(file, index, install, edition?.Index);
            if (target is not { } known || !BelongsToMedia(file, install, media))
            {
                continue;
            }

            databases[known] = PresetCoverage.AfterRemovals(image.Database, preset, known);
            (platform, architecture) = known == ImageTargets.Install ? (image.Platform, image.Platform.Architecture) : (platform, architecture);
        }

        return new CoverageBasis(
            preset,
            new CoverageRequest
            {
                Hardware = hardware.List,
                Platform = platform,
                Sources = PresetCoverage.SourcesOf(preset, paths.Resolve),
                Databases = databases,
                RefusesUnsigned = !preset.Drivers.ForceUnsigned,
                ImageArchitecture = architecture,
                HasUnreadableHardware = hardware.Problems.Count > 0,
                ModelFolders = FogModelFolder.Of(preset, paths.Resolve, _inputs),
            },
            hardware,
            paths.Resolve,
            [.. packs.Issues.Select(i => i.Message).Distinct(StringComparer.Ordinal)]);
    }

    /// <summary>Image désignée par un fichier et un index ; null pour une autre édition que celle choisie.</summary>
    private static ImageTargets? TargetOf(string file, int index, string? install, int? selected) => WinPath.GetFileName(file).ToLowerInvariant() switch
    {
        "boot.wim" => index == 1 ? ImageTargets.BootWinPE : ImageTargets.BootSetup,
        "winre.wim" => ImageTargets.WinRE,
        _ when install is not null && WinPath.EqualsPath(file, install) => selected is null || selected == index ? ImageTargets.Install : null,
        _ => null,
    };

    private static bool BelongsToMedia(string file, string? install, string? media) =>
        (install is not null && WinPath.EqualsPath(file, install)) || (media is not null && file.StartsWith(WinPath.DirectoryPrefix(media), StringComparison.OrdinalIgnoreCase));

    /// <summary>Sans source ouverte, la recherche des packs se passe d'elle.</summary>
    private BuildRequest CreateRequest() => string.IsNullOrWhiteSpace(_session.SourcePath)
        ? new BuildRequest
        {
            SourcePath = _build.Layout.MediaDirectory,
            WorkspaceRoot = _build.Layout.Root,
            PresetDirectory = IntegrationPaths.FromSession(_session).PresetDirectory,
        }
        : _build.CreateRequest();
}

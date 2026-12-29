using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Remove;
using Ntlike.Core.Imaging;
using Ntlike.Core.Installed;
using Ntlike.Core.Inventory;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Presets;

namespace Ntlike.App.Services;

/// <summary>Image montée par l'interface pour consultation/modification.</summary>
public sealed record MountedImageState(string ImageFile, int Index, string MountDirectory, bool ReadOnly, WimImageInfo? Info)
{
    /// <summary>Windows installé ouvert à la place d'une image ; null pour une image montée.</summary>
    public InstalledWindows? Installed { get; init; }

    public DismImageRef ImageRef => Installed is { Online: true } ? DismImageRef.Online : DismImageRef.Offline(MountDirectory);

    /// <summary>Édition montée, ou son index si son nom est inconnu.</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(Info?.Name) ? $"Édition {Index}" : Info.Name;

    /// <summary>« Image montée », avec la mention de la lecture seule.</summary>
    public string StatusText => Installed is not null ? "Windows installé" : ReadOnly ? "Image montée (lecture seule)" : "Image montée";
}

/// <summary>Remplacement de <see cref="ProjectSession.Preset"/>.</summary>
public sealed class PresetReplacedEventArgs(bool isOpened) : EventArgs
{
    /// <summary>Vrai pour un autre preset (ouvert, nouveau) ; faux si celui qui est ouvert change (annulation, import).</summary>
    public bool IsOpened { get; } = isOpened;
}

/// <summary>Modification de <see cref="ProjectSession.Preset"/>.</summary>
public sealed class PresetChangedEventArgs(string? name) : EventArgs
{
    /// <summary>Nom donné par l'auteur de la modification, ou null.</summary>
    public string? Name { get; } = name;
}

/// <summary>
/// État du projet partagé par toutes les pages : preset courant, source, éditions, image montée et contenu de l'image.
/// Les pages lisent/écrivent <see cref="Preset"/> puis appellent <see cref="MarkDirty"/> ; elles se rechargent sur
/// <see cref="PresetReplaced"/> (nouveau preset ouvert).
/// </summary>
public sealed partial class ProjectSession : ObservableObject
{
    public ProjectSession(IDismService dism, AppSettings settings, IImageInventory inventory, Favorites favorites)
    {
        Contents = new ImageContentsCache(dism, inventory);
        Settings = settings;
        Favorites = favorites;
    }

    public AppSettings Settings { get; }

    /// <summary>Étoiles des longues listes.</summary>
    public Favorites Favorites { get; }

    [ObservableProperty]
    private Preset _preset = new();

    [ObservableProperty]
    private string? _presetPath;

    [ObservableProperty]
    private bool _isDirty;

    /// <summary>Source choisie (ISO, dossier de support, WIM/ESD).</summary>
    [ObservableProperty]
    private string? _sourcePath;

    /// <summary>Image Linux reconnue dans la source ; null pour une image Windows.</summary>
    [ObservableProperty]
    private LinuxImageInfo? _linuxImage;

    /// <summary>Racine du support extrait (contient <c>sources\</c>), si applicable.</summary>
    [ObservableProperty]
    private string? _mediaRoot;

    /// <summary>Fichier image d'installation (install.wim/esd) de la source.</summary>
    [ObservableProperty]
    private string? _installImagePath;

    [ObservableProperty]
    private WimImageInfo? _selectedEdition;

    [ObservableProperty]
    private MountedImageState? _mounted;

    /// <summary>Éditions du fichier image.</summary>
    public ObservableCollection<WimImageInfo> Editions { get; } = new();

    /// <summary>Index des éditions à traiter lors de l'application (vide = édition sélectionnée).</summary>
    public ObservableCollection<int> SelectedIndexes { get; } = new();

    /// <summary>Contenu de l'image montée (mis en cache).</summary>
    public ImageContentsCache Contents { get; }

    public bool IsMounted => Mounted is not null;

    /// <summary>L'objet <see cref="Preset"/> a été remplacé : les pages doivent recharger leurs valeurs.</summary>
    public event EventHandler<PresetReplacedEventArgs>? PresetReplaced;

    /// <summary>Une page a changé le preset (voir <see cref="MarkDirty"/>).</summary>
    public event EventHandler<PresetChangedEventArgs>? PresetChanged;

    /// <summary>Ouvre un preset.</summary>
    public void LoadPreset(Preset preset, string? path)
    {
        Preset = preset ?? throw new ArgumentNullException(nameof(preset));
        PresetPath = path;
        IsDirty = false;
        PresetReplaced?.Invoke(this, new PresetReplacedEventArgs(isOpened: true));
    }

    /// <summary>Remplace tous les réglages du preset ouvert : le fichier et l'état « modifié » restent à l'appelant.</summary>
    public void ReplaceContent(Preset preset)
    {
        Preset = preset ?? throw new ArgumentNullException(nameof(preset));
        PresetReplaced?.Invoke(this, new PresetReplacedEventArgs(isOpened: false));
    }

    /// <summary>Signale que le preset vient d'être modifié.</summary>
    /// <param name="name">Nom de la modification dans « Annuler » ; null = d'après ce qui a changé.</param>
    public void MarkDirty(string? name)
    {
        IsDirty = true;
        PresetChanged?.Invoke(this, new PresetChangedEventArgs(name));
    }

    /// <inheritdoc cref="MarkDirty(string?)"/>
    public void MarkDirty() => MarkDirty(null);

    partial void OnMountedChanged(MountedImageState? value)
    {
        Contents.Invalidate();
        OnPropertyChanged(nameof(IsMounted));
    }
}

/// <summary>Cache des listes lues dans l'image montée.</summary>
public sealed class ImageContentsCache
{
    private readonly IDismService _dism;
    private readonly IImageInventory _inventory;
    private readonly Dictionary<string, object> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly SemaphoreSlim _dependencyLock = new(1, 1);

    public ImageContentsCache(IDismService dism, IImageInventory inventory)
    {
        _dism = dism;
        _inventory = inventory;
    }

    public event EventHandler? Invalidated;

    public Task<IReadOnlyList<AppxPackageInfo>> GetAppxAsync(DismImageRef image, bool refresh = false, CancellationToken cancellationToken = default) =>
        GetAsync("appx", image, refresh, ct => _dism.GetProvisionedAppxAsync(image, ct), cancellationToken);

    public Task<IReadOnlyList<CapabilityInfo>> GetCapabilitiesAsync(DismImageRef image, bool refresh = false, CancellationToken cancellationToken = default) =>
        GetAsync("capabilities", image, refresh, ct => _dism.GetCapabilitiesAsync(image, ct), cancellationToken);

    public Task<IReadOnlyList<FeatureInfo>> GetFeaturesAsync(DismImageRef image, bool refresh = false, CancellationToken cancellationToken = default) =>
        GetAsync("features", image, refresh, ct => _dism.GetFeaturesAsync(image, ct), cancellationToken);

    public Task<IReadOnlyList<PackageInfo>> GetPackagesAsync(DismImageRef image, bool refresh = false, CancellationToken cancellationToken = default) =>
        GetAsync("packages", image, refresh, ct => _dism.GetPackagesAsync(image, ct), cancellationToken);

    public Task<IReadOnlyList<DriverInfo>> GetDriversAsync(DismImageRef image, bool refresh = false, CancellationToken cancellationToken = default) =>
        GetAsync("drivers", image, refresh, ct => _dism.GetDriversAsync(image, false, ct), cancellationToken);

    public Task<IReadOnlyList<ImageServiceInfo>> GetServicesAsync(MountedImageState image, bool refresh = false, CancellationToken cancellationToken = default) =>
        GetAsync("services", image.ImageRef, refresh, ct => _inventory.GetServicesAsync(image.MountDirectory, ct), cancellationToken);

    public Task<IReadOnlyList<ImageTaskInfo>> GetTasksAsync(MountedImageState image, bool refresh = false, CancellationToken cancellationToken = default) =>
        GetAsync("tasks", image.ImageRef, refresh, ct => _inventory.GetTasksAsync(image.MountDirectory, ct), cancellationToken);

    public Task<IReadOnlyList<ImageSystemAppInfo>> GetSystemAppsAsync(MountedImageState image, bool refresh = false, CancellationToken cancellationToken = default) =>
        GetAsync("system-apps", image.ImageRef, refresh, ct => _inventory.GetSystemAppsAsync(image.MountDirectory, ct), cancellationToken);

    /// <summary>Tous les paquets CBS, masqués compris (contrairement à <see cref="GetPackagesAsync"/>, qui interroge DISM).</summary>
    public Task<IReadOnlyList<ImageCbsPackageInfo>> GetCbsPackagesAsync(MountedImageState image, bool refresh = false, CancellationToken cancellationToken = default) =>
        GetAsync("cbs-packages", image.ImageRef, refresh, ct => _inventory.GetPackagesAsync(image.MountDirectory, ct), cancellationToken);

    /// <summary>Tous les pilotes, fournis avec Windows compris (contrairement à <see cref="GetDriversAsync"/>).</summary>
    public Task<IReadOnlyList<ImageDriverInfo>> GetAllDriversAsync(MountedImageState image, bool refresh = false, CancellationToken cancellationToken = default) =>
        GetAsync("all-drivers", image.ImageRef, refresh, ct => _inventory.GetDriversAsync(image.MountDirectory, ct), cancellationToken);

    /// <summary>
    /// Liens entre les éléments de l'image. Lecture plus longue que les listes (manifestes des applications et des paquets) : elle ne
    /// les fait pas attendre.
    /// </summary>
    public async Task<ImageDependencies> GetDependenciesAsync(MountedImageState image, bool refresh = false, CancellationToken cancellationToken = default) =>
        (await GetAsync<ImageDependencies>(
            "dependencies",
            image.ImageRef,
            refresh,
            ct => Task.Run<IReadOnlyList<ImageDependencies>>(async () => [ImageDependencies.From(await _inventory.ReadDependenciesAsync(image.MountDirectory, ct).ConfigureAwait(false))], ct),
            cancellationToken,
            _dependencyLock).ConfigureAwait(false))[0];

    public void Invalidate()
    {
        lock (_cache)
        {
            _cache.Clear();
        }

        Invalidated?.Invoke(this, EventArgs.Empty);
    }

    private async Task<IReadOnlyList<T>> GetAsync<T>(
        string kind,
        DismImageRef image,
        bool refresh,
        Func<CancellationToken, Task<IReadOnlyList<T>>> load,
        CancellationToken cancellationToken,
        SemaphoreSlim? gate = null)
    {
        var key = kind + "|" + image;
        gate ??= _lock;
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_cache)
            {
                if (!refresh && _cache.TryGetValue(key, out var cached))
                {
                    return (IReadOnlyList<T>)cached;
                }
            }

            var result = await load(cancellationToken).ConfigureAwait(false);
            lock (_cache)
            {
                _cache[key] = result;
            }

            return result;
        }
        finally
        {
            gate.Release();
        }
    }
}

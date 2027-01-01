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
public sealed class PresetReplacedEventArgs(bool isOpened, Action<Action>? later = null) : EventArgs
{
    /// <summary>Vrai pour un autre preset (ouvert, nouveau) ; faux si celui qui est ouvert change (annulation, import).</summary>
    public bool IsOpened { get; } = isOpened;

    /// <summary>Remet à plus tard ce que la fenêtre ne montre pas ; null si tout doit être relu tout de suite.</summary>
    public Action<Action>? Later { get; } = later;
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
    private int _state;
    private int _reloading;
    private bool _isLate;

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

    /// <summary>Remplace l'édition du même index, sélection comprise.</summary>
    internal void ReplaceEdition(WimImageInfo edition)
    {
        ArgumentNullException.ThrowIfNull(edition);
        for (var i = 0; i < Editions.Count; i++)
        {
            if (Editions[i].Index != edition.Index)
            {
                continue;
            }

            var wasSelected = SelectedEdition?.Index == edition.Index;
            Editions[i] = edition;
            if (wasSelected)
            {
                SelectedEdition = edition;
            }

            return;
        }
    }

    /// <summary>Index des éditions à traiter lors de l'application (vide = édition sélectionnée).</summary>
    public ObservableCollection<int> SelectedIndexes { get; } = new();

    /// <summary>Contenu de l'image montée (mis en cache).</summary>
    public ImageContentsCache Contents { get; }

    public bool IsMounted => Mounted is not null;

    /// <summary>L'objet <see cref="Preset"/> a été remplacé : les pages doivent recharger leurs valeurs.</summary>
    public event EventHandler<PresetReplacedEventArgs>? PresetReplaced;

    /// <summary>Une page a changé le preset (voir <see cref="MarkDirty"/>).</summary>
    public event EventHandler<PresetChangedEventArgs>? PresetChanged;

    /// <summary>Un preset ouvert ou enregistré est entré dans <see cref="AppSettings.RecentPresets"/>.</summary>
    public event EventHandler? RecentPresetsChanged;

    /// <summary>Retient un preset ouvert ou enregistré, et son dossier.</summary>
    public void Remember(string path)
    {
        Settings.AddRecentPreset(path);
        Settings.LastPresetDirectory = Path.GetDirectoryName(path);
        RecentPresetsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Ouvre un preset.</summary>
    public void LoadPreset(Preset preset, string? path)
    {
        Preset = preset ?? throw new ArgumentNullException(nameof(preset));
        PresetPath = path;
        IsDirty = false;
        Replaced(new PresetReplacedEventArgs(isOpened: true));
    }

    /// <summary>Remplace tous les réglages du preset ouvert : le fichier et l'état « modifié » restent à l'appelant.</summary>
    /// <param name="preset">Nouveau contenu.</param>
    /// <param name="later">Relit plus tard les pages cachées ; null = toutes tout de suite.</param>
    public void ReplaceContent(Preset preset, Action<Action>? later = null)
    {
        Preset = preset ?? throw new ArgumentNullException(nameof(preset));
        Replaced(new PresetReplacedEventArgs(isOpened: false, later));
    }

    /// <summary>Numéro de l'état du preset pendant que des pages le relisent, sinon null : ce qui en est calculé sert à toutes.</summary>
    internal int? ReloadedState => _reloading > 0 ? _state : null;

    /// <summary>Relecture d'une page cachée, plus tard : elle ne modifie pas le preset.</summary>
    internal void Reload(Action reload)
    {
        var wasLate = _isLate;
        (_isLate, _reloading) = (true, _reloading + 1);
        try
        {
            reload();
        }
        finally
        {
            (_isLate, _reloading) = (wasLate, _reloading - 1);
        }
    }

    private void Replaced(PresetReplacedEventArgs e)
    {
        _state++;
        _reloading++;
        try
        {
            PresetReplaced?.Invoke(this, e);
        }
        finally
        {
            _reloading--;
        }
    }

    /// <summary>Signale que le preset vient d'être modifié.</summary>
    /// <param name="name">Nom de la modification dans « Annuler » ; null = d'après ce qui a changé.</param>
    public void MarkDirty(string? name)
    {
        _state++;
        if (_isLate)
        {
            return;
        }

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
    private int _version;

    public ImageContentsCache(IDismService dism, IImageInventory inventory)
    {
        _dism = dism;
        _inventory = inventory;
    }

    public event EventHandler? Invalidated;

    /// <summary>Build du Windows de l'image, d'après son registre ; null s'il n'est pas lisible.</summary>
    internal Task<int?> ReadBuildAsync(string mountDirectory, CancellationToken cancellationToken = default) =>
        Task.Run(() => ImageVersionReader.ReadBuildAsync(_inventory, mountDirectory, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<AppxPackageInfo>> GetAppxAsync(DismImageRef image, bool refresh = false, CancellationToken cancellationToken = default) =>
        GetAsync("appx", image, refresh, _ => _dism.GetProvisionedAppxAsync(image, CancellationToken.None), cancellationToken);

    public Task<IReadOnlyList<CapabilityInfo>> GetCapabilitiesAsync(DismImageRef image, bool refresh = false, CancellationToken cancellationToken = default) =>
        GetAsync("capabilities", image, refresh, _ => _dism.GetCapabilitiesAsync(image, CancellationToken.None), cancellationToken);

    public Task<IReadOnlyList<FeatureInfo>> GetFeaturesAsync(DismImageRef image, bool refresh = false, CancellationToken cancellationToken = default) =>
        GetAsync("features", image, refresh, _ => _dism.GetFeaturesAsync(image, CancellationToken.None), cancellationToken);

    public Task<IReadOnlyList<PackageInfo>> GetPackagesAsync(DismImageRef image, bool refresh = false, CancellationToken cancellationToken = default) =>
        GetAsync("packages", image, refresh, _ => _dism.GetPackagesAsync(image, CancellationToken.None), cancellationToken);

    public Task<IReadOnlyList<DriverInfo>> GetDriversAsync(DismImageRef image, bool refresh = false, CancellationToken cancellationToken = default) =>
        GetAsync("drivers", image, refresh, _ => _dism.GetDriversAsync(image, false, CancellationToken.None), cancellationToken);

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
            _version++;
        }

        Invalidated?.Invoke(this, EventArgs.Empty);
    }

    /// <param name="load">
    /// Lecture. DISM finit la sienne même si la page est quittée : sa liste est prête au retour, et rien ne reste ouvert dans l'image.
    /// </param>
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
        var reading = ReadAsync();

        // L'échec d'une lecture que personne n'attend plus ne dérange personne.
        _ = reading.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return await reading.WaitAsync(cancellationToken).ConfigureAwait(false);

        async Task<IReadOnlyList<T>> ReadAsync()
        {
            try
            {
                int version;
                lock (_cache)
                {
                    if (!refresh && _cache.TryGetValue(key, out var cached))
                    {
                        return (IReadOnlyList<T>)cached;
                    }

                    version = _version;
                }

                var result = await load(cancellationToken).ConfigureAwait(false);
                lock (_cache)
                {
                    if (version == _version)
                    {
                        _cache[key] = result;
                    }
                }

                return result;
            }
            finally
            {
                gate.Release();
            }
        }
    }
}

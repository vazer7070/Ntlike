using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Downloads;
using Ntlike.App.Services.Source;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Linux;

namespace Ntlike.App.ViewModels.Downloads;

/// <summary>
/// Choix d'un fichier Linux : version, architecture, édition, fichier. Chaque liste dépend des précédentes ; ce que l'utilisateur a choisi
/// est gardé tant que la liste le contient.
/// </summary>
public sealed partial class LinuxDownloadChoiceViewModel : ObservableObject
{
    private const string DefaultArchitecture = "amd64";

    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    private readonly ILinuxCatalogs _source;
    private readonly TimeProvider _time;
    private readonly Dictionary<string, LinuxVersionList> _versionLists = new(StringComparer.Ordinal);
    private readonly Dictionary<(string System, string Version), LinuxFileList> _fileLists = new();
    private readonly List<string> _changedLists = new();
    private CancellationTokenSource? _loading;
    private bool _isRebuilding;

    private LinuxDownloadSystem? _system;
    private Choice<LinuxDownloadVersion>? _version;
    private Choice<string>? _architecture;
    private Choice<string>? _edition;
    private Choice<LinuxDownload>? _file;

    private string? _wantedVersion;
    private string _wantedArchitecture = DefaultArchitecture;
    private string? _wantedEdition;
    private string? _wantedFile;

    /// <summary>Lecture d'une liste en cours ; ce qui est déjà connu reste utilisable.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Notice), nameof(ActionText), nameof(ShowsPageLink), nameof(CanStart))]
    private bool _isLoading;

    /// <summary>Échec imprévu de la dernière lecture.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Notice))]
    private string? _error;

    public LinuxDownloadChoiceViewModel(ILinuxCatalogs source, TimeProvider? time = null)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Systèmes proposés.</summary>
    public IReadOnlyList<LinuxDownloadSystem> Systems => _source.Systems;

    /// <summary>Système choisi ; null = aucun système Linux.</summary>
    public LinuxDownloadSystem? System
    {
        get => _system;
        set
        {
            if (value == _system)
            {
                return;
            }

            // Une lecture du système précédent ne doit plus rien changer.
            _loading?.Cancel();
            _loading = null;
            _system = value;
            _wantedVersion = null;
            _wantedEdition = null;
            _wantedFile = null;
            Error = null;
            IsLoading = false;
            Rebuild();
            _ = EnsureLoadedAsync();
        }
    }

    public IReadOnlyList<Choice<LinuxDownloadVersion>> Versions { get; private set; } = [];

    public IReadOnlyList<Choice<string>> Architectures { get; private set; } = [];

    public IReadOnlyList<Choice<string>> Editions { get; private set; } = [];

    public IReadOnlyList<Choice<LinuxDownload>> Files { get; private set; } = [];

    // Une liste déroulante propose null quand son contenu change : ce n'est pas un choix.

    public Choice<LinuxDownloadVersion>? SelectedVersion
    {
        get => _version;
        set
        {
            if (Choose(value, _version, v => _wantedVersion = v.Version))
            {
                _ = EnsureLoadedAsync();
            }
        }
    }

    public Choice<string>? SelectedArchitecture
    {
        get => _architecture;
        set => Choose(value, _architecture, v => _wantedArchitecture = v);
    }

    public Choice<string>? SelectedEdition
    {
        get => _edition;
        set => Choose(value, _edition, v => _wantedEdition = v);
    }

    public Choice<LinuxDownload>? SelectedFile
    {
        get => _file;
        set => Choose(value, _file, v => _wantedFile = v.FileName);
    }

    /// <summary>Fichier choisi ; null si rien n'est connu.</summary>
    public LinuxDownload? File => _file?.Value;

    public bool CanDownload => File is not null;

    /// <summary>Le bouton principal a un effet : télécharger, ou ouvrir la page officielle.</summary>
    public bool CanStart => CanDownload || (_system is not null && !IsLoading);

    public string ActionText => CanDownload || IsLoading ? "Télécharger" : "Ouvrir la page officielle";

    /// <summary>Le lien « Page officielle » complète le bouton « Télécharger ».</summary>
    public bool ShowsPageLink => ActionText == "Télécharger";

    public string? PageAddress => _system?.Page;

    /// <summary>Taille du téléchargement, si elle est connue.</summary>
    public string? SizeText => File?.ShownSize is { } size ? DownloadText.Size(size) : null;

    /// <summary>Date des listes affichées et fin de la maintenance de la version.</summary>
    public string? DateText
    {
        get
        {
            var texts = new[]
            {
                (FileList?.Date ?? VersionList?.Date) is { } date ? "Liste du " + date.ToLocalTime().ToString("d", French) : null,
                _version?.Value is { EndOfSupport: { } end } version
                    ? (version.IsEnded(DateOnly.FromDateTime(_time.GetLocalNow().DateTime)) ? "Maintenance terminée le " : "Maintenance jusqu'au ") + end.ToString("d", French)
                    : null,
            }.Where(t => t is not null).ToList();
            return texts.Count == 0 ? null : string.Join(" · ", texts);
        }
    }

    /// <summary>Ce qui demande une action, en une phrase ; null si tout va bien.</summary>
    public string? Notice =>
        IsLoading || _system is not { IsListed: true } ? null
        : Error is not null ? Error
        : VersionList is null ? null
        : Versions.Count == 0 ? VersionList.Errors.FirstOrDefault() ?? "Aucune version trouvée chez l'éditeur."
        : FileList is null ? null
        : FileList.Files.Count == 0 ? FileList.Errors.FirstOrDefault() ?? "Aucun fichier chez l'éditeur pour cette version."
        : FileList.Errors.FirstOrDefault() ?? VersionList.Errors.FirstOrDefault()
            ?? (File is { HasChecksum: false } ? "Sans empreinte publiée : fichier non vérifiable." : null);

    private LinuxVersionList? VersionList => _system is null ? null : _versionLists.GetValueOrDefault(_system.Id);

    private LinuxFileList? FileList => _system is null || _version is null ? null : _fileLists.GetValueOrDefault((_system.Id, _version.Value.Version));

    /// <summary>Lit les versions, puis les fichiers de la version choisie, s'ils ne sont pas encore connus.</summary>
    public Task EnsureLoadedAsync() =>
        _system is not { IsListed: true } || (VersionList is { Versions.Count: > 0 } && FileList is { Files.Count: > 0 }) ? Task.CompletedTask : ReadAsync(refresh: false);

    /// <summary>Complète le fichier choisi avant son téléchargement.</summary>
    public Task<LinuxDownload> ResolveAsync(LinuxDownload file, CancellationToken cancellationToken = default) => _source.ResolveAsync(file, cancellationToken);

    /// <summary>Relit les listes chez l'éditeur.</summary>
    [RelayCommand]
    private Task RefreshAsync() => _system is { IsListed: true } ? ReadAsync(refresh: true) : Task.CompletedTask;

    /// <summary>Lit ce qui manque au choix ; une nouvelle lecture remplace la précédente.</summary>
    private async Task ReadAsync(bool refresh)
    {
        // Pas de Dispose : la lecture remplacée peut encore s'en servir, et la source n'a pas de minuterie.
        _loading?.Cancel();
        var loading = _loading = new CancellationTokenSource();
        var system = _system!.Id;
        Error = null;
        IsLoading = true;
        try
        {
            if (refresh || VersionList is not { Versions.Count: > 0 })
            {
                var versions = await _source.GetVersionsAsync(system, refresh, loading.Token).ConfigureAwait(true);
                if (loading != _loading)
                {
                    return;
                }

                _versionLists[system] = versions;
                Rebuild();
            }

            if (_version?.Value.Version is { } version && (refresh || FileList is not { Files.Count: > 0 }))
            {
                var files = await _source.GetFilesAsync(system, version, refresh, loading.Token).ConfigureAwait(true);
                if (loading == _loading)
                {
                    _fileLists[(system, version)] = files;
                }
            }
        }
        catch (OperationCanceledException) when (loading.IsCancellationRequested)
        {
            // Remplacée par une autre lecture.
        }
        catch (Exception ex) when (ex is DownloadException || SourceErrors.IsExpected(ex))
        {
            if (loading == _loading)
            {
                Error = ex.Message;
            }
        }
        finally
        {
            if (loading == _loading)
            {
                IsLoading = false;
                Rebuild();
            }
        }
    }

    private bool Choose<T>(Choice<T>? value, Choice<T>? current, Action<T> remember)
    {
        if (value is null || _isRebuilding || value == current)
        {
            return false;
        }

        remember(value.Value);
        Error = null;
        Rebuild();
        return true;
    }

    private void Rebuild()
    {
        _isRebuilding = true;
        try
        {
            Versions = Replace(Versions, (VersionList?.Versions ?? []).Select(v => new Choice<LinuxDownloadVersion>(v, v.Name)), nameof(Versions));
            _version = Versions.FirstOrDefault(v => v.Value.Version == _wantedVersion) ?? Versions.FirstOrDefault(v => v.Value == VersionList?.Default);

            var files = FileList?.Files ?? [];
            var proposed = FileList?.Default;
            Architectures = Replace(
                Architectures,
                files.Select(ArchitectureOf).Distinct(StringComparer.Ordinal).OrderBy(ArchitectureRank).ThenBy(a => a, StringComparer.Ordinal)
                    .Select(a => new Choice<string>(a, a.Length == 0 ? "Autre" : a)),
                nameof(Architectures));
            _architecture = Architectures.FirstOrDefault(a => a.Value == _wantedArchitecture)
                ?? Architectures.FirstOrDefault(a => proposed is not null && a.Value == ArchitectureOf(proposed))
                ?? Architectures.FirstOrDefault();

            files = files.Where(f => ArchitectureOf(f) == _architecture?.Value).ToList();
            Editions = Replace(Editions, files.Select(f => f.Edition).Distinct(StringComparer.Ordinal).Select(e => new Choice<string>(e, e)), nameof(Editions));
            _edition = Editions.FirstOrDefault(e => e.Value == _wantedEdition) ?? Editions.FirstOrDefault(e => e.Value == proposed?.Edition) ?? Editions.FirstOrDefault();

            files = files.Where(f => f.Edition == _edition?.Value).ToList();
            Files = Replace(Files, files.Select(f => new Choice<LinuxDownload>(f, f.FileName)), nameof(Files));
            _file = Files.FirstOrDefault(f => f.Value.FileName == _wantedFile) ?? Files.FirstOrDefault(f => f.Value == proposed) ?? Files.FirstOrDefault();

            foreach (var list in _changedLists)
            {
                OnPropertyChanged(list);
            }
        }
        finally
        {
            _changedLists.Clear();
            _isRebuilding = false;
        }

        // Tout dépend du choix.
        OnPropertyChanged(string.Empty);
    }

    private static string ArchitectureOf(LinuxDownload file) => file.Architecture ?? string.Empty;

    /// <summary>Les plus courantes d'abord, celle qu'aucun nom ne dit en dernier.</summary>
    private static int ArchitectureRank(string architecture) => architecture switch
    {
        DefaultArchitecture => 0,
        "arm64" => 1,
        "" => 3,
        _ => 2,
    };

    /// <summary>Garde la liste affichée si son contenu n'a pas changé : une liste déroulante ouverte n'est pas perturbée.</summary>
    private IReadOnlyList<Choice<T>> Replace<T>(IReadOnlyList<Choice<T>> current, IEnumerable<Choice<T>> items, string property)
    {
        var list = items.ToList();
        if (list.SequenceEqual(current))
        {
            return current;
        }

        _changedLists.Add(property);
        return list;
    }
}

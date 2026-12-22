using System.Text.RegularExpressions;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>Régions dans lesquelles une application est provisionnée.</summary>
public enum AppRegionMode
{
    All,

    /// <summary>Liste de codes de pays.</summary>
    List,

    /// <summary>Option absente de la commande.</summary>
    Unspecified,
}

/// <summary>Ligne de la liste des applications à provisionner : un <see cref="AppxProvisioning"/> du preset et ses remarques.</summary>
public sealed partial class AppPackageItem : IntegrationItem
{
    /// <summary>Filtre des boîtes de dialogue.</summary>
    internal const string FileFilter = "Applications (*.msix;*.msixbundle;*.appx;*.appxbundle)|*.msix;*.msixbundle;*.appx;*.appxbundle|Tous les fichiers (*.*)|*.*";

    /// <summary>Valeur de <c>/Region</c> qui désigne toutes les régions.</summary>
    internal const string AllRegions = "all";

    private const string LicenseFilter = "Licences (*.xml)|*.xml|Tous les fichiers (*.*)|*.*";

    /// <summary>Remarques déjà données par le champ « Paquet » (chemin vide).</summary>
    private static readonly HashSet<string> PathCodes = new(StringComparer.Ordinal) { "NTL-COMP-016", "NTL-PRESET-026" };

    private AppRegionMode _regionMode;
    private string _regionList;
    private bool _usesLicense;
    private string? _previousLicense;

    internal AppPackageItem(AppxProvisioning model, IDialogService dialogs, Func<IntegrationPaths> paths, Action changed)
        : base(changed)
    {
        Model = model;
        _usesLicense = model.LicensePath is not null;
        _regionMode = string.IsNullOrWhiteSpace(model.Regions) ? AppRegionMode.Unspecified
            : model.Regions.Trim().Equals(AllRegions, StringComparison.OrdinalIgnoreCase) ? AppRegionMode.All
            : AppRegionMode.List;
        _regionList = _regionMode == AppRegionMode.List ? model.Regions! : string.Empty;
        Path = new PathFieldViewModel(() => model.PackagePath, value => model.PackagePath = value ?? string.Empty, PathChanged, dialogs, paths)
        {
            Label = "Paquet de l'application",
            Placeholder = @"ex. {preset}\Applications\Contoso.App_1.0.0.0_x64.msixbundle",
            FileFilter = FileFilter,
            Validate = path => path.Length == 0 ? "Indiquez un paquet .msix, .msixbundle, .appx ou .appxbundle." : null,
        };
        License = new PathFieldViewModel(() => model.LicensePath, value => model.LicensePath = value, LicenseChanged, dialogs, paths)
        {
            Label = "Fichier de licence",
            Placeholder = "ex. Contoso.App_License1.xml",
            FileFilter = LicenseFilter,
            Validate = path => _usesLicense && path.Length == 0 ? "Indiquez le fichier de licence, ou choisissez de l'ignorer." : null,
        };
        Dependencies = new PathListEditorViewModel(
            () => model.DependencyPackagePaths,
            DependenciesChanged,
            dialogs,
            () => InitialDirectory(paths()),
            path => AppPackageFiles.IsPackage(path) ? null : "un paquet .msix, .msixbundle, .appx ou .appxbundle est attendu.")
        {
            AllowFolders = false,
            FileFilter = FileFilter,
            DialogTitle = "Ajouter des dépendances",
            EmptyText = "Aucune dépendance déclarée.",
        };
    }

    internal AppxProvisioning Model { get; }

    // ----- Dépendances -----

    /// <summary>Bibliothèques partagées installées avec l'application (<c>/DependencyPackagePath</c>).</summary>
    public PathListEditorViewModel Dependencies { get; }

    public string DependenciesText => Dependencies.Count == 0 ? "Aucune" : IntegrationText.Count(Dependencies.Count, "paquet");

    // ----- Licence -----

    public PathFieldViewModel License { get; }

    /// <summary>Un fichier de licence accompagne l'application ; sinon la licence est ignorée (<c>/SkipLicense</c>).</summary>
    public bool UsesLicense
    {
        get => _usesLicense;
        set
        {
            if (_usesLicense == value)
            {
                return;
            }

            // Le chemin est conservé pour un éventuel retour en arrière.
            _usesLicense = value;
            _previousLicense = Model.LicensePath ?? _previousLicense;
            Model.LicensePath = value ? _previousLicense : null;
            OnPropertyChanged(nameof(UsesLicense));
            OnPropertyChanged(nameof(SkipLicense));
            License.Reload();
            LicenseChanged();
        }
    }

    public bool SkipLicense
    {
        get => !UsesLicense;
        set => UsesLicense = !value;
    }

    public string LicenseText => !UsesLicense ? "Ignorée"
        : WinPath.GetFileName(Model.LicensePath ?? string.Empty) is { Length: > 0 } name ? name
        : "À indiquer";

    // ----- Régions -----

    public IReadOnlyList<Choice<AppRegionMode>> RegionModes { get; } =
    [
        new(AppRegionMode.All, "Toutes les régions (recommandé)"),
        new(AppRegionMode.List, "Seulement ces régions"),
        new(AppRegionMode.Unspecified, "Non précisées"),
    ];

    public AppRegionMode RegionMode
    {
        get => _regionMode;
        set
        {
            if (_regionMode != value)
            {
                _regionMode = value;
                WriteRegions();
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsRegionList));
            }
        }
    }

    public bool IsRegionList => RegionMode == AppRegionMode.List;

    /// <summary>Codes de pays séparés par des points-virgules (<c>FR;BE;CH</c>).</summary>
    public string RegionList
    {
        get => _regionList;
        set
        {
            if (SetProperty(ref _regionList, value ?? string.Empty))
            {
                WriteRegions();
            }
        }
    }

    public string? RegionError => !IsRegionList || RegionCodes().IsMatch(_regionList) ? null
        : _regionList.Trim().Length == 0 ? "Indiquez au moins un pays, ou choisissez toutes les régions."
        : "Codes de pays à deux ou trois lettres attendus, séparés par des points-virgules (FR;BE;CH).";

    public string RegionsText => RegionMode switch
    {
        AppRegionMode.All => "Toutes",
        AppRegionMode.Unspecified => "Non précisées",
        _ => Model.Regions ?? "À indiquer",
    };

    private protected override string? FieldError => Path.Error ?? License.Error ?? RegionError;

    private protected override string ModelPath => Model.PackagePath;

    private protected override bool ModelEnabled
    {
        get => Model.Enabled;
        set => Model.Enabled = value;
    }

    /// <summary>Rattache des fichiers livrés avec l'application.</summary>
    /// <returns>Vrai si le preset a changé.</returns>
    internal bool Attach(IReadOnlyList<string> dependencies, string? license)
    {
        var changed = Dependencies.AddRange(dependencies) > 0;
        if (license is not null && Model.LicensePath != license)
        {
            Model.LicensePath = license;
            _usesLicense = true;
            OnPropertyChanged(nameof(UsesLicense));
            OnPropertyChanged(nameof(SkipLicense));
            License.Reload();
            LicenseChanged();
            changed = true;
        }

        return changed;
    }

    /// <summary>Affiche les remarques de l'analyse (null = pas encore analysée).</summary>
    /// <param name="image">Architecture de l'édition choisie, ou inconnue.</param>
    internal void ApplyAnalysis(IReadOnlyList<ValidationIssue>? issues, ImageArchitecture image)
    {
        var lines = (issues ?? []).Where(i => !PathCodes.Contains(i.Code)).Select(IssueLine.From).ToList();
        if (Enabled)
        {
            lines.AddRange(Model.DependencyPackagePaths.Prepend(Model.PackagePath)
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => (Name: WinPath.GetFileName(p), Architecture: AppPackageFiles.ArchitectureOf(p)))
                .Where(p => AppPackageFiles.IsIncompatible(p.Architecture, image))
                .Select(p => new IssueLine(
                    IssueSeverity.Warning,
                    $"{p.Name} : paquet {IntegrationText.Architecture(p.Architecture)}, alors que l'édition choisie est {IntegrationText.Architecture(image)}.")));
        }

        Issues.Set(lines);
    }

    private void WriteRegions()
    {
        // DISM attend une liste sans espace ; la saisie, elle, reste telle quelle.
        var list = string.Concat(_regionList.Where(c => !char.IsWhiteSpace(c))).Trim(';');
        var regions = RegionMode switch
        {
            AppRegionMode.All => AllRegions,
            AppRegionMode.List when list.Length > 0 => list,
            _ => null,
        };
        OnPropertyChanged(nameof(RegionError));
        if (Model.Regions != regions)
        {
            Model.Regions = regions;
            Changed();
        }

        OnPropertyChanged(nameof(RegionsText));
        RefreshAttention();
    }

    private void LicenseChanged()
    {
        OnPropertyChanged(nameof(LicenseText));
        RefreshAttention();
        Changed();
    }

    private void DependenciesChanged()
    {
        OnPropertyChanged(nameof(DependenciesText));
        Changed();
    }

    private string? InitialDirectory(IntegrationPaths paths) =>
        paths.Resolve(Model.PackagePath) is { } package ? WinPath.GetDirectoryName(package) : paths.PresetDirectory;

    [GeneratedRegex(@"^\s*[A-Za-z]{2,3}(\s*;\s*[A-Za-z]{2,3})*\s*;?\s*$")]
    private static partial Regex RegionCodes();
}

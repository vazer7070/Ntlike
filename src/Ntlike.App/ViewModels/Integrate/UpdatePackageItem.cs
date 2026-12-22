using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>Fichier de mise à jour trouvé, avec son type.</summary>
public sealed record UpdateFileLine(string Name, string Kind, string Path);

/// <summary>Ligne de la liste des mises à jour : un <see cref="UpdatePackage"/> du preset et ce que l'analyse en sait.</summary>
public sealed partial class UpdatePackageItem : ObservableObject
{
    private const int MaxListedFiles = 200;

    private static readonly IReadOnlyList<Choice<UpdateKind>> Kinds = Choices.ForEnum<UpdateKind>(
        kind => kind == UpdateKind.Auto ? "Détection automatique" : IntegrationText.Capitalize(UpdateClassifier.KindLabel(kind)));

    private readonly Action _changed;
    private readonly Action<UpdatePackageItem> _orderChanged;
    private string _orderText;

    /// <param name="changed">Appelé après chaque modification.</param>
    /// <param name="orderChanged">Appelé en plus quand l'ordre imposé change.</param>
    internal UpdatePackageItem(UpdatePackage model, IDialogService dialogs, Func<IntegrationPaths> paths, Action changed, Action<UpdatePackageItem> orderChanged)
    {
        Model = model;
        _changed = changed;
        _orderChanged = orderChanged;
        _orderText = FormatOrder(model.Order);
        Path = new PathFieldViewModel(() => model.Path, value => model.Path = value ?? string.Empty, OnPathChanged, dialogs, paths)
        {
            Label = "Mise à jour",
            Placeholder = @"ex. {preset}\MisesAJour ou D:\MAJ\windows11.0-kb5043080-x64.msu",
            FileFilter = UpdatesFilter,
            AllowFolder = true,
            Validate = path => path.Length == 0 ? "Indiquez un fichier .msu ou .cab, ou un dossier." : null,
        };
        Targets = new ImageTargetsViewModel(() => model.Targets, value => model.Targets = value, changed);
        ApplyAnalysis(null);
    }

    /// <summary>Filtre des boîtes de dialogue.</summary>
    internal const string UpdatesFilter = "Mises à jour Windows (*.msu;*.cab)|*.msu;*.cab|Tous les fichiers (*.*)|*.*";

    internal UpdatePackage Model { get; }

    public PathFieldViewModel Path { get; }

    public ImageTargetsViewModel Targets { get; }

    /// <summary>Remarques sur ce paquet.</summary>
    public IssueListViewModel Issues { get; } = new();

    public IReadOnlyList<Choice<UpdateKind>> KindChoices => Kinds;

    /// <summary>Nom du fichier ou du dossier.</summary>
    public string Name => WinPath.GetFileName(Model.Path) is { Length: > 0 } name ? name : Model.Path.Length > 0 ? Model.Path : "(chemin à indiquer)";

    /// <summary>Emplacement, pour distinguer deux paquets de même nom.</summary>
    public string? Location => WinPath.GetDirectoryName(Model.Path);

    public bool Enabled
    {
        get => Model.Enabled;
        set
        {
            if (Model.Enabled != value)
            {
                Model.Enabled = value;
                OnPropertyChanged();
                _changed();
            }
        }
    }

    public UpdateKind Kind
    {
        get => Model.Kind;
        set
        {
            if (Model.Kind != value)
            {
                Model.Kind = value;
                OnPropertyChanged();
                _changed();
            }
        }
    }

    public bool Recurse
    {
        get => Model.Recurse;
        set
        {
            if (Model.Recurse != value)
            {
                Model.Recurse = value;
                OnPropertyChanged();
                _changed();
            }
        }
    }

    /// <summary>Ordre imposé (nombre entier), vide si aucun.</summary>
    public string OrderText
    {
        get => _orderText;
        set
        {
            if (!SetProperty(ref _orderText, value ?? string.Empty))
            {
                return;
            }

            OnPropertyChanged(nameof(OrderError));
            if (OrderError is null && ParseOrder(_orderText) != Model.Order)
            {
                Model.Order = ParseOrder(_orderText);
                OnPropertyChanged(nameof(Order));
                _changed();
                _orderChanged(this);
            }
        }
    }

    public string? OrderError =>
        string.IsNullOrWhiteSpace(_orderText) || ParseOrder(_orderText) is not null ? null : "Nombre entier attendu (laissez vide pour suivre la liste).";

    public int? Order => Model.Order;

    /// <summary>Le chemin désigne un dossier : l'option « sous-dossiers » a un sens.</summary>
    [ObservableProperty]
    private bool _isFolder;

    /// <summary>Type retenu, pour la liste.</summary>
    [ObservableProperty]
    private string _kindText = string.Empty;

    /// <summary>Numéro KB du fichier, ou null.</summary>
    [ObservableProperty]
    private string? _kbText;

    [ObservableProperty]
    private string? _architectureText;

    /// <summary>Résultat de la détection, en clair (d'où vient le type, contenu du dossier).</summary>
    [ObservableProperty]
    private string? _detection;

    /// <summary>Contenu d'un dossier.</summary>
    [ObservableProperty]
    private IReadOnlyList<UpdateFileLine> _files = [];

    /// <summary>Relit l'ordre imposé (renumérotation de la liste).</summary>
    internal void RefreshOrder()
    {
        _orderText = FormatOrder(Model.Order);
        OnPropertyChanged(nameof(OrderText));
        OnPropertyChanged(nameof(OrderError));
        OnPropertyChanged(nameof(Order));
    }

    /// <summary>
    /// Affiche le résultat de l'analyse. Sans analyse (null), le type est déduit du seul nom : rien n'est lu sur le disque.
    /// </summary>
    internal void ApplyAnalysis(UpdatePackageAnalysis? analysis)
    {
        var hasPath = !string.IsNullOrWhiteSpace(Model.Path);
        var looksLikeFile = hasPath && UpdateClassifier.PackageExtensions.Contains(WinPath.GetExtension(Model.Path).ToLowerInvariant());
        IsFolder = analysis?.State switch
        {
            UpdatePathState.File => false,
            UpdatePathState.Folder => true,
            _ => hasPath && !looksLikeFile,
        };

        if (analysis?.State == UpdatePathState.Folder)
        {
            ShowFolder(analysis.Files);
        }
        else if (hasPath)
        {
            ShowFile(analysis is { Files: [var file] } ? file
                : looksLikeFile ? UpdateClassifier.Classify(Model.Path, Model.Kind)
                : UpdateClassifier.ClassifyFolder(Model.Path, Model.Kind));
        }
        else
        {
            KindText = string.Empty;
            KbText = null;
            ArchitectureText = null;
            Detection = null;
            Files = [];
        }

        Issues.Set(analysis is null ? [] : StateIssues(analysis).Concat(analysis.Issues.Select(IssueLine.From)));
    }

    private static IEnumerable<IssueLine> StateIssues(UpdatePackageAnalysis analysis)
    {
        if (analysis is { State: UpdatePathState.Unknown, Path: null } && analysis.Issues.Count == 0)
        {
            yield return new IssueLine(IssueSeverity.Info, "Le chemin dépend d'un support qui n'est pas ouvert : le contenu n'a pas pu être vérifié.");
        }
        else if (analysis is { State: UpdatePathState.Missing } && analysis.Issues.All(i => i.Severity < IssueSeverity.Error))
        {
            yield return new IssueLine(IssueSeverity.Warning, "Fichier ou dossier introuvable sur cet ordinateur.");
        }
    }

    private void ShowFile(UpdateFileInfo file)
    {
        KindText = IntegrationText.Capitalize(UpdateClassifier.KindLabel(file.Kind));
        KbText = file.KbNumber is { } kb ? $"KB{kb}" : null;
        ArchitectureText = IntegrationText.Architecture(file.Architecture);
        Detection = $"{KindText} — " + file.KindSource switch
        {
            UpdateKindSource.Explicit => "type choisi ci-contre.",
            UpdateKindSource.FileName => "d'après le nom du fichier.",
            UpdateKindSource.Folder => "d'après le nom du dossier.",
            _ when file.IsFolder => "le contenu du dossier sera classé fichier par fichier.",
            _ when file.Kind == UpdateKind.Cumulative => "par défaut pour un fichier .msu ; précisez le type si le nom est trompeur.",
            _ => "type non reconnu ; précisez-le si besoin.",
        };
        if (file.IsFolder && file.KindSource == UpdateKindSource.Default)
        {
            KindText = "Dossier";
        }

        Files = [];
    }

    private void ShowFolder(IReadOnlyList<UpdateFileInfo> files)
    {
        var kinds = files.GroupBy(f => f.Kind).OrderBy(g => g.Key).ToList();
        KindText = kinds is [var single]
            ? $"{IntegrationText.Capitalize(UpdateClassifier.KindLabel(single.Key))}{(files.Count > 1 ? $" ({files.Count})" : string.Empty)}"
            : $"Dossier ({IntegrationText.Count(files.Count, "paquet")})";
        KbText = files is [{ KbNumber: { } kb }] ? $"KB{kb}" : null;
        var architectures = files.Select(f => IntegrationText.Architecture(f.Architecture)).OfType<string>().Distinct().ToList();
        ArchitectureText = architectures.Count == 0 ? null : string.Join(", ", architectures);
        Detection = files.Count == 0
            ? "Aucun fichier .msu ou .cab dans ce dossier."
            : $"{IntegrationText.Count(files.Count, "paquet")} : " + string.Join(", ", kinds.Select(g => $"{UpdateClassifier.KindLabel(g.Key)} ({g.Count()})")) + ".";
        Files = files.Take(MaxListedFiles)
            .Select(f => new UpdateFileLine(f.FileName, IntegrationText.Capitalize(UpdateClassifier.KindLabel(f.Kind)), f.Path))
            .ToList();
    }

    private void OnPathChanged()
    {
        ApplyAnalysis(null);
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Location));
        _changed();
    }

    private static string FormatOrder(int? order) => order?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    private static int? ParseOrder(string text) =>
        int.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : null;
}

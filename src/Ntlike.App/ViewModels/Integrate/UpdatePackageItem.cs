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

/// <summary>Fichier de mise à jour trouvé dans un dossier, avec son type.</summary>
public sealed record UpdateFileLine(string Name, string Kind, string Path);

/// <summary>Ligne de la liste des mises à jour : un <see cref="UpdatePackage"/> du preset et ce que l'analyse en sait.</summary>
public sealed partial class UpdatePackageItem : IntegrationItem
{
    /// <summary>Filtre des boîtes de dialogue.</summary>
    internal const string FileFilter = "Mises à jour Windows (*.msu;*.cab)|*.msu;*.cab|Tous les fichiers (*.*)|*.*";

    private const int MaxListedFiles = 200;

    private static readonly IReadOnlyList<Choice<UpdateKind>> Kinds = Choices.ForEnum<UpdateKind>(
        kind => kind == UpdateKind.Auto ? "Détection automatique" : IntegrationText.Capitalize(UpdateClassifier.KindLabel(kind)));

    /// <summary>Remarques déjà données par le champ « Emplacement » (chemin vide).</summary>
    private static readonly HashSet<string> PathCodes = new(StringComparer.Ordinal) { "NTL-UPD-001", "NTL-PRESET-026" };

    private readonly Action<UpdatePackageItem> _orderChanged;
    private string _orderText;

    /// <param name="changed">Appelé après chaque modification.</param>
    /// <param name="orderChanged">Appelé en plus quand l'ordre imposé change.</param>
    internal UpdatePackageItem(UpdatePackage model, IDialogService dialogs, Func<IntegrationPaths> paths, Action changed, Action<UpdatePackageItem> orderChanged)
        : base(changed)
    {
        Model = model;
        _orderChanged = orderChanged;
        _orderText = FormatOrder(model.Order);
        Path = new PathFieldViewModel(() => model.Path, value => model.Path = value ?? string.Empty, PathChanged, dialogs, paths)
        {
            Label = "Mise à jour",
            Placeholder = @"ex. {preset}\MisesAJour ou D:\MAJ\windows11.0-kb5043080-x64.msu",
            FileFilter = FileFilter,
            AllowFolder = true,
            Validate = path => path.Length == 0 ? "Indiquez un fichier .msu ou .cab, ou un dossier." : null,
        };
        Targets = new ImageTargetsViewModel(() => model.Targets, value => model.Targets = value, Changed);
        ApplyAnalysis(null);
    }

    internal UpdatePackage Model { get; }

    public ImageTargetsViewModel Targets { get; }

    public IReadOnlyList<Choice<UpdateKind>> KindChoices => Kinds;

    public UpdateKind Kind
    {
        get => Model.Kind;
        set
        {
            if (Model.Kind != value)
            {
                Model.Kind = value;
                OnPropertyChanged();
                Changed();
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
                Changed();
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
                Changed();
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

    private protected override string ModelPath => Model.Path;

    private protected override bool ModelEnabled
    {
        get => Model.Enabled;
        set => Model.Enabled = value;
    }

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

        Issues.Set(analysis is null ? [] : [.. StateIssues(analysis), .. analysis.Issues.Where(i => !PathCodes.Contains(i.Code)).Select(IssueLine.From)]);
    }

    private IEnumerable<IssueLine> StateIssues(UpdatePackageAnalysis analysis)
    {
        if (analysis.Path is null && IntegrationPaths.UsesMedia(Model.Path))
        {
            yield return new IssueLine(IssueSeverity.Info, "Le chemin dépend d'un support qui n'est pas ouvert : le contenu n'a pas pu être vérifié.");
        }
        else if (analysis.State == UpdatePathState.Missing && analysis.Issues.All(i => i.Severity < IssueSeverity.Error))
        {
            // Un élément désactivé n'est pas utilisé : son absence n'est qu'une information.
            yield return new IssueLine(Enabled ? IssueSeverity.Warning : IssueSeverity.Info, "Fichier ou dossier introuvable sur cet ordinateur.");
        }
    }

    private void ShowFile(UpdateFileInfo file)
    {
        KindText = file.IsFolder && file.KindSource == UpdateKindSource.Default ? "Dossier" : IntegrationText.Capitalize(UpdateClassifier.KindLabel(file.Kind));
        KbText = file.KbNumber is { } kb ? $"KB{kb}" : null;
        ArchitectureText = IntegrationText.Architecture(file.Architecture);
        Detection = file switch
        {
            { KindSource: UpdateKindSource.Explicit } => null,
            { KindSource: UpdateKindSource.FileName } => $"{KindText}, d'après le nom du fichier.",
            { KindSource: UpdateKindSource.Folder } => $"{KindText}, d'après le nom du dossier.",
            { IsFolder: true } => "Chaque fichier du dossier sera classé séparément.",
            { Kind: UpdateKind.Cumulative } => "Mise à jour cumulative, supposée d'après l'extension .msu : précisez le type si ce n'est pas le cas.",
            _ => "Type non reconnu : précisez-le si besoin.",
        };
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
            ? null
            : $"{IntegrationText.Count(files.Count, "paquet")} : " + string.Join(", ", kinds.Select(g => $"{UpdateClassifier.KindLabel(g.Key)} ({g.Count()})")) + ".";
        Files = files.Take(MaxListedFiles)
            .Select(f => new UpdateFileLine(IntegrationText.WithoutHash(f.FileName), IntegrationText.Capitalize(UpdateClassifier.KindLabel(f.Kind)), f.Path))
            .ToList();
    }

    private protected override void PathChanged()
    {
        ApplyAnalysis(null);
        base.PathChanged();
    }

    private static string FormatOrder(int? order) => order?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    private static int? ParseOrder(string text) =>
        int.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : null;
}

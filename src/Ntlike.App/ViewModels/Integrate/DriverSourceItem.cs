using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>Ligne de la liste des sources de pilotes : une <see cref="DriverSource"/> du preset et ce que l'on sait de son contenu.</summary>
public sealed partial class DriverSourceItem : IntegrationItem
{
    /// <summary>Filtre des boîtes de dialogue.</summary>
    internal const string FileFilter = "Fichiers d'information de pilote (*.inf)|*.inf|Tous les fichiers (*.*)|*.*";

    internal DriverSourceItem(DriverSource model, IDialogService dialogs, Func<IntegrationPaths> paths, Action changed)
        : base(changed)
    {
        Model = model;
        Path = new PathFieldViewModel(() => model.Path, value => model.Path = value ?? string.Empty, PathChanged, dialogs, paths)
        {
            Label = "Source de pilotes",
            Placeholder = @"ex. {preset}\Pilotes\OptiPlex7020 ou D:\Pilotes\Reseau\e1d.inf",
            FileFilter = FileFilter,
            AllowFolder = true,
            Validate = path => path.Length == 0 ? "Indiquez un dossier de pilotes ou un fichier .inf." : null,
        };
        Targets = new ImageTargetsViewModel(() => model.Targets, value => model.Targets = value, Changed);
        ApplyState(null, null);
    }

    internal DriverSource Model { get; }

    public ImageTargetsViewModel Targets { get; }

    /// <summary>Libellé, ou à défaut nom du fichier ou du dossier.</summary>
    public override string Name => string.IsNullOrWhiteSpace(Model.Label) ? base.Name : Model.Label.Trim();

    /// <summary>Chemin complet quand un libellé remplace le nom du dossier.</summary>
    public string? Caption => string.IsNullOrWhiteSpace(Model.Label) ? Location : Model.Path;

    /// <summary>Libellé facultatif, repris dans le plan et le journal.</summary>
    public string Label
    {
        get => Model.Label ?? string.Empty;
        set
        {
            var label = string.IsNullOrWhiteSpace(value) ? null : value;
            if (Model.Label != label)
            {
                Model.Label = label;
                OnPropertyChanged();
                OnPropertyChanged(nameof(Name));
                OnPropertyChanged(nameof(Caption));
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

    /// <summary>Le chemin désigne un dossier : l'option « sous-dossiers » a un sens.</summary>
    [ObservableProperty]
    private bool _isFolder;

    /// <summary>Contenu de la source, pour la liste.</summary>
    [ObservableProperty]
    private string? _contentText;

    private protected override string ModelPath => Model.Path;

    private protected override bool ModelEnabled
    {
        get => Model.Enabled;
        set => Model.Enabled = value;
    }

    /// <summary>Affiche l'état de la source (null = pas encore vérifiée : rien n'est lu sur le disque).</summary>
    /// <param name="notice">Avertissement supplémentaire (images non traitées), ou null.</param>
    internal void ApplyState(DriverSourceState? state, string? notice)
    {
        IsFolder = state?.State switch
        {
            DriverPathState.InfFile or DriverPathState.OtherFile => false,
            DriverPathState.Folder => true,
            _ => Model.Path.Length > 0 && !WinPath.GetExtension(Model.Path).Equals(".inf", StringComparison.OrdinalIgnoreCase),
        };
        ContentText = state switch
        {
            { State: DriverPathState.InfFile } => "1 pilote",
            { State: DriverPathState.Folder } => state.InfCount == 0 ? "Aucun pilote" : IntegrationText.Count(state.InfCount, "pilote"),
            { State: DriverPathState.Missing } => "Introuvable",
            { State: DriverPathState.OtherFile } => "Fichier non reconnu",
            _ => null,
        };

        var issues = new List<IssueLine>();
        if (state is not null && StateIssue(state) is { } issue)
        {
            issues.Add(issue);
        }

        if (notice is not null)
        {
            issues.Add(new IssueLine(IssueSeverity.Warning, notice));
        }

        Issues.Set(issues);
    }

    private IssueLine? StateIssue(DriverSourceState state) => state switch
    {
        { State: DriverPathState.Unknown } when IntegrationPaths.UsesMedia(Model.Path) =>
            new(IssueSeverity.Info, "Le chemin dépend d'un support qui n'est pas ouvert : le contenu n'a pas pu être vérifié."),
        { State: DriverPathState.Missing } => new(Enabled ? IssueSeverity.Error : IssueSeverity.Info, "Fichier ou dossier introuvable sur cet ordinateur."),
        { State: DriverPathState.OtherFile } => new(
            Enabled ? IssueSeverity.Error : IssueSeverity.Info,
            "Un fichier .inf ou un dossier est attendu. Décompressez d'abord les archives et les programmes d'installation (.zip, .cab, .exe)."),
        { State: DriverPathState.Folder, InfCount: 0 } => new(
            Enabled ? IssueSeverity.Warning : IssueSeverity.Info,
            Recurse ? "Aucun fichier .inf dans ce dossier." : "Aucun fichier .inf à la racine de ce dossier : cochez « Parcourir les sous-dossiers » s'ils sont plus bas."),
        _ => null,
    };

    private protected override void PathChanged()
    {
        ApplyState(null, null);
        OnPropertyChanged(nameof(Caption));
        base.PathChanged();
    }
}

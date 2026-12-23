using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Desktop;
using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Files;
using Ntlike.Core.Linux;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Linux.Rows;

/// <summary>Texte de plusieurs lignes, en chasse fixe.</summary>
public sealed record RowBlock(TextFieldViewModel Field);

/// <summary>Deux champs côte à côte.</summary>
public sealed record RowPair(object Left, object Right);

/// <summary>Action secondaire d'un champ.</summary>
public sealed record RowLink(string Label, ICommand Command);

/// <summary>Champ libre avec des valeurs à choisir ; <see cref="Choices"/> peut arriver plus tard que le champ.</summary>
public sealed partial class RowSuggestion(TextFieldViewModel field) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChoices))]
    private IReadOnlyList<Choice<string>> _choices = [];

    public TextFieldViewModel Field { get; } = field;

    public bool HasChoices => Choices.Count > 0;
}

/// <summary>Case d'une propriété du preset.</summary>
public sealed partial class RowCheck(string label, Func<bool> read, Action<bool> write, Action changed) : ObservableObject
{
    [ObservableProperty]
    private FieldIssue? _issue;

    public string Label { get; } = label;

    public string? ToolTip { get; init; }

    public bool IsChecked
    {
        get => read();
        set
        {
            if (read() != value)
            {
                write(value);
                OnPropertyChanged();
                changed();
            }
        }
    }

    public void Reload() => OnPropertyChanged(nameof(IsChecked));
}

/// <summary>Liste du preset que des lignes modifient.</summary>
/// <param name="Path">Chemin de la liste sous <c>linux</c> (<c>files.write</c>).</param>
/// <param name="List">Accès à la liste.</param>
/// <param name="Name">Première colonne.</param>
/// <param name="Kind">Deuxième colonne.</param>
/// <param name="Extra">Troisième colonne.</param>
/// <param name="Build">Crée les champs du panneau de détail.</param>
internal sealed record RowSource<T>(string Path, Func<LinuxOptions, List<T>> List, Func<T, string?> Name, Func<T, string> Kind, Func<T, string>? Extra, Action<LinuxRowViewModel, T> Build)
    where T : class
{
    public AdditionSource For(AdditionServices services) =>
        AdditionSource.Of(() => List(services.Session.Preset.Linux), item => LinuxRowViewModel.Create(item, services, this));
}

/// <summary>Élément d'une liste d'une section Linux : les champs du panneau de détail sont décrits par la page.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.Rows.LinuxRowView</c>.</remarks>
public sealed class LinuxRowViewModel : AdditionRowViewModel
{
    private readonly string _path;
    private readonly Func<string?> _name;
    private readonly Func<string> _kind;
    private readonly Func<string>? _extra;
    private readonly Func<object> _clone;
    private readonly Action<LinuxOptions> _put;
    private readonly List<object> _fields = [];
    private readonly List<(TextFieldViewModel Field, Func<string?> Path)> _hostFiles = [];

    private LinuxRowViewModel(object model, AdditionServices services, string path, Func<string?> name, Func<string> kind, Func<string>? extra, Func<object> clone, Action<LinuxOptions> put)
        : base(services)
    {
        Model = model;
        (_path, _name, _kind, _extra, _clone, _put) = (path, name, kind, extra, clone, put);
    }

    /// <summary>Champs, dans l'ordre d'affichage.</summary>
    public IReadOnlyList<object> Fields => _fields;

    public override object Model { get; }

    public override bool CanDisable => false;

    public override bool IsEnabled
    {
        get => true;
        set => OnPropertyChanged();
    }

    public override string Kind => _kind();

    public override string Extra => _extra?.Invoke() ?? string.Empty;

    protected override string? NameText => _name();

    public override object CloneModel() => _clone();

    internal static LinuxRowViewModel Create<T>(T model, AdditionServices services, RowSource<T> source)
        where T : class
    {
        var row = new LinuxRowViewModel(
            model, services, source.Path, () => source.Name(model), () => source.Kind(model), source.Extra is { } extra ? () => extra(model) : null,
            () => NtlikeJson.Clone(model), linux => source.List(linux).Add(NtlikeJson.Clone(model)));
        source.Build(row, model);
        return row;
    }

    /// <summary>Champ d'une ligne ; vide, la propriété vaut null.</summary>
    internal TextFieldViewModel Text(string property, string label, Func<string?> read, Action<string?> write, string? placeholder = null, string? toolTip = null) =>
        Add(Field(property, label, read, write, placeholder, toolTip: toolTip));

    /// <summary>Champ d'une ligne, à placer par l'appelant.</summary>
    internal TextFieldViewModel Loose(string property, string label, Func<string?> read, Action<string?> write, string? placeholder = null, string? toolTip = null) =>
        Field(property, label, read, write, placeholder, toolTip: toolTip);

    /// <summary>Texte de plusieurs lignes, gardé tel quel avec des fins de ligne LF.</summary>
    internal TextFieldViewModel Block(string property, string label, Func<string> read, Action<string> write, string? placeholder = null)
    {
        var field = Track(property, new TextFieldViewModel(
            label,
            read,
            text =>
            {
                write(text.ReplaceLineEndings("\n"));
                return null;
            },
            OnEdited) { Placeholder = placeholder });
        Add(new RowBlock(field));
        return field;
    }

    internal void Pair(object left, object right) => Add(new RowPair(left, right));

    internal RowCheck Check(string label, Func<bool> read, Action<bool> write, string? toolTip = null) => Add(new RowCheck(label, read, write, OnEdited) { ToolTip = toolTip });

    /// <summary>Fichier de l'ordinateur : bouton « Parcourir… », choix d'un dossier et remarque s'il est absent.</summary>
    /// <param name="folders">Un dossier convient aussi.</param>
    /// <param name="inImage">Vrai si la valeur désigne un élément de l'image, et non un fichier de l'ordinateur.</param>
    internal TextFieldViewModel HostFile(
        string property, string label, Func<string?> read, Action<string?> write, string filter, bool folders = false, Func<string, bool>? inImage = null, string? placeholder = null)
    {
        TextFieldViewModel? field = null;
        field = Add(PathField(
            property, label, read, write,
            () =>
            {
                if (Services.OpenFile(label, filter, read()) is { } file)
                {
                    field!.Text = file;
                }
            },
            placeholder));
        if (folders)
        {
            Add(new RowLink("Choisir un dossier…", new RelayCommand(() =>
            {
                if (Services.OpenFolder(label, read()) is { } folder)
                {
                    field.Text = folder;
                }
            })));
        }

        _hostFiles.Add((field, () => read() is { Length: > 0 } path && inImage?.Invoke(path) != true ? path : null));
        return field;
    }

    /// <summary>Champ avec des valeurs lues dans l'image.</summary>
    internal RowSuggestion Suggest(string property, string label, Func<string?> read, Action<string?> write, string? placeholder = null, string? toolTip = null) =>
        Add(new RowSuggestion(Field(property, label, read, write, placeholder, toolTip: toolTip)));

    internal override AdditionQuery CreateQuery()
    {
        var preset = new Preset { System = PresetSystem.Linux };
        _put(preset.Linux);
        var files = _hostFiles.Select(f => (f.Field, Path: f.Path())).Where(f => f.Path is not null && !PresetPathResolver.IsKnownAtRunTimeOnly(f.Path)).ToList();
        return new AdditionQuery(preset, $"linux.{_path}[0]")
        {
            ReadFacts = (context, _) => files.Select(f => (f.Field, Path: FilesPlanner.ResolveInputPath(context, f.Path!)))
                .Where(f => context.Inputs.IsAvailable && !context.Inputs.FileExists(f.Path) && !context.Inputs.DirectoryExists(f.Path)).ToList(),
        };
    }

    protected override void ShowFacts(object? facts)
    {
        foreach (var (field, path) in facts as List<(TextFieldViewModel Field, string Path)> ?? [])
        {
            field.SetChecked(new FieldIssue(IssueSeverity.Error, "Fichier introuvable.", path));
        }
    }

    /// <summary>Un contrôle ajouté par la page a changé l'élément.</summary>
    internal void NotifyEdited() => OnEdited();

    /// <summary>Ajoute un contrôle, dont la vue est décrite dans <c>RowFields.xaml</c>.</summary>
    internal T Add<T>(T field)
        where T : notnull
    {
        _fields.Add(field);
        return field;
    }
}

using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Desktop;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Linux.Rows;

/// <summary>Secret d'une section : <see cref="Input"/> est refait quand le preset est remplacé.</summary>
public sealed partial class RowSecret(Func<SecretInputViewModel> create) : ObservableObject
{
    [ObservableProperty]
    private SecretInputViewModel _input = create();

    internal void Reload() => Input = create();
}

/// <summary>
/// Propriétés d'une section Linux qui ne sont pas des listes d'éléments : relues avec le preset, contrôlées par le moteur avec le preset
/// entier et l'image ouverte, remarques à côté de chaque champ.
/// </summary>
internal sealed class LinuxFieldSet(AdditionServices services, IPlanInputs inputs, string root, Action changed)
{
    private readonly Dictionary<string, Action<FieldIssue?>> _fields = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RowNames> _lists = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IssueSlot> _groups = new(StringComparer.Ordinal);
    private readonly List<Action> _loads = [];
    private readonly List<Func<IEnumerable<(string Path, string File)>>> _files = [];
    private readonly LatestTask _check = new();

    /// <summary>Fin du contrôle en cours.</summary>
    public Task Checking => _check.Completion;

    /// <summary>Reçoit la remarque la plus grave de chaque propriété, pour ce qui n'est pas un champ.</summary>
    public Action<IReadOnlyDictionary<string, FieldIssue>>? Checked { get; init; }

    /// <summary>Relie un contrôle propre à la page : sa remarque, et sa relecture avec le preset.</summary>
    public void Track(string property, Action<FieldIssue?> show, Action reload)
    {
        _fields.Add(property, show);
        _loads.Add(reload);
    }

    /// <summary>Remarque la plus grave d'une liste que la page montre à sa façon.</summary>
    public IssueSlot Group(string property, Action reload)
    {
        var slot = new IssueSlot();
        _groups.Add(property, slot);
        _loads.Add(reload);
        return slot;
    }

    public TextFieldViewModel Text(string property, string label, Func<string?> read, Action<string?> write, string? placeholder = null, string? toolTip = null) =>
        Track(property, new TextFieldViewModel(label, read, TextFieldViewModel.Free(write), changed) { Placeholder = placeholder, ToolTip = toolTip });

    /// <summary>Champ libre avec des valeurs lues dans l'image.</summary>
    public RowSuggestion Suggest(string property, string label, Func<string?> read, Action<string?> write, string? placeholder = null, string? toolTip = null) =>
        new(Text(property, label, read, write, placeholder, toolTip));

    /// <summary>Fichier de l'ordinateur, avec « Parcourir… ».</summary>
    /// <param name="inImage">Vrai si la valeur désigne un élément de l'image.</param>
    public TextFieldViewModel File(string property, string label, Func<string?> read, Action<string?> write, string filter, string? placeholder = null, Func<string, bool>? inImage = null)
    {
        TextFieldViewModel? field = null;
        field = Track(property, new TextFieldViewModel(label, read, TextFieldViewModel.Free(text => write(PresetPathResolver.Clean(text))), changed)
        {
            Placeholder = placeholder,
            ActionText = "Parcourir…",
            ActionCommand = new RelayCommand(() =>
            {
                if (services.OpenFile(label, filter, read()) is { } file)
                {
                    field!.Text = file;
                }
            }),
        });
        _files.Add(() => read() is { Length: > 0 } file && inImage?.Invoke(file) != true ? [(property, file)] : []);
        return field;
    }

    /// <summary>Nombre entier facultatif, au moins égal à <paramref name="minimum"/>.</summary>
    public TextFieldViewModel Number(string property, string label, Func<int?> read, Action<int?> write, int minimum = 0, string? placeholder = null, string? toolTip = null) =>
        Track(property, new TextFieldViewModel(
            label,
            () => read()?.ToString(CultureInfo.InvariantCulture),
            text =>
            {
                if (string.IsNullOrWhiteSpace(text))
                {
                    write(null);
                    return null;
                }

                if (!int.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) || value < minimum)
                {
                    return "Nombre entier attendu.";
                }

                write(value);
                return null;
            },
            changed) { Placeholder = placeholder, ToolTip = toolTip });

    /// <summary>Fichier que la construction écrit, avec « Parcourir… ».</summary>
    /// <param name="name">Nom proposé.</param>
    /// <param name="folder">Le résultat est un dossier.</param>
    public TextFieldViewModel Output(
        string property, string label, Func<string?> read, Action<string?> write, string filter, Func<string> name, string placeholder = @"{output}\image.iso", Func<bool>? folder = null)
    {
        TextFieldViewModel? field = null;
        field = Track(property, new TextFieldViewModel(label, read, TextFieldViewModel.Free(text => write(PresetPathResolver.Clean(text))), changed)
        {
            Placeholder = placeholder,
            ActionText = "Parcourir…",
            ActionCommand = new RelayCommand(() =>
            {
                if (folder?.Invoke() == true)
                {
                    field!.Text = services.OpenFolder(label) ?? field.Text;
                }
                else if (services.Dialogs.SaveFile(label, filter, name(), services.Paths.PresetDirectory) is { Length: > 0 } file)
                {
                    field!.Text = services.Paths.ToPortablePath(file);
                }
            }),
        });
        return field;
    }

    public RowCheck Check(string property, string label, Func<bool> read, Action<bool> write, string? toolTip = null)
    {
        var check = new RowCheck(label, read, write, changed) { ToolTip = toolTip };
        _fields.Add(property, issue => check.Issue = issue);
        _loads.Add(check.Reload);
        return check;
    }

    public RowSecret Secret(string property, string label, Func<SecretValue?> read, Action<SecretValue?> write)
    {
        var secret = new RowSecret(() => new SecretInputViewModel(label, services.Secrets, read, write, changed));
        _fields.Add(property, issue => secret.Input.Issue = issue);
        _loads.Add(secret.Reload);
        return secret;
    }

    /// <summary>Liste de noms ; <paramref name="isFile"/> désigne ceux qui sont des fichiers de l'ordinateur.</summary>
    public RowNames Names(string property, RowNames names, Func<string, bool>? isFile = null)
    {
        _lists.Add(property, names);
        _loads.Add(names.Load);
        if (isFile is not null)
        {
            _files.Add(() => names.Rows.Select((r, i) => ($"{property}[{i}]", r.Value)).Where(f => isFile(f.Value)).ToList());
        }

        return names;
    }

    /// <summary>« Parcourir… » d'une liste de fichiers.</summary>
    public RowLink BrowseFiles(string title, string filter, Func<RowNames> names) => new("Fichiers…", new RelayCommand(() => names().Add(services.OpenFiles(title, filter))));

    public RowLink BrowseFolder(string title, Func<RowNames> names) => new("Dossier…", new RelayCommand(() =>
    {
        if (services.OpenFolder(title) is { } folder)
        {
            names().Add([folder]);
        }
    }));

    /// <summary>Relit le preset.</summary>
    public void Load() => _loads.ForEach(l => l());

    public void Cancel() => _check.Cancel();

    /// <summary>Contrôle la section et montre les remarques.</summary>
    public Task CheckAsync(TimeSpan delay) => _check.Start(async token =>
    {
        if (delay > TimeSpan.Zero)
        {
            await Task.Delay(delay, token);
        }

        var preset = AnalysisRequest.FromSession(services.Session, services.Session.Preset).Preset;
        var context = new PresetValidationContext { LinuxImage = services.Session.LinuxImage };
        var files = _files.SelectMany(f => f()).Select(f => (f.Path, File: services.Paths.TryResolve(f.File))).Where(f => f.File is not null).ToList();
        var issues = await Task.Run(() => Collect(preset, context, files), token).WaitAsync(token);
        token.ThrowIfCancellationRequested();
        foreach (var (property, show) in _fields)
        {
            show(issues.GetValueOrDefault(property));
        }

        foreach (var (property, names) in _lists)
        {
            names.SetIssues(i => issues.GetValueOrDefault($"{property}[{i}]"));
        }

        foreach (var (property, slot) in _groups)
        {
            slot.Issue = issues.Where(i => i.Key.StartsWith(property + "[", StringComparison.Ordinal)).Select(i => i.Value).MaxBy(i => i.Severity);
        }

        Checked?.Invoke(issues);
    });

    /// <summary>La remarque la plus grave de chaque propriété, désignée sous la section (<c>signing.keyFile</c>, <c>install[2]</c>).</summary>
    private Dictionary<string, FieldIssue> Collect(Preset preset, PresetValidationContext context, IReadOnlyList<(string Path, string? File)> files)
    {
        var issues = PresetValidator.Validate(preset, context)
            .Where(i => i.Severity != IssueSeverity.Info && i.Path?.StartsWith(root + ".", StringComparison.Ordinal) == true)
            .GroupBy(i => i.Path![(root.Length + 1)..], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => DesktopText.ToField(g.MaxBy(i => i.Severity)!), StringComparer.Ordinal);
        foreach (var (path, file) in files.Where(f => inputs.IsAvailable && !inputs.FileExists(f.File!) && !inputs.DirectoryExists(f.File!)))
        {
            issues.TryAdd(path, new FieldIssue(IssueSeverity.Error, "Fichier introuvable.", file));
        }

        return issues;
    }

    /// <summary>Relie un champ propre à la page.</summary>
    public TextFieldViewModel Track(string property, TextFieldViewModel field)
    {
        _fields.Add(property, field.SetChecked);
        _loads.Add(field.Reload);
        return field;
    }
}

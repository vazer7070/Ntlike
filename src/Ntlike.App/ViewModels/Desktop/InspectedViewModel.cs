using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Desktop;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Desktop;

/// <summary>Services communs aux éléments des pages « Bureau », « Réseau et sécurité » et « Support ».</summary>
public sealed record AdditionServices(
    ProjectSession Session, IDialogService Dialogs, PresetPathResolver Paths, AdditionInspector Inspector, SecretStore Secrets, IconFiles Icons)
{
    internal const string AllFiles = "Tous les fichiers (*.*)|*.*";

    /// <summary>Fichiers choisis, écrits par rapport au dossier du preset si possible.</summary>
    internal IReadOnlyList<string> OpenFiles(string title, string filter) =>
        Dialogs.OpenFiles(title, filter, Paths.PresetDirectory).Select(Paths.ToPortablePath).ToList();

    internal string? OpenFile(string title, string filter, string? current = null) =>
        Dialogs.OpenFile(title, filter, FolderOf(current)) is { Length: > 0 } file ? Paths.ToPortablePath(file) : null;

    internal string? OpenFolder(string title, string? current = null) =>
        Dialogs.OpenFolder(title, FolderOf(current)) is { Length: > 0 } folder ? Paths.ToPortablePath(folder) : null;

    private string? FolderOf(string? current) =>
        Paths.TryResolve(current) is { } path && WinPath.GetDirectoryName(path) is { Length: > 0 } folder ? folder : Paths.PresetDirectory;
}

/// <summary>Remarque d'une propriété qui n'est pas un champ de texte.</summary>
public sealed partial class IssueSlot : ObservableObject
{
    [ObservableProperty]
    private FieldIssue? _issue;
}

/// <summary>
/// Élément du preset examiné en arrière-plan après chaque modification : remarques à côté des champs et contenu de ses fichiers.
/// </summary>
public abstract partial class InspectedViewModel : ObservableObject
{
    private readonly Dictionary<string, Action<FieldIssue?>> _targets = new(StringComparer.Ordinal);
    private readonly List<Func<FieldIssue?>> _issues = [];
    private readonly LatestTask _inspection = new();

    protected InspectedViewModel(AdditionServices services)
    {
        Services = services ?? throw new ArgumentNullException(nameof(services));
    }

    /// <summary>Remarque sur l'élément entier.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Attention))]
    private FieldIssue? _itemIssue;

    /// <summary>Remarque déduite du contenu des fichiers (certificat expiré…).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Attention))]
    private FieldIssue? _factIssue;

    /// <summary>Remarque la plus grave.</summary>
    public FieldIssue? Attention => FieldIssue.Worst(_issues.Select(i => i()).Append(ItemIssue).Append(FactIssue));

    /// <summary>Fin de l'examen en cours.</summary>
    internal Task Inspection => _inspection.Completion;

    /// <summary>Appelé après chaque modification du preset.</summary>
    internal Action? Edited { get; set; }

    protected AdditionServices Services { get; }

    /// <summary>Propriété à côté de laquelle se montrent les remarques sur l'élément entier ; vide : en tête.</summary>
    protected virtual string MainProperty => string.Empty;

    /// <summary>Les remarques d'un élément désactivé ne concernent pas la construction.</summary>
    protected virtual bool ShowsIssues => true;

    internal Task InspectAsync(TimeSpan delay) => _inspection.Start(async token =>
    {
        if (delay > TimeSpan.Zero)
        {
            await Task.Delay(delay, token);
        }

        var report = await Services.Inspector.InspectAsync(CreateQuery(), token);
        token.ThrowIfCancellationRequested();
        ShowIssues(ShowsIssues ? report.Issues : []);
        FactIssue = null;
        ShowFacts(report.Facts);
        Refresh();
    });

    internal void CancelInspection() => _inspection.Cancel();

    /// <summary>Preset réduit à cet élément, activé.</summary>
    internal abstract AdditionQuery CreateQuery();

    /// <summary>Contenu lu dans les fichiers ; null s'il est inconnu.</summary>
    protected virtual void ShowFacts(object? facts)
    {
    }

    /// <summary>L'image montée a changé.</summary>
    protected internal virtual void OnSessionChanged()
    {
    }

    /// <summary>Met à jour ce qui se déduit du preset et des fichiers.</summary>
    protected virtual void Refresh() => OnPropertyChanged(nameof(Attention));

    /// <summary>À appeler après chaque modification du preset.</summary>
    protected virtual void OnEdited()
    {
        Refresh();
        Edited?.Invoke();
    }

    /// <summary>Modifie une propriété du preset si sa valeur change.</summary>
    protected void Set<T>(T current, T value, Action<T> write)
    {
        if (!EqualityComparer<T>.Default.Equals(current, value))
        {
            write(value);
            OnEdited();
        }
    }

    /// <summary>Champ de texte libre.</summary>
    protected TextFieldViewModel Field(
        string property, string label, Func<string?> read, Action<string?> write, string? placeholder = null, string? actionText = null, Action? action = null, string? toolTip = null)
    {
        var field = new TextFieldViewModel(label, read, TextFieldViewModel.Free(write), OnEdited)
        {
            Placeholder = placeholder,
            ActionText = actionText,
            ActionCommand = action is null ? null : new RelayCommand(action),
            ToolTip = toolTip,
        };
        return Track(property, field);
    }

    /// <summary>Champ de chemin : guillemets de « Copier en tant que chemin d'accès » retirés, bouton « Parcourir… ».</summary>
    protected TextFieldViewModel PathField(string property, string label, Func<string?> read, Action<string?> write, Action browse, string? placeholder = null) =>
        Field(property, label, read, text => write(PresetPathResolver.Clean(text)), placeholder, "Parcourir…", browse);

    protected IssueSlot Slot(string property)
    {
        var slot = new IssueSlot();
        Track(property, issue => slot.Issue = issue, () => slot.Issue);
        return slot;
    }

    protected SecretInputViewModel Secret(string property, string label, Func<SecretValue?> read, Action<SecretValue?> write)
    {
        var secret = new SecretInputViewModel(label, Services.Secrets, read, write, OnEdited);
        Track(property, issue => secret.Issue = Named(issue, read() is null or { IsEmpty: true }), () => secret.IsVisible ? secret.Issue : null);
        return secret;
    }

    protected TextFieldViewModel Track(string property, TextFieldViewModel field)
    {
        Track(property, issue => field.SetChecked(Named(issue, string.IsNullOrWhiteSpace(field.Text))), () => field.IsVisible ? field.Issue : null);
        return field;
    }

    /// <summary>« À indiquer. » pour l'erreur d'un champ vide : le message du moteur citerait une valeur absente.</summary>
    private static FieldIssue? Named(FieldIssue? issue, bool isEmpty) =>
        isEmpty && issue is { Severity: IssueSeverity.Error } ? issue with { Message = DesktopText.Missing } : issue;

    private void Track(string property, Action<FieldIssue?> show, Func<FieldIssue?> read)
    {
        _targets.Add(property, show);
        _issues.Add(read);
    }

    /// <summary>Une remarque par champ, la plus grave ; les autres propriétés sont regroupées sous l'élément.</summary>
    private void ShowIssues(IReadOnlyList<AdditionIssue> issues)
    {
        var byProperty = issues.ToLookup(i => _targets.ContainsKey(i.Property) ? i.Property : i.Property.Length == 0 ? MainProperty : string.Empty, i => i.Issue);
        foreach (var (property, show) in _targets)
        {
            show(Pick(byProperty[property]));
        }

        ItemIssue = _targets.ContainsKey(string.Empty) ? null : Pick(byProperty[string.Empty]);
    }

    private static FieldIssue? Pick(IEnumerable<ValidationIssue> issues) =>
        issues.OrderByDescending(i => i.Severity).Select(DesktopText.ToField).FirstOrDefault();
}

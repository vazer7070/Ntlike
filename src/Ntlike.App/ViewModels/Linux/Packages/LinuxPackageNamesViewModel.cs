using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Desktop;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Linux.Packages;

/// <summary>Ligne de <c>linux.packages.install</c> et ce que le contrôle en dit.</summary>
public sealed partial class LinuxPackageNameRow(string name) : ObservableObject
{
    public string Name { get; } = name;

    [ObservableProperty]
    private FieldIssue? _issue;

    /// <summary>Nom le plus proche dans les dépôts, ou null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SuggestionText))]
    private string? _suggestion;

    public string? SuggestionText => Suggestion is null ? null : $"Utiliser {Suggestion}";
}

/// <summary>Paquets ajoutés par leur nom : saisie, recherche dans les dépôts, noms introuvables signalés.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.Packages.LinuxPackageNamesView</c>.</remarks>
public sealed partial class LinuxPackageNamesViewModel : ObservableObject
{
    private const string Path = "linux.packages.install[";
    private readonly LinuxPackageChoices _choices;
    private readonly LinuxSectionChecker _checker;
    private readonly LinuxAvailablePackages _available;
    private readonly LinuxPackageSearchViewModel _search;
    private readonly LatestTask _check = new();
    private bool _isActive;

    internal LinuxPackageNamesViewModel(
        StringListEditorViewModel editor, LinuxPackageChoices choices, LinuxSectionChecker checker, LinuxAvailablePackages available, LinuxPackageSearchViewModel search)
    {
        Editor = editor;
        _choices = choices;
        _checker = checker;
        _available = available;
        _search = search;
        editor.Items.CollectionChanged += (_, _) => ShowRows();
        choices.OptionsChanged += (_, _) => Check(EditDelay);
        choices.Session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(choices.Session.LinuxImage))
            {
                Check(EditDelay);
            }
        };
        available.Changed += (_, _) => Check(TimeSpan.Zero);
        ShowRows();
    }

    public StringListEditorViewModel Editor { get; }

    /// <summary>Remarque sur la liste entière.</summary>
    [ObservableProperty]
    private FieldIssue? _issue;

    public ObservableCollection<LinuxPackageNameRow> Rows { get; } = [];

    /// <summary>Délai avant un contrôle après une modification (nul dans les tests).</summary>
    internal TimeSpan EditDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Fin du contrôle en cours.</summary>
    internal Task Checking => _check.Completion;

    internal Task ActivateAsync()
    {
        _isActive = true;
        return Check(TimeSpan.Zero);
    }

    internal void Deactivate()
    {
        _isActive = false;
        _check.Cancel();
    }

    [RelayCommand]
    private Task SearchAsync()
    {
        var text = Editor.NewItem;
        return _search.OpenAsync(text, Editor.Contains, packages =>
        {
            Editor.NewItem = string.Empty;
            Editor.AddRange(packages.Select(p => p.Name));
        });
    }

    /// <summary>Remplace le nom par celui des dépôts, à la même place.</summary>
    [RelayCommand]
    private void UseSuggestion(LinuxPackageNameRow? row)
    {
        var list = _choices.Session.Preset.Linux.Packages.Install;
        var index = row is null ? -1 : list.IndexOf(row.Name);
        if (row?.Suggestion is { } name && index >= 0)
        {
            list[index] = name;
            _choices.Changed();
        }
    }

    private void ShowRows()
    {
        var known = Rows.ToLookup(r => r.Name, StringComparer.Ordinal);
        var rows = Editor.Items.Select(name => known[name].FirstOrDefault() ?? new LinuxPackageNameRow(name)).ToList();
        if (!rows.SequenceEqual(Rows))
        {
            Rows.Clear();
            rows.ForEach(Rows.Add);
        }
    }

    private Task Check(TimeSpan delay) => !_isActive ? Task.CompletedTask : _check.Start(async token =>
    {
        if (delay > TimeSpan.Zero)
        {
            await Task.Delay(delay, token);
        }

        var issues = await _checker.CheckAsync(_choices.Session, token);
        var index = await _available.FindAsync();
        token.ThrowIfCancellationRequested();
        Issue = issues.Where(i => i.Path == "linux.packages.install").MaxBy(i => i.Severity) is { } whole ? DesktopText.ToField(whole) : null;
        var byLine = issues.Where(i => i.Path!.StartsWith(Path, StringComparison.Ordinal)).ToLookup(i => i.Path![Path.Length..].Split(']')[0], StringComparer.Ordinal);
        var names = _choices.Session.Preset.Linux.Packages.Install;
        foreach (var row in Rows)
        {
            var issue = byLine[names.IndexOf(row.Name).ToString(System.Globalization.CultureInfo.InvariantCulture)].MaxBy(i => i.Severity);
            var isUnknown = issue?.Code == "NTL-LPKG-113";
            row.Issue = issue is null ? null : isUnknown ? new FieldIssue(IssueSeverity.Warning, "Introuvable dans les dépôts", $"{issue.Detail ?? issue.Message} ({issue.Code})") : DesktopText.ToField(issue);
            row.Suggestion = isUnknown ? index?.Nearest(row.Name, 1).FirstOrDefault() : null;
        }
    });
}

using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Catalog;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>
/// Page « Services » : mode de démarrage des services Windows (catalogue et services ajoutés par leur nom).
/// Écrit <c>services.changes</c> ; « Inchangé » retire la modification du preset.
/// </summary>
public sealed partial class ServicesViewModel : PageViewModel
{
    /// <summary>Étiquette du catalogue pour une désactivation à n'envisager que sur demande : jamais proposée en lot.</summary>
    private const string OptInTag = "opt-in";

    private readonly IDialogService _dialogs;
    private readonly IMessenger _messenger;
    private readonly PresetSectionValidator _validator;
    private readonly ServiceCatalog _catalog = ServiceCatalog.Default;
    private readonly List<ServiceRowViewModel> _all = [];

    public ServicesViewModel(ProjectSession session, IDialogService dialogs, IMessenger messenger, PresetSectionValidator validator)
        : base(session)
    {
        _dialogs = dialogs;
        _messenger = messenger;
        _validator = validator;
        session.PresetReplaced += (_, _) => Reload();
        session.PropertyChanged += OnSessionPropertyChanged;
        Reload();
    }

    public override string Title => "Services";

    public override string? Subtitle => "Mode de démarrage des services Windows, écrit dans l'image avant le premier démarrage.";

    public override string Glyph => "\uE9F5";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 20;

    /// <summary>Services affichés (après filtres).</summary>
    public ObservableCollection<ServiceRowViewModel> Rows { get; } = [];

    /// <summary>Tous les services.</summary>
    public IReadOnlyList<ServiceRowViewModel> AllRows => _all;

    /// <summary>Catégories proposées par le filtre.</summary>
    public ObservableCollection<string> Categories { get; } = [ChecklistViewModel.AllCategories];

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private string _selectedCategory = ChecklistViewModel.AllCategories;

    /// <summary>N'affiche que les services modifiés par le preset.</summary>
    [ObservableProperty]
    private bool _showModifiedOnly;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(DetailsHeader))]
    private ServiceRowViewModel? _selectedRow;

    /// <summary>Formulaire d'ajout d'un service absent du catalogue affiché.</summary>
    [ObservableProperty]
    private bool _isAdding;

    /// <summary>Nom court du service à ajouter.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddServiceCommand))]
    [NotifyPropertyChangedFor(nameof(NewServiceError))]
    private string _newServiceName = string.Empty;

    /// <summary>Mode du service à ajouter.</summary>
    [ObservableProperty]
    private Choice<ServiceStartMode?>? _newServiceMode = ServiceRowViewModel.CustomModes.First(m => m.Value == ServiceStartMode.Disabled);

    /// <summary>Modes proposés pour un service ajouté.</summary>
    public IReadOnlyList<Choice<ServiceStartMode?>> NewServiceModes => ServiceRowViewModel.CustomModes;

    public bool HasSelection => SelectedRow is not null;

    /// <summary>En-tête du détail repliable (fenêtre étroite).</summary>
    public string DetailsHeader => SelectedRow is null ? "Détail du service" : $"Détail : {SelectedRow.Name}";

    /// <summary>Vrai si une édition est choisie ou montée.</summary>
    public bool HasTarget => TargetEdition.Of(Session) is not null;

    /// <summary>Édition pour laquelle les modes par défaut sont affichés.</summary>
    public string TargetText => TargetEdition.Describe(Session) is { } edition
        ? $"Modes par défaut affichés pour {edition}."
        : "Aucune édition choisie : les modes par défaut affichés sont ceux d'un poste Windows 10/11.";

    public int ModifiedCount => _all.Count(r => r.IsModified);

    /// <summary>Résumé affiché sous la liste.</summary>
    public string Summary => (ModifiedCount switch
        {
            0 => "Aucun service modifié",
            1 => "1 service modifié",
            var n => $"{n} services modifiés",
        })
        + $" sur {_all.Count}"
        + (Rows.Count == _all.Count ? string.Empty : $" — {Rows.Count} affiché(s)");

    /// <summary>Erreur de saisie du nom à ajouter, ou null (rien n'est signalé tant que le champ est vide).</summary>
    public string? NewServiceError
    {
        get
        {
            var name = NewServiceName.Trim();
            if (name.Length == 0)
            {
                return null;
            }

            if (!ServiceCatalog.IsValidServiceName(name))
            {
                return "Nom invalide : indiquez le nom court du service (nom de sa clé de registre), sans « \\ » ni « / ».";
            }

            return FindRow(name) switch
            {
                null => null,
                { IsCustom: true } => $"« {name} » est déjà dans la liste.",
                { } known => $"« {name} » figure dans le catalogue sous le nom « {known.Name} » : choisissez son mode dans la liste.",
            };
        }
    }

    /// <summary>La validation dépend d'autres pages (Bureau à distance, par exemple) : elle est refaite à l'affichage.</summary>
    public override Task OnActivatedAsync()
    {
        RefreshWarnings();
        return Task.CompletedTask;
    }

    /// <summary>Relit le preset (chargement, nouveau preset).</summary>
    public void Reload()
    {
        var selected = SelectedRow?.ServiceName;
        _all.Clear();
        foreach (var entry in _catalog.Entries)
        {
            _all.Add(new ServiceRowViewModel(entry.ServiceName, entry, PresetMode(entry.ServiceName), ChangeMode));
        }

        var custom = Changes
            .Where(c => c is not null && _catalog.FindByServiceName(c.Name) is null)
            .Select(c => (c.Name ?? string.Empty).Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var name in custom)
        {
            _all.Add(new ServiceRowViewModel(name, null, PresetMode(name), ChangeMode));
        }

        IsAdding = false;
        NewServiceName = string.Empty;
        StatusMessage = null;
        RefreshDefaults();
        RefreshCategories();
        RefreshWarnings();
        Refilter();
        SelectedRow = (selected is null ? null : FindRow(selected)) ?? Rows.FirstOrDefault();
        RaiseCounts();
    }

    /// <summary>Applique les modes conseillés des services sans risque qui ne sont pas encore modifiés.</summary>
    [RelayCommand(CanExecute = nameof(CanApplySuggestions))]
    private void ApplySuggestions()
    {
        var rows = Suggestions().ToList();
        foreach (var row in rows)
        {
            WriteMode(row.ServiceName, row.Entry!.SuggestedStartMode);
            row.SetMode(row.Entry.SuggestedStartMode);
        }

        AfterChange();
        StatusMessage = rows.Count == 1
            ? "1 service passe dans le mode conseillé."
            : $"{rows.Count} services passent dans le mode conseillé.";
    }

    private bool CanApplySuggestions() => Suggestions().Any();

    /// <summary>Retire toutes les modifications de services du preset.</summary>
    [RelayCommand(CanExecute = nameof(CanResetAll))]
    private void ResetAll()
    {
        if (!_dialogs.Confirm("Services", $"Retirer les modifications de service du preset ({ModifiedCount}) ? Chaque service gardera le mode prévu par Windows."))
        {
            return;
        }

        Changes.Clear();
        Session.MarkDirty();
        Reload();
        StatusMessage = "Tous les services sont inchangés.";
    }

    private bool CanResetAll() => ModifiedCount > 0;

    [RelayCommand]
    private void ClearFilters()
    {
        SearchText = string.Empty;
        SelectedCategory = ChecklistViewModel.AllCategories;
        ShowModifiedOnly = false;
    }

    [RelayCommand]
    private void ToggleAdd()
    {
        IsAdding = !IsAdding;
        NewServiceName = string.Empty;
    }

    [RelayCommand(CanExecute = nameof(CanAddService))]
    private void AddService()
    {
        var name = NewServiceName.Trim();
        var mode = NewServiceMode?.Value ?? ServiceStartMode.Disabled;
        WriteMode(name, mode);
        var row = new ServiceRowViewModel(name, null, mode, ChangeMode);
        _all.Add(row);
        IsAdding = false;
        NewServiceName = string.Empty;
        RefreshCategories();
        ClearFilters();
        AfterChange();
        Refilter();
        SelectedRow = row;
    }

    private bool CanAddService() => !string.IsNullOrWhiteSpace(NewServiceName) && NewServiceError is null;

    /// <summary>Retire un service ajouté.</summary>
    [RelayCommand]
    private void RemoveService(ServiceRowViewModel? row)
    {
        if (row is not { IsCustom: true })
        {
            return;
        }

        WriteMode(row.ServiceName, null);
        var index = Rows.IndexOf(row);
        _all.Remove(row);
        Rows.Remove(row);
        RefreshCategories();
        AfterChange();
        if (SelectedRow is null || SelectedRow == row)
        {
            SelectedRow = Rows.Count == 0 ? null : Rows[Math.Clamp(index, 0, Rows.Count - 1)];
        }
    }

    [RelayCommand]
    private void GoToSource() => _messenger.Send(new NavigateToPageNamedRequest(ImageStatusViewModel.SourcePageTypeName));

    private List<ServiceChange> Changes => Session.Preset.Services.Changes;

    private static bool SameName(string? a, string b) => string.Equals((a ?? string.Empty).Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Mode demandé par le preset : la dernière modification d'un même service l'emporte, comme à la planification.</summary>
    private ServiceStartMode? PresetMode(string name) => Changes.LastOrDefault(c => c is not null && SameName(c.Name, name))?.StartMode;

    private ServiceRowViewModel? FindRow(string name) => _all.FirstOrDefault(r => SameName(r.ServiceName, name));

    private IEnumerable<ServiceRowViewModel> Suggestions() =>
        _all.Where(r => !r.IsModified && r is { HasSuggestion: true, Risk: RiskLevel.Safe } && !r.Entry!.Tags.Contains(OptInTag));

    /// <summary>Écrit le choix de l'utilisateur dans le preset ; faux s'il renonce à une modification risquée.</summary>
    private bool ChangeMode(ServiceRowViewModel row, ServiceStartMode? mode)
    {
        if (!ConfirmRisky(row, mode))
        {
            return false;
        }

        WriteMode(row.ServiceName, mode);
        row.SetMode(mode);
        AfterChange();
        return true;
    }

    private bool ConfirmRisky(ServiceRowViewModel row, ServiceStartMode? mode)
    {
        if (row.Risk < RiskLevel.Risky || mode is not (ServiceStartMode.Disabled or ServiceStartMode.Manual) || mode == row.DefaultMode
            || !Session.Settings.ConfirmRiskyRemovals)
        {
            return true;
        }

        var consequence = string.Join(" ", new[] { row.Description, row.Notes }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var question = mode == ServiceStartMode.Disabled
            ? $"Désactiver le service « {row.Name} » ({row.ServiceName}) ?"
            : $"Passer le service « {row.Name} » ({row.ServiceName}) en démarrage manuel ?";
        return _dialogs.Confirm(
            "Service sensible",
            $"{question}\n\n{consequence}\n\nDes fonctions de Windows qui en dépendent peuvent cesser de fonctionner.",
            isDanger: true);
    }

    private void WriteMode(string name, ServiceStartMode? mode)
    {
        var index = Changes.FindIndex(c => c is not null && SameName(c.Name, name));
        Changes.RemoveAll(c => c is not null && SameName(c.Name, name));
        if (mode is { } value)
        {
            var change = new ServiceChange { Name = name.Trim(), StartMode = value };
            Changes.Insert(index < 0 ? Changes.Count : Math.Min(index, Changes.Count), change);
        }

        Session.MarkDirty();
    }

    private void AfterChange()
    {
        StatusMessage = null;
        RefreshWarnings();
        RaiseCounts();
    }

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ProjectSession.SelectedEdition) or nameof(ProjectSession.Mounted))
        {
            RefreshDefaults();
            RefreshWarnings();
            OnPropertyChanged(nameof(HasTarget));
            OnPropertyChanged(nameof(TargetText));
        }
    }

    private void RefreshDefaults()
    {
        var isServer = TargetEdition.Of(Session)?.IsServer == true;
        foreach (var row in _all)
        {
            row.DefaultMode = row.Entry?.DefaultStartMode(isServer);
        }
    }

    private void RefreshCategories()
    {
        var selected = SelectedCategory;
        var categories = _all.Select(r => r.Category).Distinct(StringComparer.CurrentCultureIgnoreCase)
            .Order(StringComparer.CurrentCultureIgnoreCase)
            .Prepend(ChecklistViewModel.AllCategories)
            .ToList();
        if (!categories.SequenceEqual(Categories))
        {
            Categories.Clear();
            foreach (var category in categories)
            {
                Categories.Add(category);
            }
        }

        SelectedCategory = Categories.Contains(selected) ? selected : ChecklistViewModel.AllCategories;
    }

    /// <summary>Rapporte à chaque ligne les problèmes signalés par le validateur de presets.</summary>
    private void RefreshWarnings()
    {
        const string prefix = "services.changes[";
        var messages = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var issue in _validator.Validate(prefix).Where(i => i.Severity >= IssueSeverity.Warning))
        {
            var end = issue.Path!.IndexOf(']', StringComparison.Ordinal);
            if (end > prefix.Length && int.TryParse(issue.Path[prefix.Length..end], out var index) && index < Changes.Count)
            {
                var name = (Changes[index]?.Name ?? string.Empty).Trim();
                if (!messages.TryGetValue(name, out var list))
                {
                    messages[name] = list = [];
                }

                list.Add(issue.Message);
            }
        }

        foreach (var row in _all)
        {
            row.Warning = messages.TryGetValue(row.ServiceName.Trim(), out var list) ? string.Join(" ", list.Distinct()) : null;
        }
    }

    partial void OnSearchTextChanged(string value) => Refilter();

    partial void OnSelectedCategoryChanged(string value) => Refilter();

    partial void OnShowModifiedOnlyChanged(bool value) => Refilter();

    private void Refilter()
    {
        var terms = ChecklistViewModel.Fold(SearchText).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var category = SelectedCategory;
        var visible = _all.Where(r =>
                (string.IsNullOrEmpty(category) || category == ChecklistViewModel.AllCategories || r.Category == category)
                && (!ShowModifiedOnly || r.IsModified)
                && terms.All(t => r.SearchKey.Contains(t, StringComparison.Ordinal)))
            .ToList();
        if (!visible.SequenceEqual(Rows))
        {
            Rows.Clear();
            foreach (var row in visible)
            {
                Rows.Add(row);
            }
        }

        OnPropertyChanged(nameof(Summary));
    }

    private void RaiseCounts()
    {
        OnPropertyChanged(nameof(ModifiedCount));
        OnPropertyChanged(nameof(Summary));
        ApplySuggestionsCommand.NotifyCanExecuteChanged();
        ResetAllCommand.NotifyCanExecuteChanged();
    }
}

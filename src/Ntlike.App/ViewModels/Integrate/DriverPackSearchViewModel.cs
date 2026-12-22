using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Integrate;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>Recherche d'un pack de pilotes : catalogues des constructeurs, ou adresse libre. Commune à l'onglet « Par modèle » et à la boîte de choix.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Integrate.DriverPackSearchView</c>.</remarks>
public sealed partial class DriverPackSearchViewModel : ObservableObject
{
    private static readonly DriverPackSystem AllSystems = new("Tous les systèmes", null);

    private readonly ProjectSession _session;
    private readonly IDriverPackCatalog _catalog;
    private readonly IComputerIdentityReader _computer;
    private readonly FogConnection _fog;
    private readonly ActivityLog _log;
    private readonly LatestTask _reading = new();
    private DriverPackCatalog? _known;
    private DriverPackQuery? _query;
    private IReadOnlyList<DriverPackRow> _all = [];
    private bool _refreshing;

    /// <summary>Constructeur, modèle ou identifiant ; la liste suit la saisie.</summary>
    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    private bool _isLoading;

    [ObservableProperty]
    private DriverPackSystem? _system;

    /// <summary>Nombre de modèles et date des catalogues.</summary>
    [ObservableProperty]
    private string? _summary;

    /// <summary>Catalogues non lus, en une phrase.</summary>
    [ObservableProperty]
    private string? _error;

    /// <summary>Raison de chaque échec.</summary>
    [ObservableProperty]
    private string? _errorDetails;

    [ObservableProperty]
    private DriverPackRow? _selectedRow;

    public DriverPackSearchViewModel(ProjectSession session, IDriverPackCatalog catalog, IComputerIdentityReader computer, FogConnection fog, ActivityLog log)
    {
        _session = session;
        _catalog = catalog;
        _computer = computer;
        _fog = fog;
        _log = log;
        Free = new DriverPackEntryViewModel(reference => FreeChosen?.Invoke(reference));
        RefreshSystems();
    }

    /// <summary>Plusieurs packs peuvent être cochés ; sinon un seul est choisi dans la liste.</summary>
    [ObservableProperty]
    private bool _isMultiple;

    public RowCollection<DriverPackRow> Rows { get; } = [];

    /// <summary>Système de l'image, tous, puis ceux des catalogues.</summary>
    public ObservableCollection<DriverPackSystem> Systems { get; } = [];

    /// <summary>Modèles des postes de FOG, quand il est connecté.</summary>
    public ObservableCollection<string> FogModels { get; } = [];

    public bool HasFogModels => FogModels.Count > 0;

    /// <summary>Pack hors catalogue.</summary>
    public DriverPackEntryViewModel Free { get; }

    /// <summary>Un pack hors catalogue est saisi.</summary>
    internal Action<DriverPackReference>? FreeChosen { get; set; }

    /// <summary>La liste a changé.</summary>
    internal event EventHandler? Shown;

    /// <summary>Fin de la lecture en cours.</summary>
    internal Task Reading => _reading.Completion;

    /// <summary>Texte d'une liste vide.</summary>
    public string? EmptyText => IsLoading || Rows.Count > 0 || _known is null ? null : _known.Packs.Count == 0 ? "Aucun catalogue" : "Aucun pack";

    /// <summary>Modèle de FOG choisi : ses packs sont montrés, et la liste revient à vide.</summary>
    public string? PickedFogModel
    {
        get => null;
        set
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                Show(new DriverPackQuery { Model = value.Trim() }, value.Trim());
                OnPropertyChanged();
            }
        }
    }

    /// <summary>Lit les catalogues s'ils ne le sont pas, et les modèles de FOG.</summary>
    internal Task ActivateAsync()
    {
        RefreshSystems();
        var models = ReadFogModelsAsync();
        return Task.WhenAll(models, _known is null || Error is not null ? ReadAsync(DriverPackRead.Normal) : Task.CompletedTask);
    }

    /// <summary>La liste n'est plus affichée : la lecture en cours est abandonnée.</summary>
    public void Deactivate()
    {
        if (IsLoading)
        {
            _reading.Cancel();
            IsLoading = false;
        }
    }

    /// <summary>L'édition choisie a changé.</summary>
    internal void SourceChanged()
    {
        RefreshSystems();
        Filter();
    }

    /// <summary>Montre les packs d'un modèle.</summary>
    /// <param name="query">Modèle.</param>
    /// <param name="text">Texte mis dans le champ de recherche.</param>
    internal void Show(DriverPackQuery query, string text)
    {
        _query = null;
        SearchText = text;
        _query = query;
        Filter();
    }

    /// <summary>Choisit le système d'une référence du preset, s'il est dans la liste.</summary>
    internal void SelectSystem(string? osVersion)
    {
        if (DriverPackOs.Parse(osVersion) is { } os)
        {
            System = Systems.FirstOrDefault(s => s.Os == os && !s.IsImage) ?? AllSystems;
        }
    }

    /// <summary>Écrit le pack d'une ligne dans une référence du preset.</summary>
    internal DriverPackReference Reference(DriverPackRow row)
    {
        var pack = row.Pack;
        return new DriverPackReference
        {
            Manufacturer = pack.Manufacturer,
            Model = pack.Model,
            Identifiers = [.. pack.Identifiers],
            OsVersion = System is { IsImage: true } && row.IsExact ? null : pack.Os?.ShortText,
            Targets = pack.Os is { IsWinPE: true } ? ImageTargets.All & ~ImageTargets.Install : ImageTargets.Install,
        };
    }

    partial void OnSearchTextChanged(string value)
    {
        _query = null;
        Filter();
    }

    partial void OnSystemChanged(DriverPackSystem? value)
    {
        if (!_refreshing)
        {
            Filter();
        }
    }

    /// <summary>Relit les catalogues.</summary>
    [RelayCommand]
    private Task Refresh() => ReadAsync(DriverPackRead.Refresh);

    /// <summary>Montre les packs de cet ordinateur.</summary>
    [RelayCommand]
    private async Task ShowThisComputerAsync()
    {
        if (await Task.Run(_computer.Read) is { } identity)
        {
            Show(identity.ToQuery(), identity.Display);
        }
        else
        {
            Error = "Modèle de cet ordinateur introuvable.";
            ErrorDetails = null;
        }
    }

    private Task ReadAsync(DriverPackRead read) => _reading.Start(async token =>
    {
        IsLoading = true;
        try
        {
            var known = await Task.Run(() => _catalog.LoadAsync(read, token), token);
            token.ThrowIfCancellationRequested();
            _known = known;
            var failures = known.Sources.Where(s => s.Error is not null).ToList();
            Error = failures.Count == 0 ? null : "Catalogue non lu : " + string.Join(", ", failures.Select(f => f.Manufacturer)) + ".";
            ErrorDetails = failures.Count == 0 ? null : string.Join("\n", failures.Select(f => f.Error));
            RefreshSystems();
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                IsLoading = false;
                Filter();
            }
        }
    });

    private void RefreshSystems()
    {
        var edition = _session.SelectedEdition ?? _session.Editions.FirstOrDefault();
        var systems = new List<DriverPackSystem>();
        if (edition is not null && DriverPackOs.From(edition) is { } image)
        {
            systems.Add(new DriverPackSystem(image.Text + " (image)", image, IsImage: true));
        }

        systems.Add(AllSystems);
        systems.AddRange((_known?.Packs ?? [])
            .Select(p => p.Os)
            .OfType<DriverPackOs>()
            .Distinct()
            .OrderBy(o => o.IsWinPE)
            .ThenByDescending(o => o.Name.Length)
            .ThenByDescending(o => o.Name, StringComparer.Ordinal)
            .ThenBy(o => o.Architecture)
            .ThenByDescending(o => o.Version, StringComparer.Ordinal)
            .Select(o => new DriverPackSystem(o.Text, o)));
        if (systems.SequenceEqual(Systems))
        {
            return;
        }

        // Le système de l'image est choisi dès qu'elle est connue, et le reste quand l'édition change ; un autre choix est gardé.
        var selected = System;
        var isDefault = selected is null or { IsImage: true } || (selected == AllSystems && !Systems.Any(s => s.IsImage));
        _refreshing = true;
        Systems.Clear();
        foreach (var system in systems)
        {
            Systems.Add(system);
        }

        System = isDefault ? systems[0] : systems.Find(s => s == selected) ?? systems[0];
        _refreshing = false;
    }

    /// <summary>Applique la recherche et le système à ce qui est lu.</summary>
    private void Filter()
    {
        var packs = _known?.Packs ?? [];
        var found = _query is { } query ? DriverPackFinder.Sort(DriverPackFinder.OfModel(packs, query)) : DriverPackFinder.Search(packs, SearchText);
        if (_query is not null || SearchText.Trim().Length > 0)
        {
            // Le pack Windows PE d'un constructeur vaut pour les modèles trouvés.
            found = [.. found, .. found.Select(p => p.Manufacturer).Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(m => DriverPackFinder.ForWinPE(packs, m)).Except(found)];
        }

        var rows = System?.Os is { } os
            ? found
                .GroupBy(p => (p.Manufacturer, p.Model))
                .Select(g => DriverPackFinder.Choose(g, os))
                .OfType<DriverPackChoice>()
                .Select(c => new DriverPackRow(c.Pack, c.Fit))
            : found.Select(p => new DriverPackRow(p));

        // Une ligne inchangée garde sa coche.
        var before = _all.ToLookup(r => (r.Pack, r.IsExact));
        _all = rows.Select(r => before[(r.Pack, r.IsExact)].FirstOrDefault() ?? r).ToList();
        Rows.Replace(_all);
        if (SelectedRow is null || !Rows.Contains(SelectedRow))
        {
            SelectedRow = Rows.Count == 1 ? Rows[0] : null;
        }

        var models = _all.Select(r => r.Pack.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var date = _known?.Sources.Min(s => s.ReadAt);
        Summary = _known is null ? null
            : IntegrationText.Count(models, "modèle") + (date is { } read ? ", catalogues du " + FrenchFormat.DateAndTime(read) : string.Empty);
        OnPropertyChanged(nameof(EmptyText));
        Shown?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Lecture facultative : un refus laisse la liste vide.</summary>
    private async Task ReadFogModelsAsync()
    {
        IReadOnlyList<string> models = [];
        if (_fog.Client is { } client)
        {
            try
            {
                var inventory = await FogInventory.ReadModelsAsync(client, CancellationToken.None);
                models = inventory.Values.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
            }
            catch (Exception ex) when (FogErrors.IsExpected(ex))
            {
                _log.Warning("Modèles des postes FOG : " + FogErrors.Describe(ex).Message);
            }
        }

        FogModels.Clear();
        foreach (var model in models)
        {
            FogModels.Add(model);
        }

        OnPropertyChanged(nameof(HasFogModels));
    }
}

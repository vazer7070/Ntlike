using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Finish;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.SecureBoot;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>D'où viennent les rapports.</summary>
public enum FogReportOrigin
{
    /// <summary>Snapins du serveur FOG.</summary>
    Fog,

    /// <summary>Dossier où chaque ordinateur dépose son fichier.</summary>
    Folder,
}

/// <summary>Un ordinateur de la liste.</summary>
public sealed partial class FogReportRow(ComputerReportEntry entry, Action checkedChanged) : ObservableObject
{
    [ObservableProperty]
    private bool _isChecked;

    public ComputerReportEntry Entry { get; } = entry;

    public string Name => Entry.Name;

    public ComputerVerdict Verdict => Entry.Verdict;

    public string VerdictText => ComputerReportText.Verdict(Entry.Verdict);

    /// <summary>Raisons du verdict, une par ligne ; null pour un ordinateur conforme.</summary>
    public string? Reasons => Entry.Reasons.Count == 0 ? null : string.Join(Environment.NewLine, Entry.Reasons);

    public string Model => Entry.Model;

    public string Image => Entry.Image;

    public string Domain => Entry.Domain;

    public string Drivers => ComputerReportText.Drivers(Entry);

    public string Software => ComputerReportText.SoftwareCount(Entry);

    /// <summary>Ordre de la colonne : les nombres comme des nombres.</summary>
    public NaturalText? SoftwareOrder => NaturalText.Of(Software);

    /// <summary>« 2011 et 2023 » ; l'état quand les certificats n'ont pas été lus.</summary>
    public string SecureBoot => Entry.Report?.SecureBoot?.Family?.Name ?? Entry.SecureBoot;

    public DateTimeOffset? Written => Entry.Report?.Written;

    /// <summary>Année sur deux chiffres : la colonne tient dans une fenêtre étroite.</summary>
    public string When => Entry.Report?.Written.ToLocalTime().ToString("dd/MM/yy HH:mm", FrenchFormat.Culture) ?? string.Empty;

    /// <summary>FOG sait lui demander un rapport.</summary>
    internal bool CanAsk => Entry.HostId is not null;

    internal bool Matches(string text) =>
        new[] { Name, Model, Image, Domain, Entry.Serial, Entry.SecureBoot, VerdictText }.Concat(Entry.Reasons)
            .Any(v => v.Contains(text, StringComparison.CurrentCultureIgnoreCase));

    partial void OnIsCheckedChanged(bool value) => checkedChanged();
}

/// <summary>Section « Rapports » : ce que chaque ordinateur déployé a rendu, lu dans FOG ou dans un dossier partagé.</summary>
public sealed partial class FogReportsViewModel : FogSectionViewModel
{
    private IReadOnlyList<FogReportRow> _all = [];
    private bool _checking;
    private bool _isVisible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFolder), nameof(IsOffline), nameof(CanAsk))]
    private FogReportOrigin _origin;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    private string _folder = string.Empty;

    [ObservableProperty]
    private string _search = string.Empty;

    /// <summary>Seulement les ordinateurs à vérifier, en échec ou sans rapport.</summary>
    [ObservableProperty]
    private bool _onlyProblems;

    /// <summary>Seulement les ordinateurs dont le dernier rapport attend encore une étape.</summary>
    [ObservableProperty]
    private bool _onlyWaiting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TargetText))]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand), nameof(AskCommand))]
    private FogReportRow? _selected;

    /// <summary>Détails ouverts à la place de la liste.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsListVisible))]
    private FogReportDetailViewModel? _panel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyCanExecuteChangedFor(nameof(ExportCommand))]
    private bool _isLoaded;

    public FogReportsViewModel(FogContext context)
        : base(context)
    {
        UsePresetFolder();
    }

    public IReadOnlyList<Choice<FogReportOrigin>> Origins { get; } = [new(FogReportOrigin.Fog, "FOG"), new(FogReportOrigin.Folder, "Dossier")];

    public ObservableCollection<FogReportRow> Rows { get; } = [];

    public bool IsFolder => Origin == FogReportOrigin.Folder;

    public bool IsListVisible => Panel is null;

    public bool IsOffline => !IsFolder && !Connection.IsConnected;

    public bool IsEmpty => IsLoaded && Rows.Count == 0;

    /// <summary>Un rapport se demande par le client FOG.</summary>
    public bool CanAsk => !IsFolder;

    public string CountText => Rows.Count == _all.Count ? FinishText.Count(_all.Count, "ordinateur") : $"{Rows.Count} sur {FinishText.Count(_all.Count, "ordinateur")}";

    /// <summary>« 12 conformes, 2 à vérifier ».</summary>
    public string SummaryText => string.Join(", ", new[]
    {
        Count(ComputerVerdict.Right, "conforme", "conformes"),
        Count(ComputerVerdict.Review, "à vérifier", "à vérifier"),
        Count(ComputerVerdict.Failed, "en échec", "en échec"),
        Count(ComputerVerdict.Missing, "sans rapport", "sans rapport"),
        SecureBootFleet.Of(_all.Select(r => r.Entry)).Text is { Length: > 0 } fleet ? fleet : null,
    }.Where(t => t is not null));

    /// <summary>Les images de ce preset rendent un rapport.</summary>
    public bool IsRequested
    {
        get => Session.Preset.PostSetup.Report.Enabled;
        set => Change(IsRequested, value, v => Session.Preset.PostSetup.Report.Enabled = v, nameof(IsRequested));
    }

    /// <summary>Case de l'en-tête : coche ou décoche les ordinateurs affichés.</summary>
    public bool? AllChecked
    {
        get => Rows.Count(r => r.IsChecked) switch { 0 => false, var n when n == Rows.Count => true, _ => null };
        set
        {
            _checking = true;
            foreach (var row in Rows)
            {
                row.IsChecked = value == true;
            }

            _checking = false;
            OnTargetsChanged();
        }
    }

    public string TargetText => Targets switch
    {
        [] => SummaryText,
        [var one] => one.Entry.Reasons.Count == 0 ? $"{one.Name} : {one.VerdictText}" : $"{one.Name} : {string.Join(", ", one.Entry.Reasons)}",
        var many => FinishText.Count(many.Count, "ordinateur choisi", "ordinateurs choisis"),
    };

    /// <summary>Ordinateurs cochés, sinon celui de la ligne sélectionnée.</summary>
    private IReadOnlyList<FogReportRow> Targets => _all.Where(r => r.IsChecked).ToList() is { Count: > 0 } picked ? picked : Selected is { } row ? [row] : [];

    private bool CanRefresh => Operation.IsIdle && (IsFolder ? !string.IsNullOrWhiteSpace(Folder) : Connection.IsConnected);

    private bool CanExport => IsLoaded && Rows.Count > 0;

    private bool CanAskTargets => CanAsk && Connection.IsConnected && Operation.IsIdle && Targets.Any(r => r.CanAsk);

    private bool HasSelection => Selected is not null;

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    public async Task RefreshAsync()
    {
        var (origin, folder) = (Origin, Folder.Trim());
        var client = Connection.Client;
        var preset = Copy();
        IReadOnlyList<ComputerReportEntry> entries = [];
        IReadOnlyList<string> unreadable = [];
        var done = await Operation.RunAsync("Lecture des rapports", async (_, token) =>
        {
            if (origin == FogReportOrigin.Folder)
            {
                (entries, unreadable) = await Task.Run(() => FolderReports.Read(folder, preset, cancellationToken: token), token);
            }
            else
            {
                var api = Connection.Require();
                entries = await Task.Run(() => FogReportSource.ReadAsync(api, preset, cancellationToken: token), token);
            }
        });
        if (!done || origin != Origin || (origin == FogReportOrigin.Fog && !ReferenceEquals(client, Connection.Client)))
        {
            return;
        }

        var picked = _all.Where(r => r.IsChecked).Select(r => r.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selected = Selected?.Name;
        _checking = true;
        _all = entries.Select(e => new FogReportRow(e, OnTargetsChanged) { IsChecked = picked.Contains(e.Name) }).OrderByDescending(r => r.Entry.NeedsAttention).ToList();
        _checking = false;
        IsLoaded = true;
        Filter();
        Selected = Rows.FirstOrDefault(r => string.Equals(r.Name, selected, StringComparison.OrdinalIgnoreCase));
        OnTargetsChanged();
        if (unreadable.Count > 0)
        {
            Operation.Fail("Rapports", new FogError(FinishText.Count(unreadable.Count, "fichier illisible", "fichiers illisibles"), string.Join(Environment.NewLine, unreadable)));
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Open()
    {
        if (Selected is { } row)
        {
            Panel = new FogReportDetailViewModel(row.Entry, Context);
        }
    }

    [RelayCommand]
    public void ClosePanel() => Panel = null;

    [RelayCommand]
    private void BrowseFolder()
    {
        if (Context.Dialogs.OpenFolder("Dossier des rapports", string.IsNullOrWhiteSpace(Folder) ? null : Folder) is { } folder)
        {
            Folder = folder;
            LoadIfVisible();
        }
    }

    /// <summary>Écrit les ordinateurs affichés dans un fichier HTML ou CSV.</summary>
    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportAsync()
    {
        if (Context.Dialogs.SaveFile("Exporter les rapports", "Page web (*.html)|*.html|Tableur (*.csv)|*.csv", "Rapports.html") is not { } path)
        {
            return;
        }

        var entries = Rows.Select(r => r.Entry).ToList();
        var isTable = path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
        await Operation.RunAsync("Écriture de " + path, (_, token) => Task.Run(
            () => Context.Files.WriteAllText(path, isTable ? ComputerReportExport.Csv(entries) : ComputerReportExport.Html(entries), isTable ? TextFileEncoding.Utf8Bom : TextFileEncoding.Utf8), token));
    }

    /// <summary>Demande un nouveau rapport aux ordinateurs cochés : leur client FOG l'envoie à son prochain passage.</summary>
    [RelayCommand(CanExecute = nameof(CanAskTargets))]
    private async Task AskAsync()
    {
        var targets = Targets.Where(r => r.CanAsk).Select(r => r.Entry).ToList();
        IReadOnlyList<FogReportRequest> requests = [];
        if (!await Operation.RunAsync("Demande des rapports", async (_, token) => requests = await FogReportSource.RequestAsync(Connection.Require(), targets, token)))
        {
            return;
        }

        var refused = requests.Where(r => r.Error is not null).ToList();
        if (refused.Count > 0)
        {
            Operation.Fail("Rapports", new FogError($"Demande refusée pour {FinishText.Count(refused.Count, "ordinateur")}.", string.Join(Environment.NewLine, refused.Select(r => $"{r.Host} : {r.Error}"))));
        }
        else
        {
            Operation.Result = $"Rapport demandé à {FinishText.Count(requests.Count, "ordinateur")}.";
        }
    }

    public override void Reload()
    {
        UsePresetFolder();
        base.Reload();
    }

    public override void OnVisibleChanged(bool isVisible)
    {
        _isVisible = isVisible;
        if (isVisible)
        {
            OnPropertyChanged(nameof(IsRequested));
        }

        LoadIfVisible(onlyFirst: true);
    }

    public override void OnConnectionChanged()
    {
        if (!Connection.IsConnected && !IsFolder)
        {
            Clear();
        }

        OnPropertyChanged(nameof(IsOffline));
        base.OnConnectionChanged();
    }

    protected override void RefreshCommands()
    {
        RefreshCommand.NotifyCanExecuteChanged();
        ExportCommand.NotifyCanExecuteChanged();
        AskCommand.NotifyCanExecuteChanged();
    }

    partial void OnOriginChanged(FogReportOrigin value)
    {
        Clear();
        LoadIfVisible();
    }

    partial void OnFolderChanged(string value) => RefreshCommand.NotifyCanExecuteChanged();

    partial void OnSearchChanged(string value) => Filter();

    partial void OnOnlyProblemsChanged(bool value) => Filter();

    partial void OnOnlyWaitingChanged(bool value) => Filter();

    /// <summary>Le dossier du preset, s'il en a un ; il est lu quand les rapports ne vont pas dans FOG.</summary>
    private void UsePresetFolder()
    {
        var report = Session.Preset.PostSetup.Report;
        if (report.Folder?.Trim() is { Length: > 0 } folder)
        {
            Folder = folder;
            if (!Fog.Enabled || !report.SendToFog)
            {
                Origin = FogReportOrigin.Folder;
            }
        }
    }

    private void LoadIfVisible(bool onlyFirst = false)
    {
        if (_isVisible && !(onlyFirst && IsLoaded) && CanRefresh)
        {
            _ = RefreshAsync();
        }
    }

    private void Clear()
    {
        _all = [];
        Rows.Clear();
        Selected = null;
        Panel = null;
        IsLoaded = false;
        Operation.Clear();
        OnTargetsChanged();
    }

    private void Filter()
    {
        var text = Search.Trim();
        var selected = Selected;
        Rows.Clear();
        foreach (var row in _all.Where(r => (!OnlyProblems || r.Entry.NeedsAttention) && (!OnlyWaiting || r.Entry.IsWaiting) && (text.Length == 0 || r.Matches(text))))
        {
            Rows.Add(row);
        }

        Selected = selected is not null && Rows.Contains(selected) ? selected : null;
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(AllChecked));
        ExportCommand.NotifyCanExecuteChanged();
    }

    private void OnTargetsChanged()
    {
        if (_checking)
        {
            return;
        }

        OnPropertyChanged(nameof(AllChecked));
        OnPropertyChanged(nameof(TargetText));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(IsEmpty));
        AskCommand.NotifyCanExecuteChanged();
    }

    private string? Count(ComputerVerdict verdict, string one, string many) => _all.Count(r => r.Verdict == verdict) is var n and > 0 ? FinishText.Count(n, one, many) : null;
}

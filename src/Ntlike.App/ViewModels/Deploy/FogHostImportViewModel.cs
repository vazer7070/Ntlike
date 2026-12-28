using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Finish;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Deployment.Fog;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Champ d'un poste et la colonne du fichier qui le donne.</summary>
public sealed partial class FogImportColumn(FogHostField field, string label, IReadOnlyList<Choice<int>> columns, int column) : ObservableObject
{
    /// <summary>Champ sans colonne.</summary>
    public const int None = -1;

    public FogHostField Field { get; } = field;

    public string Label { get; } = label;

    public IReadOnlyList<Choice<int>> Columns { get; } = columns;

    [ObservableProperty]
    private int _column = column;
}

/// <summary>Ligne vérifiée, puis son résultat.</summary>
public sealed partial class FogImportRow(FogHostImportRow row) : ObservableObject
{
    public FogHostImportRow Row { get; } = row;

    public int Line => Row.Line;

    public string Name => Row.Name;

    public string Macs => string.Join(", ", Row.Macs);

    public string Image => Row.ImageName ?? string.Empty;

    public string Groups => string.Join(", ", Row.Groups);

    public string Disk => Row.Disk ?? string.Empty;

    public bool IsProblem => Error is not null || Row.Action == FogHostImportAction.Invalid;

    public string State => Error ?? (IsDone ? "Fait" : Row.Action switch
    {
        FogHostImportAction.Create => "À créer",
        FogHostImportAction.Update => Row.ExistingName is null ? "À mettre à jour" : $"À renommer : {Row.ExistingName} → {Row.Name}",
        FogHostImportAction.Skip => Row.ExistingName is null ? "Déjà inscrit" : "Déjà inscrit : " + Row.ExistingName,
        _ => Row.Problem ?? "Invalide",
    });

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(State))]
    private bool _isDone;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(State), nameof(IsProblem))]
    private string? _error;
}

/// <summary>Importation de postes depuis un fichier CSV : colonnes, vérification, puis envoi.</summary>
public sealed partial class FogHostImportViewModel : ObservableObject
{
    private readonly FogContext _context;
    private readonly FogHostsViewModel _owner;
    private readonly List<string> _groups = [];
    private readonly List<string> _docks;
    private FogHostCsv? _csv;
    private int? _imageId;
    private int _revision;

    [ObservableProperty]
    private string _macNamePrefix = string.Empty;

    public bool InvalidPrefix => !string.IsNullOrEmpty(MacNamePrefix) && !FogHostImportOptions.IsValidMacNamePrefix(MacNamePrefix);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFile))]
    private string? _file;

    /// <summary>Met à jour les postes déjà inscrits, au lieu de les laisser.</summary>
    [ObservableProperty]
    private bool _updateExisting;

    internal FogHostImportViewModel(FogContext context, FogHostsViewModel owner)
    {
        _context = context;
        _owner = owner;
        Operation = context.CreateOperation();
        Operation.RunningChanged += (_, _) => RefreshCommands();
        Image = new FogIdFieldViewModel("Aucune", () => _imageId, v => _imageId = v, Outdate);
        Image.SetItems(context.Connection.Lists.Images);
        Groups = new FogNamesFieldViewModel(() => _groups, Outdate);
        Groups.SetKnown(context.Connection.Lists.Groups.Select(g => g.Name));
        _docks = [.. context.Session.Preset.Unattend.ComputerNameIgnoredAddresses];
        Docks = new FogNamesFieldViewModel(() => _docks, Outdate) { Placeholder = FogRegistrationViewModel.DocksPlaceholder };
    }

    public FogOperation Operation { get; }

    public bool HasFile => _csv is not null;

    public ObservableCollection<FogImportColumn> Columns { get; } = [];

    /// <summary>Champs moins courants, repliés tant que le fichier ne les donne pas.</summary>
    public ObservableCollection<FogImportColumn> OtherColumns { get; } = [];

    public bool HasOtherColumns => OtherColumns.Any(c => c.Column != FogImportColumn.None);

    /// <summary>Image des postes dont le fichier n'en donne pas.</summary>
    public FogIdFieldViewModel Image { get; }

    /// <summary>Groupes de tous les postes importés.</summary>
    public FogNamesFieldViewModel Groups { get; }

    /// <summary>Adresses de docks : elles ne nomment pas l'hôte et FOG les ignore. Celles du preset au départ.</summary>
    public FogNamesFieldViewModel Docks { get; }

    public ObservableCollection<FogImportRow> Rows { get; } = [];

    public string? Summary => Rows.Count == 0
        ? null
        : string.Join(", ", new[]
        {
            (Count: Rows.Count(r => r.Row.Action == FogHostImportAction.Create), One: "à créer", Many: "à créer"),
            (Count: Rows.Count(r => r.Row.Action == FogHostImportAction.Update), One: "à mettre à jour", Many: "à mettre à jour"),
            (Count: Rows.Count(r => r.Row.Action == FogHostImportAction.Skip), One: "déjà inscrit", Many: "déjà inscrits"),
            (Count: Rows.Count(r => r.Row.Action == FogHostImportAction.Invalid), One: "invalide", Many: "invalides"),
        }.Where(p => p.Count > 0).Select(p => FinishText.Count(p.Count, p.One, p.Many)));

    /// <summary>Colonnes et objets que l'import ne reprend pas.</summary>
    public string? Ignored => FogHostImporter.DescribeIgnored(Rows.Select(r => r.Row));

    [RelayCommand]
    private async Task BrowseAsync()
    {
        if (_context.Dialogs.OpenFile("Postes à importer", "Fichiers CSV (*.csv;*.txt)|*.csv;*.txt|Tous les fichiers (*.*)|*.*") is { } path)
        {
            await LoadAsync(path);
        }
    }

    /// <summary>Lit un fichier et propose les colonnes d'après ses en-têtes.</summary>
    public async Task LoadAsync(string path)
    {
        string? text = null;
        if (!await Operation.RunAsync("Lecture du fichier", async (_, token) => text = Decode(await System.IO.File.ReadAllBytesAsync(path, token))))
        {
            return;
        }

        _csv = FogHostCsv.Parse(text!);
        File = path;
        OnPropertyChanged(nameof(HasFile));
        var mapping = _csv.SuggestMapping();
        IReadOnlyList<Choice<int>> columns = [new(FogImportColumn.None, "—"), .. _csv.Headers.Select((h, i) => new Choice<int>(i, h))];
        Columns.Clear();
        OtherColumns.Clear();
        foreach (var (field, label) in new[]
        {
            (FogHostField.Name, "Nom"), (FogHostField.Macs, "Adresses MAC"), (FogHostField.Image, "Image"), (FogHostField.Groups, "Groupes"),
            (FogHostField.Snapins, "Snapins"), (FogHostField.Description, "Description"), (FogHostField.Domain, "Domaine"), (FogHostField.OrganizationalUnit, "Unité d'organisation"),
            (FogHostField.Disk, "Disque"),
        })
        {
            var column = new FogImportColumn(field, label, columns, mapping.TryGetValue(field, out var index) ? index : FogImportColumn.None);
            column.PropertyChanged += (_, _) => Outdate();
            (field is FogHostField.Name or FogHostField.Macs or FogHostField.Image or FogHostField.Groups ? Columns : OtherColumns).Add(column);
        }

        OnPropertyChanged(nameof(HasOtherColumns));

        Outdate();
        await CheckAsync();
    }

    private bool CanCheck => HasFile && !InvalidPrefix && Operation.IsIdle && _context.Connection.IsConnected;

    /// <summary>Compare le fichier et le serveur ; rien n'est écrit.</summary>
    [RelayCommand(CanExecute = nameof(CanCheck))]
    private async Task CheckAsync()
    {
        if (_csv is not { } csv || !CanCheck)
        {
            return;
        }

        var revision = _revision;
        IReadOnlyList<FogHostImportRow> rows = [];
        var options = new FogHostImportOptions
        {
            Mapping = Columns.Concat(OtherColumns).Where(c => c.Column != FogImportColumn.None).ToDictionary(c => c.Field, c => c.Column),
            UpdateExisting = UpdateExisting,
            MacNamePrefix = string.IsNullOrEmpty(MacNamePrefix) ? null : MacNamePrefix,
            DefaultImageId = _imageId,
            Groups = [.. _groups],
            IgnoredAddresses = [.. _docks],
            DefaultDisk = FogTargetDisk.From(_context.Session.Preset.Deployment.Fog.Publish.TargetDisk),
        };
        if (await Operation.RunAsync("Vérification", async (_, token) => rows = await FogHostImporter.CheckAsync(_context.Connection.Require(), csv, options, token))
            && revision == _revision)
        {
            Rows.Clear();
            foreach (var row in rows)
            {
                Rows.Add(new FogImportRow(row));
            }

            OnRowsChanged();
        }
    }

    private bool CanImport => CanCheck && Rows.Any(r => r.Row.Action is FogHostImportAction.Create or FogHostImportAction.Update);

    [RelayCommand(CanExecute = nameof(CanImport))]
    private async Task ImportAsync()
    {
        var rows = Rows.Select(r => r.Row).ToList();
        var total = rows.Count(r => r.Action is FogHostImportAction.Create or FogHostImportAction.Update);
        var finished = 0;
        IReadOnlyList<FogHostImportResult> results = [];
        await Operation.RunAsync("Importation", async (progress, token) =>
        {
            var relay = new FogRelay<FogHostImportResult>(r =>
            {
                progress.Report(new FogProgress("Importation : " + r.Row.Name, 100.0 * Interlocked.Increment(ref finished) / total));
                _context.Dispatcher.Post(() => Show(r));
            });
            results = await FogHostImporter.ApplyAsync(_context.Connection.Require(), rows, relay, token);
        });
        var failures = results.Count(r => r.Error is not null);
        var done = results.Count - failures;
        if (results.Count > 0)
        {
            _context.Log.Success("Postes FOG importés : " + done);
        }

        if (failures == 0 && results.Count == total)
        {
            await _owner.CompleteAsync(reloadLists: true);
        }
        else
        {
            // Le fichier reste ouvert : les lignes refusées disent pourquoi, et une nouvelle vérification ne propose qu'elles.
            if (failures > 0)
            {
                Operation.Fail("Importation", new FogError($"{FinishText.Count(failures, "poste")} en échec."));
            }

            await _owner.RefreshAsync();
            ImportCommand.NotifyCanExecuteChanged();
        }
    }

    partial void OnUpdateExistingChanged(bool value) => Outdate();

    partial void OnMacNamePrefixChanged(string value)
    {
        OnPropertyChanged(nameof(InvalidPrefix));
        Outdate();
    }

    /// <summary>La vérification affichée ne correspond plus aux choix.</summary>
    private void Outdate()
    {
        _revision++;
        Rows.Clear();
        OnRowsChanged();
    }

    private void OnRowsChanged()
    {
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(Ignored));
        RefreshCommands();
    }

    private void RefreshCommands()
    {
        CheckCommand.NotifyCanExecuteChanged();
        ImportCommand.NotifyCanExecuteChanged();
    }

    private void Show(FogHostImportResult result)
    {
        if (Rows.FirstOrDefault(r => ReferenceEquals(r.Row, result.Row)) is { } row)
        {
            row.Error = result.Error;
            row.IsDone = result.Error is null;
        }
    }

    /// <summary>UTF-8, sinon Windows-1252 : Excel enregistre encore ses fichiers CSV dans la page de codes de Windows.</summary>
    private static string Decode(byte[] content)
    {
        try
        {
            using var reader = new StreamReader(new MemoryStream(content), new UTF8Encoding(false, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(content);
        }
    }
}

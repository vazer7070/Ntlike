using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Integrate;
using Ntlike.App.ViewModels.Integrate;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Modèle et son dossier de pilotes ; écrit directement dans l'élément du preset.</summary>
public sealed partial class FogDriverModelRow : ObservableObject
{
    private readonly Action _changed;
    private readonly IDialogService _dialogs;

    public FogDriverModelRow(FogModelDrivers item, IDialogService dialogs, Action changed)
    {
        Item = item ?? throw new ArgumentNullException(nameof(item));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
    }

    public FogModelDrivers Item { get; }

    public bool Enabled
    {
        get => Item.Enabled;
        set => Write(Item.Enabled, value, v => Item.Enabled = v, nameof(Enabled));
    }

    /// <summary>Nom que le firmware annonce.</summary>
    public string Model
    {
        get => Item.Model;
        set => Write(Item.Model, value ?? string.Empty, v => Item.Model = v, nameof(Model));
    }

    public FogModelMatch Match
    {
        get => Item.Match;
        set => Write(Item.Match, value, v => Item.Match = v, nameof(Match));
    }

    public string Path
    {
        get => Item.Path;
        set => Write(Item.Path, value ?? string.Empty, v => Item.Path = v, nameof(Path));
    }

    /// <summary>Pack de constructeur téléchargé quand aucun dossier n'est donné.</summary>
    public DriverPackReference? Pack
    {
        get => Item.Pack;
        set
        {
            Item.Pack = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasPack));
            OnPropertyChanged(nameof(PathPlaceholder));
            _changed();
        }
    }

    public bool HasPack => Item.Pack is not null;

    /// <summary>Champ vide : le pack choisi, ou ce qui est attendu.</summary>
    public string PathPlaceholder => Item.Pack is not { } pack ? "Dossier des pilotes"
        : "Pack " + (DriverPackResolver.FromAddress(pack)?.Name ?? DriverPack.NameOf(pack.Manufacturer, pack.Model))
            + (DriverPackOs.Parse(pack.OsVersion) is { } os ? ", " + os.Text : string.Empty);

    [RelayCommand]
    private void RemovePack() => Pack = null;

    [RelayCommand]
    private void Browse()
    {
        if (_dialogs.OpenFolder("Pilotes de " + (Model.Length == 0 ? "ce modèle" : Model)) is { } folder)
        {
            Path = folder;
        }
    }

    private void Write<T>(T current, T value, Action<T> write, string property)
    {
        if (!EqualityComparer<T>.Default.Equals(current, value))
        {
            write(value);
            OnPropertyChanged(property);
            _changed();
        }
    }
}

/// <summary>Modèle du parc et ses pilotes.</summary>
public sealed class FogFleetRow(FogFleetModel model)
{
    internal FogFleetModel Model { get; } = model;

    public string Name => Model.Name;

    public int Count => Model.Hosts.Count;

    public string State => Model.Text;

    public IssueSeverity? Severity => Model.State switch
    {
        FogDriversState.Complete => null,
        FogDriversState.NotChecked => IssueSeverity.Info,
        FogDriversState.Incomplete when Model.Coverage is not { Missing.Count: > 0 } => IssueSeverity.Info,
        _ => IssueSeverity.Warning,
    };

    public string? Glyph => Severity is { } severity ? IssueLine.GlyphFor(severity) : null;

    /// <summary>Postes de ce modèle.</summary>
    public string Hosts => string.Join(", ", Model.Hosts.Select(h => h.Name));

    /// <summary>Périphériques sans pilote et leur identifiant (infobulle).</summary>
    public string? Details => Model.Coverage is { Missing.Count: > 0 } coverage ? string.Join("\n", coverage.Missing.Take(12).Select(d => $"{d.Device.DisplayName} : {d.Device.MainId}")) : null;

    /// <summary>Aucune entrée du preset ne le désigne.</summary>
    public bool CanAdd => Model.State == FogDriversState.NoEntry;
}

/// <summary>Section « Pilotes » : pilotes choisis au déploiement d'après le modèle du poste, et accès SSH qui les envoie.</summary>
public sealed partial class FogDriversViewModel : FogSectionViewModel
{
    private IReadOnlyList<string> _serverModels = [];

    public FogDriversViewModel(FogContext context)
        : base(context)
    {
        Ssh = new FogSshAccessViewModel(
            "Envoyer les fichiers par SSH", context, Operation, () => Fog.Ssh, () => FogServerAddress.TryParse(Fog.ServerUrl, out var server) ? server.Host : null, FieldChanged);
        LoadModels();
    }

    public override IReadOnlyList<string> IssuePaths => ["modelDrivers", "ssh"];

    private FogModelDriverOptions Options => Fog.ModelDrivers;

    public bool Enabled
    {
        get => Options.Enabled;
        set => Change(Options.Enabled, value, v => Options.Enabled = v, nameof(Enabled));
    }

    public string ServerDirectory
    {
        get => Typed.Show(Options.ServerDirectory);
        set => Change(Options.ServerDirectory, Typed.Keep(value, (value ?? string.Empty).Trim()), v => Options.ServerDirectory = v, nameof(ServerDirectory));
    }

    public ObservableCollection<FogDriverModelRow> Models { get; } = [];

    public IReadOnlyList<Choice<FogModelMatch>> Matches { get; } =
    [
        new(FogModelMatch.Exact, "Est"),
        new(FogModelMatch.Prefix, "Commence par"),
        new(FogModelMatch.Contains, "Contient"),
    ];

    /// <summary>Modèles des postes du serveur qui n'ont pas encore de pilotes.</summary>
    public ObservableCollection<string> KnownModels { get; } = [];

    public bool HasKnownModels => KnownModels.Count > 0;

    /// <summary>Modèle du serveur choisi dans la liste : il est ajouté, et la liste revient à vide.</summary>
    public string? PickedModel
    {
        get => null;
        set
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                AddModel(value);
                OnPropertyChanged();
            }
        }
    }

    [RelayCommand]
    private void Add() => AddModel(string.Empty);

    /// <summary>Ajoute le modèle de cet ordinateur.</summary>
    [RelayCommand]
    private async Task AddThisComputerAsync()
    {
        string? model = null;
        if (await Operation.RunAsync("Modèle de cet ordinateur", async (_, token) => model = await Context.Access.ReadComputerModelAsync(token)))
        {
            if (string.IsNullOrWhiteSpace(model))
            {
                Operation.Fail("Modèle", new FogError("Modèle de cet ordinateur introuvable."));
                return;
            }

            AddModel(model);
        }
    }

    [RelayCommand]
    private void Remove(FogDriverModelRow? row)
    {
        if (row is not null && Models.Remove(row))
        {
            Options.Models.Remove(row.Item);
            RefreshKnownModels();
            Changed();
        }
    }

    /// <summary>Choisit le pack de constructeur d'un modèle ; il est téléchargé à l'envoi ou à la construction.</summary>
    [RelayCommand]
    private async Task PickPackAsync(FogDriverModelRow? row)
    {
        if (row is null)
        {
            return;
        }

        var query = row.Model.Trim().Length == 0 ? null : new DriverPackQuery { Model = row.Model.Trim() };
        if (await Context.Packs.PickAsync(query, row.Pack) is not { } pack)
        {
            return;
        }

        row.Pack = pack;
        row.Path = string.Empty;
        if (row.Model.Trim().Length == 0 && pack.Model.Length > 0)
        {
            row.Model = pack.Model;
        }
    }

    /// <summary>Ajoute un modèle, ou complète celui de la liste.</summary>
    public FogDriverModelRow AddModel(string model, string? folder = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        var name = model.Trim();
        if (name.Length > 0 && Models.FirstOrDefault(m => string.Equals(m.Model.Trim(), name, StringComparison.OrdinalIgnoreCase)) is { } existing)
        {
            if (folder is not null)
            {
                existing.Path = folder;
            }

            return existing;
        }

        var item = new FogModelDrivers { Model = name, Path = folder ?? string.Empty };
        Options.Models.Add(item);
        var row = Row(item);
        Models.Add(row);
        RefreshKnownModels();
        Changed();
        return row;
    }

    /// <summary>Accès SSH au serveur.</summary>
    public FogSshAccessViewModel Ssh { get; }

    // ----- Parc -----

    /// <summary>Modèles du serveur, du matériel importé et du preset, les plus incomplets d'abord.</summary>
    public ObservableCollection<FogFleetRow> Fleet { get; } = [];

    /// <summary>« 12 postes sans inventaire », ou null.</summary>
    [ObservableProperty]
    private string? _fleetNote;

    private bool CanCompare => Operation.IsIdle && Connection.Client is not null;

    /// <summary>Compare les postes du serveur aux pilotes par modèle.</summary>
    [RelayCommand(CanExecute = nameof(CanCompare))]
    private async Task CompareFleetAsync()
    {
        if (Connection.Client is not { } client)
        {
            return;
        }

        IReadOnlyList<FogFleetModel> models = [];
        IReadOnlyList<FogFleetHost> hosts = [];
        if (await Operation.RunAsync("Comparaison du parc", async (_, token) =>
        {
            hosts = await FogFleet.ReadAsync(client, token);
            var service = Context.Services.GetRequiredService<DriverCoverageService>();
            var basis = await service.ReadAsync(token);
            models = await Task.Run(() => FogFleet.Compare(hosts, basis.Preset.Deployment.Fog.ModelDrivers.Models, basis.Request, basis.Expand, service.Inputs, token), token);
        }))
        {
            Fleet.Clear();
            foreach (var model in models)
            {
                Fleet.Add(new FogFleetRow(model));
            }

            var unknown = hosts.Count(h => h.Names.Count == 0);
            FleetNote = unknown == 0 ? null : IntegrationText.Count(unknown, "poste") + " sans inventaire";
        }
    }

    /// <summary>Ajoute une entrée pour un modèle du parc.</summary>
    [RelayCommand]
    private void AddFleetModel(FogFleetRow? row)
    {
        if (row is not null)
        {
            AddModel(row.Model.Hosts.FirstOrDefault()?.Names.FirstOrDefault() ?? row.Name);
        }
    }

    // ----- Envoi -----

    private bool CanSend => Operation.IsIdle;

    /// <summary>Envoie les pilotes sans construire l'image.</summary>
    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendAsync()
    {
        FogHostedContext? hosted = null;
        IReadOnlyList<string> problems = [];
        var done = await Operation.RunAsync("Préparation des pilotes", async (progress, token) =>
        {
            var preset = PresetSerializer.Load(PresetSerializer.Save(Session.Preset)).Preset;
            hosted = new FogHostedContext(Context.Processes, Context.Files, Context.Tools, Context.Services, progress);
            var request = CreateRequest();
            if (!preset.Deployment.Fog.Ssh.Enabled || !preset.Deployment.Fog.ModelDrivers.Models.Any(m => m.Enabled))
            {
                throw new InvalidOperationException(Missing(preset.Deployment.Fog));
            }

            preset.Drivers.Packs.Clear();
            var packs = await Context.Build.ResolveDriverPacksAsync(preset, request, OnlineUpdateMode.Download, token);
            preset = packs.Preset;
            await Task.Run(
                async () =>
                {
                    var plan = new PlanContext(preset, request, new WorkspaceLayout(request.WorkspaceRoot), Connection.Secrets, Context.Tools, Context.Inputs);
                    var action = FogModelDriversPlanner.CreateAction(plan);
                    problems = packs.Issues.Concat(plan.Issues).Select(i => i.Message).Distinct(StringComparer.Ordinal).ToList();
                    if (action is null)
                    {
                        throw new InvalidOperationException(problems.Count > 0 ? problems[0] : Missing(preset.Deployment.Fog));
                    }

                    await action.RunAsync(hosted, token).ConfigureAwait(false);
                },
                token);
        });
        if (!done || hosted is null)
        {
            return;
        }

        var notes = problems.Concat(hosted.Warnings).ToList();
        Operation.Result = hosted.LastLine;
        Context.Log.Success("Pilotes FOG : " + hosted.LastLine);
        if (notes.Count > 0)
        {
            Operation.Fail("Pilotes FOG", new FogError(notes[0], notes.Count > 1 ? string.Join(Environment.NewLine, notes.Skip(1)) : null));
        }
    }

    public override void OnConnectionChanged()
    {
        _serverModels = [];
        Fleet.Clear();
        FleetNote = null;
        RefreshKnownModels();
        RefreshCommands();
        base.OnConnectionChanged();
    }

    public override void OnVisibleChanged(bool isVisible)
    {
        Ssh.RefreshPlaceholder();
        if (isVisible && _serverModels.Count == 0)
        {
            _ = ReadServerModelsAsync();
        }
    }

    public override void Reload()
    {
        LoadModels();
        Ssh.Reload();
        Operation.Clear();
        base.Reload();
    }

    /// <summary>Titre de l'onglet : une image Linux n'y règle que l'accès SSH.</summary>
    public string Title => IsLinux ? "SSH" : "Pilotes";

    protected override void RefreshCommands()
    {
        SendCommand.NotifyCanExecuteChanged();
        CompareFleetCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Modèles relevés par l'inventaire des postes. Lecture facultative : un refus laisse la liste vide.</summary>
    private async Task ReadServerModelsAsync()
    {
        if (Connection.Client is not { } client)
        {
            return;
        }

        try
        {
            var inventory = await FogInventory.ReadModelsAsync(client, CancellationToken.None);
            if (ReferenceEquals(client, Connection.Client))
            {
                _serverModels = inventory.Values.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
                RefreshKnownModels();
            }
        }
        catch (Exception ex) when (FogErrors.IsExpected(ex))
        {
            Context.Log.Warning("Modèles des postes FOG : " + FogErrors.Describe(ex).Message);
        }
    }

    private void RefreshKnownModels()
    {
        KnownModels.Clear();
        foreach (var model in _serverModels.Except(Models.Select(m => m.Model.Trim()), StringComparer.OrdinalIgnoreCase))
        {
            KnownModels.Add(model);
        }

        OnPropertyChanged(nameof(HasKnownModels));
    }

    private void LoadModels()
    {
        Models.Clear();
        foreach (var item in Options.Models)
        {
            Models.Add(Row(item));
        }

        RefreshKnownModels();
    }

    private FogDriverModelRow Row(FogModelDrivers item) => new(item, Context.Dialogs, FieldChanged);

    /// <summary>Demande sans source quand aucune n'est choisie : l'envoi des pilotes n'en a pas besoin.</summary>
    private BuildRequest CreateRequest()
    {
        var layout = Context.Build.Layout;
        return string.IsNullOrWhiteSpace(Session.SourcePath)
            ? new BuildRequest
            {
                SourcePath = layout.MediaDirectory,
                WorkspaceRoot = layout.Root,
                PresetDirectory = string.IsNullOrEmpty(Session.PresetPath) ? null : Core.Utilities.WinPath.GetDirectoryName(Session.PresetPath),
            }
            : Context.Build.CreateRequest();
    }

    private static string Missing(FogOptions fog) =>
        !fog.ModelDrivers.Models.Any(m => m.Enabled) ? "Aucun modèle à envoyer."
        : !fog.Ssh.Enabled ? "Activez l'accès SSH pour envoyer les pilotes."
        : "Indiquez le compte SSH du serveur.";
}

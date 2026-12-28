using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Finish;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Registration;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Poste inscrit dans FOG.</summary>
public sealed partial class FogHostRow : ObservableObject
{
    private readonly Action _checkedChanged;

    [ObservableProperty]
    private bool _isChecked;

    /// <summary>Disque que FOG effacera, règle du preset comprise pour les postes de ses groupes.</summary>
    [ObservableProperty]
    private FogDiskPreview _disk = new(string.Empty);

    public FogHostRow(FogHost host, IReadOnlyList<string> macs, string? model, (string? Model, string? Serial) inventoriedDisk, Action checkedChanged)
    {
        Host = host ?? throw new ArgumentNullException(nameof(host));
        _checkedChanged = checkedChanged;
        Macs = macs;
        Model = model ?? string.Empty;
        InventoriedDisk = inventoriedDisk;
        Groups = FogInventory.Text(host.Extra, "groups") ?? string.Empty;
        LastContact = new[] { "lastcheckin", "agentCheckin", "lastping" }.Select(n => FogInventory.Date(host.Extra, n)).Max();
        IsPending = host.Pending == true;
        IsToRename = FogRegistrationPlugin.IsToRename(host);

        // Le code du dernier ping ne dit rien d'un poste jamais joint. 111 : le poste répond, port fermé.
        var answers = FogInventory.Date(host.Extra, "lastping") is not null && FogInventory.Number(host.Extra, "pingstatuscode") is 0 or 111;
        State = IsPending ? "À approuver" : IsToRename ? "À renommer" : FogInventory.Date(host.Extra, "lastping") is null ? string.Empty : answers ? "En ligne" : "Hors ligne";
    }

    public FogHost Host { get; }

    public int Id => Host.Id ?? 0;

    public string Name => Host.Name ?? string.Empty;

    public IReadOnlyList<string> Macs { get; }

    public string Mac => Macs.Count > 1 ? $"{Macs[0]} +{Macs.Count - 1}" : Macs.FirstOrDefault() ?? string.Empty;

    public string MacDetail => string.Join(Environment.NewLine, Macs);

    public string Model { get; }

    internal (string? Model, string? Serial) InventoriedDisk { get; }

    public string Image => Host.ImageName ?? string.Empty;

    /// <summary>Noms des groupes, séparés par des virgules.</summary>
    public string Groups { get; }

    public DateTimeOffset? LastContact { get; }

    public string LastContactText => LastContact?.ToString("d", FrenchFormat.Culture) ?? "Jamais";

    public string? LastContactDetail => LastContact?.ToString("g", FrenchFormat.Culture);

    public bool IsPending { get; }

    /// <summary>L'extension d'inscription n'a pas pu donner son nom à ce poste.</summary>
    public bool IsToRename { get; }

    /// <summary>L'état demande une action.</summary>
    public bool NeedsAction => IsPending || IsToRename;

    /// <summary>Raison laissée par l'extension d'inscription.</summary>
    public string? StateDetail => IsToRename ? Host.Description : null;

    public string State { get; }

    internal bool Matches(string text) =>
        new[] { Name, Model, Image, Groups, State, Host.Description }.Concat(Macs)
            .Any(v => v?.Contains(text, StringComparison.CurrentCultureIgnoreCase) == true);

    partial void OnIsCheckedChanged(bool value) => _checkedChanged();
}

/// <summary>Section « Postes » : hôtes du serveur, modification à l'unité ou en lot, importation et tâches.</summary>
public sealed partial class FogHostsViewModel : FogSectionViewModel
{
    private IReadOnlyList<FogHostRow> _all = [];
    private bool _checking;

    [ObservableProperty]
    private string _search = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TargetText), nameof(HasTargets))]
    private FogHostRow? _selectedHost;

    /// <summary>Formulaire ouvert à la place de la liste : <see cref="FogHostFormViewModel"/>, <see cref="FogHostImportViewModel"/>, <see cref="FogHostSyncViewModel"/> ou <see cref="FogHostTaskViewModel"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsListVisible))]
    private object? _panel;

    /// <summary>La liste a été lue au moins une fois depuis la connexion.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(IsOffline))]
    private bool _isLoaded;

    public FogHostsViewModel(FogContext context)
        : base(context)
    {
    }

    public ObservableCollection<FogHostRow> Hosts { get; } = [];

    public bool IsListVisible => Panel is null;

    public bool IsOffline => !Connection.IsConnected;

    public bool IsEmpty => IsLoaded && Hosts.Count == 0;

    public string CountText => Hosts.Count == _all.Count ? FinishText.Count(_all.Count, "poste") : $"{Hosts.Count} sur {FinishText.Count(_all.Count, "poste")}";

    /// <summary>Postes cochés, sinon le poste sélectionné.</summary>
    public IReadOnlyList<FogHostRow> Targets =>
        _all.Where(h => h.IsChecked).ToList() is { Count: > 0 } picked ? picked : SelectedHost is { } host ? [host] : [];

    public bool HasTargets => Targets.Count > 0;

    public string TargetText => Targets switch
    {
        [] => "Aucun poste choisi",
        [var one] => one.Name,
        var many => FinishText.Count(many.Count, "poste choisi", "postes choisis"),
    };

    /// <summary>Case de l'en-tête : coche ou décoche les postes affichés.</summary>
    public bool? AllChecked
    {
        get => Hosts.Count(h => h.IsChecked) switch { 0 => false, var n when n == Hosts.Count => true, _ => null };
        set
        {
            _checking = true;
            foreach (var host in Hosts)
            {
                host.IsChecked = value == true;
            }

            _checking = false;
            OnTargetsChanged();
        }
    }

    private bool CanUseServer => Connection.IsConnected && Operation.IsIdle;

    /// <summary>Relit tout ce que la section montre, images, groupes et snapins compris.</summary>
    [RelayCommand(CanExecute = nameof(CanUseServer))]
    public Task RefreshAsync() => ReadAsync(withLists: true);

    /// <summary>Relit les postes, leurs adresses et leur modèle.</summary>
    private async Task ReadAsync(bool withLists = false)
    {
        var client = Connection.Client;
        IReadOnlyList<FogHost> hosts = [];
        ILookup<int, string> macs = Array.Empty<FogMacAddressAssociation>().ToLookup(_ => 0, _ => string.Empty);
        IReadOnlyDictionary<int, string> models = new Dictionary<int, string>();
        var disks = new Dictionary<int, (string? Model, string? Serial)>();
        var done = await Operation.RunAsync("Lecture des postes", async (_, token) =>
        {
            var api = Connection.Require();
            hosts = await api.ListAllAsync<FogHost>(FogClasses.Host, null, token);
            macs = (await api.ListAllAsync<FogMacAddressAssociation>("macaddressassociation", null, token))
                .Where(m => m is { HostId: not null, Mac.Length: > 0 })
                .OrderByDescending(m => m.Primary == true)
                .ToLookup(m => m.HostId!.Value, m => m.Mac!);
            try
            {
                models = await FogInventory.ReadModelsAsync(api, token, disks);
            }
            catch (FogApiException)
            {
                // Sans droit sur les inventaires, la colonne reste vide.
            }

            if (withLists)
            {
                await Connection.ReloadListsAsync(token);
            }
        });
        if (!done || !ReferenceEquals(client, Connection.Client))
        {
            return;
        }

        var picked = _all.Where(h => h.IsChecked).Select(h => h.Id).ToHashSet();
        var selected = SelectedHost?.Id;
        _checking = true;
        _all = hosts.Where(h => h.Id is > 0)
            .DistinctBy(h => h.Id)
            .Select(h => new FogHostRow(
                h,
                macs[h.Id!.Value].Any() ? macs[h.Id.Value].ToList() : h.PrimaryMac is { Length: > 0 } primary ? [primary] : [],
                models.GetValueOrDefault(h.Id.Value),
                disks.GetValueOrDefault(h.Id.Value),
                OnTargetsChanged) { IsChecked = picked.Contains(h.Id.Value) })
            .OrderByDescending(h => h.NeedsAction)
            .ThenBy(h => h.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        _checking = false;
        IsLoaded = true;
        RefreshDisks();
        ApplyFilter();
        SelectedHost = Hosts.FirstOrDefault(h => h.Id == selected);
        OnTargetsChanged();
    }

    /// <summary>La publication ne donne la règle du disque qu'aux postes des groupes du preset.</summary>
    private void RefreshDisks()
    {
        var rule = FogTargetDisk.From(Publish.TargetDisk);
        foreach (var row in _all)
        {
            var groups = row.Groups.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            row.Disk = FogDiskPreview.Of(
                Publish.Groups.Any(g => groups.Contains(g.Trim(), StringComparer.OrdinalIgnoreCase)) ? rule : null,
                row.Host.KernelDevice,
                row.Host.KernelArgs,
                row.InventoriedDisk.Model,
                row.InventoriedDisk.Serial);
        }
    }

    public override void Reload()
    {
        base.Reload();
        RefreshDisks();
    }

    // ----- Formulaires -----

    [RelayCommand(CanExecute = nameof(CanUseServer))]
    private void Add() => Panel = new FogHostFormViewModel(Context, this, []);

    private bool CanUseTargets => CanUseServer && HasTargets;

    /// <summary>Modifie un poste, ou plusieurs à la fois.</summary>
    [RelayCommand(CanExecute = nameof(CanUseTargets))]
    private async Task EditAsync()
    {
        var form = new FogHostFormViewModel(Context, this, Targets);
        Panel = form;
        await form.LoadAsync();
    }

    [RelayCommand(CanExecute = nameof(CanUseTargets))]
    private void Launch()
    {
        var form = new FogHostTaskViewModel(Context, this, Targets);
        form.Launched += (_, _) => TaskLaunched?.Invoke(this, EventArgs.Empty);
        Panel = form;
    }

    /// <summary>Une tâche vient d'être lancée.</summary>
    internal event EventHandler? TaskLaunched;

    [RelayCommand(CanExecute = nameof(CanUseServer))]
    private void Import() => Panel = new FogHostImportViewModel(Context, this);

    private bool CanApplyPreset => CanUseServer && FogHostSync.Groups(Session.Preset).Count > 0;

    /// <summary>Compare les postes des groupes du preset à ce qu'il demande, avant de les corriger.</summary>
    [RelayCommand(CanExecute = nameof(CanApplyPreset))]
    private async Task ApplyPresetAsync()
    {
        var panel = new FogHostSyncViewModel(Context, this);
        Panel = panel;
        await panel.CheckAsync();
    }

    /// <summary>Relit la liste cachée par un formulaire qui reste ouvert.</summary>
    internal Task ReloadBehindAsync() => ReadAsync();

    /// <summary>Referme le formulaire.</summary>
    [RelayCommand]
    public void ClosePanel() => Panel = null;

    /// <summary>Referme le formulaire et relit la liste.</summary>
    internal async Task CompleteAsync(bool reloadLists = false)
    {
        Panel = null;
        if (reloadLists)
        {
            await Connection.ReloadListsAsync();
        }

        await ReadAsync();
    }

    [RelayCommand(CanExecute = nameof(CanUseTargets))]
    private async Task DeleteAsync()
    {
        var targets = Targets;
        var question = targets.Count == 1 ? $"Supprimer « {targets[0].Name} » de FOG ?" : $"Supprimer {targets.Count} postes de FOG ?";
        if (!Context.Dialogs.Confirm("Postes", question, isDanger: true))
        {
            return;
        }

        await ForEachAsync("Suppression", targets, (client, host, token) => client.DeleteHostAsync(host.Id, token));
        await RefreshAfterChangeAsync();
    }

    private bool CanApprove => CanUseServer && Targets.Any(t => t.IsPending);

    /// <summary>Approuve les postes que le client FOG a inscrits lui-même.</summary>
    [RelayCommand(CanExecute = nameof(CanApprove))]
    private async Task ApproveAsync()
    {
        await ForEachAsync("Approbation", Targets.Where(t => t.IsPending).ToList(), (client, host, token) =>
            client.SendAsync(HttpMethod.Put, FogClasses.Host, host.Id, new System.Text.Json.Nodes.JsonObject { ["pending"] = "0" }, cancellationToken: token));
        await RefreshAfterChangeAsync();
    }

    /// <summary>Postes déjà lus.</summary>
    internal IReadOnlyList<FogHostRow> Find(IReadOnlyCollection<int> ids) => _all.Where(h => ids.Contains(h.Id)).ToList();

    public bool HasPending => _all.Any(h => h.IsPending);

    /// <summary>
    /// Même travail pour chaque poste. Le refus d'un poste n'arrête pas les suivants ; la perte du serveur arrête tout.
    /// </summary>
    /// <returns>Vrai si tous les postes sont faits.</returns>
    internal async Task<bool> ForEachAsync(string title, IReadOnlyList<FogHostRow> hosts, Func<FogApiClient, FogHostRow, CancellationToken, Task> work, FogOperation? operation = null)
    {
        operation ??= Operation;
        var failures = new List<string>();
        FogError? first = null;
        var done = await operation.RunAsync(title, async (progress, token) =>
        {
            var client = Connection.Require();
            for (var i = 0; i < hosts.Count; i++)
            {
                progress.Report(new FogProgress($"{title} : {hosts[i].Name}", 100.0 * i / hosts.Count));
                try
                {
                    await work(client, hosts[i], token);
                }
                catch (Exception ex) when (ex is FogApiException or FogPreconditionException or ArgumentException)
                {
                    var error = FogErrors.Describe(ex);
                    first ??= error;
                    failures.Add($"{hosts[i].Name} : {error.Message}");
                }
            }
        });
        if (first is not null)
        {
            operation.Fail(title, failures.Count == 1
                ? new FogError(failures[0], first.Detail)
                : new FogError($"{failures.Count} postes sur {hosts.Count} en échec.", string.Join(Environment.NewLine, failures)));
            return false;
        }

        return done;
    }

    private async Task RefreshAfterChangeAsync()
    {
        // La relecture effacerait l'erreur de l'opération qui précède.
        var (error, detail) = (Operation.Error, Operation.Detail);
        await ReadAsync();
        if (error is not null && Operation.Error is null)
        {
            Operation.Error = error;
            Operation.Detail = detail;
        }
    }

    public override void OnVisibleChanged(bool isVisible)
    {
        // Les groupes du preset ont pu changer dans un autre onglet.
        ApplyPresetCommand.NotifyCanExecuteChanged();
        if (isVisible)
        {
            RefreshDisks();
        }

        if (isVisible && !IsLoaded && CanUseServer)
        {
            _ = ReadAsync();
        }
    }

    public override void OnConnectionChanged()
    {
        if (!Connection.IsConnected)
        {
            _all = [];
            Hosts.Clear();
            IsLoaded = false;
            Panel = null;
            OnTargetsChanged();
        }

        (Panel as FogHostFormViewModel)?.RefreshLists();
        (Panel as FogHostTaskViewModel)?.RefreshLists();
        OnPropertyChanged(nameof(IsOffline));
        OnPropertyChanged(nameof(CountText));
        base.OnConnectionChanged();
    }

    protected override void RefreshCommands()
    {
        RefreshCommand.NotifyCanExecuteChanged();
        AddCommand.NotifyCanExecuteChanged();
        EditCommand.NotifyCanExecuteChanged();
        LaunchCommand.NotifyCanExecuteChanged();
        ImportCommand.NotifyCanExecuteChanged();
        ApplyPresetCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        ApproveCommand.NotifyCanExecuteChanged();
    }

    partial void OnSearchChanged(string value) => ApplyFilter();

    partial void OnSelectedHostChanged(FogHostRow? value) => RefreshCommands();

    private void OnTargetsChanged()
    {
        if (_checking)
        {
            return;
        }

        foreach (var property in new[] { nameof(TargetText), nameof(HasTargets), nameof(AllChecked), nameof(HasPending) })
        {
            OnPropertyChanged(property);
        }

        RefreshCommands();
    }

    private void ApplyFilter()
    {
        var text = Search.Trim();
        var wanted = text.Length == 0 ? _all : _all.Where(h => h.Matches(text)).ToList();
        Hosts.Clear();
        foreach (var host in wanted)
        {
            Hosts.Add(host);
        }

        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(AllChecked));
    }
}

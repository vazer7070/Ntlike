using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Deploy;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Réglage à trois états d'un serveur.</summary>
public enum FogServerSwitch
{
    /// <summary>Valeur du serveur, laissée telle quelle.</summary>
    Unchanged,
    Yes,
    No,
}

/// <summary>Entrée du menu PXE lue sur le serveur.</summary>
public sealed class FogMenuEntryRow(FogPxeMenuEntry entry)
{
    public FogPxeMenuEntry Entry { get; } = entry ?? throw new ArgumentNullException(nameof(entry));

    public int Id => Entry.Id ?? 0;

    public string Name => Entry.Name ?? string.Empty;

    public string Description => Entry.Description ?? string.Empty;

    public string Visibility => FogMenuViewModel.VisibilityLabel(Entry.RegMenu);

    public int? Order => Entry.Order;

    public bool IsDefault => Entry.Default == true;

    /// <summary>Entrée livrée avec FOG.</summary>
    public bool IsBuiltIn => Name.StartsWith("fog.", StringComparison.OrdinalIgnoreCase) && !Name.StartsWith("fog.reg.", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Entrée en cours de modification ; rien n'est envoyé avant « Enregistrer ».</summary>
public sealed partial class FogMenuEntryForm : ObservableObject
{
    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _description = string.Empty;

    [ObservableProperty]
    private int _visibility = FogPxeMenuVisibility.AllHosts;

    [ObservableProperty]
    private int? _order;

    [ObservableProperty]
    private bool _isDefault;

    [ObservableProperty]
    private string _script = string.Empty;

    [ObservableProperty]
    private string _arguments = string.Empty;

    public int? Id { get; init; }

    public string Title => Id is null ? "Nouvelle entrée" : "Entrée";
}

/// <summary>Section « Menu PXE » : réglages du menu écrits par la publication, et entrées du serveur.</summary>
public sealed partial class FogMenuViewModel : FogSectionViewModel
{
    private static readonly string[] ExitTypes =
        ["sanboot", "grub", "grub_first_hdd", "grub_first_cdrom", "grub_first_found_windows", "refind_efi", "exit"];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EditCommand), nameof(DeleteCommand))]
    private FogMenuEntryRow? _selectedEntry;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsListVisible))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private FogMenuEntryForm? _form;

    public FogMenuViewModel(FogContext context)
        : base(context)
    {
        const string placeholder = "Réglage du serveur";
        BiosExitType = new FogTextFieldViewModel(placeholder, () => Options.BiosExitType, v => Options.BiosExitType = v?.Trim(), FieldChanged, ExitTypes);
        EfiExitType = new FogTextFieldViewModel(placeholder, () => Options.EfiExitType, v => Options.EfiExitType = v?.Trim(), FieldChanged, ExitTypes);
        DefaultEntry = new FogTextFieldViewModel("Inchangée", () => Options.DefaultEntry, v => Options.DefaultEntry = v?.Trim(), FieldChanged);
    }

    public override IReadOnlyList<string> IssuePaths => ["menu"];

    private FogMenuOptions Options => Fog.Menu;

    public bool Enabled
    {
        get => Options.Enabled;
        set => Change(Options.Enabled, value, v => Options.Enabled = v, nameof(Enabled));
    }

    public int? TimeoutSeconds
    {
        get => Options.TimeoutSeconds;
        set => Change(Options.TimeoutSeconds, value, v => Options.TimeoutSeconds = v, nameof(TimeoutSeconds));
    }

    public int? HiddenTimeoutSeconds
    {
        get => Options.HiddenTimeoutSeconds;
        set => Change(Options.HiddenTimeoutSeconds, value, v => Options.HiddenTimeoutSeconds = v, nameof(HiddenTimeoutSeconds));
    }

    public IReadOnlyList<Choice<FogServerSwitch>> HiddenChoices { get; } =
    [
        new(FogServerSwitch.Unchanged, "Réglage du serveur"),
        new(FogServerSwitch.Yes, "Masqué, une touche l'affiche"),
        new(FogServerSwitch.No, "Affiché"),
    ];

    public FogServerSwitch Hidden
    {
        get => ToSwitch(Options.Hidden);
        set => Change(Options.Hidden, FromSwitch(value), v => Options.Hidden = v, nameof(Hidden));
    }

    public IReadOnlyList<Choice<FogServerSwitch>> MenuChoices { get; } =
    [
        new(FogServerSwitch.Unchanged, "Réglage du serveur"),
        new(FogServerSwitch.Yes, "Démarrage direct sur le disque"),
        new(FogServerSwitch.No, "Menu"),
    ];

    /// <summary>Poste sans tâche : menu, ou démarrage direct.</summary>
    public FogServerSwitch NoMenu
    {
        get => ToSwitch(Options.NoMenu);
        set => Change(Options.NoMenu, FromSwitch(value), v => Options.NoMenu = v, nameof(NoMenu));
    }

    public FogTextFieldViewModel BiosExitType { get; }

    public FogTextFieldViewModel EfiExitType { get; }

    public FogTextFieldViewModel DefaultEntry { get; }

    // ----- Entrées du serveur -----

    public ObservableCollection<FogMenuEntryRow> Entries { get; } = [];

    public IReadOnlyList<Choice<int>> Visibilities { get; } =
        Enumerable.Range(FogPxeMenuVisibility.NotRegistered, 8).Select(v => new Choice<int>(v, VisibilityLabel(v))).ToList();

    public bool IsListVisible => Form is null;

    internal static string VisibilityLabel(int? regMenu) => regMenu switch
    {
        FogPxeMenuVisibility.NotRegistered => "Postes non inscrits",
        FogPxeMenuVisibility.Registered => "Postes inscrits",
        FogPxeMenuVisibility.AllHosts => "Tous les postes",
        FogPxeMenuVisibility.Debug => "Dépannage",
        FogPxeMenuVisibility.Advanced => "Menu avancé",
        FogPxeMenuVisibility.AdvancedLoginRequired => "Menu avancé, avec compte",
        FogPxeMenuVisibility.PendingRegistered => "Postes à approuver",
        FogPxeMenuVisibility.DoNotList => "Personne",
        _ => "?",
    };

    private bool CanUseServer => Connection.IsConnected && Operation.IsIdle;

    [RelayCommand(CanExecute = nameof(CanUseServer))]
    private async Task RefreshAsync()
    {
        IReadOnlyList<FogPxeMenuEntry> entries = [];
        var client = Connection.Client;
        var done = await Operation.RunAsync("Lecture du menu", async (_, token) =>
            entries = await Connection.Require().ListAllAsync<FogPxeMenuEntry>(FogClasses.PxeMenu, null, token));
        if (!done || !ReferenceEquals(client, Connection.Client))
        {
            return;
        }

        var selected = SelectedEntry?.Id;
        Entries.Clear();
        foreach (var row in entries.Select(e => new FogMenuEntryRow(e)).OrderBy(e => e.Order ?? int.MaxValue).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
        {
            Entries.Add(row);
        }

        SelectedEntry = Entries.FirstOrDefault(e => e.Id == selected);
        DefaultEntry.Suggest(Entries.Select(e => e.Name));
    }

    [RelayCommand(CanExecute = nameof(CanUseServer))]
    private void Add() => Form = new FogMenuEntryForm { Script = FogIpxe.BootOrMenu };

    private bool CanEdit => CanUseServer && SelectedEntry is not null;

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void Edit()
    {
        if (SelectedEntry?.Entry is { } entry)
        {
            Form = new FogMenuEntryForm
            {
                Id = entry.Id,
                Name = entry.Name ?? string.Empty,
                Description = entry.Description ?? string.Empty,
                Visibility = entry.RegMenu ?? FogPxeMenuVisibility.AllHosts,
                Order = entry.Order,
                IsDefault = entry.Default == true,
                Script = entry.Params ?? string.Empty,
                Arguments = entry.Args ?? string.Empty,
            };
        }
    }

    [RelayCommand]
    private void CancelEdit() => Form = null;

    private bool CanSave => CanUseServer && Form is not null;

    /// <summary>Envoie l'entrée. Une nouvelle entrée par défaut retire ce titre à l'ancienne : FOG ne le fait pas.</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        if (Form is not { } form)
        {
            return;
        }

        var done = await Operation.RunAsync("Enregistrement", async (_, token) =>
        {
            var name = form.Name.Trim();
            if (name.Length == 0 || name.Any(char.IsWhiteSpace))
            {
                throw new ArgumentException("Le nom de l'entrée ne peut pas être vide ni contenir d'espace.");
            }

            var client = Connection.Require();
            var body = new JsonObject
            {
                ["name"] = name,
                ["description"] = form.Description.Trim(),
                ["regMenu"] = form.Visibility,
                ["order"] = form.Order,
                ["default"] = form.IsDefault,
                ["params"] = form.Script.ReplaceLineEndings("\n"),
                ["args"] = form.Arguments.Trim(),
            };
            if (form.IsDefault)
            {
                // FOG ignore une entrée par défaut rangée dans un sous-menu.
                body["parent"] = 0;
            }

            await client.SendAsync(form.Id is null ? HttpMethod.Post : HttpMethod.Put, FogClasses.PxeMenu, form.Id, body, cancellationToken: token);
            foreach (var other in form.IsDefault ? Entries.Where(e => e.IsDefault && e.Id != form.Id).ToList() : [])
            {
                await client.SendAsync(HttpMethod.Put, FogClasses.PxeMenu, other.Id, new JsonObject { ["default"] = false }, cancellationToken: token);
            }
        });
        if (done)
        {
            Form = null;
            await RefreshAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task DeleteAsync()
    {
        if (SelectedEntry is not { } entry || !Context.Dialogs.Confirm("Menu PXE", $"Supprimer l'entrée « {entry.Name} » du serveur ?", isDanger: true))
        {
            return;
        }

        if (await Operation.RunAsync("Suppression", (_, token) => Connection.Require().DeleteAsync(FogClasses.PxeMenu, entry.Id, token)))
        {
            await RefreshAsync();
        }
    }

    public override void OnVisibleChanged(bool isVisible)
    {
        if (isVisible && CanUseServer && Entries.Count == 0)
        {
            _ = RefreshAsync();
        }
    }

    public override void OnConnectionChanged()
    {
        if (!Connection.IsConnected)
        {
            Entries.Clear();
            Form = null;
            Operation.CancelCommand.Execute(null);
        }

        base.OnConnectionChanged();
    }

    public override void Reload()
    {
        BiosExitType.Reload();
        EfiExitType.Reload();
        DefaultEntry.Reload();
        base.Reload();
    }

    protected override void RefreshCommands()
    {
        RefreshCommand.NotifyCanExecuteChanged();
        AddCommand.NotifyCanExecuteChanged();
        EditCommand.NotifyCanExecuteChanged();
        SaveCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
    }

    private static FogServerSwitch ToSwitch(bool? value) => value switch { true => FogServerSwitch.Yes, false => FogServerSwitch.No, _ => FogServerSwitch.Unchanged };

    private static bool? FromSwitch(FogServerSwitch value) => value switch { FogServerSwitch.Yes => true, FogServerSwitch.No => false, _ => null };
}

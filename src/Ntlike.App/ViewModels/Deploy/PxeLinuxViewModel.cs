using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Deploy;
using Ntlike.App.ViewModels.Linux;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux.Deployment.Network;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Poste particulier d'une installation par le réseau ; écrit directement dans l'élément du preset.</summary>
public sealed class PxeMachineRow(LinuxNetworkMachine item, Action changed) : ObservableObject
{
    private readonly TypedTexts _typed = new();

    public LinuxNetworkMachine Item { get; } = item;

    public string Mac
    {
        get => _typed.Show(Item.Mac);
        set => Write(Item.Mac, _typed.Keep(value, (value ?? string.Empty).Trim()), v => Item.Mac = v, nameof(Mac));
    }

    public string? Name
    {
        get => _typed.Show(Item.Name);
        set => Write(Item.Name, _typed.Keep(value, PxeLinuxViewModel.Trimmed(value)), v => Item.Name = v, nameof(Name));
    }

    public string? Entry
    {
        get => Item.Entry;
        set => Write(Item.Entry, string.IsNullOrWhiteSpace(value) ? null : value, v => Item.Entry = v, nameof(Entry));
    }

    public string KernelParameters
    {
        get => _typed.Show(string.Join(' ', Item.KernelParameters));
        set => Write(string.Join(' ', Item.KernelParameters), _typed.Keep(value, string.Join(' ', PxeLinuxViewModel.Words(value))), v => LinuxText.Replace(Item.KernelParameters, PxeLinuxViewModel.Words(v)), nameof(KernelParameters));
    }

    private void Write<T>(T current, T value, Action<T> write, string property)
    {
        if (!EqualityComparer<T>.Default.Equals(current, value))
        {
            write(value);
            OnPropertyChanged(property);
            changed();
        }
    }
}

/// <summary>Installation d'une image Linux par le réseau (<c>deployment.pxe.linux</c>) : fichiers servis, script iPXE et postes.</summary>
public sealed partial class PxeLinuxViewModel : FogSectionViewModel
{
    public PxeLinuxViewModel(FogContext context)
        : base(context)
    {
        Entry = new FogTextFieldViewModel("Celle que l'image démarre", () => Options.Entry, v => Options.Entry = v, FieldChanged);
        Session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ProjectSession.LinuxImage))
            {
                RefreshEntries();
            }
        };
        RefreshEntries();
        LoadMachines();
    }

    private LinuxNetworkOptions Options => Session.Preset.Deployment.Pxe.Linux;

    /// <summary>La construction prépare les fichiers.</summary>
    public bool Enabled
    {
        get => Options.Enabled;
        set => Change(Options.Enabled, value, v => Options.Enabled = v, nameof(Enabled));
    }

    public IReadOnlyList<Choice<LinuxNetworkSource>> Sources { get; } = [new(LinuxNetworkSource.Http, "HTTP"), new(LinuxNetworkSource.Nfs, "NFS")];

    public LinuxNetworkSource Source
    {
        get => Options.Source;
        set => Change(Options.Source, value, v => Options.Source = v, nameof(Source), nameof(IsNfs), nameof(NfsPlaceholder));
    }

    public bool IsNfs => Source == LinuxNetworkSource.Nfs;

    public string? Url
    {
        get => Typed.Show(Options.Url);
        set => Change(Options.Url, Typed.Keep(value, Optional(value)), v => Options.Url = v, nameof(Url));
    }

    public string? NfsPath
    {
        get => Typed.Show(Options.NfsPath);
        set => Change(Options.NfsPath, Typed.Keep(value, Optional(value)), v => Options.NfsPath = v, nameof(NfsPath));
    }

    public new bool Publish
    {
        get => Options.Publish;
        set => Change(Options.Publish, value, v => Options.Publish = v, nameof(Publish), nameof(FolderPlaceholder));
    }

    public string? ServerFolder
    {
        get => Typed.Show(Options.ServerFolder);
        set => Change(Options.ServerFolder, Typed.Keep(value, Optional(value)), v => Options.ServerFolder = v, nameof(ServerFolder));
    }

    public string? Folder
    {
        get => Options.Folder;
        set => Change(Options.Folder, Verbatim(value), v => Options.Folder = v, nameof(Folder));
    }

    // Valeurs retenues sans saisie.
    public string UrlPlaceholder => Default(o => o.Url = null)?.Url ?? "http://serveur/ntlike/image";

    public string NfsPlaceholder => Default(o => (o.Source, o.NfsPath) = (LinuxNetworkSource.Nfs, null))?.Nfs ?? "serveur:/images/ntlike/image";

    public string ServerFolderPlaceholder => "Racine web de FOG";

    public string FolderPlaceholder => Default(o => o.Folder = null)?.Folder ?? "Aucun";

    /// <summary>Entrée du menu de l'image à démarrer.</summary>
    public FogTextFieldViewModel Entry { get; }

    public bool HasMenu
    {
        get => Options.MenuSeconds is not null;
        set => Change(HasMenu, value, v => Options.MenuSeconds = v ? 10 : null, nameof(HasMenu), nameof(MenuSeconds));
    }

    public int? MenuSeconds
    {
        get => Options.MenuSeconds;
        set => Change(Options.MenuSeconds, value, v => Options.MenuSeconds = v, nameof(MenuSeconds), nameof(HasMenu));
    }

    public string KernelParameters
    {
        get => Typed.Show(string.Join(' ', Options.KernelParameters));
        set => Change(string.Join(' ', Options.KernelParameters), Typed.Keep(value, string.Join(' ', Words(value))), v => LinuxText.Replace(Options.KernelParameters, Words(v)), nameof(KernelParameters));
    }

    public string RemoveKernelParameters
    {
        get => Typed.Show(string.Join(' ', Options.RemoveKernelParameters));
        set => Change(string.Join(' ', Options.RemoveKernelParameters), Typed.Keep(value, string.Join(' ', Words(value))), v => LinuxText.Replace(Options.RemoveKernelParameters, Words(v)), nameof(RemoveKernelParameters));
    }

    public string? BootFiles
    {
        get => Options.BootFiles;
        set => Change(Options.BootFiles, Verbatim(value), v => Options.BootFiles = v, nameof(BootFiles));
    }

    /// <summary>Seul l'installeur Debian a des fichiers de démarrage propres au réseau.</summary>
    public bool HasBootFiles => Options.BootFiles is not null || Session.LinuxImage is null or { Kind: LinuxImageKind.DebianInstaller };

    public bool FogHostName
    {
        get => Options.FogHostName;
        set => Change(Options.FogHostName, value, v => Options.FogHostName = v, nameof(FogHostName));
    }

    public ObservableCollection<PxeMachineRow> Machines { get; } = [];

    /// <summary>Problèmes des postes ; ceux des autres champs sont dans <see cref="FogSectionViewModel.Issues"/>.</summary>
    public ObservableCollection<ValidationIssue> MachineIssues { get; } = [];

    [RelayCommand]
    private void AddMachine()
    {
        var item = new LinuxNetworkMachine();
        Options.Machines.Add(item);
        Machines.Add(new PxeMachineRow(item, FieldChanged));
        Changed();
    }

    [RelayCommand]
    private void RemoveMachine(PxeMachineRow? row)
    {
        if (row is not null && Machines.Remove(row))
        {
            Options.Machines.Remove(row.Item);
            Changed();
        }
    }

    [RelayCommand]
    private void BrowseFolder()
    {
        if (Context.Dialogs.OpenFolder("Dossier des fichiers à servir", Folder) is { } path)
        {
            Folder = path;
        }
    }

    private bool CanSend => Operation.IsIdle;

    /// <summary>Prépare et envoie maintenant les fichiers d'une ISO, celle de la dernière construction ou une autre.</summary>
    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendAsync()
    {
        var preset = PresetSerializer.Load(PresetSerializer.Save(Session.Preset)).Preset;
        var layout = Context.Build.Layout;
        var request = new BuildRequest
        {
            SourcePath = Session.SourcePath ?? string.Empty,
            WorkspaceRoot = layout.Root,
            PresetDirectory = string.IsNullOrEmpty(Session.PresetPath) ? null : WinPath.GetDirectoryName(Session.PresetPath),
        };
        var plan = new PlanContext(preset, request, layout, Connection.Secrets, Context.Tools, Context.Inputs);
        if (LinuxNetworkModule.CreateSteps(plan, null) is not { Count: > 0 } steps)
        {
            Operation.Fail("Installation par le réseau", new FogError("Indiquez le serveur, ou l'adresse web.", null));
            return;
        }

        if (!Context.Files.FileExists(((LinuxNetworkAction)steps[0].Actions[0]).Iso))
        {
            if (Context.Dialogs.OpenFile("Image à installer", "Images ISO (*.iso)|*.iso|Tous les fichiers (*.*)|*.*") is not { } iso)
            {
                return;
            }

            steps = LinuxNetworkModule.CreateSteps(plan, iso);
        }

        FogHostedContext? hosted = null;
        var done = await Operation.RunAsync("Fichiers d'installation", async (progress, token) =>
        {
            hosted = new FogHostedContext(Context.Processes, Context.Files, Context.Tools, Context.Services, progress);
            await Task.Run(
                async () =>
                {
                    foreach (var action in steps.SelectMany(s => s.Actions).Cast<LinuxNetworkAction>())
                    {
                        await action.RunAsync(hosted, token).ConfigureAwait(false);
                    }
                },
                token);
        });
        if (!done || hosted is null)
        {
            return;
        }

        Operation.Result = hosted.LastLine;
        Context.Log.Success("Installation par le réseau : " + hosted.LastLine);
        var warnings = hosted.Warnings;
        if (warnings.Count > 0)
        {
            Operation.Fail("Installation par le réseau", new FogError(warnings[0], warnings.Count > 1 ? string.Join(Environment.NewLine, warnings.Skip(1)) : null));
        }
    }

    public override void Reload()
    {
        LoadMachines();
        Entry.Reload();
        RefreshEntries();
        Operation.Clear();
        base.Reload();
    }

    /// <summary>Relit les valeurs que d'autres pages déterminent.</summary>
    public void RefreshPlaceholders()
    {
        OnPropertyChanged(nameof(UrlPlaceholder));
        OnPropertyChanged(nameof(NfsPlaceholder));
        OnPropertyChanged(nameof(FolderPlaceholder));
    }

    /// <summary>Répartit les problèmes de <c>deployment.pxe.linux</c>.</summary>
    internal void Show(IEnumerable<ValidationIssue> issues)
    {
        var groups = issues.ToLookup(i => i.Path?.Contains(".machines", StringComparison.Ordinal) == true);
        ShowIssues(groups[false]);
        if (!MachineIssues.SequenceEqual(groups[true]))
        {
            MachineIssues.Clear();
            foreach (var issue in groups[true])
            {
                MachineIssues.Add(issue);
            }
        }
    }

    protected override void RefreshCommands() => SendCommand.NotifyCanExecuteChanged();

    internal static string? Trimmed(string? text) => Optional(text);

    /// <summary>Paramètres du noyau : une virgule ou un point-virgule fait partie de la valeur.</summary>
    internal static List<string> Words(string? text) => [.. (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)];

    private void LoadMachines()
    {
        Machines.Clear();
        foreach (var machine in Options.Machines)
        {
            Machines.Add(new PxeMachineRow(machine, FieldChanged));
        }
    }

    private void RefreshEntries()
    {
        Entry.Suggest(Session.LinuxImage is { } image ? LinuxBootMenus.Read(image).Where(e => e.StartsImage).Select(e => e.Title) : []);
        OnPropertyChanged(nameof(HasBootFiles));
    }

    private LinuxNetworkSettings? Default(Action<LinuxNetworkOptions> reset)
    {
        var preset = PresetSerializer.Load(PresetSerializer.Save(Session.Preset)).Preset;
        reset(preset.Deployment.Pxe.Linux);
        return LinuxNetworkSettings.FromPreset(preset, WinPath.Combine(Context.Build.Layout.OutputDirectory, "PXE"), p => p);
    }
}

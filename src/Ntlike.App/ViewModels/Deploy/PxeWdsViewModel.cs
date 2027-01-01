using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Deploy;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Deployment.Pxe;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>iPXE servi par WDS (<c>deployment.pxe.wds</c>) : programmes, menu et fichiers publiés par IIS.</summary>
public sealed partial class PxeWdsViewModel(FogContext context) : FogSectionViewModel(context)
{
    private PxeWdsOptions Options => Session.Preset.Deployment.Pxe.Wds;

    /// <summary>WDS fait partie des serveurs choisis.</summary>
    public bool IsChosen => Session.Preset.Deployment.Pxe.DhcpServers.HasFlag(DhcpServerKinds.Wds);

    public string? BootFiles
    {
        get => Options.BootFiles;
        set => Change(Options.BootFiles, Verbatim(value), v => Options.BootFiles = v, nameof(BootFiles));
    }

    /// <summary>Origine retenue sans saisie.</summary>
    public string BootFilesPlaceholder => Fog.Enabled ? "Ceux du serveur FOG" : "Ceux que FOG publie sur GitHub";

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

    public bool WindowsEntry
    {
        get => Options.WindowsEntry;
        set => Change(Options.WindowsEntry, value, v => Options.WindowsEntry = v, nameof(WindowsEntry));
    }

    public bool DiskEntry
    {
        get => Options.DiskEntry;
        set => Change(Options.DiskEntry, value, v => Options.DiskEntry = v, nameof(DiskEntry));
    }

    public IReadOnlyList<Choice<PxeWdsEntry>> Entries { get; } =
        [new(PxeWdsEntry.Script, "Script iPXE"), new(PxeWdsEntry.Windows, "Windows (WDS)"), new(PxeWdsEntry.Disk, "Disque local")];

    public PxeWdsEntry DefaultEntry
    {
        get => Options.DefaultEntry;
        set => Change(Options.DefaultEntry, value, v => Options.DefaultEntry = v, nameof(DefaultEntry));
    }

    public bool Iis
    {
        get => Options.Iis;
        set => Change(Options.Iis, value, v => Options.Iis = v, nameof(Iis));
    }

    public string? WebFolder
    {
        get => Options.WebFolder;
        set => Change(Options.WebFolder, Verbatim(value), v => Options.WebFolder = v, nameof(WebFolder));
    }

    /// <summary>Dossier publié sans saisie.</summary>
    public string WebFolderPlaceholder
    {
        get
        {
            var preset = Copy();
            preset.Deployment.Pxe.Wds.WebFolder = null;
            return PxeSettings.FromPreset(preset)?.Wds?.WebFolder ?? "web";
        }
    }

    [RelayCommand]
    private void BrowseBootFiles()
    {
        if (Context.Dialogs.OpenFolder("Dossier des programmes iPXE", BootFiles) is { } path)
        {
            BootFiles = path;
        }
    }

    [RelayCommand]
    private void BrowseArchive()
    {
        if (Context.Dialogs.OpenFile("Archive des programmes iPXE", "Archives (*.zip;*.tar.gz;*.tgz)|*.zip;*.tar.gz;*.tgz|Tous les fichiers (*.*)|*.*") is { } path)
        {
            BootFiles = path;
        }
    }

    /// <summary>Relit les valeurs que d'autres champs déterminent.</summary>
    internal void RefreshFromPage()
    {
        OnPropertyChanged(nameof(IsChosen));
        OnPropertyChanged(nameof(BootFilesPlaceholder));
        OnPropertyChanged(nameof(WebFolderPlaceholder));
    }

    /// <summary>Réunion des programmes iPXE dans un dossier ; vide si WDS n'est pas choisi.</summary>
    internal IReadOnlyList<PlanStep> ProgramSteps(PxeSettings settings, string folder) =>
        IsChosen ? PxePlanner.ProgramSteps(CreatePlan(Copy()), settings, null, folder) : [];

    /// <summary>Lance ces étapes et rend leurs avertissements.</summary>
    internal async Task<IReadOnlyList<string>> RunAsync(IReadOnlyList<PlanStep> steps, IProgress<FogProgress> progress, CancellationToken cancellationToken)
    {
        var hosted = new FogHostedContext(Context.Processes, Context.Files, Context.Tools, Context.Services, progress);
        foreach (var action in steps.SelectMany(s => s.Actions).OfType<HostedAction>())
        {
            await action.RunAsync(hosted, cancellationToken).ConfigureAwait(false);
        }

        return hosted.Warnings;
    }
}

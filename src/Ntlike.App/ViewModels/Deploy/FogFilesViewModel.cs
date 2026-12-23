using CommunityToolkit.Mvvm.Input;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Linux.Deployment.Network;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Section « Fichiers » : ce que la construction écrit dans le dossier de sortie.</summary>
public sealed partial class FogFilesViewModel(FogContext context) : FogSectionViewModel(context)
{
    public override IReadOnlyList<string> IssuePaths => ["generate", "ipxe"];

    public bool GenerateCaptureKit
    {
        get => Fog.GenerateCaptureKit;
        set => Change(Fog.GenerateCaptureKit, value, v => Fog.GenerateCaptureKit = v, nameof(GenerateCaptureKit));
    }

    public bool GenerateSnapins
    {
        get => Fog.GenerateSnapins;
        set => Change(Fog.GenerateSnapins, value, v => Fog.GenerateSnapins = v, nameof(GenerateSnapins));
    }

    public bool GenerateIpxeMenu
    {
        get => Fog.GenerateIpxeMenu;
        set => Change(Fog.GenerateIpxeMenu, value, v => Fog.GenerateIpxeMenu = v, nameof(GenerateIpxeMenu));
    }

    public string EntryName
    {
        get => IsAutomatic(o => o.IpxeMenuEntryName) ? string.Empty : Typed.Show(Fog.IpxeMenuEntryName);
        set => Change(Fog.IpxeMenuEntryName, Typed.Keep(value, (value ?? string.Empty).Trim()), v => Fog.IpxeMenuEntryName = v, nameof(EntryName));
    }

    public string EntryDescription
    {
        get => IsAutomatic(o => o.IpxeMenuDescription) ? string.Empty : Fog.IpxeMenuDescription;
        set => Change(Fog.IpxeMenuDescription, value ?? string.Empty, v => Fog.IpxeMenuDescription = v, nameof(EntryDescription));
    }

    /// <summary>Image Linux : nom et texte tirés de celui du preset.</summary>
    public string EntryNamePlaceholder => IsLinux ? LinuxNetworkSettings.FogEntry(Session.Preset).Name : string.Empty;

    public string EntryDescriptionPlaceholder => IsLinux ? LinuxNetworkSettings.FogEntry(Session.Preset).Description : string.Empty;

    public string? FilesBaseUrl
    {
        get => Typed.Show(Fog.IpxeFilesBaseUrl);
        set => Change(Fog.IpxeFilesBaseUrl, Typed.Keep(value, Optional(value)), v => Fog.IpxeFilesBaseUrl = v, nameof(FilesBaseUrl));
    }

    public string BaseUrlPlaceholder => FogIpxe.DefaultFilesBaseUrl;

    /// <summary>Dossier des fichiers FOG de la dernière construction.</summary>
    public string Folder => Core.Utilities.WinPath.Combine(Context.Build.Layout.OutputDirectory, "FOG");

    public override void OnVisibleChanged(bool isVisible)
    {
        // Le nom du preset a pu changer.
        OnPropertyChanged(nameof(EntryNamePlaceholder));
        OnPropertyChanged(nameof(EntryDescriptionPlaceholder));
    }

    /// <summary>La valeur de départ annonce WinPE : une image Linux prend le nom du preset.</summary>
    private bool IsAutomatic(Func<FogOptions, string> read) => IsLinux && read(Fog) == read(new FogOptions());

    [RelayCommand]
    private async Task OpenFolderAsync() => await Operation.RunAsync("Dossier FOG", (_, _) =>
    {
        if (!Context.Files.DirectoryExists(Folder))
        {
            throw new InvalidOperationException("Dossier absent : il est créé par la construction.");
        }

        Context.Shell.OpenFolder(Folder);
        return Task.CompletedTask;
    });
}

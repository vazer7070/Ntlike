using CommunityToolkit.Mvvm.Input;
using Ntlike.Core.Deployment.Fog;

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
        get => Typed.Show(Fog.IpxeMenuEntryName);
        set => Change(Fog.IpxeMenuEntryName, Typed.Keep(value, (value ?? string.Empty).Trim()), v => Fog.IpxeMenuEntryName = v, nameof(EntryName));
    }

    public string EntryDescription
    {
        get => Fog.IpxeMenuDescription;
        set => Change(Fog.IpxeMenuDescription, value ?? string.Empty, v => Fog.IpxeMenuDescription = v, nameof(EntryDescription));
    }

    public string? FilesBaseUrl
    {
        get => Typed.Show(Fog.IpxeFilesBaseUrl);
        set => Change(Fog.IpxeFilesBaseUrl, Typed.Keep(value, Optional(value)), v => Fog.IpxeFilesBaseUrl = v, nameof(FilesBaseUrl));
    }

    public string BaseUrlPlaceholder => FogIpxe.DefaultFilesBaseUrl;

    /// <summary>Dossier des fichiers FOG de la dernière construction.</summary>
    public string Folder => Core.Utilities.WinPath.Combine(Context.Build.Layout.OutputDirectory, "FOG");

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

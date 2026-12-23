using Ntlike.Core.Deployment;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Deployment.Pxe;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Deployment.Network;

/// <summary>Adresses et dossiers d'une installation par le réseau, déduits du preset.</summary>
/// <param name="Name">Nom du dossier servi, sans espace ni accent.</param>
/// <param name="Options">Choix de <c>deployment.pxe.linux</c>.</param>
public sealed record LinuxNetworkSettings(string Name, LinuxNetworkOptions Options)
{
    /// <summary>Adresse servie, sans barre finale.</summary>
    public required string Url { get; init; }

    /// <summary>Partage <c>serveur:/dossier</c>, avec NFS.</summary>
    public string? Nfs { get; init; }

    /// <summary>Accès SSH au serveur qui reçoit les fichiers ; null = écrits dans <see cref="Folder"/>.</summary>
    public FogSshSettings? Ssh { get; init; }

    /// <summary>Dossier servi par le web sur le serveur ; null = sous sa racine web.</summary>
    public string? ServerFolder { get; init; }

    /// <summary>Dossier de l'ordinateur ou partage ; null quand tout part par SSH.</summary>
    public string? Folder { get; init; }

    /// <summary>Miroir et proxy du preset.</summary>
    public LinuxNetworkMirror? Mirror { get; init; }

    /// <summary>Dossier exporté par NFS, sur le serveur.</summary>
    public string? NfsFolder => Nfs?[(Nfs.IndexOf(":/", StringComparison.Ordinal) + 1)..];

    /// <summary>Script iPXE de l'image.</summary>
    public string ScriptUrl => $"{Url}/{LinuxNetworkScript.FileName}";

    /// <summary>Vrai si le preset prépare une installation par le réseau : demandée telle quelle, ou par une entrée du menu de FOG.</summary>
    public static bool IsRequested(Preset preset) =>
        preset is { System: PresetSystem.Linux, Deployment: { } deployment } && (deployment.Pxe.Linux.Enabled || deployment.Fog is { Enabled: true, GenerateIpxeMenu: true });

    /// <summary>Réglages du preset ; null si aucun serveur n'est connu.</summary>
    /// <param name="preset">Preset.</param>
    /// <param name="folder">Dossier de sortie des fichiers PXE.</param>
    /// <param name="expand">Remplace les jetons d'un chemin de l'ordinateur.</param>
    public static LinuxNetworkSettings? FromPreset(Preset preset, string folder, Func<string, string> expand)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(expand);
        var (pxe, fog) = (preset.Deployment.Pxe, preset.Deployment.Fog);
        var options = pxe.Linux;
        var name = FogImageDefinition.SuggestPath(preset.Name);
        var server = PxeSettings.ServerOf(pxe, fog);
        var url = Clean(options.Url)?.TrimEnd('/') ?? (server is null ? null : $"http://{server}/ntlike/{name}");
        if (url is null)
        {
            return null;
        }

        var ssh = options.Publish && fog.Ssh.Enabled ? FogSshSettings.FromPreset(fog) : null;
        var host = server ?? (Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : null);
        return new LinuxNetworkSettings(name, options)
        {
            Url = url,
            Nfs = options.Source != LinuxNetworkSource.Nfs ? null : Clean(options.NfsPath)?.TrimEnd('/') ?? $"{host}:/images/ntlike/{name}",
            Ssh = ssh,
            ServerFolder = Clean(options.ServerFolder)?.TrimEnd('/'),
            Mirror = new LinuxNetworkMirror(LinuxAnswers.MirrorOf(preset.Linux), LinuxAnswers.ProxyOf(preset.Linux)),
            Folder = Clean(options.Folder) is { } chosen ? expand(chosen) : ssh is null ? WinPath.Combine(folder, name) : null,
        };
    }

    /// <summary>Nom de l'entrée du menu de FOG : celui du preset, sauf le nom par défaut, qui annonce WinPE.</summary>
    public static (string Name, string Description) FogEntry(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var fog = preset.Deployment.Fog;
        var standard = new FogOptions();
        return (
            Clean(fog.IpxeMenuEntryName) is { } name && name != standard.IpxeMenuEntryName ? name : "ntlike." + FogImageDefinition.SuggestPath(preset.Name).ToLowerInvariant(),
            Clean(fog.IpxeMenuDescription) is { } text && text != standard.IpxeMenuDescription ? text : preset.Name);
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}

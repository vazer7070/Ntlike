using System.Globalization;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Deployment.Fog.Capture;

/// <summary>
/// Fait l'image FOG d'un disque virtuel Windows, sans machine ni FOS : le système Linux qui construit travaille sur une copie du disque,
/// dont il réduit les volumes NTFS (<c>ntlike fog capture --no-send</c>).
/// </summary>
/// <param name="Disk">Disque virtuel (.vhdx ou .vhd), qui n'est pas modifié.</param>
/// <param name="Folder">Dossier de l'image sur l'ordinateur.</param>
/// <param name="Level">Niveau de compression zstd.</param>
public sealed record SaveFogWindowsImageAction(string Disk, string Folder, int Level) : HostedAction
{
    /// <summary>Programmes nécessaires sur le système Linux.</summary>
    public static IReadOnlyList<string> Tools { get; } = ["qemu-img", "sfdisk", "sgdisk", "jq", "ntfsresize", "partclone.ntfs", "zstd"];

    public override string Summary => "Image FOG de " + WinPath.GetFileName(Disk);

    public override IReadOnlyList<string> Details => [Folder];

    public override string Command => "fog capture";

    public override string CommandOptions => "--no-send";

    public override IEnumerable<string?> Definition => [.. base.Definition, Disk, Level.ToString(CultureInfo.InvariantCulture)];

    public override Task CheckAsync(IHostedActionContext context, CancellationToken cancellationToken) => new OpenLinuxSessionAction { Tools = Tools }.CheckAsync(context, cancellationToken);

    public override async Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!File.Exists(LocalPathFileSystem.PathForThisComputer(Disk)))
        {
            throw new FileNotFoundException($"Disque virtuel absent : {Disk}. La construction le refait.");
        }

        var sessions = OpenLinuxSessionAction.Sessions(context);
        await sessions.OpenAsync(context.Warn, cancellationToken).ConfigureAwait(false);
        try
        {
            await new LinuxScriptAction(Script()).RunAsync(context, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await sessions.CloseAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Copie brute du disque, puis image.</summary>
    internal LinuxScript Script()
    {
        // qemu-img ne reconnaît pas un .vhd de taille fixe : sa marque est à la fin du fichier.
        var format = WinPath.GetExtension(Disk).Equals(".vhd", StringComparison.OrdinalIgnoreCase) ? "vpc" : "vhdx";
        return new LinuxScript
        {
            Name = "fog-windows",
            Place = LinuxPlace.Host,
            Body = $"raw=$NTL_SESSION/fog-windows.raw\nqemu-img convert -f {format} -O raw -- \"$DISK\" \"$raw\"\nntl_fog_image \"$raw\" \"$OUTPUT\" {Level.ToString(CultureInfo.InvariantCulture)}\nrm -f -- \"$raw\"",
            HostPaths = new Dictionary<string, string> { ["DISK"] = Disk, ["OUTPUT"] = Folder },
        };
    }
}

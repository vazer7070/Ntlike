using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Conversion;

/// <summary>Résultat proposé pour une image Linux.</summary>
/// <param name="Extension">Extension du fichier, point compris ; vide pour un dossier.</param>
/// <param name="Label">Nom affiché.</param>
public sealed record LinuxConversionFormat(string Extension, string Label);

/// <summary>
/// Conversion d'une image Linux sans la modifier : un preset neuf qui ne demande qu'un résultat, construit comme les autres par le système Linux
/// (<see cref="PlanBuilder"/>).
/// </summary>
public static class LinuxConversion
{
    private static readonly LinuxConversionFormat[] Disks =
        [new(".qcow2", "QEMU (.qcow2)"), new(".vhdx", "Hyper-V (.vhdx)"), new(".vmdk", "VMware (.vmdk)"), new(".vdi", "VirtualBox (.vdi)"), new(".raw", "Brut (.raw)"), new(".vhd", "Azure (.vhd)")];

    private static readonly LinuxConversionFormat[] Archives =
        [new(".tar.gz", "Archive (.tar.gz)"), new(".tar.xz", "Archive (.tar.xz)"), new(".tar.zst", "Archive (.tar.zst)"), new(".tar", "Archive (.tar)"), new(".squashfs", "SquashFS (.squashfs)"), new(".wsl", "WSL (.wsl)")];

    /// <summary>Résultats possibles pour cette image. Celle qui ne contient qu'un programme d'installation n'a pas de système à mettre sur un disque.</summary>
    public static IReadOnlyList<LinuxConversionFormat> Formats(LinuxImageInfo image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return
        [
            .. image.HasRoot ? [.. Disks, .. Archives] : Array.Empty<LinuxConversionFormat>(),
            .. IsMedia(image) ? [new(".zip", "Contenu de l'ISO (.zip)")] : Array.Empty<LinuxConversionFormat>(),
        ];
    }

    /// <summary>Preset de la conversion, ou null si l'extension ne désigne aucun résultat.</summary>
    /// <param name="image">Image lue.</param>
    /// <param name="destination">Fichier du résultat ; son extension choisit le format.</param>
    /// <param name="variants">Systèmes gardés ; vide = tous.</param>
    public static Preset? CreatePreset(LinuxImageInfo image, string destination, IReadOnlyCollection<string>? variants = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        var name = WinPath.GetFileName(destination ?? string.Empty);
        var preset = new Preset { Name = "Conversion", System = PresetSystem.Linux };
        preset.Linux.Image.Variants.AddRange(variants ?? []);
        preset.Build.Report = false;
        preset.Build.ImageIdentity = false;
        var output = preset.Linux.Output;
        output.Generalize = false;
        output.Iso.Enabled = false;
        if (image.HasRoot && Find(name, (".qcow2", LinuxDiskFormat.Qcow2), (".vhdx", LinuxDiskFormat.Vhdx), (".vmdk", LinuxDiskFormat.Vmdk), (".vdi", LinuxDiskFormat.Vdi), (".raw", LinuxDiskFormat.Raw), (".img", LinuxDiskFormat.Raw), (".vhd", LinuxDiskFormat.VhdFixed)) is { } disk)
        {
            (output.Disk.Enabled, output.Disk.Format, output.Disk.Path) = (true, disk, destination);
            return preset;
        }

        if (image.HasRoot && Find(name, (".tar.gz", LinuxArchiveFormat.TarGz), (".tgz", LinuxArchiveFormat.TarGz), (".tar.xz", LinuxArchiveFormat.TarXz), (".txz", LinuxArchiveFormat.TarXz), (".tar.zst", LinuxArchiveFormat.TarZst), (".tar", LinuxArchiveFormat.Tar), (".squashfs", LinuxArchiveFormat.SquashFs), (".sfs", LinuxArchiveFormat.SquashFs), (".wsl", LinuxArchiveFormat.Wsl)) is { } archive)
        {
            (output.Archive.Enabled, output.Archive.Format, output.Archive.Path) = (true, archive, destination);
            return preset;
        }

        if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && IsMedia(image))
        {
            (output.Content.Enabled, output.Content.Format, output.Content.Path) = (true, LinuxContentFormat.Zip, destination);
            return preset;
        }

        return null;
    }

    /// <summary>Fichiers que la conversion écrira : un par système quand l'image en contient plusieurs, chacun avec le nom de son système.</summary>
    public static IReadOnlyList<string> OutputsOf(Preset preset, BuildRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return BuildOutputs.Of(new PlanContext(preset, request, new WorkspaceLayout(request.WorkspaceRoot), SecretResolver.Basic)).Select(o => o.Path).ToList();
    }

    private static bool IsMedia(LinuxImageInfo image) => image.Kind is not (LinuxImageKind.Disk or LinuxImageKind.RootFileSystem);

    private static T? Find<T>(string name, params (string Extension, T Format)[] known)
        where T : struct => known.Where(k => name.Length > k.Extension.Length && name.EndsWith(k.Extension, StringComparison.OrdinalIgnoreCase)).Select(k => (T?)k.Format).FirstOrDefault();
}

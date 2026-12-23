using System.Globalization;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Images.Disks;
using Spectre.Console;

namespace Ntlike.Cli.Reports;

/// <summary>Variante d'une image Linux, en JSON.</summary>
internal sealed record LinuxVariantJson(int Index, string Id, string? Name, string? Description, long? SizeBytes, bool IsDefault, IReadOnlyList<string> Layers, IReadOnlyList<string> Languages);

/// <summary>Couche ou partition d'une image Linux, en JSON.</summary>
internal sealed record LinuxLayerJson(string Name, string? Path, LinuxLayerFormat Format, long Offset, long SizeBytes);

/// <summary>Disque d'une image Linux, en JSON.</summary>
internal sealed record LinuxDiskJson(DiskFormat Format, long SizeBytes, int Partitions);

/// <summary>Image Linux en JSON.</summary>
internal sealed record LinuxImageJson
{
    public required string Source { get; init; }

    /// <summary>Toujours <c>linux</c> : absent d'une source Windows.</summary>
    public string System { get; init; } = "linux";

    public required LinuxImageKind Kind { get; init; }

    public required LinuxFamily Family { get; init; }

    public string? Distribution { get; init; }

    public string? Name { get; init; }

    public string? Version { get; init; }

    public string? Codename { get; init; }

    public string? Edition { get; init; }

    public string? Architecture { get; init; }

    public string? Date { get; init; }

    public required LinuxInstaller Installer { get; init; }

    public string? IsoLabel { get; init; }

    public LinuxDiskJson? Disk { get; init; }

    public required IReadOnlyList<LinuxVariantJson> Variants { get; init; }

    public required IReadOnlyList<LinuxLayerJson> Layers { get; init; }

    public required IReadOnlyList<string> LiveLayers { get; init; }

    /// <param name="source">Chemin de l'image.</param>
    /// <param name="image">Image lue.</param>
    /// <param name="variants">Variantes à décrire ; null = toutes.</param>
    public static LinuxImageJson Of(string source, LinuxImageInfo image, IReadOnlyList<LinuxVariant>? variants = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        return new LinuxImageJson
        {
            Source = source,
            Kind = image.Kind,
            Family = image.Family,
            Distribution = image.Distribution,
            Name = image.Name,
            Version = image.Version,
            Codename = image.Codename,
            Edition = image.Edition,
            Architecture = image.Architecture,
            Date = image.Date,
            Installer = image.Installer,
            IsoLabel = image.Label,
            Disk = image.Disk is { } disk ? new LinuxDiskJson(disk.Format, disk.Size, disk.Partitions.Count) : null,
            Variants = (variants ?? image.Variants)
                .Select(v => new LinuxVariantJson(LinuxImageReport.IndexOf(image, v), v.Id, v.Name, v.Description, v.Size, v.IsDefault, v.Layers, v.Languages.Keys.ToList())).ToList(),
            Layers = image.Layers.Select(l => new LinuxLayerJson(l.Name, l.Path, l.Format, l.Offset, l.Size)).ToList(),
            LiveLayers = image.LiveLayers,
        };
    }
}

/// <summary>Description d'une image Linux.</summary>
internal static class LinuxImageReport
{
    public static void WriteProperties(IAnsiConsole console, string source, LinuxImageInfo image)
    {
        ArgumentNullException.ThrowIfNull(console);
        ArgumentNullException.ThrowIfNull(image);
        var table = ConsoleOutput.CreatePropertyTable();
        table.AddTextRow("Source", source);
        table.AddTextRow("Nature", image.Disk is { } disk ? $"disque {disk.Format.ToString().ToLowerInvariant()}" : KindLabel(image));
        Add("Système", image.Name);
        Add("Nom de code", image.Codename);
        Add("Architecture", image.Architecture);
        Add("Installeur", image.Installer == LinuxInstaller.None ? null : InstallerLabel(image.Installer));
        Add("Date", image.Date is { Length: 8 } date ? $"{date[6..]}/{date[4..6]}/{date[..4]}" : image.Date);
        Add("Étiquette", image.Label);
        Add("Disque", image.Disk is { } size ? $"{SizeText.Format(size.Size)}, partitions : {size.Partitions.Count}" : null);
        console.WriteFull(table);

        void Add(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                table.AddTextRow(label, value);
            }
        }
    }

    public static void WriteVariants(IAnsiConsole console, LinuxImageInfo image, IReadOnlyList<LinuxVariant> variants)
    {
        ArgumentNullException.ThrowIfNull(variants);
        if (variants.Count == 0)
        {
            return;
        }

        var table = ConsoleOutput.CreateTable("Index", "Nom", "Identifiant", "Langues", "Taille");
        foreach (var variant in variants)
        {
            table.AddTextRow(
                IndexOf(image, variant).ToString(CultureInfo.InvariantCulture),
                variant.IsDefault && image.Variants.Count > 1 ? $"{variant.Name ?? variant.Id} (par défaut)" : variant.Name ?? variant.Id,
                variant.Id,
                string.Join(", ", variant.Languages.Keys),
                SizeText.Format(variant.Size ?? 0));
        }

        console.WriteFull(table);
    }

    public static void WriteLayers(IAnsiConsole console, LinuxImageInfo image, IEnumerable<LinuxLayer> layers)
    {
        ArgumentNullException.ThrowIfNull(image);
        var table = ConsoleOutput.CreateTable(image.Disk is null ? "Couche" : "Partition", "Fichier", "Format", "Taille");
        foreach (var layer in layers)
        {
            table.AddTextRow(layer.Name, layer.Path, layer.Format.ToString().ToLowerInvariant(), SizeText.Format(layer.Size));
        }

        console.WriteFull(table);
    }

    /// <summary>Numéro de la variante, accepté par <c>--index</c>.</summary>
    public static int IndexOf(LinuxImageInfo image, LinuxVariant variant)
    {
        ArgumentNullException.ThrowIfNull(image);
        return image.Variants.Select((v, i) => (v, i)).First(p => p.v == variant).i + 1;
    }

    private static string KindLabel(LinuxImageInfo image) => image.Kind switch
    {
        LinuxImageKind.Casper => "live Ubuntu (casper)",
        LinuxImageKind.DebianLive => "live Debian",
        LinuxImageKind.LiveOs => "live Fedora",
        LinuxImageKind.Archiso => "live Arch",
        LinuxImageKind.DebianInstaller or LinuxImageKind.Anaconda or LinuxImageKind.SuseInstaller => "installeur",
        _ => image.Edition == "wsl" ? "distribution WSL" : "système racine",
    };

    private static string InstallerLabel(LinuxInstaller installer) => installer switch
    {
        LinuxInstaller.DesktopProvision => "Ubuntu Desktop (autoinstall)",
        LinuxInstaller.Subiquity => "Subiquity (autoinstall)",
        LinuxInstaller.Ubiquity => "Ubiquity (preseed)",
        LinuxInstaller.DebianInstaller => "Installeur Debian (preseed)",
        LinuxInstaller.Anaconda => "Anaconda (kickstart)",
        LinuxInstaller.Yast => "YaST (AutoYaST)",
        LinuxInstaller.Archinstall => "archinstall",
        _ => installer.ToString(),
    };
}

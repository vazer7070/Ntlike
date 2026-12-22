using System.Globalization;
using Ntlike.Core.Imaging;
using Spectre.Console;

namespace Ntlike.Cli.Reports;

/// <summary>Édition d'une source ou image d'un fichier WIM, en JSON.</summary>
internal sealed record EditionJson
{
    public required int Index { get; init; }

    public required string Name { get; init; }

    public string? Description { get; init; }

    public ImageArchitecture? Architecture { get; init; }

    /// <summary>Version (ex. <c>10.0.26100</c>).</summary>
    public string? Version { get; init; }

    public int? Build { get; init; }

    /// <summary>Révision (UBR, ex. 4946).</summary>
    public int? Revision { get; init; }

    /// <summary>Identifiant d'édition (<c>Professional</c>, <c>Enterprise</c>…).</summary>
    public string? EditionId { get; init; }

    public string? InstallationType { get; init; }

    public IReadOnlyList<string>? Languages { get; init; }

    public string? DefaultLanguage { get; init; }

    public long? SizeBytes { get; init; }

    public DateTime? Created { get; init; }

    public DateTime? Modified { get; init; }

    public static EditionJson Of(WimImageInfo image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return new EditionJson
        {
            Index = image.Index,
            Name = image.Name,
            Description = string.IsNullOrWhiteSpace(image.Description) ? null : image.Description,
            Architecture = image.Architecture == ImageArchitecture.Unknown ? null : image.Architecture,
            Version = image.Version,
            Build = image.Build,
            Revision = image.ServicePackBuild,
            EditionId = image.EditionId,
            InstallationType = image.InstallationType,
            Languages = image.Languages.Count == 0 ? null : image.Languages,
            DefaultLanguage = image.DefaultLanguage,
            SizeBytes = image.SizeBytes > 0 ? image.SizeBytes : null,
            Created = image.Created,
            Modified = image.Modified,
        };
    }
}

/// <summary>Tableau des éditions d'une source.</summary>
internal static class EditionReport
{
    public static void Write(IAnsiConsole console, IReadOnlyList<WimImageInfo> images)
    {
        ArgumentNullException.ThrowIfNull(console);
        ArgumentNullException.ThrowIfNull(images);
        var detailed = images.Any(i => i.HasDetails);
        var table = detailed
            ? ConsoleOutput.CreateTable("Index", "Nom", "Édition", "Architecture", "Version", "Langues", "Taille")
            : ConsoleOutput.CreateTable("Index", "Nom", "Description", "Taille");
        foreach (var image in images)
        {
            var index = image.Index.ToString(CultureInfo.InvariantCulture);
            if (detailed)
            {
                table.AddTextRow(
                    index,
                    image.Name,
                    image.EditionId,
                    ArchitectureLabel(image.Architecture),
                    VersionLabel(image),
                    string.Join(", ", image.Languages.Select(l => l == image.DefaultLanguage && image.Languages.Count > 1 ? l + " (par défaut)" : l)),
                    SizeText.Format(image.SizeBytes));
            }
            else
            {
                table.AddTextRow(index, image.Name, image.Description, SizeText.Format(image.SizeBytes));
            }
        }

        console.WriteFull(table);
    }

    /// <summary>Nom usuel d'une architecture (« x64 », « x86 », « ARM64 ») ; vide si elle est inconnue.</summary>
    public static string ArchitectureLabel(ImageArchitecture architecture) => architecture switch
    {
        ImageArchitecture.Amd64 => "x64",
        ImageArchitecture.X86 => "x86",
        ImageArchitecture.Arm64 => "ARM64",
        _ => string.Empty,
    };

    private static string VersionLabel(WimImageInfo image) => image switch
    {
        { Build: { } build, ServicePackBuild: { } revision } => FormattableString.Invariant($"{build}.{revision}"),
        _ => image.Version ?? string.Empty,
    };
}

/// <summary>Tailles lisibles.</summary>
internal static class SizeText
{
    /// <summary>« 512 o », « 4,8 Mo », « 17,2 Go » ; vide si la taille est inconnue.</summary>
    public static string Format(long bytes)
    {
        const double unit = 1024;
        return bytes switch
        {
            <= 0 => string.Empty,
            < 1024 => $"{bytes} o",
            < 1024 * 1024 => Text(bytes / unit, "Ko"),
            < 1024 * 1024 * 1024 => Text(bytes / unit / unit, "Mo"),
            _ => Text(bytes / unit / unit / unit, "Go"),
        };

        static string Text(double value, string suffix) => value.ToString("0.#", CultureInfo.InvariantCulture).Replace('.', ',') + " " + suffix;
    }
}

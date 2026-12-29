using Ntlike.Core.Drivers.Signing;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Drivers.Hardware;

/// <summary>Pilote d'un dossier, avec ce qu'il sait piloter sur un Windows donné.</summary>
public sealed record DriverFile
{
    public required InfDriverInfo Info { get; init; }

    /// <summary>Source d'où il vient (« Dell Latitude 5450 »).</summary>
    public required string Source { get; init; }

    /// <summary>Modèles valables pour la plateforme ; vide si le .inf vise un autre Windows.</summary>
    public IReadOnlyList<InfModel> Models { get; init; } = [];

    /// <summary>Le .inf déclare des modèles, pour cette plateforme ou une autre.</summary>
    public bool HasModels { get; init; }

    public DateOnly? Date { get; init; }

    /// <summary>Composants logiciels que ses sections ajoutent (<c>SWC\VID_…</c>).</summary>
    public IReadOnlyList<string> ComponentIds { get; init; } = [];

    /// <summary>Autres .inf que ses sections installent (<c>CopyINF</c>).</summary>
    public IReadOnlyList<string> CopiedInfs { get; init; } = [];

    public DriverSignature? Signature { get; init; }

    /// <summary>Mal signé, il est refusé quoi que dise le preset : pnputil l'installe sur le poste, sans l'option de DISM.</summary>
    public bool RequiresSignature { get; init; }

    public string Path => Info.Path;

    public string FileName => Info.FileName;

    /// <summary>Identifiants reconnus sur la plateforme.</summary>
    public IEnumerable<string> Ids => Models.SelectMany(m => m.Ids);
}

/// <summary>Lecture des pilotes d'un dossier pour une plateforme.</summary>
public static class DriverSet
{
    /// <summary>Pilotes d'un dossier ou d'un fichier .inf ; vide s'il n'existe pas.</summary>
    /// <param name="inputs">Fichiers.</param>
    /// <param name="path">Dossier ou .inf.</param>
    /// <param name="recurse">Sous-dossiers compris.</param>
    /// <param name="source">Nom de la source.</param>
    /// <param name="platform">Windows visé.</param>
    /// <param name="signatures">Lecteur de signatures ; null = non lues.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public static IReadOnlyList<DriverFile> Read(
        IPlanInputs inputs, string path, bool recurse, string source, DriverPlatform platform, DriverSignatureReader? signatures = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var root = WinPath.TrimTrailingSeparator(WinPath.Normalize(path));
        IReadOnlyList<string> files = inputs.FileExists(root) ? [root] : inputs.DirectoryExists(root) ? inputs.EnumerateFiles(root, "*.inf", recurse) : [];
        var drivers = new List<DriverFile>();
        foreach (var file in files.Where(f => WinPath.GetExtension(f).Equals(".inf", StringComparison.OrdinalIgnoreCase)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            drivers.Add(ReadFile(inputs, file, source, platform, signatures));
        }

        return drivers;
    }

    /// <summary>Pilote d'un seul .inf.</summary>
    public static DriverFile ReadFile(IPlanInputs inputs, string path, string source, DriverPlatform platform, DriverSignatureReader? signatures = null)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (inputs.TryReadBytes(path) is not { Length: > 0 } content)
        {
            return new DriverFile { Info = InfDriverInfo.Unreadable(path, "fichier illisible ou vide"), Source = source };
        }

        var document = InfParser.Parse(InfParser.Decode(content));
        var info = InfDriverInfo.FromDocument(path, document);
        var models = InfModels.Read(document, platform);
        var sections = models.Select(m => m.InstallSection).Distinct(StringComparer.OrdinalIgnoreCase).Select(s => InfModels.InstallSectionName(document, s, platform)).OfType<string>().ToList();
        return new DriverFile
        {
            Info = info,
            Source = source,
            Models = models,
            HasModels = document.GetSection("Manufacturer")
                .Select(l => l.Values.Count > 0 && l.Values[0].Length > 0 ? l.Values[0] : l.Key ?? string.Empty)
                .Any(m => document.SectionNames.Any(n => (n.Equals(m, StringComparison.OrdinalIgnoreCase) || n.StartsWith(m + ".", StringComparison.OrdinalIgnoreCase)) && document.GetSection(n).Any(l => l.Values.Count > 1))),
            Date = InfDates.Parse(info.DriverDate),
            ComponentIds = [.. sections.SelectMany(s => Components(document, s)).Distinct(StringComparer.OrdinalIgnoreCase)],
            CopiedInfs = [.. sections.SelectMany(s => Lines(document, s, "CopyINF")).SelectMany(l => l.Values).Select(document.Substitute).Where(v => v.EndsWith(".inf", StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase)],
            Signature = info.IsReadable ? signatures?.Read(info) : null,
        };
    }

    /// <summary><c>AddComponent = nom, indicateurs, section</c> : la section donne <c>ComponentIds</c>, énumérés par Windows sous <c>SWC\</c>.</summary>
    private static IEnumerable<string> Components(InfDocument document, string section) =>
        Lines(document, section + ".Components", "AddComponent")
            .Where(l => l.Values.Count > 2)
            .SelectMany(l => Lines(document, document.Substitute(l.Values[2]), "ComponentIds"))
            .SelectMany(l => l.Values)
            .Select(v => @"SWC\" + document.Substitute(v));

    private static IEnumerable<InfLine> Lines(InfDocument document, string section, string key) =>
        document.GetSection(section).Where(l => string.Equals(l.Key, key, StringComparison.OrdinalIgnoreCase));
}

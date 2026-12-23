using System.Globalization;
using System.Text.Json.Serialization;

namespace Ntlike.Core.Downloads.Linux;

/// <summary>Fichier d'une distribution Linux, tel que son éditeur le propose.</summary>
public sealed record LinuxDownload
{
    /// <summary>Séparateurs des mots d'un nom de fichier ou d'édition.</summary>
    private static readonly char[] Separators = ['-', '_', '.', ' ', ','];

    /// <summary>Identifiant du système (<c>ubuntu</c>).</summary>
    public required string System { get; init; }

    /// <summary>Nom du système (« Ubuntu »).</summary>
    public required string SystemName { get; init; }

    /// <summary>Identifiant de la version (<c>24.04</c>).</summary>
    public required string Version { get; init; }

    /// <summary>Nom de la version (« 24.04 LTS »).</summary>
    public required string VersionName { get; init; }

    /// <summary>Édition en français (« Bureau »).</summary>
    public required string Edition { get; init; }

    /// <summary>Architecture, avec les noms de Debian (<c>amd64</c>) ; null si rien ne l'indique.</summary>
    public string? Architecture { get; init; }

    /// <summary>Nom du fichier chez l'éditeur.</summary>
    public required string FileName { get; init; }

    /// <summary>Adresse https du fichier.</summary>
    public required string Address { get; init; }

    /// <summary>Page officielle du système.</summary>
    public string? Page { get; init; }

    /// <summary>Taille exacte ; null si l'éditeur n'en donne qu'une valeur arrondie.</summary>
    public long? Size { get; init; }

    /// <summary>Taille arrondie lue dans la liste.</summary>
    public long? ApproximateSize { get; init; }

    public DateOnly? Date { get; init; }

    /// <summary>Empreinte publiée ; sa longueur en dit l'algorithme (<see cref="FileChecksum"/>).</summary>
    public string? Checksum { get; init; }

    /// <summary>Petit fichier de l'éditeur qui donne l'empreinte, lu par <see cref="LinuxDownloadService.ResolveAsync"/>.</summary>
    public string? ChecksumAddress { get; init; }

    /// <summary>Fin de la maintenance standard de la version.</summary>
    public DateOnly? EndOfSupport { get; init; }

    /// <summary>Identifiant stable : <c>ubuntu/24.04/ubuntu-24.04.5-live-server-amd64.iso</c>.</summary>
    [JsonIgnore]
    public string Id => $"{System}/{Version}/{FileName}";

    /// <summary>Nom affiché (« Ubuntu 24.04 LTS »).</summary>
    [JsonIgnore]
    public string Name => LinuxDownloadVersion.FullName(SystemName, VersionName);

    /// <summary>Taille à afficher.</summary>
    [JsonIgnore]
    public long? ShownSize => Size ?? ApproximateSize;

    /// <summary>L'éditeur publie une empreinte.</summary>
    [JsonIgnore]
    public bool HasChecksum => Checksum is not null || ChecksumAddress is not null;

    /// <summary>
    /// Le fichier répond à une partie d'identifiant (<c>serveur-arm64</c>, <c>live-server</c>) : son nom la contient, ou chacun de ses mots est
    /// dans le nom, l'édition ou l'architecture. Ni la casse ni les accents ne comptent.
    /// </summary>
    public bool Matches(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (FileName.Contains(text.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var own = $"{FileName} {Edition} {Architecture}".Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        var words = text.Split(['-', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return words.Length > 0 && Array.TrueForAll(words, w => (LinuxFileNames.ArchitectureIn(w) is { } architecture && architecture == Architecture) || Array.Exists(own, o => IsSame(o, w)));

        static bool IsSame(string left, string right) =>
            CultureInfo.InvariantCulture.CompareInfo.Compare(left, right, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) == 0;
    }
}

/// <summary>Version d'un système.</summary>
/// <param name="Version">Identifiant (<c>24.04</c>).</param>
/// <param name="Name">Nom affiché (« 24.04 LTS »).</param>
public sealed record LinuxDownloadVersion(string Version, string Name)
{
    public string? Codename { get; init; }

    public DateOnly? Date { get; init; }

    /// <summary>Fin de la maintenance standard ; null si elle n'est pas connue.</summary>
    public DateOnly? EndOfSupport { get; init; }

    public bool IsLongTerm { get; init; }

    /// <summary>Pas encore sortie : seules ses images quotidiennes existent.</summary>
    public bool IsInDevelopment { get; init; }

    /// <summary>La maintenance standard est terminée.</summary>
    public bool IsEnded(DateOnly today) => EndOfSupport < today;

    /// <summary>« Ubuntu 24.04 LTS » ; le nom du système n'est pas répété quand celui de la version suffit.</summary>
    public static string FullName(string system, string version) => version.Length == 0 ? system : $"{system} {version}";
}

/// <summary>Système proposé.</summary>
/// <param name="Id">Identifiant.</param>
/// <param name="Name">Nom.</param>
/// <param name="Page">Page officielle.</param>
/// <param name="IsListed">Les fichiers se lisent chez l'éditeur ; faux = page à ouvrir seulement.</param>
public sealed record LinuxDownloadSystem(string Id, string Name, string Page, bool IsListed)
{
    public override string ToString() => Name;
}

/// <summary>Versions d'un système, de la plus récente à la plus ancienne.</summary>
/// <param name="System">Système.</param>
/// <param name="Versions">Versions.</param>
/// <param name="Date">Lecture la plus ancienne chez l'éditeur ; null si rien n'a été lu.</param>
/// <param name="Errors">Sites qui n'ont pas répondu, une phrase chacun.</param>
public sealed record LinuxVersionList(LinuxDownloadSystem System, IReadOnlyList<LinuxDownloadVersion> Versions, DateTimeOffset? Date, IReadOnlyList<string> Errors)
{
    /// <summary>Version proposée d'abord : la dernière maintenue longtemps, sinon la plus récente déjà sortie.</summary>
    public LinuxDownloadVersion? Default =>
        Versions.FirstOrDefault(v => v is { IsLongTerm: true, IsInDevelopment: false }) ?? Versions.FirstOrDefault(v => !v.IsInDevelopment) ?? Versions.FirstOrDefault();
}

/// <summary>Fichiers d'une version, le plus récent d'abord dans chaque édition.</summary>
/// <param name="Version">Version.</param>
/// <param name="Files">Fichiers.</param>
/// <param name="Date">Lecture la plus ancienne chez l'éditeur ; null si rien n'a été lu.</param>
/// <param name="Errors">Sites qui n'ont pas répondu, une phrase chacun.</param>
public sealed record LinuxFileList(LinuxDownloadVersion Version, IReadOnlyList<LinuxDownload> Files, DateTimeOffset? Date, IReadOnlyList<string> Errors)
{
    /// <summary>Fichier proposé d'abord.</summary>
    public LinuxDownload? Default { get; init; }
}

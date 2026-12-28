using System.Security.Cryptography;
using System.Text;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.PostSetup.Embedding;

/// <summary>Logiciel récupéré pendant la construction (<see cref="SoftwareItem.Embed"/>).</summary>
public sealed record SoftwareDownload
{
    /// <summary>Position dans <see cref="PostSetupOptions.Software"/>.</summary>
    public required int Index { get; init; }

    public required string Name { get; init; }

    /// <summary>Dossier de l'espace de travail qui reçoit les fichiers, copié ensuite dans l'image.</summary>
    public required string Directory { get; init; }

    /// <summary>Adresse https ; null pour un paquet winget.</summary>
    public string? Url { get; init; }

    /// <summary>Adresse affichable, sans requête ni fragment.</summary>
    public string? DisplayUrl { get; init; }

    /// <summary>Nom du fichier téléchargé depuis <see cref="Url"/>.</summary>
    public string? FileName { get; init; }

    public string? Sha256 { get; init; }

    /// <summary>Identifiant du paquet winget ; null pour une adresse.</summary>
    public string? PackageId { get; init; }

    /// <summary>Version exacte du paquet ; null = dernière version.</summary>
    public string? Version { get; init; }

    /// <summary>Architecture de l'image.</summary>
    public ImageArchitecture Architecture { get; init; }

    /// <summary>Installation pour la machine, sinon pour l'utilisateur.</summary>
    public bool MachineScope { get; init; } = true;

    /// <summary>Remplace les arguments de l'installateur (<c>--override</c>).</summary>
    public string? OverrideArguments { get; init; }

    /// <summary>S'ajoute aux arguments de l'installateur (<c>--custom</c>).</summary>
    public string? CustomArguments { get; init; }

    /// <summary>Le contenu ne peut pas changer d'une construction à l'autre : il est gardé.</summary>
    public bool IsPinned => Url is not null ? Sha256 is not null : Version is not null;

    /// <summary>Ce qui change le contenu récupéré, sans la partie masquée de l'adresse.</summary>
    internal IEnumerable<string?> Definition => [Origin, Directory, FileName, Sha256, Version, Architecture.ToString(), MachineScope.ToString(), OverrideArguments, CustomArguments];

    /// <summary>Ce qui est récupéré, en quelques mots.</summary>
    public string Origin => Url is not null ? DisplayUrl ?? "(adresse masquée)" : "winget : " + PackageId + (Version is null ? string.Empty : " " + Version);
}

/// <summary>Logiciels à récupérer pendant la construction.</summary>
public static class SoftwareDownloads
{
    /// <summary>Sous-dossier de l'espace de travail.</summary>
    public const string WorkspaceFolder = "Software";

    /// <summary>Logiciels activés de l'édition courante et des snapins, dans l'ordre d'installation.</summary>
    public static IReadOnlyList<SoftwareDownload> Find(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return PostSetupAnalyzer.Analyze(context, [], withSnapins: true).Software.Select(s => s.Download).OfType<SoftwareDownload>().ToList();
    }

    internal static SoftwareDownload ForUrl(PlanContext context, SoftwareItem item, int index, string name, string url, string displayUrl, string fileName, string? sha256) => new()
    {
        Index = index,
        Name = name,
        Directory = DirectoryFor(context, item.Name, url, sha256),
        Url = url,
        DisplayUrl = displayUrl,
        FileName = fileName,
        Sha256 = sha256,
    };

    internal static SoftwareDownload ForWinget(PlanContext context, SoftwareItem item, int index, string name)
    {
        // Hors d'une édition (snapins) : l'architecture lue dans la source, pour retrouver les fichiers déjà récupérés pour l'image.
        var architecture = context.Target is { } target
            ? target.Info?.Architecture ?? ImageArchitecture.Unknown
            : context.Request.KnownImages.Select(i => i.Architecture).FirstOrDefault(a => a != ImageArchitecture.Unknown);
        var version = string.IsNullOrWhiteSpace(item.Version) ? null : item.Version.Trim();
        var machine = item.Phase != PostSetupPhase.EveryUserFirstLogon;
        var arguments = WingetArguments.Parse(item.Arguments);
        return new SoftwareDownload
        {
            Index = index,
            Name = name,
            Directory = DirectoryFor(
                context, item.Name, "winget", item.PackageId!.Trim().ToUpperInvariant(), version, architecture.ToString(), machine ? "machine" : "user",
                arguments.Override, arguments.Custom),
            PackageId = item.PackageId.Trim(),
            Version = version,
            Architecture = architecture,
            MachineScope = machine,
            OverrideArguments = arguments.Override,
            CustomArguments = arguments.Custom,
        };
    }

    /// <summary>Dossier propre à une demande : la même demande, dans une autre édition ou une autre construction, y retrouve ses fichiers.</summary>
    private static string DirectoryFor(PlanContext context, string name, params string?[] identity)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', identity.Select(i => i ?? string.Empty)))));
        return WinPath.Combine(context.Layout.Root, WorkspaceFolder, PostSetupNames.Slug(name, "logiciel") + "-" + hash[..12]);
    }
}

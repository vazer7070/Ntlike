using System.Collections.Frozen;
using Ntlike.Core.Catalog;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Languages;

/// <summary>Forme sous laquelle Microsoft livre une langue.</summary>
public enum LanguageKind
{
    /// <summary>Module linguistique complet (<c>…-Language-Pack_x64_fr-fr.cab</c>).</summary>
    Pack,

    /// <summary>Module d'interface, qui s'ajoute à une langue de base ; une application (<c>LanguageExperiencePack</c>) depuis Windows 10 1809.</summary>
    Interface,

    /// <summary>Région sans interface : seulement des composants (<c>fr-BE</c>, <c>en-AU</c>).</summary>
    Region,
}

/// <summary>Langue de Windows (<c>languages.json</c>).</summary>
public sealed class LanguageInfo
{
    /// <summary>Nom utilisé par DISM, ex. <c>fr-FR</c>.</summary>
    public string Tag { get; init; } = string.Empty;

    /// <summary>Nom en français.</summary>
    public string Name { get; init; } = string.Empty;

    public LanguageKind Kind { get; init; }

    /// <summary>Langues de base possibles, la principale en premier ; vide pour un module complet.</summary>
    public IReadOnlyList<string> Bases { get; init; } = [];

    /// <summary>Dernière build de cette interface ; null = toujours livrée.</summary>
    public int? MaxBuild { get; init; }

    /// <summary>Première build où l'interface est aussi un paquet .cab.</summary>
    public int? PackageFrom { get; init; }

    /// <summary>Interface de Windows Server traduite.</summary>
    public bool Server { get; init; }

    /// <summary>Écriture dont les polices s'ajoutent (<c>Arab</c>, <c>Jpan</c>).</summary>
    public string? Script { get; init; }

    /// <summary>Composants que Windows 11 25H2 connaît pour cette langue, dans l'ordre d'ajout.</summary>
    public IReadOnlyList<LanguageFeature> Features { get; init; } = [];

    /// <summary>L'interface est un paquet .cab pour cette build.</summary>
    public bool IsPackage(int? build) => Kind == LanguageKind.Pack || (PackageFrom is { } first && (build is null || build >= first));

    /// <summary>L'interface est une application (<c>LanguageExperiencePack</c>).</summary>
    public bool IsApp(int? build) => Kind == LanguageKind.Interface && !IsPackage(build);

    /// <summary>Capacités de la langue, dans l'ordre où elles s'ajoutent.</summary>
    /// <param name="wanted">Composants voulus.</param>
    public IReadOnlyList<LanguageCapability> Capabilities(IEnumerable<LanguageFeature> wanted)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        var set = wanted.ToHashSet();
        if (set.Contains(LanguageFeature.Speech))
        {
            set.Add(LanguageFeature.TextToSpeech);
        }

        if (set.Overlaps([LanguageFeature.Speech, LanguageFeature.TextToSpeech, LanguageFeature.Ocr, LanguageFeature.Handwriting]))
        {
            set.Add(LanguageFeature.Basic);
        }

        return
        [
            .. Script is { } script && set.Contains(LanguageFeature.Fonts) ? [LanguageCapability.Fonts(script)] : (LanguageCapability[])[],
            .. LanguageCapability.Order.Where(f => set.Contains(f) && Features.Contains(f)).Select(f => new LanguageCapability(f, Tag)),
        ];
    }
}

/// <summary>Capacité d'une langue.</summary>
/// <param name="Feature">Composant.</param>
/// <param name="Tag">Langue, ou écriture pour des polices.</param>
public readonly record struct LanguageCapability(LanguageFeature Feature, string Tag)
{
    private const string Version = "0.0.1.0";

    /// <summary>Ordre d'ajout de Microsoft : polices, base, puis ce qui en dépend.</summary>
    public static IReadOnlyList<LanguageFeature> Order { get; } =
        [LanguageFeature.Basic, LanguageFeature.Ocr, LanguageFeature.Handwriting, LanguageFeature.TextToSpeech, LanguageFeature.Speech];

    public static LanguageCapability Fonts(string script) => new(LanguageFeature.Fonts, script);

    /// <summary>Composant de langue désigné par une identité DISM, ou null.</summary>
    public static LanguageCapability? Parse(string? identity)
    {
        const string prefix = "Language.";
        const string fonts = "Fonts.";
        var parts = (identity ?? string.Empty).Trim().Split('~');
        if (parts.Length < 4 || !parts[0].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var name = parts[0][prefix.Length..];
        return name.StartsWith(fonts, StringComparison.OrdinalIgnoreCase) ? Fonts(name[fonts.Length..])
            : parts[3].Length > 0 && Order.Where(f => f.ToString().Equals(name, StringComparison.OrdinalIgnoreCase)).Select(f => (LanguageFeature?)f).FirstOrDefault() is { } feature
                ? new LanguageCapability(feature, LanguageCatalog.Normalize(parts[3]))
                : null;
    }

    /// <summary>Identité pour DISM, ex. <c>Language.Basic~~~fr-FR~0.0.1.0</c>.</summary>
    public string Identity => Feature == LanguageFeature.Fonts
        ? $"Language.Fonts.{Tag}~~~und-{Tag.ToUpperInvariant()}~{Version}"
        : $"Language.{Name}~~~{Tag}~{Version}";

    /// <summary>Début du nom de son paquet, ex. <c>Microsoft-Windows-LanguageFeatures-Basic-fr-fr-Package</c>.</summary>
    public string PackageName => $"Microsoft-Windows-LanguageFeatures-{Name}-{(Feature == LanguageFeature.Fonts ? Tag : Tag.ToLowerInvariant())}-Package";

    /// <summary>Nom français d'un composant.</summary>
    public static string LabelOf(LanguageFeature feature) => feature switch
    {
        LanguageFeature.Basic => "saisie et orthographe",
        LanguageFeature.Fonts => "polices",
        LanguageFeature.Ocr => "reconnaissance de caractères",
        LanguageFeature.Handwriting => "écriture manuscrite",
        LanguageFeature.TextToSpeech => "synthèse vocale",
        LanguageFeature.Speech => "reconnaissance vocale",
        _ => feature.ToString(),
    };

    private string Name => Feature switch { LanguageFeature.Ocr => "OCR", var other => other.ToString() };

    public override string ToString() => Identity;
}

/// <summary>Ce qu'un support de Microsoft contient.</summary>
public enum LanguageMediaContent
{
    /// <summary>Modules linguistiques.</summary>
    Languages,

    /// <summary>Modules d'interface (applications).</summary>
    Interfaces,

    /// <summary>Fonctionnalités à la demande, composants de langue compris.</summary>
    Features,

    /// <summary>Langues de Windows PE, pour WinRE et boot.wim.</summary>
    WinPE,

    /// <summary>Programme d'installation de .NET Framework 3.5.</summary>
    NetFx3,
}

/// <summary>ISO de Microsoft dont l'adresse est publique, et la page officielle qui la donne.</summary>
public sealed class LanguageMedia
{
    public string Id { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    /// <summary><c>client</c> ou <c>server</c>.</summary>
    public string System { get; init; } = "client";

    public int MinBuild { get; init; }

    public int MaxBuild { get; init; }

    /// <summary>Architecture ; null = toutes.</summary>
    public ImageArchitecture? Architecture { get; init; }

    public IReadOnlyList<LanguageMediaContent> Content { get; init; } = [];

    public string Address { get; init; } = string.Empty;

    /// <summary>Page de Microsoft où cette adresse est publiée.</summary>
    public string Page { get; init; } = string.Empty;

    /// <summary>Nom du fichier enregistré.</summary>
    public string FileName => Address.Contains("/fwlink/", StringComparison.OrdinalIgnoreCase) ? Id + (Content.Contains(LanguageMediaContent.NetFx3) ? ".exe" : ".iso") : Address[(Address.LastIndexOf('/') + 1)..];

    public bool AppliesTo(int build, bool isServer, ImageArchitecture architecture) =>
        build >= MinBuild && build <= MaxBuild && isServer == System.Equals("server", StringComparison.OrdinalIgnoreCase)
        && (Architecture is null || architecture is ImageArchitecture.Unknown || Architecture == architecture);
}

/// <summary>Langues de Windows et supports de Microsoft qui les contiennent (<c>languages.json</c>).</summary>
public static class LanguageCatalog
{
    public const string FileName = "languages.json";

    private static readonly Lazy<Document> Data = new(() => EmbeddedCatalog.Load<Document>(FileName));
    private static readonly Lazy<FrozenDictionary<string, LanguageInfo>> ByTag = new(() => Data.Value.Languages.ToFrozenDictionary(l => l.Tag, StringComparer.OrdinalIgnoreCase));

    public static IReadOnlyList<LanguageInfo> All => Data.Value.Languages;

    public static IReadOnlyList<LanguageMedia> Media => Data.Value.Media;

    public static LanguageInfo? Find(string? tag) => tag is not null && ByTag.Value.TryGetValue(tag.Trim(), out var language) ? language : null;

    /// <summary>Nom français, ou l'étiquette si la langue est inconnue.</summary>
    public static string NameOf(string tag) => Find(tag)?.Name ?? tag;

    /// <summary>Étiquette dans sa casse habituelle (<c>fr-fr</c> donne <c>fr-FR</c>).</summary>
    public static string Normalize(string tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        var trimmed = tag.Trim();
        return Find(trimmed)?.Tag ?? string.Join('-', trimmed.Split('-').Select((part, i) => (i, part.Length) switch
        {
            (0, _) => part.ToLowerInvariant(),
            (_, 4) => char.ToUpperInvariant(part[0]) + part[1..].ToLowerInvariant(),
            (_, <= 3) => part.ToUpperInvariant(),
            _ => part.ToLowerInvariant(),
        }));
    }

    /// <summary>Langues dont l'interface existe pour cette version de Windows, par nom.</summary>
    public static IReadOnlyList<LanguageInfo> ForImage(int? build, bool isServer) =>
    [
        .. All
            .Where(l => l.Kind != LanguageKind.Region && (isServer ? l.Server : l.MaxBuild is null || build is null || build <= l.MaxBuild))
            .OrderBy(l => l.Name, StringComparer.Create(Culture, ignoreCase: true)),
    ];

    /// <summary>Supports de Microsoft pour cette image.</summary>
    public static IReadOnlyList<LanguageMedia> MediaFor(int build, bool isServer, ImageArchitecture architecture) =>
        [.. Media.Where(m => m.AppliesTo(build, isServer, architecture))];

    private static global::System.Globalization.CultureInfo Culture { get; } = global::System.Globalization.CultureInfo.GetCultureInfo("fr-FR");

    private sealed class Document
    {
        public int SchemaVersion { get; init; }

        public List<string> Sources { get; init; } = [];

        public List<LanguageMedia> Media { get; init; } = [];

        public List<LanguageInfo> Languages { get; init; } = [];
    }
}

using System.Collections.Frozen;
using Ntlike.Core.Catalog;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Languages;

/// <summary>Fonctionnalité à la demande décrite par Microsoft (<c>features-on-demand.json</c>).</summary>
public sealed class FeatureOnDemand
{
    /// <summary>Nom avant le premier <c>~</c>, ex. <c>OpenSSH.Server</c>.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Identité pour DISM, ex. <c>OpenSSH.Server~~~~0.0.1.0</c>.</summary>
    public string Identity { get; init; } = string.Empty;

    /// <summary>Nom de son paquet, ex. <c>OpenSSH-Server-Package</c> ; null si aucune source ne le donne.</summary>
    public string? Package { get; init; }

    /// <summary>Nom en français.</summary>
    public string Label { get; init; } = string.Empty;

    public string Category { get; init; } = string.Empty;

    /// <summary>Taille publiée par Microsoft, en Kio.</summary>
    public long? SizeKB { get; init; }

    /// <summary>A des paquets par langue, ajoutés avec elle si la source est complète.</summary>
    public bool Satellites { get; init; }

    public int? MinBuild { get; init; }

    public int? MaxBuild { get; init; }

    /// <summary>Autres fonctionnalités nécessaires (noms).</summary>
    public IReadOnlyList<string> Requires { get; init; } = [];

    /// <summary><c>client</c>, <c>server</c>, <c>serverCore</c> ; null = partout.</summary>
    public string? System { get; init; }

    /// <summary>Présente dans les images de Microsoft.</summary>
    public bool Preinstalled { get; init; }

    /// <summary>Présente sur le support « Languages and Optional Features ».</summary>
    public bool OnMedia { get; init; } = true;

    public long? Size => SizeKB > 0 ? SizeKB * 1024 : null;

    public bool AppliesTo(int? build) => build is null || ((MinBuild ?? 0) <= build && build <= (MaxBuild ?? int.MaxValue));

    /// <param name="installation"><c>Client</c>, <c>Server</c> ou <c>Server Core</c> ; null = inconnu.</param>
    public bool AppliesTo(int? build, string? installation) => AppliesTo(build) && (installation is null || System switch
    {
        "client" => installation.Equals("Client", StringComparison.OrdinalIgnoreCase),
        "server" => installation.StartsWith("Server", StringComparison.OrdinalIgnoreCase),
        "serverCore" => installation.Equals("Server Core", StringComparison.OrdinalIgnoreCase),
        _ => true,
    });
}

/// <summary>Fonctionnalités à la demande hors langues.</summary>
public static class FeatureOnDemandCatalog
{
    public const string FileName = "features-on-demand.json";

    /// <summary>Catégorie des outils d'administration de serveur à distance.</summary>
    public const string RemoteAdministration = "Outils RSAT";

    private const string LanguagePrefix = "Language.";

    private static readonly Lazy<IReadOnlyList<FeatureOnDemand>> Data = new(() => EmbeddedCatalog.Load<Document>(FileName).Features);
    private static readonly Lazy<FrozenDictionary<string, FeatureOnDemand>> ByName = new(() => Data.Value.ToFrozenDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase));

    public static IReadOnlyList<FeatureOnDemand> All => Data.Value;

    /// <summary>Fonctionnalité d'après son nom ou son identité.</summary>
    public static FeatureOnDemand? Find(string? identity) =>
        identity is not null && ByName.Value.TryGetValue(identity.Split('~')[0].Trim(), out var feature) ? feature : null;

    /// <param name="build">Build de l'image ; null = inconnue.</param>
    /// <param name="installation">Type d'installation de l'image ; null = inconnu.</param>
    public static IReadOnlyList<FeatureOnDemand> ForImage(int? build, string? installation) => [.. All.Where(f => f.AppliesTo(build, installation))];

    /// <summary>
    /// Identités dont une capacité dépend, dans l'ordre d'ajout ; pour un composant de langue, ceux de la même langue.
    /// </summary>
    public static IReadOnlyList<string> Requirements(string identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        var parts = identity.Trim().Split('~');
        if (parts[0].StartsWith(LanguagePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return parts.Length < 4 || parts[3].Length == 0 ? [] : parts[0][LanguagePrefix.Length..].ToUpperInvariant() switch
            {
                "HANDWRITING" or "OCR" or "TEXTTOSPEECH" => [Of(LanguageFeature.Basic)],
                "SPEECH" => [Of(LanguageFeature.Basic), Of(LanguageFeature.TextToSpeech)],
                _ => [],
            };
        }

        var found = new List<string>();
        void Visit(string name)
        {
            foreach (var needed in Find(name)?.Requires ?? [])
            {
                Visit(needed);
                if (Find(needed) is { } feature && !found.Contains(feature.Identity, StringComparer.OrdinalIgnoreCase))
                {
                    found.Add(feature.Identity);
                }
            }
        }

        Visit(parts[0]);
        return found;

        string Of(LanguageFeature feature) => new LanguageCapability(feature, parts[3]).Identity;
    }

    private sealed class Document
    {
        public int SchemaVersion { get; init; }

        public List<string> Sources { get; init; } = [];

        public List<FeatureOnDemand> Features { get; init; } = [];
    }
}

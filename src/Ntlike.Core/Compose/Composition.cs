using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Files;
using Ntlike.Core.Imaging;
using Ntlike.Core.Media;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;
using Ntlike.Core.Unattend;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Compose;

/// <summary>Mises à jour d'une image composée.</summary>
public enum CompositionUpdates
{
    /// <summary>Les dernières publiées, à chaque mise à jour de la composition.</summary>
    Latest,

    /// <summary>Aucune : l'image telle que son éditeur la publie.</summary>
    AsPublished,

    /// <summary>Jusqu'à un build choisi (Windows).</summary>
    Build,
}

/// <summary>Fichier produit par une composition.</summary>
public enum CompositionResult
{
    /// <summary>Une ISO ; pour une image Linux qui n'est pas un support, le même type de fichier que l'image publiée.</summary>
    Iso,

    /// <summary>Le support d'installation, dans un dossier.</summary>
    Folder,

    /// <summary>install.wim seul.</summary>
    Wim,
}

/// <summary>Essai dans une machine virtuelle, avant que l'image ne prenne la place de la précédente et ne soit publiée.</summary>
public enum CompositionTrial
{
    None,

    /// <summary>Une image mal essayée, ou pas essayée, ne remplace rien.</summary>
    Required,

    /// <summary>Une image mal essayée ne remplace rien ; sans machine virtuelle sur cet ordinateur, elle est publiée sans essai.</summary>
    WhenPossible,
}

/// <summary>
/// Image à jour décrite une fois : système, version, éditions, langues, mises à jour, preset et fichier produit. Elle se refait par la même
/// demande, quand son éditeur a publié quelque chose de nouveau.
/// </summary>
public sealed record Composition
{
    /// <summary>Nom, unique dans l'espace de travail (« Windows 11 Pro 26H2 fr-FR »).</summary>
    public string Name { get; init; } = string.Empty;

    public PresetSystem System { get; init; }

    /// <summary>Famille de Windows.</summary>
    public WindowsFamily Family { get; init; } = WindowsFamily.Windows11;

    /// <summary>Version (<c>26H2</c>, <c>24.04</c>) ; null = la plus récente à chaque mise à jour.</summary>
    public string? Version { get; init; }

    /// <summary>Éditions de Windows : identifiants (<c>Professional</c>) ou index ; vide = toutes celles du support.</summary>
    public IReadOnlyList<string> Editions { get; init; } = [];

    /// <summary>Langues de Windows, celle de l'installation d'abord ; vide = <c>fr-FR</c> pour un téléchargement, celles de l'image du disque sinon.</summary>
    public IReadOnlyList<string> Languages { get; init; } = [];

    public ImageArchitecture Architecture { get; init; } = ImageArchitecture.Amd64;

    /// <summary>Support d'évaluation de Microsoft (Entreprise, Windows Server).</summary>
    public bool Evaluation { get; init; }

    /// <summary>Distribution Linux (<c>ubuntu</c>).</summary>
    public string? Distribution { get; init; }

    /// <summary>Fichier de la distribution : partie de son nom ou de son édition (<c>live-server</c>) ; null = le premier de la version.</summary>
    public string? Variant { get; init; }

    /// <summary>Image déjà sur le disque, à la place d'un téléchargement : ISO, dossier de support.</summary>
    public string? Source { get; init; }

    public CompositionUpdates Updates { get; init; }

    /// <summary>Build ou numéro KB à atteindre (<c>26100.4349</c>), avec <see cref="CompositionUpdates.Build"/>.</summary>
    public string? Build { get; init; }

    /// <summary>Preset appliqué à l'image, publication comprise ; null = l'image seulement mise à jour.</summary>
    public string? Preset { get; init; }

    public CompositionResult Result { get; init; }

    /// <summary>Fichier ou dossier produit ; null = <c>{workspace}\Output\&lt;nom&gt;</c>. Chaque mise à jour le remplace.</summary>
    public string? Output { get; init; }

    public CompositionTrial Trial { get; init; }

    /// <summary>Langue de l'installation ; null = celle de l'image du disque (<see cref="Source"/>), où rien n'est alors ajouté ni changé.</summary>
    [JsonIgnore]
    public string? Language => Languages.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim() ?? (string.IsNullOrWhiteSpace(Source) ? "fr-FR" : null);

    /// <summary>Langues ajoutées à celle de l'installation.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> AddedLanguages => [.. Languages.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1)];

    /// <summary>« Windows 11 26H2 », « ubuntu 24.04 » ; sans version, la famille seule.</summary>
    [JsonIgnore]
    public string SystemText => $"{(System == PresetSystem.Linux ? Distribution : WindowsReleases.NameOf(Family))} {Version}".Trim();

    /// <summary>Nom de ses fichiers dans l'espace de travail.</summary>
    [JsonIgnore]
    public string FileName => FileNameOf(Name);

    /// <summary>Deux compositions de même nom de fichier ne peuvent pas être gardées ensemble.</summary>
    public static string FileNameOf(string name) => IsoOutputPath.SanitizeFileName(name).Replace(' ', '-');

    /// <summary>Nom proposé : « Windows 11 Pro 26H2 fr-FR ».</summary>
    /// <param name="sourceLanguage">Langue lue dans l'image du disque, quand aucune n'est demandée.</param>
    public string SuggestName(string? sourceLanguage = null)
    {
        if (System == PresetSystem.Linux)
        {
            return string.Join(' ', new[] { Capitalize(Distribution), Version, Variant }.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));
        }

        var parts = new[]
        {
            WindowsReleases.NameOf(Family),
            Editions is [var only] ? ShortEdition(only) : null,
            Version,
            Language ?? sourceLanguage,
            AddedLanguages.Count == 0 ? null : string.Join(' ', AddedLanguages),
            Architecture == ImageArchitecture.Amd64 ? null : UpdateTarget.ArchitectureText(Architecture),
            Updates switch { CompositionUpdates.Build => Build?.Trim(), CompositionUpdates.AsPublished => "d'origine", _ => null },
        };
        return string.Join(' ', parts.Where(p => !string.IsNullOrWhiteSpace(p)));
    }

    /// <summary>Empreinte de ce qui fait l'image : une autre valeur demande de la refaire. Le nom, l'essai et l'emplacement n'en sont pas.</summary>
    /// <param name="presetContent">Contenu du fichier de preset ; null sans preset.</param>
    public string Fingerprint(string? presetContent)
    {
        var definition = this with { Name = string.Empty, Trial = CompositionTrial.None, Output = null };
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(NtlikeJson.Serialize(definition, indented: false) + "\n" + presetContent)));
    }

    /// <summary>Ce qui empêche de garder ou de construire cette composition.</summary>
    public IReadOnlyList<ValidationIssue> Validate()
    {
        var issues = new List<ValidationIssue>();
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 100 || Name.Any(char.IsControl))
        {
            Error(ComposeIssueCodes.InvalidName, "Nom de composition manquant ou trop long.", "name");
        }

        if (System == PresetSystem.Linux)
        {
            if (string.IsNullOrWhiteSpace(Distribution) && string.IsNullOrWhiteSpace(Source))
            {
                Error(ComposeIssueCodes.InvalidSystem, "Distribution manquante.", "distribution");
            }

            if (Updates == CompositionUpdates.Build)
            {
                Error(ComposeIssueCodes.InvalidBuild, "Un build ne se choisit que pour Windows.", "updates");
            }

            return issues;
        }

        foreach (var edition in Editions.Where(e => !EditionSelector.IsValid(e)))
        {
            Error(ComposeIssueCodes.InvalidEdition, $"Édition non reconnue : {ShortText.Cut(edition)}", "editions");
        }

        foreach (var language in Languages.Where(l => !string.IsNullOrWhiteSpace(l) && LocaleCatalog.Find(l.Trim()) is null))
        {
            Error(ComposeIssueCodes.InvalidLanguage, $"Langue non reconnue : {ShortText.Cut(language)}", "languages");
        }

        if (Architecture == ImageArchitecture.Unknown)
        {
            Error(ComposeIssueCodes.InvalidSystem, "Architecture manquante.", "architecture");
        }

        if (Updates == CompositionUpdates.Build && UpdateChoice.Parse(Build) is null)
        {
            Error(ComposeIssueCodes.InvalidBuild, "Build à atteindre illisible.", "build", "Exemples : 26100.4349, KB5060842.");
        }

        return issues;

        void Error(string code, string message, string path, string? detail = null) =>
            issues.Add(new ValidationIssue(IssueSeverity.Error, code, message) { Path = path, Detail = detail });
    }

    /// <summary>Nom court d'une édition (« Pro »).</summary>
    public static string ShortEdition(string edition)
    {
        ArgumentNullException.ThrowIfNull(edition);
        return edition.Trim() switch
        {
            var e when e.Equals("Core", StringComparison.OrdinalIgnoreCase) => "Famille",
            var e when e.Equals("Professional", StringComparison.OrdinalIgnoreCase) => "Pro",
            var e when e.Equals("Enterprise", StringComparison.OrdinalIgnoreCase) || e.Equals("EnterpriseEval", StringComparison.OrdinalIgnoreCase) => "Entreprise",
            var e when e.Equals("Education", StringComparison.OrdinalIgnoreCase) => "Éducation",
            var e => int.TryParse(e, NumberStyles.None, CultureInfo.InvariantCulture, out _) ? "#" + e : e,
        };
    }

    private static string? Capitalize(string? text) => string.IsNullOrWhiteSpace(text) ? null : char.ToUpperInvariant(text.Trim()[0]) + text.Trim()[1..];
}

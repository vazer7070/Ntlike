namespace Ntlike.Core.Presets;

/// <summary>Composant d'une langue, ajouté en plus de son interface.</summary>
public enum LanguageFeature
{
    /// <summary>Correction orthographique, saisie prédictive, césure ; les autres composants en dépendent.</summary>
    Basic,

    /// <summary>Polices de son écriture (arabe, japonais, thaï…).</summary>
    Fonts,

    /// <summary>Reconnaissance de caractères.</summary>
    Ocr,

    /// <summary>Écriture manuscrite.</summary>
    Handwriting,

    /// <summary>Synthèse vocale.</summary>
    TextToSpeech,

    /// <summary>Reconnaissance vocale ; demande la synthèse vocale.</summary>
    Speech,
}

/// <summary>Répartition des langues dans install.wim.</summary>
public enum LanguageLayout
{
    /// <summary>Toutes les langues dans chaque édition.</summary>
    Multilingual,

    /// <summary>Une édition par langue ; le programme d'installation les propose toutes.</summary>
    ImagePerLanguage,
}

/// <summary>Langues de Windows : ajouts, retraits, langue par défaut, programme d'installation et support.</summary>
public sealed class LanguageOptions
{
    /// <summary>Langues à ajouter, ex. <c>de-DE</c>, <c>ca-ES</c>.</summary>
    public List<string> Add { get; set; } = new();

    /// <summary>Composants ajoutés avec chaque langue, quand elle les a.</summary>
    public List<LanguageFeature> Features { get; set; } = Enum.GetValues<LanguageFeature>().ToList();

    /// <summary>Langues à retirer : <c>en-US</c>, ou motif (<c>*</c> toutes, <c>!fr-FR</c> celle à garder).</summary>
    public List<string> Remove { get; set; } = new();

    /// <summary>Langue par défaut : interface, formats, clavier et programmes non Unicode ; null = celle de l'image.</summary>
    public string? Default { get; set; }

    /// <summary>La langue par défaut règle aussi le fuseau horaire et le clavier que Microsoft lui associe (<c>/Set-SKUIntlDefaults</c>).</summary>
    public bool RetailDefaults { get; set; }

    /// <summary>Langue d'interface utilisée quand la langue par défaut manque (<c>/Set-UILangFallback</c>).</summary>
    public string? Fallback { get; set; }

    /// <summary>Dossiers et fichiers ISO où prendre les langues et les fonctionnalités, en plus de <c>features.capabilitySource</c>.</summary>
    public List<string> Sources { get; set; } = new();

    /// <summary>Télécharge au début de la construction l'ISO de Microsoft qui manque, quand son adresse est publique.</summary>
    public bool Download { get; set; }

    /// <summary>Ajoute les langues à l'environnement de récupération (WinRE).</summary>
    public bool Recovery { get; set; }

    /// <summary>Ajoute les langues au programme d'installation : boot.wim, <c>sources</c> du support et <c>lang.ini</c>.</summary>
    public bool Setup { get; set; }

    /// <summary>Une édition multilingue, ou une par langue.</summary>
    public LanguageLayout Layout { get; set; }

    /// <summary>Garde les langues que personne n'utilise : Windows les retire sinon après l'installation.</summary>
    public bool KeepUnused { get; set; }
}

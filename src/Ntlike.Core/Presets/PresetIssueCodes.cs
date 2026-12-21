namespace Ntlike.Core.Presets;

/// <summary>
/// Codes stables des problèmes signalés par le chargement des presets (<see cref="PresetSerializer"/>).
/// Les codes de validation (<see cref="PresetValidator"/>) sont documentés dans <c>docs/presets.md</c>.
/// </summary>
public static class PresetIssueCodes
{
    /// <summary>JSON mal formé (erreur de syntaxe).</summary>
    public const string InvalidJson = "NTL-PRESET-001";

    /// <summary>Document vide ou racine qui n'est pas un objet JSON.</summary>
    public const string NotAnObject = "NTL-PRESET-002";

    /// <summary>Version de schéma invalide (non entière ou inférieure à 1).</summary>
    public const string InvalidSchemaVersion = "NTL-PRESET-003";

    /// <summary>Version de schéma plus récente que celle prise en charge (<see cref="Preset.CurrentSchemaVersion"/>).</summary>
    public const string UnsupportedSchemaVersion = "NTL-PRESET-004";

    /// <summary>Valeur incompatible avec le type attendu (texte au lieu d'un nombre, valeur d'énumération inconnue…).</summary>
    public const string InvalidValue = "NTL-PRESET-005";

    /// <summary>Propriété définie plusieurs fois dans le même objet (casse ignorée).</summary>
    public const string DuplicateProperty = "NTL-PRESET-006";

    /// <summary>Fichier trop volumineux ou dont l'encodage n'est pas valide.</summary>
    public const string InvalidFile = "NTL-PRESET-007";

    /// <summary>Aucune migration disponible pour passer d'une version de schéma à la suivante.</summary>
    public const string MissingMigration = "NTL-PRESET-008";

    /// <summary>Avertissement : propriété inconnue, ignorée au chargement.</summary>
    public const string UnknownProperty = "NTL-PRESET-010";

    /// <summary>Avertissement : valeur <c>null</c> ignorée (la valeur par défaut est conservée).</summary>
    public const string NullValueIgnored = "NTL-PRESET-011";

    /// <summary>Information : le preset a été migré depuis une version de schéma antérieure.</summary>
    public const string Migrated = "NTL-PRESET-012";

    /// <summary>Information : version de schéma absente, version 1 supposée.</summary>
    public const string SchemaVersionMissing = "NTL-PRESET-013";
}

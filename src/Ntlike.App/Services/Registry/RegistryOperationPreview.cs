using System.Globalization;
using Ntlike.Core.Execution;
using Ntlike.Core.Registry;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.Registry;

/// <summary>
/// Aperçu lisible d'une opération de registre : action, clé, valeur, type, donnée et destination dans l'image hors ligne
/// (traduction de <see cref="OfflineRegistryTranslator"/>). Partagé par le détail d'un réglage, le contenu d'un fichier .reg
/// et la liste des opérations personnalisées.
/// </summary>
public sealed class RegistryOperationPreview
{
    /// <summary>Texte affiché à la place du nom de la valeur par défaut d'une clé.</summary>
    public const string DefaultValueName = "(par défaut)";

    private const int MaxBinaryBytes = 24;

    private RegistryOperationPreview(RegistryOperation operation, RegistryKeyTranslation translation, string? problem, IssueSeverity severity)
    {
        Operation = operation;
        Translation = translation;
        Message = problem;
        Severity = severity;
    }

    /// <summary>Opération décrite (chemin « en ligne »).</summary>
    public RegistryOperation Operation { get; }

    /// <summary>Traduction de la clé vers l'image.</summary>
    public RegistryKeyTranslation Translation { get; }

    /// <summary>Raison du refus, ou remarque sur la clé ; null si tout va bien.</summary>
    public string? Message { get; }

    /// <summary>Gravité de <see cref="Message"/> (<see cref="IssueSeverity.Info"/> sans message).</summary>
    public IssueSeverity Severity { get; }

    /// <summary>L'opération sera refusée à la planification.</summary>
    public bool IsRefused => Severity == IssueSeverity.Error;

    /// <summary>Libellé de l'action (ex. « Définir une valeur »).</summary>
    public string Action => ActionLabel(Operation.Kind);

    /// <summary>Clé « en ligne » normalisée (racine courte), ou texte d'origine si elle est invalide.</summary>
    public string Key => Translation.NormalizedKey ?? Operation.Key;

    /// <summary>Nom de la valeur (<see cref="DefaultValueName"/> si vide) ; vide pour une opération sur une clé.</summary>
    public string ValueName => HasValue ? DisplayName(Operation.Name) : string.Empty;

    /// <summary>Type Win32 (ex. <c>REG_DWORD</c>) ; vide si l'opération n'écrit pas de donnée.</summary>
    public string TypeLabel => Operation.Kind == RegistryOperationKind.SetValue ? RegistryValueEncoder.TypeLabel(Operation.Type) : string.Empty;

    /// <summary>Donnée mise en forme sur une ligne ; vide si l'opération n'écrit pas de donnée, masquée si elle semble secrète.</summary>
    public string Data => Operation.Kind != RegistryOperationKind.SetValue ? string.Empty
        : HidesData ? SecretMasker.Mask
        : FormatData(Operation.Type, Operation.Data);

    /// <summary>La donnée est masquée : opération marquée sensible, ou nom de valeur qui évoque un secret.</summary>
    public bool HidesData => Operation.Kind == RegistryOperationKind.SetValue
        && (Operation.Sensitive || LooksSecret(Operation.Name, Operation.Type, Operation.Data));

    /// <summary>L'opération porte sur une valeur (et non sur la clé elle-même).</summary>
    public bool HasValue => Operation.Kind is RegistryOperationKind.SetValue or RegistryOperationKind.DeleteValue;

    /// <summary>Ce qui est fait dans la clé, sur une ligne (ex. « REG_DWORD = 1 », « valeur supprimée »).</summary>
    public string Effect => Operation.Kind switch
    {
        RegistryOperationKind.SetValue => $"{TypeLabel} = {Data}",
        RegistryOperationKind.DeleteValue => "valeur supprimée",
        RegistryOperationKind.CreateKey => "clé créée si elle n'existe pas",
        RegistryOperationKind.DeleteKey => "clé supprimée avec tout son contenu",
        _ => string.Empty,
    };

    /// <summary>L'opération est appliquée à la première ouverture de session de chaque utilisateur, pas dans l'image.</summary>
    public bool IsDeferred => Translation.Destination == RegistryKeyDestination.UserClassesAtFirstLogon;

    /// <summary>Destination en quelques mots (ex. « Ruche SOFTWARE », « Profil par défaut »).</summary>
    public string Destination => DestinationLabel(Translation);

    /// <summary>Destination précise : clé hors ligne et fichier de ruche, ou explication.</summary>
    public string DestinationDetail => DescribeDestination(Translation);

    /// <summary>Destination précise sur une ligne : clé dans la ruche hors ligne, ou script de première ouverture de session.</summary>
    public string DestinationSummary => Translation.Destination switch
    {
        RegistryKeyDestination.OfflineHive => Translation.OfflineKey ?? string.Empty,
        RegistryKeyDestination.UserClassesAtFirstLogon => "à la première ouverture de session",
        _ => string.Empty,
    };

    /// <summary>Remarque « seulement si la clé existe », ou null.</summary>
    public string? Condition => Operation.OnlyIfKeyExists ? "seulement si la clé existe déjà" : null;

    /// <summary>Décrit une opération.</summary>
    /// <param name="operation">Opération avec sa clé « en ligne ».</param>
    /// <param name="forwardSlashIsSeparator">Vrai pour une saisie (preset, catalogue), faux pour un fichier .reg.</param>
    public static RegistryOperationPreview Create(RegistryOperation operation, bool forwardSlashIsSeparator = true)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var translation = OfflineRegistryTranslator.TranslateKey(operation.Key, forwardSlashIsSeparator: forwardSlashIsSeparator);
        if (!translation.IsSupported)
        {
            return new RegistryOperationPreview(operation, translation, Capitalize(translation.Issue?.Message ?? "clé non prise en charge hors ligne."), IssueSeverity.Error);
        }

        if (RegistryValueEncoder.Validate(operation) is { } invalid)
        {
            return new RegistryOperationPreview(operation, translation, Capitalize(invalid), IssueSeverity.Error);
        }

        if (operation.Kind == RegistryOperationKind.DeleteKey && OfflineRegistryTranslator.IsEssentialKey(translation))
        {
            return new RegistryOperationPreview(
                operation,
                translation,
                translation.HiveRelativeKey is { Length: 0 }
                    ? "La racine d'une ruche ne peut pas être supprimée."
                    : "Clé essentielle : Windows ne démarrera probablement plus sans elle.",
                translation.HiveRelativeKey is { Length: 0 } ? IssueSeverity.Error : IssueSeverity.Warning);
        }

        return new RegistryOperationPreview(operation, translation, translation.Issue?.Message, translation.Issue?.Severity ?? IssueSeverity.Info);
    }

    /// <summary>
    /// Le nom de la valeur évoque un secret (<c>DefaultPassword</c>…). Un nombre n'est jamais un secret
    /// (<c>NotifyPasswordReuse</c> est une option).
    /// </summary>
    public static bool LooksSecret(string? name, RegistryValueType type, string? data) =>
        type is not (RegistryValueType.DWord or RegistryValueType.QWord) && !string.IsNullOrEmpty(data) && SecretMasker.IsSensitiveName(name);

    /// <summary>Libellé d'une nature d'opération.</summary>
    public static string ActionLabel(RegistryOperationKind kind) => kind switch
    {
        RegistryOperationKind.SetValue => "Définir une valeur",
        RegistryOperationKind.DeleteValue => "Supprimer une valeur",
        RegistryOperationKind.CreateKey => "Créer une clé",
        RegistryOperationKind.DeleteKey => "Supprimer une clé",
        _ => kind.ToString(),
    };

    /// <summary>Nom de valeur affiché.</summary>
    public static string DisplayName(string? name) => string.IsNullOrEmpty(name) ? DefaultValueName : name;

    /// <summary>Destination d'une clé traduite, en quelques mots.</summary>
    public static string DestinationLabel(RegistryKeyTranslation translation)
    {
        ArgumentNullException.ThrowIfNull(translation);
        return translation.Destination switch
        {
            RegistryKeyDestination.UserClassesAtFirstLogon => "1re ouverture de session",
            RegistryKeyDestination.OfflineHive => translation.Hive switch
            {
                OfflineHiveKind.Software => "Ruche SOFTWARE",
                OfflineHiveKind.System => "Ruche SYSTEM",
                OfflineHiveKind.DefaultUser => "Profil par défaut",
                OfflineHiveKind.Default => "Ruche DEFAULT",
                _ => translation.Hive?.ToString() ?? string.Empty,
            },
            _ => "Refusée",
        };
    }

    /// <summary>Destination détaillée d'une clé traduite (infobulle).</summary>
    public static string DescribeDestination(RegistryKeyTranslation translation)
    {
        ArgumentNullException.ThrowIfNull(translation);
        switch (translation.Destination)
        {
            case RegistryKeyDestination.UserClassesAtFirstLogon:
                return "Écrit par un script à la première ouverture de session de chaque utilisateur.";
            case RegistryKeyDestination.OfflineHive when translation.Hive is { } hive:
                var scope = hive switch
                {
                    OfflineHiveKind.DefaultUser => " Profils créés ensuite.",
                    OfflineHiveKind.Default => " Compte SYSTEM et écran d'ouverture de session.",
                    OfflineHiveKind.System when translation.OfflineKey?.Contains(OfflineHives.ControlSetToken, StringComparison.Ordinal) == true =>
                        $" {OfflineHives.ControlSetToken} : jeu de contrôle actif de l'image.",
                    _ => string.Empty,
                };
                return $"{translation.OfflineKey} (fichier {OfflineHives.RelativeHivePath(hive)} de l'image).{scope}";
            default:
                return translation.Issue?.Message ?? "Clé non prise en charge hors ligne.";
        }
    }

    /// <summary>Donnée mise en forme sur une ligne : nombres en décimal et hexadécimal, listes séparées par « | », binaire abrégé.</summary>
    public static string FormatData(RegistryValueType type, string? data)
    {
        var text = data ?? string.Empty;
        try
        {
            switch (type)
            {
                case RegistryValueType.DWord:
                    return FormatNumber(RegFileWriter.ParseDword(text));
                case RegistryValueType.QWord:
                    return FormatNumber(RegFileWriter.ParseQword(text));
                case RegistryValueType.Binary:
                case RegistryValueType.None:
                    return FormatBinary(RegFileWriter.ParseBinary(text));
                case RegistryValueType.MultiString:
                    var items = RegistryValueEncoder.SplitMultiString(text);
                    return items.Count == 0 ? "(liste vide)" : string.Join(" | ", items);
                default:
                    return text.Length == 0 ? "(vide)" : text.ReplaceLineEndings(" ");
            }
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            return text.ReplaceLineEndings(" ");
        }
    }

    private static string FormatNumber(ulong value) =>
        value < 10
            ? value.ToString(CultureInfo.InvariantCulture)
            : string.Create(CultureInfo.InvariantCulture, $"{value} (0x{value:x})");

    private static string FormatBinary(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return "(vide)";
        }

        var shown = string.Join(' ', bytes.Take(MaxBinaryBytes).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        return bytes.Length <= MaxBinaryBytes ? shown : $"{shown} … ({bytes.Length} octets)";
    }

    private static string Capitalize(string text) =>
        text.Length == 0 ? text : char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..];
}

/// <summary>Opérations consécutives d'une même clé, pour un affichage groupé.</summary>
/// <param name="Key">Clé « en ligne » normalisée.</param>
/// <param name="Destination">Destination en quelques mots.</param>
/// <param name="DestinationDetail">Destination détaillée (infobulle).</param>
/// <param name="IsDeferred">Appliquée à la première ouverture de session.</param>
/// <param name="Lines">Opérations sur cette clé, dans l'ordre d'application.</param>
public sealed record RegistryKeyGroup(
    string Key,
    string Destination,
    string DestinationDetail,
    bool IsDeferred,
    IReadOnlyList<RegistryOperationPreview> Lines)
{
    /// <summary>Regroupe les opérations consécutives qui portent sur la même clé (l'ordre d'application est conservé).</summary>
    public static IReadOnlyList<RegistryKeyGroup> Group(IEnumerable<RegistryOperation> operations)
    {
        ArgumentNullException.ThrowIfNull(operations);
        var groups = new List<RegistryKeyGroup>();
        var lines = new List<RegistryOperationPreview>();
        foreach (var preview in operations.Select(o => RegistryOperationPreview.Create(o)))
        {
            if (lines.Count > 0 && !lines[0].Key.Equals(preview.Key, StringComparison.OrdinalIgnoreCase))
            {
                Flush();
            }

            lines.Add(preview);
        }

        Flush();
        return groups;

        void Flush()
        {
            if (lines.Count > 0)
            {
                var first = lines[0];
                groups.Add(new RegistryKeyGroup(first.Key, first.Destination, first.DestinationDetail, first.IsDeferred, lines.ToList()));
                lines.Clear();
            }
        }
    }
}

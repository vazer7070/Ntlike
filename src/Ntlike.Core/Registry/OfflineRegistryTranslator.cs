using System.Text.RegularExpressions;
using Ntlike.Core.Files;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Registry;

/// <summary>Destination d'une clé « en ligne » une fois traduite pour une image hors ligne.</summary>
public enum RegistryKeyDestination
{
    /// <summary>Ruche hors ligne chargée sous <c>HKLM\NTLIKE_*</c> (écriture native).</summary>
    OfflineHive,

    /// <summary>
    /// <c>HKCU\Software\Classes</c> : stocké dans UsrClass.dat, créé à la première ouverture de session et donc absent de
    /// l'image ; appliqué par un script de première ouverture de session de chaque utilisateur.
    /// </summary>
    UserClassesAtFirstLogon,

    /// <summary>Clé invalide ou non modifiable hors ligne (voir <see cref="RegistryKeyTranslation.Issue"/>).</summary>
    Unsupported,
}

/// <summary>Résultat de la traduction d'une clé de registre « en ligne ».</summary>
public sealed class RegistryKeyTranslation
{
    /// <summary>Clé d'origine, telle que fournie.</summary>
    public required string SourceKey { get; init; }

    /// <summary>Clé en ligne normalisée (racine courte, séparateurs <c>\</c>), ex. <c>HKLM\SOFTWARE\Policies</c> ; null si invalide.</summary>
    public string? NormalizedKey { get; init; }

    /// <summary>Destination de la clé : ruche hors ligne, classes de l'utilisateur à la première ouverture de session, ou non prise en charge.</summary>
    public RegistryKeyDestination Destination { get; init; }

    /// <summary>Ruche à charger (destination <see cref="RegistryKeyDestination.OfflineHive"/>).</summary>
    public OfflineHiveKind? Hive { get; init; }

    /// <summary>Clé hors ligne, ex. <c>HKLM\NTLIKE_SOFTWARE\Policies</c> ou <c>HKLM\NTLIKE_SYSTEM\{ControlSet}\Services</c>.</summary>
    public string? OfflineKey { get; init; }

    /// <summary>Chemin dans la ruche (sans la clé de montage), ex. <c>Policies</c> ou <c>{ControlSet}\Services</c> ; vide pour la racine.</summary>
    public string? HiveRelativeKey { get; init; }

    /// <summary>Pour <see cref="RegistryKeyDestination.UserClassesAtFirstLogon"/> : chemin relatif à HKCU (ex. <c>Software\Classes\CLSID\{…}</c>).</summary>
    public string? UserRelativeKey { get; init; }

    /// <summary>Problème associé : erreur si la clé n'est pas utilisable, information pour un <c>ControlSet00N</c> explicite.</summary>
    public ValidationIssue? Issue { get; init; }

    /// <summary>Vrai si la clé peut être appliquée (ruche hors ligne ou première ouverture de session).</summary>
    public bool IsSupported => Destination != RegistryKeyDestination.Unsupported;
}

/// <summary>Traduction d'un lot d'opérations (voir <see cref="OfflineRegistryTranslator.Translate"/>).</summary>
public sealed class RegistryTranslation
{
    /// <summary>Opérations traduites vers les ruches hors ligne (copies : les opérations d'origine ne sont pas modifiées).</summary>
    public List<RegistryOperation> OfflineOperations { get; } = new();

    /// <summary>Opérations <c>HKCU\Software\Classes</c> (clé normalisée en <c>HKCU\Software\Classes\…</c>) à rejouer à la première ouverture de session.</summary>
    public List<RegistryOperation> UserClassesOperations { get; } = new();

    /// <summary>Ruches à charger, dans l'ordre de <see cref="OfflineHiveKind"/>.</summary>
    public List<OfflineHiveKind> Hives { get; } = new();

    /// <summary>Problèmes rencontrés (erreurs et informations), dans l'ordre des opérations.</summary>
    public List<ValidationIssue> Issues { get; } = new();

    /// <summary>Vrai si au moins un problème est une erreur.</summary>
    public bool HasErrors => Issues.Any(i => i.Severity == IssueSeverity.Error);
}

/// <summary>
/// Traduit des clés « en ligne » (telles qu'on les écrit sur un système démarré) vers les ruches d'une image montée,
/// chargées sous <c>HKLM\NTLIKE_*</c> (<see cref="OfflineHives"/>) :
/// <list type="bullet">
/// <item><c>HKLM\SOFTWARE\…</c> → <c>HKLM\NTLIKE_SOFTWARE\…</c> ; <c>HKCR\…</c> → <c>HKLM\NTLIKE_SOFTWARE\Classes\…</c>.</item>
/// <item><c>HKLM\SYSTEM\CurrentControlSet\…</c> → <c>HKLM\NTLIKE_SYSTEM\{ControlSet}\…</c> (jeton résolu à l'exécution) ;
/// <c>ControlSet00N</c> explicite conservé (information) ; autres sous-clés (Setup, Select…) → <c>HKLM\NTLIKE_SYSTEM\…</c>.</item>
/// <item><c>HKCU\…</c> → profil par défaut (<c>Users\Default\NTUSER.DAT</c>, <c>HKLM\NTLIKE_DEFAULTUSER\…</c>), sauf
/// <c>HKCU\Software\Classes\…</c> (UsrClass.dat) → script de première ouverture de session.</item>
/// <item><c>HKU\.DEFAULT\…</c> (ou <c>HKU\S-1-5-18</c>) → ruche DEFAULT (<c>HKLM\NTLIKE_DEFAULT\…</c>).</item>
/// <item>SAM, SECURITY, COMPONENTS, DRIVERS et ELAM → <c>HKLM\NTLIKE_SAM\…</c>, etc., avec un avertissement.</item>
/// <item>HARDWARE, BCD, HKCC, autres profils et racines inconnues, absents d'une image → erreur.</item>
/// </list>
/// Racines courtes ou longues, insensibles à la casse ; préfixes <c>Computer\</c>, <c>Ordinateur\</c>, <c>Registry::</c> et
/// suffixe <c>:</c> (lecteur PowerShell) acceptés ; séparateurs en début et fin ignorés.
/// </summary>
public static partial class OfflineRegistryTranslator
{
    private static readonly (string Short, string Long)[] Roots =
    [
        ("HKLM", "HKEY_LOCAL_MACHINE"),
        ("HKCU", "HKEY_CURRENT_USER"),
        ("HKCR", "HKEY_CLASSES_ROOT"),
        ("HKU", "HKEY_USERS"),
        ("HKCC", "HKEY_CURRENT_CONFIG"),
    ];

    private static readonly string[] EssentialSoftwareKeys =
    [
        "Classes", @"Classes\CLSID", @"Classes\WOW6432Node", @"Classes\WOW6432Node\CLSID", "Microsoft", "Policies", "WOW6432Node", @"WOW6432Node\Microsoft", @"Microsoft\Windows",
        @"Microsoft\Windows\CurrentVersion", @"Microsoft\Windows NT", @"Microsoft\Windows NT\CurrentVersion", @"Policies\Microsoft",
    ];

    private static readonly string[] EssentialSystemKeys =
    [
        OfflineHives.ControlSetToken, OfflineHives.ControlSetToken + @"\Services", OfflineHives.ControlSetToken + @"\Control",
        OfflineHives.ControlSetToken + @"\Enum", OfflineHives.ControlSetToken + @"\Hardware Profiles", "Select", "Setup", "MountedDevices", "DriverDatabase",
    ];

    private static readonly string[] EssentialUserKeys =
    [
        "Software", @"Software\Microsoft", @"Software\Microsoft\Windows", @"Software\Microsoft\Windows\CurrentVersion", @"Software\Policies",
        "Control Panel", "Environment",
    ];

    private static readonly string[] EssentialUserClassesKeys = [@"Software\Classes", @"Software\Classes\CLSID"];

    /// <summary>Ruches protégées : modifiables hors ligne, mais Windows les gère seul.</summary>
    private static readonly Dictionary<string, OfflineHiveKind> ProtectedMachineHives = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SAM"] = OfflineHiveKind.Sam,
        ["SECURITY"] = OfflineHiveKind.Security,
        ["COMPONENTS"] = OfflineHiveKind.Components,
        ["DRIVERS"] = OfflineHiveKind.Drivers,
        ["ELAM"] = OfflineHiveKind.Elam,
    };

    /// <summary>Ruches construites au démarrage ou stockées ailleurs que dans l'image.</summary>
    private static readonly string[] UnsupportedMachineHives = ["HARDWARE", "BCD00000000", "SCHEMA"];

    /// <summary>
    /// Traduit une clé. <paramref name="scope"/> distingue les ruches d'une autre image (ex. <c>PE</c> pour boot.wim :
    /// <c>HKLM\NTLIKE_PE_SYSTEM</c>). Si <paramref name="forwardSlashIsSeparator"/> est vrai (saisie), <c>/</c>
    /// sépare une clé écrite sans aucun <c>\</c> ; sinon c'est un caractère du nom (<c>…\Ciphers\RC4 128/128</c>).
    /// </summary>
    public static RegistryKeyTranslation TranslateKey(string key, string? scope = null, bool forwardSlashIsSeparator = true)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!TryParse(key, forwardSlashIsSeparator, out var root, out var segments, out var parseError))
        {
            return Unsupported(key, null, RegistryIssueCodes.InvalidKey, parseError);
        }

        var normalized = Join(root, segments);
        switch (root)
        {
            case "HKLM":
                return TranslateMachine(key, normalized, segments, scope);

            case "HKCU":
                if (segments.Length >= 2
                    && segments[0].Equals("Software", StringComparison.OrdinalIgnoreCase)
                    && segments[1].Equals("Classes", StringComparison.OrdinalIgnoreCase))
                {
                    return new RegistryKeyTranslation
                    {
                        SourceKey = key,
                        NormalizedKey = normalized,
                        Destination = RegistryKeyDestination.UserClassesAtFirstLogon,
                        UserRelativeKey = string.Join('\\', segments),
                    };
                }

                return Offline(key, normalized, OfflineHiveKind.DefaultUser, segments, scope);

            case "HKCR":
                return Offline(key, normalized, OfflineHiveKind.Software, ["Classes", .. segments], scope);

            case "HKU":
                if (segments.Length == 0)
                {
                    return Unsupported(key, normalized, RegistryIssueCodes.InvalidKey, "HKU seul ne désigne aucune ruche.", UsersDetail);
                }

                if (segments[0].Equals(".DEFAULT", StringComparison.OrdinalIgnoreCase) || segments[0].Equals("S-1-5-18", StringComparison.Ordinal))
                {
                    return Offline(key, normalized, OfflineHiveKind.Default, segments[1..], scope);
                }

                return Unsupported(
                    key,
                    normalized,
                    RegistryIssueCodes.UnsupportedHive,
                    "ce profil n'existe pas dans l'image.",
                    UsersDetail);

            case "HKCC":
                return Unsupported(key, normalized, RegistryIssueCodes.UnsupportedHive, "HKCC est construit au démarrage de Windows.");

            default:
                return Unsupported(key, normalized, RegistryIssueCodes.InvalidKey, "racine inconnue (HKLM, HKCU, HKCR ou HKU).");
        }
    }

    /// <summary>Traduit un lot d'opérations, dans l'ordre (aucune opération d'origine n'est modifiée).</summary>
    public static RegistryTranslation Translate(IEnumerable<RegistryOperation> operations, string? scope = null, bool forwardSlashIsSeparator = true)
    {
        ArgumentNullException.ThrowIfNull(operations);
        var result = new RegistryTranslation();
        var hives = new SortedSet<OfflineHiveKind>();
        foreach (var operation in operations)
        {
            ArgumentNullException.ThrowIfNull(operation);
            var translation = TranslateKey(operation.Key, scope, forwardSlashIsSeparator);
            if (translation.Issue is { } issue)
            {
                result.Issues.Add(issue);
            }

            if (operation.Kind == RegistryOperationKind.DeleteKey && IsEssentialKey(translation))
            {
                var root = translation.HiveRelativeKey is { Length: 0 };
                result.Issues.Add(new ValidationIssue(
                    root ? IssueSeverity.Error : IssueSeverity.Warning,
                    root ? RegistryIssueCodes.InvalidOperation : RegistryIssueCodes.EssentialKeyDeleted,
                    root
                        ? $"La racine d'une ruche ne peut pas être supprimée : {ShortText.Path(translation.NormalizedKey, 60)}"
                        : $"Suppression d'une clé essentielle : {ShortText.Path(translation.NormalizedKey, 70)}")
                {
                    Detail = root ? null : "Windows ne démarrera probablement plus sans cette clé.",
                });
                if (root)
                {
                    continue;
                }
            }

            switch (translation.Destination)
            {
                case RegistryKeyDestination.OfflineHive:
                    result.OfflineOperations.Add(WithKey(operation, translation.OfflineKey!));
                    hives.Add(translation.Hive!.Value);
                    break;
                case RegistryKeyDestination.UserClassesAtFirstLogon:
                    result.UserClassesOperations.Add(WithKey(operation, translation.NormalizedKey!));
                    break;
            }
        }

        result.Hives.AddRange(hives);
        return result;
    }

    /// <summary>Vrai si la clé désigne <c>HKCU\Software\Classes</c> (ou une sous-clé) : appliquée à la première ouverture de session.</summary>
    public static bool IsUserClassesKey(string key) =>
        TranslateKey(key).Destination == RegistryKeyDestination.UserClassesAtFirstLogon;

    /// <summary>
    /// Vrai si la clé est la racine d'une ruche ou l'une de ses clés structurantes (<c>Microsoft\Windows</c>, jeu de contrôle,
    /// <c>Services</c>, <c>Software\Classes</c>…). Supprimer la racine est impossible ; supprimer une clé structurante est signalé.
    /// </summary>
    public static bool IsEssentialKey(RegistryKeyTranslation translation)
    {
        ArgumentNullException.ThrowIfNull(translation);
        switch (translation.Destination)
        {
            case RegistryKeyDestination.OfflineHive:
                var relative = translation.HiveRelativeKey ?? string.Empty;
                if (relative.Length == 0)
                {
                    return true;
                }

                var essential = translation.Hive switch
                {
                    OfflineHiveKind.Software => EssentialSoftwareKeys,
                    OfflineHiveKind.System => EssentialSystemKeys,
                    OfflineHiveKind.Default or OfflineHiveKind.DefaultUser => EssentialUserKeys,
                    _ => [],
                };
                var generic = ExplicitControlSetPrefix().Replace(relative, OfflineHives.ControlSetToken);
                return essential.Any(k => k.Equals(generic, StringComparison.OrdinalIgnoreCase));

            case RegistryKeyDestination.UserClassesAtFirstLogon:
                return EssentialUserClassesKeys.Any(k => k.Equals(translation.UserRelativeKey, StringComparison.OrdinalIgnoreCase));

            default:
                return false;
        }
    }

    /// <summary>
    /// Pour une clé déjà traduite (<c>HKLM\NTLIKE_[PORTÉE_]RUCHE\…</c>, jeu de contrôle résolu ou non) : vrai si c'est la
    /// racine d'une ruche chargée ou l'une de ses clés structurantes (mêmes listes que <see cref="IsEssentialKey"/>).
    /// Faux pour une clé hors des montages.
    /// </summary>
    public static bool IsEssentialMountedKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var parts = key.Trim().Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2
            || !(parts[0].Equals("HKLM", StringComparison.OrdinalIgnoreCase) || parts[0].Equals("HKEY_LOCAL_MACHINE", StringComparison.OrdinalIgnoreCase))
            || !parts[1].StartsWith(OfflineHives.MountPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (parts.Length == 2)
        {
            return true;
        }

        var mount = parts[1].ToUpperInvariant();
        OfflineHiveKind? hive = null;
        foreach (var kind in Enum.GetValues<OfflineHiveKind>())
        {
            var suffix = "_" + kind.ToString().ToUpperInvariant();
            if (mount.EndsWith(suffix, StringComparison.Ordinal) && (hive is null || suffix.Length > hive.Value.ToString().Length + 1))
            {
                hive = kind;
            }
        }

        var essential = hive switch
        {
            OfflineHiveKind.Software => EssentialSoftwareKeys,
            OfflineHiveKind.System => EssentialSystemKeys,
            OfflineHiveKind.Default or OfflineHiveKind.DefaultUser => EssentialUserKeys,
            _ => [],
        };
        var generic = ExplicitControlSetPrefix().Replace(string.Join('\\', parts[2..]), OfflineHives.ControlSetToken);
        return essential.Any(k => k.Equals(generic, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Vrai si la clé est la racine d'une ruche chargée par NTLike (<c>HKLM\NTLIKE_SOFTWARE</c>) : elle ne peut pas être
    /// supprimée, seulement déchargée.
    /// </summary>
    public static bool IsMountedRoot(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return key.Trim().Split('\\', StringSplitOptions.RemoveEmptyEntries) is [var root, var mount]
            && (root.Equals("HKLM", StringComparison.OrdinalIgnoreCase) || root.Equals("HKEY_LOCAL_MACHINE", StringComparison.OrdinalIgnoreCase))
            && mount.StartsWith(OfflineHives.MountPrefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Clé en ligne normalisée (racine courte), ou null si la clé est invalide.</summary>
    public static string? NormalizeKey(string key, bool forwardSlashIsSeparator = true) =>
        TryParse(key, forwardSlashIsSeparator, out var root, out var segments, out _) ? Join(root, segments) : null;

    /// <summary>Copie d'une opération avec une autre clé.</summary>
    public static RegistryOperation WithKey(RegistryOperation operation, string key)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(key);
        return operation.CopyWithKey(key);
    }

    private static RegistryKeyTranslation TranslateMachine(string key, string normalized, string[] segments, string? scope)
    {
        if (segments.Length == 0)
        {
            return Unsupported(key, normalized, RegistryIssueCodes.InvalidKey, "HKLM seul ne désigne aucune ruche.");
        }

        var hive = segments[0];
        if (hive.Equals("SOFTWARE", StringComparison.OrdinalIgnoreCase))
        {
            var rest = segments[1..];
            if (rest.Length > 1 && rest[0].Equals("WOW6432Node", StringComparison.OrdinalIgnoreCase) && rest[1].Equals("Classes", StringComparison.OrdinalIgnoreCase))
            {
                // Lien du registre vers Classes\WOW6432Node du système démarré : suivi dans une ruche chargée, il quitterait l'image.
                (rest[0], rest[1]) = ("Classes", "WOW6432Node");
            }

            return Offline(key, normalized, OfflineHiveKind.Software, rest, scope);
        }

        if (hive.Equals("SYSTEM", StringComparison.OrdinalIgnoreCase))
        {
            var rest = segments[1..];
            ValidationIssue? info = null;
            if (rest.Length > 0)
            {
                if (rest[0].Equals("CurrentControlSet", StringComparison.OrdinalIgnoreCase)
                    || rest[0].Equals(OfflineHives.ControlSetToken, StringComparison.OrdinalIgnoreCase))
                {
                    rest = [OfflineHives.ControlSetToken, .. rest[1..]];
                }
                else if (ExplicitControlSet().IsMatch(rest[0]))
                {
                    info = new ValidationIssue(
                        IssueSeverity.Info,
                        RegistryIssueCodes.ExplicitControlSet,
                        $"Clé écrite dans {rest[0]} seulement, pas dans le jeu de contrôle actif.")
                    {
                        Detail = $"{normalized} : HKLM\\SYSTEM\\CurrentControlSet désigne le jeu actif de l'image (Select\\Current).",
                    };
                }
            }

            var translation = Offline(key, normalized, OfflineHiveKind.System, rest, scope);
            return info is null ? translation : WithIssue(translation, info);
        }

        if (ProtectedMachineHives.TryGetValue(hive, out var protectedHive))
        {
            return WithIssue(Offline(key, normalized, protectedHive, segments[1..], scope), new ValidationIssue(
                IssueSeverity.Warning,
                RegistryIssueCodes.ProtectedHive,
                $"Écriture dans la ruche {hive.ToUpperInvariant()}, gérée par Windows.")
            {
                Detail = $"{normalized} : comptes, droits, magasin de composants ou pilotes ; une donnée incorrecte empêche Windows de démarrer.",
            });
        }

        if (UnsupportedMachineHives.Any(h => h.Equals(hive, StringComparison.OrdinalIgnoreCase)))
        {
            return Unsupported(key, normalized, RegistryIssueCodes.UnsupportedHive, $"HKLM\\{hive.ToUpperInvariant()} n'existe pas dans une image.");
        }

        if (hive.StartsWith(OfflineHives.MountPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return Unsupported(key, normalized, RegistryIssueCodes.InvalidKey, "nom réservé au montage de NTLike.", "Indiquez la clé du système démarré (HKLM\\SOFTWARE\\…) : elle est traduite vers l'image.");
        }

        return Unsupported(key, normalized, RegistryIssueCodes.InvalidKey, $"HKLM\\{ShortText.Cut(hive, 24)} n'est pas une ruche de Windows.");
    }

    private static RegistryKeyTranslation Offline(string key, string normalized, OfflineHiveKind hive, string[] rest, string? scope)
    {
        var root = OfflineHives.MountedRoot(hive, scope);
        return new RegistryKeyTranslation
        {
            SourceKey = key,
            NormalizedKey = normalized,
            Destination = RegistryKeyDestination.OfflineHive,
            Hive = hive,
            OfflineKey = rest.Length == 0 ? root : root + "\\" + string.Join('\\', rest),
            HiveRelativeKey = string.Join('\\', rest),
        };
    }

    private static RegistryKeyTranslation WithIssue(RegistryKeyTranslation translation, ValidationIssue issue) => new()
    {
        SourceKey = translation.SourceKey,
        NormalizedKey = translation.NormalizedKey,
        Destination = translation.Destination,
        Hive = translation.Hive,
        OfflineKey = translation.OfflineKey,
        HiveRelativeKey = translation.HiveRelativeKey,
        Issue = issue,
    };

    private const string UsersDetail = "HKU\\.DEFAULT est le compte SYSTEM ; HKCU est le profil par défaut des nouveaux utilisateurs.";

    private static RegistryKeyTranslation Unsupported(string key, string? normalized, string code, string reason, string? detail = null) => new()
    {
        SourceKey = key,
        NormalizedKey = normalized,
        Destination = RegistryKeyDestination.Unsupported,
        Issue = new ValidationIssue(IssueSeverity.Error, code, $"Clé {ShortText.Path(key, 48)} : {reason}") { Detail = detail is null ? key : $"{key}. {detail}" },
    };

    private static bool TryParse(string key, bool forwardSlashIsSeparator, out string root, out string[] segments, out string error)
    {
        root = string.Empty;
        segments = [];
        var text = key.Trim();
        if (forwardSlashIsSeparator && !text.Contains('\\', StringComparison.Ordinal))
        {
            text = text.Replace('/', '\\');
        }

        if (text.StartsWith("Registry::", StringComparison.OrdinalIgnoreCase))
        {
            text = text["Registry::".Length..];
        }

        foreach (var prefix in new[] { @"Computer\", @"Ordinateur\" })
        {
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                text = text[prefix.Length..];
                break;
            }
        }

        var parts = text.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            error = "clé vide.";
            return false;
        }

        var first = parts[0].TrimEnd(':');
        foreach (var (shortName, longName) in Roots)
        {
            if (first.Equals(shortName, StringComparison.OrdinalIgnoreCase) || first.Equals(longName, StringComparison.OrdinalIgnoreCase))
            {
                root = shortName;
                segments = parts[1..];
                if (segments.Any(s => s.Any(char.IsControl)))
                {
                    error = "caractère de contrôle dans le nom de clé.";
                    return false;
                }

                error = string.Empty;
                return true;
            }
        }

        error = "racine inconnue (HKLM, HKCU, HKCR ou HKU).";
        return false;
    }

    private static string Join(string root, string[] segments) => segments.Length == 0 ? root : root + "\\" + string.Join('\\', segments);

    [GeneratedRegex("^ControlSet[0-9]{3}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitControlSet();

    [GeneratedRegex(@"^ControlSet[0-9]{3}(?=\\|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitControlSetPrefix();
}

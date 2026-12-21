using System.Text.RegularExpressions;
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
/// <item>SAM, SECURITY, HARDWARE, COMPONENTS, DRIVERS, BCD, HKCC, autres profils et racines inconnues → erreur.</item>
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
        "Classes", @"Classes\CLSID", "Microsoft", "Policies", "WOW6432Node", @"WOW6432Node\Microsoft", @"Microsoft\Windows",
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

    private static readonly string[] UnsupportedMachineHives = ["SAM", "SECURITY", "HARDWARE", "COMPONENTS", "DRIVERS", "BCD00000000", "SCHEMA", "ELAM"];

    /// <summary>
    /// Traduit une clé. <paramref name="scope"/> distingue les ruches d'une autre image (ex. <c>PE</c> pour boot.wim :
    /// <c>HKLM\NTLIKE_PE_SYSTEM</c>). Si <paramref name="forwardSlashIsSeparator"/> est vrai, <c>/</c> est un séparateur
    /// (saisie dans un preset) ; sinon c'est un caractère du nom de clé (fichiers .reg, ex. <c>…\Content Type\text/xml</c>).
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
                    return Unsupported(key, normalized, RegistryIssueCodes.InvalidKey, "HKEY_USERS seul ne désigne aucune ruche : précisez .DEFAULT, ou utilisez HKCU pour le profil par défaut des nouveaux utilisateurs.");
                }

                if (segments[0].Equals(".DEFAULT", StringComparison.OrdinalIgnoreCase) || segments[0].Equals("S-1-5-18", StringComparison.Ordinal))
                {
                    return Offline(key, normalized, OfflineHiveKind.Default, segments[1..], scope);
                }

                return Unsupported(
                    key,
                    normalized,
                    RegistryIssueCodes.UnsupportedHive,
                    $"HKEY_USERS\\{segments[0]} n'existe pas hors ligne : seule la ruche .DEFAULT (compte SYSTEM) est disponible ; utilisez HKCU pour le profil par défaut des nouveaux utilisateurs.");

            case "HKCC":
                return Unsupported(key, normalized, RegistryIssueCodes.UnsupportedHive, "HKEY_CURRENT_CONFIG est construit au démarrage et n'existe pas hors ligne.");

            default:
                return Unsupported(key, normalized, RegistryIssueCodes.InvalidKey, $"racine de registre inconnue « {root} ».");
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
                result.Issues.Add(new ValidationIssue(
                    IssueSeverity.Error,
                    RegistryIssueCodes.InvalidOperation,
                    $"Suppression de la clé « {translation.NormalizedKey} » refusée : c'est une clé essentielle de la ruche (sa suppression rendrait l'image inutilisable)."));
                continue;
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
    /// <c>Services</c>, <c>Software\Classes</c>…) : sa suppression est toujours refusée.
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
    /// Filet de sécurité de l'écriture native : la suppression de ces clés est refusée. Faux pour une clé hors des montages.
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

    /// <summary>Clé en ligne normalisée (racine courte), ou null si la clé est invalide.</summary>
    public static string? NormalizeKey(string key, bool forwardSlashIsSeparator = true) =>
        TryParse(key, forwardSlashIsSeparator, out var root, out var segments, out _) ? Join(root, segments) : null;

    /// <summary>Copie d'une opération avec une autre clé.</summary>
    public static RegistryOperation WithKey(RegistryOperation operation, string key)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(key);
        return new RegistryOperation
        {
            Kind = operation.Kind,
            Key = key,
            Name = operation.Name,
            Type = operation.Type,
            Data = operation.Data,
            Comment = operation.Comment,
            OnlyIfKeyExists = operation.OnlyIfKeyExists,
        };
    }

    private static RegistryKeyTranslation TranslateMachine(string key, string normalized, string[] segments, string? scope)
    {
        if (segments.Length == 0)
        {
            return Unsupported(key, normalized, RegistryIssueCodes.InvalidKey, "HKEY_LOCAL_MACHINE seul ne désigne aucune ruche : précisez SOFTWARE ou SYSTEM.");
        }

        var hive = segments[0];
        if (hive.Equals("SOFTWARE", StringComparison.OrdinalIgnoreCase))
        {
            return Offline(key, normalized, OfflineHiveKind.Software, segments[1..], scope);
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
                        $"La clé « {normalized} » cible explicitement {rest[0]} : conservée telle quelle, mais le jeu de contrôle actif d'une image capturée peut différer ; préférez HKLM\\SYSTEM\\CurrentControlSet (résolu d'après Select\\Current).");
                }
            }

            var translation = Offline(key, normalized, OfflineHiveKind.System, rest, scope);
            return info is null ? translation : new RegistryKeyTranslation
            {
                SourceKey = translation.SourceKey,
                NormalizedKey = translation.NormalizedKey,
                Destination = translation.Destination,
                Hive = translation.Hive,
                OfflineKey = translation.OfflineKey,
                HiveRelativeKey = translation.HiveRelativeKey,
                Issue = info,
            };
        }

        if (UnsupportedMachineHives.Any(h => h.Equals(hive, StringComparison.OrdinalIgnoreCase)))
        {
            return Unsupported(key, normalized, RegistryIssueCodes.UnsupportedHive, $"la ruche HKEY_LOCAL_MACHINE\\{hive.ToUpperInvariant()} ne peut pas être modifiée hors ligne par NTLike (seules SOFTWARE et SYSTEM sont prises en charge).");
        }

        if (hive.StartsWith(OfflineHives.MountPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return Unsupported(key, normalized, RegistryIssueCodes.InvalidKey, $"la clé « {normalized} » est déjà une clé de montage NTLike : indiquez le chemin « en ligne » (ex. HKLM\\SOFTWARE\\…), il est traduit automatiquement.");
        }

        return Unsupported(key, normalized, RegistryIssueCodes.InvalidKey, $"HKEY_LOCAL_MACHINE\\{hive} n'est pas une ruche connue (attendu : SOFTWARE ou SYSTEM).");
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

    private static RegistryKeyTranslation Unsupported(string key, string? normalized, string code, string reason) => new()
    {
        SourceKey = key,
        NormalizedKey = normalized,
        Destination = RegistryKeyDestination.Unsupported,
        Issue = new ValidationIssue(IssueSeverity.Error, code, $"Clé de registre « {key} » refusée : {reason}"),
    };

    private static bool TryParse(string key, bool forwardSlashIsSeparator, out string root, out string[] segments, out string error)
    {
        root = string.Empty;
        segments = [];
        var text = key.Trim();
        if (forwardSlashIsSeparator)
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

        error = $"racine de registre inconnue « {parts[0]} » (attendu : HKLM, HKCU, HKCR, HKU ou leur forme longue).";
        return false;
    }

    private static string Join(string root, string[] segments) => segments.Length == 0 ? root : root + "\\" + string.Join('\\', segments);

    [GeneratedRegex("^ControlSet[0-9]{3}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitControlSet();

    [GeneratedRegex(@"^ControlSet[0-9]{3}(?=\\|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitControlSetPrefix();
}

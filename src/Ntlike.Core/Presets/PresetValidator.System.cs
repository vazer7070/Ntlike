using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Files;
using Ntlike.Core.Registry;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    /// <summary>Réglages du catalogue qui affaiblissent la sécurité.</summary>
    internal static readonly (string Id, string Consequence)[] RiskyTweaks =
    [
        ("security.disable-uac", "tout programme obtient les droits administrateur sans confirmation"),
        ("security.disable-smartscreen", "les fichiers et sites malveillants connus ne sont plus bloqués"),
    ];

    /// <summary>Services dont la désactivation casse une fonction importante de Windows.</summary>
    internal static readonly (string Name, string Function)[] CriticalServices =
    [
        ("wuauserv", "Windows Update"),
        ("UsoSvc", "orchestration de Windows Update"),
        ("WaaSMedicSvc", "réparation de Windows Update"),
        ("BITS", "transferts en arrière-plan (Windows Update, Store)"),
        ("DoSvc", "optimisation de la distribution (Windows Update)"),
        ("InstallService", "installation des applications du Microsoft Store"),
        ("WpnService", "notifications système"),
        ("WpnUserService", "notifications des utilisateurs"),
        ("VSS", "clichés instantanés (points de restauration, sauvegardes)"),
        ("defragsvc", "optimisation des lecteurs (TRIM des SSD)"),
        ("TermService", "Bureau à distance"),
        ("SessionEnv", "configuration du Bureau à distance"),
        ("UmRdpService", "redirection de périphériques du Bureau à distance"),
        ("TabletInputService", "clavier tactile et écriture manuscrite"),
        ("WbioSrvc", "biométrie (Windows Hello)"),
        ("FrameServer", "caméras (Windows Hello, visioconférence)"),
        ("SCardSvr", "cartes à puce"),
        ("bthserv", "Bluetooth"),
        ("BTAGService", "audio Bluetooth"),
        ("BthAvctpSvc", "contrôle audio et vidéo Bluetooth"),
        ("Sense", "Microsoft Defender pour point de terminaison"),
        ("WinDefend", "antivirus Microsoft Defender"),
        ("WdNisSvc", "inspection réseau de Microsoft Defender"),
        ("WdFilter", "pilote de filtrage de Microsoft Defender"),
        ("WdNisDrv", "pilote d'inspection réseau de Microsoft Defender"),
        ("WdBoot", "pilote de démarrage de Microsoft Defender"),
    ];

    private static readonly string[] RemoteDesktopServices = ["TermService", "SessionEnv", "UmRdpService"];

    [GeneratedRegex(@"^[a-z]{2,3}(-[a-z]{4})?(-([a-z]{2}|[0-9]{3}))?([-_][a-z0-9]{4,8})?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LanguageTag();

    [GeneratedRegex(@"^[0-9a-f]{4}:([0-9a-f]{8}|\{[0-9a-f-]{36}\}\{[0-9a-f-]{36}\})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KeyboardLayout();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9 .()+\-_]{0,62}$", RegexOptions.CultureInvariant)]
    private static partial Regex WindowsTimeZone();

    [GeneratedRegex(@"^[a-z0-9]+(-[a-z0-9]+)*(\.[a-z0-9]+(-[a-z0-9]+)*)+$", RegexOptions.CultureInvariant)]
    private static partial Regex TweakId();

    [GeneratedRegex(@"^ControlSet\d{3}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ControlSetName();

    /// <summary>Vrai si <paramref name="value"/> a la forme d'une langue Windows (ex. <c>fr-FR</c>, <c>sr-Latn-RS</c>, <c>ca-ES-valencia</c>).</summary>
    internal static bool IsLanguageTag(string value) => LanguageTag().IsMatch(value.Trim());

    /// <summary>Vrai si <paramref name="value"/> est une liste de dispositions de clavier (<c>040c:0000040c;0409:00000409</c> ou <c>fr-FR</c>).</summary>
    internal static bool IsInputLocale(string value) =>
        value.Split(';').All(entry => KeyboardLayout().IsMatch(entry.Trim()) || LanguageTag().IsMatch(entry.Trim()));

    /// <summary>Vrai si <paramref name="value"/> a la forme d'un identifiant de fuseau horaire Windows (ex. <c>Romance Standard Time</c>).</summary>
    internal static bool IsWindowsTimeZone(string value) => WindowsTimeZone().IsMatch(value.Trim());

    private sealed partial class Checker
    {
        private void CheckRegistry()
        {
            if (P.Registry is not { } registry)
            {
                return;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (i, tweak) in Items(registry.Tweaks))
            {
                var path = Index("registry.tweaks", i);
                if (!Has(tweak))
                {
                    Error("NTL-REG-101", path, "Identifiant de réglage vide.");
                    continue;
                }

                var id = tweak.Trim();
                if (!seen.Add(id))
                {
                    Warning("NTL-REG-104", path, $"Le réglage {Show(id)} figure plusieurs fois.");
                    continue;
                }

                if (Context.IsKnownTweak is { } isKnown)
                {
                    if (!isKnown(id))
                    {
                        Error("NTL-REG-102", path, $"Réglage inconnu : {Show(id)}");
                        continue;
                    }
                }
                else if (!TweakId().IsMatch(id))
                {
                    Warning("NTL-REG-103", path, $"Identifiant de réglage inhabituel : {Show(id)}");
                }

                foreach (var (riskyId, consequence) in RiskyTweaks)
                {
                    if (string.Equals(id, riskyId, StringComparison.OrdinalIgnoreCase))
                    {
                        Warning("NTL-REG-110", path, $"Réglage {Brief(id)} : {consequence}.");
                    }
                }

                if (string.Equals(id, "oobe.bypass-nro", StringComparison.OrdinalIgnoreCase) && Build >= 26200)
                {
                    WarningDetailed(
                        "NTL-REG-111",
                        path,
                        "« oobe.bypass-nro » n'est plus fiable sur cette version de Windows.",
                        $"Build {Number(Build.Value)} ; depuis la 26200, un compte local du fichier de réponses (unattend.localAccounts) évite le compte Microsoft.");
                }
            }

            foreach (var (i, file) in Items(registry.RegFiles))
            {
                if (Has(file) && !WinPath.GetExtension(file.Trim()).Equals(".reg", StringComparison.OrdinalIgnoreCase))
                {
                    Warning("NTL-REG-105", Index("registry.regFiles", i), $"Fichier {Show(file)} : extension .reg attendue.");
                }
            }

            foreach (var (i, operation) in Items(registry.Operations))
            {
                CheckRegistryOperation(operation, Index("registry.operations", i));
            }
        }

        private void CheckRegistryOperation(RegistryOperation operation, string path)
        {
            if (!Has(operation.Key))
            {
                Error("NTL-REG-106", path + ".key", "Clé de registre vide.");
                return;
            }

            var segments = operation.Key.Trim().Split('\\', StringSplitOptions.RemoveEmptyEntries);
            var second = segments.Length > 1 ? segments[1] : string.Empty;
            var translation = OfflineRegistryTranslator.TranslateKey(operation.Key);
            if (!translation.IsSupported)
            {
                ErrorDetailed("NTL-REG-107", path + ".key", translation.Issue?.Message ?? $"Clé absente de l'image : {Brief(operation.Key, 60)}", translation.Issue?.Detail);
                return;
            }

            if (translation.Issue is { Code: RegistryIssueCodes.ProtectedHive } protectedHive)
            {
                WarningDetailed("NTL-REG-112", path + ".key", protectedHive.Message, protectedHive.Detail);
            }

            if (operation.Kind == RegistryOperationKind.DeleteKey && OfflineRegistryTranslator.IsEssentialKey(translation))
            {
                if (translation.HiveRelativeKey is { Length: 0 })
                {
                    Error("NTL-REG-114", path + ".key", $"La racine d'une ruche ne peut pas être supprimée : {Brief(operation.Key, 50)}");
                    return;
                }

                WarningDetailed(
                    "NTL-REG-113",
                    path + ".key",
                    $"Suppression d'une clé essentielle : {Brief(operation.Key, 60)}",
                    "Windows ne démarrera probablement plus sans cette clé.");
            }

            if (second.Equals("SYSTEM", StringComparison.OrdinalIgnoreCase) && segments.Length > 2 && ControlSetName().IsMatch(segments[2]))
            {
                // Conservée telle quelle par la planification : utile seulement si ce jeu de contrôle précis est visé.
                WarningDetailed(
                    "NTL-REG-108",
                    path + ".key",
                    $"Clé écrite dans {segments[2]} seulement, pas dans le jeu de contrôle actif.",
                    $"{operation.Key.Trim()} : CurrentControlSet désigne le jeu actif de l'image.");
            }

            if (operation.Kind == RegistryOperationKind.SetValue && RegistryDataProblem(operation.Type, operation.Data) is { } dataProblem)
            {
                Error("NTL-REG-109", path + ".data", $"Valeur {Brief(operation.Name ?? "(par défaut)", 30)} : {dataProblem}.");
            }
        }

        private static string? RegistryDataProblem(RegistryValueType type, string? data)
        {
            var value = data?.Trim() ?? string.Empty;
            switch (type)
            {
                case RegistryValueType.DWord:
                    return value.Length == 0 ? "donnée DWORD manquante"
                        : IsRegistryNumber(value, 8) ? null
                        : "DWORD attendu (0 à 4294967295, ou 0x0 à 0xFFFFFFFF)";
                case RegistryValueType.QWord:
                    return value.Length == 0 ? "donnée QWORD manquante"
                        : IsRegistryNumber(value, 16) ? null
                        : "QWORD attendu (entier positif, ou 0x et 16 chiffres au plus)";
                case RegistryValueType.Binary:
                    var bytes = value.Replace(" ", string.Empty, StringComparison.Ordinal);
                    var valid = bytes.Length == 0
                        || (bytes.Contains(',', StringComparison.Ordinal)
                            ? bytes.Split(',').All(b => b.Length is 1 or 2 && b.All(char.IsAsciiHexDigit))
                            : bytes.Length % 2 == 0 && bytes.All(char.IsAsciiHexDigit));
                    return valid ? null : "octets hexadécimaux attendus (« 01,ff,00 » ou « 01ff00 »)";
                default:
                    return null;
            }
        }

        private static bool IsRegistryNumber(string value, int maxHexDigits)
        {
            if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                var digits = value[2..];
                return digits.Length > 0 && digits.Length <= maxHexDigits
                    && ulong.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _);
            }

            return ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                && (maxHexDigits > 8 || number <= uint.MaxValue);
        }

        private void CheckServices()
        {
            if (P.Services is not { } services)
            {
                return;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var rdpWanted = U?.EnableRemoteDesktop == true
                || P.Registry?.Tweaks?.Any(t => string.Equals(t?.Trim(), "remote.enable-rdp", StringComparison.OrdinalIgnoreCase)) == true;
            foreach (var (i, removal) in Items(services.RemoveDependencies))
            {
                var path = Index("services.removeDependencies", i);
                CheckName(path + ".name", removal.Name);
                foreach (var (j, dependency) in Items(removal.Dependencies))
                {
                    CheckName(Index(path + ".dependencies", j), dependency);
                }
            }

            foreach (var (i, change) in Items(services.Changes))
            {
                var path = Index("services.changes", i);
                if (!CheckName(path + ".name", change.Name))
                {
                    continue;
                }

                var name = change.Name.Trim();

                if (!seen.Add(name))
                {
                    Warning("NTL-SVC-103", path + ".name", $"Service {Brief(name)} modifié plusieurs fois : la dernière modification compte.");
                }

                if (change.StartMode == ServiceStartMode.Disabled)
                {
                    foreach (var (critical, function) in CriticalServices)
                    {
                        if (string.Equals(name, critical, StringComparison.OrdinalIgnoreCase))
                        {
                            Warning("NTL-SVC-104", path + ".startMode", $"Désactiver {critical} coupe : {function}.");
                        }
                    }

                    if (rdpWanted && RemoteDesktopServices.Contains(name, StringComparer.OrdinalIgnoreCase))
                    {
                        Warning("NTL-SVC-106", path + ".startMode", $"Le Bureau à distance ne fonctionnera pas sans le service {Brief(name)}.");
                    }
                }

                if (change.StartMode is ServiceStartMode.Boot or ServiceStartMode.System)
                {
                    Warning(
                        "NTL-SVC-105",
                        path + ".startMode",
                        $"Mode « {CamelCase(change.StartMode.ToString())} » réservé aux pilotes : {Brief(name)} ne démarrera pas.");
                }
            }

            bool CheckName(string path, string? value)
            {
                if (!Has(value))
                {
                    Error("NTL-SVC-101", path, "Nom de service vide.");
                    return false;
                }

                var name = value!.Trim();
                if (name.Length > 256 || name.IndexOfAny(['\\', '/']) >= 0)
                {
                    Error("NTL-SVC-102", path, $"Nom de service invalide : {Show(name)}");
                    return false;
                }

                return true;
            }
        }

        private void CheckSettings()
        {
            if (P.Settings is not { } settings)
            {
                return;
            }

            CheckLanguage(settings.AllIntl, "settings.allIntl", "NTL-DISM-101", "NTL-DISM-105");
            CheckLanguage(settings.SystemLocale, "settings.systemLocale", "NTL-DISM-101", "NTL-DISM-105");
            CheckLanguage(settings.UserLocale, "settings.userLocale", "NTL-DISM-101", "NTL-DISM-105");
            CheckLanguage(settings.UILanguage, "settings.uiLanguage", "NTL-DISM-101", "NTL-DISM-105");
            CheckInputLocale(settings.InputLocale, "settings.inputLocale", "NTL-DISM-102");
            CheckTimeZone(settings.TimeZone, "settings.timeZone", "NTL-DISM-103", "NTL-DISM-106");

            if (Has(settings.Edition) && !settings.Edition.Trim().All(char.IsAsciiLetterOrDigit))
            {
                Error("NTL-DISM-160", "settings.edition", $"Édition invalide : {Brief(settings.Edition)} (identifiant attendu, ex. Professional).");
            }

            if (Has(settings.ProductKey) && !ProductKeyFormat().IsMatch(settings.ProductKey.Trim()))
            {
                Error("NTL-DISM-161", "settings.productKey", "Clé de produit invalide : XXXXX-XXXXX-XXXXX-XXXXX-XXXXX attendu.");
            }

            if (Has(settings.DefaultAppAssociations) && !WinPath.GetExtension(settings.DefaultAppAssociations.Trim()).Equals(".xml", StringComparison.OrdinalIgnoreCase))
            {
                Warning("NTL-DISM-104", "settings.defaultAppAssociations", "Associations d'applications : fichier .xml attendu.");
            }

            if (Has(settings.StartLayout))
            {
                var extension = WinPath.GetExtension(settings.StartLayout.Trim()).ToLowerInvariant();
                var problem = extension switch
                {
                    ".json" when Build is < 22000 => "Windows 10 attend un fichier .xml",
                    ".xml" when Build >= 22000 => "Windows 11 attend un fichier .json",
                    ".json" or ".xml" => null,
                    _ => "fichier .json (Windows 11) ou .xml (Windows 10) attendu",
                };
                if (problem is not null)
                {
                    Warning("NTL-FILE-103", "settings.startLayout", $"Menu Démarrer : {problem}.");
                }
            }

            if (settings.Oem is { } oem)
            {
                if (Has(oem.SupportUrl) && !IsHttpUrl(oem.SupportUrl, out _))
                {
                    Warning("NTL-FILE-104", "settings.oem.supportUrl", $"Adresse du support {Brief(oem.SupportUrl)} : URL http ou https attendue.");
                }

                if (Has(oem.LogoPath) && !WinPath.GetExtension(oem.LogoPath.Trim()).Equals(".bmp", StringComparison.OrdinalIgnoreCase))
                {
                    Warning("NTL-FILE-105", "settings.oem.logoPath", "Logo OEM : image .bmp attendue (120 × 120 pixels).");
                }
            }

            foreach (var (i, file) in Items(settings.Files))
            {
                var path = Index("settings.files", i) + ".destination";
                if (!file.Enabled)
                {
                    continue;
                }

                if (!Has(file.Destination))
                {
                    Error("NTL-FILE-102", path, $"Destination vide pour {Show(file.Source)}");
                }
                else if (DestinationProblem(file.Destination, out var destination) is { } problem)
                {
                    ErrorDetailed("NTL-FILE-102", path, $"Destination : {problem}", $"« {file.Destination.Trim()} » : chemin relatif à la racine de l'image attendu (ex. Windows\\Web\\Wallpaper\\).");
                }
                else if (file.Overwrite && destination is not null && ImageDestinations.IsCritical(destination))
                {
                    WarningDetailed(
                        "NTL-FILE-106",
                        path,
                        $"Emplacement critique de l'image : {ShortText.Path(destination, 80)}",
                        "Ruches, magasin de composants, pilotes ou fichiers d'amorçage : un fichier inadapté rend l'image inutilisable ou bloque ses mises à jour.");
                }

                CheckFileTargets(file, Index("settings.files", i) + ".targets");
            }
        }

        private void CheckFileTargets(FileCopy file, string path)
        {
            var name = Brief(WinPath.GetFileName((file.Source ?? string.Empty).Trim()), 40);
            if ((file.Targets & ImageTargets.All) == ImageTargets.None)
            {
                Error("NTL-FILE-107", path, $"{name} n'est copié dans aucune image.");
                return;
            }

            var ignored = new List<string>();
            if (file.Targets.HasFlag(ImageTargets.WinRE) && !ProcessesWinRE)
            {
                ignored.Add("WinRE");
            }

            if (file.Targets.HasFlag(ImageTargets.BootWinPE) && !ProcessesBootWinPE)
            {
                ignored.Add("Windows PE");
            }

            if (file.Targets.HasFlag(ImageTargets.BootSetup) && !ProcessesBootSetup)
            {
                ignored.Add("programme d'installation");
            }

            if (ignored.Count > 0)
            {
                WarningDetailed(
                    "NTL-FILE-108",
                    path,
                    $"{name} ne sera pas copié dans : {string.Join(", ", ignored)}.",
                    "Images non traitées : page « Images de démarrage ».");
            }
        }

        /// <summary>
        /// Problème d'une destination dans l'image, ou null ; <paramref name="destination"/> reçoit le chemin normalisé (null si un
        /// jeton empêche de le connaître).
        /// </summary>
        private static string? DestinationProblem(string value, out string? destination)
        {
            destination = null;
            if (value.Contains('{'))
            {
                return ImageRelativePathProblem(value);
            }

            destination = ImageDestinations.TryNormalize(value, mountDirectory: null, out var error);
            return error;
        }

        private void CheckLanguage(string? value, string path, string formatCode, string unknownCode)
        {
            if (value is null)
            {
                return;
            }

            if (!Has(value) || !IsLanguageTag(value))
            {
                Error(formatCode, path, $"Langue invalide : {Show(value)} (ex. fr-FR).");
            }
            else if (Context.IsKnownLocale is { } isKnown && !isKnown(value.Trim()))
            {
                Warning(unknownCode, path, $"Langue {Show(value)} inconnue du catalogue.");
            }
        }

        private void CheckInputLocale(string? value, string path, string code)
        {
            if (value is not null && (!Has(value) || !IsInputLocale(value)))
            {
                ErrorDetailed(
                    code,
                    path,
                    $"Clavier invalide : {Show(value)} (ex. 040c:0000040c ou fr-FR).",
                    "Plusieurs claviers sont séparés par des points-virgules.");
            }
        }

        private void CheckTimeZone(string? value, string path, string formatCode, string unknownCode)
        {
            if (value is null)
            {
                return;
            }

            if (Has(value) && value.Contains('/', StringComparison.Ordinal))
            {
                Error(formatCode, path, $"Fuseau horaire {Brief(value)} : nom Windows attendu (ex. Romance Standard Time).");
            }
            else if (!Has(value) || !IsWindowsTimeZone(value))
            {
                Error(formatCode, path, $"Fuseau horaire {Brief(value)} : nom Windows attendu (ex. Romance Standard Time).");
            }
            else if (Context.IsKnownTimeZone is { } isKnown && !isKnown(value.Trim()))
            {
                Warning(unknownCode, path, $"Fuseau horaire inconnu : {Show(value)}");
            }
        }

        private static bool IsHttpUrl(string value, out Uri? uri) =>
            Uri.TryCreate(value.Trim(), UriKind.Absolute, out uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && uri.Host.Length > 0;
    }
}

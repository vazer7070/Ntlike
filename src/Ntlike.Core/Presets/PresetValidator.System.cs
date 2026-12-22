using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Registry;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    /// <summary>Réglages du catalogue qui affaiblissent la sécurité.</summary>
    internal static readonly (string Id, string Consequence)[] RiskyTweaks =
    [
        ("security.disable-uac", "le contrôle de compte d'utilisateur est désactivé : tout programme s'exécute avec les droits administrateur"),
        ("security.disable-smartscreen", "SmartScreen ne bloque plus les fichiers et sites malveillants connus"),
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

    [GeneratedRegex(@"^[a-z]{2,3}(-[a-z]{4})?(-([a-z]{2}|[0-9]{3}))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LanguageTag();

    [GeneratedRegex(@"^[0-9a-f]{4}:([0-9a-f]{8}|\{[0-9a-f-]{36}\}\{[0-9a-f-]{36}\})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KeyboardLayout();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9 .()+\-_]{0,62}$", RegexOptions.CultureInvariant)]
    private static partial Regex WindowsTimeZone();

    [GeneratedRegex(@"^[a-z0-9]+(-[a-z0-9]+)*(\.[a-z0-9]+(-[a-z0-9]+)*)+$", RegexOptions.CultureInvariant)]
    private static partial Regex TweakId();

    [GeneratedRegex(@"^ControlSet\d{3}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ControlSetName();

    /// <summary>Vrai si <paramref name="value"/> a la forme d'une langue Windows (ex. <c>fr-FR</c>, <c>sr-Latn-RS</c>).</summary>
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
                        Error("NTL-REG-102", path, $"Réglage inconnu du catalogue : {Show(id)}. Vérifiez l'orthographe (ex. « privacy.disable-telemetry »).");
                        continue;
                    }
                }
                else if (!TweakId().IsMatch(id))
                {
                    Warning("NTL-REG-103", path, $"Identifiant de réglage inhabituel {Show(id)} : forme attendue « domaine.nom-du-reglage » en minuscules.");
                }

                foreach (var (riskyId, consequence) in RiskyTweaks)
                {
                    if (string.Equals(id, riskyId, StringComparison.OrdinalIgnoreCase))
                    {
                        Warning("NTL-REG-110", path, $"Réglage {Show(id)} déconseillé : {consequence}.");
                    }
                }

                if (string.Equals(id, "oobe.bypass-nro", StringComparison.OrdinalIgnoreCase) && Build >= 26200)
                {
                    Warning(
                        "NTL-REG-111",
                        path,
                        $"« oobe.bypass-nro » n'est plus fiable à partir de la build 26200 (cible : {Number(Build.Value)}) : définissez plutôt un "
                        + "compte local dans le fichier de réponses (unattend.localAccounts).");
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
            var root = segments[0].ToUpperInvariant();
            var second = segments.Length > 1 ? segments[1] : string.Empty;
            string? problem = root switch
            {
                "HKLM" or "HKEY_LOCAL_MACHINE" when second.Equals("SOFTWARE", StringComparison.OrdinalIgnoreCase)
                    || second.Equals("SYSTEM", StringComparison.OrdinalIgnoreCase) => null,
                "HKLM" or "HKEY_LOCAL_MACHINE" => "seules les ruches HKLM\\SOFTWARE et HKLM\\SYSTEM sont modifiables hors ligne",
                "HKCU" or "HKEY_CURRENT_USER" or "HKCR" or "HKEY_CLASSES_ROOT" => null,
                "HKU" or "HKEY_USERS" when second.Equals(".DEFAULT", StringComparison.OrdinalIgnoreCase) => null,
                "HKU" or "HKEY_USERS" => "seul HKU\\.DEFAULT est disponible hors ligne (HKCU désigne le profil par défaut)",
                _ => "racine inconnue (HKLM\\SOFTWARE, HKLM\\SYSTEM, HKCU, HKU\\.DEFAULT ou HKCR attendue)",
            };
            if (problem is not null)
            {
                Error("NTL-REG-107", path + ".key", $"Clé {Show(operation.Key)} : {problem}.");
                return;
            }

            if (second.Equals("SYSTEM", StringComparison.OrdinalIgnoreCase) && segments.Length > 2 && ControlSetName().IsMatch(segments[2]))
            {
                // Conservée telle quelle par la planification : utile seulement si ce jeu de contrôle précis est visé.
                Warning(
                    "NTL-REG-108",
                    path + ".key",
                    $"Clé {Show(operation.Key)} : utilisez « CurrentControlSet » plutôt que « {segments[2]} » (le jeu de contrôle actif, qui peut "
                    + "différer dans une image capturée, est déterminé à la construction).");
            }

            if (operation.Kind == RegistryOperationKind.SetValue && RegistryDataProblem(operation.Type, operation.Data) is { } dataProblem)
            {
                Error("NTL-REG-109", path + ".data", $"Valeur {Show(operation.Name ?? "(par défaut)")} de {Show(operation.Key)} : {dataProblem}.");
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
                        : "DWORD attendu (entier de 0 à 4294967295 ou hexadécimal 0x00000000 à 0xFFFFFFFF)";
                case RegistryValueType.QWord:
                    return value.Length == 0 ? "donnée QWORD manquante"
                        : IsRegistryNumber(value, 16) ? null
                        : "QWORD attendu (entier positif ou hexadécimal de 16 chiffres au plus)";
                case RegistryValueType.Binary:
                    var bytes = value.Replace(" ", string.Empty, StringComparison.Ordinal);
                    var valid = bytes.Length == 0
                        || (bytes.Contains(',', StringComparison.Ordinal)
                            ? bytes.Split(',').All(b => b.Length is 1 or 2 && b.All(char.IsAsciiHexDigit))
                            : bytes.Length % 2 == 0 && bytes.All(char.IsAsciiHexDigit));
                    return valid ? null : "binaire attendu en hexadécimal (« 01,ff,00 » ou « 01ff00 »)";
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
            foreach (var (i, change) in Items(services.Changes))
            {
                var path = Index("services.changes", i);
                if (!Has(change.Name))
                {
                    Error("NTL-SVC-101", path + ".name", "Nom de service vide.");
                    continue;
                }

                var name = change.Name.Trim();
                if (name.Length > 256 || name.IndexOfAny(['\\', '/']) >= 0)
                {
                    Error("NTL-SVC-102", path + ".name", $"Nom de service invalide {Show(name)} : nom court du service attendu (ex. « DiagTrack »), sans « \\ » ni « / ».");
                    continue;
                }

                if (!seen.Add(name))
                {
                    Warning("NTL-SVC-103", path + ".name", $"Le service {Show(name)} est modifié plusieurs fois : seule la dernière modification compte.");
                }

                if (change.StartMode == ServiceStartMode.Disabled)
                {
                    foreach (var (critical, function) in CriticalServices)
                    {
                        if (string.Equals(name, critical, StringComparison.OrdinalIgnoreCase))
                        {
                            Warning("NTL-SVC-104", path + ".startMode", $"Désactiver {critical} casse une fonction de Windows : {function}.");
                        }
                    }

                    if (rdpWanted && RemoteDesktopServices.Contains(name, StringComparer.OrdinalIgnoreCase))
                    {
                        Warning("NTL-SVC-106", path + ".startMode", $"Le Bureau à distance est activé mais le service {Show(name)} est désactivé : il ne fonctionnera pas.");
                    }
                }

                if (change.StartMode is ServiceStartMode.Boot or ServiceStartMode.System)
                {
                    Warning(
                        "NTL-SVC-105",
                        path + ".startMode",
                        $"Mode de démarrage « {CamelCase(change.StartMode.ToString())} » pour {Show(name)} : réservé aux pilotes chargés au démarrage.");
                }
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

            if (Has(settings.DefaultAppAssociations) && !WinPath.GetExtension(settings.DefaultAppAssociations.Trim()).Equals(".xml", StringComparison.OrdinalIgnoreCase))
            {
                Warning("NTL-DISM-104", "settings.defaultAppAssociations", "Associations d'applications : fichier .xml attendu (exporté par dism /Export-DefaultAppAssociations).");
            }

            if (Has(settings.StartLayout))
            {
                var extension = WinPath.GetExtension(settings.StartLayout.Trim()).ToLowerInvariant();
                var problem = extension switch
                {
                    ".json" when Build is < 22000 => "un fichier .json ne s'applique qu'à Windows 11 (Windows 10 utilise LayoutModification.xml)",
                    ".xml" when Build >= 22000 => "un fichier .xml ne s'applique qu'à Windows 10 (Windows 11 utilise LayoutModification.json)",
                    ".json" or ".xml" => null,
                    _ => "fichier LayoutModification.json (Windows 11) ou .xml (Windows 10) attendu",
                };
                if (problem is not null)
                {
                    Warning("NTL-FILE-103", "settings.startLayout", $"Disposition du menu Démarrer : {problem}.");
                }
            }

            if (settings.Oem is { } oem)
            {
                if (Has(oem.SupportUrl) && !IsHttpUrl(oem.SupportUrl, out _))
                {
                    Warning("NTL-FILE-104", "settings.oem.supportUrl", $"Adresse du support {Show(oem.SupportUrl)} : URL http(s) complète attendue.");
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
                    Error("NTL-FILE-102", path, $"Destination vide pour {Show(file.Source)} : indiquez un chemin relatif à la racine de l'image.");
                }
                else if (ImageRelativePathProblem(file.Destination) is { } problem)
                {
                    Error("NTL-FILE-102", path, $"Destination {Show(file.Destination)} refusée : {problem}.");
                }
            }
        }

        private void CheckLanguage(string? value, string path, string formatCode, string unknownCode)
        {
            if (value is null)
            {
                return;
            }

            if (!Has(value) || !IsLanguageTag(value))
            {
                Error(formatCode, path, $"Langue {Show(value)} invalide : forme attendue « fr-FR » (langue-RÉGION).");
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
                Error(
                    code,
                    path,
                    $"Disposition de clavier {Show(value)} invalide : forme attendue « 040c:0000040c » (identifiant de langue:clavier, "
                    + "plusieurs séparées par « ; ») ou « fr-FR ».");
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
                Error(formatCode, path, $"Fuseau horaire {Show(value)} au format IANA : indiquez l'identifiant Windows (ex. « Romance Standard Time » pour Paris).");
            }
            else if (!Has(value) || !IsWindowsTimeZone(value))
            {
                Error(formatCode, path, $"Fuseau horaire {Show(value)} invalide : identifiant Windows attendu (ex. « Romance Standard Time »).");
            }
            else if (Context.IsKnownTimeZone is { } isKnown && !isKnown(value.Trim()))
            {
                Warning(unknownCode, path, $"Fuseau horaire {Show(value)} inconnu du catalogue (liste : tzutil /l).");
            }
        }

        private static bool IsHttpUrl(string value, out Uri? uri) =>
            Uri.TryCreate(value.Trim(), UriKind.Absolute, out uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && uri.Host.Length > 0;
    }
}

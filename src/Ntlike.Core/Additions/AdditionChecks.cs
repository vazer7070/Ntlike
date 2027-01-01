using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Files;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Additions;

/// <summary>
/// Contrôles d'un ajout, communs à <see cref="PresetValidator"/> et à <see cref="AdditionsPlanner"/> : un ajout en erreur n'est
/// pas planifié.
/// </summary>
internal static partial class AdditionChecks
{
    private static readonly string[] EssentialVariables = ["ComSpec", "OS", "Path", "PATHEXT", "PSModulePath", "TEMP", "TMP", "windir", "SystemRoot", "DriverData", "NUMBER_OF_PROCESSORS", "PROCESSOR_ARCHITECTURE"];

    private static readonly string[] CertificateExtensions = [".cer", ".crt", ".der", ".pem", ".p7b", ".p7c", ".pfx", ".p12"];

    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".bmp"];

    /// <summary>Tous les contrôles d'un preset, dans l'ordre du modèle.</summary>
    public static IEnumerable<ValidationIssue> Check(Preset preset)
    {
        var a = preset.Additions;
        if (a is not null)
        {
            var issues = Each(a.Certificates, "additions.certificates", i => i.Enabled, Certificate)
                .Concat(Each(a.WifiProfiles, "additions.wifiProfiles", i => i.Enabled, Wifi))
                .Concat(Each(a.NetworkAdapters, "additions.networkAdapters", i => i.Enabled, Adapter))
                .Concat(AdaptersTogether(preset, "additions.networkAdapters"))
                .Concat(a.Proxy is null ? [] : Proxy(a.Proxy, "additions.proxy"))
                .Concat(Each(a.NetworkDrives, "additions.networkDrives", i => i.Enabled, Drive))
                .Concat(DrivesTogether(a.NetworkDrives, "additions.networkDrives"))
                .Concat(Each(a.Hosts, "additions.hosts", i => i.Enabled, Hosts))
                .Concat(Each(a.FirewallRules, "additions.firewallRules", i => i.Enabled, Firewall))
                .Concat(Each(a.EnvironmentVariables, "additions.environmentVariables", i => i.Enabled, Variable))
                .Concat(Each(a.Services, "additions.services", i => i.Enabled, Service))
                .Concat(Each(a.Tasks, "additions.tasks", i => i.Enabled, Task))
                .Concat(Each(a.Shortcuts, "additions.shortcuts", i => i.Enabled, Shortcut))
                .Concat(Each(a.Fonts, "additions.fonts", _ => true, Font))
                .Concat(Each(a.Printers, "additions.printers", i => i.Enabled, Printer))
                .Concat(Each(a.Policies, "additions.policies", i => i.Enabled, Policy))
                .Concat(a.Power is null ? [] : Power(a.Power, "additions.power"));
            foreach (var issue in issues)
            {
                yield return issue;
            }
        }

        if (preset.Settings?.Appearance is { } appearance)
        {
            foreach (var issue in Appearance(appearance, "settings.appearance"))
            {
                yield return issue;
            }
        }
    }

    public static IEnumerable<ValidationIssue> Certificate(CertificateAddition item, string path)
    {
        var extension = Extension(item.Path);
        if (!CertificateExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
        {
            yield return Error(AdditionPresetIssues.CertificateFile, path + ".path", "Certificat attendu : .cer, .crt, .pem, .p7b ou .pfx.", item.Path);
        }
        else if (item.Store == CertificateStoreKind.Personal && !IsPfx(item.Path))
        {
            yield return Warning(AdditionPresetIssues.CertificateWithoutKey, path + ".store", $"{Quote(FileName(item.Path))} ne contient pas de clé privée.", "Le magasin personnel reçoit d'habitude un fichier .pfx.");
        }
    }

    public static bool IsPfx(string path) => Extension(path).ToLowerInvariant() is ".pfx" or ".p12";

    public static IEnumerable<ValidationIssue> Wifi(WifiProfileAddition item, string path)
    {
        if (Has(item.ProfileFile))
        {
            yield break;
        }

        if (string.IsNullOrEmpty(item.Ssid) || Encoding.UTF8.GetByteCount(item.Ssid) > 32)
        {
            yield return Error(AdditionPresetIssues.WifiName, path + ".ssid", "Nom de réseau Wi-Fi attendu : 1 à 32 octets.");
        }

        var hasKey = item.Key is { } key && !key.IsEmpty;
        if (item.Security != WifiSecurity.Open && !hasKey)
        {
            yield return Error(AdditionPresetIssues.WifiKeyMissing, path + ".key", $"Clé du réseau {Quote(item.Ssid)} manquante.");
        }
        else if (item.Security == WifiSecurity.Open && hasKey)
        {
            yield return Warning(AdditionPresetIssues.WifiKeyIgnored, path + ".key", $"Clé ignorée : {Quote(item.Ssid)} est un réseau ouvert.");
        }
    }

    public static IEnumerable<ValidationIssue> Hosts(HostsEntry item, string path)
    {
        if (!HostsFile.IsAddress(item.Address))
        {
            yield return Error(AdditionPresetIssues.HostsAddress, path + ".address", $"Adresse IP invalide : {Quote(item.Address)}.");
        }

        var names = item.Names ?? [];
        if (names.Count == 0 || names.Any(n => !HostsFile.IsName(n)))
        {
            yield return Error(AdditionPresetIssues.HostsNames, path + ".names", names.Count == 0 ? "Aucun nom associé à l'adresse." : $"Nom invalide : {Quote(names.First(n => !HostsFile.IsName(n)))}.");
        }
    }

    public static IEnumerable<ValidationIssue> Firewall(FirewallRuleAddition item, string path)
    {
        if (!Has(item.Name))
        {
            yield return Error(AdditionPresetIssues.FirewallText, path + ".name", "Règle de pare-feu sans nom.");
        }

        foreach (var (property, text) in new[] { ("name", item.Name), ("program", item.Program), ("service", item.Service) })
        {
            if (text is not null && text.Any(c => c == '|' || char.IsControl(c)))
            {
                yield return Error(AdditionPresetIssues.FirewallText, path + "." + property, $"Caractère interdit (|) : {Quote(text)}.");
            }
        }

        foreach (var (property, ports, local) in new[] { ("localPorts", item.LocalPorts, true), ("remotePorts", item.RemotePorts, false) })
        {
            if (!Has(ports))
            {
                continue;
            }

            if (item.Protocol is not (FirewallProtocol.Tcp or FirewallProtocol.Udp))
            {
                yield return Error(AdditionPresetIssues.FirewallPortsProtocol, path + "." + property, "Des ports demandent le protocole TCP ou UDP.");
            }
            else if (FirewallRules.InvalidPort(item, ports!, local) is { } port)
            {
                yield return Error(AdditionPresetIssues.FirewallPorts, path + "." + property, $"Port invalide : {Quote(port)} (ex. 3389 ou 5000-5010).");
            }
        }

        if (Has(item.RemoteAddresses) && FirewallRules.InvalidAddress(item.RemoteAddresses!) is { } address)
        {
            yield return Error(AdditionPresetIssues.FirewallAddresses, path + ".remoteAddresses", $"Adresse invalide : {Quote(address)} (ex. 192.168.0.0/16).");
        }

        if ((item.Profiles & FirewallProfiles.All) == FirewallProfiles.None)
        {
            yield return Error(AdditionPresetIssues.FirewallProfile, path + ".profiles", "Aucun profil réseau : domaine, privé ou public attendu.");
        }
    }

    public static IEnumerable<ValidationIssue> Variable(EnvironmentVariableAddition item, string path)
    {
        var name = item.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > 255 || name.Any(c => c == '=' || char.IsControl(c)))
        {
            yield return Error(AdditionPresetIssues.VariableName, path + ".name", $"Nom de variable invalide : {Quote(item.Name)}.");
            yield break;
        }

        if (item.Mode == EnvironmentVariableMode.Append && !Has(item.Value))
        {
            yield return Error(AdditionPresetIssues.VariableValue, path + ".value", $"Rien à ajouter à la variable {Quote(name)}.");
        }

        if (item.Mode != EnvironmentVariableMode.Append && EssentialVariables.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            yield return Warning(
                AdditionPresetIssues.VariableEssential,
                path + ".mode",
                item.Mode == EnvironmentVariableMode.Remove ? $"Suppression d'une variable de Windows : {name}." : $"Remplacement d'une variable de Windows : {name}.",
                "Le mode append complète la valeur existante.");
        }
    }

    public static IEnumerable<ValidationIssue> Service(ServiceAddition item, string path)
    {
        if (!ServiceCatalog.IsValidServiceName(item.Name))
        {
            yield return Error(AdditionPresetIssues.ServiceName, path + ".name", $"Nom de service invalide : {Quote(item.Name)}.");
        }

        for (var i = 0; i < (item.DependsOn?.Count ?? 0); i++)
        {
            if (!ServiceCatalog.IsValidServiceName(item.DependsOn![i]))
            {
                yield return Error(AdditionPresetIssues.ServiceName, $"{path}.dependsOn[{i.ToString(CultureInfo.InvariantCulture)}]", $"Nom de service invalide : {Quote(item.DependsOn[i])}.");
            }
        }

        var command = item.CommandLine?.Trim() ?? string.Empty;
        if (command.Length == 0)
        {
            yield return Error(AdditionPresetIssues.ServiceCommand, path + ".commandLine", $"Ligne de commande du service {Quote(item.Name)} manquante.");
            yield break;
        }

        if (!IsDriver(item) && UnquotedProgram().IsMatch(command))
        {
            yield return Warning(AdditionPresetIssues.ServiceUnquoted, path + ".commandLine", $"Service {Quote(item.Name)} : chemin avec espaces sans guillemets.", "Windows peut lancer un autre programme placé plus haut dans le chemin.");
        }

        if (item.StartMode is ServiceStartMode.Boot or ServiceStartMode.System && !IsDriver(item))
        {
            yield return Warning(AdditionPresetIssues.ServiceStart, path + ".startMode", $"Service {Quote(item.Name)} : ce démarrage est réservé aux pilotes (.sys).");
        }
    }

    /// <summary>Vrai si le service est un pilote noyau (programme <c>.sys</c>).</summary>
    public static bool IsDriver(ServiceAddition item) => (item.CommandLine ?? string.Empty).Trim().Trim('"').EndsWith(".sys", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Fichier d'un pilote tel que le noyau le lit dans <c>ImagePath</c>, sans guillemets ni variable : <c>C:\Windows\…</c> devient
    /// <c>\SystemRoot\…</c>, un autre chemin avec lettre <c>\??\C:\…</c> ; un chemin relatif au dossier de Windows est gardé.
    /// </summary>
    public static string DriverPath(string command)
    {
        const string Windows = @"C:\Windows\";
        var typed = command.Trim().Trim('"').Trim();
        var path = ShortcutFiles.Expand(typed) ?? typed;
        return path.StartsWith(Windows, StringComparison.OrdinalIgnoreCase) ? @"\SystemRoot\" + path[Windows.Length..]
            : path.Length > 2 && char.IsAsciiLetter(path[0]) && path[1] == ':' ? @"\??\" + path
            : path;
    }

    public static IEnumerable<ValidationIssue> Task(ScheduledTaskAddition item, string path)
    {
        if (ScheduledTasks.SplitName(item.Name) is null)
        {
            yield return Error(AdditionPresetIssues.TaskName, path + ".name", $"Nom de tâche invalide : {Quote(item.Name)}.");
        }

        if (Has(item.XmlFile))
        {
            yield break;
        }

        if (!Has(item.Program))
        {
            yield return Error(AdditionPresetIssues.TaskProgram, path + ".program", $"Programme de la tâche {Quote(item.Name)} manquant.");
        }

        if (item.Trigger is TaskTriggerKind.Daily or TaskTriggerKind.Weekly && !ScheduledTasks.IsTime(item.Time))
        {
            yield return Error(AdditionPresetIssues.TaskTime, path + ".time", $"Heure invalide : {Quote(item.Time)} (HH:mm attendu).");
        }
    }

    public static IEnumerable<ValidationIssue> Shortcut(ShortcutAddition item, string path)
    {
        var parts = (item.Name ?? string.Empty).Trim().Split(WinPath.Separator, '/');
        if (parts.Any(p => p.Trim().Length == 0 || p.Trim() is "." or ".." || p.IndexOfAny(['<', '>', ':', '"', '|', '?', '*']) >= 0 || p.Any(char.IsControl)))
        {
            yield return Error(AdditionPresetIssues.ShortcutName, path + ".name", $"Nom de raccourci invalide : {Quote(item.Name)}.");
        }

        if (!Has(item.Target) || item.Target.Any(char.IsControl))
        {
            yield return Error(AdditionPresetIssues.ShortcutTarget, path + ".target", $"Cible du raccourci {Quote(item.Name)} manquante.");
        }
        else if (ShortcutFiles.IsUrl(item.Target) && (Has(item.Arguments) || Has(item.WorkingDirectory)))
        {
            yield return Warning(AdditionPresetIssues.ShortcutIgnored, path + ".arguments", $"Raccourci web {Quote(item.Name)} : arguments et dossier ignorés.");
        }
    }

    public static IEnumerable<ValidationIssue> Font(string item, string path)
    {
        if (!Has(item))
        {
            yield return Error(AdditionPresetIssues.FontPath, path, "Chemin de police vide.");
        }
    }

    public static IEnumerable<ValidationIssue> Printer(PrinterAddition item, string path)
    {
        var name = item.Name?.Trim() ?? string.Empty;
        var shared = IsSharedPrinter(item);
        if (name.Length == 0 || (!shared && name.IndexOfAny(['\\', ',', '!', '"']) >= 0) || name.Contains('"', StringComparison.Ordinal))
        {
            yield return Error(AdditionPresetIssues.PrinterName, path + ".name", $"Nom d'imprimante invalide : {Quote(item.Name)}.");
        }
        else if (!shared && !Has(item.Host))
        {
            yield return Error(AdditionPresetIssues.PrinterDriver, path + ".host", $"Adresse de l'imprimante {Quote(name)} manquante.");
        }
        else if (!shared && !Has(item.DriverName))
        {
            yield return Error(AdditionPresetIssues.PrinterDriver, path + ".driverName", $"Pilote de l'imprimante {Quote(name)} manquant.");
        }
    }

    /// <summary>Vrai pour une imprimante partagée par un serveur (<c>\\serveur\imprimante</c>).</summary>
    public static bool IsSharedPrinter(PrinterAddition item) => SharedPrinter().IsMatch((item.Name ?? string.Empty).Trim());

    public static IEnumerable<ValidationIssue> Policy(GroupPolicyAddition item, string path)
    {
        if (!Has(item.Path))
        {
            yield return Error(AdditionPresetIssues.PolicyPath, path + ".path", "Chemin de stratégie vide.");
        }
    }

    public static IEnumerable<ValidationIssue> Power(PowerOptions item, string path)
    {
        foreach (var (property, minutes) in new[]
        {
            ("displayTimeoutAc", item.DisplayTimeoutAc), ("displayTimeoutDc", item.DisplayTimeoutDc),
            ("sleepTimeoutAc", item.SleepTimeoutAc), ("sleepTimeoutDc", item.SleepTimeoutDc),
        })
        {
            // powercfg convertit en secondes sur 32 bits.
            if (minutes is < 0 or > 71_582_788)
            {
                yield return Error(AdditionPresetIssues.PowerDuration, path + "." + property, $"Durée invalide : {minutes.Value.ToString(CultureInfo.InvariantCulture)} minutes (0 = jamais).");
            }
        }
    }

    public static IEnumerable<ValidationIssue> Appearance(AppearanceOptions item, string path)
    {
        foreach (var (property, file) in new[] { ("wallpaper", item.Wallpaper), ("lockScreen", item.LockScreen), ("userPicture", item.UserPicture) })
        {
            if (Has(file) && !ImageExtensions.Contains(Extension(file!), StringComparer.OrdinalIgnoreCase))
            {
                yield return Error(AdditionPresetIssues.AppearanceImage, path + "." + property, $"Image attendue (.jpg, .png, .bmp) : {ShortText.Path(file)}");
            }
        }
    }

    /// <summary>
    /// Contenu que GDI+ sait lire, quelle que soit l'extension : JPEG, PNG, BMP, GIF ou TIFF. Un téléphone et un navigateur enregistrent parfois du
    /// HEIC ou du WebP sous un nom en .jpg.
    /// </summary>
    public static bool IsPicture(ReadOnlySpan<byte> content) =>
        content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8]) || content.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G'])
        || content.StartsWith("BM"u8) || content.StartsWith("GIF8"u8) || content.StartsWith("II*\0"u8) || content.StartsWith("MM\0*"u8);

    public static bool HasError(IEnumerable<ValidationIssue> issues) => issues.Any(i => i.Severity == IssueSeverity.Error);

    private static IEnumerable<ValidationIssue> Each<T>(IReadOnlyList<T>? items, string path, Func<T, bool> enabled, Func<T, string, IEnumerable<ValidationIssue>> check)
    {
        for (var i = 0; i < (items?.Count ?? 0); i++)
        {
            if (items![i] is { } item && enabled(item))
            {
                foreach (var issue in check(item, $"{path}[{i.ToString(CultureInfo.InvariantCulture)}]"))
                {
                    yield return issue;
                }
            }
        }
    }

    private static bool Has(string? value) => !string.IsNullOrWhiteSpace(value);

    private static string Quote(string? value) => ShortText.Quote(value, 36);

    private static string Extension(string? path)
    {
        var name = FileName(path);
        var dot = name.LastIndexOf('.');
        return dot < 0 ? string.Empty : name[dot..];
    }

    private static string FileName(string? path) => (path ?? string.Empty).Trim().Split(WinPath.Separator, '/')[^1];

    private static ValidationIssue Error(string code, string path, string message, string? detail = null) => Issue(IssueSeverity.Error, code, path, message, detail);

    private static ValidationIssue Warning(string code, string path, string message, string? detail = null) => Issue(IssueSeverity.Warning, code, path, message, detail);

    private static ValidationIssue Issue(IssueSeverity severity, string code, string path, string message, string? detail) =>
        new(severity, code, message) { Path = path, Detail = string.IsNullOrWhiteSpace(detail) ? null : detail };

    [GeneratedRegex(@"^[A-Za-z]:\\[^""]*?\s[^""]*?\.(exe|com|bat|cmd)(\s|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UnquotedProgram();

    [GeneratedRegex(@"^\\\\[^\\/""]+\\[^\\/""]+$", RegexOptions.CultureInvariant)]
    private static partial Regex SharedPrinter();
}

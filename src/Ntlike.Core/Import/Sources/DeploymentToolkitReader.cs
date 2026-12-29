using System.Text.RegularExpressions;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Import;

/// <summary>
/// Règles de Microsoft Deployment Toolkit (<c>CustomSettings.ini</c>). Seule la section <c>[Default]</c> devient des réglages : les
/// autres dépendent du poste. Un réglage calculé (<c>#…#</c>, <c>%Variable%</c>) n'est repris que si NTLike sait le calculer.
/// </summary>
internal static partial class DeploymentToolkitReader
{
    /// <summary>Propriétés reprises. Les autres sont listées avec <see cref="Reason"/>.</summary>
    private static readonly Dictionary<string, Action<Preset, string, PresetImportOptions>> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ProductKey"] = (p, v, _) => p.Unattend.ProductKey = v,
        ["OSDComputerName"] = Computer,
        ["ComputerName"] = Computer,
        ["FullName"] = (p, v, _) => p.Unattend.RegisteredOwner = v,
        ["OrgName"] = (p, v, _) => p.Unattend.RegisteredOrganization = v,
        ["UILanguage"] = (p, v, _) => p.Unattend.UILanguage = v,
        ["UserLocale"] = (p, v, _) => p.Unattend.UserLocale = v,
        ["SystemLocale"] = (p, v, _) => p.Unattend.SystemLocale = v,
        ["KeyboardLocale"] = (p, v, _) => p.Unattend.InputLocale = v,
        ["InputLocale"] = (p, v, _) => p.Unattend.InputLocale = v,
        ["TimeZoneName"] = (p, v, _) => p.Unattend.TimeZone = v,
        ["AdminPassword"] = (p, v, o) => p.Unattend.AdministratorPassword = o.Secret(v),
        ["JoinDomain"] = (p, v, _) => (p.Domain.Mode, p.Domain.Domain) = (DomainJoinMode.Unattend, v),
        ["MachineObjectOU"] = (p, v, _) => p.Domain.OrganizationalUnit = v,
        ["DomainAdmin"] = (p, v, _) => p.Domain.Username = v,
        ["DomainAdminDomain"] = (p, v, _) => p.Domain.CredentialDomain = v,
        ["DomainAdminPassword"] = (p, v, o) => p.Domain.Password = o.Secret(v),
        ["WSUSServer"] = UpdateServer,
    };

    private static readonly string[] Structure = ["Priority", "Properties"];

    private static readonly string[] SecretNames = ["Password", "PIN", "Key"];

    /// <summary>Vrai pour un fichier de règles : une section <c>[Settings]</c> qui donne un ordre de priorité.</summary>
    public static bool IsRules(string text) => RulesHeader().IsMatch(text);

    public static PresetImport Read(string text, string source, PresetImportOptions options)
    {
        var preset = new Preset();
        var missing = new List<NotImportedItem>();
        string? workgroup = null;
        foreach (var (section, name, value) in Lines(text))
        {
            if (Structure.Contains(name, StringComparer.OrdinalIgnoreCase) && section.Equals("Settings", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (value.Length == 0)
            {
                continue;
            }

            if (!section.Equals("Default", StringComparison.OrdinalIgnoreCase))
            {
                Missing("Propre à certains postes : cette section ne s'applique pas à tous.");
            }
            else if (!Known.TryGetValue(name, out var apply) && !IsAdministrator(name) && !IsWorkgroup(name))
            {
                Missing(Reason(name));
            }
            else if (IsComputed(value) && !(apply == Computer && ComputerPattern(value) is not null))
            {
                Missing("Valeur calculée par MDT au déploiement.");
            }
            else if (IsAdministrator(name))
            {
                preset.Domain.LocalAdministrators.Add(value);
            }
            else if (IsWorkgroup(name))
            {
                workgroup = value;
            }
            else
            {
                apply!(preset, value, options);
            }

            void Missing(string reason) =>
                missing.Add(new NotImportedItem($"[{section}] {name}", SecretNames.Any(s => name.EndsWith(s, StringComparison.OrdinalIgnoreCase)) ? PresetComparison.Hidden : value, reason));
        }

        // MDT préfère le domaine quand les deux sont donnés.
        if (workgroup is not null && preset.Domain.Mode == DomainJoinMode.None)
        {
            (preset.Domain.Mode, preset.Domain.Workgroup) = (DomainJoinMode.Workgroup, workgroup);
        }

        return new PresetImport(PresetImportKind.DeploymentToolkit, source, preset) { NotImported = missing };
    }

    private static void Computer(Preset preset, string value, PresetImportOptions options) =>
        (preset.Unattend.ComputerNameMode, preset.Unattend.ComputerName) = ComputerPattern(value) is { } pattern ? (ComputerNameMode.Pattern, pattern) : (ComputerNameMode.Fixed, value);

    /// <summary><c>PC-%SerialNumber%</c> ; une fonction (<c>#Left(…)#</c>) n'a pas d'équivalent exact : NTLike garde la fin du numéro.</summary>
    private static string? ComputerPattern(string value)
    {
        var pattern = SerialNumber().Replace(value, "{SERIAL}");
        return pattern != value && !IsComputed(pattern) ? pattern : null;
    }

    /// <summary>Les trois valeurs qui désignent un serveur WSUS à Windows Update.</summary>
    private static void UpdateServer(Preset preset, string value, PresetImportOptions options)
    {
        const string key = @"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
        preset.Registry.Operations.AddRange(
        [
            RegistryOperation.SetString(key, "WUServer", value),
            RegistryOperation.SetString(key, "WUStatusServer", value),
            RegistryOperation.SetDword(key + @"\AU", "UseWUServer", 1),
        ]);
    }

    private static bool IsAdministrator(string name) => Numbered().Match(name) is { Success: true } numbered && numbered.Groups[1].Value.Equals("Administrators", StringComparison.OrdinalIgnoreCase);

    private static bool IsWorkgroup(string name) => name.Equals("JoinWorkgroup", StringComparison.OrdinalIgnoreCase);

    /// <summary>MDT calcule ce qui est entre deux <c>#</c> ; un seul fait partie de la valeur.</summary>
    private static bool IsComputed(string value) => Calculation().IsMatch(value) || Variable().IsMatch(value);

    private static string Reason(string name) =>
        name.StartsWith("Skip", StringComparison.OrdinalIgnoreCase) ? "Écran de l'assistant de MDT."
        : name.StartsWith("Applications", StringComparison.OrdinalIgnoreCase) || name.StartsWith("MandatoryApplications", StringComparison.OrdinalIgnoreCase) ? "Numéro d'application du partage MDT : ajoutez le logiciel lui-même."
        : name.StartsWith("BDE", StringComparison.OrdinalIgnoreCase) || name.StartsWith("OSDBitLocker", StringComparison.OrdinalIgnoreCase) ? "Réglage BitLocker de MDT."
        : "Sans équivalent dans un preset.";

    private static IEnumerable<(string Section, string Name, string Value)> Lines(string text)
    {
        var section = string.Empty;
        foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is ';' or '#')
            {
                continue;
            }

            if (line[0] == '[' && line.EndsWith(']'))
            {
                section = line[1..^1].Trim();
            }
            else if (line.IndexOf('=', StringComparison.Ordinal) is > 0 and var equal)
            {
                yield return (section, line[..equal].Trim(), line[(equal + 1)..].Trim());
            }
        }
    }

    [GeneratedRegex(@"^\s*\[Settings\]\s*$(?:(?!^\s*\[)[\s\S])*?^\s*Priority\s*=", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex RulesHeader();

    [GeneratedRegex(@"^([A-Za-z]+)\d{1,3}$", RegexOptions.CultureInvariant)]
    private static partial Regex Numbered();

    [GeneratedRegex("%SerialNumber%", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SerialNumber();

    [GeneratedRegex("#[^#]+#", RegexOptions.CultureInvariant)]
    private static partial Regex Calculation();

    [GeneratedRegex("%[A-Za-z0-9_]+%", RegexOptions.CultureInvariant)]
    private static partial Regex Variable();
}

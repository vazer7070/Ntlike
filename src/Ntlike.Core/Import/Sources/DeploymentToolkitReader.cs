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
    /// <summary>Propriété reprise, et les réglages qu'elle donne.</summary>
    private sealed record Property(Action<Preset, string, PresetImportOptions> Read, params string[] Paths);

    private static readonly Property Computer = new(ComputerName, "unattend.computerNameMode", "unattend.computerName");

    /// <summary>Propriétés reprises. Les autres sont listées avec <see cref="Reason"/>.</summary>
    private static readonly Dictionary<string, Property> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ProductKey"] = new((p, v, _) => p.Unattend.ProductKey = v, "unattend.productKey"),
        ["OSDComputerName"] = Computer,
        ["ComputerName"] = Computer,
        ["FullName"] = new((p, v, _) => p.Unattend.RegisteredOwner = v, "unattend.registeredOwner"),
        ["OrgName"] = new((p, v, _) => p.Unattend.RegisteredOrganization = v, "unattend.registeredOrganization"),
        ["UILanguage"] = new((p, v, _) => p.Unattend.UILanguage = v, "unattend.uiLanguage"),
        ["UserLocale"] = new((p, v, _) => p.Unattend.UserLocale = v, "unattend.userLocale"),
        ["SystemLocale"] = new((p, v, _) => p.Unattend.SystemLocale = v, "unattend.systemLocale"),
        ["KeyboardLocale"] = new((p, v, _) => p.Unattend.InputLocale = v, "unattend.inputLocale"),
        ["InputLocale"] = new((p, v, _) => p.Unattend.InputLocale = v, "unattend.inputLocale"),
        ["TimeZoneName"] = new((p, v, _) => p.Unattend.TimeZone = v, "unattend.timeZone"),
        ["AdminPassword"] = new((p, v, o) => p.Unattend.AdministratorPassword = o.Secret(v), "unattend.administratorPassword"),
        ["JoinDomain"] = new((p, v, _) => (p.Domain.Mode, p.Domain.Domain) = (DomainJoinMode.Unattend, v), "domain.mode", "domain.domain"),
        ["MachineObjectOU"] = new((p, v, _) => p.Domain.OrganizationalUnit = v, "domain.organizationalUnit"),
        ["DomainAdmin"] = new((p, v, _) => p.Domain.Username = v, "domain.username"),
        ["DomainAdminDomain"] = new((p, v, _) => p.Domain.CredentialDomain = v, "domain.credentialDomain"),
        ["DomainAdminPassword"] = new((p, v, o) => p.Domain.Password = o.Secret(v), "domain.password"),
        ["WSUSServer"] = new(UpdateServer),
    };

    private static readonly string[] Structure = ["Priority", "Properties"];



    /// <summary>Vrai pour un fichier de règles : une section <c>[Settings]</c> qui donne un ordre de priorité.</summary>
    public static bool IsRules(string text) => RulesHeader().IsMatch(text);

    public static PresetImport Read(string text, string source, PresetImportOptions options)
    {
        var preset = new Preset();
        var missing = new List<NotImportedItem>();
        var given = new List<string>();
        string? workgroup = null;
        var asksName = false;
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
            else if (name.Equals("SkipComputerName", StringComparison.OrdinalIgnoreCase) && value.Equals("NO", StringComparison.OrdinalIgnoreCase))
            {
                asksName = true;
            }
            else if (!Known.TryGetValue(name, out var known) && !IsAdministrator(name) && !IsWorkgroup(name))
            {
                Missing(Reason(name));
            }
            else if (IsComputed(value) && !(known == Computer && ComputerPattern(value) is not null))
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
                known!.Read(preset, value, options);
                given.AddRange(known.Paths);
            }

            void Missing(string reason) =>
                missing.Add(new NotImportedItem($"[{section}] {name}", value, reason));
        }

        // L'assistant de MDT propose alors OSDComputerName.
        if (asksName)
        {
            preset.Unattend.ComputerNameMode = ComputerNameMode.Prompt;
            given.Add("unattend.computerNameMode");
        }

        // Le fichier de réponses porte ces réglages et cette jonction : sans lui, ils n'auraient aucun effet.
        preset.Unattend.Enabled = preset.Domain.Mode == DomainJoinMode.Unattend || given.Any(p => PresetParts.IsWithin(p, "unattend"));

        // MDT préfère le domaine quand les deux sont donnés.
        if (workgroup is not null && preset.Domain.Mode == DomainJoinMode.None)
        {
            (preset.Domain.Mode, preset.Domain.Workgroup) = (DomainJoinMode.Workgroup, workgroup);
            given.AddRange(["domain.mode", "domain.workgroup"]);
        }

        return new PresetImport(PresetImportKind.DeploymentToolkit, source, preset) { Given = given, NotImported = missing };
    }

    private static void ComputerName(Preset preset, string value, PresetImportOptions options) =>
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

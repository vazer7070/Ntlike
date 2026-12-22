using System.Xml;
using System.Xml.Linq;
using Ntlike.Core.Drivers;
using Ntlike.Core.Execution;
using Ntlike.Core.Files;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Desktop;

/// <summary>Profil Wi-Fi exporté par Windows.</summary>
/// <param name="Security">Authentification du profil (ex. « WPA2 entreprise »).</param>
/// <param name="HasPlainKey">La clé du réseau est lisible dans le fichier.</param>
public sealed record WifiFact(string Ssid, string Security, bool HasPlainKey);

/// <summary>Valeur de registre d'une stratégie.</summary>
public sealed record PolicyValueFact(string Key, string Name, string Data);

/// <summary>Contenu d'une stratégie de groupe.</summary>
/// <param name="Name">Nom de la GPO sauvegardée, ou null.</param>
/// <param name="Files">Fichiers de sécurité et d'audit appliqués à la post-installation.</param>
public sealed record PolicyFact(string? Name, IReadOnlyList<PolicyValueFact> Values, IReadOnlyList<string> Files);

/// <summary>Ce que les fichiers des ajouts contiennent. Chaque lecture porte sur le premier élément de sa liste.</summary>
internal static class AdditionFacts
{
    /// <summary>Noms des polices, tels que Windows les affiche.</summary>
    public static object? Fonts(PlanContext context, IReadOnlyList<PlanStep> steps) => Operations(steps)
        .Where(o => o.Key.EndsWith(@"\Windows NT\CurrentVersion\Fonts", StringComparison.OrdinalIgnoreCase))
        .Select(o => o.Name ?? string.Empty)
        .Order(StringComparer.CurrentCultureIgnoreCase)
        .ToList();

    public static object? Wifi(PlanContext context, IReadOnlyList<PlanStep> steps)
    {
        if (context.Preset.Additions.WifiProfiles[0].ProfileFile is not { Length: > 0 } file
            || context.Inputs.TryReadText(FilesPlanner.ResolveInputPath(context, file)) is not { } text
            || Parse(text)?.Root is not { Name.LocalName: "WLANProfile" } profile)
        {
            return null;
        }

        string? Value(string name) => profile.Descendants().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim();
        var ssid = profile.Descendants().FirstOrDefault(e => e.Name.LocalName == "SSID")?.Elements().FirstOrDefault(e => e.Name.LocalName == "name")?.Value;
        return new WifiFact(ssid ?? Value("name") ?? string.Empty, WifiSecurityName(Value("authentication")), Value("keyMaterial") is { Length: > 0 } && Value("protected") == "false");
    }

    /// <summary>Noms de pilote annoncés par le .inf d'une imprimante.</summary>
    public static object? PrinterDrivers(PlanContext context, IReadOnlyList<PlanStep> steps)
    {
        if (context.Preset.Additions.Printers[0].DriverInf is not { Length: > 0 } file
            || context.Inputs.TryReadBytes(FilesPlanner.ResolveInputPath(context, file)) is not { } content)
        {
            return null;
        }

        var inf = InfParser.Parse(InfParser.Decode(content));
        return inf.GetSection("Manufacturer")
            .Where(l => l.Values.Count > 0)
            .SelectMany(l => l.Values.Skip(1).Where(d => d.Length > 0).Select(d => l.Values[0] + "." + d).Prepend(l.Values[0]))
            .SelectMany(inf.GetSection)
            .Select(l => inf.Substitute(l.Key ?? string.Empty).Trim().Trim('"'))
            .Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static object? Policy(PlanContext context, IReadOnlyList<PlanStep> steps)
    {
        var values = Operations(steps)
            .Select(o => new PolicyValueFact(OnlineKey(o.Key), string.IsNullOrEmpty(o.Name) ? "(par défaut)" : o.Name, o.Kind switch
            {
                RegistryOperationKind.DeleteKey => "Clé supprimée",
                RegistryOperationKind.DeleteValue => "Supprimée",
                _ when o.Sensitive || SecretMasker.IsSensitiveName(o.Name) => "***",
                _ => (o.Data ?? string.Empty).Replace('\n', ' '),
            }))
            .ToList();
        var files = steps.SelectMany(s => s.Actions).OfType<CopyAction>().Select(c => WinPath.GetFileName(c.Source)).ToList();
        var folder = FilesPlanner.ResolveInputPath(context, context.Preset.Additions.Policies[0].Path);
        var backup = context.Inputs.TryReadText(WinPath.Combine(folder, "bkupInfo.xml"));
        var name = backup is null ? null : Parse(backup)?.Descendants().FirstOrDefault(e => e.Name.LocalName == "GPODisplayName")?.Value.Trim();
        return values.Count == 0 && files.Count == 0 ? null : new PolicyFact(string.IsNullOrEmpty(name) ? null : name, values, files);
    }

    private static IEnumerable<RegistryOperation> Operations(IReadOnlyList<PlanStep> steps) =>
        steps.SelectMany(s => s.Actions).OfType<ApplyRegistryAction>().SelectMany(a => a.Operations);

    /// <summary>Clé telle qu'elle sera sur le poste.</summary>
    private static string OnlineKey(string key)
    {
        foreach (var (hive, online) in new[]
        {
            (OfflineHiveKind.DefaultUser, "HKCU"),
            (OfflineHiveKind.Software, @"HKLM\SOFTWARE"),
            (OfflineHiveKind.System, @"HKLM\SYSTEM"),
        })
        {
            var root = OfflineHives.MountedRoot(hive);
            if (key.StartsWith(root + @"\", StringComparison.OrdinalIgnoreCase))
            {
                return online + key[root.Length..].Replace(OfflineHives.ControlSetToken, "CurrentControlSet", StringComparison.OrdinalIgnoreCase);
            }
        }

        return key;
    }

    private static string WifiSecurityName(string? authentication) => authentication switch
    {
        "open" => "Ouvert",
        "shared" => "WEP",
        "WPA" => "WPA entreprise",
        "WPAPSK" => "WPA personnel",
        "WPA2" => "WPA2 entreprise",
        "WPA2PSK" => "WPA2 personnel",
        "WPA3SAE" => "WPA3 personnel",
        "WPA3ENT" or "WPA3ENT192" or "WPA3" => "WPA3 entreprise",
        "OWE" => "Ouvert chiffré",
        null or "" => "Inconnue",
        _ => authentication,
    };

    private static XDocument? Parse(string text)
    {
        try
        {
            return XDocument.Parse(text);
        }
        catch (XmlException)
        {
            return null;
        }
    }
}

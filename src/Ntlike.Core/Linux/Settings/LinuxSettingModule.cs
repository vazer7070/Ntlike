using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Identity;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Linux.Settings;

/// <summary>Réglages (<c>linux.settings</c>).</summary>
/// <remarks>Les valeurs libres passent après le catalogue : elles l'emportent.</remarks>
public sealed partial class LinuxSettingModule : LinuxModule
{
    private const string Root = "linux.settings";

    /// <summary>Fichiers que les installeurs réécrivent dans le système copié : leurs réglages sont refaits à la fin de l'installation.</summary>
    private static readonly string[] Rewritten =
    [
        "/etc/hostname", "/etc/hosts", "/etc/default/keyboard", "/etc/vconsole.conf", "/etc/default/locale", "/etc/locale.conf", "/etc/timezone",
        "/etc/default/grub", "/etc/default/grub.d/", "/etc/fstab", "/etc/crypttab", "/etc/netplan/", "/etc/network/interfaces", "/etc/NetworkManager/system-connections/",
        "/etc/apt/sources.list", "/etc/apt/sources.list.d/", "/etc/cloud/", "/etc/kernel/cmdline", "/etc/machine-id",
    ];

    [GeneratedRegex(@"^[A-Za-z0-9_-]+([./][A-Za-z0-9_*:@-]+)+$", RegexOptions.CultureInvariant)]
    private static partial Regex SysctlName();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex VariableName();

    [GeneratedRegex(@"^(\*|%[A-Za-z0-9_.-]*|@?[A-Za-z0-9_.$:-]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex LimitDomain();

    [GeneratedRegex(@"^[a-z]+$", RegexOptions.CultureInvariant)]
    private static partial Regex LimitItem();

    [GeneratedRegex(@"^(-?[0-9]+|unlimited|infinity)$", RegexOptions.CultureInvariant)]
    private static partial Regex LimitValue();

    [GeneratedRegex(@"^[a-zA-Z][-+!=~^$]*\s+""?/", RegexOptions.CultureInvariant)]
    private static partial Regex TemporaryFile();

    public override string Section => "settings";

    public override IEnumerable<string> Describe(LinuxOptions options)
    {
        var settings = options.Settings;
        return LinuxModules.Count(
            settings.Apply.Count + settings.Sysctl.Count + settings.Values.Count + settings.Environment.Count + settings.Limits.Count + settings.TemporaryFiles.Count,
            "réglage", "réglages");
    }

    public override void Check(LinuxCheckContext context)
    {
        var settings = context.Options.Settings;
        CheckCatalog(context, settings.Apply);
        for (var i = 0; i < settings.Sysctl.Count; i++)
        {
            var path = PresetPath.Index(Root + ".sysctl", i);
            if (!SysctlName().IsMatch(settings.Sysctl[i].Name))
            {
                context.Error("NTL-LSET-108", path + ".name", $"Paramètre du noyau « {settings.Sysctl[i].Name} » impossible.");
            }

            CheckLine(context, settings.Sysctl[i].Value, path + ".value");
        }

        for (var i = 0; i < settings.Values.Count; i++)
        {
            var value = settings.Values[i];
            var path = PresetPath.Index(Root + ".values", i);
            if (LinuxPath.Problem(value.File) is { } problem)
            {
                context.Error("NTL-LSET-109", path + ".file", $"Fichier « {value.File} » : {problem}.");
            }

            if (string.IsNullOrWhiteSpace(value.Key))
            {
                context.Error("NTL-LSET-110", path + ".key", "Clé vide.");
            }

            CheckLine(context, value.Key, path + ".key");
            CheckLine(context, value.Section, path + ".section");
            CheckLine(context, value.Separator, path + ".separator");
            CheckLine(context, value.Value, path + ".value");
            if (value.Separator.Length > 0 && !value.Separator.Any(c => c is '=' or ':' || char.IsWhiteSpace(c)))
            {
                context.Warn("NTL-LSET-115", path + ".separator", $"Signe « {value.Separator} » inhabituel : la ligne sera ajoutée sans remplacer l'ancienne.");
            }
        }

        for (var i = 0; i < settings.Environment.Count; i++)
        {
            var path = PresetPath.Index(Root + ".environment", i);
            if (!VariableName().IsMatch(settings.Environment[i].Name))
            {
                context.Error("NTL-LSET-112", path + ".name", $"Variable « {settings.Environment[i].Name} » impossible.");
            }

            CheckLine(context, settings.Environment[i].Value, path + ".value");
        }

        for (var i = 0; i < settings.Limits.Count; i++)
        {
            var limit = settings.Limits[i];
            if (!LimitDomain().IsMatch(limit.Domain) || !LimitItem().IsMatch(limit.Item) || !LimitValue().IsMatch(limit.Value))
            {
                context.Error("NTL-LSET-113", PresetPath.Index(Root + ".limits", i), $"Limite « {limit.Domain} {limit.Item} {limit.Value} » impossible.");
            }
        }

        for (var i = 0; i < settings.TemporaryFiles.Count; i++)
        {
            if (!TemporaryFile().IsMatch(settings.TemporaryFiles[i]) || settings.TemporaryFiles[i].Contains('\n', StringComparison.Ordinal))
            {
                context.Error("NTL-LSET-114", PresetPath.Index(Root + ".temporaryFiles", i), "Règle impossible (exemple : d /srv/echange 1777 root root 7d).");
            }
        }
    }

    public override IEnumerable<LinuxStep> Plan(LinuxPlanContext context)
    {
        var settings = context.Options.Settings;
        var items = LinuxSettingScript.Items(settings.Apply);
        if (LinuxSettingScript.Packages(items) is { Length: > 0 } packages)
        {
            yield return new LinuxStep
            {
                Name = "settings-packages",
                Title = "Paquets des réglages",
                Phase = PlanPhase.EnableFeatures,
                Stage = LinuxStage.Install,
                Lines = items.Where(i => i.Setting.Operations.Any(o => o.Op == LinuxSettingOperationKind.Package)).Select(i => i.Setting.Name).ToList(),
                Body = packages,
                NeedsNetwork = true,
            };
        }

        var body = LinuxSettingScript.Apply(items);
        var lines = items.Select(Describe).ToList();
        AddFree(settings, body, lines, _ => true);
        if (body.Count > 0)
        {
            yield return Step(LinuxMoment.Image, body, lines, items.Any(i => i.Setting.Operations.Any(o => o.Network)));
        }

        if (LinuxIdentityModule.IsRewritten(context))
        {
            var chosen = items.Where(i => i.Setting.Operations.Any(o => IsRewritten(o, context.Image.Family))).ToList();
            body = LinuxSettingScript.Apply(chosen, o => IsRewritten(o, context.Image.Family));
            lines = chosen.Select(Describe).ToList();
            AddFree(settings, body, lines, IsRewritten);
            if (body.Count > 0)
            {
                foreach (var moment in LinuxIdentityModule.Moments(context).Where(m => m != LinuxMoment.Image))
                {
                    yield return Step(moment, body, lines, network: false);
                }
            }
        }

        if (LinuxSettingScript.FirstBoot(items) is { Count: > 0 } later)
        {
            yield return new LinuxStep
            {
                Name = "settings-first-boot",
                Title = "Réglages du premier démarrage",
                Phase = PlanPhase.PostSetup,
                Moment = LinuxMoment.FirstBoot,
                Stage = LinuxStage.Settings,
                Lines = items.Where(i => i.Setting.Operations.Any(o => o.FirstBoot)).Select(Describe).ToList(),
                Body = string.Join('\n', later),
                ContinueOnError = true,
            };
        }
    }

    /// <summary>L'installeur réécrit ce fichier.</summary>
    internal static bool IsRewritten(string? path) =>
        path is not null && Rewritten.Any(r => r[^1] == '/' ? path.StartsWith(r, StringComparison.Ordinal) : path == r);

    /// <summary>Ailleurs que chez Debian et Ubuntu, les paramètres du noyau vont dans <c>/etc/default/grub</c>, que l'installeur écrit.</summary>
    private static bool IsRewritten(LinuxSettingOperation o, LinuxFamily family) => o.Op switch
    {
        LinuxSettingOperationKind.KernelArgument or LinuxSettingOperationKind.Grub => family != LinuxFamily.Debian,
        LinuxSettingOperationKind.File or LinuxSettingOperationKind.Link or LinuxSettingOperationKind.Mode => IsRewritten(o.Path),
        LinuxSettingOperationKind.Ini or LinuxSettingOperationKind.KeyValue or LinuxSettingOperationKind.Json => IsRewritten(o.File),
        _ => false,
    };

    private static string Describe(LinuxSettingScript.Item item) => item.Value is { } value
        ? $"{item.Setting.Name} : {item.Setting.Input!.Choices.FirstOrDefault(c => c.Value == value)?.Label ?? value}{(item.Setting.Input.Unit is { } unit ? " " + unit : string.Empty)}"
        : item.Setting.Name;

    private static LinuxStep Step(LinuxMoment moment, List<string> body, List<string> lines, bool network) => new()
    {
        Name = "settings",
        Title = "Réglages",
        Phase = moment == LinuxMoment.Image ? PlanPhase.Settings : PlanPhase.PostSetup,
        Moment = moment,
        Stage = LinuxStage.Settings,
        Lines = lines,
        Body = string.Join('\n', [.. body, "ntl_setting_finish"]),
        NeedsNetwork = network,
    };

    private static void AddFree(LinuxSettingOptions settings, List<string> body, List<string> lines, Func<string, bool> chosen)
    {
        if (chosen("/etc/sysctl.d/"))
        {
            foreach (var item in settings.Sysctl)
            {
                body.Add($"ntl_setting_sysctl {LinuxShell.Quote(item.Name)} {LinuxShell.Quote(item.Value)}");
                lines.Add($"{item.Name} = {item.Value}");
            }

            foreach (var item in settings.Environment)
            {
                body.Add($"ntl_setting_environment {LinuxShell.Quote(item.Name)} {LinuxShell.Quote(item.Value)}");
                lines.Add($"Variable {item.Name}={item.Value}");
            }

            if (settings.Limits.Count > 0)
            {
                var limits = settings.Limits.Select(l => $"{l.Domain} {l.Kind switch { LinuxLimitKind.Soft => "soft", LinuxLimitKind.Hard => "hard", _ => "-" }} {l.Item} {l.Value}").ToList();
                body.Add($"ntl_write /etc/security/limits.d/zz-ntlike.conf 0644 {LinuxShell.Quote(string.Join('\n', limits) + "\n")}");
                lines.AddRange(limits.Select(l => "Limite " + l));
            }

            if (settings.TemporaryFiles.Count > 0)
            {
                body.Add($"ntl_write /etc/tmpfiles.d/zz-ntlike.conf 0644 {LinuxShell.Quote(string.Join('\n', settings.TemporaryFiles) + "\n")}");
                lines.AddRange(settings.TemporaryFiles.Select(l => "Fichiers temporaires : " + l));
            }
        }

        // Une clé citée plusieurs fois donne autant de lignes (« Environment= », « HostKey »…).
        foreach (var group in settings.Values.Where(v => chosen(v.File)).GroupBy(v => (v.File, Section: v.Section ?? string.Empty, v.Key)))
        {
            var written = group.Where(v => v.Value is not null).Select(Line).ToList();
            body.Add($"ntl_value {LinuxShell.Quote(group.Key.File)} {LinuxShell.Quote(group.Key.Section)} {LinuxShell.Quote(group.Key.Key)} {LinuxShell.Quote(string.Join('\n', written))}");
            var place = group.Key.Section.Length > 0 ? $"{group.Key.File} [{group.Key.Section}]" : group.Key.File;
            lines.AddRange(written.Count == 0 ? [$"{place} : {group.Key.Key} retiré"] : written.Select(l => $"{place} : {l}"));
        }
    }

    private static string Line(LinuxConfigValue value) => value.Key + (value.Separator.Length == 0 ? "=" : value.Separator) + value.Value;

    private static void CheckLine(LinuxCheckContext context, string? value, string path)
    {
        if (value?.AsSpan().IndexOfAny("\r\n\0") >= 0)
        {
            context.Error("NTL-LSET-111", path, "Le texte doit tenir sur une ligne.");
        }
    }

    private static void CheckCatalog(LinuxCheckContext context, List<string> apply)
    {
        var families = LinuxSettingCatalog.FamiliesOf(context.Image);
        var targets = new Dictionary<string, (string Value, LinuxSetting Setting)>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < apply.Count; i++)
        {
            var path = PresetPath.Index(Root + ".apply", i);
            var choice = LinuxSettingChoiceText.Parse(apply[i]);
            if (LinuxSettingCatalog.Default.Find(choice.Id) is not { } setting)
            {
                context.Error("NTL-LSET-101", path, $"Réglage « {choice.Id} » inconnu.");
                continue;
            }

            if (!seen.Add(setting.Id))
            {
                context.Warn("NTL-LSET-105", path, $"« {setting.Name} » en double : la dernière valeur compte.");
                continue;
            }

            var value = LinuxSettingCatalog.Value(setting, choice.Value);
            if (LinuxSettingCatalog.Problem(setting, value) is { } problem)
            {
                context.Error("NTL-LSET-102", path, value is null ? $"« {setting.Name} » : valeur {problem}." : $"« {setting.Name} » : valeur « {value} » impossible, {problem}.");
                continue;
            }

            if (choice.Value is not null && setting.Input is null)
            {
                context.Warn("NTL-LSET-104", path, $"« {setting.Name} » n'attend pas de valeur.");
            }
            else if (setting.Input is { Type: LinuxSettingInputType.Integer } input && int.Parse(value!, System.Globalization.CultureInfo.InvariantCulture) is var number && (number < input.Min || number > input.Max))
            {
                context.Warn("NTL-LSET-103", path, $"« {setting.Name} » : {number} est hors de l'intervalle habituel ({input.Min} à {input.Max}).");
            }

            if (!setting.Concerns(families))
            {
                context.Warn("NTL-LSET-107", path, $"« {setting.Name} » ne concerne pas cette distribution.");
                continue;
            }

            foreach (var operation in setting.Operations.Where(o => families.Count == 0 || o.Families.Count == 0 || o.Families.Any(families.Contains)))
            {
                if (Target(operation, setting, value) is not { } target)
                {
                    continue;
                }

                if (targets.TryGetValue(target.Name, out var other) && other.Value != target.Value && !ReferenceEquals(other.Setting, setting))
                {
                    context.Warn("NTL-LSET-106", path, $"« {setting.Name} » contredit « {other.Setting.Name} ».");
                    break;
                }

                targets.TryAdd(target.Name, (target.Value, setting));
            }
        }
    }

    /// <summary>Ce qu'une opération fixe : deux réglages qui donnent deux valeurs à la même cible se contredisent.</summary>
    internal static (string Name, string Value)? Target(LinuxSettingOperation o, LinuxSetting setting, string? value)
    {
        var text = LinuxSettingScript.Fill(o.Text ?? o.State ?? o.Content ?? o.Target ?? o.Mode ?? o.Add ?? string.Empty, setting, value);
        return o.Op switch
        {
            _ when o.Append || o.Key?.EndsWith("::", StringComparison.Ordinal) == true => null,
            LinuxSettingOperationKind.Dconf => ($"dconf {o.Db} {o.Path}{o.Key}", text),
            LinuxSettingOperationKind.Ini or LinuxSettingOperationKind.KeyValue => ($"key {o.File} [{o.Section}] {o.Key}", text),
            LinuxSettingOperationKind.Sysctl => ($"sysctl {o.Key}", text),
            LinuxSettingOperationKind.Unit => ($"unit {o.Scope} {o.Name}", text),
            LinuxSettingOperationKind.File or LinuxSettingOperationKind.Link => ($"file {o.Path}", text),
            LinuxSettingOperationKind.Json => ($"json {o.File} {o.Pointer}", text),
            LinuxSettingOperationKind.Xfconf => ($"xfconf {o.Channel} {o.Property}", text),
            LinuxSettingOperationKind.KernelArgument when !text.StartsWith("console=", StringComparison.Ordinal) => ($"kernel {(o.Remove ?? text).Split('=')[0]}", o.Remove is null ? text : "-"),
            LinuxSettingOperationKind.Grub => ($"grub {o.Key}", text),
            LinuxSettingOperationKind.Mode => ($"mode {o.Path}", text),
            _ => null,
        };
    }
}

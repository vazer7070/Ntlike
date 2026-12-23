using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Linux.Services;

/// <summary>Unités systemd et tâches planifiées (<c>linux.services</c>).</summary>
/// <remarks>Les unités sont écrites avec les autres réglages ; leur état est fixé après les logiciels, qui en ajoutent, et avant les scripts de l'utilisateur.</remarks>
public sealed partial class LinuxServiceModule : LinuxModule
{
    private const string Root = "linux.services";

    [GeneratedRegex(@"^[A-Za-z0-9_.-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex TaskName();

    [GeneratedRegex(@"^[A-Za-z0-9_.][A-Za-z0-9_.@\\-]*\$?$", RegexOptions.CultureInvariant)]
    private static partial Regex UserName();

    [GeneratedRegex(@"^\s*\[[A-Za-z][A-Za-z0-9-]*\]\s*$", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex SectionHeader();

    public override string Section => "services";

    public override IEnumerable<string> Describe(LinuxOptions options)
    {
        var services = options.Services;
        return
        [
            .. LinuxModules.Count(services.Enable.Count, "service activé", "services activés"),
            .. LinuxModules.Count(services.Disable.Count, "désactivé", "désactivés"),
            .. LinuxModules.Count(services.Mask.Count, "bloqué", "bloqués"),
            .. LinuxModules.Count(services.Add.Count + services.Override.Count, "unité écrite", "unités écrites"),
            .. LinuxModules.Count(services.Tasks.Count, "tâche", "tâches"),
        ];
    }

    public override void Check(LinuxCheckContext context)
    {
        var services = context.Options.Services;
        var lists = new (string Property, List<string> Names)[]
        {
            ("enable", services.Enable), ("disable", services.Disable), ("mask", services.Mask), ("unmask", services.Unmask),
        };
        foreach (var (property, names) in lists)
        {
            for (var i = 0; i < names.Count; i++)
            {
                if (LinuxUnitName.Problem(names[i]) is { } problem)
                {
                    context.Error("NTL-LSVC-101", PresetPath.Index($"{Root}.{property}", i), $"Unité « {names[i]} » : {problem}.");
                }
                else if (property is "disable" or "mask")
                {
                    CheckStopped(context, services, names[i], PresetPath.Index($"{Root}.{property}", i), property == "mask");
                }
            }
        }

        CheckUnits(context, services.Add, Root + ".add");
        CheckUnits(context, services.Override, Root + ".override");
        CheckTasks(context, services);
        if (services.DefaultTarget is { Length: > 0 } target && (LinuxUnitName.FileProblem(target) is not null || !target.EndsWith(".target", StringComparison.Ordinal)))
        {
            context.Error("NTL-LSVC-109", Root + ".defaultTarget", $"Démarrage « {target} » impossible (exemple : multi-user.target).");
        }
    }

    public override IEnumerable<LinuxStep> Plan(LinuxPlanContext context)
    {
        var services = context.Options.Services;
        var body = new List<string>();
        var lines = new List<string>();
        foreach (var unit in services.Add)
        {
            body.Add($"ntl_service_write {LinuxShell.Quote(LinuxUnitName.Full(unit.Name))} {LinuxShell.Quote(Text(unit.Content))}");
            lines.Add("Ajouter " + LinuxUnitName.Full(unit.Name));
        }

        // Plusieurs compléments de la même unité forment un seul fichier.
        foreach (var unit in services.Override.GroupBy(u => LinuxUnitName.Full(u.Name), StringComparer.Ordinal))
        {
            body.Add($"ntl_service_override {LinuxShell.Quote(unit.Key)} {LinuxShell.Quote(string.Concat(unit.Select(u => Text(u.Content))))}");
            lines.Add("Compléter " + unit.Key);
        }

        foreach (var task in services.Tasks)
        {
            var timer = string.Concat((LinuxSchedule.Timer(task.Schedule) ?? []).Select(l => l + "\n"));
            body.Add($"ntl_service_task {LinuxShell.Quote(task.Name)} {LinuxShell.Quote(task.User is { Length: > 0 } user ? user : "root")} {(task.Persistent ? "true" : "false")} {LinuxShell.Quote(timer)} {LinuxShell.Quote(Script(task.Command))}");
            lines.Add($"Tâche {task.Name} : {task.Schedule}");
        }

        if (body.Count > 0)
        {
            yield return Step("services-units", "Unités systemd", LinuxStage.Services, body, lines);
        }

        (body, lines) = ([], []);
        foreach (var (verb, names, title) in new[]
        {
            ("unmask", services.Unmask, "Autoriser"),
            ("disable", (IReadOnlyList<string>)[.. services.Disable, .. services.Add.Where(u => !u.Enabled).Select(u => u.Name), .. services.Tasks.Where(t => !t.Enabled).Select(t => t.Name + ".timer")], "Désactiver"),
            ("mask", services.Mask, "Bloquer"),
            ("enable", [.. services.Add.Where(u => u.Enabled).Select(u => u.Name), .. services.Tasks.Where(t => t.Enabled).Select(t => t.Name + ".timer"), .. services.Enable], "Activer"),
        })
        {
            if (names.Where(n => n.Length > 0).Select(LinuxUnitName.Full).Distinct(StringComparer.Ordinal).ToList() is { Count: > 0 } units)
            {
                body.Add($"ntl_service_apply {verb} {string.Join(' ', units.Select(LinuxShell.Quote))}");
                lines.AddRange(units.Select(u => $"{title} {u}"));
            }
        }

        if (services.DefaultTarget is { Length: > 0 } target)
        {
            body.Add("ntl_service_default " + LinuxShell.Quote(target));
            lines.Add("Démarrer sur " + target);
        }

        if (body.Count > 0)
        {
            yield return Step("services", "Services", LinuxStage.Scripts, body, lines);
        }
    }

    private static LinuxStep Step(string name, string title, LinuxStage stage, List<string> body, List<string> lines) => new()
    {
        Name = name,
        Title = title,
        Phase = PlanPhase.Settings,
        Stage = stage,
        Lines = lines,
        Body = string.Join('\n', body),
    };

    /// <summary>Texte d'un fichier d'unité : fins de ligne LF, dernière ligne terminée.</summary>
    private static string Text(string content) => content.ReplaceLineEndings("\n").TrimEnd('\n') + "\n";

    private static string Script(string command) => Text(command.StartsWith("#!", StringComparison.Ordinal) ? command : "#!/bin/bash\n" + command);

    private static void CheckStopped(LinuxCheckContext context, LinuxServiceOptions services, string name, string path, bool mask)
    {
        var chosen = mask ? "bloquée" : "désactivée";
        if (services.Enable.Any(e => LinuxUnitName.Problem(e) is null && LinuxUnitName.Full(e) == LinuxUnitName.Full(name)))
        {
            context.Warn("NTL-LSVC-102", path, mask ? $"« {name} » est activée et bloquée : elle ne démarrera pas." : $"« {name} » est activée et désactivée : elle démarrera.");
        }
        else if (LinuxUnitName.IsPattern(name))
        {
            var essential = LinuxServiceCatalog.Default.Services.Where(s => s.IsEssential && s.Units.Any(u => LinuxUnitName.Matches(name, u))).ToList();
            if (essential.Count > 0)
            {
                context.Warn("NTL-LSVC-103", path, essential.Count == 1 ? $"« {name} » atteint un service essentiel." : $"« {name} » atteint {essential.Count} services essentiels.", string.Join(", ", essential.Select(s => s.Name)));
            }

            return;
        }

        if (LinuxServiceCatalog.Default.Find(name) is not { } service)
        {
            return;
        }

        if (service.IsEssential)
        {
            context.Warn("NTL-LSVC-103", path, $"« {service.Name} » {chosen} : le système en dépend.", service.Notes);
        }

        // La prise ou la minuterie du même service le démarre quand même.
        var stopped = services.Disable.Concat(services.Mask).Where(n => LinuxUnitName.Problem(n) is null).ToList();
        var others = service.Units.Where(u => !u.EndsWith(".service", StringComparison.Ordinal) && !stopped.Any(s => LinuxUnitName.Matches(s, u))).ToList();
        if (!mask && LinuxUnitName.Full(name).EndsWith(".service", StringComparison.Ordinal) && others.Count > 0)
        {
            context.Warn("NTL-LSVC-110", path, $"« {name} » peut encore être démarrée par {string.Join(", ", others)}.");
        }
    }

    private static void CheckUnits(LinuxCheckContext context, List<LinuxUnitFile> units, string root)
    {
        for (var i = 0; i < units.Count; i++)
        {
            var (unit, path) = (units[i], PresetPath.Index(root, i));
            if (LinuxUnitName.FileProblem(unit.Name) is { } problem)
            {
                context.Error("NTL-LSVC-101", path + ".name", $"Unité « {unit.Name} » : {problem}.");
            }
            else if (root.EndsWith("add", StringComparison.Ordinal) && units.Take(i).Any(u => LinuxUnitName.Full(u.Name) == LinuxUnitName.Full(unit.Name)))
            {
                context.Warn("NTL-LSVC-104", path + ".name", $"Unité « {unit.Name} » en double : la dernière compte.");
            }

            if (!SectionHeader().IsMatch(unit.Content))
            {
                context.Error("NTL-LSVC-105", path + ".content", $"Contenu de « {unit.Name} » sans section (exemple : [Service]).");
            }
        }
    }

    private static void CheckTasks(LinuxCheckContext context, LinuxServiceOptions services)
    {
        for (var i = 0; i < services.Tasks.Count; i++)
        {
            var (task, path) = (services.Tasks[i], PresetPath.Index(Root + ".tasks", i));
            if (!TaskName().IsMatch(task.Name))
            {
                context.Error("NTL-LSVC-106", path + ".name", task.Name.Length == 0 ? "Tâche sans nom." : $"Tâche « {task.Name} » : lettres sans accent, chiffres, points et tirets seulement.");
            }
            else if (services.Tasks.Take(i).Any(t => t.Name == task.Name))
            {
                context.Warn("NTL-LSVC-104", path + ".name", $"Tâche « {task.Name} » en double : la dernière compte.");
            }

            if (LinuxSchedule.Timer(task.Schedule) is null)
            {
                context.Error("NTL-LSVC-107", path + ".schedule", $"Moment « {task.Schedule} » impossible (exemples : daily, Mon *-*-* 03:00, 0 3 * * 1).");
            }

            if (string.IsNullOrWhiteSpace(task.Command))
            {
                context.Error("NTL-LSVC-108", path + ".command", $"Tâche « {task.Name} » sans commande.");
            }

            if (task.User.Length > 0 && !UserName().IsMatch(task.User))
            {
                context.Error("NTL-LSVC-111", path + ".user", $"Compte « {task.User} » impossible.");
            }
        }
    }
}

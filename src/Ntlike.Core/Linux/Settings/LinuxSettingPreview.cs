using Ntlike.Core.Serialization;

namespace Ntlike.Core.Linux.Settings;

/// <summary>Ce qu'une opération d'un réglage écrit dans l'image.</summary>
/// <param name="Target">Fichier, unité, schéma GSettings ou paramètre.</param>
/// <param name="Text">Lignes ou valeurs écrites.</param>
public sealed record LinuxSettingEffect(string Target, string Text);

/// <summary>Effets d'un réglage du catalogue, en clair et en réglages libres.</summary>
public static class LinuxSettingPreview
{
    /// <summary>Effets, dans l'ordre du catalogue.</summary>
    /// <param name="setting">Réglage.</param>
    /// <param name="value">Valeur du preset ; null = celle du catalogue.</param>
    /// <param name="families">Distributions de l'image ; vide = toutes.</param>
    public static IReadOnlyList<LinuxSettingEffect> Of(LinuxSetting setting, string? value, IReadOnlyCollection<string> families)
    {
        ArgumentNullException.ThrowIfNull(setting);
        value = LinuxSettingCatalog.Value(setting, value) ?? "…";
        // Les navigateurs d'une même famille ont chacun leur fichier, avec les mêmes valeurs.
        var json = setting.Operations.Where(o => o.Op == LinuxSettingOperationKind.Json).Select(o => o.File!).ToHashSet(StringComparer.Ordinal);
        return
        [
            .. Operations(setting, families).Select(o => Describe(o, setting, value)).Distinct()
                .GroupBy(e => e.Target, StringComparer.Ordinal).Select(g => new LinuxSettingEffect(g.Key, string.Join('\n', g.Select(e => e.Text))))
                .GroupBy(e => json.Contains(e.Target) ? e.Text : e.Target, StringComparer.Ordinal).Select(g => new LinuxSettingEffect(string.Join('\n', g.Select(e => e.Target)), g.First().Text)),
        ];
    }

    /// <summary>
    /// Mêmes changements écrits avec <c>linux.settings.values</c> et <c>sysctl</c>, modifiables un par un ; false si le réglage fait autre
    /// chose qu'écrire des clés, si sa valeur manque, ou s'il dépend du bureau, d'un fichier de l'image ou d'une distribution inconnue.
    /// </summary>
    public static bool TryExpand(LinuxSetting setting, string? value, IReadOnlyCollection<string> families, out LinuxSettingOptions expanded)
    {
        ArgumentNullException.ThrowIfNull(setting);
        expanded = new LinuxSettingOptions();
        value = LinuxSettingCatalog.Value(setting, value);
        var operations = Operations(setting, families).ToList();
        if (operations.Count == 0
            || LinuxSettingCatalog.Problem(setting, value) is not null
            || (families.Count == 0 && operations.Any(o => o.Families.Count > 0))
            || operations.Any(o => o.Op is not (LinuxSettingOperationKind.Ini or LinuxSettingOperationKind.KeyValue or LinuxSettingOperationKind.Sysctl) || o.Desktops.Count > 0 || o.Exists is not null || o.Missing is not null))
        {
            return false;
        }

        foreach (var o in operations)
        {
            var text = Fill(o.Text, setting, value);
            if (o.Op == LinuxSettingOperationKind.Sysctl)
            {
                expanded.Sysctl.Add(new LinuxSysctl { Name = o.Key!, Value = text });
                continue;
            }

            // La ligne du catalogue, coupée après la clé et son signe.
            var line = LinuxSettingScript.Line(o.Key!, text, o.Op == LinuxSettingOperationKind.Ini ? LinuxKeyFormat.Plain : o.Format)[o.Key!.Length..];
            var separator = line[..line.TakeWhile(c => c is '=' or ':' or ' ').Count()];
            expanded.Values.Add(new LinuxConfigValue { File = o.File!, Section = o.Section, Key = o.Key, Separator = separator, Value = line[separator.Length..] });
        }

        return true;
    }

    private static IEnumerable<LinuxSettingOperation> Operations(LinuxSetting setting, IReadOnlyCollection<string> families) =>
        setting.Operations.Where(o => families.Count == 0 || o.Families.Count == 0 || o.Families.Any(families.Contains));

    private static LinuxSettingEffect Describe(LinuxSettingOperation o, LinuxSetting setting, string? value)
    {
        var text = Fill(o.Text, setting, value);
        return o.Op switch
        {
            LinuxSettingOperationKind.Dconf => new(o.Schema!, $"{o.Key} = {LinuxSettingScript.Fill(o.Text ?? string.Empty, setting, value, LinuxSettingScript.Variant)}" + (o.Lock ? " (verrouillé)" : string.Empty)),
            LinuxSettingOperationKind.Ini => new(o.File!, $"[{o.Section}] {LinuxSettingScript.Line(o.Key!, text, LinuxKeyFormat.Plain)}"),
            LinuxSettingOperationKind.KeyValue => new(o.File!, LinuxSettingScript.Line(o.Key!, text, o.Format)),
            LinuxSettingOperationKind.Sysctl => new("sysctl", $"{o.Key} = {text}"),
            LinuxSettingOperationKind.Unit => new((o.Scope is "user" ? "user/" : string.Empty) + o.Name, o.State switch
            {
                "enabled" => "Activé",
                "masked" => "Bloqué",
                _ => "Désactivé",
            }),
            LinuxSettingOperationKind.File => new(o.Path!, Fill(o.Content, setting, value).TrimEnd('\n') is { Length: > 0 } content ? content : "Fichier vide"),
            LinuxSettingOperationKind.Json => new(o.File!, $"{o.Pointer?.TrimStart('/')} = {LinuxSettingScript.Json(o.Value, setting, value)?.ToJsonString(NtlikeJson.CompactOptions) ?? "null"}"),
            LinuxSettingOperationKind.Xfconf => new(o.Channel!, $"{o.Property} = {text}"),
            LinuxSettingOperationKind.KernelArgument => new("Noyau", string.Join(' ', new[] { o.Remove is null ? null : "sans " + o.Remove, Fill(o.Add, setting, value) }.Where(t => !string.IsNullOrEmpty(t)))),
            LinuxSettingOperationKind.Grub => new("/etc/default/grub", LinuxSettingScript.Line(o.Key!, text, LinuxKeyFormat.Plain)),
            LinuxSettingOperationKind.Package => new("Paquets", string.Join(", ", o.Install)),
            LinuxSettingOperationKind.Mode => new(o.Path!, "Droits " + o.Mode),
            LinuxSettingOperationKind.Link => new(o.Path!, "→ " + o.Target),
            _ => new(o.FirstBoot ? "Au premier démarrage" : "Commande", Fill(o.Run, setting, value)),
        };
    }

    private static string Fill(string? text, LinuxSetting setting, string? value) => LinuxSettingScript.Fill(text ?? string.Empty, setting, value);
}

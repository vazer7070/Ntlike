using Ntlike.Core.Catalog;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Components.System;

/// <summary>Scripts de retrait exécutés sur l'image montée (<c>Templates/Components</c>), communs à l'exécution et à l'export.</summary>
internal static class SystemScripts
{
    /// <summary>
    /// Script autonome : variable <c>$mount</c> et <paramref name="variables"/>, fonctions des motifs,
    /// fonctions communes, puis <paramref name="template"/>.
    /// </summary>
    public static string Build(PlanContext context, string template, params (string Name, object Value)[] variables)
    {
        var lines = new List<string>
        {
            "$ErrorActionPreference = 'Stop'",
            "$mount = " + Literal(context.RequireTarget().MountDirectory),
        };
        lines.AddRange(variables.Select(v => $"${v.Name} = {Literal(v.Value)}"));
        lines.Add(string.Empty);
        foreach (var text in new[] { RemovalPatterns.PowerShellFunctions, Template("Common.ps1"), Template(template) })
        {
            lines.AddRange(text.Split('\n'));
            lines.Add(string.Empty);
        }

        return PlanningSupport.Script(lines);
    }

    /// <summary>
    /// Variable <c>$protected</c> : motifs des fonctions protégées utiles à une liste (« fonction|motif »). Pour les services, tous :
    /// l'image dit de quels autres ils dépendent.
    /// </summary>
    public static (string Name, object Value) Protected(PlanContext context, RemovalList list)
    {
        var patterns = RemovalPatterns.Parse(RemovalLists.Of(context.Preset, list)).Keep;
        return ("protected", EffectiveRemovals.PatternsOf(context.Preset, list)
            .Where(p => list == RemovalList.Services || patterns.Contains(p.Pattern, StringComparer.OrdinalIgnoreCase))
            .Select(p => $"{p.Purpose}|{p.Pattern}")
            .ToList());
    }

    /// <summary>Modèle de <c>Templates/Components</c>, avec des fins de ligne LF.</summary>
    public static string Template(string name) =>
        EmbeddedTemplates.ReadText("Components/" + name).Replace("\r\n", "\n", StringComparison.Ordinal).TrimStart('\uFEFF').TrimEnd();

    /// <summary>Nom sous HKLM d'une ruche chargée par le plan, ex. <c>NTLIKE_SOFTWARE</c>.</summary>
    public static string HiveName(OfflineHiveKind hive, string? scope) => OfflineHives.MountKeyName(hive, scope);

    /// <summary>Texte, liste de textes ou booléen en PowerShell.</summary>
    public static string Literal(object value) => value switch
    {
        bool flag => flag ? "$true" : "$false",
        string text => PlanningSupport.PowerShellLiteral(text),
        IEnumerable<string> list => "@(" + string.Join(", ", list.Select(PlanningSupport.PowerShellLiteral)) + ")",
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Type de variable non pris en charge."),
    };
}

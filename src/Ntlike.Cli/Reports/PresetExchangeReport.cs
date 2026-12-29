using Ntlike.Core.Import;
using Spectre.Console;

namespace Ntlike.Cli.Reports;

/// <summary>Différence entre deux presets, en JSON ; un secret est masqué.</summary>
internal sealed record PresetDifferenceJson(string Part, PresetDifferenceKind Kind, string Path, string? Item, string? Before, string? After)
{
    public static List<PresetDifferenceJson> From(IEnumerable<PresetDifference> differences) => differences.Select(d => new PresetDifferenceJson(d.Part.Id, d.Kind, d.Path, d.Item, d.Before, d.After)).ToList();
}

/// <summary>Conflit d'une fusion, en JSON.</summary>
internal sealed record PresetConflictJson(string Path, string? Item, string? Current, string? Other, bool TookOther)
{
    public static List<PresetConflictJson> From(IEnumerable<PresetConflict> conflicts) => conflicts.Select(c => new PresetConflictJson(c.Path, c.Item, c.Current, c.Other, c.TookOther)).ToList();
}

/// <summary>Affichage des différences et des conflits, partie par partie, avec les noms et dans l'ordre des pages ; les chemins sont dans la sortie JSON.</summary>
internal static class PresetExchangeReport
{
    public static void Write(IAnsiConsole console, IReadOnlyList<PresetDifference> differences)
    {
        foreach (var part in PresetNames.InPageOrder(differences, d => d.Path).GroupBy(d => d.Part))
        {
            console.WriteMarkupLine($"[bold]{part.Key.Title}[/]");
            foreach (var difference in part)
            {
                console.WriteRawLine($"  {difference}");
            }
        }
    }

    public static void Write(IAnsiConsole console, IReadOnlyList<PresetConflict> conflicts)
    {
        if (conflicts.Count == 0)
        {
            return;
        }

        console.WriteMarkupLine($"[bold yellow]Conflits ({conflicts.Count})[/]");
        foreach (var conflict in PresetNames.InPageOrder(conflicts, c => c.Path))
        {
            console.WriteRawLine($"  {conflict} — gardé : {((conflict.TookOther ? conflict.OtherText : conflict.CurrentText) is { Length: > 0 } kept ? kept : "vide")}");
        }
    }
}

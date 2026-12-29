using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.Core.Presets;
using Ntlike.Core.Trials;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Scénario à cocher.</summary>
public sealed partial class TrialScenarioItem(TrialScenario scenario, Action changed) : ObservableObject
{
    private bool _loading;

    public TrialScenario Scenario { get; } = scenario;

    public string Label => TrialText.Name(Scenario);

    public string Description => Scenario switch
    {
        TrialScenario.TwoDisks => "Le second disque porte des données : il doit rester intact",
        TrialScenario.PowerCut => "Courant coupé pendant le premier démarrage",
        TrialScenario.Reinstall => "Installée une seconde fois sur la même machine",
        TrialScenario.Maintenance => "Mise à jour ou capacité ajoutée au système installé",
        _ => "Installation, premier démarrage, contrôles",
    };

    [ObservableProperty]
    private bool _isChecked;

    internal void Load(bool value)
    {
        _loading = true;
        IsChecked = value;
        _loading = false;
    }

    partial void OnIsCheckedChanged(bool value)
    {
        if (!_loading)
        {
            changed();
        }
    }
}

/// <summary>Moment de l'essai en cours.</summary>
/// <param name="Time">Temps depuis le démarrage de la machine.</param>
/// <param name="Text">Ce qui se passe.</param>
public sealed record TrialMomentRow(string Time, string Text);

/// <summary>Essai de la liste.</summary>
public sealed record TrialRow(StoredTrial Trial)
{
    public TrialReport Report => Trial.Report;

    public TrialCheckState State => Report.State;

    public string DateText => FrenchFormat.DateAndTime(Report.Started);

    public string Title => Report.Image.Preset.Length > 0 ? Report.Image.Preset : WinPath.GetFileName(Report.Image.Path);

    public string Verdict => Report.Verdict;

    public string Image => Report.Image.Kind == TrialMediaKind.Network ? "Réseau" : WinPath.GetFileName(Report.Image.Path);

    /// <summary>« ISO.iso · Installation, Deux disques · 34 min ».</summary>
    public string Description => string.Join(" · ", new[] { Image, string.Join(", ", Report.Results.Select(r => TrialText.Name(r.Scenario)).Distinct()), TrialText.Duration(Report.Seconds) }.Where(t => t.Length > 0));

    /// <summary>Nom dans la liste des essais à comparer.</summary>
    public string Label => $"{DateText}  {Title}";
}

/// <summary>Contrôle d'un essai, ou différence entre deux essais.</summary>
/// <param name="State">Résultat ; celui du second essai pour une différence.</param>
/// <param name="Section">Groupe, précédé du scénario s'il y en a plusieurs.</param>
/// <param name="Name">Contrôle.</param>
/// <param name="Before">Attendu, ou constaté dans l'autre essai.</param>
/// <param name="After">Constaté.</param>
/// <param name="Detail">Lignes de journal, ou null.</param>
public sealed record TrialCheckRow(TrialCheckState State, string Section, string Name, string Before, string After, string? Detail)
{
    public string StateText => TrialText.Name(State);

    internal static IReadOnlyList<TrialCheckRow> Of(TrialReport report) =>
    [
        .. report.Results.SelectMany(r => r.Checks.Select(c => new TrialCheckRow(
                c.State,
                Place(report.Results.Count > 1 ? TrialText.Name(r.Scenario) : null, c.Section),
                c.Name,
                c.Expected,
                c.Ignored ? $"{c.Actual} (ignoré)".Trim() : c.Actual,
                c.Detail.Length > 0 ? c.Detail : null)))
            .OrderBy(c => c.State switch { TrialCheckState.Failed => 0, TrialCheckState.Review => 1, TrialCheckState.Skipped => 2, _ => 3 }),
    ];

    /// <summary>Ce qui change de <paramref name="before"/> à <paramref name="after"/>.</summary>
    internal static IReadOnlyList<TrialCheckRow> Of(TrialReport before, TrialReport after)
    {
        var several = before.Results.Count > 1 || after.Results.Count > 1;
        return [.. TrialComparison.Compare(before, after).Differences.Select(d => new TrialCheckRow(d.After?.State ?? TrialCheckState.Skipped, Place(several ? d.Scenario : null, d.Section), d.Name, Text(d.Before), Text(d.After), d.After?.Detail is { Length: > 0 } detail ? detail : null))];

        static string Text(TrialCheck? check) => check is null ? "Absent" : check.Actual.Length == 0 ? TrialText.Name(check.State) : $"{TrialText.Name(check.State)} : {check.Actual}";
    }

    private static string Place(string? scenario, string section) => scenario is null ? section : $"{scenario}, {section}";
}

/// <summary>Machine gardée, ou restée d'un essai coupé.</summary>
public sealed record TrialMachineRow(TrialLeftover Machine)
{
    public string Name => Machine.Name.Length > 0 ? Machine.Name : Machine.Folder;

    public string Text => string.Join(" · ", new[] { Machine.Busy ? "Essai en cours" : Machine.Kept ? "Gardée" : "Essai coupé", Machine.Bytes > 0 ? FrenchFormat.Size(Machine.Bytes) : string.Empty }.Where(t => t.Length > 0));

    public bool CanRemove => !Machine.Busy;
}

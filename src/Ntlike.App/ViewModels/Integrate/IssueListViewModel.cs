using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Integrate;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>Remarque affichée près d'un champ ou sous une liste (validation du preset, analyse de fichiers…).</summary>
/// <param name="Code">Code stable du problème (documentation), ou null pour une remarque de l'interface.</param>
public sealed record IssueLine(IssueSeverity Severity, string Message, string? Code = null)
{
    /// <summary>Précision montrée dans l'infobulle, ou null.</summary>
    public string? Detail { get; init; }

    /// <summary>Icône de la gravité (en plus de la couleur).</summary>
    public string Glyph => GlyphFor(Severity);

    /// <summary>Infobulle : message, précision et code.</summary>
    public string ToolTip => string.Join(Environment.NewLine, new[] { Message, Detail, Code }.Where(s => !string.IsNullOrEmpty(s)));

    public static string GlyphFor(IssueSeverity severity) => severity switch
    {
        IssueSeverity.Error => "\uE783",
        IssueSeverity.Warning => "\uE7BA",
        _ => "\uE946",
    };

    /// <summary>Remarque du moteur, avec le vocabulaire de l'interface.</summary>
    public static IssueLine From(ValidationIssue issue)
    {
        ArgumentNullException.ThrowIfNull(issue);
        var (message, rest) = IntegrationText.Shorten(IntegrationText.WithoutHash(IntegrationText.ForInterface(issue.Message)));
        return new IssueLine(issue.Severity, message, issue.Code)
        {
            Detail = string.Join(Environment.NewLine, new[] { rest, issue.Detail is null ? null : IntegrationText.ForInterface(issue.Detail) }.OfType<string>())
                is { Length: > 0 } detail ? detail : null,
        };
    }
}

/// <summary>Remarques triées de la plus grave à la moins grave.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Integrate.IssueListView</c>.</remarks>
public sealed class IssueListViewModel : ObservableObject
{
    public ObservableCollection<IssueLine> Items { get; } = new();

    public int Count => Items.Count;

    /// <summary>Gravité la plus haute, ou null sans remarque.</summary>
    public IssueSeverity? Highest => Items.Count == 0 ? null : Items.Max(i => i.Severity);

    /// <summary>Tous les messages, un par ligne (infobulle).</summary>
    public string? Text => Items.Count == 0 ? null : string.Join("\n", Items.Select(i => i.Message));

    public void Set(IEnumerable<IssueLine> issues)
    {
        ArgumentNullException.ThrowIfNull(issues);
        var sorted = issues.Distinct().OrderByDescending(i => i.Severity).ToList();
        if (sorted.SequenceEqual(Items))
        {
            return;
        }

        Items.Clear();
        foreach (var issue in sorted)
        {
            Items.Add(issue);
        }

        OnPropertyChanged(string.Empty);
    }
}

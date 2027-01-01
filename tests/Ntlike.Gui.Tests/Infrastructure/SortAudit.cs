using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Ntlike.Core.Utilities;

namespace Ntlike.Gui.Tests.Infrastructure;

/// <summary>
/// Clique deux fois l'en-tête de chaque colonne triable et compare l'ordre des lignes avec ce qu'elles montrent : une taille, une version, un
/// nombre ou une date se rangent par leur valeur, un texte comme en français. La sélection et les cases suivent leur ligne.
/// </summary>
internal sealed partial class SortAudit
{
    /// <summary>Scénarios essayés pour une colonne dont les lignes montrent toutes la même chose.</summary>
    private const int Attempts = 3;

    /// <summary>Ce qu'appelle la souris : l'en-tête n'offre pas d'action à un lecteur d'écran.</summary>
    private static readonly MethodInfo Click = typeof(ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private readonly Dictionary<string, int> _tried = new(StringComparer.Ordinal);

    /// <summary>Colonnes triées avec au moins deux valeurs différentes.</summary>
    public HashSet<string> Sorted { get; } = new(StringComparer.Ordinal);

    /// <summary>Colonnes triées dont toutes les lignes se ressemblaient.</summary>
    public IEnumerable<string> Undecided => _tried.Keys.Except(Sorted);

    public List<string> Problems { get; } = [];

    public void SortAll(GuiSession session, string page, string scenario)
    {
        ArgumentNullException.ThrowIfNull(session);
        SortAll(session.Window, page, scenario);
        Problems.AddRange(session.TakeProblems().Select(p => $"{page} [{scenario}] : {p}"));
    }

    public void SortAll(DependencyObject root, string page, string scenario)
    {
        foreach (var grid in LayoutAudit.VisibleElements(root).OfType<DataGrid>().Where(g => g.Items.Count > 1 && g.CanUserSortColumns).ToList())
        {
            foreach (var header in LayoutAudit.VisibleElements(grid).OfType<DataGridColumnHeader>().Where(h => h.Column is { CanUserSort: true }).ToList())
            {
                var title = ButtonAudit.NameOf(header) is { Length: > 0 } name ? name : header.Column.SortMemberPath;
                var key = $"{page} | {System.Windows.Automation.AutomationProperties.GetName(grid)} | {title}";
                WindowWalk.Note("colonne " + key, scenario);
                if (Sorted.Contains(key) || _tried.GetValueOrDefault(key) >= Attempts)
                {
                    continue;
                }

                _tried[key] = _tried.GetValueOrDefault(key) + 1;
                Sort(grid, header, key, scenario);
            }

            if (grid.Items.SortDescriptions.Count > 0)
            {
                grid.Items.SortDescriptions.Clear();
                foreach (var column in grid.Columns)
                {
                    column.SortDirection = null;
                }

                WpfHost.Pump(TimeSpan.FromMilliseconds(1));
            }
        }
    }

    private void Sort(DataGrid grid, DataGridColumnHeader header, string key, string scenario, bool isAgain = false)
    {
        var column = header.Column;
        var (source, selected) = (grid.ItemsSource, grid.SelectedItem);
        var ticks = Ticks(grid);
        foreach (var direction in new[] { System.ComponentModel.ListSortDirection.Ascending, System.ComponentModel.ListSortDirection.Descending })
        {
            Click.Invoke(header, null);
            WpfHost.Pump(TimeSpan.FromMilliseconds(10));
            if (column.SortDirection != direction)
            {
                if (!isAgain && !ReferenceEquals(grid.ItemsSource, source))
                {
                    // Un contenu lu entre-temps a remplacé la liste, et son ordre avec elle : à refaire sur la nouvelle.
                    Sort(grid, header, key, scenario, isAgain: true);
                    return;
                }

                Problems.Add($"{key} [{scenario}] : le clic ne trie pas ({column.SortDirection?.ToString() ?? "aucun ordre"})");
                break;
            }

            // Un tableau groupé trie chaque groupe.
            var groups = Rows(grid).GroupBy(r => GroupOf(grid, r.Item)).Select(g => g.Select(r => TextOf(column.GetCellContent(r))).ToList()).ToList();
            if (direction == System.ComponentModel.ListSortDirection.Descending)
            {
                groups.ForEach(g => g.Reverse());
            }

            if (groups.Exists(g => g.Distinct(StringComparer.Ordinal).Count() > 1))
            {
                Sorted.Add(key);
            }

            if (groups.Select(g => Misplaced(g, KeyType(grid, column))).FirstOrDefault(p => p is not null) is { } problem)
            {
                Problems.Add($"{key} [{scenario}] : {problem}");
                break;
            }
        }

        if (!ReferenceEquals(grid.SelectedItem, selected))
        {
            Problems.Add($"{key} [{scenario}] : la sélection change");
        }

        foreach (var (item, state) in Ticks(grid))
        {
            if (ticks.TryGetValue(item, out var before) && before != state)
            {
                if (!isAgain)
                {
                    // Le calcul du preset a pu finir entre-temps : la même colonne, triée une seconde fois, ne doit plus rien changer.
                    column.SortDirection = null;
                    Sort(grid, header, key, scenario, isAgain: true);
                    return;
                }

                Problems.Add($"{key} [{scenario}] : une case ne suit pas sa ligne ({before} devient {state})");
                break;
            }
        }
    }

    /// <summary>Premier écart entre l'ordre des lignes et celui de ce qu'elles montrent ; null si l'ordre convient.</summary>
    /// <param name="keyType">Type de la valeur que WPF compare.</param>
    internal static string? Misplaced(IReadOnlyList<string> texts, Type? keyType)
    {
        ArgumentNullException.ThrowIfNull(texts);
        var filled = texts.Where(t => t.Length > 0).ToList();
        if (filled.Count == 0 || keyType is null)
        {
            return null;
        }

        var values = filled.Select(ValueOf).ToList();
        var known = values.OfType<(string Kind, double[] Value)>().ToList();
        if (known.Count > filled.Count / 2 && known.Select(v => v.Kind).Distinct().Count() == 1)
        {
            for (var i = 1; i < known.Count; i++)
            {
                if (Compare(known[i - 1].Value, known[i].Value) > 0)
                {
                    var shown = filled.Where(t => ValueOf(t) is not null).ToList();
                    return $"« {shown[i - 1]} » avant « {shown[i]} »";
                }
            }

            return keyType == typeof(string) && known[0].Kind != "nombre entier"
                ? $"« {filled[0]} » ({known[0].Kind}) est trié comme un texte"
                : keyType == typeof(string) ? $"« {filled[0]} » (nombre) est trié comme un texte" : null;
        }

        if (keyType != typeof(string))
        {
            return null;
        }

        for (var i = 1; i < filled.Count; i++)
        {
            if (string.Compare(filled[i - 1], filled[i], FrenchFormat.Culture, CompareOptions.IgnoreCase) > 0)
            {
                return $"« {filled[i - 1]} » avant « {filled[i]} »";
            }
        }

        return null;
    }

    private static int Compare(double[] left, double[] right)
    {
        for (var i = 0; i < Math.Max(left.Length, right.Length); i++)
        {
            var order = left.ElementAtOrDefault(i).CompareTo(right.ElementAtOrDefault(i));
            if (order != 0)
            {
                return order;
            }
        }

        return 0;
    }

    /// <summary>Nature et valeur d'un texte affiché, ou null pour un texte ordinaire.</summary>
    private static (string Kind, double[] Value)? ValueOf(string text)
    {
        text = text.Replace('\u00a0', ' ').Replace('\u202f', ' ').Trim();
        if (Sizes().Match(text) is { Success: true } size)
        {
            return ("taille", [Number(size.Groups[1].Value) * Math.Pow(1024, "KMGT".IndexOf(size.Groups[2].Value.ToUpperInvariant(), StringComparison.Ordinal) + (size.Groups[2].Length > 0 ? 1 : 0))]);
        }

        if (Durations().Match(text) is { Success: true } duration)
        {
            return ("durée", [(Part(duration, 1) * 3600) + ((Part(duration, 2) + Part(duration, 3)) * 60) + Part(duration, 4) + Part(duration, 5)]);
        }

        foreach (var format in new[] { "dd/MM/yyyy", "dd/MM/yyyy HH:mm", "dd/MM/yyyy HH:mm:ss", "d MMM yyyy", "d MMMM yyyy" })
        {
            if (DateTime.TryParseExact(text, format, FrenchFormat.Culture, DateTimeStyles.AllowWhiteSpaces, out var date))
            {
                return ("date", [date.Ticks]);
            }
        }

        if (Versions().IsMatch(text))
        {
            return ("version", text.Split('.').Select(p => double.Parse(p, CultureInfo.InvariantCulture)).ToArray());
        }

        return Numbers().IsMatch(text) ? ("nombre entier", [Number(text)]) : null;

        static double Number(string digits) => double.Parse(digits.Replace(" ", string.Empty, StringComparison.Ordinal).Replace(',', '.'), CultureInfo.InvariantCulture);

        static double Part(Match match, int group) => match.Groups[group].Success ? double.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture) : 0;
    }

    [GeneratedRegex(@"^(\d[\d ]*(?:,\d+)?) ?([KMGT]?)o$", RegexOptions.IgnoreCase)]
    private static partial Regex Sizes();

    [GeneratedRegex(@"^(?:(\d+) ?h(?: ?(\d+))?|(\d+) ?min(?: ?(\d+) ?s)?|(\d+) ?s)$")]
    private static partial Regex Durations();

    [GeneratedRegex(@"^\d+(\.\d+){1,4}$")]
    private static partial Regex Versions();

    [GeneratedRegex(@"^\d[\d ]*$")]
    private static partial Regex Numbers();

    /// <summary>Type de la première valeur non nulle que WPF compare.</summary>
    private static Type? KeyType(DataGrid grid, DataGridColumn column) =>
        grid.Items.Cast<object?>().Take(50).Select(item => ValueAt(item, column.SortMemberPath)).FirstOrDefault(v => v is not null)?.GetType();

    private static object? ValueAt(object? item, string path)
    {
        foreach (var name in path.Split('.'))
        {
            item = item?.GetType().GetProperty(name)?.GetValue(item);
        }

        return item;
    }

    private static object? GroupOf(DataGrid grid, object item) =>
        grid.Items.Groups?.OfType<System.Windows.Data.CollectionViewGroup>().FirstOrDefault(g => g.Items.Contains(item))?.Name;

    private static IEnumerable<DataGridRow> Rows(DataGrid grid) =>
        Enumerable.Range(0, grid.Items.Count).Select(i => grid.ItemContainerGenerator.ContainerFromIndex(i)).OfType<DataGridRow>().Where(r => r.IsVisible);

    /// <summary>État de la première case de chaque ligne affichée.</summary>
    private static Dictionary<object, bool?> Ticks(DataGrid grid) =>
        Rows(grid).Select(r => (r.Item, Box: LayoutAudit.VisibleElements(r).OfType<CheckBox>().FirstOrDefault())).Where(r => r.Box is not null)
            .DistinctBy(r => r.Item, ReferenceEqualityComparer.Instance).ToDictionary(r => r.Item, r => r.Box!.IsChecked, (IEqualityComparer<object>)ReferenceEqualityComparer.Instance);

    private static string TextOf(FrameworkElement? cell)
    {
        if (cell is null)
        {
            return string.Empty;
        }

        var elements = LayoutAudit.VisibleElements(cell).ToList();
        var text = string.Join(' ', elements.OfType<TextBlock>().Select(t => t.Text).Where(t => !t.All(IsIcon))).Trim();

        // Le chevron qui déplie une ligne n'est pas ce que la colonne montre : le nom écrit à côté compte.
        return elements.OfType<ToggleButton>().FirstOrDefault(t => t.TemplatedParent is not Control && (t is CheckBox or RadioButton || text.Length == 0)) is { } box ? box.IsChecked?.ToString() ?? "?"
            : elements.OfType<TextBox>().FirstOrDefault() is { } field ? field.Text
            : elements.OfType<ComboBox>().FirstOrDefault() is { } choice ? choice.Text
            : text;

        // Les icônes sont des caractères de la zone privée.
        static bool IsIcon(char character) => character is >= '\uE000' and <= '\uF8FF';
    }
}

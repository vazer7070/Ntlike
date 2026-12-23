using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Ntlike.Gui.Tests.Infrastructure;

/// <summary>
/// Recueille les erreurs que WPF écrit dans ses traces au lieu de lever une exception : chemin de liaison introuvable, conversion
/// impossible, ressource dynamique absente.
/// </summary>
internal sealed partial class BindingErrorListener : TraceListener
{
    private readonly List<string> _errors = [];
    private readonly StringBuilder _line = new();

    private BindingErrorListener()
    {
    }

    /// <summary>Active les traces de WPF et commence l'écoute (<see cref="TraceListener.Dispose()"/> l'arrête).</summary>
    public static BindingErrorListener Attach()
    {
        var listener = new BindingErrorListener();
        PresentationTraceSources.Refresh();
        foreach (var source in Sources())
        {
            source.Switch.Level = SourceLevels.Warning;
            source.Listeners.Add(listener);
        }

        return listener;
    }

    /// <summary>Renvoie les erreurs reçues depuis le dernier appel, sans doublon.</summary>
    public IReadOnlyList<string> TakeErrors()
    {
        lock (_errors)
        {
            var errors = _errors.Distinct(StringComparer.Ordinal).ToList();
            _errors.Clear();
            return errors;
        }
    }

    public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? format, params object?[]? args) =>
        TraceEvent(eventCache, source, eventType, id, format is null || args is null ? format : string.Format(CultureInfo.InvariantCulture, format, args));

    public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? message)
    {
        if (eventType <= TraceEventType.Warning && message is not null)
        {
            Add($"{source} {id} : {message}");
        }
    }

    public override void Write(string? message) => _line.Append(message);

    public override void WriteLine(string? message)
    {
        _line.Append(message);
        Add(_line.ToString());
        _line.Clear();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var source in Sources())
            {
                source.Listeners.Remove(this);
            }
        }

        base.Dispose(disposing);
    }

    private static TraceSource[] Sources() =>
    [
        PresentationTraceSources.DataBindingSource,
        PresentationTraceSources.ResourceDictionarySource,
        PresentationTraceSources.MarkupSource,
    ];

    private void Add(string message)
    {
        if (IsHarmless(message))
        {
            return;
        }

        lock (_errors)
        {
            // Sans le code de hachage, la même erreur sur chaque ligne d'une liste n'est signalée qu'une fois.
            _errors.Add(HashCodes().Replace(message.ReplaceLineEndings(" "), string.Empty).Trim());
        }
    }

    [GeneratedRegex(@" \(HashCode=-?\d+\)")]
    private static partial Regex HashCodes();

    /// <summary>
    /// Les styles par défaut de WPF lient l'alignement des conteneurs (ListBoxItem, ComboBoxItem…) à leur ItemsControl, et l'en-tête et
    /// les détails d'une ligne à son DataGrid : WPF signale une source introuvable quand un conteneur est recyclé, sans conséquence.
    /// </summary>
    private static bool IsHarmless(string message) =>
        (message.Contains("AncestorType='System.Windows.Controls.ItemsControl'", StringComparison.Ordinal)
            && (message.Contains("HorizontalContentAlignment", StringComparison.Ordinal)
                || message.Contains("VerticalContentAlignment", StringComparison.Ordinal)))
        || (message.Contains("AncestorType='System.Windows.Controls.DataGrid'", StringComparison.Ordinal)
            && (message.Contains("target element is 'DataGridDetailsPresenter'", StringComparison.Ordinal)
                || message.Contains("target element is 'DataGridRowHeader'", StringComparison.Ordinal)));
}

using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Ntlike.Gui.Tests.Infrastructure;

/// <summary>
/// Recueille les erreurs que WPF écrit dans ses traces au lieu de lever une exception : chemin de liaison introuvable, conversion
/// impossible, ressource dynamique absente.
/// </summary>
internal sealed class BindingErrorListener : TraceListener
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
            _errors.Add(message.ReplaceLineEndings(" ").Trim());
        }
    }

    /// <summary>
    /// Les styles par défaut de WPF lient l'alignement des conteneurs (ListBoxItem, ComboBoxItem…) à leur ItemsControl : WPF signale
    /// une source introuvable quand un conteneur est recyclé, sans conséquence.
    /// </summary>
    private static bool IsHarmless(string message) =>
        message.Contains("AncestorType='System.Windows.Controls.ItemsControl'", StringComparison.Ordinal)
        && (message.Contains("HorizontalContentAlignment", StringComparison.Ordinal)
            || message.Contains("VerticalContentAlignment", StringComparison.Ordinal));
}

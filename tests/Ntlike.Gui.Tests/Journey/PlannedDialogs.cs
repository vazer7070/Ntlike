using Ntlike.App.Services;

namespace Ntlike.Gui.Tests.Journey;

/// <summary>
/// Boîtes de dialogue de Windows : la réponse prévue, et le texte exact dans le journal. Une question que l'essai n'a pas prévue, un
/// avertissement ou une erreur est un échec, écrit mot pour mot.
/// </summary>
internal sealed class PlannedDialogs(JourneyLog log) : IDialogService
{
    private readonly Lock _gate = new();
    private readonly List<(string Title, object? Answer)> _plans = [];

    /// <summary>Prévoit la réponse à la prochaine boîte dont le titre est celui-ci.</summary>
    /// <param name="answer">Chemin choisi, texte tapé ou vrai pour « Oui ».</param>
    public void Expect(string title, object? answer)
    {
        lock (_gate)
        {
            _plans.Add((title, answer));
        }
    }

    /// <summary>Vrai si une boîte prévue n'a pas encore été ouverte.</summary>
    public bool IsWaiting
    {
        get
        {
            lock (_gate)
            {
                return _plans.Count > 0;
            }
        }
    }

    /// <summary>Boîtes prévues qui n'ont pas été ouvertes, puis oubliées.</summary>
    public IReadOnlyList<string> TakeUnused()
    {
        lock (_gate)
        {
            var titles = _plans.Select(p => p.Title).ToList();
            _plans.Clear();
            return titles;
        }
    }

    public string? OpenFile(string title, string filter, string? initialDirectory = null) => Answer("fichier", title, filter) as string;

    public IReadOnlyList<string> OpenFiles(string title, string filter, string? initialDirectory = null) =>
        Answer("fichiers", title, filter) is string path ? [path] : [];

    public string? OpenFolder(string title, string? initialDirectory = null) => Answer("dossier", title, null) as string;

    public string? SaveFile(string title, string filter, string? defaultFileName = null, string? initialDirectory = null) =>
        Answer("enregistrement", title, defaultFileName) as string;

    public bool Confirm(string title, string message, bool isDanger = false) => Answer(isDanger ? "question (danger)" : "question", title, message) is true;

    public void ShowInfo(string title, string message) => log.Line($"message « {title} » : {message}");

    public void ShowWarning(string title, string message) => log.Fail("avertissement du programme", $"« {title} » {message}");

    public void ShowError(string title, string message) => log.Fail("erreur du programme", $"« {title} » {message}");

    public string? PromptSecret(string title, string label) => Answer("saisie masquée", title, label) as string;

    public string? PromptText(string title, string label, string? defaultValue = null) => Answer("saisie", title, label) as string;

    private object? Answer(string kind, string title, string? message)
    {
        lock (_gate)
        {
            var index = _plans.FindIndex(p => p.Title == title);
            if (index < 0)
            {
                log.Fail($"{kind} imprévue", $"« {title} » {message}");
                return null;
            }

            var answer = _plans[index].Answer;
            _plans.RemoveAt(index);
            log.Line($"{kind} « {title} » {message} → {(answer is true ? "Oui" : answer ?? "Annuler")}");
            return answer;
        }
    }
}

/// <summary>Boîtes que Windows ouvre sans passer par <see cref="IDialogService"/> : relevées, refermées sans accepter, comptées comme des échecs.</summary>
internal sealed class MessageBoxWatch : IDisposable
{
    private readonly Timer _timer;
    private readonly JourneyLog _log;
    private readonly HashSet<nint> _seen = [];

    public MessageBoxWatch(JourneyLog log)
    {
        _log = log;
        _timer = new Timer(_ => Look(), null, TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);
    }

    public void Dispose() => _timer.Dispose();

    private void Look()
    {
        foreach (var (handle, text) in NativeWindows.Dialogs())
        {
            if (_seen.Add(handle))
            {
                _log.Fail("boîte de Windows imprévue", text);
            }

            NativeWindows.Dismiss(handle);
        }

        try
        {
            _timer.Change(TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
            // Fin de l'essai.
        }
    }
}

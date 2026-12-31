using System.Diagnostics;
using System.Globalization;

namespace Ntlike.Gui.Tests.Journey;

/// <summary>
/// Journal de l'essai, seul témoin lisible après une exécution : étapes [OK], [ECHEC], [IGNORE] comme les autres essais, lignes courtes,
/// jamais un secret. Au-delà de <see cref="MaximumLines"/>, seuls les étapes et les échecs sont écrits.
/// </summary>
internal sealed class JourneyLog(TextWriter output, params string[] secrets)
{
    private const int MaximumLines = 230;
    private const int MaximumLength = 400;

    private readonly Lock _gate = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<string> _failures = [];
    private readonly HashSet<string> _done = new(StringComparer.Ordinal);
    private int _lines;
    private int _checks;
    private int _ignored;

    /// <summary>Appelée après l'échec d'une étape : image de la fenêtre, fin du journal…</summary>
    public Action<string>? Failed { get; set; }

    public IReadOnlyList<string> Failures
    {
        get
        {
            lock (_gate)
            {
                return [.. _failures];
            }
        }
    }

    /// <summary>Une étape : elle réussit si rien n'est levé et si aucun contrôle n'y échoue.</summary>
    /// <param name="needs">Étapes sans lesquelles celle-ci n'a pas de sens : elle est alors ignorée.</param>
    public bool Part(string name, Action run, params string[] needs)
    {
        var missing = needs.FirstOrDefault(n => !_done.Contains(n));
        if (missing is not null)
        {
            _ignored++;
            Write($"[IGNORE] {name} : sans « {missing} »", isRequired: true);
            return false;
        }

        Write($"=== [{_clock.Elapsed.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture)}] {name}", isRequired: true);
        var clock = Stopwatch.StartNew();
        var before = Failures.Count;
        try
        {
            run();

            // Un contrôle manqué n'empêche pas la suite : seule une étape restée en chemin le fait.
            _done.Add(name);
        }
        catch (Exception exception)
        {
            Fail(name, exception is UserException ? exception.Message : exception.ToString());
        }

        var succeeded = Failures.Count == before;
        if (succeeded)
        {
            Write($"[OK    ] {name} : {clock.Elapsed.TotalSeconds:0.0} s", isRequired: true);
        }
        else
        {
            Failed?.Invoke(name);
        }

        return succeeded;
    }

    /// <summary>Un contrôle de l'étape ; seul un échec a sa ligne à coup sûr.</summary>
    public bool Check(string name, bool succeeded, string? detail = null)
    {
        lock (_gate)
        {
            _checks++;
        }

        if (succeeded)
        {
            Write($"  ok {name}{(detail is null ? string.Empty : " : " + detail)}");
        }
        else
        {
            Fail(name, detail ?? "non");
        }

        return succeeded;
    }

    public void Fail(string name, string detail)
    {
        lock (_gate)
        {
            _failures.Add(Mask($"{name} : {Shorten(detail)}"));
        }

        Write($"[ECHEC ] {name} : {detail}", isRequired: true, length: 1500);
    }

    public void Line(string text) => Write("  " + text);

    /// <summary>Lignes nécessaires pour comprendre un échec : toujours écrites.</summary>
    public void Evidence(string title, IEnumerable<string> lines)
    {
        Write($"  --- {title}", isRequired: true);
        foreach (var line in lines)
        {
            Write("  | " + line, isRequired: true);
        }
    }

    /// <summary>Bilan, et code de sortie du programme.</summary>
    public int Finish()
    {
        Write($"Fenêtre : {_checks} contrôles, {_failures.Count} échec(s), {_ignored} étape(s) ignorée(s), {_clock.Elapsed.TotalMinutes:0.0} min", isRequired: true);
        foreach (var failure in _failures)
        {
            Write("  - " + failure, isRequired: true);
        }

        return _failures.Count == 0 && _ignored == 0 ? 0 : 1;
    }

    /// <summary>Remplace les secrets de l'essai.</summary>
    public string Mask(string text) => secrets.Where(s => s.Length > 0).Aggregate(text, (t, s) => t.Replace(s, "•••", StringComparison.Ordinal));

    private static string Shorten(string text, int length = MaximumLength)
    {
        var line = text.TrimEnd().ReplaceLineEndings(" ⏎ ");
        return line.Length <= length ? line : line[..length] + "…";
    }

    private void Write(string line, bool isRequired = false, int length = MaximumLength)
    {
        lock (_gate)
        {
            if (++_lines > MaximumLines && !isRequired)
            {
                return;
            }

            output.WriteLine(Mask(Shorten(line.TrimEnd(), length)));
            output.Flush();
        }
    }
}

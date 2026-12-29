using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Ntlike.Cli.Mcp;

/// <summary>Opération longue lancée par un assistant : construction, tâche FOG, téléchargement.</summary>
internal sealed class BackgroundJob
{
    private const int ShownLines = 40;

    private readonly CancellationTokenSource _cancellation = new();
    private readonly LiveText _text = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Task<CommandOutput> _run;

    public BackgroundJob(string id, string title, string origin, CommandHost host, IReadOnlyList<string> arguments)
    {
        (Id, Title, Origin) = (id, title, origin);
        _run = Task.Run(async () =>
        {
            try
            {
                return await host.RunAsync(arguments, _text, _cancellation.Token).ConfigureAwait(false);
            }
            finally
            {
                _clock.Stop();
            }
        });
    }

    public string Id { get; }

    public string Title { get; }

    public string Origin { get; }

    public bool IsRunning => !_run.IsCompleted;

    /// <summary>Attend la fin, au plus ce temps.</summary>
    public async Task WaitAsync(TimeSpan limit, CancellationToken cancellationToken) =>
        await Task.WhenAny(_run, Task.Delay(limit, cancellationToken)).ConfigureAwait(false);

    public void Cancel() => _cancellation.Cancel();

    public JsonObject ToJson()
    {
        // Le tableau final répète les étapes.
        var output = _run.IsCompletedSuccessfully ? _run.Result : null;
        var lines = _text.ToString().Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0 && l[0] is not ('╭' or '├' or '╰' or '│')).ToList();
        var result = new JsonObject
        {
            ["id"] = Id,
            ["title"] = Title,
            ["state"] = IsRunning ? "running" : output?.ExitCode switch { ExitCodes.Success or ExitCodes.RestartRequired => "succeeded", ExitCodes.CompletedWithErrors => "completedWithErrors", ExitCodes.Cancelled => "cancelled", _ => "failed" },
            ["seconds"] = Math.Round(_clock.Elapsed.TotalSeconds),
            ["exitCode"] = output?.ExitCode,
            ["error"] = _run.Exception?.InnerException?.Message ?? (string.IsNullOrWhiteSpace(output?.Errors) ? null : output.Errors.Trim()),
            ["lineCount"] = lines.Count,
            ["lastLines"] = new JsonArray([.. lines.TakeLast(ShownLines).Select(l => (JsonNode)l)]),
        };
        if (output?.ExitCode == ExitCodes.RestartRequired)
        {
            result["restartRequired"] = true;
        }

        return result;
    }
}

/// <summary>Une opération à la fois ; les précédentes restent lisibles.</summary>
internal sealed class BackgroundJobs(CommandHost host)
{
    private readonly Lock _lock = new();
    private readonly List<BackgroundJob> _jobs = [];

    public BackgroundJob? Last
    {
        get
        {
            lock (_lock)
            {
                return _jobs.LastOrDefault();
            }
        }
    }

    public BackgroundJob? Find(string id)
    {
        lock (_lock)
        {
            return _jobs.Find(j => j.Id == id);
        }
    }

    /// <exception cref="CliException">Une autre opération est en cours.</exception>
    public BackgroundJob Start(string title, string origin, IReadOnlyList<string> arguments)
    {
        lock (_lock)
        {
            if (_jobs.Find(j => j.IsRunning) is { } running)
            {
                throw new CliException(ExitCodes.Busy, $"Une opération est déjà en cours : {running.Title}.");
            }

            var job = new BackgroundJob($"op-{_jobs.Count + 1}", title, origin, host, arguments);
            _jobs.Add(job);
            return job;
        }
    }
}

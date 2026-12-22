using System.Collections.Concurrent;
using Ntlike.Core.Downloads;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Ntlike.Cli.Commands.Download;

/// <summary>Progression d'un téléchargement : barre dans un terminal, une ligne par tranche de 5 % en sortie redirigée.</summary>
internal static class DownloadProgressView
{
    /// <summary>Tranche annoncée en sortie redirigée.</summary>
    private const int LineStep = 5;

    /// <param name="console">Console.</param>
    /// <param name="operation">Téléchargement.</param>
    public static async Task<T> RunAsync<T>(IAnsiConsole console, Func<IProgress<DownloadProgress>, Task<T>> operation)
    {
        ArgumentNullException.ThrowIfNull(console);
        ArgumentNullException.ThrowIfNull(operation);
        if (!console.Profile.Out.IsTerminal || !console.Profile.Capabilities.Ansi)
        {
            return await operation(new Lines(console)).ConfigureAwait(false);
        }

        var details = new ConcurrentDictionary<int, string>();
        return await console.Progress()
            .AutoClear(false)
            .Columns(new DismProgress.PlainDescriptionColumn(), new ProgressBarColumn(), new PercentageColumn(), new DetailColumn(details))
            .StartAsync(context => operation(new Bars(context, details))).ConfigureAwait(false);
    }

    internal static string StageName(DownloadStage stage) => stage switch
    {
        DownloadStage.Verify => "Vérification",
        DownloadStage.Prepare => "Préparation",
        _ => "Téléchargement",
    };

    /// <summary>Quantité, débit et temps restant (« 2,9 Go sur 6,6 Go · 52 Mo/s · reste 2 min »).</summary>
    internal static string Detail(DownloadProgress progress)
    {
        var parts = new List<string>();
        if (progress.StagePercent is null)
        {
            parts.Add(DownloadText.Amount(progress.Bytes, progress.Total));
        }

        if (progress.BytesPerSecond is { } rate)
        {
            parts.Add(DownloadText.Rate(rate));
        }

        if (progress.Remaining is { } remaining)
        {
            parts.Add("reste " + DownloadText.Duration(remaining));
        }

        return string.Join(" · ", parts);
    }

    /// <summary>Une ligne au début de chaque étape, à chaque tranche et à la fin.</summary>
    internal sealed class Lines(IAnsiConsole console) : IProgress<DownloadProgress>
    {
        private readonly Lock _lock = new();
        private DownloadStage? _stage;
        private int _next;

        public void Report(DownloadProgress value)
        {
            ArgumentNullException.ThrowIfNull(value);
            lock (_lock)
            {
                if (value.Notice is { } notice)
                {
                    console.WriteRawLine(notice);
                }

                if (_stage != value.Stage)
                {
                    _stage = value.Stage;
                    _next = 0;
                }

                // Taille inconnue : les octets reçus sont annoncés par gigaoctet.
                var percent = (int)(value.Percent ?? 0);
                var step = value.Percent is null ? (int)(value.Bytes >> 30) * LineStep : percent;
                if (step < _next)
                {
                    return;
                }

                _next = (step / LineStep * LineStep) + LineStep;
                var detail = Detail(value);
                console.WriteRawLine(
                    StageName(value.Stage) + (value.Percent is null ? string.Empty : $" {percent,3} %") + (detail.Length == 0 ? string.Empty : "  " + detail));
            }
        }
    }

    /// <summary>Une barre par étape.</summary>
    private sealed class Bars(ProgressContext context, ConcurrentDictionary<int, string> details) : IProgress<DownloadProgress>
    {
        private readonly Lock _lock = new();
        private readonly Dictionary<DownloadStage, ProgressTask> _tasks = [];

        public void Report(DownloadProgress value)
        {
            lock (_lock)
            {
                if (!_tasks.TryGetValue(value.Stage, out var task))
                {
                    foreach (var previous in _tasks.Values)
                    {
                        previous.IsIndeterminate = false;
                        previous.Value = previous.MaxValue;
                    }

                    task = context.AddTask(StageName(value.Stage));
                    _tasks.Add(value.Stage, task);
                }

                task.IsIndeterminate = value.Percent is null;
                task.Value = value.Percent ?? 0;
                details[task.Id] = value.Notice ?? Detail(value);
            }
        }
    }

    private sealed class DetailColumn(ConcurrentDictionary<int, string> details) : ProgressColumn
    {
        protected override bool NoWrap => true;

        public override IRenderable Render(RenderOptions options, ProgressTask task, TimeSpan deltaTime) =>
            new Text(details.GetValueOrDefault(task.Id) ?? string.Empty);
    }
}

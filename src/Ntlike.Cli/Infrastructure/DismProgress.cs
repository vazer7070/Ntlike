using System.Diagnostics;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Ntlike.Cli;

/// <summary>Progression d'une opération DISM isolée : barre dans un terminal, début et fin seulement en sortie redirigée.</summary>
internal static class DismProgress
{
    /// <param name="console">Console.</param>
    /// <param name="title">Opération, sans ponctuation (ex. « Montage de install.wim, index 6 »).</param>
    /// <param name="operation">Opération ; elle rapporte des pourcentages (0 à 100).</param>
    public static async Task RunAsync(IAnsiConsole console, string title, Func<IProgress<double>, Task> operation)
    {
        ArgumentNullException.ThrowIfNull(console);
        ArgumentNullException.ThrowIfNull(operation);
        if (console.Profile.Out.IsTerminal && console.Profile.Capabilities.Ansi)
        {
            await console.Progress()
                .Columns(new PlainDescriptionColumn(), new ProgressBarColumn(), new PercentageColumn(), new ElapsedTimeColumn())
                .StartAsync(async context =>
                {
                    var task = context.AddTask(title);
                    await operation(new SynchronousProgress(value => task.Value = Math.Clamp(value, 0, 100))).ConfigureAwait(false);
                    task.Value = 100;
                }).ConfigureAwait(false);
            return;
        }

        console.WriteMarkupLine($"{title}…");
        var watch = Stopwatch.StartNew();
        await operation(new SynchronousProgress(static _ => { })).ConfigureAwait(false);
        console.WriteNote($"Terminé en {DurationText.Format(watch.Elapsed)}.");
    }

    /// <summary>Titre de la tâche, sans interprétation.</summary>
    internal sealed class PlainDescriptionColumn : ProgressColumn
    {
        protected override bool NoWrap => true;

        public override IRenderable Render(RenderOptions options, ProgressTask task, TimeSpan deltaTime) =>
            new Text(task.Description).Overflow(Overflow.Ellipsis);
    }

    /// <summary>Transmet chaque valeur immédiatement (contrairement à <see cref="Progress{T}"/>, qui la met en file).</summary>
    private sealed class SynchronousProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}

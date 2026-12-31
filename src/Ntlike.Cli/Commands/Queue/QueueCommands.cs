using System.ComponentModel;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Commands.Build;
using Ntlike.Cli.Planning;
using Ntlike.Core.Conversion;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Platform.Windows;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Queue;

/// <summary>Construction de la liste, en JSON.</summary>
internal sealed record QueueItemJson(
    string Id, BuildQueueState State, string Preset, string Name, string Source, string Editions, string Workspace, DateTimeOffset? Started, double Seconds, string? Error, string? Log, string? Report)
{
    public static QueueItemJson Of(BuildQueueItem item) =>
        new(item.Id, item.State, item.Preset, item.Name, item.Source, item.EditionsText, item.Workspace, item.Started, item.Seconds, item.Error, item.Log, item.Report);
}

/// <summary>Tableau des constructions.</summary>
internal static class QueueReport
{
    public static string Label(BuildQueueState state) => state switch
    {
        BuildQueueState.Waiting => "En attente",
        BuildQueueState.Running => "En cours",
        BuildQueueState.Succeeded => "Réussie",
        BuildQueueState.CompletedWithErrors => "Terminée avec des erreurs",
        BuildQueueState.Failed => "Échec",
        _ => "Annulée",
    };

    public static void Write(IAnsiConsole console, IReadOnlyList<BuildQueueItem> items)
    {
        if (items.Count == 0)
        {
            console.WriteRawLine("Aucune construction.");
            return;
        }

        var table = ConsoleOutput.CreateTable("N°", "État", "Preset", "Source", "Éditions", "Durée", "Résultat");
        foreach (var item in items)
        {
            table.AddTextRow(
                item.Id,
                Label(item.State),
                item.Name,
                WinPath.GetFileName(WinPath.TrimTrailingSeparator(item.Source)) is { Length: > 0 } name ? name : item.Source,
                item.EditionsText.Length == 0 ? "Toutes" : item.EditionsText,
                item.Seconds > 0 ? TimeSpan.FromSeconds(Math.Round(item.Seconds)).ToString("c", CultureInfo.InvariantCulture) : "—",
                item.Error ?? item.Report ?? item.Log ?? item.Workspace);
        }

        console.WriteFull(table);
    }
}

/// <summary>Ajoute une construction à la liste.</summary>
internal sealed class QueueAddCommand(IAnsiConsole console, IHostEnvironment host, BuildQueue queue) : AsyncCommand<QueueAddCommand.Settings>
{
    internal sealed class Settings : PresetSourceSettings
    {
        [CommandOption("--iso <CHEMIN>")]
        [Description("ISO à créer, à la place de celui du preset.")]
        public string? IsoOutput { get; set; }

        [CommandOption("--continue-on-error")]
        [Description("Poursuit après une étape en échec.")]
        public bool ContinueOnError { get; set; }

        [CommandOption("--allow-errors")]
        [Description("Construit malgré les erreurs de planification.")]
        public bool AllowErrors { get; set; }

        public override ValidationResult Validate() => PresetDirectory is not null
            ? ValidationResult.Error("--preset-dir ne sert pas ici : la liste est exécutée sur cet ordinateur.")
            : base.Validate();
    }

    public override Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var preset = PresetFiles.Load(settings.PresetPath).Preset;
        var source = HostPaths.ToAbsolute(settings.Source!);
        var item = new BuildQueueItem
        {
            Preset = HostPaths.ToAbsolute(settings.PresetPath),
            Name = preset.Name is { Length: > 0 } name ? name : Path.GetFileNameWithoutExtension(settings.PresetPath),
            Source = source,
            Iso = settings.IsoOutput is null ? null : HostPaths.ToAbsoluteOrToken(settings.IsoOutput),
            ContinueOnError = settings.ContinueOnError,
            AllowErrors = settings.AllowErrors,
        };
        if (LinuxImages.Read(host, source, cancellationToken) is { } linux)
        {
            LinuxImages.Select(linux, settings.Editions, source);
            item.Variants.AddRange(settings.Editions);
        }
        else
        {
            item.Editions.AddRange(Editions(source, Image.ImageArguments.ToIndexes(settings.Editions)));
        }

        // --workspace est l'espace commun : chaque construction y a son dossier.
        var added = queue.Add(item, HostPaths.Workspace(settings.Workspace, preset, host.IsWindows));
        console.WriteMarkupLine($"Construction {added.Id} : {added.Workspace}");
        foreach (var (path, ids) in BuildQueue.FindShared(queue.Load().Where(i => i.State == BuildQueueState.Waiting), QueueItems.TryLoad, path => QueueItems.TryReadLinux(host, path, cancellationToken)).Where(s => s.Ids.Contains(added.Id)))
        {
            console.WriteWarning($"{path} est aussi écrit par la construction {string.Join(", ", ids.Where(i => i != added.Id))}.");
        }

        return Task.FromResult(ExitCodes.Success);
    }

    /// <summary>Le nom accompagne le numéro : la construction retrouve son édition si la source est renumérotée.</summary>
    private IEnumerable<BuildQueueEdition> Editions(string source, IReadOnlyList<int> indexes)
    {
        if (indexes.Count == 0)
        {
            return [];
        }

        try
        {
            var images = ConversionSourceReader.Read(host.ToLocalPath(source) ?? source).Images.Select(i => i.AsShown()).ToList();
            return Image.ImageArguments.Select(images, indexes, source).Select(i => new BuildQueueEdition(i.Index, i.Name, i.EditionId)).ToList();
        }
        catch (ConversionSourceException)
        {
            return indexes.Select(i => new BuildQueueEdition(i));
        }
    }
}

/// <summary>Affiche la liste.</summary>
internal sealed class QueueListCommand(IAnsiConsole console, BuildQueue queue) : Command<QueueListCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandOption("--json")]
        [Description("Sortie JSON.")]
        public bool Json { get; set; }
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var items = queue.LoadCurrent();
        if (settings.Json)
        {
            console.WriteJson(items.Select(QueueItemJson.Of).ToList());
        }
        else
        {
            QueueReport.Write(console, items);
        }

        return ExitCodes.Success;
    }
}

/// <summary>Retire des constructions de la liste.</summary>
internal sealed class QueueRemoveCommand(IAnsiConsole console, BuildQueue queue) : Command<QueueRemoveCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[numeros]")]
        [Description("Numéros affichés par « ntlike queue list ».")]
        public string[] Items { get; set; } = [];

        [CommandOption("--done")]
        [Description("Retire les constructions réussies.")]
        public bool Done { get; set; }

        [CommandOption("-a|--all")]
        [Description("Retire toutes les constructions.")]
        public bool All { get; set; }

        public override ValidationResult Validate() =>
            Items.Length == 0 && !Done && !All ? ValidationResult.Error("Indiquez les numéros, --done ou --all.") : ValidationResult.Success();
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var items = queue.Load();
        QueueItems.Check(items, settings.Items);
        var ids = items.Where(i => settings.All || settings.Items.Contains(i.Id) || (settings.Done && i.State == BuildQueueState.Succeeded)).Select(i => i.Id).ToList();
        if (items.Any(i => ids.Contains(i.Id) && i.State == BuildQueueState.Running))
        {
            using var free = queue.TryRun() ?? throw new CliException(ExitCodes.Busy, "Une construction de la liste est en cours.");
        }

        queue.Remove(ids);
        console.WriteRawLine($"{ids.Count} construction(s) retirée(s).");
        return ExitCodes.Success;
    }
}

internal static class QueueItems
{
    public static Preset? TryLoad(string path)
    {
        try
        {
            return PresetFiles.Load(path).Preset;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CliException or Core.Presets.PresetFormatException)
        {
            return null;
        }
    }

    public static LinuxImageInfo? TryReadLinux(IHostEnvironment host, string source, CancellationToken cancellationToken)
    {
        try
        {
            return LinuxImages.Read(host, source, cancellationToken);
        }
        catch (CliException)
        {
            return null;
        }
    }

    /// <exception cref="CliException">Numéro absent de la liste.</exception>
    public static void Check(IReadOnlyList<BuildQueueItem> items, IReadOnlyList<string> ids)
    {
        if (ids.Except(items.Select(i => i.Id)).ToList() is { Count: > 0 } missing)
        {
            throw new CliException(ExitCodes.InvalidArguments, $"Absent de la liste : {string.Join(", ", missing)}.", "« ntlike queue list » donne les numéros.");
        }
    }
}

/// <summary>Exécute les constructions de la liste l'une après l'autre.</summary>
internal sealed class QueueRunCommand(IAnsiConsole console, ErrorConsole errors, IHostEnvironment host, IServiceProvider services, BuildQueue queue, PlanRunner runner)
    : AsyncCommand<QueueRunCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[numeros]")]
        [Description("Constructions à exécuter, même déjà faites. Par défaut : celles qui attendent.")]
        public string[] Items { get; set; } = [];

        [CommandOption("--stop-on-error")]
        [Description("S'arrête à la première construction en échec ; les suivantes restent en attente.")]
        public bool StopOnError { get; set; }

        [CommandOption("-y|--yes")]
        [Description("Sans confirmation.")]
        public bool Yes { get; set; }

        [CommandOption("--what-if")]
        [Description("Simule chaque construction.")]
        public bool WhatIf { get; set; }

        [CommandOption("--verbose")]
        [Description("Affiche les actions et la sortie des programmes.")]
        public bool Verbose { get; set; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        QueueItems.Check(queue.Load(), settings.Items);
        using var run = queue.TryRun() ?? throw new CliException(ExitCodes.Busy, "La liste est déjà en cours d'exécution.");
        if (settings.Items.Length > 0 && !settings.WhatIf)
        {
            queue.Reset(settings.Items);
        }

        var ids = queue.Load().Where(i => settings.Items.Length > 0 ? settings.Items.Contains(i.Id) : i.State == BuildQueueState.Waiting).Select(i => i.Id).ToList();
        if (ids.Count == 0)
        {
            console.WriteRawLine("Aucune construction en attente.");
            return ExitCodes.Success;
        }

        if (!settings.WhatIf)
        {
            Confirmation.EnsurePossible(console, settings.Yes, "Ajoutez --yes pour construire sans confirmation, ou --what-if pour simuler.");
            QueueReport.Write(console, queue.Load().Where(i => ids.Contains(i.Id)).ToList());
            if (!settings.Yes && !await Confirmation.AskAsync(console, $"Lancer {ids.Count} construction(s) ?", cancellationToken).ConfigureAwait(false))
            {
                return ExitCodes.Cancelled;
            }
        }

        var codes = new List<int>();
        using (SystemAwake.Begin())
        {
            foreach (var id in ids)
            {
                // Relue à chaque tour : une construction retirée entre-temps n'est pas faite.
                if (queue.Load().FirstOrDefault(i => i.Id == id) is not { } item)
                {
                    continue;
                }

                console.WriteRawLine();
                console.Write(new Rule(Markup.Escape($"{item.Id} — {item.Name}")).LeftJustified());
                var code = await BuildAsync(item, settings, cancellationToken).ConfigureAwait(false);
                codes.Add(code);
                if (StopsList(code) || (settings.StopOnError && code != ExitCodes.Success))
                {
                    break;
                }
            }
        }

        if (!settings.WhatIf)
        {
            console.WriteRawLine();
            QueueReport.Write(console, queue.Load().Where(i => ids.Contains(i.Id)).ToList());
        }

        return Worst(codes);
    }

    /// <summary>Annulée par la personne, ou impossible pour toutes : les suivantes attendent.</summary>
    private static bool StopsList(int code) => code is ExitCodes.Cancelled or ExitCodes.Busy or ExitCodes.NotElevated or ExitCodes.WindowsRequired;

    /// <summary>Code le plus grave : ce qui a arrêté la liste, puis le premier échec, puis « terminé avec des erreurs ».</summary>
    internal static int Worst(IReadOnlyList<int> codes) =>
        codes.FirstOrDefault(StopsList) is not 0 and var stop ? stop
        : codes.FirstOrDefault(c => c is not (ExitCodes.Success or ExitCodes.CompletedWithErrors)) is not 0 and var failed ? failed
        : codes.Contains(ExitCodes.CompletedWithErrors) ? ExitCodes.CompletedWithErrors
        : ExitCodes.Success;

    /// <summary>Une construction, comme « ntlike build » dans son espace de travail.</summary>
    private async Task<int> BuildAsync(BuildQueueItem item, Settings settings, CancellationToken cancellationToken)
    {
        var started = host.Now;
        var log = settings.WhatIf ? null : host.ToLocalPath(WinPath.Combine(item.Workspace, "Logs", "ntlike-" + started.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".log"));
        if (!settings.WhatIf)
        {
            queue.Update(item.Id, i => (i.State, i.Started, i.Seconds, i.Error, i.Log, i.Report) = (BuildQueueState.Running, started, 0, null, null, null));
        }

        int code;
        string? error = null;
        try
        {
            var build = ActivatorUtilities.CreateInstance<BuildCommand>(services);
            code = await build.ExecuteAsync(
                new CommandContext([], EmptyArguments.Instance, "build", null),
                new BuildCommand.Settings
                {
                    PresetPath = item.Preset,
                    Source = item.Source,
                    Editions = Editions(item),
                    Workspace = item.Workspace,
                    IsoOutput = item.Iso,
                    AllowErrors = item.AllowErrors,
                    ContinueOnError = item.ContinueOnError,
                    WhatIf = settings.WhatIf,
                    Verbose = settings.Verbose,
                    Restart = !settings.WhatIf,
                    LogFile = log,
                    Yes = true,
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            code = ExceptionHandler.Handle(ex, errors.Console, debug: false);
            error = ExceptionHandler.Describe(ex).Message;
        }

        if (!settings.WhatIf)
        {
            Record(item, code, started, log, error);
        }

        return code;
    }

    private string[] Editions(BuildQueueItem item)
    {
        if (item.Variants.Count > 0 || item.Editions.Count == 0)
        {
            return [.. item.Variants];
        }

        if (item.Editions.All(e => string.IsNullOrWhiteSpace(e.Name)))
        {
            return Text(item.Editions.Select(e => e.Index));
        }

        IReadOnlyList<Core.Imaging.WimImageInfo> images;
        try
        {
            images = ConversionSourceReader.Read(host.ToLocalPath(item.Source) ?? item.Source).Images.Select(i => i.AsShown()).ToList();
        }
        catch (ConversionSourceException ex)
        {
            throw new CliException(ExitCodes.InvalidArguments, ex.Message, inner: ex);
        }

        var found = item.FindIndexes(images, out var missing);
        return missing.Count == 0 ? Text(found) : throw new CliException(ExitCodes.InvalidArguments, $"Édition absente de {item.Source} : {string.Join(", ", missing.Select(m => m.Name))}.");

        static string[] Text(IEnumerable<int> indexes) => indexes.Select(i => i.ToString(CultureInfo.InvariantCulture)).ToArray();
    }

    private void Record(BuildQueueItem item, int code, DateTimeOffset started, string? log, string? error)
    {
        // Rien n'a commencé : la construction garde sa place.
        if (code is ExitCodes.Busy or ExitCodes.NotElevated or ExitCodes.WindowsRequired)
        {
            queue.Update(item.Id, i => (i.State, i.Started) = (BuildQueueState.Waiting, null));
            return;
        }

        var journal = runner.Journals.List(item.Workspace).FirstOrDefault(j => j.Started >= started.AddSeconds(-1));
        queue.Update(item.Id, i =>
        {
            i.State = code switch
            {
                ExitCodes.Success => BuildQueueState.Succeeded,
                ExitCodes.CompletedWithErrors => BuildQueueState.CompletedWithErrors,
                ExitCodes.Cancelled => BuildQueueState.Cancelled,
                _ => BuildQueueState.Failed,
            };
            i.Seconds = (host.Now - started).TotalSeconds;
            i.Error = i.State is BuildQueueState.Succeeded or BuildQueueState.Cancelled ? null : error ?? journal?.Error ?? (code == ExitCodes.ValidationFailed ? "Le plan contient des erreurs." : null);
            i.Log = log is not null && File.Exists(log) ? log : null;
            i.Report = journal?.Report;
        });
    }

    private sealed class EmptyArguments : IRemainingArguments
    {
        public static EmptyArguments Instance { get; } = new();

        public ILookup<string, string?> Parsed { get; } = Array.Empty<string>().ToLookup(a => a, _ => (string?)null);

        public IReadOnlyList<string> Raw => [];
    }
}

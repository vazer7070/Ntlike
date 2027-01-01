using System.ComponentModel;
using System.Globalization;
using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Utilities;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Report;

/// <summary>Options des commandes qui lisent les constructions d'un espace de travail.</summary>
internal abstract class ReportSettings : CommandSettings
{
    [CommandOption("-w|--workspace <DOSSIER>")]
    [Description("Espace de travail. Par défaut : C:\\NTLike, ou ~/NTLike sous Linux.")]
    public string? Workspace { get; set; }

    [CommandOption("--json")]
    [Description("Sortie JSON.")]
    public bool Json { get; set; }
}

/// <summary>Constructions et rapports, désignés par leur identifiant ou par leur fichier.</summary>
internal sealed class ReportSource(IHostEnvironment host, IFileSystem files)
{
    private readonly BuildJournals _journals = new(files);

    public string Workspace(string? requested) =>
        HostPaths.Workspace(requested, host.IsWindows ? null : new Preset { System = PresetSystem.Linux }, host.IsWindows);

    public IReadOnlyList<BuildJournal> List(string? workspace) => _journals.List(Workspace(workspace));

    /// <summary>Construction dont l'identifiant commence par <paramref name="id"/> ; la dernière sans identifiant.</summary>
    public BuildJournal Find(string? workspace, string? id)
    {
        var all = List(workspace);
        var found = string.IsNullOrWhiteSpace(id) ? all.Take(1).ToList() : [.. all.Where(j => j.Id.StartsWith(id, StringComparison.OrdinalIgnoreCase))];
        return found.Count switch
        {
            1 => found[0],
            0 => throw new CliException(ExitCodes.InvalidArguments, all.Count == 0 ? $"Aucune construction dans {Workspace(workspace)}." : $"Construction introuvable : {id}", "ntlike report list"),
            _ => throw new CliException(ExitCodes.InvalidArguments, $"Plusieurs constructions commencent par « {id} ».", "ntlike report list"),
        };
    }

    public bool IsRunning(BuildJournal journal) => _journals.IsRunning(journal);

    public void Delete(BuildJournal journal) => _journals.Delete(journal);

    /// <summary>Rapport d'un fichier (<c>.json</c>, ou <c>.html</c> à côté duquel il se trouve), sinon d'une construction.</summary>
    public BuildReport Read(string? workspace, string? name)
    {
        if (name is not null && (File.Exists(name) || name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".html", StringComparison.OrdinalIgnoreCase)))
        {
            return Parse(Path.ChangeExtension(HostPaths.ToAbsolute(name), ".json")) ?? throw new CliException(ExitCodes.InvalidArguments, $"Rapport illisible : {name}");
        }

        // Une construction interrompue n'a pas encore de rapport : son journal en dit autant.
        var journal = Find(workspace, name);
        return (journal.State == BuildState.Running ? null : Parse(WinPath.Combine(journal.Folder, BuildReportWriter.JsonName))) ?? BuildReport.From(journal);
    }

    /// <summary>Page du rapport de la construction <paramref name="id"/> ; null si elle n'a pas été faite ici.</summary>
    public string? PageOf(string id) => ImageReports.Find(files, Workspace(null), id);

    private BuildReport? Parse(string path)
    {
        try
        {
            return files.FileExists(path) ? BuildReport.Parse(files.ReadAllText(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>Construction (<c>report list --json</c>).</summary>
internal sealed record BuildJson(string Id, string Preset, BuildState State, DateTimeOffset Date, double Seconds, int FinishedSteps, int Steps, IReadOnlyList<string> Outputs, string? Report);

/// <summary>Liste les constructions d'un espace de travail.</summary>
internal sealed class ReportListCommand(IAnsiConsole console, ReportSource source) : Command<ReportListCommand.Settings>
{
    internal sealed class Settings : ReportSettings;

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var builds = source.List(settings.Workspace);
        if (settings.Json)
        {
            console.WriteJson(builds.Select(j => new BuildJson(j.Id, j.Preset, j.State, j.Updated, j.Seconds, j.Steps.Count(s => s.IsFinished), j.Steps.Count, [.. j.Outputs.Select(o => o.Path)], j.Report)).ToList());
            return ExitCodes.Success;
        }

        if (builds.Count == 0)
        {
            console.WriteRawLine($"Aucune construction dans {source.Workspace(settings.Workspace)}.");
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("Identifiant", "Date", "Preset", "Résultat", "Durée");
        foreach (var build in builds)
        {
            var state = build.State == BuildState.Running && !source.IsRunning(build) ? $"Interrompue ({build.StoppedStep + 1}/{build.Steps.Count})" : ReportText.State(build.State);
            table.AddTextRow(build.Id, FrenchFormat.DateAndTime(build.Updated), build.Preset, state, DurationText.Format(TimeSpan.FromSeconds(build.Seconds)));
        }

        console.WriteFull(table);
        return ExitCodes.Success;
    }
}

/// <summary>Affiche le rapport d'une construction.</summary>
internal sealed class ReportShowCommand(IAnsiConsole console, ReportSource source) : Command<ReportShowCommand.Settings>
{
    internal sealed class Settings : ReportSettings
    {
        [CommandArgument(0, "[rapport]")]
        [Description("Identifiant d'une construction, ou fichier d'un rapport. Par défaut : la dernière construction.")]
        public string? Report { get; set; }
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var report = source.Read(settings.Workspace, settings.Report);
        if (settings.Json)
        {
            console.WriteJson(report);
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreatePropertyTable();
        table.AddTextRow("Preset", report.Preset);
        table.AddTextRow("Résultat", ReportText.State(report.State));
        table.AddTextRow("Date", FrenchFormat.DateAndTime(report.Started));
        table.AddTextRow("Durée", DurationText.Format(TimeSpan.FromSeconds(report.Seconds)));
        table.AddTextRow("Source", report.Source?.Name);
        table.AddTextRow("Éditions", string.Join(", ", report.Editions));
        foreach (var output in report.Outputs)
        {
            table.AddTextRow(output.Label ?? "Fichier", $"{output.Name}, {FrenchFormat.Size(output.Bytes)}, SHA-256 {output.Sha256}");
        }

        table.AddTextRow("NTLike", NtlikeVersion.Display(report.Version));
        console.WriteFull(table);
        if (report.Error is { } error)
        {
            console.WriteError(error);
        }

        foreach (var section in report.Sections)
        {
            console.WriteMarkupLine($"[bold]{section.Title}[/]");
            foreach (var entry in section.Entries)
            {
                console.WriteRawLine($"  {ReportText.Status(entry.Status)} : {entry.Name}{(entry.Detail is null ? string.Empty : $" ({entry.Detail})")}{(entry.Image is null ? string.Empty : $" — {entry.Image}")}");
            }
        }

        foreach (var step in report.Steps.Where(s => s.Error is not null))
        {
            console.WriteError($"{step.Title} : {step.Error}");
        }

        return ExitCodes.Success;
    }
}

/// <summary>Compare deux constructions.</summary>
internal sealed class ReportCompareCommand(IAnsiConsole console, ReportSource source) : Command<ReportCompareCommand.Settings>
{
    internal sealed class Settings : ReportSettings
    {
        [CommandArgument(0, "<rapport-a>")]
        [Description("Identifiant d'une construction, ou fichier d'un rapport.")]
        public string First { get; set; } = string.Empty;

        [CommandArgument(1, "<rapport-b>")]
        [Description("L'autre.")]
        public string Second { get; set; } = string.Empty;

        [CommandOption("-o|--output <FICHIER>")]
        [Description("Page HTML à écrire.")]
        public string? Output { get; set; }
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var comparison = ReportComparison.Of(source.Read(settings.Workspace, settings.First), source.Read(settings.Workspace, settings.Second));
        if (settings.Output is { } output)
        {
            var written = OutputFiles.WriteText(HostPaths.ToAbsolute(output), BuildReportHtml.Render(comparison));
            if (!settings.Json)
            {
                console.WriteMarkupLine($"[green]Comparaison écrite[/] : {written}");
                return ExitCodes.Success;
            }
        }

        if (settings.Json)
        {
            console.WriteJson(new { comparison.IsSame, comparison.Results, comparison.Entries, Images = comparison.Images.Select(i => new { i.Name, i.BytesBefore, i.BytesAfter, i.Differences }) });
            return ExitCodes.Success;
        }

        if (comparison.IsSame)
        {
            console.WriteRawLine("Aucune différence.");
            return ExitCodes.Success;
        }

        Write(null, comparison.Results);
        Write(null, comparison.Entries);
        foreach (var image in comparison.Images.Where(i => i.Differences.Count > 0))
        {
            Write(image.Name, image.Differences);
        }

        return ExitCodes.Success;
    }

    private void Write(string? title, IReadOnlyList<ReportDifference> differences)
    {
        if (title is not null)
        {
            console.WriteMarkupLine($"[bold]{title}[/]");
        }

        foreach (var group in differences.GroupBy(d => d.Kind))
        {
            console.WriteRawLine(string.Create(CultureInfo.InvariantCulture, $"{group.Key} ({group.Count()}) :"));
            foreach (var difference in group)
            {
                console.WriteRawLine("  " + difference.Status switch
                {
                    ReportStatus.Added => $"+ {difference.Name}{Value(difference)}",
                    ReportStatus.Removed => $"- {difference.Name}{Value(difference)}",
                    _ => $"~ {difference.Name}{Value(difference)}",
                });
            }
        }

        static string Value(ReportDifference difference) => string.Join(" → ", new[] { difference.Before, difference.After }.Where(v => v is not null)) is { Length: > 0 } value ? $" : {value}" : string.Empty;
    }
}

/// <summary>Efface une construction de la liste.</summary>
internal sealed class ReportDeleteCommand(IAnsiConsole console, ReportSource source) : AsyncCommand<ReportDeleteCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<identifiant>")]
        [Description("Construction de « ntlike report list ».")]
        public string Id { get; set; } = string.Empty;

        [CommandOption("-w|--workspace <DOSSIER>")]
        [Description("Espace de travail. Par défaut : C:\\NTLike, ou ~/NTLike sous Linux.")]
        public string? Workspace { get; set; }

        [CommandOption("-y|--yes")]
        [Description("Sans confirmation.")]
        public bool Yes { get; set; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var build = source.Find(settings.Workspace, settings.Id);
        if (build.State == BuildState.Running)
        {
            // Son journal est la seule trace des images encore montées.
            throw new CliException(ExitCodes.InvalidArguments, build.StopText + ".", source.IsRunning(build) ? "Elle est encore en cours." : "ntlike image cleanup l'abandonne.");
        }

        Confirmation.EnsurePossible(console, settings.Yes, "Ajoutez --yes pour effacer sans confirmation.");
        if (!settings.Yes && !await Confirmation.AskAsync(console, $"Effacer le journal et le rapport de {build.Preset} ({FrenchFormat.DateAndTime(build.Updated)}) ?", cancellationToken).ConfigureAwait(false))
        {
            return ExitCodes.Cancelled;
        }

        source.Delete(build);
        console.WriteMarkupLine($"[green]Effacée[/] : {build.Id}");
        return ExitCodes.Success;
    }
}

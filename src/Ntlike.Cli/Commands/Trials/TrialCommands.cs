using System.ComponentModel;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Security;
using Ntlike.Core.Trials;
using Ntlike.Core.Utilities;
using Ntlike.Platform.Windows;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Trials;

/// <summary>Options communes aux essais.</summary>
internal abstract class TrialSettings : CommandSettings
{
    [CommandOption("-w|--workspace <DOSSIER>")]
    [Description("Espace de travail. Par défaut : C:\\NTLike, ou ~/NTLike sous Linux.")]
    public string? Workspace { get; set; }

    [CommandOption("--json")]
    [Description("Sortie JSON.")]
    public bool Json { get; set; }
}

/// <summary>Essais d'un espace de travail, et programme de machine virtuelle de cet ordinateur.</summary>
internal sealed class TrialServices(IHostEnvironment host, IFileSystem files, ITrialHost machines, TrialStore store, TrialRunner runner)
{
    public ITrialHost Machines { get; } = machines;

    public TrialStore Store { get; } = store;

    public BuildJournals Journals { get; } = new(files);

    public TrialRunner Runner { get; } = runner;

    public WorkspaceLayout Layout(string? workspace) => new(HostPaths.Workspace(workspace, host.IsWindows ? null : new Preset { System = PresetSystem.Linux }, host.IsWindows));

    public StoredTrial Find(string? workspace, string? id)
    {
        var layout = Layout(workspace);
        var found = string.IsNullOrWhiteSpace(id) ? Store.List(layout).FirstOrDefault() : Store.Find(File.Exists(id) || Directory.Exists(id) ? HostPaths.ToAbsolute(id) : id, layout);
        return found ?? throw new CliException(ExitCodes.InvalidArguments, string.IsNullOrWhiteSpace(id) ? $"Aucun essai dans {layout.Root}." : $"Essai introuvable : {id}", "ntlike trial list");
    }

    /// <summary>Refuse l'opération si les machines virtuelles ne sont pas prêtes.</summary>
    public async Task<TrialHostStatus> RequireAsync(WorkspaceLayout layout, CancellationToken cancellationToken)
    {
        var status = await Machines.ReadStatusAsync(layout, cancellationToken).ConfigureAwait(false);
        return status.Problem is { } problem
            ? throw new CliException(
                status.State switch
                {
                    TrialHostState.NotElevated => ExitCodes.NotElevated,
                    TrialHostState.RestartRequired => ExitCodes.RestartRequired,
                    _ => ExitCodes.Error,
                },
                problem,
                status.State == TrialHostState.NotEnabled ? "ntlike trial host --enable" : status.Detail)
            : status;
    }

    public static void Write(IAnsiConsole console, TrialReport report)
    {
        foreach (var result in report.Results)
        {
            console.WriteRawLine();
            console.WriteMarkupLine($"[bold]{TrialText.Name(result.Scenario)}[/] : {string.Join(", ", new[] { result.System, result.Reading, TrialText.Duration(result.Seconds) }.Where(t => t.Length > 0))}");
            foreach (var section in result.Checks.GroupBy(c => c.Section))
            {
                console.WriteMarkupLine($"  [bold]{section.Key}[/]");
                foreach (var check in section.OrderBy(c => c.State switch { TrialCheckState.Failed => 0, TrialCheckState.Review => 1, TrialCheckState.Skipped => 2, _ => 3 }))
                {
                    var color = check.State switch { TrialCheckState.Failed => "red", TrialCheckState.Review => "yellow", TrialCheckState.Right => "green", _ => "grey" };
                    var expected = check.Expected.Length > 0 && check.State is TrialCheckState.Failed or TrialCheckState.Review ? $" (attendu : {check.Expected})" : string.Empty;
                    console.WriteMarkupLine($"    [{color}]{TrialText.Name(check.State)}[/] : {check.Name}{(check.Actual.Length > 0 ? " — " + check.Actual : string.Empty)}{expected}");
                }
            }

            if (result.Kept)
            {
                console.WriteMarkupLine($"  Machine gardée : {result.Machine}");
            }
        }

        console.WriteRawLine();
        var verdict = report.State switch { TrialCheckState.Failed => "red", TrialCheckState.Review => "yellow", TrialCheckState.Right => "green", _ => "grey" };
        console.WriteMarkupLine($"[bold {verdict}]{report.Verdict}[/]");
    }
}

/// <summary>Installe une image dans une machine virtuelle et la contrôle ; code 10 si un contrôle échoue.</summary>
internal sealed class TrialRunCommand(IAnsiConsole console, ErrorConsole errors, IHostEnvironment host, TrialServices trials, PlanPreparer preparer, IEnumerable<ISecretProtector> protectors)
    : AsyncCommand<TrialRunCommand.Settings>
{
    internal sealed class Settings : TrialSettings
    {
        [CommandArgument(0, "<preset>")]
        [Description("Preset qui a fait l'image (*.ntlike.json).")]
        public string PresetPath { get; set; } = string.Empty;

        [CommandArgument(1, "[image]")]
        [Description("ISO, WIM, ESD ou disque virtuel. Par défaut : l'image de la dernière construction de ce preset.")]
        public string? Image { get; set; }

        [CommandOption("--build <IDENTIFIANT>")]
        [Description("Image de cette construction (ntlike report list).")]
        public string? Build { get; set; }

        [CommandOption("--network")]
        [Description("Démarre par le réseau du commutateur (WDS, FOG, kit réseau), sans image.")]
        public bool Network { get; set; }

        [CommandOption("-i|--index <INDEX>")]
        [Description("Édition installée depuis un WIM, ou depuis une ISO sans fichier de réponses. Par défaut : celle du preset, sinon 1.")]
        public int? Index { get; set; }

        [CommandOption("--scenario <SCENARIO>")]
        [Description("normal, twoDisks, powerCut, reinstall ou maintenance ; répétable. Remplace ceux du preset.")]
        public TrialScenario[] Scenarios { get; set; } = [];

        [CommandOption("--switch <NOM>")]
        [Description("Commutateur Hyper-V, ou « user » pour QEMU. Sans lui, réseau isolé.")]
        public string? Switch { get; set; }

        [CommandOption("--memory <MO>")]
        [Description("Mémoire de la machine, en Mo.")]
        public int? Memory { get; set; }

        [CommandOption("--processors <NOMBRE>")]
        [Description("Processeurs de la machine.")]
        public int? Processors { get; set; }

        [CommandOption("--disk <GO>")]
        [Description("Taille du disque, en Go.")]
        public int? Disk { get; set; }

        [CommandOption("--update-file <FICHIER>")]
        [Description("Scénario maintenance : mise à jour .msu ou .cab.")]
        public string? Update { get; set; }

        [CommandOption("--capability <NOM>")]
        [Description("Scénario maintenance : capacité à ajouter.")]
        public string? Capability { get; set; }

        [CommandOption("--capability-source <ISO>")]
        [Description("Scénario maintenance : ISO des fonctionnalités à la demande.")]
        public string? CapabilitySource { get; set; }

        [CommandOption("--ignore <CONTROLE>")]
        [Description("Contrôle sans effet sur le résultat, * et ? acceptés ; répétable.")]
        public string[] Ignore { get; set; } = [];

        [CommandOption("--timeout <MINUTES>")]
        [Description("Durée maximale d'un scénario.")]
        public int? Timeout { get; set; }

        [CommandOption("--keep")]
        [Description("Garde la machine à la fin.")]
        public bool Keep { get; set; }

        [CommandOption("--user <COMPTE>")]
        [Description("Administrateur de la machine, quand le preset n'en a pas ; son mot de passe est demandé.")]
        public string? User { get; set; }

        [CommandOption("--password-env <VARIABLE>")]
        [Description("Variable d'environnement qui contient ce mot de passe.")]
        public string? PasswordVariable { get; set; }

        [CommandOption("-o|--output <FICHIER>")]
        [Description("Copie du rapport : .html ou .json.")]
        public string? Output { get; set; }

        [CommandOption("--what-if")]
        [Description("Montre ce qui serait essayé, sans rien créer.")]
        public bool WhatIf { get; set; }

        public override ValidationResult Validate() => this switch
        {
            { Network: true, Image: not null } or { Network: true, Build: not null } or { Image: not null, Build: not null } => ValidationResult.Error("Indiquez une image, --build ou --network, pas plusieurs."),
            { Index: < 1 } => ValidationResult.Error("Les index d'édition commencent à 1."),
            { PasswordVariable: not null, User: null } => ValidationResult.Error("--password-env accompagne --user."),
            _ => ValidationResult.Success(),
        };
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var preset = PresetFiles.Load(settings.PresetPath).Preset;
        PresetSecrets.UseEnvironment(preset, host.GetEnvironmentVariable);
        Apply(settings, preset.Trial);
        var layout = trials.Layout(settings.Workspace);
        var (image, build) = Find(settings, preset, layout);
        var inputs = preparer.CreateInputs(
            new BuildRequest { PresetFile = HostPaths.ToAbsolute(settings.PresetPath), PresetDirectory = PresetFiles.DirectoryOf(settings.PresetPath), WorkspaceRoot = layout.Root },
            PresetFiles.DirectoryOf(settings.PresetPath));
        var plan = TrialPlanner.Create(
            new TrialRequest
            {
                Image = image,
                Build = build,
                Preset = preset,
                Index = settings.Index,
                Engine = trials.Machines.Engine,
                User = settings.User,
                Password = settings.User is null ? null
                    : settings.PasswordVariable is { } variable ? SecretValue.FromEnvironment(variable)
                    : SecretValue.PromptAtBuild($"Mot de passe de {settings.User}"),
                Date = host.Now,
                Layout = layout,
                PresetDirectory = PresetFiles.DirectoryOf(settings.PresetPath),
            },
            inputs);
        var notes = settings.Json ? errors.Console : console;
        var masker = new SecretMasker();
        IssueReport.Write(notes, plan.Issues, masker);
        if (settings.WhatIf || plan.HasErrors)
        {
            Describe(plan, settings.Json);
            return IssueReport.ExitCode(plan.Issues);
        }

        await trials.RequireAsync(layout, cancellationToken).ConfigureAwait(false);
        var secrets = ConsoleSecretResolver.Create(errors.ForPrompts(console), protectors, environment: host.GetEnvironmentVariable, cancellationToken: cancellationToken);
        TrialReport report;
        using (SystemAwake.Begin())
        {
            report = await trials.Runner.RunAsync(
                plan,
                secrets,
                inputs,
                progress =>
                {
                    if (progress.IsMoment)
                    {
                        var scenario = progress.Count > 1 ? $"{progress.Number}/{progress.Count} {TrialText.Name(progress.Scenario)}, " : string.Empty;
                        notes.WriteNote($"{scenario}{TimeSpan.FromSeconds(progress.Seconds):hh\\:mm\\:ss} {progress.Text}");
                    }
                },
                cancellationToken).ConfigureAwait(false);
        }

        var stored = trials.Store.Find(report.Id, layout);
        if (settings.Json)
        {
            console.WriteRawLine(report.ToJson());
        }
        else
        {
            TrialServices.Write(console, report);
        }

        if (stored is not null)
        {
            notes.WriteMarkupLine($"Rapport : {HostPaths.ToLocal(stored.Html) ?? stored.Html}");
        }

        if (settings.Output is { } output)
        {
            var path = OutputFiles.WriteText(HostPaths.ToAbsolute(output), WinPath.GetExtension(output).Equals(".json", StringComparison.OrdinalIgnoreCase) || stored is null ? report.ToJson() : trials.Store.Page(stored));
            notes.WriteMarkupLine($"Rapport : {path}");
        }

        cancellationToken.ThrowIfCancellationRequested();
        return report.State == TrialCheckState.Failed ? ExitCodes.ChecksFailed : ExitCodes.Success;
    }

    private static void Apply(Settings settings, TrialOptions options)
    {
        if (settings.Scenarios.Length > 0)
        {
            options.Scenarios = [.. settings.Scenarios];
        }

        options.Switch = settings.Switch ?? options.Switch;
        options.MemoryMb = settings.Memory ?? options.MemoryMb;
        options.Processors = settings.Processors ?? options.Processors;
        options.DiskSizeGb = settings.Disk ?? options.DiskSizeGb;
        options.TimeoutMinutes = settings.Timeout ?? options.TimeoutMinutes;
        options.Update = settings.Update is { } update ? HostPaths.ToAbsolute(update) : options.Update;
        options.Capability = settings.Capability ?? options.Capability;
        options.CapabilitySource = settings.CapabilitySource is { } source ? HostPaths.ToAbsolute(source) : options.CapabilitySource;
        options.KeepMachine |= settings.Keep;
        options.IgnoredChecks.AddRange(settings.Ignore);
    }

    private (string Image, BuildJournal? Build) Find(Settings settings, Preset preset, WorkspaceLayout layout)
    {
        var journals = trials.Journals.List(layout.Root);
        if (settings.Network)
        {
            return (string.Empty, TrialSource.LastBuild(journals, preset.Name, HostPaths.ToAbsolute(settings.PresetPath)));
        }

        if (settings.Image is { } image)
        {
            var path = HostPaths.ToAbsolute(image);
            return (path, TrialSource.BuildOf(journals, path));
        }

        var source = settings.Build is { } id
            ? journals.Where(j => j.Id.StartsWith(id, StringComparison.OrdinalIgnoreCase)).ToList() switch
            {
                [var only] => TrialSource.Of(only),
                [] => throw new CliException(ExitCodes.InvalidArguments, $"Construction introuvable : {id}", "ntlike report list"),
                _ => throw new CliException(ExitCodes.InvalidArguments, $"Plusieurs constructions commencent par « {id} ».", "ntlike report list"),
            }
            : TrialSource.Last(journals, preset.Name, HostPaths.ToAbsolute(settings.PresetPath));
        return source is null
            ? throw new CliException(ExitCodes.InvalidArguments, settings.Build is null ? "Aucune construction de ce preset n'a produit d'image à essayer." : "Cette construction n'a pas produit d'image à essayer.", "Indiquez l'image après le preset.")
            : (source.Path, source.Build);
    }

    private void Describe(TrialPlan plan, bool json)
    {
        if (json)
        {
            console.WriteJson(new { plan.Image, Edition = plan.Edition is { } chosen ? new { chosen.Index, chosen.Name, chosen.ImageName } : null, plan.Hardware, Scenarios = plan.Scenarios.Select(s => s.Scenario), plan.Additions, Issues = IssueReport.ToJson(plan.Issues, new SecretMasker()) });
            return;
        }

        if (plan.HasErrors)
        {
            return;
        }

        var table = ConsoleOutput.CreatePropertyTable();
        table.AddTextRow("Image", plan.Image.Kind == TrialMediaKind.Network ? "Réseau" : plan.Image.Path);
        Row("Construction", plan.Image.BuildId);
        Row("Édition", plan.Edition is { } edition ? $"{edition.Index} {edition.Name}" : string.Empty);
        table.AddTextRow("Scénarios", string.Join(", ", plan.Scenarios.Select(s => TrialText.Name(s.Scenario))));
        table.AddTextRow("Machine", $"{plan.Hardware.MemoryMb} Mo, {plan.Hardware.Processors} processeurs" + (plan.Image.Kind == TrialMediaKind.Disk ? string.Empty : $", {plan.Hardware.DiskSizeGb} Go"));
        table.AddTextRow("Réseau", plan.Isolated ? "isolé" : plan.Hardware.Switch);
        Row("Ajouté", string.Join("\n", plan.Additions));
        console.WriteFull(table);

        void Row(string name, string value)
        {
            if (value.Length > 0)
            {
                table.AddTextRow(name, value);
            }
        }
    }
}

/// <summary>Essai (<c>trial list --json</c>).</summary>
internal sealed record TrialJson(string Id, DateTimeOffset Date, string Preset, string Image, string Build, TrialCheckState State, string Verdict, int Seconds, string Folder);

/// <summary>Liste les essais.</summary>
internal sealed class TrialListCommand(IAnsiConsole console, TrialServices trials) : Command<TrialListCommand.Settings>
{
    internal sealed class Settings : TrialSettings;

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var layout = trials.Layout(settings.Workspace);
        var all = trials.Store.List(layout);
        if (settings.Json)
        {
            console.WriteJson(all.Select(t => new TrialJson(t.Report.Id, t.Report.Started, t.Report.Image.Preset, t.Report.Image.Path, t.Report.Image.BuildId, t.Report.State, t.Report.Verdict, t.Report.Seconds, t.Folder)).ToList());
            return ExitCodes.Success;
        }

        if (all.Count == 0)
        {
            console.WriteRawLine($"Aucun essai dans {layout.Root}.");
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("Identifiant", "Date", "Preset", "Image", "Résultat", "Durée");
        foreach (var trial in all.Select(t => t.Report))
        {
            table.AddTextRow(trial.Id, FrenchFormat.DateAndTime(trial.Started), trial.Image.Preset, trial.Image.Kind == TrialMediaKind.Network ? "Réseau" : WinPath.GetFileName(WinPath.Normalize(trial.Image.Path)), trial.Verdict, TrialText.Duration(trial.Seconds));
        }

        console.WriteFull(table);
        return ExitCodes.Success;
    }
}

/// <summary>Affiche ou exporte le résultat d'un essai.</summary>
internal sealed class TrialShowCommand(IAnsiConsole console, TrialServices trials) : Command<TrialShowCommand.Settings>
{
    internal sealed class Settings : TrialSettings
    {
        [CommandArgument(0, "[essai]")]
        [Description("Identifiant ou fichier d'un essai. Par défaut : le dernier.")]
        public string? Trial { get; set; }

        [CommandOption("-o|--output <FICHIER>")]
        [Description("Fichier à écrire : .html ou .json.")]
        public string? Output { get; set; }
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var trial = trials.Find(settings.Workspace, settings.Trial);
        if (settings.Output is { } output)
        {
            var path = OutputFiles.WriteText(HostPaths.ToAbsolute(output), WinPath.GetExtension(output).Equals(".json", StringComparison.OrdinalIgnoreCase) ? trial.Report.ToJson() : trials.Store.Page(trial));
            if (!settings.Json)
            {
                console.WriteMarkupLine($"Rapport : {path}");
                return ExitCodes.Success;
            }
        }

        if (settings.Json)
        {
            console.WriteRawLine(trial.Report.ToJson());
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreatePropertyTable();
        table.AddTextRow("Essai", trial.Report.Id);
        table.AddTextRow("Date", FrenchFormat.DateAndTime(trial.Report.Started));
        table.AddTextRow("Preset", trial.Report.Image.Preset);
        table.AddTextRow("Image", trial.Report.Image.Path);
        table.AddTextRow("Construction", trial.Report.Image.BuildId);
        console.WriteFull(table);
        TrialServices.Write(console, trial.Report);
        return ExitCodes.Success;
    }
}

/// <summary>Compare deux essais ; code 10 si le second est moins bon.</summary>
internal sealed class TrialCompareCommand(IAnsiConsole console, TrialServices trials) : Command<TrialCompareCommand.Settings>
{
    internal sealed class Settings : TrialSettings
    {
        [CommandArgument(0, "<avant>")]
        [Description("Identifiant ou fichier d'un essai.")]
        public string Before { get; set; } = string.Empty;

        [CommandArgument(1, "<après>")]
        [Description("L'autre.")]
        public string After { get; set; } = string.Empty;

        [CommandOption("-o|--output <FICHIER>")]
        [Description("Page HTML à écrire.")]
        public string? Output { get; set; }
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var comparison = TrialComparison.Compare(trials.Find(settings.Workspace, settings.Before).Report, trials.Find(settings.Workspace, settings.After).Report);
        var path = settings.Output is { } output ? OutputFiles.WriteText(HostPaths.ToAbsolute(output), TrialReportHtml.Render(comparison)) : null;
        if (settings.Json)
        {
            console.WriteJson(new { Before = comparison.Before.Id, After = comparison.After.Id, comparison.Verdict, comparison.IsWorse, comparison.Differences });
        }
        else
        {
            foreach (var difference in comparison.Differences)
            {
                var color = difference.IsWorse ? "red" : difference.IsBetter ? "green" : "grey";
                console.WriteMarkupLine($"[{color}]{difference.Section}, {difference.Name}[/] : {Describe(difference.Before)} → {Describe(difference.After)}");
            }

            console.WriteMarkupLine($"[bold]{comparison.Verdict}[/]");
            if (path is not null)
            {
                console.WriteMarkupLine($"Comparaison : {path}");
            }
        }

        return comparison.IsWorse ? ExitCodes.ChecksFailed : ExitCodes.Success;

        static string Describe(TrialCheck? check) => check is null ? "absent" : TrialText.Name(check.State).ToLowerInvariant() + (check.Actual.Length > 0 ? $" ({check.Actual})" : string.Empty);
    }
}

/// <summary>Efface le rapport d'un essai.</summary>
internal sealed class TrialDeleteCommand(IAnsiConsole console, TrialServices trials) : Command<TrialDeleteCommand.Settings>
{
    internal sealed class Settings : TrialSettings
    {
        [CommandArgument(0, "<essai>")]
        [Description("Essai de « ntlike trial list ».")]
        public string Trial { get; set; } = string.Empty;
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var trial = trials.Find(settings.Workspace, settings.Trial);
        trials.Store.Delete(trial);
        if (settings.Json)
        {
            console.WriteJson(new { Deleted = trial.Report.Id });
        }
        else
        {
            console.WriteRawLine($"Essai effacé : {trial.Report.Id}");
        }

        return ExitCodes.Success;
    }
}

/// <summary>Liste ou efface les machines d'essai.</summary>
internal sealed class TrialCleanCommand(IAnsiConsole console, ErrorConsole errors, TrialServices trials) : AsyncCommand<TrialCleanCommand.Settings>
{
    internal sealed class Settings : TrialSettings
    {
        [CommandOption("--kept")]
        [Description("Efface aussi les machines gardées.")]
        public bool Kept { get; set; }

        [CommandOption("--what-if")]
        [Description("Montre les machines d'essai, sans rien effacer.")]
        public bool WhatIf { get; set; }

        [CommandOption("-y|--yes")]
        [Description("Sans confirmation.")]
        public bool Yes { get; set; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var layout = trials.Layout(settings.Workspace);
        await trials.RequireAsync(layout, cancellationToken).ConfigureAwait(false);
        var found = await trials.Machines.FindAsync(layout, cancellationToken).ConfigureAwait(false);
        var erased = found.Where(m => !m.Busy && (settings.Kept || !m.Kept)).ToList();
        if (!settings.WhatIf && erased.Exists(m => m.Kept))
        {
            var prompts = errors.ForPrompts(console);
            Confirmation.EnsurePossible(prompts, settings.Yes, "Ajoutez --yes.");
            if (!settings.Yes && !await Confirmation.AskAsync(prompts, $"Effacer {erased.Count(m => m.Kept)} machine(s) gardée(s) ?", cancellationToken).ConfigureAwait(false))
            {
                return ExitCodes.Cancelled;
            }
        }

        if (!settings.WhatIf)
        {
            foreach (var machine in erased)
            {
                await trials.Runner.RemoveAsync(machine, layout, cancellationToken).ConfigureAwait(false);
            }
        }

        if (settings.Json)
        {
            console.WriteJson(found.Select(m => new { m.Name, m.Folder, m.Kept, m.Busy, m.Bytes, Erased = !settings.WhatIf && erased.Contains(m) }).ToList());
            return ExitCodes.Success;
        }

        if (found.Count == 0)
        {
            console.WriteRawLine("Aucune machine d'essai.");
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("Machine", "État", "Place", "Dossier");
        foreach (var machine in found)
        {
            table.AddTextRow(machine.Name, machine.Busy ? "Essai en cours" : !settings.WhatIf && erased.Contains(machine) ? "Effacée" : machine.Kept ? "Gardée" : "Reste d'un essai coupé", FrenchFormat.Size(machine.Bytes), HostPaths.ToLocal(machine.Folder) ?? machine.Folder);
        }

        console.WriteFull(table);
        return ExitCodes.Success;
    }
}

/// <summary>Dit si cet ordinateur peut faire des essais ; active Hyper-V sur demande.</summary>
internal sealed class TrialHostCommand(IAnsiConsole console, ErrorConsole errors, TrialServices trials) : AsyncCommand<TrialHostCommand.Settings>
{
    internal sealed class Settings : TrialSettings
    {
        [CommandOption("--enable")]
        [Description("Active Hyper-V. L'ordinateur n'est pas redémarré.")]
        public bool Enable { get; set; }

        [CommandOption("-y|--yes")]
        [Description("Sans confirmation.")]
        public bool Yes { get; set; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var layout = trials.Layout(settings.Workspace);
        var status = await trials.Machines.ReadStatusAsync(layout, cancellationToken).ConfigureAwait(false);
        if (settings.Enable && status.State == TrialHostState.NotEnabled)
        {
            var prompts = errors.ForPrompts(console);
            Confirmation.EnsurePossible(prompts, settings.Yes, "Ajoutez --yes.");
            if (!settings.Yes && !await Confirmation.AskAsync(prompts, "Activer Hyper-V sur cet ordinateur ?", cancellationToken).ConfigureAwait(false))
            {
                return ExitCodes.Cancelled;
            }

            var restart = await trials.Machines.EnableAsync(layout, errors.Console.WriteNote, cancellationToken).ConfigureAwait(false);
            status = restart ? status with { State = TrialHostState.RestartRequired } : await trials.Machines.ReadStatusAsync(layout, cancellationToken).ConfigureAwait(false);
        }

        if (settings.Json)
        {
            console.WriteJson(new { status.Engine, status.State, status.Problem, status.Detail, status.Edition, status.Processors, status.FreeMemoryMb, status.Switches });
        }
        else
        {
            var table = ConsoleOutput.CreatePropertyTable();
            table.AddTextRow(TrialText.Name(status.Engine), status.Problem ?? "Prêt");
            table.AddTextRow("Détail", status.Detail);
            table.AddTextRow("Système", status.Edition);
            table.AddTextRow("Mémoire libre", status.FreeMemoryMb > 0 ? $"{status.FreeMemoryMb} Mo" : null);
            table.AddTextRow("Commutateurs", string.Join(", ", status.Switches.Select(s => s.Name)));
            console.WriteFull(table);
        }

        return status.State switch
        {
            TrialHostState.Ready => ExitCodes.Success,
            TrialHostState.RestartRequired => ExitCodes.RestartRequired,
            TrialHostState.NotElevated => ExitCodes.NotElevated,
            _ => ExitCodes.Error,
        };
    }
}

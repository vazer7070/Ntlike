using System.ComponentModel;
using System.Globalization;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Core.Execution;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Presets;

/// <summary>Réglages communs aux commandes qui choisissent des parties.</summary>
internal abstract class PresetPartsSettings : CommandSettings
{
    [CommandOption("--parts <PARTIES>")]
    [Description("Parties du preset, séparées par des virgules (unattend, registry, deployment.fog…). Par défaut : toutes.")]
    public string? Parts { get; set; }

    [CommandOption("--json")]
    [Description("Sortie JSON.")]
    public bool Json { get; set; }

    /// <summary>Parties demandées ; null = toutes.</summary>
    /// <exception cref="CliException">Partie inconnue.</exception>
    public IReadOnlyList<string>? ResolveParts()
    {
        if (string.IsNullOrWhiteSpace(Parts))
        {
            return null;
        }

        var parts = PresetParts.Resolve(Parts.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), out var unknown);
        return unknown.Count == 0
            ? parts
            : throw new CliException(ExitCodes.InvalidArguments, $"Partie inconnue : {string.Join(", ", unknown)}.", $"Parties : {string.Join(", ", PresetParts.All.Select(p => p.Id))}.");
    }
}

/// <summary>Résultat d'une fusion en JSON.</summary>
internal sealed record PresetMergeJson(string? Output, IReadOnlyList<PresetDifferenceJson> Changes, IReadOnlyList<PresetConflictJson> Conflicts, IReadOnlyList<IssueJson> Issues);

/// <summary>Réunit deux presets.</summary>
internal sealed class PresetMergeCommand(IAnsiConsole console, ErrorConsole errors, IHostEnvironment host, PresetWriter writer) : Command<PresetMergeCommand.Settings>
{
    internal sealed class Settings : PresetPartsSettings
    {
        [CommandArgument(0, "<premier>")]
        [Description("Preset complété.")]
        public string First { get; set; } = string.Empty;

        [CommandArgument(1, "<second>")]
        [Description("Preset dont les réglages sont repris.")]
        public string Second { get; set; } = string.Empty;

        [CommandOption("-o|--output <FICHIER>")]
        [Description("Preset à écrire. Sans lui, la fusion est seulement montrée.")]
        public string? Output { get; set; }

        [CommandOption("--replace")]
        [Description("Remplace les parties au lieu de les compléter.")]
        public bool Replace { get; set; }

        [CommandOption("--prefer-second")]
        [Description("En cas de conflit, garde la valeur du second preset.")]
        public bool PreferSecond { get; set; }

        [CommandOption("--force")]
        [Description("Remplace le fichier s'il existe déjà.")]
        public bool Force { get; set; }
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var parts = settings.ResolveParts();
        var output = string.IsNullOrWhiteSpace(settings.Output) ? null : PresetNewCommand.WithExtension(settings.Output.Trim());
        if (output is not null)
        {
            OutputFiles.EnsureCanWrite(output, settings.Force);
        }

        var issues = new List<ValidationIssue>();
        var (first, second) = (PresetFiles.Load(settings.First, issues), PresetFiles.Load(settings.Second, issues));
        var folder = output is null ? null : PresetFiles.DirectoryOf(output);
        var merged = PresetMerger.Merge(Keep(first, settings.First), Keep(second, settings.Second), new PresetMergeOptions
        {
            Parts = parts,
            Mode = _ => settings.Replace ? PresetMergeMode.Replace : PresetMergeMode.Complete,
            TakeOther = _ => settings.PreferSecond,
        });
        issues.AddRange(merged.Issues);
        var changes = PresetComparison.Compare(first, merged.Preset);
        if (output is not null)
        {
            merged.Preset.ModifiedAt = host.Now;
            output = writer.Save(output, merged.Preset);
        }

        if (settings.Json)
        {
            console.WriteJson(new PresetMergeJson(output, PresetDifferenceJson.From(changes), PresetConflictJson.From(merged.Conflicts), IssueReport.ToJson(issues, SecretMasker.Default)));
            return ExitCodes.Success;
        }

        PresetExchangeReport.Write(console, changes);
        PresetExchangeReport.Write(errors.Console, merged.Conflicts);
        IssueReport.Write(errors.Console, issues, SecretMasker.Default);
        console.WriteMarkupLine(output is null ? $"Rien n'est écrit sans -o." : (FormattableString)$"Preset enregistré : [bold]{output}[/]");
        return ExitCodes.Success;

        // Les fichiers désignés à partir d'un autre dossier restent les mêmes.
        Preset Keep(Preset preset, string file) => folder is null ? preset : PresetFolder.Keep(preset, PresetFiles.DirectoryOf(file), folder);
    }
}

/// <summary>Compare deux presets.</summary>
internal sealed class PresetDiffCommand(IAnsiConsole console, ErrorConsole errors) : Command<PresetDiffCommand.Settings>
{
    internal sealed class Settings : PresetPartsSettings
    {
        [CommandArgument(0, "<premier>")]
        [Description("Premier preset.")]
        public string First { get; set; } = string.Empty;

        [CommandArgument(1, "<second>")]
        [Description("Second preset.")]
        public string Second { get; set; } = string.Empty;
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var parts = settings.ResolveParts();
        var issues = new List<ValidationIssue>();
        Write(console, PresetComparison.Compare(PresetFiles.Load(settings.First, issues), PresetFiles.Load(settings.Second, issues)), parts, settings.Json);
        IssueReport.Write(errors.Console, issues, SecretMasker.Default);
        return ExitCodes.Success;
    }

    internal static void Write(IAnsiConsole console, IReadOnlyList<PresetDifference> all, IReadOnlyList<string>? parts, bool json)
    {
        // Un réglage demandé peut être à l'intérieur d'un objet montré en entier.
        var differences = parts is null ? all : all.Where(d => parts.Any(p => PresetParts.IsWithin(d.Path, p) || PresetParts.IsWithin(p, d.Path))).ToList();
        if (json)
        {
            console.WriteJson(PresetDifferenceJson.From(differences));
        }
        else if (differences.Count == 0)
        {
            console.WriteRawLine("Aucune différence.");
        }
        else
        {
            PresetExchangeReport.Write(console, differences);
        }
    }
}

/// <summary>Version gardée d'un preset, en JSON.</summary>
internal sealed record PresetVersionJson(int Number, DateTimeOffset Date, IReadOnlyList<string> Builds);

/// <summary>Versions précédentes d'un preset.</summary>
internal sealed class PresetHistoryCommand(IAnsiConsole console, ErrorConsole errors, PresetHistory history, PresetWriter writer) : Command<PresetHistoryCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<preset>")]
        [Description("Fichier preset (*.ntlike.json).")]
        public string PresetPath { get; set; } = string.Empty;

        [CommandOption("--diff <NUMERO>")]
        [Description("Différences entre cette version et le preset actuel.")]
        public int? Diff { get; set; }

        [CommandOption("--restore <NUMERO>")]
        [Description("Reprend cette version ; l'actuelle est gardée.")]
        public int? Restore { get; set; }

        [CommandOption("-o|--output <FICHIER>")]
        [Description("Avec --restore : fichier à écrire au lieu du preset.")]
        public string? Output { get; set; }

        [CommandOption("--force")]
        [Description("Remplace le fichier indiqué par -o s'il existe déjà.")]
        public bool Force { get; set; }

        [CommandOption("--clear")]
        [Description("Oublie toutes les versions de ce preset.")]
        public bool Clear { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON.")]
        public bool Json { get; set; }

        public override ValidationResult Validate() =>
            (Diff is null ? 0 : 1) + (Restore is null ? 0 : 1) + (Clear ? 1 : 0) > 1 ? ValidationResult.Error("--diff, --restore et --clear s'excluent.")
            : Output is not null && Restore is null ? ValidationResult.Error("-o|--output n'a de sens qu'avec --restore.")
            : ValidationResult.Success();
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var path = HostPaths.ToAbsolute(settings.PresetPath);
        var versions = history.List(path);
        if (settings.Clear)
        {
            history.Clear(path);
            console.WriteRawLine($"Versions oubliées : {versions.Count}.");
            return ExitCodes.Success;
        }

        if (settings.Diff is { } compared)
        {
            var issues = new List<ValidationIssue>();
            PresetDiffCommand.Write(console, PresetComparison.Compare(PresetHistory.Load(Find(versions, compared)), PresetFiles.Load(path, issues)), null, settings.Json);
            IssueReport.Write(errors.Console, issues, SecretMasker.Default);
            return ExitCodes.Success;
        }

        if (settings.Restore is { } restored)
        {
            var version = Find(versions, restored);
            var preset = PresetHistory.Load(version);
            var output = path;
            if (!string.IsNullOrWhiteSpace(settings.Output))
            {
                output = PresetNewCommand.WithExtension(settings.Output.Trim());
                OutputFiles.EnsureCanWrite(output, settings.Force);
            }

            output = writer.Save(output, preset);
            console.WriteMarkupLine($"Version du {Text(version.Date)} reprise : [bold]{output}[/]");
            return ExitCodes.Success;
        }

        if (settings.Json)
        {
            console.WriteJson(versions.Select(v => new PresetVersionJson(v.Number, v.Date, v.Builds)).ToList());
            return ExitCodes.Success;
        }

        if (versions.Count == 0)
        {
            console.WriteRawLine("Aucune version gardée.");
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("N°", "Date", "Constructions");
        foreach (var version in versions)
        {
            table.AddTextRow(version.Number.ToString(CultureInfo.InvariantCulture), Text(version.Date), string.Join(", ", version.Builds));
        }

        console.WriteFull(table);
        return ExitCodes.Success;
    }

    private static string Text(DateTimeOffset date) => date.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);

    private static PresetVersion Find(IReadOnlyList<PresetVersion> versions, int number) => versions.FirstOrDefault(v => v.Number == number)
        ?? throw new CliException(ExitCodes.InvalidArguments, $"Version inconnue : {number}.", versions.Count == 0 ? "Aucune version n'est gardée pour ce preset." : $"Versions gardées : 1 à {versions.Count}.");
}

/// <summary>Donnée remplacée dans une copie anonyme, en JSON.</summary>
internal sealed record AnonymizedSettingJson(string Path, string? Before, string? After);

/// <summary>Copie sans données privées, en JSON.</summary>
internal sealed record PresetExportJson(string? Output, IReadOnlyList<AnonymizedSettingJson> Changes, IReadOnlyList<string> ToReview);

/// <summary>Copie un preset sans ses données privées.</summary>
internal sealed class PresetExportCommand(IAnsiConsole console, ErrorConsole errors, PresetWriter writer) : Command<PresetExportCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<preset>")]
        [Description("Fichier preset (*.ntlike.json).")]
        public string PresetPath { get; set; } = string.Empty;

        [CommandOption("--anonymous")]
        [Description("Remplace mots de passe, clés, noms, adresses, comptes et chemins.")]
        public bool Anonymous { get; set; }

        [CommandOption("-o|--output <FICHIER>")]
        [Description("Copie à écrire. Sans elle, les remplacements sont seulement montrés.")]
        public string? Output { get; set; }

        [CommandOption("--force")]
        [Description("Remplace le fichier s'il existe déjà.")]
        public bool Force { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON.")]
        public bool Json { get; set; }

        public override ValidationResult Validate() => Anonymous
            ? ValidationResult.Success()
            : ValidationResult.Error("Ajoutez --anonymous : le preset lui-même se copie comme un fichier.");
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var output = string.IsNullOrWhiteSpace(settings.Output) ? null : PresetNewCommand.WithExtension(settings.Output.Trim());
        if (output is not null)
        {
            OutputFiles.EnsureCanWrite(output, settings.Force);
        }

        var issues = new List<ValidationIssue>();
        var copy = PresetAnonymizer.Anonymize(PresetFiles.Load(settings.PresetPath, issues));
        IssueReport.Write(errors.Console, issues, SecretMasker.Default);
        output = output is null ? null : writer.Save(output, copy.Preset);
        if (settings.Json)
        {
            console.WriteJson(new PresetExportJson(output, copy.Changes.Select(c => new AnonymizedSettingJson(c.Path, c.Before, c.After)).ToList(), copy.ToReview));
            return ExitCodes.Success;
        }

        foreach (var part in PresetNames.InPageOrder(copy.Changes, c => c.Path).GroupBy(c => c.Part))
        {
            console.WriteMarkupLine($"[bold]{part.Key.Title}[/]");
            foreach (var change in part)
            {
                console.WriteRawLine($"  {change}");
            }
        }

        if (copy.ToReview.Count > 0)
        {
            errors.Console.WriteWarning($"Textes libres à relire : {string.Join(", ", copy.ToReviewNames)}.");
        }

        console.WriteMarkupLine(output is null ? $"Rien n'est écrit sans -o." : (FormattableString)$"Copie anonyme : [bold]{output}[/]");
        return ExitCodes.Success;
    }
}

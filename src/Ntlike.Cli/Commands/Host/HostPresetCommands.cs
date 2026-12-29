using System.ComponentModel;
using Ntlike.Cli.Planning;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Imaging;
using Ntlike.Core.Installed;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Host;

/// <summary>Preset d'une commande <c>host</c>, sans source d'image.</summary>
internal sealed class InstalledPresetSettings : PresetSourceSettings
{
    protected override bool SourceRequired => false;

    public static InstalledPresetSettings For(string preset, string? workspace) => new() { PresetPath = preset, Workspace = workspace };

    /// <summary>Preset Windows ; un preset Linux n'a rien à dire à un Windows installé.</summary>
    /// <exception cref="CliException">Preset Linux.</exception>
    public static Preset LoadWindows(string path)
    {
        var preset = PresetFiles.Load(path).Preset;
        return preset.System == PresetSystem.Windows ? preset : throw new CliException(ExitCodes.InvalidArguments, $"{InstalledIssueCodes.NotWindows} : ce preset est pour Linux.");
    }
}

/// <summary>Sortie JSON de <c>host info</c>.</summary>
internal sealed record HostInfoJson(string Computer, string Root, bool Online, string Edition, string Release, string Version, string Language, ImageArchitecture Architecture, string Installation, IReadOnlyList<string> Others);

/// <summary>Affiche l'identité d'un Windows installé, et les autres de cet ordinateur.</summary>
internal sealed class HostInfoCommand(IAnsiConsole console, HostPlans plans, InstalledHost installed) : AsyncCommand<HostInfoCommand.Settings>
{
    internal sealed class Settings : HostSettings
    {
        [CommandOption("--json")]
        [Description("Sortie JSON.")]
        public bool Json { get; set; }
    }

    public override Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken) =>
        plans.WithTargetAsync(settings, "La lecture d'un Windows installé", windows =>
        {
            var others = settings.Target is null ? installed.OtherVolumes() : [];
            if (settings.Json)
            {
                console.WriteJson(new HostInfoJson(windows.Computer, windows.Root, windows.Online, windows.EditionId, windows.Release, windows.Version, windows.Language, windows.Architecture, windows.InstallationType, others));
                return Task.FromResult(ExitCodes.Success);
            }

            var table = ConsoleOutput.CreatePropertyTable();
            table.AddTextRow("Ordinateur", windows.Computer);
            table.AddTextRow("Windows", $"{windows.EditionId} {windows.Release} ({windows.Version})");
            table.AddTextRow("Architecture", windows.Architecture.ToString());
            table.AddTextRow("Langue", windows.Language);
            table.AddTextRow("Emplacement", windows.Root + (windows.Online ? " (démarré)" : string.Empty));
            if (others.Count > 0)
            {
                table.AddTextRow("Autres Windows", string.Join(", ", others));
            }

            console.WriteFull(table);
            return Task.FromResult(ExitCodes.Success);
        }, cancellationToken);
}

/// <summary>Compare un Windows installé à un preset ; code 10 quand il diffère.</summary>
internal sealed class HostCheckCommand(IAnsiConsole console, ErrorConsole errors, HostPlans plans, InstalledHost installed, PlanPreparer preparer) : AsyncCommand<HostCheckCommand.Settings>
{
    internal sealed class Settings : HostSettings
    {
        [CommandArgument(0, "<preset>")]
        [Description("Fichier preset (*.ntlike.json).")]
        public string PresetPath { get; set; } = string.Empty;

        [CommandOption("--users")]
        [Description("Compare aussi les réglages personnels des comptes existants.")]
        public bool Users { get; set; }

        [CommandOption("-o|--output <FICHIER>")]
        [Description("Écrit le résultat : .html ou .json.")]
        public string? Output { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON.")]
        public bool Json { get; set; }
    }

    public override Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var preset = InstalledPresetSettings.LoadWindows(settings.PresetPath);
        return plans.WithTargetAsync(settings, "La comparaison d'un Windows installé", async windows =>
        {
            var inputs = preparer.CreateInputs(InstalledPresetSettings.For(settings.PresetPath, settings.Workspace).ToRequest(), PresetFiles.DirectoryOf(settings.PresetPath));
            var result = await installed.CompareAsync(preset, new InstalledRequest { Windows = windows, Users = settings.Users }, settings.Layout, inputs, cancellationToken).ConfigureAwait(false);
            if (settings.Output is { } output)
            {
                var html = WinPath.GetExtension(output).ToUpperInvariant() is ".HTML" or ".HTM";
                var path = OutputFiles.WriteText(output, html ? result.ToHtml() : result.ToJson());
                errors.Console.WriteMarkupLine($"Résultat : {path}");
            }

            if (settings.Json)
            {
                console.WriteRawLine(result.ToJson());
            }
            else
            {
                Write(result);
            }

            return result.IsCompliant ? ExitCodes.Success : ExitCodes.ChecksFailed;
        }, cancellationToken);
    }

    private void Write(InstalledComparison result)
    {
        console.WriteMarkupLine($"[bold {(result.IsCompliant ? "green" : "yellow")}]{result.Computer.Name} : {result.Verdict}[/]");
        foreach (var section in result.Sections())
        {
            console.WriteMarkupLine($"[bold]{section.Key}[/]");
            foreach (var difference in section)
            {
                console.WriteMarkupLine($"  {difference.Name} : {difference.State}");
            }
        }

        foreach (var note in result.Notes)
        {
            console.WriteNote(note);
        }
    }
}

/// <summary>Applique un preset à un Windows installé.</summary>
internal sealed class HostApplyCommand(IAnsiConsole console, ErrorConsole errors, HostPlans plans, PlanPreparer preparer) : AsyncCommand<HostApplyCommand.Settings>
{
    internal sealed class Settings : HostChangeSettings
    {
        [CommandArgument(0, "<preset>")]
        [Description("Fichier preset (*.ntlike.json).")]
        public string PresetPath { get; set; } = string.Empty;

        [CommandOption("--users")]
        [Description("Écrit aussi les réglages personnels dans les comptes existants.")]
        public bool Users { get; set; }

        [CommandOption("--restore-point")]
        [Description("Crée d'abord un point de restauration (Windows client).")]
        public bool RestorePoint { get; set; }

        [CommandOption("--no-online-updates")]
        [Description("Ignore updates.online : aucune mise à jour n'est cherchée ni téléchargée.")]
        public bool NoOnlineUpdates { get; set; }
    }

    public override Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        InstalledPresetSettings.LoadWindows(settings.PresetPath);
        return plans.WithTargetAsync(settings, "La modification d'un Windows installé", async windows =>
        {
            var online = settings.WhatIf ? OnlineUpdateMode.Search : OnlineUpdateMode.Download;
            var options = new PlanPreparationOptions(settings.WhatIf ? SecretMode.Placeholder : SecretMode.Resolve, InspectSource: false, RequireInspection: false)
            {
                Installed = new InstalledRequest { Windows = windows, Users = settings.Users, RestorePoint = settings.RestorePoint },
                OnlineUpdates = settings.NoOnlineUpdates ? null : online,
                DriverPacks = online,
            };
            var prepared = await preparer.PrepareAsync(InstalledPresetSettings.For(settings.PresetPath, settings.Workspace), options, errors.ForPrompts(console), console.WriteNote, cancellationToken).ConfigureAwait(false);
            foreach (var note in prepared.Notes)
            {
                console.WriteNote(note);
            }

            return await plans.RunAsync(prepared.Plan, settings, windows.Computer, "Correction", prepared.Masker, prepared.Secrets.Values, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);
    }
}

/// <summary>Écrit le script autonome d'un preset : il compare, corrige et refait les retraits sans NTLike.</summary>
internal sealed class HostScriptCommand(IAnsiConsole console, PlanPreparer preparer) : AsyncCommand<HostScriptCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<preset>")]
        [Description("Fichier preset (*.ntlike.json).")]
        public string PresetPath { get; set; } = string.Empty;

        [CommandOption("-o|--output <FICHIER>")]
        [Description("Script à créer. Obligatoire.")]
        public string? Output { get; set; }

        [CommandOption("--force")]
        [Description("Remplace un fichier existant.")]
        public bool Force { get; set; }

        public override ValidationResult Validate() =>
            string.IsNullOrWhiteSpace(Output) ? ValidationResult.Error("L'option --output est obligatoire (ex. -o poste.ps1).") : ValidationResult.Success();
    }

    public override Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var preset = InstalledPresetSettings.LoadWindows(settings.PresetPath);
        OutputFiles.EnsureCanWrite(settings.Output!, settings.Force);
        var inputs = preparer.CreateInputs(InstalledPresetSettings.For(settings.PresetPath, null).ToRequest(), PresetFiles.DirectoryOf(settings.PresetPath));
        var path = OutputFiles.WriteText(settings.Output!, InstalledScript.Generate(preset, inputs), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        console.WriteMarkupLine($"Script : {path}");
        return Task.FromResult(ExitCodes.Success);
    }
}

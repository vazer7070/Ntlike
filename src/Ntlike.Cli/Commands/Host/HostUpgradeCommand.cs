using System.ComponentModel;
using Ntlike.Cli.Planning;
using Ntlike.Core.Execution;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Host;

/// <summary>Met à niveau, ou répare, cet ordinateur sur place avec un support d'installation.</summary>
internal sealed class HostUpgradeCommand(IAnsiConsole console, ErrorConsole errors, HostPlans plans, InstalledHost installed, IToolLocator tools, PlanPreparer preparer) : AsyncCommand<HostUpgradeCommand.Settings>
{
    internal sealed class Settings : HostChangeSettings
    {
        [CommandArgument(0, "[support]")]
        [Description("Dossier, partage ou .iso d'installation. Par défaut : celui du preset.")]
        public string? Media { get; set; }

        [CommandOption("-p|--preset <FICHIER>")]
        [Description("Preset appliqué au nouveau Windows ; ses options deployment.upgrade servent.")]
        public string? PresetPath { get; set; }

        [CommandOption("--check")]
        [Description("Contrôle seulement ; code de sortie 10 si c'est impossible.")]
        public bool Check { get; set; }

        [CommandOption("--scan")]
        [Description("Comme --check, avec l'analyse de compatibilité de Setup.")]
        public bool Scan { get; set; }

        [CommandOption("--result")]
        [Description("Relit les journaux de la dernière mise à niveau.")]
        public bool Result { get; set; }

        [CommandOption("--script <FICHIER>")]
        [Description("Écrit le script de mise à niveau, pour un partage ou un autre outil.")]
        public string? Script { get; set; }

        [CommandOption("--force")]
        [Description("Refait la même version (réparation) ; remplace aussi le fichier de --script.")]
        public bool Force { get; set; }

        [CommandOption("--downloads <CHOIX>")]
        [Description("Enable, Disable, NoDrivers, NoLcu ou NoDriversNoLcu.")]
        public UpgradeDownloads? Downloads { get; set; }

        [CommandOption("--ignore-warnings")]
        [Description("Passe les avertissements de compatibilité de Setup.")]
        public bool IgnoreWarnings { get; set; }

        [CommandOption("--unsupported-hardware")]
        [Description("Accepte un ordinateur sans TPM 2.0, Secure Boot ou processeur pris en charge.")]
        public bool UnsupportedHardware { get; set; }

        [CommandOption("--users")]
        [Description("Le preset écrit aussi les réglages personnels dans les comptes existants.")]
        public bool Users { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON, avec --check, --scan ou --result.")]
        public bool Json { get; set; }

        public override ValidationResult Validate() =>
            Target is not null ? ValidationResult.Error("Une mise à niveau se fait sur l'ordinateur démarré : retirez --target.")
            : !Result && string.IsNullOrWhiteSpace(Media) && string.IsNullOrWhiteSpace(PresetPath) ? ValidationResult.Error("Donnez le support, ou un preset avec --preset.")
            : Json && !(Check || Scan || Result) ? ValidationResult.Error("--json demande --check, --scan ou --result.")
            : ValidationResult.Success();
    }

    public override Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var preset = CreatePreset(settings);
        if (settings.Script is { } script)
        {
            var inputs = settings.PresetPath is { } source ? preparer.CreateInputs(InstalledPresetSettings.For(source, settings.Workspace).ToRequest(), PresetFiles.DirectoryOf(source)) : null;
            var files = InstalledUpgrade.Export(preset, script, inputs);
            foreach (var file in files)
            {
                OutputFiles.EnsureCanWrite(file.Path, settings.Force);
            }

            foreach (var (file, content) in files)
            {
                console.WriteMarkupLine($"Script : {OutputFiles.WriteText(file, content, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true))}");
            }

            return Task.FromResult(ExitCodes.Success);
        }

        return plans.WithTargetAsync(settings, "La mise à niveau d'un Windows installé", async windows =>
        {
            if (settings.Result)
            {
                return WriteResult(settings, await installed.ReadUpgradeAsync(settings.Layout, cancellationToken).ConfigureAwait(false));
            }

            var options = preset.Deployment.Upgrade;
            if (string.IsNullOrWhiteSpace(options.Media))
            {
                throw new CliException(ExitCodes.InvalidArguments, "Ce preset n'a pas de support de mise à niveau.", "Donnez-le en argument, ou dans deployment.upgrade.media.");
            }

            var check = await installed.CheckUpgradeAsync(options, settings.Scan, settings.Layout, cancellationToken).ConfigureAwait(false);
            if (settings.Check || settings.Scan)
            {
                return WriteCheck(settings, windows, check);
            }

            console.WriteMarkupLine($"{windows.Computer} : {check.From} vers {check.Edition} {check.Version}");
            var plan = InstalledUpgrade.Plan(windows, preset, new BuildRequest { WorkspaceRoot = settings.Layout.Root }, tools, force: settings.Force, check: check);
            return await plans.RunAsync(plan, settings, windows.Computer, "Mise à niveau", new SecretMasker([]), [], cancellationToken).ConfigureAwait(false);
        }, cancellationToken);
    }

    /// <summary>Le preset demandé, ou un preset vide ; la ligne de commande passe avant ses options.</summary>
    private static Preset CreatePreset(Settings settings)
    {
        var preset = settings.PresetPath is { } path ? InstalledPresetSettings.LoadWindows(path) : new Preset { Name = "Mise à niveau" };
        var options = preset.Deployment.Upgrade;
        if (settings.PresetPath is null)
        {
            options.ApplyPreset = false;
        }

        if (!string.IsNullOrWhiteSpace(settings.Media))
        {
            options.Media = settings.Script is null ? HostPaths.ToAbsolute(settings.Media) : settings.Media;
        }

        options.Downloads = settings.Downloads ?? options.Downloads;
        options.IgnoreWarnings |= settings.IgnoreWarnings;
        options.AllowUnsupportedHardware |= settings.UnsupportedHardware;
        options.ApplyToUsers |= settings.Users;
        return preset;
    }

    private int WriteCheck(Settings settings, InstalledWindows windows, UpgradeCheck check)
    {
        if (settings.Json)
        {
            console.WriteJson(check);
        }
        else
        {
            console.WriteMarkupLine($"{windows.Computer} : {check.From} vers {check.Edition} {check.Version} ({string.Join(", ", check.Languages)})");
            foreach (var finding in check.Findings)
            {
                var color = finding.Severity switch { IssueSeverity.Error => "red", IssueSeverity.Warning => "yellow", _ => "grey" };
                console.WriteMarkupLine($"[{color}]{finding.Text}[/]");
                foreach (var line in finding.Detail.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    console.WriteMarkupLine($"  {line}");
                }
            }

            if (!check.IsBlocked)
            {
                console.WriteMarkupLine($"[green]Mise à niveau possible[/]");
            }
        }

        return check.IsBlocked ? ExitCodes.ChecksFailed : ExitCodes.Success;
    }

    private int WriteResult(Settings settings, UpgradeResult result)
    {
        if (settings.Json)
        {
            console.WriteJson(result);
        }
        else
        {
            console.WriteMarkupLine($"{result.Text}");
            foreach (var line in new[] { result.Advice }.Concat(result.Details).Where(l => l.Length > 0))
            {
                console.WriteMarkupLine($"  {line}");
            }

            if (result.Logs.Length > 0)
            {
                errors.Console.WriteMarkupLine($"Journaux : {result.Logs}");
            }
        }

        return result.State == UpgradeState.Failed ? ExitCodes.ChecksFailed : ExitCodes.Success;
    }
}

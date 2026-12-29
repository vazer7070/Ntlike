using System.ComponentModel;
using Ntlike.Cli.Planning;
using Ntlike.Core.Components;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Image;

/// <summary>Contrôle des fonctions protégées d'un preset dans un Windows monté ; employée aussi par le script exporté.</summary>
internal sealed class ImageVerifyCommand(IAnsiConsole console, ErrorConsole errors, IFileSystem files, IImageInventory inventory, IDismService dism, IHostEnvironment host)
    : AsyncCommand<ImageVerifyCommand.Settings>
{
    internal sealed class Settings : PresetSourceSettings
    {
        [CommandOption("--mounted <DOSSIER>")]
        [Description("Dossier de montage ou racine d'un Windows.")]
        public string Mounted { get; set; } = string.Empty;

        [CommandOption("--before")]
        [Description("Garde l'état de l'image avant ses modifications ; la commande suivante compare.")]
        public bool Before { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON.")]
        public bool Json { get; set; }

        protected override bool SourceRequired => false;

        public override ValidationResult Validate() =>
            base.Validate() is { Successful: false } invalid ? invalid
            : string.IsNullOrWhiteSpace(Mounted) ? ValidationResult.Error("Indiquez le dossier de l'image : --mounted.")
            : Editions.Length > 1 || Indexes.Length < Editions.Length ? ValidationResult.Error("Indiquez une seule édition, par son numéro : --index.")
            : ValidationResult.Success();
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var root = HostPaths.ToAbsolute(settings.Mounted);
        if (!Directory.Exists(Path.Combine(root, "Windows")))
        {
            throw new CliException(ExitCodes.InvalidArguments, $"Pas de Windows dans ce dossier : {root}", "Une image Windows se lit une fois montée : ntlike image mount.");
        }

        var preset = PresetFiles.Load(HostPaths.ToAbsolute(settings.PresetPath)).Preset;
        var functions = ProtectionCatalog.Default.Resolve(preset.Components.Protect);
        if (functions.Count == 0)
        {
            throw new CliException(ExitCodes.ValidationFailed, "Le preset ne protège aucune fonction (components.protect).");
        }

        if (settings.Workspace is null && !host.IsWindows)
        {
            throw new CliException(ExitCodes.InvalidArguments, "Indiquez l'espace de travail : --workspace.");
        }

        var layout = new WorkspaceLayout(HostPaths.Workspace(settings.Workspace, preset, host.IsWindows));
        var removals = EffectiveRemovals.Of(preset);
        var action = new VerifyProtectionsAction(functions.Select(f => f.Id).ToList(), root, layout, settings.Indexes.FirstOrDefault(1))
        {
            ReadsSource = settings.Before,
            Kept = removals.Kept,
            Requested = RequestedRemovals.Of(removals.Preset),
        };
        var report = await action.VerifyAsync(files, inventory, host.IsWindows ? dism : null, cancellationToken).ConfigureAwait(false);
        if (report is null)
        {
            return ExitCodes.Success;
        }

        if (settings.Json)
        {
            console.WriteJson(report);
        }
        else
        {
            foreach (var (line, isWarning) in VerifyProtectionsAction.Describe(report))
            {
                if (isWarning)
                {
                    errors.Console.WriteWarning(line);
                }
                else
                {
                    console.WriteLine(line);
                }
            }
        }

        // Ce qui n'a pas pu être lu n'est pas contrôlé ; ce que DISM lit ne l'est jamais sous Linux.
        RemovalList[] expected = host.IsWindows ? [] : [RemovalList.Appx, RemovalList.Capabilities, RemovalList.Features];
        return report.Succeeded && !report.Unread.Except(expected).Any() ? ExitCodes.Success : ExitCodes.ChecksFailed;
    }
}

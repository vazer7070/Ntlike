using System.ComponentModel;
using Ntlike.Core.Imaging;
using Ntlike.Core.Installed;
using Ntlike.Core.Presets;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Host;

/// <summary>Écrit un preset d'après un Windows installé et son image d'origine.</summary>
internal sealed class HostDraftCommand(IAnsiConsole console, HostPlans plans, InstalledDraft draft) : AsyncCommand<HostDraftCommand.Settings>
{
    internal sealed class Settings : HostSettings
    {
        [CommandArgument(0, "<image>")]
        [Description("Image d'origine : install.wim, ou dossier du support.")]
        public string Image { get; set; } = string.Empty;

        [CommandOption("-i|--index <INDEX>")]
        [Description("Édition de l'image. Par défaut : celle de Windows.")]
        public int? Index { get; set; }

        [CommandOption("-o|--output <FICHIER>")]
        [Description("Preset à créer. Obligatoire.")]
        public string? Output { get; set; }

        [CommandOption("--force")]
        [Description("Remplace un fichier existant.")]
        public bool Force { get; set; }

        public override ValidationResult Validate() =>
            string.IsNullOrWhiteSpace(Output) ? ValidationResult.Error("L'option --output est obligatoire (ex. -o poste.ntlike.json).")
            : Index is < 1 ? ValidationResult.Error("L'index commence à 1.") : ValidationResult.Success();
    }

    public override Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        OutputFiles.EnsureCanWrite(settings.Output!, settings.Force);
        return plans.WithTargetAsync(settings, "La lecture d'un Windows installé", async windows =>
        {
            try
            {
                var (file, index) = await draft.FindOriginalAsync(windows, HostPaths.ToAbsolute(settings.Image), cancellationToken).ConfigureAwait(false);
                var result = await draft.ReadAsync(windows, file, settings.Index ?? index, settings.Layout, cancellationToken: cancellationToken).ConfigureAwait(false);
                var path = OutputFiles.WriteText(settings.Output!, PresetSerializer.Save(result.Preset));
                foreach (var note in result.Notes)
                {
                    console.WriteNote(note);
                }

                if (result.IsEmpty)
                {
                    console.WriteNote($"{windows.Computer} est resté comme son image : le preset est vide.");
                }

                console.WriteMarkupLine($"Preset : {path}");
                return ExitCodes.Success;
            }
            catch (DismException ex)
            {
                throw new CliException(ExitCodes.ExecutionFailed, ex.Message, ex.Explanation, ex);
            }
        }, cancellationToken);
    }
}

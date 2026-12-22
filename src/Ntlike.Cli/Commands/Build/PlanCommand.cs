using System.ComponentModel;
using System.Text;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Serialization;
using Ntlike.Core.Validation;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Build;

/// <summary>Options communes aux commandes qui préparent un plan sans l'exécuter.</summary>
internal class PlanPreparationSettings : BuildSettings
{
    [CommandOption("--no-source-info")]
    [Description("Ne lit pas les éditions de la source avec DISM (plus rapide ; contrôles d'édition et d'architecture non effectués). Sans effet hors Windows, où elles ne sont jamais lues.")]
    public bool NoSourceInfo { get; set; }
}

/// <summary>Construit le plan d'un preset et l'affiche, sans rien exécuter.</summary>
internal sealed class PlanCommand(IAnsiConsole console, ErrorConsole errors, PlanPreparer preparer) : AsyncCommand<PlanCommand.Settings>
{
    internal sealed class Settings : PlanPreparationSettings
    {
        [CommandOption("-c|--commands")]
        [Description("Détaille chaque action : lignes de commande, scripts, opérations de registre (secrets masqués).")]
        public bool Commands { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON (plan, problèmes, étapes et actions).")]
        public bool Json { get; set; }

        [CommandOption("-o|--output <FICHIER>")]
        [Description("Écrit le plan dans ce fichier (UTF-8) au lieu de l'afficher.")]
        public string? Output { get; set; }

        [CommandOption("--resolve-secrets")]
        [Description("Lit réellement les secrets du preset (variables d'environnement, DPAPI, saisie) au lieu de valeurs fictives, pour vérifier qu'ils sont disponibles. Leurs valeurs ne sont jamais affichées.")]
        public bool ResolveSecrets { get; set; }

        [CommandOption("--strict")]
        [Description("Les avertissements donnent aussi le code de sortie 3.")]
        public bool Strict { get; set; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var options = new PlanPreparationOptions(settings.ResolveSecrets ? SecretMode.Resolve : SecretMode.Placeholder, !settings.NoSourceInfo, RequireInspection: false)
        {
            OnlineUpdates = settings.OnlineUpdates(OnlineUpdateMode.Search),
        };
        var prepared = await preparer.PrepareAsync(settings, options, errors.ForPrompts(console), errors.Console.WriteNote, cancellationToken).ConfigureAwait(false);
        foreach (var note in prepared.Notes)
        {
            errors.Console.WriteNote(note);
        }

        var text = settings.Json
            ? NtlikeJson.Serialize(PlanReport.ToJson(prepared, settings.Commands)) + Environment.NewLine
            : PlanTextRenderer.Render(prepared.Plan, settings.Commands, prepared.Masker);
        if (settings.Output is null)
        {
            console.WriteRaw(text);
        }
        else
        {
            var path = OutputFiles.WriteText(settings.Output, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: !settings.Json));
            errors.Console.WriteMarkupLine($"[green]Plan enregistré :[/] {path}");
        }

        var counts = IssueCounts.Of(prepared.Issues);
        if (prepared.HasErrors)
        {
            errors.Console.WriteMarkupLine($"[red]Le plan ne peut pas être exécuté en l'état :[/] {counts.Describe()}.");
        }
        else if (settings.Strict && prepared.Issues.Any(i => i.Severity == IssueSeverity.Warning))
        {
            errors.Console.WriteMarkupLine($"[yellow]Mode strict :[/] {counts.Describe()}.");
        }

        return IssueReport.ExitCode(prepared.Issues, settings.Strict);
    }
}

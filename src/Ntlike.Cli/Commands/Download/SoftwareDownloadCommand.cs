using System.ComponentModel;
using System.Globalization;
using Ntlike.Cli.Planning;
using Ntlike.Core.Downloads;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup.Embedding;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Download;

/// <summary>Récupère les logiciels qu'un preset intègre à l'image (<see cref="SoftwareItem.Embed"/>), sans construire l'image.</summary>
internal sealed class SoftwareDownloadCommand(IAnsiConsole console, ErrorConsole errors, PlanPreparer preparer, PlanRunner runner, IHostEnvironment host)
    : PresetOperationCommand<SoftwareDownloadCommand.Settings>(console, errors, preparer, runner)
{
    internal sealed class Settings : PresetOperationSettings
    {
        [CommandOption("--item <NUMÉRO>")]
        [Description("Position du logiciel dans le preset, à partir de 1. Par défaut : tous.")]
        public int? Item { get; set; }

        [CommandOption("-d|--directory <DOSSIER>")]
        [Description("Dossier des fichiers ; sans --item, un sous-dossier par logiciel. Par défaut : Software de l'espace de travail.")]
        public string? Directory { get; set; }

        [CommandOption("--architecture <ARCHITECTURE>")]
        [Description("Architecture de l'image : x64, arm64 ou x86. Par défaut : celle de la source, sinon x64.")]
        public string? Architecture { get; set; }

        public override ValidationResult Validate() =>
            Item is < 1 ? ValidationResult.Error("--item commence à 1.")
            : Architecture is not null && ImageArchitectures.Parse(Architecture) is null ? ValidationResult.Error($"Architecture inconnue : « {Architecture} ». Valeurs : x64, arm64, x86.")
            : base.Validate();
    }

    protected override bool NeedsSecrets => false;

    protected override string NothingToDo => "Aucun logiciel à récupérer : l'option embed n'est pas activée.";

    protected override bool Concerns(ValidationIssue issue, Settings settings) =>
        issue.Path is { } path && (settings.Item is { } item
            ? path.StartsWith(string.Create(CultureInfo.InvariantCulture, $"postSetup.software[{item - 1}]"), StringComparison.Ordinal)
            : path.StartsWith("postSetup.software[", StringComparison.Ordinal));

    protected override string Question(IReadOnlyList<PlanStep> steps) =>
        "Récupérer " + string.Join(", ", steps.Select(s => $"« {Download(s).Name} » ({Download(s).Origin})")) + " ?";

    protected override List<PlanStep> CreateSteps(PlanContext context, Settings settings)
    {
        // Un contenu sans version ni empreinte est récupéré à nouveau le lendemain, pas pour chaque édition d'un script exporté.
        var stamp = host.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        return SoftwareDownloads.Find(context)
            .Where(d => settings.Item is null || d.Index == settings.Item - 1)
            .Select(d => Step(
                string.Create(CultureInfo.InvariantCulture, $"software-{d.Index + 1}"),
                new DownloadSoftwareAction(
                    d with
                    {
                        Directory = Folder(d, settings),
                        Architecture = ImageArchitectures.Parse(settings.Architecture) ?? d.Architecture,
                    },
                    stamp)))
            .ToList();
    }

    protected override Task<List<PlanStep>> CompleteAsync(List<PlanStep> steps, Settings settings, CancellationToken cancellationToken)
    {
        if (steps.Exists(s => Download(s).PackageId is not null))
        {
            host.RequireWindows("La récupération d'un paquet winget");
        }

        return Task.FromResult(steps.ConvertAll(s => Step(s.Id, Action(s) with { Download = Download(s) with { Directory = Local(Download(s).Directory) } })));
    }

    private static string Folder(SoftwareDownload download, Settings settings) => settings.Directory is not { } folder
        ? download.Directory
        : settings.Item is not null
            ? HostPaths.ToAbsolute(folder)
            : Path.Combine(HostPaths.ToAbsolute(folder), WinPath.GetFileName(download.Directory));

    private string Local(string directory) => host.ToLocalPath(directory)
        ?? throw new CliException(ExitCodes.InvalidArguments, $"Dossier inaccessible ici : {directory}", "Indiquez --directory.");

    private static DownloadSoftwareAction Action(PlanStep step) => (DownloadSoftwareAction)step.Actions[0];

    private static SoftwareDownload Download(PlanStep step) => Action(step).Download;
}

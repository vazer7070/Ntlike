using System.ComponentModel;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.AnswerFiles;

/// <summary>Formats de réponses, par leur nom sur la ligne de commande.</summary>
internal static class AnswerFormats
{
    private static readonly Dictionary<string, LinuxInstaller> Installers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["autoinstall"] = LinuxInstaller.Subiquity,
        ["desktop"] = LinuxInstaller.DesktopProvision,
        ["preseed"] = LinuxInstaller.DebianInstaller,
        ["ubiquity"] = LinuxInstaller.Ubiquity,
        ["kickstart"] = LinuxInstaller.Anaconda,
        ["autoyast"] = LinuxInstaller.Yast,
        ["agama"] = LinuxInstaller.Agama,
        ["archinstall"] = LinuxInstaller.Archinstall,
    };

    /// <summary>Formats autres qu'autoinstall, pour l'aide.</summary>
    public const string Others = "desktop, preseed, ubiquity, kickstart, autoyast, agama ou archinstall";

    /// <summary>Noms que NTLike sait écrire.</summary>
    public static IEnumerable<string> Names => Installers.Where(i => LinuxAnswerWriter.For(i.Value) is { IsAvailable: true }).Select(i => i.Key);

    public static LinuxInstaller? Parse(string name) =>
        Installers.TryGetValue(name.Trim(), out var installer) && LinuxAnswerWriter.For(installer) is { IsAvailable: true } ? installer : null;

    public static ValidationResult Check(string? name) => name is null || Parse(name) is not null
        ? ValidationResult.Success()
        : ValidationResult.Error($"Format inconnu : « {name} ». Valeurs : {string.Join(", ", Names)}.");
}

/// <summary>Écrit les réponses d'installation d'un preset Linux, sans construire d'image.</summary>
internal sealed class AnswerGenerateCommand(IAnsiConsole console, ErrorConsole errors, PlanPreparer preparer) : AsyncCommand<AnswerGenerateCommand.Settings>
{
    internal sealed class Settings : PresetSourceSettings
    {
        [CommandArgument(1, "[image]")]
        [Description("Image Linux, comme --source.")]
        public string? Image { get; set; }

        [CommandOption("-o|--output <CHEMIN>")]
        [Description("Fichier ou dossier. Par défaut : sortie standard.")]
        public string? Output { get; set; }

        [CommandOption("--format <FORMAT>")]
        [Description("Sans image : autoinstall (par défaut), " + AnswerFormats.Others + ".")]
        public string? Format { get; set; }

        [CommandOption("--profile <NOM>")]
        [Description("Autre installation du preset (linux.install.profiles), par son nom.")]
        public string? Profile { get; set; }

        [CommandOption("--no-secrets")]
        [Description("Remplace les secrets par des valeurs fictives.")]
        public bool NoSecrets { get; set; }

        [CommandOption("--strict")]
        [Description("Un avertissement donne aussi le code de sortie 3.")]
        public bool Strict { get; set; }

        protected override bool SourceRequired => false;

        public override ValidationResult Validate()
        {
            Source ??= Image;
            return AnswerFormats.Check(Format) is { Successful: false } error ? error
                : Output is not null && string.IsNullOrWhiteSpace(Output) ? ValidationResult.Error("Le chemin de --output ne peut pas être vide.")
                : base.Validate();
        }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        // Sans --output, la sortie standard ne contient que le fichier : le reste va sur la sortie d'erreur.
        var messages = settings.Output is null ? errors.Console : console;
        var options = new PlanPreparationOptions(settings.NoSecrets ? SecretMode.Placeholder : SecretMode.Resolve, InspectSource: false, RequireInspection: false);
        var prepared = await preparer.PrepareContextAsync(settings, options, errors.ForPrompts(console), errors.Console.WriteNote, cancellationToken).ConfigureAwait(false);
        var preset = prepared.Preset;
        if (preset.System != PresetSystem.Linux)
        {
            throw new CliException(ExitCodes.InvalidArguments, "Ce preset est pour Windows.", "Utilisez « ntlike unattend generate ».");
        }

        if (settings.Source is not null && prepared.Request.LinuxImage is null)
        {
            throw new CliException(ExitCodes.InvalidArguments, $"Image Linux non reconnue : {settings.Source}");
        }

        var image = prepared.Request.LinuxImage ?? LinuxAnswerFiles.Sample(settings.Format is { } format ? AnswerFormats.Parse(format)!.Value : LinuxInstaller.Subiquity);
        preset.Linux.Install.Enabled = true;
        var plan = prepared.CreatePlanContext();
        var files = LinuxAnswerFiles.Generate(plan, image);
        if (files.Count == 0)
        {
            throw new CliException(ExitCodes.InvalidArguments, image.Installer == LinuxInstaller.None
                ? "Cette image n'a pas d'installeur."
                : $"L'installeur de cette image n'accepte pas de réponses : {image.Installer}.");
        }

        if (settings.Profile is { } name)
        {
            files = files.Where(f => string.Equals(f.Title, name.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (files.Count == 0)
            {
                throw new CliException(ExitCodes.InvalidArguments, $"Installation absente du preset : « {name} ».", "Installations : " + string.Join(", ", LinuxAnswerFiles.Generate(plan, image).Select(f => f.Title)) + ".");
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var isFolder = settings.Output is { } output && (Directory.Exists(HostPaths.ToAbsolute(output)) || Path.EndsInDirectorySeparator(output.Trim()));
        if (!isFolder)
        {
            files = [files[0]];
        }

        var contents = files.Select(f => (File: f, Text: f.Text ?? ReadOwn(f.Source!))).ToList();
        var issues = prepared.Loaded.Issues
            .Concat(PresetValidator.Validate(preset, new PresetValidationContext { LinuxImage = image }).Where(i => i.Path?.StartsWith("linux.install", StringComparison.Ordinal) == true))
            .Concat(plan.Issues)
            .Concat(contents.SelectMany(c => c.File.Writer.Validate(c.Text, image).Select(p => new ValidationIssue(p.IsError ? IssueSeverity.Error : IssueSeverity.Warning, "NTL-LINS-002", AnswerValidateCommand.Describe(p, c.File.Name)))))
            .Distinct().ToList();
        IssueReport.Write(messages, issues, prepared.CreateMasker());
        var exitCode = IssueReport.ExitCode(issues, settings.Strict);
        if (exitCode != ExitCodes.Success)
        {
            errors.Console.WriteError($"fichier de réponses non produit : {IssueCounts.Of(issues).Describe()}.");
            return exitCode;
        }

        if (settings.Output is null)
        {
            console.WriteRaw(contents[0].Text);
        }
        else
        {
            foreach (var (file, text) in contents)
            {
                var target = HostPaths.ToAbsolute(settings.Output);
                var path = OutputFiles.WriteText(isFolder ? Path.Combine(target, file.Name) : target, text, sensitive: true);
                messages.WriteMarkupLine($"[green]Fichier de réponses écrit :[/] {path}");
            }
        }

        if (settings.NoSecrets)
        {
            messages.WriteWarning("secrets fictifs : fichier inutilisable tel quel.");
        }

        return ExitCodes.Success;
    }

    private static string ReadOwn(string path) => AnswerValidateCommand.Read(HostPaths.ToLocal(path) ?? path);
}

/// <summary>Contrôle d'un fichier de réponses, en JSON.</summary>
internal sealed record AnswerCheckJson(string Format, bool Valid, IReadOnlyList<AnswerProblemJson> Problems);

/// <summary>Écart d'un fichier de réponses, en JSON.</summary>
internal sealed record AnswerProblemJson(bool Error, int? Line, string Message);

/// <summary>Contrôle un fichier de réponses Linux.</summary>
internal sealed class AnswerValidateCommand(IAnsiConsole console, ErrorConsole errors, IHostEnvironment host) : Command<AnswerValidateCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<fichier>")]
        [Description("Fichier de réponses.")]
        public string File { get; set; } = string.Empty;

        [CommandArgument(1, "[image]")]
        [Description("Image Linux visée : ses variantes et son installeur sont contrôlés.")]
        public string? Image { get; set; }

        [CommandOption("--format <FORMAT>")]
        [Description("autoinstall, " + AnswerFormats.Others + ". Par défaut : reconnu au contenu.")]
        public string? Format { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON.")]
        public bool Json { get; set; }

        public override ValidationResult Validate() =>
            string.IsNullOrWhiteSpace(File) ? ValidationResult.Error("Indiquez le fichier de réponses.") : AnswerFormats.Check(Format);
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var text = Read(HostPaths.ToAbsolute(settings.File));
        LinuxImageInfo? image = null;
        if (settings.Image is { } source)
        {
            image = LinuxImages.Read(host, HostPaths.ToAbsolute(source), cancellationToken)
                ?? throw new CliException(ExitCodes.InvalidArguments, $"Image Linux non reconnue : {source}");
        }

        var writer = (settings.Format is { } format ? LinuxAnswerWriter.For(AnswerFormats.Parse(format)!.Value) : null)
            ?? (image is null ? LinuxAnswerWriter.All.FirstOrDefault(w => w.IsAvailable && w.Recognizes(text)) : LinuxAnswerWriter.For(image.Installer) is { IsAvailable: true } known ? known : null)
            ?? throw new CliException(ExitCodes.InvalidArguments, "Format de réponses non reconnu.", "Indiquez --format.");
        var problems = writer.Validate(text, image);
        var isValid = !problems.Any(p => p.IsError);
        if (settings.Json)
        {
            console.WriteJson(new AnswerCheckJson(writer.Name, isValid, problems.Select(p => new AnswerProblemJson(p.IsError, p.Line > 0 ? p.Line : null, p.Message)).ToList()));
            return isValid ? ExitCodes.Success : ExitCodes.ValidationFailed;
        }

        foreach (var problem in problems)
        {
            var line = Describe(problem, Path.GetFileName(settings.File));
            if (problem.IsError)
            {
                errors.Console.WriteError(line);
            }
            else
            {
                errors.Console.WriteWarning(line);
            }
        }

        if (!isValid)
        {
            return ExitCodes.ValidationFailed;
        }

        console.WriteMarkupLine($"[green]Fichier {writer.Name} correct.[/]");
        return ExitCodes.Success;
    }

    internal static string Describe(LinuxAnswerProblem problem, string file) => problem.Line > 0 ? $"{file}, ligne {problem.Line} : {problem.Message}" : $"{file} : {problem.Message}";

    /// <exception cref="CliException">Fichier illisible.</exception>
    internal static string Read(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CliException(ExitCodes.InvalidArguments, $"Fichier de réponses illisible : {path}", ex.Message);
        }
    }
}

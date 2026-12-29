using System.ComponentModel;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Core.Execution;
using Ntlike.Core.Import;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Presets;

/// <summary>Élément d'un fichier qui n'a pas été repris, en JSON.</summary>
internal sealed record NotImportedJson(string Path, string? Value, string Reason);

/// <summary>Fichier lu, en JSON.</summary>
internal sealed record PresetImportSourceJson(string Source, PresetImportKind Kind, IReadOnlyList<string> Parts, IReadOnlyList<NotImportedJson> NotImported, IReadOnlyList<IssueJson> Issues);

/// <summary>Résultat d'un import, en JSON.</summary>
internal sealed record PresetImportJson(string? Output, IReadOnlyList<PresetImportSourceJson> Sources, IReadOnlyList<PresetDifferenceJson> Changes, IReadOnlyList<PresetConflictJson> Conflicts);

/// <summary>Reprend les réglages d'autres fichiers, de cet ordinateur ou d'une image montée.</summary>
internal sealed class PresetImportCommand(
    IAnsiConsole console, ErrorConsole errors, IHostEnvironment host, PresetWriter writer, IEnumerable<ISecretProtector> protectors,
    IImageInventory inventory, IProcessRunner runner, ComputerRegistryRead registry) : AsyncCommand<PresetImportCommand.Settings>
{
    internal sealed class Settings : PresetPartsSettings
    {
        [CommandArgument(0, "[fichiers]")]
        [Description("Fichiers ou dossiers de mises à jour, reconnus à leur contenu.")]
        public string[] Files { get; set; } = [];

        [CommandOption("--this-computer")]
        [Description("Lit les réglages de cet ordinateur.")]
        public bool ThisComputer { get; set; }

        [CommandOption("--wifi-keys")]
        [Description("Avec --this-computer : reprend aussi les clés Wi-Fi.")]
        public bool WifiKeys { get; set; }

        [CommandOption("--mounted <DOSSIER>")]
        [Description("Lit les réglages d'une image montée.")]
        public string? Mounted { get; set; }

        [CommandOption("--into <PRESET>")]
        [Description("Preset à compléter. Par défaut : un nouveau preset.")]
        public string? Into { get; set; }

        [CommandOption("-o|--output <FICHIER>")]
        [Description("Preset à écrire. Par défaut : celui de --into ; sans aucun des deux, l'import est seulement montré.")]
        public string? Output { get; set; }

        [CommandOption("--what-if")]
        [Description("Montre l'import sans rien écrire.")]
        public bool WhatIf { get; set; }

        [CommandOption("--replace")]
        [Description("Remplace les parties au lieu de les compléter.")]
        public bool Replace { get; set; }

        [CommandOption("--prefer-import")]
        [Description("En cas de conflit, garde la valeur importée.")]
        public bool PreferImport { get; set; }

        [CommandOption("--not-imported <FICHIER>")]
        [Description("Écrit la liste de ce qui n'est pas repris.")]
        public string? NotImported { get; set; }

        [CommandOption("--plain-secrets")]
        [Description("Laisse les mots de passe en clair, pour lire le preset sur un autre ordinateur.")]
        public bool PlainSecrets { get; set; }

        [CommandOption("--force")]
        [Description("Remplace le fichier indiqué par -o s'il existe déjà.")]
        public bool Force { get; set; }

        public override ValidationResult Validate() =>
            Files.Length == 0 && !ThisComputer && string.IsNullOrWhiteSpace(Mounted) ? ValidationResult.Error("Indiquez un fichier, --this-computer ou --mounted.")
            : WifiKeys && !ThisComputer ? ValidationResult.Error("--wifi-keys n'a de sens qu'avec --this-computer.")
            : ValidationResult.Success();
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var parts = settings.ResolveParts();
        var output = string.IsNullOrWhiteSpace(settings.Output) ? settings.Into?.Trim() : PresetNewCommand.WithExtension(settings.Output.Trim());
        output = settings.WhatIf || string.IsNullOrEmpty(output) ? null : output;
        if (output is not null && !string.IsNullOrWhiteSpace(settings.Output))
        {
            OutputFiles.EnsureCanWrite(output, settings.Force);
        }

        var loading = new List<ValidationIssue>();
        var preset = string.IsNullOrWhiteSpace(settings.Into)
            ? new Preset { Name = output is null ? "Import" : PresetNewCommand.NameFromFile(output), CreatedAt = host.Now }
            : PresetFiles.Load(settings.Into, loading);
        IssueReport.Write(errors.Console, loading, SecretMasker.Default);
        var sources = await ReadAsync(settings, cancellationToken).ConfigureAwait(false);
        var before = preset;
        if ((settings.Output ?? settings.Into) is { } target && !string.IsNullOrWhiteSpace(target))
        {
            // Les fichiers désignés à partir d'un autre dossier restent les mêmes.
            var folder = PresetFiles.DirectoryOf(target.Trim());
            sources = sources.ConvertAll(s => s.Into(folder));
            preset = string.IsNullOrWhiteSpace(settings.Into) ? preset : PresetFolder.Keep(preset, PresetFiles.DirectoryOf(settings.Into), folder);
        }
        var conflicts = new List<PresetConflict>();
        var issues = new Dictionary<PresetImport, IReadOnlyList<ValidationIssue>>();
        foreach (var source in sources)
        {
            var merged = PresetMerger.Merge(preset, source.Preset, new PresetMergeOptions
            {
                Parts = parts,
                Mode = part => settings.Replace ? PresetMergeMode.Replace : source.DefaultMode(part),
                TakeOther = _ => settings.PreferImport,
                Given = source.Given,
            });
            preset = merged.Preset;
            conflicts.AddRange(merged.Conflicts);
            issues[source] = [.. merged.Issues, .. source.Issues];
        }

        var changes = PresetComparison.Compare(before, preset);
        if (output is not null)
        {
            preset.ModifiedAt = host.Now;
            output = writer.Save(output, preset);
        }

        if (!string.IsNullOrWhiteSpace(settings.NotImported))
        {
            OutputFiles.WriteText(settings.NotImported, string.Concat(sources.SelectMany(s => s.NotImported).Select(i => i + Environment.NewLine)));
        }

        if (settings.Json)
        {
            console.WriteJson(new PresetImportJson(
                output,
                sources.Select(s => new PresetImportSourceJson(
                    s.Source, s.Kind, s.Parts.Select(p => p.Id).ToList(), s.NotImported.Select(i => new NotImportedJson(i.Path, i.Value, i.Reason)).ToList(), IssueReport.ToJson(issues[s], SecretMasker.Default))).ToList(),
                PresetDifferenceJson.From(changes),
                PresetConflictJson.From(conflicts)));
            return ExitCodes.Success;
        }

        foreach (var source in sources)
        {
            console.WriteMarkupLine($"{PresetImport.Label(source.Kind)} : [bold]{source.Source}[/]");
        }

        PresetExchangeReport.Write(console, changes);
        PresetExchangeReport.Write(errors.Console, conflicts);
        foreach (var source in sources)
        {
            if (source.NotImported.Count > 0)
            {
                errors.Console.WriteMarkupLine($"[bold yellow]Non repris ({source.NotImported.Count})[/]");
                foreach (var item in source.NotImported)
                {
                    errors.Console.WriteRawLine($"  {item}");
                }
            }

            IssueReport.Write(errors.Console, issues[source], SecretMasker.Default);
        }

        console.WriteMarkupLine(output is null ? $"Rien n'est écrit sans --into ni -o." : (FormattableString)$"Preset enregistré : [bold]{output}[/]");
        return ExitCodes.Success;
    }

    private async Task<List<PresetImport>> ReadAsync(Settings settings, CancellationToken cancellationToken)
    {
        var protector = settings.PlainSecrets ? null : protectors.FirstOrDefault(p => p.IsAvailable);
        Func<string, SecretValue> secret = protector is null ? SecretValue.FromPlain : text => SecretValue.FromProtected(protector.Id, protector.Protect(text));
        var sources = new List<PresetImport>();
        if (!string.IsNullOrWhiteSpace(settings.Mounted))
        {
            var folder = HostPaths.ToAbsolute(settings.Mounted);
            sources.Add(await ComputerReader.ReadAsync(ComputerReader.FromImage(inventory, folder), PresetImportKind.MountedImage, folder, cancellationToken: cancellationToken).ConfigureAwait(false));
        }

        if (settings.ThisComputer)
        {
            host.RequireWindows("La lecture de cet ordinateur");
            var (profiles, missing) = await WifiProfileReader.ReadAsync(runner, settings.WifiKeys, secret, cancellationToken).ConfigureAwait(false);
            sources.Add((await ComputerReader.ReadAsync(registry, PresetImportKind.ThisComputer, Environment.MachineName, profiles, cancellationToken).ConfigureAwait(false)).With(missing));
        }

        foreach (var file in settings.Files)
        {
            var path = HostPaths.ToAbsolute(file);
            try
            {
                sources.Add(PresetImporter.Read(path, new PresetImportOptions { Secret = secret }));
            }
            catch (FileNotFoundException ex)
            {
                throw new CliException(ExitCodes.InvalidArguments, ex.Message, inner: ex);
            }
            catch (Exception ex) when (ex is ImportException or IOException or UnauthorizedAccessException)
            {
                throw new CliException(ExitCodes.ValidationFailed, ex.Message, inner: ex);
            }
        }

        return sources;
    }
}

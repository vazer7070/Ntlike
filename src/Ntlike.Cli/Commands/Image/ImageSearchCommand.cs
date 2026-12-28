using System.ComponentModel;
using System.Globalization;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Image;

/// <summary>Paquets trouvés (<c>image search --json</c>).</summary>
/// <param name="Date">Lecture des dépôts.</param>
/// <param name="Count">Paquets que les dépôts proposent.</param>
/// <param name="MediaOnly">Seuls les paquets du support d'installation sont connus.</param>
/// <param name="Packages">Paquets trouvés.</param>
internal sealed record PackageSearchJson(DateTimeOffset Date, int Count, bool MediaOnly, IReadOnlyList<PackageJson> Packages);

/// <summary>Paquet des dépôts.</summary>
internal sealed record PackageJson(string Name, string Version, string? Section, long? SizeBytes, string? Summary);

/// <summary>Cherche un paquet dans les dépôts d'une image Linux.</summary>
internal sealed class ImageSearchCommand(
    IAnsiConsole console, ErrorConsole errors, IHostEnvironment host, LinuxPackageIndexReader reader, LinuxHostTrust trust, IEnumerable<ISecretProtector> protectors)
    : AsyncCommand<ImageSearchCommand.Settings>
{
    internal sealed class Settings : CommandSettings, ILinuxHostOptions
    {
        [CommandArgument(0, "<image>")]
        [Description("Image Linux.")]
        public string Image { get; set; } = string.Empty;

        [CommandArgument(1, "<texte>")]
        [Description("Mots du nom ou du résumé.")]
        public string[] Text { get; set; } = [];

        [CommandOption("-p|--preset <FICHIER>")]
        [Description("Preset dont les dépôts sont ajoutés à ceux de l'image.")]
        public string? Preset { get; set; }

        [CommandOption("--refresh")]
        [Description("Lit de nouveau les dépôts.")]
        public bool Refresh { get; set; }

        [CommandOption("--linux-host <HOTE>")]
        [Description(LinuxHostTexts.Host)]
        public string? LinuxHost { get; set; }

        [CommandOption("--linux-key <FICHIER>")]
        [Description(LinuxHostTexts.Key)]
        public string? LinuxKey { get; set; }

        [CommandOption("--linux-host-key <EMPREINTE>")]
        [Description(LinuxHostTexts.HostKey)]
        public string? LinuxHostKey { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON.")]
        public bool Json { get; set; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var source = HostPaths.ToAbsolute(settings.Image);
        var image = LinuxImages.Read(host, source, cancellationToken) ?? throw new CliException(ExitCodes.InvalidArguments, $"Ce n'est pas une image Linux : {source}");
        var preset = settings.Preset is { } file ? PresetFiles.Load(HostPaths.ToAbsolute(file)).Preset : new Preset { System = PresetSystem.Linux };
        var index = settings.Refresh ? null : reader.Store.Find(image, preset);
        if (index is null)
        {
            var prompts = errors.ForPrompts(console);
            await trust.EnsureAsync(prompts, cancellationToken).ConfigureAwait(false);
            errors.Console.WriteNote("Lecture des dépôts…");
            var request = new LinuxPackageIndexRequest(preset, source, image, new BuildRequest
            {
                WorkspaceRoot = HostPaths.Workspace(null, preset, host.IsWindows),
                PresetDirectory = settings.Preset is { } path ? PresetFiles.DirectoryOf(path) : null,
            });
            var secrets = SecretSession.Create(SecretMode.Resolve, prompts, protectors, host, cancellationToken);
            index = await reader.ReadAsync(request, secrets.Resolver, warn: errors.Console.WriteWarning, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        Write(index, index.Search(string.Join(' ', settings.Text)), settings.Json);
        return ExitCodes.Success;
    }

    private void Write(LinuxPackageIndex index, IReadOnlyList<LinuxAvailablePackage> found, bool json)
    {
        if (json)
        {
            console.WriteJson(new PackageSearchJson(index.Date, index.Packages.Count, index.IsPartial, [.. found.Select(p => new PackageJson(
                p.Name, p.Version, Given(p.Section), p.Size > 0 ? p.Size : null, Given(p.Summary)))]));
            return;
        }

        errors.Console.WriteNote(string.Create(CultureInfo.GetCultureInfo("fr-FR"), $"{index.Packages.Count:N0} paquets{(index.IsPartial ? " du support" : string.Empty)}, lus le {index.Date.LocalDateTime:g}"));
        if (found.Count == 0)
        {
            console.WriteNote("Aucun paquet.");
            return;
        }

        var table = ConsoleOutput.CreateTable("Nom", "Version", "Section", "Taille", "Résumé");
        foreach (var package in found)
        {
            table.AddTextRow(package.Name, package.Version, package.Section, package.Size > 0 ? SizeText.Format(package.Size) : null, package.Summary);
        }

        console.WriteFull(table);
    }

    private static string? Given(string text) => text.Length > 0 ? text : null;
}

using System.ComponentModel;
using Ntlike.Core.Downloads;
using Ntlike.Core.Utilities;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Download;

/// <summary>Image téléchargée, telle que l'écrit <c>--json</c>.</summary>
internal sealed record DownloadResultJson(string Path, LibraryState State, long Size, string? Sha256, bool Verified);

/// <summary>Options communes à <c>download get</c> et <c>download url</c>.</summary>
internal abstract class DownloadFileSettings : CommandSettings
{
    [CommandOption("-o|--output <CHEMIN>")]
    [Description("Dossier, ou fichier à créer. Par défaut : dossier Images de l'espace de travail (C:\\NTLike).")]
    public string? Output { get; set; }

    [CommandOption("--no-prepare")]
    [Description("Garde le fichier .esd, sans préparer le support d'installation.")]
    public bool NoPrepare { get; set; }

    [CommandOption("--force")]
    [Description("Télécharge à nouveau une image déjà présente.")]
    public bool Force { get; set; }

    [CommandOption("-y|--yes")]
    [Description("Sans confirmation.")]
    public bool Yes { get; set; }

    [CommandOption("--json")]
    [Description("Sortie JSON.")]
    public bool Json { get; set; }
}

/// <summary>Téléchargement repris, vérifié et préparé ; la dernière ligne est le chemin à donner à <c>--source</c>.</summary>
internal abstract class DownloadFileCommand<TSettings>(IAnsiConsole console, ErrorConsole errors, DownloadService downloads, IHostEnvironment host) : AsyncCommand<TSettings>
    where TSettings : DownloadFileSettings
{
    private static readonly string[] FileExtensions = [".iso", ".esd", ".wim", ".swm"];

    protected DownloadService Downloads => downloads;

    protected ErrorConsole Errors => errors;

    /// <summary>Télécharge l'entrée que <paramref name="add"/> crée dans la bibliothèque.</summary>
    protected async Task<int> DownloadAsync(TSettings settings, Func<ImageLibrary, LibraryEntry> add, CancellationToken cancellationToken)
    {
        var (folder, fileName) = Destination(settings);
        var library = new ImageLibrary(folder);
        var entry = Register(library, fileName, add);
        var item = library.Describe(entry);
        if (settings.Force && item.State != LibraryState.Incomplete)
        {
            if (!settings.Yes)
            {
                var prompts = errors.ForPrompts(console);
                Confirmation.EnsurePossible(prompts, settings.Yes, "Ajoutez --yes.");
                if (!await Confirmation.AskAsync(prompts, $"Remplacer {item.Path} ?", cancellationToken).ConfigureAwait(false))
                {
                    return ExitCodes.Cancelled;
                }
            }

            library.Delete(item);
            library.Save(entry = entry with { IsVerified = false });
        }

        var prepare = !settings.NoPrepare && fileName is null;
        item = await DownloadProgressView.RunAsync(
            settings.Json ? errors.Console : console,
            progress => downloads.RunAsync(library, entry, prepare, progress, cancellationToken)).ConfigureAwait(false);
        if (item.State == LibraryState.ToPrepare && prepare)
        {
            errors.Console.WriteWarning("support d'installation non préparé : relancez la commande sous Windows, en administrateur.");
        }

        entry = item.Entry ?? entry;
        if (fileName is not null)
        {
            // Fichier demandé par son nom : la description n'est utile qu'à la reprise.
            File.Delete(Path.Combine(folder, entry.Name + ImageLibrary.EntryExtension));
        }

        if (settings.Json)
        {
            console.WriteJson(new DownloadResultJson(item.Path, item.State, item.Size, entry.Sha256, entry.IsVerified));
            return ExitCodes.Success;
        }

        if (!entry.IsVerified && entry.Sha256 is { } computed)
        {
            console.WriteRawLine("SHA-256 (non publié) : " + computed);
        }

        console.WriteRawLine(item.Path);
        return ExitCodes.Success;
    }

    /// <summary>Dossier, et nom de fichier imposé par <c>--output</c>.</summary>
    private (string Folder, string? FileName) Destination(TSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.Output))
        {
            var images = WinPath.Combine(@"C:\NTLike", "Images");
            return (host.ToLocalPath(images) ?? Environment.CurrentDirectory, null);
        }

        var path = HostPaths.ToAbsolute(settings.Output);
        return !Directory.Exists(path) && FileExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)
            ? (Path.GetDirectoryName(path)!, Path.GetFileName(path))
            : (path, null);
    }

    private static LibraryEntry Register(ImageLibrary library, string? fileName, Func<ImageLibrary, LibraryEntry> add)
    {
        if (fileName is null)
        {
            return add(library);
        }

        // La bibliothèque choisit le nom de ses fichiers : l'entrée est créée à part, puis enregistrée sous le nom demandé.
        var name = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        using var scratch = new ScratchFolder();
        var wanted = add(new ImageLibrary(scratch.Path));
        if (wanted.Extension != extension)
        {
            throw new CliException(ExitCodes.InvalidArguments, $"Cette image est un fichier {wanted.Extension}.", $"--output {Path.ChangeExtension(fileName, wanted.Extension)}, ou un dossier.");
        }

        if (library.Find(name) is { } known && known.Address == wanted.Address)
        {
            return known;
        }

        var entry = wanted with { Name = name, NeedsPreparation = false };
        library.Save(entry);
        return entry;
    }

    private sealed class ScratchFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("ntlike-").FullName;

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Dossier temporaire du système.
            }
        }
    }
}

/// <summary>Télécharge une image proposée par Microsoft.</summary>
internal sealed class DownloadGetCommand(IAnsiConsole console, ErrorConsole errors, DownloadService downloads, IHostEnvironment host)
    : DownloadFileCommand<DownloadGetCommand.Settings>(console, errors, downloads, host)
{
    internal sealed class Settings : DownloadFileSettings
    {
        [CommandArgument(0, "<id>")]
        [Description("Identifiant affiché par « ntlike download list ».")]
        public string Id { get; set; } = string.Empty;

        [CommandOption("--language <LANGUE>")]
        [Description("Langue (fr-FR).")]
        public string? Language { get; set; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var image = await Downloads.FindAsync(settings.Id, settings.Language, Errors.Console.WriteWarning, cancellationToken).ConfigureAwait(false);
        if (image is { Address: null, IsEncrypted: false })
        {
            throw new CliException(
                ExitCodes.Error,
                $"Adresse du fichier non publiée ; page : {image.PageAddress ?? Downloads.PageOf(image.Family)}",
                "Avec l'adresse du fichier : ntlike download url <adresse>");
        }

        return await DownloadAsync(settings, library => library.Add(image), cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Télécharge une image à partir d'une adresse ou d'un partage.</summary>
internal sealed class DownloadUrlCommand(IAnsiConsole console, ErrorConsole errors, DownloadService downloads, IHostEnvironment host)
    : DownloadFileCommand<DownloadUrlCommand.Settings>(console, errors, downloads, host)
{
    internal sealed class Settings : DownloadFileSettings
    {
        [CommandArgument(0, "<adresse>")]
        [Description("Adresse https, http ou chemin réseau d'un fichier .iso, .esd ou .wim.")]
        public string Address { get; set; } = string.Empty;

        [CommandOption("--sha256 <EMPREINTE>")]
        [Description("Empreinte SHA-256 attendue.")]
        public string? Sha256 { get; set; }

        [CommandOption("--allow-http")]
        [Description("Accepte une adresse http sans empreinte.")]
        public bool AllowHttp { get; set; }
    }

    public override Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken) =>
        DownloadAsync(settings, library => library.Add(settings.Address, settings.Sha256, settings.AllowHttp), cancellationToken);
}

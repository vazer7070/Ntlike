using System.ComponentModel;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Linux;
using Ntlike.Core.Execution;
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
    [Description("Dossier ou fichier. Par défaut : C:\\NTLike\\Images ; hors Windows, dossier courant.")]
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
    private static readonly string[] FileExtensions = [".iso", ".esd", ".wim", ".swm", ".vhdx", ".vhd"];

    protected DownloadService Downloads => downloads;

    protected ErrorConsole Errors => errors;

    /// <summary>Télécharge l'entrée que <paramref name="add"/> crée dans la bibliothèque.</summary>
    protected async Task<int> DownloadAsync(TSettings settings, Func<ImageLibrary, LibraryEntry> add, CancellationToken cancellationToken)
    {
        var (folder, fileName) = Destination(settings);
        if (fileName is not null)
        {
            return await DownloadFileAsync(settings, folder, fileName, add, cancellationToken).ConfigureAwait(false);
        }

        var library = new ImageLibrary(folder);
        await PrepareLibraryAsync(library, settings, cancellationToken).ConfigureAwait(false);
        var entry = add(library);
        var item = library.Describe(entry);
        var replace = settings.Force && item.State != LibraryState.Incomplete;
        if (replace && !await ConfirmAsync(settings, item.Path, cancellationToken).ConfigureAwait(false))
        {
            return ExitCodes.Cancelled;
        }

        item = await RunAsync(settings, library, entry, new ImageDownloaderOptions { Prepare = !settings.NoPrepare, Replace = replace }, cancellationToken).ConfigureAwait(false);
        if (item.State == LibraryState.ToPrepare && !settings.NoPrepare)
        {
            errors.Console.WriteWarning("support d'installation non préparé : relancez la commande sous Windows, en administrateur.");
        }

        return Write(settings, item, item.Entry ?? entry);
    }

    /// <summary>Avant l'ajout à la bibliothèque : lien renouvelé d'un téléchargement inachevé.</summary>
    protected virtual Task PrepareLibraryAsync(ImageLibrary library, TSettings settings, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Télécharge sous le nom demandé. Un fichier déjà présent n'est rendu que s'il est bien l'image demandée.</summary>
    private async Task<int> DownloadFileAsync(TSettings settings, string folder, string fileName, Func<ImageLibrary, LibraryEntry> add, CancellationToken cancellationToken)
    {
        // La bibliothèque choisit le nom de ses fichiers : l'entrée est créée à part, sa description aussi. La reprise n'en a pas besoin.
        using var scratch = new ScratchFolder();
        var wanted = add(new ImageLibrary(scratch.Path));
        var extension = ExtensionOf(fileName);
        var baseName = fileName[..^extension.Length];
        var known = wanted is { Image: null, Linux: null } ? ImageLibrary.ExtensionIn(wanted.Address) : wanted.Extension;
        if (known is not null && !known.Equals(extension, StringComparison.OrdinalIgnoreCase))
        {
            throw new CliException(ExitCodes.InvalidArguments, $"Cette image est un fichier {known}.", $"--output {baseName}{known}, ou un dossier.");
        }

        var library = new ImageLibrary(folder, descriptions: scratch.Path);
        var entry = wanted with { Name = baseName, Extension = extension, NeedsPreparation = false };
        var path = library.FilePath(entry);
        var images = new ImageLibrary(folder);
        var listed = images.Find(entry.Name) is { } found && images.FilePath(found).Equals(path, StringComparison.OrdinalIgnoreCase) ? found : null;
        var isPresent = File.Exists(path);
        if (isPresent && !settings.Force)
        {
            var same = listed is not null && IsReceived(listed, wanted, path)
                ? listed
                : await DownloadProgressView.RunAsync(settings.Json ? errors.Console : console, progress => ImageDownloader.CheckAsync(path, entry, progress, cancellationToken)).ConfigureAwait(false);
            return same is not null
                ? Write(settings, library.Describe(same with { NeedsPreparation = false }), same)
                : throw new CliException(
                    ExitCodes.InvalidArguments,
                    wanted.Expected is null ? $"Fichier déjà présent, sans empreinte pour le contrôler : {path}" : $"Le fichier présent n'est pas l'image demandée : {path}",
                    "Pour le remplacer : --force");
        }

        if (isPresent && !await ConfirmAsync(settings, path, cancellationToken).ConfigureAwait(false))
        {
            return ExitCodes.Cancelled;
        }

        var item = await RunAsync(settings, library, entry, new ImageDownloaderOptions { Prepare = false, Replace = isPresent, KeepExtension = true }, cancellationToken).ConfigureAwait(false);
        entry = item.Entry ?? entry;
        if (listed is not null)
        {
            // Le fichier est aussi une image de la bibliothèque : sa description suit.
            images.Save(entry with { Extension = listed.Extension });
        }

        if (WindowsImageFile.ExtensionOf(path, extension) is var actual && !actual.Equals(extension, StringComparison.OrdinalIgnoreCase))
        {
            errors.Console.WriteWarning($"le contenu est celui d'un fichier {actual}.");
        }

        return Write(settings, item, entry);
    }

    /// <summary>NTLike a lui-même reçu ce fichier, de cette adresse et avec cette empreinte.</summary>
    private static bool IsReceived(LibraryEntry listed, LibraryEntry wanted, string path) =>
        listed.Address == wanted.Address && listed.ReceivedSize == new FileInfo(path).Length
        && (wanted.Expected is not { } hash || (listed.IsVerified && hash == listed.Expected));

    private Task<LibraryItem> RunAsync(TSettings settings, ImageLibrary library, LibraryEntry entry, ImageDownloaderOptions options, CancellationToken cancellationToken) =>
        DownloadProgressView.RunAsync(settings.Json ? errors.Console : console, progress => downloads.RunAsync(library, entry, options, progress, cancellationToken));

    private async Task<bool> ConfirmAsync(TSettings settings, string path, CancellationToken cancellationToken)
    {
        if (settings.Yes)
        {
            return true;
        }

        var prompts = errors.ForPrompts(console);
        Confirmation.EnsurePossible(prompts, settings.Yes, "Ajoutez --yes.");
        return await Confirmation.AskAsync(prompts, $"Remplacer {path} ?", cancellationToken).ConfigureAwait(false);
    }

    private int Write(TSettings settings, LibraryItem item, LibraryEntry entry)
    {
        // Seule l'empreinte calculée est celle du fichier.
        if (settings.Json)
        {
            console.WriteJson(new DownloadResultJson(item.Path, item.State, item.Size, entry.ReceivedSha256, entry.IsVerified));
            return ExitCodes.Success;
        }

        if (!entry.IsVerified && entry.ReceivedSha256 is { } computed)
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
            const string workspace = @"C:\NTLike";
            var images = WinPath.Combine(workspace, "Images");
            WorkspaceFolders.Prepare(images, workspace);
            return (host.ToLocalPath(images) ?? Environment.CurrentDirectory, null);
        }

        var path = HostPaths.ToAbsolute(settings.Output);
        return !Directory.Exists(path) && ExtensionOf(Path.GetFileName(path)).Length > 0
            ? (Path.GetDirectoryName(path)!, Path.GetFileName(path))
            : (path, null);
    }

    /// <summary>Extension d'une image (<c>.iso</c>, <c>.img.xz</c>) ; vide pour un autre nom.</summary>
    private static string ExtensionOf(string fileName)
    {
        var last = Path.GetExtension(fileName);
        return FileExtensions.Contains(last, StringComparer.OrdinalIgnoreCase) ? last
            : LinuxFileNames.IsImage(fileName) ? fileName[^LinuxFileNames.ExtensionOf(fileName).Length..]
            : string.Empty;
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

/// <summary>Télécharge une image proposée par son éditeur.</summary>
internal sealed class DownloadGetCommand(IAnsiConsole console, ErrorConsole errors, DownloadService downloads, IHostEnvironment host)
    : DownloadFileCommand<DownloadGetCommand.Settings>(console, errors, downloads, host)
{
    internal sealed class Settings : DownloadFileSettings
    {
        [CommandArgument(0, "<id>")]
        [Description("Identifiant affiché par « ntlike download list », ou une partie (windows11-consumer, ubuntu/24.04/serveur).")]
        public string Id { get; set; } = string.Empty;

        [CommandOption("--language <LANGUE>")]
        [Description("Langue (fr-FR).")]
        public string? Language { get; set; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        if (Downloads.FindLinux(settings.Id) is { } system)
        {
            if (settings.Language is not null)
            {
                throw new CliException(ExitCodes.InvalidArguments, "--language ne vaut que pour Windows.");
            }

            var file = await Downloads.FindLinuxFileAsync(system, settings.Id, cancellationToken).ConfigureAwait(false);
            return await DownloadAsync(settings, library => library.Add(file), cancellationToken).ConfigureAwait(false);
        }

        var image = await Downloads.FindAsync(settings.Id, settings.Language, Errors.Console.WriteWarning, cancellationToken).ConfigureAwait(false);
        if (image is { Address: null, IsEncrypted: false })
        {
            throw new CliException(
                ExitCodes.Error,
                $"Adresse du fichier non publiée ; page : {Downloads.PageOf(image)}",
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
        [Description("Adresse https, http ou chemin réseau de l'image.")]
        public string Address { get; set; } = string.Empty;

        [CommandOption("--sha256 <EMPREINTE>")]
        [Description("Empreinte attendue ; SHA-512, SHA-1 et MD5 aussi, d'après leur longueur.")]
        public string? Sha256 { get; set; }

        [CommandOption("--allow-http")]
        [Description("Accepte une adresse http sans empreinte.")]
        public bool AllowHttp { get; set; }
    }

    public override Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken) =>
        ChecksumAdvice.RunAsync(() => DownloadAsync(settings, library => library.Add(settings.Address, settings.Sha256, settings.AllowHttp), cancellationToken));

    protected override Task PrepareLibraryAsync(ImageLibrary library, Settings settings, CancellationToken cancellationToken) =>
        Downloads.RenewAsync(library, settings.Address, settings.Sha256, settings.AllowHttp, cancellationToken);
}

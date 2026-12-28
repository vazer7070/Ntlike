using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using Ntlike.Cli.Commands.AnswerFiles;
using Ntlike.Cli.Commands.Image;
using Ntlike.Cli.Planning;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Updates;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Online;

/// <summary>Mise à jour du catalogue en JSON.</summary>
internal sealed record UpdateJson
{
    /// <summary>Type, comme <c>updates.online.kinds</c>.</summary>
    public string? Kind { get; init; }

    public UpdateAdviceState? State { get; init; }

    public bool? NeedsVerification { get; init; }

    public string? Id { get; init; }

    public int? Kb { get; init; }

    public string? Title { get; init; }

    public string? Classification { get; init; }

    public string? Version { get; init; }

    public DateOnly? Date { get; init; }

    public long? Size { get; init; }

    /// <summary>Raison d'un échec.</summary>
    public string? Error { get; init; }

    /// <summary>Fichiers téléchargés.</summary>
    public IReadOnlyList<string>? Files { get; init; }

    public static UpdateJson Of(CatalogUpdate update)
    {
        var title = UpdateTitle.Parse(update.Title, update.Products);
        return new UpdateJson
        {
            Kind = Name(title.Kind), Id = update.Id, Kb = title.Kb, Title = update.Title, Classification = update.Classification,
            Version = update.Version, Date = update.Date, Size = update.Size,
        };
    }

    public static UpdateJson Of(UpdateAdvice advice) =>
        (advice.Update is { } update ? Of(update) : new UpdateJson()) with
        {
            Kind = Name(advice.Kind),
            State = advice.State,
            NeedsVerification = advice.NeedsVerification ? true : null,
            Error = advice.Error?.Message,
        };

    private static string? Name(UpdateKind? kind) => kind is { } known ? JsonNamingPolicy.CamelCase.ConvertName(known.ToString()) : null;
}

/// <summary>Mises à jour d'une source en JSON.</summary>
internal sealed record UpdateListJson(string Source, string Windows, IReadOnlyList<UpdateJson> Updates)
{
    /// <summary>Support de l'édition, s'il est terminé ou limité.</summary>
    public string? Support { get; init; }

    /// <summary>Mises à jour lues dans l'image montée.</summary>
    public IReadOnlyList<ImageUpdates>? Installed { get; init; }
}

/// <summary>Résultats d'une recherche en JSON.</summary>
internal sealed record UpdateSearchJson(string Query, int Page, bool HasMore, string Address, IReadOnlyList<UpdateJson> Updates);

/// <summary>Mises à jour téléchargées en JSON.</summary>
internal sealed record UpdateGetJson(string Folder, IReadOnlyList<UpdateJson> Updates);

/// <summary>Lecture d'une source et recherche de ses mises à jour, communes à <c>list</c> et <c>get</c>.</summary>
internal static class UpdateSource
{
    /// <param name="reader">Monte l'édition en lecture seule pour lire ses mises à jour ; null = juge d'après sa version.</param>
    public static async Task<(UpdateTarget Target, SourceUpdates? Installed)> ReadAsync(
        string source, int? index, IHostEnvironment host, SourceInspector inspector, IAnsiConsole notes, ImageUpdateReader? reader, TimeProvider? time, CancellationToken cancellationToken)
    {
        SourceUpdates? installed = null;
        LinuxImages.Refuse(host, source, "Linux se met à jour pendant la construction : linux.packages.upgrade.", cancellationToken);
        host.RequireElevatedWindows("La lecture d'une source", "Sur un autre système, cherchez par texte ou par numéro KB : « ntlike updates search ».");
        async Task ReadInstalledAsync(SourceInspection opened)
        {
            if (!Path.GetExtension(opened.ImageFile).Equals(".wim", StringComparison.OrdinalIgnoreCase))
            {
                throw new CliException(ExitCodes.InvalidArguments, $"--mount demande un fichier .wim : {opened.ImageFile}", "Convertissez-le d'abord : « ntlike image convert ».");
            }

            var edition = index is { } wanted ? ImageArguments.Select(opened.Images, [wanted], opened.ImageFile)[0] : opened.Images[0];
            var folder = Path.Combine(Path.GetTempPath(), "NTLike-" + Guid.NewGuid().ToString("N")[..8]);
            installed = await reader!.ReadAsync(opened.ImageFile, edition.Index, folder, notes.WriteNote, cancellationToken).ConfigureAwait(false);
        }

        var inspection = await inspector.InspectAsync(
            source, index is { } one ? [one] : [], notes.WriteNote, cancellationToken, reader is null ? null : ReadInstalledAsync).ConfigureAwait(false);
        var image = index is null ? inspection.Images.FirstOrDefault() : ImageArguments.Select(inspection.Images, [index.Value], inspection.ImageFile)[0];
        var target = image is null
            ? throw new CliException(ExitCodes.InvalidArguments, "La source ne contient aucune édition.")
            : UpdateTarget.From(image) ?? throw new CliException(
                ExitCodes.InvalidArguments,
                $"Windows build {image.Build?.ToString(CultureInfo.InvariantCulture) ?? "?"} inconnu.",
                "Cherchez par texte ou par numéro KB : « ntlike updates search ».");
        if (Support(target, time) is { } support)
        {
            notes.WriteWarning(support);
            notes.WriteNote(target.Support!.Advice);
        }

        return (installed is null ? target : target.With(installed), installed);
    }

    /// <summary>Fin du support de l'édition, si elle est passée.</summary>
    public static string? Support(UpdateTarget target, TimeProvider? time) =>
        target.Support?.Describe(target.Release.Name, DateOnly.FromDateTime((time ?? TimeProvider.System).GetUtcNow().UtcDateTime));

    public static Task<IReadOnlyList<UpdateAdvice>> AdviseAsync(IUpdateCatalog catalog, UpdateTarget target, bool previews, bool refresh, CancellationToken cancellationToken) =>
        new UpdateAdvisor(catalog).AdviseAsync(target, null, previews, refresh ? CatalogRead.Refresh : CatalogRead.Normal, null, cancellationToken);

    public static string StateLabel(UpdateAdviceState state) => state switch
    {
        UpdateAdviceState.Missing => "à ajouter",
        UpdateAdviceState.Included => "déjà dans l'image",
        UpdateAdviceState.NotFound => "aucune",
        _ => "recherche impossible",
    };

    public static string? Date(DateOnly? date) => date?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    public static string? Size(long? size) => size is { } bytes ? DownloadText.Size(bytes) : null;
}

/// <summary>Affiche les mises à jour à ajouter à une source.</summary>
internal sealed class UpdateListCommand(
    IAnsiConsole console, ErrorConsole errors, IHostEnvironment host, SourceInspector inspector, IUpdateCatalog catalog, ImageUpdateReader reader, TimeProvider? time = null)
    : AsyncCommand<UpdateListCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<source>")]
        [Description("ISO, dossier de support Windows, ou fichier .wim, .esd ou .swm.")]
        public string Source { get; set; } = string.Empty;

        [CommandOption("-i|--index <INDEX>")]
        [Description("Édition à examiner. Par défaut : la première.")]
        public int? Index { get; set; }

        [CommandOption("--previews")]
        [Description("Accepte les préversions.")]
        public bool Previews { get; set; }

        [CommandOption("--mount")]
        [Description("Monte l'édition, WinRE et boot.wim en lecture seule pour lire les mises à jour déjà installées. Demande un .wim.")]
        public bool Mount { get; set; }

        [CommandOption("--refresh")]
        [Description("Interroge le catalogue même si une réponse récente est gardée.")]
        public bool Refresh { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON (version de Windows, mises à jour).")]
        public bool Json { get; set; }

        public override ValidationResult Validate() => ImageArguments.ValidateIndexes(Index is { } index ? [index] : []);
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var source = HostPaths.ToAbsolute(settings.Source);
        var (target, installed) = await UpdateSource.ReadAsync(source, settings.Index, host, inspector, errors.Console, settings.Mount ? reader : null, time, cancellationToken).ConfigureAwait(false);
        var advices = await UpdateSource.AdviseAsync(catalog, target, settings.Previews, settings.Refresh, cancellationToken).ConfigureAwait(false);
        if (settings.Json)
        {
            console.WriteJson(new UpdateListJson(source, target.Name, advices.Select(UpdateJson.Of).ToList())
            {
                Support = UpdateSource.Support(target, time),
                Installed = installed?.All.ToList(),
            });
        }
        else
        {
            console.WriteRawLine(target.Name + (target.Revision is { } revision ? string.Create(CultureInfo.InvariantCulture, $" ({target.Release.Build}.{revision})") : string.Empty));
            var table = ConsoleOutput.CreateTable("Mise à jour", "KB", "Date", "Taille", "État");
            foreach (var advice in advices)
            {
                table.AddTextRow(
                    advice.Title?.Short ?? UpdateClassifier.KindLabel(advice.Kind),
                    advice.Title?.Kb is { } kb ? $"KB{kb}" : null,
                    UpdateSource.Date(advice.Update?.Date),
                    UpdateSource.Size(advice.Update?.Size),
                    advice.NeedsVerification ? "présence à vérifier" : UpdateSource.StateLabel(advice.State));
            }

            console.WriteFull(table);
            if (installed is not null)
            {
                var present = ConsoleOutput.CreateTable("Image", "Déjà installé", "Version", "État");
                foreach (var image in installed.All)
                {
                    foreach (var update in image.Updates.Where(u => u.State != 0))
                    {
                        present.AddTextRow(image.Image, update.Display, update.Version, update.StateText);
                    }
                }

                console.WriteFull(present);
                foreach (var image in installed.All.Where(i => i.Error is not null))
                {
                    errors.Console.WriteWarning($"{image.Image} : {image.Error}");
                }
            }
        }

        foreach (var failure in advices.Where(a => a.Error is not null).DistinctBy(a => a.Error!.Message))
        {
            errors.Console.WriteError(failure.Error!.Message);
            errors.Console.WriteNote(failure.Error.Address);
        }

        return advices.Any(a => a.State == UpdateAdviceState.Failed) ? ExitCodes.RemoteServiceFailed : ExitCodes.Success;
    }
}

/// <summary>Cherche dans le catalogue.</summary>
internal sealed class UpdateSearchCommand(IAnsiConsole console, ErrorConsole errors, IUpdateCatalog catalog) : AsyncCommand<UpdateSearchCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<texte>")]
        [Description("Texte (entre guillemets s'il a plusieurs mots), numéro KB ou identifiant matériel (PCI\\VEN_…&DEV_…).")]
        public string Text { get; set; } = string.Empty;

        [CommandOption("--page <NUMERO>")]
        [Description("Page de résultats. Par défaut : 1.")]
        public int Page { get; set; } = 1;

        [CommandOption("--refresh")]
        [Description("Interroge le catalogue même si une réponse récente est gardée.")]
        public bool Refresh { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON (recherche, mises à jour).")]
        public bool Json { get; set; }

        public override ValidationResult Validate() =>
            string.IsNullOrWhiteSpace(Text) ? ValidationResult.Error("Indiquez le texte à chercher.")
            : Page < 1 ? ValidationResult.Error("Les pages commencent à 1.")
            : ValidationResult.Success();
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var page = await catalog.SearchAsync(settings.Text, settings.Page, settings.Refresh ? CatalogRead.Refresh : CatalogRead.Normal, cancellationToken).ConfigureAwait(false);
        if (settings.Json)
        {
            console.WriteJson(new UpdateSearchJson(page.Query, page.Page, page.HasMore, page.Address, page.Updates.Select(UpdateJson.Of).ToList()));
            return ExitCodes.Success;
        }

        if (page.Updates.Count == 0)
        {
            errors.Console.WriteWarning("aucun résultat dans le catalogue Microsoft.");
            errors.Console.WriteNote(page.Address);
            return ExitCodes.Success;
        }

        WriteUpdates(console, page.Updates);
        if (page.HasMore)
        {
            errors.Console.WriteNote($"Suite : --page {page.Page + 1}");
        }

        return ExitCodes.Success;
    }

    /// <summary>Titres complets et identifiants : ils servent à <c>updates get</c>.</summary>
    internal static void WriteUpdates(IAnsiConsole console, IEnumerable<CatalogUpdate> updates)
    {
        var table = ConsoleOutput.CreateTable("Titre", "Date", "Taille", "Identifiant");
        foreach (var update in updates)
        {
            table.AddTextRow(update.Title, UpdateSource.Date(update.Date), UpdateSource.Size(update.Size), update.Id);
        }

        console.WriteFull(table);
    }
}

/// <summary>Télécharge des mises à jour.</summary>
internal sealed class UpdateGetCommand(
    IAnsiConsole console, ErrorConsole errors, IHostEnvironment host, SourceInspector inspector, IUpdateCatalog catalog, FileDownloader downloader, ImageUpdateReader reader, TimeProvider? time = null)
    : AsyncCommand<UpdateGetCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<cible>")]
        [Description("Source Windows (toutes ses mises à jour), numéro KB, ou identifiant donné par « ntlike updates search ».")]
        public string Target { get; set; } = string.Empty;

        [CommandOption("-o|--output <DOSSIER>")]
        [Description("Dossier de destination ; un sous-dossier par mise à jour. Obligatoire.")]
        public string? Output { get; set; }

        [CommandOption("-i|--index <INDEX>")]
        [Description("Source : édition à examiner. Par défaut : la première.")]
        public int? Index { get; set; }

        [CommandOption("--architecture <ARCHITECTURE>")]
        [Description("Numéro KB : ne garde que amd64, arm64 ou x86.")]
        public string? Architecture { get; set; }

        [CommandOption("-a|--all")]
        [Description("Numéro KB : télécharge toutes les mises à jour qui le portent.")]
        public bool All { get; set; }

        [CommandOption("--mount")]
        [Description("Source : monte l'édition et WinRE en lecture seule, pour ne pas télécharger ce qu'ils ont déjà.")]
        public bool Mount { get; set; }

        [CommandOption("--previews")]
        [Description("Source : accepte les préversions.")]
        public bool Previews { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON (dossier, mises à jour, fichiers).")]
        public bool Json { get; set; }

        public override ValidationResult Validate() =>
            string.IsNullOrWhiteSpace(Target) ? ValidationResult.Error("Indiquez une source, un numéro KB ou un identifiant.")
            : string.IsNullOrWhiteSpace(Output) ? ValidationResult.Error("Indiquez le dossier de destination avec --output.")
            : Architecture is not null && UnattendGenerateCommand.ParseArchitecture(Architecture) is null
                ? ValidationResult.Error($"Architecture inconnue : « {Architecture} ». Valeurs : amd64, arm64, x86.")
            : ImageArguments.ValidateIndexes(Index is { } index ? [index] : []);
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var folder = HostPaths.ToAbsolute(settings.Output!);
        var architecture = settings.Architecture is null ? ImageArchitecture.Unknown : UnattendGenerateCommand.ParseArchitecture(settings.Architecture)!.Value;
        var text = settings.Target.Trim();
        List<(CatalogUpdate Update, UpdateKind Kind)> updates;
        UpdateStore store;
        if (Guid.TryParse(text, out var id))
        {
            store = new UpdateStore(folder);
            var found = (await catalog.SearchAsync(id.ToString("D"), cancellationToken: cancellationToken).ConfigureAwait(false)).Updates
                .FirstOrDefault(u => u.Id.Equals(id.ToString("D"), StringComparison.OrdinalIgnoreCase));
            updates = [WithKind(found ?? new CatalogUpdate { Id = id.ToString("D"), Title = id.ToString("D") })];
        }
        else if (KbNumber(text) is { } kb)
        {
            store = new UpdateStore(folder);
            updates = await FindAsync(kb, architecture, settings.All, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var (target, _) = await UpdateSource.ReadAsync(
                HostPaths.ToAbsolute(text), settings.Index, host, inspector, errors.Console, settings.Mount ? reader : null, time, cancellationToken).ConfigureAwait(false);
            architecture = target.Architecture;
            store = UpdateStore.For(folder, target);
            var advices = await UpdateSource.AdviseAsync(catalog, target, settings.Previews, refresh: false, cancellationToken).ConfigureAwait(false);
            if (advices.FirstOrDefault(a => a.Error is not null)?.Error is { } error)
            {
                throw error;
            }

            store.Remember(target, settings.Previews, advices);
            updates = advices.Where(a => a.State == UpdateAdviceState.Missing).Select(a => (a.Update!, a.Kind)).ToList();
            if (updates.Count == 0)
            {
                errors.Console.WriteNote($"Rien à ajouter à {target.Name}.");
            }
        }

        var results = new List<UpdateJson>();
        foreach (var (update, kind) in updates)
        {
            errors.Console.WriteNote($"Téléchargement : {update.Title}" + (update.Size is { } size ? $" ({DownloadText.Size(size)})" : string.Empty));
            var files = UpdateStore.Select(await catalog.GetFilesAsync(update.Id, cancellationToken: cancellationToken).ConfigureAwait(false), architecture);
            var stored = await store.DownloadAsync(downloader, update, kind, files, null, cancellationToken).ConfigureAwait(false);
            results.Add(UpdateJson.Of(update) with { Files = store.PathsOf(stored) });
        }

        if (settings.Json)
        {
            console.WriteJson(new UpdateGetJson(store.Folder, results));
        }
        else
        {
            foreach (var path in results.SelectMany(r => r.Files!))
            {
                console.WriteRawLine(path);
            }
        }

        return ExitCodes.Success;
    }

    private static (CatalogUpdate Update, UpdateKind Kind) WithKind(CatalogUpdate update) =>
        (update, UpdateTitle.Parse(update.Title, update.Products).Kind ?? UpdateKind.Other);

    private static int? KbNumber(string text)
    {
        var digits = text.StartsWith("KB", StringComparison.OrdinalIgnoreCase) ? text[2..].Trim() : text;
        return digits.Length is >= 6 and <= 8 && int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;
    }

    private async Task<List<(CatalogUpdate Update, UpdateKind Kind)>> FindAsync(int kb, ImageArchitecture architecture, bool all, CancellationToken cancellationToken)
    {
        var page = await catalog.SearchAsync($"KB{kb}", cancellationToken: cancellationToken).ConfigureAwait(false);
        var found = page.Updates.Where(u => architecture == ImageArchitecture.Unknown || UpdateTitle.Parse(u.Title).Architecture == architecture).ToList();
        if (found.Count == 0)
        {
            throw new CliException(ExitCodes.RemoteServiceFailed, $"KB{kb} : rien dans le catalogue Microsoft" + (page.Updates.Count > 0 ? " pour cette architecture." : "."), page.Address);
        }

        if (found.Count > 1 && !all)
        {
            UpdateSearchCommand.WriteUpdates(errors.Console, found);
            throw new CliException(
                ExitCodes.InvalidArguments, $"KB{kb} : {found.Count} mises à jour portent ce numéro.", "Indiquez l'identifiant de l'une d'elles, --architecture, ou --all pour toutes.");
        }

        return found.Select(WithKind).ToList();
    }
}

/// <summary>Place occupée par les mises à jour gardées, en JSON.</summary>
internal sealed record UpdateCacheJson(string Workspace, UpdateStorageSize Size, UpdateStorageSize? Freed);

/// <summary>Montre ou vide les mises à jour gardées.</summary>
internal sealed class UpdateCacheCommand(IAnsiConsole console, ErrorConsole errors, UpdateStorage storage, IHostEnvironment host) : Command<UpdateCacheCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandOption("-w|--workspace <DOSSIER>")]
        [Description("Espace de travail. Par défaut : C:\\NTLike.")]
        public string? Workspace { get; set; }

        [CommandOption("--clear")]
        [Description("Supprime tout : téléchargements, paquets extraits et éditions gardées.")]
        public bool Clear { get; set; }

        [CommandOption("--older-than <JOURS>")]
        [Description("Avec --clear : ne supprime que ce qui date de plus de ce nombre de jours.")]
        public int? OlderThan { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON (place occupée, place libérée).")]
        public bool Json { get; set; }

        public override ValidationResult Validate() =>
            OlderThan is < 1 ? ValidationResult.Error("--older-than attend un nombre de jours d'au moins 1.")
            : OlderThan is not null && !Clear ? ValidationResult.Error("--older-than s'emploie avec --clear.")
            : ValidationResult.Success();
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var workspace = HostPaths.Workspace(settings.Workspace, null, host.IsWindows);
        UpdateStorageSize? freed;
        try
        {
            freed = settings.Clear ? storage.Clear(workspace, settings.OlderThan is { } days ? TimeSpan.FromDays(days) : null) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CliException(ExitCodes.ExecutionFailed, "Un fichier n'a pas pu être supprimé : " + ex.Message, "Attendez la fin d'une construction en cours, ou ouvrez une console administrateur.");
        }

        var size = storage.Read(workspace);
        if (settings.Json)
        {
            console.WriteJson(new UpdateCacheJson(workspace, size, freed));
            return ExitCodes.Success;
        }

        var table = freed is null ? ConsoleOutput.CreateTable("Contenu", "Taille") : ConsoleOutput.CreateTable("Contenu", "Taille", "Libéré");
        void Row(string name, Func<UpdateStorageSize, long> part)
        {
            string?[] cells = [name, UpdateSource.Size(part(size)), .. freed is null ? (string?[])[] : [UpdateSource.Size(part(freed))]];
            table.AddTextRow(cells);
        }

        Row("Mises à jour téléchargées", s => s.Downloads);
        Row("Paquets extraits", s => s.Extracted);
        Row("Éditions gardées", s => s.Images);
        console.WriteFull(table);
        errors.Console.WriteNote(workspace);
        return ExitCodes.Success;
    }
}

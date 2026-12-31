using System.ComponentModel;
using System.Globalization;
using Ntlike.Cli.Commands.Download;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Core.Compose;
using Ntlike.Core.Dism;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Languages.Files;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;
using Ntlike.Core.Trials;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;
using Ntlike.Platform.Windows;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Compose;

/// <summary>Options communes aux compositions.</summary>
internal abstract class ComposeSettings : CommandSettings
{
    [CommandOption("-w|--workspace <DOSSIER>")]
    [Description("Espace de travail. Par défaut : C:\\NTLike, ou ~/NTLike sous Linux.")]
    public string? Workspace { get; set; }

    [CommandOption("--json")]
    [Description("Sortie JSON.")]
    public bool Json { get; set; }
}

/// <summary>Options qui décrivent l'image.</summary>
internal abstract class ComposeDefinitionSettings : ComposeSettings
{
    /// <summary>Valeur qui retire un choix.</summary>
    public const string None = "none";

    [CommandOption("--system <SYSTEME>")]
    [Description("windows11 (par défaut), windows10, server, ou une distribution (ubuntu, debian…).")]
    public string? System { get; set; }

    [CommandOption("--release <VERSION>")]
    [Description("Version (25H2, 24.04). Par défaut, ou « none » : la plus récente à chaque mise à jour.")]
    public string? Release { get; set; }

    [CommandOption("--edition <EDITION>")]
    [Description("Édition (Professional, Core) ou index ; répétable. Linux : partie du nom du fichier (live-server). « none » : toutes.")]
    public string[] Editions { get; set; } = [];

    [CommandOption("--language <LANGUE>")]
    [Description("Langue (fr-FR), celle de l'installation d'abord ; répétable. Avec --source : par défaut, celles de l'image.")]
    public string[] Languages { get; set; } = [];

    [CommandOption("--architecture <ARCHITECTURE>")]
    [Description("x64 (par défaut), arm64 ou x86.")]
    public string? Architecture { get; set; }

    [CommandOption("--evaluation")]
    [Description("Support d'évaluation de Microsoft.")]
    public bool Evaluation { get; set; }

    [CommandOption("-s|--source <IMAGE>")]
    [Description("Image du disque à la place d'un téléchargement : ISO, dossier ou fichier .wim, .esd ou .swm. « none » : télécharger.")]
    public string? Source { get; set; }

    [CommandOption("--updates <CHOIX>")]
    [Description("latest (par défaut), none, ou un build ou numéro KB à atteindre (26100.4349, KB5060842).")]
    public string? Updates { get; set; }

    [CommandOption("-p|--preset <FICHIER>")]
    [Description("Preset appliqué à l'image, publication comprise. « none » : aucun.")]
    public string? Preset { get; set; }

    [CommandOption("--format <FORMAT>")]
    [Description("iso (par défaut), folder ou wim.")]
    public string? Format { get; set; }

    [CommandOption("-o|--output <CHEMIN>")]
    [Description("Fichier ou dossier produit. Par défaut, ou « none » : Output de l'espace de travail.")]
    public string? Output { get; set; }

    [CommandOption("--trial <CHOIX>")]
    [Description("Essai avant publication : required, whenPossible ou none (par défaut).")]
    public string? Trial { get; set; }

    public bool Defines =>
        Evaluation || Editions.Length > 0 || Languages.Length > 0
        || new[] { System, Release, Architecture, Source, Updates, Preset, Format, Output, Trial }.Any(o => o is not null);

    /// <summary>Applique les options à une définition ; les autres choix restent.</summary>
    public Composition Apply(Composition composition)
    {
        ArgumentNullException.ThrowIfNull(composition);
        if (System is { } system)
        {
            composition = DownloadService.ParseFamily(system) is { } family
                ? composition with { System = PresetSystem.Windows, Family = family, Distribution = null, Variant = null }
                : composition with { System = PresetSystem.Linux, Distribution = system.Trim().ToLowerInvariant(), Editions = [], Languages = [] };
        }

        if (Editions.Length > 0)
        {
            string[] editions = Editions is [var only] && IsNone(only) ? [] : Editions;
            composition = composition.System == PresetSystem.Linux ? composition with { Variant = string.Join('-', editions) is { Length: > 0 } variant ? variant : null } : composition with { Editions = editions };
        }

        return composition with
        {
            Version = Value(Release, composition.Version),
            Languages = Languages.Length > 0 ? Languages : composition.Languages,
            Architecture = Architecture is null ? composition.Architecture
                : ImageArchitectures.Parse(Architecture) ?? throw new CliException(ExitCodes.InvalidArguments, $"Architecture inconnue : {Architecture}", "x64, arm64 ou x86."),
            Evaluation = Evaluation || composition.Evaluation,
            Source = Path(Source, composition.Source),
            Updates = Updates?.Trim().ToLowerInvariant() switch
            {
                null => composition.Updates,
                "latest" => CompositionUpdates.Latest,
                None => CompositionUpdates.AsPublished,
                _ => CompositionUpdates.Build,
            },
            Build = Updates is null ? composition.Build : Updates.Trim().ToLowerInvariant() is "latest" or None ? null : Updates.Trim(),
            Preset = Path(Preset, composition.Preset),
            Result = Format is null ? composition.Result : Choice<CompositionResult>(Format, "--format"),
            Output = Output is null ? composition.Output : IsNone(Output) ? null : HostPaths.ToAbsoluteOrToken(Output),
            Trial = Trial is null ? composition.Trial : Choice<CompositionTrial>(Trial, "--trial"),
        };
    }

    private static bool IsNone(string value) => value.Trim() is "" || value.Trim().Equals(None, StringComparison.OrdinalIgnoreCase);

    private static string? Value(string? option, string? current) => option is null ? current : IsNone(option) ? null : option.Trim();

    private static string? Path(string? option, string? current) => option is null ? current : IsNone(option) ? null : HostPaths.ToAbsolute(option);

    private static T Choice<T>(string text, string option)
        where T : struct, Enum =>
        !int.TryParse(text, out _) && Enum.TryParse<T>(text.Trim(), ignoreCase: true, out var value) ? value
            : throw new CliException(ExitCodes.InvalidArguments, $"Valeur inconnue pour {option} : {text}", string.Join(", ", Enum.GetNames<T>().Select(n => char.ToLowerInvariant(n[0]) + n[1..])) + ".");
}

/// <summary>Compositions d'un espace de travail, avec les services de cet ordinateur.</summary>
internal sealed class Composers(
    IHostEnvironment host,
    DownloadService downloads,
    DownloadConnection connection,
    IUpdateCatalog updates,
    IOnlineUpdateResolver onlineUpdates,
    IDriverPackResolver driverPacks,
    ILanguageFileResolver languageFiles,
    LinuxPackageIndexStore packages,
    LinuxPackageIndexReader packageReader,
    ILinuxRootReader linuxRoots,
    IFileSystem files,
    IProcessRunner processes,
    IToolLocator tools,
    IDismServiceFactory dism,
    IImageInventory inventory,
    IRegistryEditor registry,
    IServiceProvider provider,
    PlanPreparer preparer,
    PlanRunner runner,
    ITrialHost trialHost,
    TrialRunner trials,
    LinuxHostTrust linux)
{
    public string Workspace(string? requested) => HostPaths.Workspace(requested, host.IsWindows ? null : new Preset { System = PresetSystem.Linux }, host.IsWindows);

    public CompositionStore Store(string? workspace) => new(Workspace(workspace));

    public KeptComposition Find(string? workspace, string name)
    {
        var store = Store(workspace);
        return store.Find(name) ?? throw Missing(store, name);
    }

    /// <summary>Composition absente, ou gardée dans un fichier qui ne se lit plus.</summary>
    public static CliException Missing(CompositionStore store, string name) => store.FindUnreadable(name) is { } unread
        ? new CliException(ExitCodes.ValidationFailed, Unread(unread), unread.Reason)
        : new CliException(ExitCodes.InvalidArguments, $"Composition introuvable : {name}", "ntlike compose list");

    public static string Unread(UnreadComposition unread) => $"Composition illisible : {unread.Name}";

    /// <summary>Raison et code de sortie qui empêchent de construire une image de ce système ici.</summary>
    public CliException? Blocker(PresetSystem system)
    {
        if (system == PresetSystem.Linux)
        {
            return null;
        }

        try
        {
            host.RequireElevatedWindows("La construction d'une image");
            return null;
        }
        catch (CliException ex)
        {
            return ex;
        }
    }

    /// <param name="workspace">Espace de travail demandé.</param>
    /// <param name="prompts">Console des saisies.</param>
    public Composer Create(string? workspace, IAnsiConsole prompts) => new(
        new ComposeServices
        {
            Catalogs = downloads.Catalogs,
            LinuxCatalogs = downloads.Linux,
            Downloader = downloads.Downloader,
            Updates = updates,
            OnlineUpdates = onlineUpdates,
            DriverPacks = driverPacks,
            LanguageFiles = languageFiles,
            RemoteSize = (address, cancellationToken) => ComposeServices.SizesFrom(connection.Client)(address, cancellationToken),
            Packages = packages,
            PackageReader = packageReader,
            LinuxRoots = linuxRoots,
            Files = files,
            Processes = processes,
            Tools = tools,
            Dism = layout => dism.Create(new DismServiceOptions { LogPath = layout.DismLogFile, ScratchDirectory = layout.ScratchDirectory }),
            Inventory = inventory,
            Registry = registry,
            Provider = provider,
            Inputs = request => preparer.CreateInputs(request, request.PresetDirectory ?? Environment.CurrentDirectory),
            TrialHost = trialHost,
            Trials = trials,
            Blocker = system => Blocker(system)?.Message,
            PrepareLinux = cancellationToken => linux.EnsureAsync(prompts, cancellationToken),
            Environment = host.GetEnvironmentVariable,
            ReadPreset = PresetFiles.Bytes,
            LockFile = runner.LockFile,
            BuildsOnWindows = host.IsWindows,
        },
        Workspace(workspace));

    /// <summary>Code de sortie d'une demande.</summary>
    public int ExitCode(CompositionOutcome outcome, PresetSystem system)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        return outcome.State switch
        {
            CompositionOutcomeState.NothingToDo or CompositionOutcomeState.Built or CompositionOutcomeState.Planned => ExitCodes.Success,
            CompositionOutcomeState.Refused => Blocker(system) is { } blocker && outcome.Error == blocker.Message ? blocker.ExitCode : ExitCodes.ValidationFailed,
            CompositionOutcomeState.Unreachable => ExitCodes.RemoteServiceFailed,
            CompositionOutcomeState.Cancelled => ExitCodes.Cancelled,
            CompositionOutcomeState.Busy => ExitCodes.Busy,
            _ => outcome.Result is { } result ? ExecutionReport.ExitCode(result) : ExitCodes.ExecutionFailed,
        };
    }
}

/// <summary>Textes des compositions.</summary>
internal static class ComposeText
{
    public static string Updates(Composition composition) => composition.Updates switch
    {
        CompositionUpdates.AsPublished => "aucune",
        CompositionUpdates.Build => $"jusqu'à {composition.Build}",
        _ => "les dernières",
    };

    public static string Trial(CompositionTrial trial) => trial switch
    {
        CompositionTrial.Required => "obligatoire",
        CompositionTrial.WhenPossible => "si possible",
        _ => "aucun",
    };

    public static string Format(CompositionResult result) => result switch
    {
        CompositionResult.Folder => "dossier",
        CompositionResult.Wim => "WIM",
        _ => "ISO",
    };

    public static string Outcome(CompositionOutcomeState state) => state switch
    {
        CompositionOutcomeState.NothingToDo => "À jour",
        CompositionOutcomeState.Built => "Construite",
        CompositionOutcomeState.Planned => "À construire",
        CompositionOutcomeState.Refused => "Refusée",
        CompositionOutcomeState.Unreachable => "Source injoignable",
        CompositionOutcomeState.Cancelled => "Annulée",
        CompositionOutcomeState.Busy => "Occupée",
        _ => "En échec",
    };

    /// <summary>État de l'image gardée, en un mot.</summary>
    public static string Image(CompositionState state) => state.Built is not { } built ? "pas encore construite" : $"{state.Version}, {FrenchFormat.DateAndTime(built)}".TrimStart(',', ' ');

    /// <summary>Place, durée et raisons.</summary>
    public static void Write(IAnsiConsole console, CompositionLook look)
    {
        var table = ConsoleOutput.CreatePropertyTable();
        if (look.Base is { } image)
        {
            table.AddTextRow("Image de départ", image.Name);
        }

        if (look.Reasons.Count > 0)
        {
            table.AddTextRow("Du nouveau", string.Join('\n', look.Reasons));
        }

        var missing = look.Items.Where(i => !i.IsPresent).ToList();
        if (missing.Count > 0)
        {
            table.AddTextRow("À télécharger", string.Join('\n', missing.Select(i => i.Name + (i.Size is { } size ? $", {FrenchFormat.Size(size)}" : string.Empty))));
            table.AddTextRow("Total", FrenchFormat.Size(look.DownloadBytes) + (missing.Exists(i => i.Size is null) ? " et des fichiers de taille inconnue" : string.Empty));
        }

        table.AddTextRow("Place", FrenchFormat.Size(look.DiskBytes) + (look.FreeBytes is { } free ? $", {FrenchFormat.Size(free)} libres" : string.Empty));
        table.AddTextRow("Durée", DurationText.Format(look.Duration) + (look.IsMeasured ? ", comme la dernière fois" : ", estimation"));
        if (look.Output is { } output)
        {
            table.AddTextRow("Fichier", HostPaths.ToLocal(output) ?? output);
        }

        if (look.Resumes)
        {
            table.AddTextRow("Reprise", "la construction arrêtée continue");
        }

        console.WriteFull(table);
    }
}

/// <summary>Composition (<c>compose list --json</c>, <c>compose show --json</c>).</summary>
internal sealed record CompositionJson(string Name, string System, Composition Definition, string? Image, string? Version, DateTimeOffset? Built, string? Build, IReadOnlyList<CompositionUpdate> Updates, TrialCheckState? Trial, DateTimeOffset? Checked, string? Error, IReadOnlyList<string> Warnings)
{
    public static CompositionJson Of(KeptComposition kept) => new(
        kept.Composition.Name,
        kept.Composition.SystemText,
        kept.Composition,
        kept.State.Path is { } path ? HostPaths.ToLocal(path) ?? path : null,
        kept.State.Version,
        kept.State.Built,
        kept.State.BuildId,
        kept.State.Updates,
        kept.State.Trial,
        kept.State.Checked,
        kept.State.Error,
        kept.State.Warnings);
}

/// <summary>Résultat d'une demande (<c>compose build --json</c>, <c>compose check --json</c>).</summary>
internal sealed record ComposeOutcomeJson(
    string Name,
    CompositionOutcomeState State,
    string? Error,
    string? Detail,
    bool? Needed,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<CompositionItem> Items,
    long DownloadBytes,
    long DiskBytes,
    double DurationSeconds,
    string? Image,
    string? Version,
    string? Report,
    IReadOnlyList<IssueJson> Issues)
{
    public static ComposeOutcomeJson Of(string name, CompositionOutcome outcome) => new(
        name,
        outcome.State,
        outcome.Error,
        outcome.Detail,
        outcome.Look?.IsNeeded,
        outcome.Look?.Reasons ?? [],
        outcome.Look?.Items ?? [],
        outcome.Look?.DownloadBytes ?? 0,
        outcome.Look?.DiskBytes ?? 0,
        outcome.Look?.Duration.TotalSeconds ?? 0,
        outcome.Kept.Path is { } path ? HostPaths.ToLocal(path) ?? path : null,
        outcome.Kept.Version,
        outcome.Result?.ReportFile,
        IssueReport.ToJson(outcome.Issues, outcome.Masker));
}

/// <summary>Liste les compositions.</summary>
internal sealed class ComposeListCommand(IAnsiConsole console, ErrorConsole errors, Composers composers) : Command<ComposeListCommand.Settings>
{
    internal sealed class Settings : ComposeSettings;

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var store = composers.Store(settings.Workspace);
        var (all, unread) = (store.List(), store.ListUnreadable());
        if (settings.Json)
        {
            console.WriteJson(all.Select(CompositionJson.Of).ToList());
            foreach (var one in unread)
            {
                errors.Console.WriteWarning(Markup.Escape(Composers.Unread(one)));
            }

            return ExitCodes.Success;
        }

        if (all.Count + unread.Count == 0)
        {
            console.WriteRawLine($"Aucune composition dans {composers.Workspace(settings.Workspace)}.");
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("Nom", "Système", "Image", "Dernière recherche", "Dernier échec");
        foreach (var (composition, state) in all)
        {
            table.AddTextRow(composition.Name, composition.SystemText, ComposeText.Image(state), state.Checked is { } date ? FrenchFormat.DateAndTime(date) : string.Empty, state.Error);
        }

        foreach (var one in unread)
        {
            table.AddTextRow(one.Name, string.Empty, "Illisible", string.Empty, one.Reason);
        }

        console.WriteFull(table);
        return ExitCodes.Success;
    }
}

/// <summary>Affiche une composition et l'image gardée.</summary>
internal sealed class ComposeShowCommand(IAnsiConsole console, Composers composers) : Command<ComposeShowCommand.Settings>
{
    internal sealed class Settings : ComposeSettings
    {
        [CommandArgument(0, "<nom>")]
        [Description("Composition.")]
        public string Name { get; set; } = string.Empty;
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var kept = composers.Find(settings.Workspace, settings.Name);
        if (settings.Json)
        {
            console.WriteJson(CompositionJson.Of(kept));
        }
        else
        {
            Write(console, kept);
        }

        return ExitCodes.Success;
    }

    public static void Write(IAnsiConsole console, KeptComposition kept)
    {
        var (composition, state) = (kept.Composition, kept.State);
        var table = ConsoleOutput.CreatePropertyTable();
        Row("Nom", composition.Name);
        Row("Système", composition.Source is null ? composition.SystemText + (composition.Version is null ? ", dernière version" : string.Empty) + (composition.Evaluation ? ", évaluation" : string.Empty) : null);
        Row("Source", composition.Source);
        if (composition.System == PresetSystem.Windows)
        {
            Row("Éditions", composition.Editions.Count == 0 ? "toutes" : string.Join(", ", composition.Editions));
            Row("Langues", string.Join(", ", new[] { composition.Language ?? Composer.SourceLanguage(composition) }.OfType<string>().Concat(composition.AddedLanguages)));
        }
        else
        {
            Row("Fichier", composition.Variant);
        }

        Row("Architecture", ImageArchitectures.Tag(composition.Architecture));
        Row("Mises à jour", ComposeText.Updates(composition));
        Row("Preset", composition.Preset);
        Row("Résultat", ComposeText.Format(composition.Result) + (composition.Output is { } output ? $", {output}" : string.Empty));
        Row("Essai", ComposeText.Trial(composition.Trial));
        Row("Image", state.Path is { } path ? $"{HostPaths.ToLocal(path) ?? path} ({ComposeText.Image(state)})" : ComposeText.Image(state));
        Row("Intégrées", string.Join('\n', state.Updates.Select(u => u.Name)));
        Row("Verdict de l'essai", state.Trial is { } trial ? TrialText.Name(trial) : null);
        Row("Dernière recherche", state.Checked is { } date ? FrenchFormat.DateAndTime(date) : null);
        Row("Avertissements", string.Join('\n', state.Warnings));
        Row("Dernier échec", state.Error);
        console.WriteFull(table);

        void Row(string name, string? value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                table.AddTextRow(name, value);
            }
        }
    }
}

/// <summary>Garde une composition, ou change ses choix, sans rien construire.</summary>
internal sealed class ComposeSetCommand(IAnsiConsole console, Composers composers) : Command<ComposeSetCommand.Settings>
{
    internal sealed class Settings : ComposeDefinitionSettings
    {
        [CommandArgument(0, "[nom]")]
        [Description("Composition à créer ou à changer. Par défaut : un nom tiré des choix.")]
        public string? Name { get; set; }
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var store = composers.Store(settings.Workspace);
        var composition = Resolve(store, settings, settings.Name);
        if (composition.Validate().FirstOrDefault(i => i.Severity == IssueSeverity.Error) is { } issue)
        {
            throw new CliException(ExitCodes.InvalidArguments, issue.Message, issue.Detail);
        }

        store.Save(composition);
        var kept = store.Find(composition.Name)!;
        if (settings.Json)
        {
            console.WriteJson(CompositionJson.Of(kept));
        }
        else
        {
            ComposeShowCommand.Write(console, kept);
        }

        return ExitCodes.Success;
    }

    /// <summary>Composition gardée sous ce nom, ou nouvelle, avec les choix de la commande.</summary>
    public static Composition Resolve(CompositionStore store, ComposeDefinitionSettings settings, string? name)
    {
        var known = string.IsNullOrWhiteSpace(name) ? null : store.Find(name);
        if (known is null && !string.IsNullOrWhiteSpace(name) && store.FindUnreadable(name) is not null)
        {
            // Sous ce nom, une composition neuve remplacerait la définition abîmée : une autre image serait construite la nuit suivante.
            throw Composers.Missing(store, name);
        }

        if (known is null && !settings.Defines)
        {
            throw string.IsNullOrWhiteSpace(name)
                ? new CliException(ExitCodes.InvalidArguments, "Indiquez une composition, ou l'image à faire.", "ntlike compose list")
                : Composers.Missing(store, name);
        }

        var composition = settings.Apply(known?.Composition ?? new Composition());
        return known is not null ? composition : composition with { Name = string.IsNullOrWhiteSpace(name) ? composition.SuggestName(Composer.SourceLanguage(composition)) : name.Trim() };
    }
}

/// <summary>Oublie une composition ; son image reste.</summary>
internal sealed class ComposeDeleteCommand(IAnsiConsole console, ErrorConsole errors, Composers composers) : AsyncCommand<ComposeDeleteCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<nom>")]
        [Description("Composition.")]
        public string Name { get; set; } = string.Empty;

        [CommandOption("-w|--workspace <DOSSIER>")]
        [Description("Espace de travail. Par défaut : C:\\NTLike, ou ~/NTLike sous Linux.")]
        public string? Workspace { get; set; }

        [CommandOption("-y|--yes")]
        [Description("Sans confirmation.")]
        public bool Yes { get; set; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        // Une définition illisible s'oublie aussi : sans cela, il ne resterait qu'à effacer son fichier à la main.
        var store = composers.Store(settings.Workspace);
        var unread = store.Find(settings.Name) is null ? store.FindUnreadable(settings.Name) : null;
        var name = unread?.Name ?? composers.Find(settings.Workspace, settings.Name).Composition.Name;
        var prompts = errors.ForPrompts(console);
        Confirmation.EnsurePossible(prompts, settings.Yes, "Ajoutez --yes.");
        if (!settings.Yes && !await Confirmation.AskAsync(prompts, $"Oublier « {name} » ? Son image reste.", cancellationToken).ConfigureAwait(false))
        {
            return ExitCodes.Cancelled;
        }

        if (unread is null)
        {
            store.Delete(name);
        }
        else
        {
            store.Delete(unread);
        }

        return ExitCodes.Success;
    }
}

/// <summary>Dit ce qui a changé depuis l'image gardée, sans rien télécharger ni construire.</summary>
internal sealed class ComposeCheckCommand(IAnsiConsole console, ErrorConsole errors, Composers composers) : AsyncCommand<ComposeCheckCommand.Settings>
{
    internal sealed class Settings : ComposeSettings
    {
        [CommandArgument(0, "<nom>")]
        [Description("Composition.")]
        public string Name { get; set; } = string.Empty;
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var (composition, state) = composers.Find(settings.Workspace, settings.Name);
        var look = await composers.Create(settings.Workspace, errors.ForPrompts(console)).LookAsync(composition, refresh: true, cancellationToken).ConfigureAwait(false);
        var error = look.Issues.FirstOrDefault(i => i.Severity == IssueSeverity.Error);
        var outcome = new CompositionOutcome(
            error is null ? look.IsNeeded ? CompositionOutcomeState.Planned : CompositionOutcomeState.NothingToDo
            : error.Code == ComposeIssueCodes.Unreachable ? CompositionOutcomeState.Unreachable : CompositionOutcomeState.Refused)
        {
            Look = look, Issues = look.Issues, Kept = state, Error = error?.Message, Detail = error?.Detail,
        };
        var code = composers.ExitCode(outcome, composition.System);
        if (settings.Json)
        {
            console.WriteJson(ComposeOutcomeJson.Of(composition.Name, outcome));
            return code;
        }

        ComposeBuildCommand.Write(console, errors.Console, outcome);
        return code;
    }
}

/// <summary>Construit ou met à jour une composition : téléchargement, mises à jour, essai et publication en une demande.</summary>
internal sealed class ComposeBuildCommand(IAnsiConsole console, ErrorConsole errors, IHostEnvironment host, Composers composers, IEnumerable<ISecretProtector> protectors)
    : AsyncCommand<ComposeBuildCommand.Settings>
{
    internal sealed class Settings : ComposeDefinitionSettings
    {
        [CommandArgument(0, "[nom]")]
        [Description("Composition gardée, ou nom de la nouvelle. Par défaut : un nom tiré des choix.")]
        public string? Name { get; set; }

        [CommandOption("-a|--all")]
        [Description("Toutes les compositions de l'espace de travail, l'une après l'autre.")]
        public bool All { get; set; }

        [CommandOption("--if-newer")]
        [Description("Ne fait rien si l'image gardée est à jour ; sans confirmation, pour une tâche planifiée.")]
        public bool IfNewer { get; set; }

        [CommandOption("--what-if")]
        [Description("Montre ce qui serait fait, sans rien télécharger ni construire.")]
        public bool WhatIf { get; set; }

        [CommandOption("--restart")]
        [Description("Recommence une construction arrêtée au lieu de la reprendre.")]
        public bool Restart { get; set; }

        [CommandOption("--without-trial")]
        [Description("Publie sans l'essai demandé.")]
        public bool WithoutTrial { get; set; }

        [CommandOption("-y|--yes")]
        [Description("Sans confirmation.")]
        public bool Yes { get; set; }

        [CommandOption("--verbose")]
        [Description("Affiche les actions et la sortie des programmes.")]
        public bool Verbose { get; set; }

        [CommandOption("--log <FICHIER>")]
        [Description("Journal. Par défaut : Logs\\ntlike-<date>.log dans l'espace de travail.")]
        public string? LogFile { get; set; }

        public override ValidationResult Validate() => this switch
        {
            { All: true, Name: not null } or { All: true, Defines: true } => ValidationResult.Error("--all vaut pour les compositions gardées, sans nom ni choix."),
            _ => ValidationResult.Success(),
        };
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var store = composers.Store(settings.Workspace);
        IReadOnlyList<Composition> wanted = settings.All ? [.. store.List().Select(k => k.Composition)] : [ComposeSetCommand.Resolve(store, settings, settings.Name)];
        var unread = settings.All ? store.ListUnreadable() : [];
        if (wanted.Count + unread.Count == 0)
        {
            throw new CliException(ExitCodes.InvalidArguments, $"Aucune composition dans {composers.Workspace(settings.Workspace)}.");
        }

        var unattended = settings.Yes || settings.IfNewer || settings.WhatIf;
        var prompts = errors.ForPrompts(console);
        Confirmation.EnsurePossible(prompts, unattended, "Ajoutez --yes, --if-newer, ou --what-if pour simuler.");
        var composer = composers.Create(settings.Workspace, prompts);
        var notes = settings.Json ? errors.Console : console;
        var secrets = ConsoleSecretResolver.Create(prompts, protectors, environment: host.GetEnvironmentVariable, cancellationToken: cancellationToken);
        var (code, results) = (ExitCodes.Success, new List<ComposeOutcomeJson>());
        foreach (var composition in wanted)
        {
            if (!settings.WhatIf && !composition.Validate().Any(i => i.Severity == IssueSeverity.Error))
            {
                store.Save(composition);
            }

            if (settings.All)
            {
                notes.WriteMarkupLine($"[bold]{composition.Name}[/]");
            }

            var outcome = await RunAsync(composer, composition, settings, secrets, notes, unattended, prompts, cancellationToken).ConfigureAwait(false);
            results.Add(ComposeOutcomeJson.Of(composition.Name, outcome));
            var one = composers.ExitCode(outcome, composition.System);

            // Une composition en échec n'empêche pas les suivantes ; la première raison donne le code.
            code = code == ExitCodes.Success ? one : code;
            if (cancellationToken.IsCancellationRequested)
            {
                code = ExitCodes.Cancelled;
                break;
            }
        }

        // Une définition illisible n'est plus tenue à jour : les autres sont faites, puis la commande le dit et ne finit pas à 0.
        foreach (var one in cancellationToken.IsCancellationRequested ? [] : unread)
        {
            errors.Console.WriteError(Markup.Escape(Composers.Unread(one)));
            errors.Console.WriteNote(Markup.Escape(one.Reason));
            results.Add(ComposeOutcomeJson.Of(one.Name, new CompositionOutcome(CompositionOutcomeState.Refused) { Error = Composers.Unread(one), Detail = one.Reason }));
            code = code == ExitCodes.Success ? ExitCodes.ValidationFailed : code;
        }

        if (settings.Json)
        {
            if (settings.All)
            {
                console.WriteJson(results);
            }
            else
            {
                console.WriteJson(results[0]);
            }
        }

        return code;
    }

    private async Task<CompositionOutcome> RunAsync(
        Composer composer, Composition composition, Settings settings, ISecretResolver secrets, IAnsiConsole notes, bool unattended, IAnsiConsole prompts, CancellationToken cancellationToken)
    {
        using var awake = settings.WhatIf ? null : SystemAwake.Begin();
        var observer = new ConsoleExecutionObserver(notes, settings.Verbose);
        var progress = new Lines(notes);
        var shown = false;
        var outcome = await composer.BuildAsync(
            composition,
            secrets,
            new ComposeOptions
            {
                IfNewer = settings.IfNewer,
                WhatIf = settings.WhatIf,
                Restart = settings.Restart,
                WithoutTrial = settings.WithoutTrial,
                LogFile = settings.LogFile is null ? null : HostPaths.ToAbsolute(settings.LogFile),
                Progress = progress,
                Observer = progress.Watch(observer),
                Confirm = async (look, token) =>
                {
                    shown = true;
                    ComposeText.Write(notes, look);
                    IssueReport.Write(notes, look.Issues, SecretMasker.Default);
                    return unattended || await Confirmation.AskAsync(prompts, "Construire cette image ?", token).ConfigureAwait(false);
                },
            },
            cancellationToken).ConfigureAwait(false);
        Write(notes, errors.Console, outcome, shown);
        return outcome;
    }

    /// <param name="console">Sortie.</param>
    /// <param name="errors">Erreurs.</param>
    /// <param name="outcome">Résultat.</param>
    /// <param name="shown">Ce qui serait fait est déjà affiché.</param>
    public static void Write(IAnsiConsole console, IAnsiConsole errors, CompositionOutcome outcome, bool shown = false)
    {
        var masker = outcome.Masker;
        if (!shown && outcome.Look is { Base: not null } look && outcome.State != CompositionOutcomeState.NothingToDo)
        {
            ComposeText.Write(console, look);
        }

        if (!shown || outcome.Plan is not null)
        {
            IssueReport.Write(console, outcome.Issues, masker);
        }

        if (outcome is { State: CompositionOutcomeState.Planned, Plan: { } plan })
        {
            console.WriteRawLine($"Étapes ({plan.Steps.Count.ToString(CultureInfo.InvariantCulture)}) :");
            foreach (var step in plan.Steps)
            {
                console.WriteRawLine("  " + masker.Apply(step.Title));
            }
        }

        if (outcome.Result is { } result)
        {
            console.WriteRawLine();
            ExecutionReport.Write(console, result, masker);
            if (result.ReportFile is { } report)
            {
                console.WriteMarkupLine($"Rapport : {masker.Apply(HostPaths.ToLocal(report) ?? report)}");
            }
        }

        if (outcome.Error is { } error && outcome.Result is null)
        {
            errors.WriteError(masker.Apply(error));
            if (outcome.Detail is { } detail)
            {
                errors.WriteNote(masker.Apply(detail));
            }
        }

        console.WriteMarkupLine($"[bold]{ComposeText.Outcome(outcome.State)}[/]");
        if (outcome.State != CompositionOutcomeState.Planned && outcome.Kept.Path is { } path)
        {
            console.WriteMarkupLine($"Image : {HostPaths.ToLocal(path) ?? path} ({ComposeText.Image(outcome.Kept)})");
        }
    }

    /// <summary>Avancement avant la construction ; ses étapes s'annoncent ensuite elles-mêmes.</summary>
    private sealed class Lines(IAnsiConsole console) : IProgress<CompositionProgress>
    {
        private const double Step = 5;

        private readonly Lock _sync = new();
        private string? _title;
        private double _next;
        private bool _building;

        public void Report(CompositionProgress value)
        {
            lock (_sync)
            {
                if (_building || (value.Title == _title && value.Percent < _next))
                {
                    return;
                }

                (_title, _next) = (value.Title, value.Percent + Step);
                console.WriteRawLine($"{value.Percent.ToString("0", CultureInfo.InvariantCulture),3} %  {value.Title}{(value.Detail is { } detail ? "  " + detail : string.Empty)}");
            }
        }

        public IExecutionObserver Watch(IExecutionObserver inner) => new Watcher(this, inner);

        private sealed class Watcher(Lines owner, IExecutionObserver inner) : IExecutionObserver
        {
            public void StepStarted(PlanStep step, int stepNumber, int stepCount)
            {
                owner._building = true;
                inner.StepStarted(step, stepNumber, stepCount);
            }

            public void ActionStarted(PlanStep step, PlanAction action) => inner.ActionStarted(step, action);

            public void Output(string line) => inner.Output(line);

            public void Progress(double percent) => inner.Progress(percent);

            public void Warning(string message) => inner.Warning(message);

            public void StepCompleted(PlanStep step, StepResult result) => inner.StepCompleted(step, result);
        }
    }
}

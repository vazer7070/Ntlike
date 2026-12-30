using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Commands.Build;
using Ntlike.Cli.Commands.Compose;
using Ntlike.Cli.Commands.Deploy;
using Ntlike.Cli.Commands.Download;
using Ntlike.Cli.Commands.Host;
using Ntlike.Cli.Commands.Languages;
using Ntlike.Cli.Commands.Online;
using Ntlike.Cli.Commands.Presets;
using Ntlike.Cli.Commands.Trials;
using Ntlike.Cli.Planning;
using Ntlike.Core.Assistants;
using Ntlike.Core.Compose;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Execution;
using Ntlike.Core.Import;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Serialization;
using Ntlike.Core.Utilities;
using Spectre.Console;

namespace Ntlike.Cli.Mcp;

/// <summary>
/// Outils qui changent quelque chose, présents seulement si la personne a donné ce droit. Ce qui efface, publie ou touche cet ordinateur
/// attend en plus son accord, à chaque fois.
/// </summary>
internal sealed class ChangeTools(AssistantTools reading, CommandHost host, PresetSources presets, SafeOutput output, BackgroundJobs jobs, PersonConsent consent, PresetEdits edits)
{
    /// <summary>Attente du premier résultat : les applications abandonnent un appel après une minute.</summary>
    private static readonly TimeSpan FirstWait = TimeSpan.FromSeconds(20);

    /// <summary>Un support Windows contient un de ces fichiers dans <c>sources</c>.</summary>
    private static readonly string[] MediaImages = ["install.wim", "install.esd", "install.swm", "boot.wim"];

    /// <summary>Fichiers que la personne laisse modifier alors qu'une fenêtre de NTLike ne répond pas.</summary>
    private readonly ConcurrentDictionary<string, bool> _behindAWindow = new(StringComparer.Ordinal);

    public IEnumerable<NtlikeTool> Create() => [Edit(), Build(), Compose(), Trial(), Fog(), Host(), Download()];

    private NtlikeTool Edit()
    {
        var create = CommandAction.Of<PresetNewCommand>("create", "preset new", "preset", "nouveau fichier preset", "output", "template", "system", "source", "name", "description");
        return Tool("preset_edit", "Modifier un preset", "Modifie un preset. Sans « preset », celui ouvert dans NTLike : la personne voit le changement et peut l'annuler.",
            [
                ("edit", "applique « operations » ; répond par les changements et les problèmes nouveaux", EditAsync),
                ("create", create.Description, (call, token) => CreateAsync(create, call, token)),
                ("undo", "annule la dernière modification", UndoAsync),
            ],
            [
                new ToolParameter("operations", Operations()),
                ToolParameter.Text("reason", "edit : nom court de la modification, montré dans « Annuler »."),
                ToolParameter.Flag("whatIf", "edit : montre les changements sans rien écrire."),
                ToolParameter.Text("preset", "Fichier preset (*.ntlike.json)."),
                .. create.ToolParameters,
            ],
            openWorld: false);
    }

    private NtlikeTool Build() => Run("build_run", "Construire", "Construit une image. Suite de l'opération : outil build, action state.", openWorld: false,
    [
        new(BuildAction("simulate", "déroule les étapes sans rien exécuter", "--what-if"), null),
        new(BuildAction("start", "construit"), BuildRiskAsync),
        new(BuildAction("resume", "continue la construction interrompue de l'espace de travail", "--resume"), BuildRiskAsync),
    ],
        new AssistantTools.Extra("cancel", "arrête l'opération en cours", CancelAsync));

    private static CommandAction BuildAction(string name, string description, params string[] always) =>
        CommandAction.Of<BuildCommand>(name, "build", "ntlike", description, ["source", "index", "workspace", "iso", "mounted", "in-place", "winre-per-edition", "no-online-updates", "continue-on-error", "strict", "allow-errors", .. name == "start" ? new[] { "start-at", "restart" } : []])
            with { Fixed = always, UsesSecrets = name != "simulate" };

    /// <summary>Construire toutes les compositions d'un coup n'est pas offert : la personne doit voir ce que chacune remplace.</summary>
    private NtlikeTool Compose() => Run("compose_run", "Garder une image à jour", "Décrit, construit et met à jour une composition. La personne donne son accord à chaque action. Suite de l'opération : outil build, action state.", openWorld: true,
    [
        Kept(new Risky(ComposeAction<ComposeSetCommand>("set", "compose set", "garde une composition ou change ses choix, sans construire", "system", "release", "edition", "language", "architecture", "evaluation", "source", "updates", "preset", "format", "output", "trial", "workspace"), ComposeRiskAsync)),
        Kept(new Risky(ComposeAction<ComposeBuildCommand>("build", "compose build", "refait l'image d'une composition : téléchargement, mises à jour, essai, publication", "if-newer", "restart", "without-trial", "workspace"), ComposeRiskAsync)) with { Confirmed = ["--yes"] },
        new(ComposeAction<ComposeDeleteCommand>("delete", "compose delete", "oublie une composition ; son image reste", "workspace"), AlwaysAsync) { Confirmed = ["--yes"] },
    ]);

    private static CommandAction ComposeAction<TCommand>(string name, string path, string description, params string[] options)
        where TCommand : Spectre.Console.Cli.ICommand => CommandAction.Of<TCommand>(name, path, "server", description, options) with { IsOpenWorld = true, UsesSecrets = true };

    private static Risky Kept(Risky risky) => risky.AsText("*");

    private NtlikeTool Trial() => Run("trial_run", "Essayer une image", "Installe une image dans une machine virtuelle et la contrôle. La personne donne son accord à chaque action. Suite de l'opération : outil build, action state.", openWorld: false,
    [
        new Risky(CommandAction.Of<TrialRunCommand>("run", "trial run", "image", "essaie l'image d'un preset", "build", "network", "index", "scenario", "switch", "memory", "processors", "disk", "update-file", "capability", "capability-source", "ignore", "timeout", "keep", "workspace") with { UsesSecrets = true }, AlwaysAsync).AsText(),
        new Risky(CommandAction.Of<TrialCleanCommand>("clean", "trial clean", "image", "efface les machines d'essai", "kept", "workspace"), AlwaysAsync) { Confirmed = ["--yes"] }.AsText(),
    ]);

    private NtlikeTool Fog() => Run("fog_run", "Agir sur FOG", "Change le serveur FOG du preset. La personne donne son accord à chaque action.", openWorld: true,
    [
        FogAction<FogTaskDeployCommand>("deploy", "fog task deploy", "envoie l'image à un hôte ou à un groupe : le disque est effacé", "group", "image", "name", "shutdown", "no-wol", "at", "cron", "replace", "no-snapins"),
        FogAction<FogTaskCaptureCommand>("capture", "fog task capture", "relève l'image d'un hôte : celle du serveur est remplacée", "image", "name", "shutdown", "no-wol", "at", "cron"),
        FogAction<FogTaskStartCommand>("task", "fog task start", "autre tâche : inventaire, snapin, multidiffusion…", "group", "image", "name", "shutdown", "no-wol", "at", "cron", "replace", "snapin", "stop-on-failure", "debug", "split"),
        FogAction<FogTaskCancelCommand>("cancel-task", "fog task cancel", "annule une tâche", "host", "group", "scheduled", "multicast"),
        FogAction<FogHostCreateCommand>("host-create", "fog hosts create", "crée un hôte", "mac", "description", "image", "group", "snapin", "domain", "ou", "domain-user", "enforce"),
        FogAction<FogHostEditCommand>("host-edit", "fog hosts edit", "modifie un hôte", "name", "mac", "description", "image", "group", "snapin", "remove-group", "remove-snapin", "ignore-mac", "domain", "ou", "domain-user", "no-domain", "enforce"),
        FogAction<FogHostDeleteCommand>("host-delete", "fog hosts delete", "supprime un hôte"),
        FogAction<FogHostImportCommand>("host-import", "fog hosts import", "enregistre les hôtes d'un fichier CSV", "column", "mac-prefix", "update", "image", "group", "ignore-mac"),
        FogAction<FogHostSyncCommand>("host-sync", "fog hosts sync", "corrige les hôtes enregistrés d'après le preset", "rename"),
        FogAction<FogMenuSetCommand>("menu-set", "fog menu set", "ajoute ou modifie une entrée du menu", "label", "script", "kernel-args", "winpe", "visible", "order", "default"),
        FogAction<FogMenuDeleteCommand>("menu-delete", "fog menu delete", "supprime une entrée du menu"),
        FogAction<FogRegistrationSetCommand>("registration-set", "fog registration set", "modifie une règle d'enregistrement", "name", "mask", "next", "image", "deploy", "menu", "enabled"),
        FogAction<FogRegistrationDeleteCommand>("registration-delete", "fog registration delete", "supprime une règle d'enregistrement"),
        FogAction<FogPublishCommand>("publish", "fog publish", "publie l'image, les snapins, les groupes et le menu du preset", "output", "workspace"),
        FogAction<FogCaptureCommand>("capture-image", "fog capture", "fait l'image du serveur à partir de la construction", "source", "index", "workspace", "recreate", "no-send"),
        FogAction<FogDriversCommand>("drivers", "fog drivers", "envoie les pilotes par modèle", "source", "index", "workspace"),
        FogAction<FogReportRequestCommand>("report-request", "fog report request", "redemande leur rapport à des postes"),
    ]);

    private NtlikeTool Host() => Run("host_run", "Changer ce Windows", "Change le Windows installé. La personne donne son accord à chaque action.", openWorld: false,
    [
        HostAction<HostApplyCommand>("apply", "host apply", "applique un preset", [], "target", "users", "restore-point", "no-online-updates"),
        HostAction<HostKeepCommand>("keep", "host keep", "maintient un preset après les mises à jour de Windows", []).AsText(),
        HostAction<HostKeepCommand>("keep-stop", "host keep", "cesse de maintenir le preset", ["--remove"]).AsText("*"),
        HostAction<HostRepairCommand>("repair", "host repair", "répare les fichiers de Windows", [], "source", "limit-access").AsText(),
        HostAction<HostUpgradeCommand>("upgrade", "host upgrade", "met Windows à niveau", [], "preset", "force", "downloads", "ignore-warnings", "unsupported-hardware", "users").AsText("support"),
        HostAction<HostUpdatesCommand>("update", "host updates", "installe des mises à jour", ["--install"], "with-drivers").AsText(),
    ]);

    private NtlikeTool Download() => Run("download_get", "Télécharger", "Télécharge un fichier. Suite de l'opération : outil build, action state.", openWorld: true,
    [
        new(Online<DownloadGetCommand>("image", "download get", "image de la liste", "language", "output", "no-prepare"), null),
        new(Online<DownloadUrlCommand>("url", "download url", "image à une autre adresse", "sha256", "output", "no-prepare"), AlwaysAsync) { Confirmed = ["--yes"] },
        new(Online<UpdateGetCommand>("update", "updates get", "mise à jour, ou toutes celles d'une source", "output", "index", "architecture", "all", "previews"), null),
        new(Online<DriverPackGetCommand>("driver-pack", "drivers packs get", "pack de pilotes d'un modèle", "output", "archive"), null),
        new(Online<LanguageGetCommand>("languages", "languages get", "support de langues", "output"), null),
    ]);

    private static CommandAction Online<TCommand>(string name, string path, string description, params string[] options)
        where TCommand : Spectre.Console.Cli.ICommand => CommandAction.Of<TCommand>(name, path, "server", description, options) with { IsOpenWorld = true };

    private Risky FogAction<TCommand>(string name, string path, string description, params string[] options)
        where TCommand : Spectre.Console.Cli.ICommand
    {
        var hasPreset = CommandAction.Of<TCommand>(name, path, "server", description).IsPresetRequired;
        return new Risky(CommandAction.Of<TCommand>(name, path, "server", description, hasPreset ? options : ["preset", .. options]) with { IsOpenWorld = true, UsesSecrets = true }, AlwaysAsync)
        {
            Confirmed = CommandAction.HasOption<TCommand>("yes") ? ["--yes"] : [],
        };
    }

    private Risky HostAction<TCommand>(string name, string path, string description, string[] always, params string[] options)
        where TCommand : Spectre.Console.Cli.ICommand => new(CommandAction.Of<TCommand>(name, path, "image", description, options) with { Fixed = always, UsesSecrets = true }, AlwaysAsync)
        {
            Confirmed = CommandAction.HasOption<TCommand>("yes") ? ["--yes"] : [],
        };

    /// <summary>Action, et ce qui y demande l'accord de la personne.</summary>
    /// <param name="Action">Commande.</param>
    /// <param name="Risk">Question à poser, ou null s'il n'y a rien à perdre ; <paramref name="Risk"/> null : jamais.</param>
    private sealed record Risky(CommandAction Action, Func<CommandAction, List<string>, CancellationToken, Task<string?>>? Risk)
    {
        /// <summary>Options ajoutées une fois l'accord donné.</summary>
        public string[] Confirmed { get; init; } = [];

        /// <summary>Commande dont <c>--json</c> ne montre qu'un état.</summary>
        /// <param name="presetUnless"><see cref="CommandAction.PresetUnless"/>.</param>
        public Risky AsText(string? presetUnless = null) => this with { Action = Action with { IsTextOnly = true, PresetUnless = presetUnless } };
    }

    private NtlikeTool Run(string name, string title, string description, bool openWorld, IReadOnlyList<Risky> actions, params AssistantTools.Extra[] extras) =>
        Tool(name, title, description,
            [.. actions.Select(a => (a.Action.Name, a.Action.Description, (Func<ToolCall, CancellationToken, Task<ToolResult>>)((call, token) => StartAsync(a, call, token)))), .. extras.Select(e => (e.Name, e.Description, e.Run))],
            AssistantTools.Merge([.. actions.Select(a => a.Action)], []), openWorld);

    private NtlikeTool Tool(string name, string title, string description, IReadOnlyList<(string Name, string Description, Func<ToolCall, CancellationToken, Task<ToolResult>> Run)> actions, IReadOnlyList<ToolParameter> parameters, bool openWorld) =>
        new(name, title, description,
            [ToolParameter.Choice("action", string.Join(" ; ", actions.Select(a => $"{a.Name} : {a.Description}")) + ".", actions.Select(a => a.Name)), .. parameters.DistinctBy(p => p.Name)],
            changes: true, openWorld, output, (call, token) => actions.First(a => a.Name == call.Required("action")).Run(call, token));

    private async Task<ToolResult> StartAsync(Risky risky, ToolCall call, CancellationToken cancellationToken)
    {
        var action = risky.Action;
        action.Check(call.Arguments);
        if (jobs.Last is { IsRunning: true } running)
        {
            throw new CliException(ExitCodes.Busy, $"Une opération est déjà en cours : {running.Title}.");
        }

        var arguments = await reading.ArgumentsAsync(action, call.Arguments, cancellationToken).ConfigureAwait(false);

        // Ce que la personne accepte est ce qui est fait : le plan, la question et la commande lisent les mêmes octets.
        var composition = Composition(action, arguments);
        List<string> files = [.. arguments, .. composition?.Composition.Preset is { } own ? new[] { own } : []];
        PresetFiles.Pin(files);

        // La commande refuse d'abord ce qu'elle ne sait pas faire : la personne n'est pas interrogée pour rien.
        await host.CheckAsync(arguments, cancellationToken).ConfigureAwait(false);
        EnsureNothingToType(FogOrHostSecrets(action, arguments), arguments);
        if (risky.Risk is not null && await risky.Risk(action, arguments, cancellationToken).ConfigureAwait(false) is { } question)
        {
            await consent.EnsureAsync(call.Request, question, ForPerson(arguments), Digest(files) + Text(composition), cancellationToken).ConfigureAwait(false);
        }

        // La construction demande toujours « oui » ; ici, le droit donné et l'accord en tiennent lieu.
        arguments.AddRange(risky.Confirmed);
        if (action.Path is ["build"] && action.Name != "simulate")
        {
            arguments.Add("--yes");
        }

        if (Text(Composition(action, arguments)) != Text(composition))
        {
            throw new ConsentException("La composition a changé depuis la question ; rien n'a été fait.");
        }

        var job = jobs.Start(string.Join(' ', action.Path) + (action.Name == "simulate" ? " (simulation)" : string.Empty), action.Origin, arguments);
        await job.WaitAsync(FirstWait, cancellationToken).ConfigureAwait(false);
        return new ToolResult(job.Origin, job.ToJson());
    }

    private static string Text(KeptComposition? kept) => kept is null ? string.Empty : NtlikeJson.Serialize(kept.Composition);

    /// <summary>Commande pour une personne.</summary>
    private static List<string> ForPerson(IEnumerable<string> arguments) => [.. arguments.Where(a => a != "--json")];

    /// <summary>Un mot de passe ne se demande pas par l'assistant : la personne lance elle-même ce qui en attend un.</summary>
    /// <exception cref="ConsentException">Il y a quelque chose à saisir.</exception>
    private static void EnsureNothingToType(IEnumerable<string> purposes, IEnumerable<string> arguments)
    {
        if (purposes.Distinct(StringComparer.Ordinal).ToList() is { Count: > 0 } typed)
        {
            throw new ConsentException($"À saisir : {string.Join(", ", typed)}. À lancer par la personne : {CommandLine.Join(["ntlike", .. ForPerson(arguments)])}");
        }
    }

    /// <summary>Secrets à saisir d'une commande FOG ou d'un Windows installé ; une construction donne les siens avec son plan.</summary>
    private List<string> FogOrHostSecrets(CommandAction action, List<string> arguments)
    {
        if (!(action.Path is ["fog", ..] or ["host", "apply"] or ["trial", "run"]) || arguments.Find(a => a.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) is not { } file)
        {
            return [];
        }

        using var provider = host.CreateProvider();
        var preset = PresetFiles.Load(file.StartsWith("--", StringComparison.Ordinal) ? file[(file.IndexOf('=') + 1)..] : file).Preset;
        PresetSecrets.UseEnvironment(preset, provider.GetRequiredService<IHostEnvironment>().GetEnvironmentVariable);
        var fog = preset.Deployment.Fog;
        var used = new List<SecretValue?>();
        switch (action.Name)
        {
            case "apply":
                used.AddRange(preset.PostSetup.Software.Select(s => s.SecretArguments));
                break;
            case "run":
                // Les comptes ouvrent la machine d'essai, les autres sont cherchés dans le système installé.
                used.AddRange(PresetSecrets.Find(preset).Where(s => !s.Path.StartsWith("deployment.", StringComparison.Ordinal)).Select(s => s.Secret));
                break;
            case "drivers":
                used.Add(fog.Ssh.Password);
                break;
            case "capture-image":
                used.AddRange([.. Credentials(fog), arguments.Contains("--no-send") ? null : fog.Capture.Ssh.Enabled ? fog.Capture.Ssh.Password : fog.Ssh.Password]);
                break;
            case "publish":
                used.AddRange(
                [
                    .. Credentials(fog),
                    FogWebSession.HasAccount(fog.Publish) ? fog.Publish.Password : null,
                    fog.Publish.ActiveDirectoryDefaults || (fog.Publish.GroupActiveDirectory && fog.Publish.Groups.Count > 0) ? preset.Domain.Password : null,
                    fog is { Registration.Enabled: true, Ssh.Enabled: true } ? fog.Ssh.Password : null,
                ]);
                break;
            default:
                used.AddRange(Credentials(fog));
                break;
        }

        return [.. PresetSecrets.Find(preset).Where(s => s.Secret is { Storage: SecretStorage.Prompt, IsEmpty: false } && used.Exists(u => ReferenceEquals(u, s.Secret))).Select(s => s.Purpose)];

        static SecretValue?[] Credentials(FogOptions fog)
        {
            try
            {
                return FogCredentials.FromPreset(fog) switch
                {
                    FogBearerTokenCredentials bearer => [bearer.Token],
                    FogOAuthClientCredentials client => [client.ClientSecret],
                    FogLegacyTokenCredentials legacy => [legacy.ApiToken, legacy.UserToken],
                    _ => [],
                };
            }
            catch (InvalidOperationException)
            {
                // La commande le dira.
                return [];
            }
        }
    }

    private static Task<string?> AlwaysAsync(CommandAction action, List<string> arguments, CancellationToken cancellationToken) =>
        Task.FromResult<string?>($"Un assistant demande : {action.Description}.");

    /// <summary>Contenu des fichiers nommés dans la commande : l'accord vaut pour eux, pas pour ce qu'ils deviendraient.</summary>
    private static string Digest(IReadOnlyCollection<string> arguments)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var bytes in PresetFiles.Contents(arguments, ".json", ".csv").OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => f.Value))
        {
            hash.AppendData(bytes);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>Ce qu'une construction remplacerait, publierait ou lancerait sur cet ordinateur.</summary>
    private async Task<string?> BuildRiskAsync(CommandAction action, List<string> arguments, CancellationToken cancellationToken)
    {
        using var provider = host.CreateProvider();
        var settings = new PlanPreparationSettings
        {
            PresetPath = arguments[1],
            Source = Value("source"),
            Workspace = Value("workspace"),
            IsoOutput = Value("iso"),
            MountedDirectory = Value("mounted"),
            InPlace = arguments.Contains("--in-place"),
            Editions = [.. Values("index")],
            NoOnlineUpdates = arguments.Contains("--no-online-updates"),
        };
        var prepared = await ActivatorUtilities.CreateInstance<PlanPreparer>(provider)
            .PrepareAsync(settings, new PlanPreparationOptions(SecretMode.Placeholder, InspectSource: true, RequireInspection: false), provider.GetRequiredService<IAnsiConsole>(), null, cancellationToken).ConfigureAwait(false);
        var plan = prepared.Plan;
        EnsureNothingToType(
            [.. prepared.Secrets.Prompted, .. plan.AllActions.OfType<HostedAction>().SelectMany(a => a.CommandSecrets).Where(s => s.Secret is { Storage: SecretStorage.Prompt, IsEmpty: false }).Select(s => s.Purpose)],
            arguments);
        var files = provider.GetRequiredService<IFileSystem>();
        var risks = new List<string>();
        var existing = (plan.Contents?.Outputs ?? []).Select(o => o.Path).Where(p => files.FileExists(p) || files.DirectoryExists(p)).ToList();
        if (existing.Count > 0)
        {
            risks.Add($"remplace {string.Join(", ", existing.Select(output.Show))}");
        }

        if (plan.Contents?.ModifiesSource == true)
        {
            risks.Add($"modifie l'original : {output.Show(settings.MountedDirectory ?? settings.Source ?? string.Empty)}");
        }

        if (arguments.Contains("--restart"))
        {
            risks.Add("abandonne la construction interrompue");
        }

        if (arguments.Contains("--allow-errors"))
        {
            risks.Add("construit malgré des erreurs");
        }

        risks.AddRange(Outside(plan, provider));
        return risks.Count == 0 ? null : $"Un assistant demande une construction qui :\n- {string.Join("\n- ", risks)}";

        string? Value(string name) => Values(name).FirstOrDefault();

        IEnumerable<string> Values(string name) => ChangeTools.Values(arguments, name);
    }

    private static IEnumerable<string> Values(IEnumerable<string> arguments, string option) => arguments.Where(a => a.StartsWith($"--{option}=", StringComparison.Ordinal)).Select(a => a[(option.Length + 3)..]);

    /// <summary>Ce qu'un plan fait au-delà de l'image, une ligne chacun.</summary>
    private List<string> Outside(BuildPlan plan, IServiceProvider provider)
    {
        var files = provider.GetRequiredService<IFileSystem>();
        var isKnown = provider.GetRequiredService<PlanRunner>().Journals.List(plan.Layout.Root).Any(j => !j.Installed);
        return [.. OutsideEffects.Of(plan).Where(e => e is not ReplacedFolderEffect replaced || HoldsOtherFiles(replaced.Folder)).Select(e => e switch
        {
            ReplacedFolderEffect replaced => $"efface tout ce que contient {output.Show(replaced.Folder)}",
            UserProgramEffect program => $"lance « {output.Show(program.Name).Replace('»', '>')} » ({program.Kind}) : {output.Show(program.Text)}{(string.IsNullOrWhiteSpace(program.Arguments) ? string.Empty : " " + output.Show(program.Arguments))}",
            DestinationEffect destination => $"écrit hors de l'espace de travail : {output.Show(destination.Where)}",
            _ => throw new InvalidOperationException(e.GetType().Name),
        })];

        // Le dossier « Media » d'une construction précédente est refait sans demander ; un dossier du même nom rempli par la personne, non.
        bool HoldsOtherFiles(string folder) => files.DirectoryExists(folder) && files.EnumerateFiles(folder, "*", recurse: true).Any()
            && !(isKnown && (folder != plan.Layout.MediaDirectory || files.EnumerateFiles(WinPath.Combine(folder, "sources"), "*", recurse: false).Any(f => MediaImages.Contains(WinPath.GetFileName(f).ToLowerInvariant()))));
    }

    /// <summary>Composition gardée que nomme la commande ; null si elle n'en change ou n'en construit aucune.</summary>
    private KeptComposition? Composition(CommandAction action, List<string> arguments)
    {
        if (action.Path is not ["compose", "set" or "build"])
        {
            return null;
        }

        using var provider = host.CreateProvider();
        var composers = provider.GetRequiredService<Composers>();
        var workspace = Values(arguments, "workspace").FirstOrDefault();
        var name = arguments.Count > 2 && !arguments[2].StartsWith("--", StringComparison.Ordinal) ? arguments[2] : throw new CliException(ExitCodes.InvalidArguments, "Il manque « nom ».");
        return action.Name == "build" ? composers.Find(workspace, name) : composers.Store(workspace).Find(name);
    }

    /// <summary>Ce qu'une composition remplace, publie et lance ; une construction planifiée le refera sans rien demander.</summary>
    private async Task<string?> ComposeRiskAsync(CommandAction action, List<string> arguments, CancellationToken cancellationToken)
    {
        if (Composition(action, arguments) is not { } kept || action.Name == "set")
        {
            return $"Un assistant demande : {action.Description}. Une mise à jour planifiée s'en servira.";
        }

        var composition = kept.Composition;
        var risks = new List<string>();
        using var provider = host.CreateProvider();
        if (kept.State.Path is { } image)
        {
            risks.Add($"remplace {output.Show(image)}");
        }

        if (composition.Trial != CompositionTrial.None)
        {
            risks.Add(arguments.Contains("--without-trial") ? "publie sans l'essai demandé" : "essaie l'image dans une machine virtuelle de cet ordinateur");
        }

        if (arguments.Contains("--restart"))
        {
            risks.Add("abandonne la construction interrompue");
        }

        if (composition.Preset is { } preset)
        {
            risks.Add($"applique {output.Show(preset)}, publication comprise");
            var workspace = provider.GetRequiredService<Composers>().Workspace(Values(arguments, "workspace").FirstOrDefault());
            try
            {
                // L'image n'est peut-être pas encore téléchargée : ses éditions ne changent ni la publication ni les commandes.
                var prepared = await ActivatorUtilities.CreateInstance<PlanPreparer>(provider).PrepareAsync(
                    new PlanPreparationSettings { PresetPath = preset, Source = composition.Source ?? WinPath.Combine(workspace, "Images", "image.iso"), Workspace = workspace, NoOnlineUpdates = true },
                    new PlanPreparationOptions(SecretMode.Placeholder, InspectSource: false, RequireInspection: false), provider.GetRequiredService<IAnsiConsole>(), null, cancellationToken).ConfigureAwait(false);
                EnsureNothingToType([.. prepared.Secrets.Prompted, .. prepared.Plan.AllActions.OfType<HostedAction>().SelectMany(a => a.CommandSecrets).Where(s => s.Secret is { Storage: SecretStorage.Prompt, IsEmpty: false }).Select(s => s.Purpose)], arguments);
                risks.AddRange(Outside(prepared.Plan, provider));
            }
            catch (CliException)
            {
                // Une image Linux se lit avant de se planifier.
                risks.Add("étapes connues une fois l'image téléchargée");
            }
        }

        return $"Un assistant demande de refaire « {output.Show(composition.Name)} »{(risks.Count == 0 ? "." : $", ce qui :\n- {string.Join("\n- ", risks)}")}";
    }

    private async Task<ToolResult> CancelAsync(ToolCall call, CancellationToken cancellationToken)
    {
        var job = jobs.Last is { IsRunning: true } running ? running : throw new CliException(ExitCodes.InvalidArguments, "Aucune opération en cours.");
        job.Cancel();
        await job.WaitAsync(FirstWait, cancellationToken).ConfigureAwait(false);
        return new ToolResult(job.Origin, job.ToJson());
    }

    private async Task<ToolResult> CreateAsync(CommandAction action, ToolCall call, CancellationToken cancellationToken)
    {
        action.Check(call.Arguments);
        call.Required("output");
        return AssistantTools.Read(action, await host.RunAsync(action.Arguments(call.Arguments), null, cancellationToken).ConfigureAwait(false));
    }

    private async Task<ToolResult> EditAsync(ToolCall call, CancellationToken cancellationToken)
    {
        if (call.Arguments["operations"] is not JsonArray { Count: > 0 } operations)
        {
            throw new CliException(ExitCodes.InvalidArguments, "Il manque « operations ».");
        }

        while (true)
        {
            var opened = await presets.OpenAsync(call.Text("preset"), cancellationToken).ConfigureAwait(false);
            var patched = PresetPatch.Apply(opened.Preset, operations, opened.View);
            output.Add(patched.Preset);
            var before = Problems(opened.Preset);
            var result = new JsonObject
            {
                ["changes"] = Changes(patched.Changes),
                ["newProblems"] = new JsonArray([.. Problems(patched.Preset).Where(p => !before.Contains(p)).Select(p => new JsonObject { ["severity"] = p.Severity, ["code"] = p.Code, ["message"] = p.Message, ["path"] = p.Path })]),
                ["written"] = false,
            };
            if (opened.Unknown.Count > 0)
            {
                result["lost"] = new JsonArray([.. opened.Unknown.Select(p => (JsonNode)p)]);
            }

            if (call.Flag("whatIf") || patched.Changes.Count == 0)
            {
                return new ToolResult("preset", result);
            }

            await EnsureKnownAsync(call, opened, patched.SecretsAtRisk.Count == 0 ? null
                : $"change où vont des secrets :\n{string.Join('\n', patched.Changes.Where(c => patched.SecretsAtRisk.Contains(c.Path)))}", cancellationToken).ConfigureAwait(false);

            // Le fichier a changé entre sa lecture et l'écriture, par un autre appel par exemple : la modification est refaite sur le nouveau.
            if (await WriteAsync(opened, patched.Preset, call.Text("reason") is { } reason ? output.CleanQuestion(reason).Replace('\n', ' ') : "Assistant", cancellationToken).ConfigureAwait(false))
            {
                result["written"] = true;
                result["where"] = opened.Window is null ? opened.File : "NTLike";
                return new ToolResult("preset", result);
            }
        }
    }

    /// <summary>
    /// Demande avant d'écrire un fichier qui n'est pas entièrement un preset : ce que NTLike n'y connaît pas disparaîtrait ; et, une fois
    /// par fichier, s'il est peut-être ouvert dans une fenêtre qui ne répond pas.
    /// </summary>
    /// <param name="call">Appel.</param>
    /// <param name="opened">Preset lu.</param>
    /// <param name="other">Autre raison de demander.</param>
    /// <param name="cancellationToken">Annulation.</param>
    private async Task EnsureKnownAsync(ToolCall call, OpenedPreset opened, string? other, CancellationToken cancellationToken)
    {
        const int shown = 10;
        List<string> reasons = other is null ? [] : [other];
        if (opened.Unknown.Count > 0)
        {
            var more = opened.Unknown.Count - shown;
            reasons.Add($"efface ce que NTLike n'y connaît pas : {string.Join(", ", opened.Unknown.Take(shown).Select(output.Show))}{(more > 0 ? $" et {more} autres" : string.Empty)}");
        }

        var isBehindAWindow = opened.MayBeOpen && opened.File is { } file && !_behindAWindow.ContainsKey(file);
        if (isBehindAWindow)
        {
            reasons.Add("écrit le fichier sans passer par la fenêtre de NTLike, qui ne répond pas : à rouvrir s'il y est ouvert");
        }

        if (reasons.Count > 0)
        {
            var place = opened.File is null ? "le preset ouvert" : output.Show(opened.File);
            await consent.EnsureAsync(call.Request, $"Un assistant modifie {place} :\n{string.Join('\n', reasons)}", ["preset", "show", opened.File ?? "…"], opened.Bytes is { } bytes ? Convert.ToHexString(SHA256.HashData(bytes)) : PresetSerializer.Save(opened.Preset), cancellationToken).ConfigureAwait(false);
            if (isBehindAWindow)
            {
                _behindAWindow.TryAdd(opened.File!, true);
            }
        }
    }

    private static JsonArray Changes(IEnumerable<PresetDifference> changes) => new([.. changes.Select(c => new JsonObject { ["path"] = c.Path, ["text"] = c.ToString() })]);

    /// <returns>Faux si le fichier a changé depuis sa lecture : rien n'est écrit.</returns>
    private async Task<bool> WriteAsync(OpenedPreset opened, Preset preset, string name, CancellationToken cancellationToken)
    {
        if (opened.Window is null)
        {
            await edits.EnterAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                using var provider = host.CreateProvider();
                return edits.TryWrite(opened.File!, opened.Bytes!, preset, provider.GetRequiredService<PresetWriter>(), provider.GetRequiredService<PresetHistory>());
            }
            finally
            {
                edits.Leave();
            }
        }

        var answer = await PresetLink.SendAsync(new PresetLinkRequest(PresetLinkAction.Replace) { Content = PresetSerializer.Save(preset), Version = opened.Window.Version, Name = name.Length > 60 ? name[..60] : name }, opened.Pipe!, cancellationToken).ConfigureAwait(false);
        if (answer is null || answer.Error is not null)
        {
            throw new CliException(ExitCodes.InvalidArguments, answer?.Error ?? "NTLike n'a pas répondu ; rien n'a changé.");
        }

        return true;
    }

    private async Task<ToolResult> UndoAsync(ToolCall call, CancellationToken cancellationToken)
    {
        while (true)
        {
            var opened = await presets.OpenAsync(call.Text("preset"), cancellationToken).ConfigureAwait(false);
            if (opened.Window is not null)
            {
                var answer = await PresetLink.SendAsync(new PresetLinkRequest(PresetLinkAction.Undo), opened.Pipe!, cancellationToken).ConfigureAwait(false);
                return answer is { Error: null } ? new ToolResult("preset", new JsonObject { ["undone"] = true, ["where"] = "NTLike" }) : throw new CliException(ExitCodes.InvalidArguments, answer?.Error ?? "NTLike n'a pas répondu ; rien n'a changé.");
            }

            // Un fichier qui n'est pas entièrement un preset n'est pas le résultat d'une modification de la session.
            await EnsureKnownAsync(call, opened, null, cancellationToken).ConfigureAwait(false);
            await edits.EnterAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                using var provider = host.CreateProvider();
                var previous = edits.Previous(opened.File!, opened.Bytes!, opened.Preset, provider.GetRequiredService<PresetHistory>());
                output.Add(previous.Preset);
                if (!edits.TryRestore(opened.File!, opened.Bytes!, previous, provider.GetRequiredService<PresetWriter>()))
                {
                    continue;
                }

                var result = new JsonObject { ["undone"] = true, ["where"] = opened.File, ["changes"] = Changes(PresetComparison.Compare(opened.Preset, previous.Preset)) };
                if (previous.Secrets.Count > 0)
                {
                    result["secretsNotRestored"] = new JsonArray([.. previous.Secrets.Select(s => new JsonObject { ["path"] = s.Path, ["storage"] = s.Secret.Storage.ToString().ToLowerInvariant() })]);
                }

                return new ToolResult("preset", result);
            }
            finally
            {
                edits.Leave();
            }
        }
    }

    private static List<(string Severity, string? Code, string Message, string? Path)> Problems(Preset preset) =>
        [.. PresetValidator.Validate(preset).Select(i => (i.Severity.ToString().ToLowerInvariant(), (string?)i.Code, i.Message, (string?)i.Path))];

    private static JsonObject Operations() => new()
    {
        ["type"] = "array",
        ["description"] = "edit : JSON Patch (RFC 6902). « path » s'écrit unattend.localAccounts[0].name ou /unattend/localAccounts/0/name ; « - » ajoute à la fin d'une liste. Les noms et les valeurs sont dans l'action schema de l'outil preset.",
        ["items"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["op"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("add", "remove", "replace", "move", "copy", "test") },
                ["path"] = new JsonObject { ["type"] = "string" },
                ["from"] = new JsonObject { ["type"] = "string" },
                ["value"] = new JsonObject(),
            },
            ["required"] = new JsonArray("op", "path"),
        },
    };
}

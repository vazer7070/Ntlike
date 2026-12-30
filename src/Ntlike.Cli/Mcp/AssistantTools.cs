using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ntlike.Cli.Commands.Build;
using Ntlike.Cli.Commands.Catalog;
using Ntlike.Cli.Commands.Compose;
using Ntlike.Cli.Commands.Deploy;
using Ntlike.Cli.Commands.Drivers;
using Ntlike.Cli.Commands.Download;
using Ntlike.Cli.Commands.Host;
using Ntlike.Cli.Commands.Image;
using Ntlike.Cli.Commands.Languages;
using Ntlike.Cli.Commands.Online;
using Ntlike.Cli.Commands.Presets;
using Ntlike.Cli.Commands.Queue;
using Ntlike.Cli.Commands.Report;
using Ntlike.Cli.Commands.Trials;
using Ntlike.Cli.Planning;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;

namespace Ntlike.Cli.Mcp;

/// <summary>Droits de la session, donnés par la personne au lancement.</summary>
internal sealed record AssistantRights(bool AllowChanges, bool ShowNames);

/// <summary>Outils qui ne font que lire. Avec le droit de changer, <see cref="ChangeTools"/> s'y ajoute.</summary>
internal sealed class AssistantTools(CommandHost host, PresetSources presets, SafeOutput output, BackgroundJobs jobs, PersonConsent consent)
{
    /// <summary>Paramètres qui désignent un preset.</summary>
    private static readonly string[] PresetNames = ["preset", "premier", "second"];

    /// <summary>Serveurs acceptés pendant la session.</summary>
    private readonly HashSet<string> _servers = new(StringComparer.Ordinal);

    public IEnumerable<NtlikeTool> Create() =>
    [
        Of("image", "Images", "Lit une image Windows ou Linux : éditions, contenu, liens entre éléments.",
        [
            CommandAction.Of<InfoCommand>("info", "info", "image", "éditions et versions d'une source", "index"),
            CommandAction.Of<ImageInventoryCommand>("inventory", "image inventory", "image", "contenu d'une image montée ou d'une image Linux", "only", "index", "language", "path", "search"),
            CommandAction.Of<ImageSearchCommand>("search", "image search", "image", "paquets qu'une image Linux peut installer", "preset", "refresh"),
            CommandAction.Of<ImageDependenciesCommand>("dependencies", "image dependencies", "image", "ce dont un élément a besoin et ce qui a besoin de lui", "all", "preset"),
            CommandAction.Of<ImageMountedCommand>("mounted", "image mounted", "image", "images montées par DISM"),
        ]),
        Of("catalogue", "Catalogues", "Ce que NTLike sait changer : réglages, services, applications, logiciels… avec la valeur à écrire dans un preset.",
        [
            CommandAction.Of<CatalogListCommand>("list", "catalog list", "ntlike", "entrées d'un catalogue", "search", "category", "build", "distribution", "recommended"),
            CommandAction.Of<CatalogShowCommand>("show", "catalog show", "ntlike", "une entrée en entier", "distribution"),
        ],
        [
            ToolParameter.Text("document", $"documentation : {string.Join(", ", Documentation.Names)}."),
            ToolParameter.Text("section", "documentation : titre à lire ; sans lui, la liste des titres."),
        ],
            new Extra("documentation", "documentation de NTLike, titre par titre ; « search » cherche dans le texte", (call, _) => Task.FromResult(ReadDocumentation(call)))),
        Preset(),
        Single("plan", "Plan", "Étapes d'une construction, sans rien exécuter ni télécharger.", CommandAction.Of<PlanCommand>("plan", "plan", "preset", string.Empty, "source", "index", "workspace", "iso", "mounted", "in-place", "winre-per-edition", "commands", "no-online-updates")),
        Of("build", "Construction", "Suit les constructions.",
        [
            CommandAction.Of<ReportListCommand>("list", "report list", "file", "constructions de l'espace de travail, la plus récente d'abord", "workspace"),
            CommandAction.Of<QueueListCommand>("queue", "queue list", "file", "constructions à la suite, leurs résultats et leurs échecs"),
        ],
        [
            ToolParameter.Text("id", "state : opération à lire ; la dernière par défaut."),
            new ToolParameter("wait", new JsonObject { ["type"] = "integer", ["minimum"] = 0, ["maximum"] = 50, ["description"] = "state : attend la fin, au plus ce nombre de secondes." }),
        ],
            new Extra("state", "état et dernières lignes de l'opération lancée dans cette session", StateAsync)),
        Of("report", "Rapports", "Ce qu'une construction a fait, ses avertissements et la cause d'un échec.",
        [
            CommandAction.Of<ReportShowCommand>("show", "report show", "file", "un rapport ; le dernier par défaut", "workspace"),
            CommandAction.Of<ReportCompareCommand>("compare", "report compare", "file", "ce qui sépare deux constructions", "workspace"),
        ]),
        Of("fog", "FOG", "Lit le serveur FOG du preset.",
        [
            Fog<FogStatusCommand>("status", "fog status", "version, droits et état du serveur"),
            Fog<FogHostsCommand>("hosts", "fog hosts list", "hôtes", "mac", "search"),
            Fog<FogImagesCommand>("images", "fog images", "images", "search"),
            Fog<FogGroupsCommand>("groups", "fog groups", "groupes"),
            Fog<FogSnapinsCommand>("snapins", "fog snapins", "snapins"),
            Fog<FogTaskListCommand>("tasks", "fog task list", "tâches actives", "preset"),
            Fog<FogTaskShowCommand>("task", "fog task show", "une tâche", "preset"),
            Fog<FogTaskHistoryCommand>("history", "fog task history", "dernières tâches finies", "preset", "count"),
            Fog<FogTaskScheduledCommand>("scheduled", "fog task scheduled", "tâches planifiées", "preset"),
            Fog<FogModelsCommand>("models", "fog models", "modèles des postes et pilotes qui leur manquent"),
            Fog<FogMenuListCommand>("menu", "fog menu list", "menu de démarrage"),
            Fog<FogRegistrationListCommand>("registrations", "fog registration list", "postes préparés pour l'enregistrement"),
            Fog<FogReportListCommand>("reports", "fog report list", "rapports de première ouverture des postes", "preset", "only-preset", "problems"),
            Fog<FogReportShowCommand>("report", "fog report show", "rapport d'un poste", "preset"),
        ]),
        Of("downloads", "Téléchargements", "Cherche chez l'éditeur : images, mises à jour, pilotes, langues.",
        [
            Online<DownloadListCommand>("images", "download list", "images Windows et Linux à télécharger", "release", "language", "architecture", "edition", "evaluation", "versions", "families"),
            Online<UpdateListCommand>("updates", "updates list", "mises à jour d'une source", "index", "previews"),
            Online<UpdateSearchCommand>("update-search", "updates search", "catalogue Microsoft Update", "page"),
            Online<DriverPackSearchCommand>("driver-search", "drivers packs search", "packs de pilotes d'un modèle"),
            CommandAction.Of<DriverPackListCommand>("driver-packs", "drivers packs list", "file", "packs de pilotes déjà téléchargés", "workspace"),
            CommandAction.Of<LanguageListCommand>("languages", "languages list", "ntlike", "langues de Windows", "build", "windows-server"),
        ]),
        Of("host", "Windows installé", "Lit ce Windows, un autre volume ou un disque virtuel, sans rien changer.",
        [
            CommandAction.Of<HostInfoCommand>("info", "host info", "image", "version et état", "target"),
            CommandAction.Of<HostCheckCommand>("check", "host check", "image", "écarts avec un preset", "target", "users"),
            CommandAction.Of<HostUpdatesCommand>("updates", "host updates", "server", "mises à jour proposées", "with-drivers"),
            CommandAction.Of<HostUpdatesCommand>("history", "host updates", "image", "mises à jour passées et leurs échecs") with { Fixed = ["--history"] },
            CommandAction.Of<HostKeepCommand>("kept", "host keep", "image", "tâche qui maintient un preset"),
            CommandAction.Of<ToolsCommand>("tools", "tools", "ntlike", "outils trouvés sur cet ordinateur"),
        ]),
        Of("compose", "Images à jour", "Images Windows et Linux que NTLike garde à jour.",
        [
            CommandAction.Of<ComposeListCommand>("list", "compose list", "file", "compositions de l'espace de travail et leur image", "workspace"),
            CommandAction.Of<ComposeShowCommand>("show", "compose show", "file", "une composition, son image et les mises à jour qu'elle contient", "workspace"),
            Online<ComposeCheckCommand>("check", "compose check", "ce que l'éditeur a publié depuis, à télécharger, place et durée ; rien n'est construit", "workspace"),
        ]),
        Of("trial", "Essais", "Essais d'images dans une machine virtuelle.",
        [
            CommandAction.Of<TrialListCommand>("list", "trial list", "file", "essais de l'espace de travail, le plus récent d'abord", "workspace"),
            CommandAction.Of<TrialShowCommand>("show", "trial show", "file", "contrôles d'un essai ; le dernier par défaut", "workspace"),
            CommandAction.Of<TrialCompareCommand>("compare", "trial compare", "file", "ce qui sépare deux essais", "workspace"),
            CommandAction.Of<TrialHostCommand>("host", "trial host", "ntlike", "cet ordinateur peut-il faire des essais", "workspace"),
        ]),
    ];

    private static CommandAction Fog<TCommand>(string name, string path, string description, params string[] options)
        where TCommand : Spectre.Console.Cli.ICommand => CommandAction.Of<TCommand>(name, path, "server", description, options) with { IsOpenWorld = true, UsesSecrets = true };

    private static CommandAction Online<TCommand>(string name, string path, string description, params string[] options)
        where TCommand : Spectre.Console.Cli.ICommand => CommandAction.Of<TCommand>(name, path, "server", description, options) with { IsOpenWorld = true };

    private NtlikeTool Preset() => Of("preset", "Presets", "Lit, contrôle et compare un preset. Sans « preset », celui ouvert dans NTLike.",
        [
            CommandAction.Of<ValidateCommand>("validate", "validate", "preset", "problèmes d'un preset ; avec « source », de sa construction aussi", "source", "index", "strict"),
            CommandAction.Of<PresetShowCommand>("summary", "preset show", "preset", "ce que change le preset"),
            CommandAction.Of<PresetDiffCommand>("diff", "preset diff", "preset", "ce qui sépare deux presets, réglage par réglage", "parts"),
            CommandAction.Of<PresetHistoryCommand>("history", "preset history", "preset", "versions gardées ; « diff » compare l'une d'elles au preset actuel", "diff"),
            CommandAction.Of<PresetTemplatesCommand>("templates", "preset templates", "ntlike", "modèles fournis", "source"),
        ],
        [ToolParameter.Text("path", "read, schema : réglage voulu, « unattend.localAccounts » par exemple.")],
        new Extra("read", "contenu ; secrets et noms masqués", ReadAsync),
        new Extra("schema", "réglages possibles, leur type et leurs valeurs ; sans « path », les parties", (call, _) => Task.FromResult(ReadSchema(call.Text("path")))));

    private async Task<ToolResult> ReadAsync(ToolCall call, CancellationToken cancellationToken)
    {
        var opened = await presets.OpenAsync(call.Text("preset"), cancellationToken).ConfigureAwait(false);
        var path = call.Text("path");
        return new ToolResult("preset", new JsonObject
        {
            ["file"] = opened.File,
            ["openInNtlike"] = opened.Window is not null,
            ["unsaved"] = opened.IsUnsaved,
            ["path"] = path,
            ["content"] = opened.View.Read(path is null ? null : PresetPatch.ToPath(path)) ?? throw new CliException(ExitCodes.InvalidArguments, $"Rien à « {path} » : ce réglage a sa valeur de départ, ou n'existe pas (action schema)."),
        });
    }

    internal static ToolResult ReadSchema(string? path) => new("ntlike", path is null
        ? new JsonArray([.. PresetParts.All.Select(p => new JsonObject { ["path"] = p.Id, ["title"] = p.Title })])
        : PresetSchema.Of(Regex.Replace(PresetPatch.ToPath(path), @"\[[\d-]+\]", "[]")) ?? throw new CliException(ExitCodes.InvalidArguments, $"« {path} » n'existe pas dans un preset."));

    private static ToolResult ReadDocumentation(ToolCall call) => new("ntlike", call.Text("section") is { } section
        ? JsonValue.Create(Documentation.Text(call.Required("document"), section))
        : Documentation.List(call.Text("document"), call.Text("search")));

    private async Task<ToolResult> StateAsync(ToolCall call, CancellationToken cancellationToken)
    {
        var id = call.Text("id");
        var job = (id is null ? jobs.Last : jobs.Find(id)) ?? throw new CliException(ExitCodes.InvalidArguments, id is null ? "Aucune opération lancée dans cette session ; action list pour les constructions." : $"Aucune opération « {id} ».");
        if (call.Arguments["wait"] is { } wait)
        {
            await job.WaitAsync(TimeSpan.FromSeconds(Math.Clamp(wait.GetValue<int>(), 0, 50)), cancellationToken).ConfigureAwait(false);
        }

        return new ToolResult(job.Origin, job.ToJson());
    }

    /// <summary>Action faite sans commande.</summary>
    internal sealed record Extra(string Name, string Description, Func<ToolCall, CancellationToken, Task<ToolResult>> Run);

    internal NtlikeTool Of(string name, string title, string description, IReadOnlyList<CommandAction> actions, IReadOnlyList<ToolParameter>? own = null, params Extra[] extras)
    {
        var descriptions = extras.Select(e => (e.Name, e.Description)).Concat(actions.Select(a => (a.Name, a.Description))).ToList();
        ToolParameter[] parameters =
        [
            ToolParameter.Choice("action", string.Join(" ; ", descriptions.Select(d => $"{d.Name} : {d.Description}")) + ".", descriptions.Select(d => d.Name)),
            .. Merge(actions, own ?? []),
        ];
        return new NtlikeTool(name, title, description, parameters, changes: false, actions.Any(a => a.IsOpenWorld), output, (call, token) =>
        {
            var asked = call.Required("action");
            return Array.Find(extras, e => e.Name == asked) is { } extra ? extra.Run(call, token) : RunAsync(actions.First(a => a.Name == asked), call, token);
        });
    }

    private NtlikeTool Single(string name, string title, string description, CommandAction action) =>
        new(name, title, description, [.. action.ToolParameters], changes: false, action.IsOpenWorld, output, (call, token) => RunAsync(action, call, token));

    /// <summary>Un paramètre commun à plusieurs actions n'est écrit qu'une fois.</summary>
    internal static List<ToolParameter> Merge(IReadOnlyList<CommandAction> actions, IReadOnlyList<ToolParameter> others)
    {
        var all = actions.SelectMany(a => a.ToolParameters.Select(p => (Action: a.Name, Parameter: p))).GroupBy(p => p.Parameter.Name).Select(group =>
        {
            var schema = (JsonObject)group.First().Parameter.Schema.DeepClone();
            var descriptions = group.Select(p => (string?)p.Parameter.Schema["description"]).Distinct().ToList();
            schema["description"] = descriptions.Count == 1 ? descriptions[0]
                : string.Join(" ", group.GroupBy(p => (string?)p.Parameter.Schema["description"]).Select(g => $"{string.Join(", ", g.Select(p => p.Action))} : {g.Key}"));
            return new ToolParameter(group.Key, schema);
        }).ToList();
        all.AddRange(others.Where(o => !all.Exists(p => p.Name == o.Name)));
        return all;
    }

    private async Task<ToolResult> RunAsync(CommandAction action, ToolCall call, CancellationToken cancellationToken)
    {
        action.Check(call.Arguments);
        var arguments = await ArgumentsAsync(action, call.Arguments, cancellationToken).ConfigureAwait(false);
        PresetFiles.Pin(arguments);
        if (action.UsesSecrets)
        {
            await EnsureServerAsync(call, arguments, cancellationToken).ConfigureAwait(false);
        }

        var result = await host.RunAsync(arguments, null, cancellationToken).ConfigureAwait(false);
        return Read(action, result);
    }

    /// <summary>
    /// Un preset venu d'ailleurs pourrait envoyer une variable d'environnement de la personne à un serveur de son choix : elle accepte le
    /// serveur une fois par session. Le preset qu'elle a ouvert dans NTLike n'en a pas besoin.
    /// </summary>
    private async Task EnsureServerAsync(ToolCall call, List<string> arguments, CancellationToken cancellationToken)
    {
        var opened = await presets.OpenAsync(call.Text("preset"), cancellationToken).ConfigureAwait(false);
        var fog = opened.Preset.Deployment.Fog;
        var variables = PresetSecrets.Find(opened.Preset).Where(s => s.Path.StartsWith("deployment.fog.", StringComparison.Ordinal) && s.Secret.Storage == SecretStorage.Environment).Select(s => s.Secret.Data).Distinct().Order(StringComparer.Ordinal).ToList();
        var server = $"{fog.ServerUrl} : {string.Join(", ", variables)}";
        if (variables.Count == 0 || opened.Window is not null || _servers.Contains(server))
        {
            return;
        }

        await consent.EnsureAsync(call.Request, $"Un assistant demande à lire le serveur FOG {output.Show(fog.ServerUrl ?? string.Empty)}, qui recevra ces variables d'environnement : {string.Join(", ", variables.Select(v => output.Show(v ?? string.Empty)))}.", arguments, server, cancellationToken).ConfigureAwait(false);
        _servers.Add(server);
    }

    /// <summary>Ligne de commande de l'action ; les presets qu'elle lit sont connus de la sortie avant qu'elle ne parle.</summary>
    internal async Task<List<string>> ArgumentsAsync(CommandAction action, JsonObject call, CancellationToken cancellationToken)
    {
        string? folder = null;
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in PresetNames.Where(n => action.ToolParameters.Any(p => p.Name == n)))
        {
            var given = (string?)call[name];
            if (given is null ? !(name == "preset" && action.UsesOpenPreset(call)) : given == ComposeDefinitionSettings.None && action.Path is ["compose", ..])
            {
                continue;
            }

            var opened = await presets.OpenAsync(given, cancellationToken).ConfigureAwait(false);
            files[name] = presets.FileFor(opened, action.UsesSecrets, out folder);
        }

        if (action.ToolParameters.Any(p => p.Name == "rapport") || action.Path is ["compose" or "trial", ..])
        {
            KnowReports((string?)call["workspace"]);
        }

        var arguments = action.Arguments(call, files);
        if (folder is not null && action.Path is ["plan"] or ["validate"] or ["build"])
        {
            arguments.Add("--preset-dir=" + folder);
        }

        return arguments;
    }

    /// <summary>Un rapport, un essai ou une composition nomme les réglages de son preset.</summary>
    private void KnowReports(string? workspace)
    {
        using var provider = host.CreateProvider();
        var source = (ReportSource)provider.GetService(typeof(ReportSource))!;
        foreach (var file in source.List(workspace is null ? null : SafeOutput.Expand(workspace)).Select(j => j.PresetFile).Distinct().Take(20))
        {
            presets.Know(file);
        }

        foreach (var kept in ((Composers)provider.GetService(typeof(Composers))!).Store(workspace is null ? null : SafeOutput.Expand(workspace)).List().Take(20))
        {
            presets.Know(kept.Composition.Preset);
        }
    }

    internal static ToolResult Read(CommandAction action, CommandOutput result)
    {
        if (string.IsNullOrWhiteSpace(result.Output) && result.ExitCode != ExitCodes.Success)
        {
            throw new CliException(result.ExitCode, result.Errors.Trim().Length > 0 ? result.Errors.Trim() : $"Échec (code {result.ExitCode.ToString(CultureInfo.InvariantCulture)}).");
        }

        JsonNode? data;
        try
        {
            data = JsonNode.Parse(result.Output);
        }
        catch (JsonException)
        {
            data = JsonValue.Create(result.Output.Trim());
        }

        return new ToolResult(action.Origin, data) { Notes = result.Errors, ExitCode = result.ExitCode };
    }
}

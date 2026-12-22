using System.ComponentModel;
using System.Globalization;
using Ntlike.Core.Deployment.Fog;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Deploy;

/// <summary>Tâche FOG en JSON (identifiants stables en anglais, comme les autres sorties JSON).</summary>
internal sealed record FogTaskJson
{
    public int? Id { get; init; }

    public string? Name { get; init; }

    /// <summary><c>queued</c>, <c>checkedIn</c>, <c>inProgress</c>, <c>complete</c>, <c>cancelled</c>, <c>failed</c> ou <c>unknown</c>.</summary>
    public required string State { get; init; }

    public int? StateId { get; init; }

    /// <summary><c>deploy</c>, <c>capture</c>, <c>multicast</c>, <c>snapins</c> ou <c>other</c>.</summary>
    public required string Type { get; init; }

    public int? TypeId { get; init; }

    public int? HostId { get; init; }

    public string? Host { get; init; }

    public int? ImageId { get; init; }

    public string? Image { get; init; }

    public int? Percent { get; init; }

    public string? TimeElapsed { get; init; }

    public string? TimeRemaining { get; init; }

    public string? DataCopied { get; init; }

    public string? DataTotal { get; init; }

    public DateTimeOffset? CreatedAt { get; init; }

    public string? CreatedBy { get; init; }

    /// <summary>Issue de l'attente (<c>fog task wait</c>, <c>--wait</c>), absente sinon.</summary>
    public FogTaskOutcome? Outcome { get; init; }

    internal static FogTaskJson From(FogTask task, string? host = null, string? image = null, FogTaskOutcome? outcome = null) => new()
    {
        Id = task.Id,
        Name = string.IsNullOrWhiteSpace(task.Name) ? null : task.Name,
        State = StateName(task.StateId),
        StateId = task.StateId,
        Type = TypeName(task.TypeId),
        TypeId = task.TypeId,
        HostId = task.HostId,
        Host = host,
        ImageId = task.ImageId is > 0 ? task.ImageId : null,
        Image = image,
        Percent = task.Pct,
        TimeElapsed = NullIfEmpty(task.TimeElapsed),
        TimeRemaining = NullIfEmpty(task.TimeRemaining),
        DataCopied = NullIfEmpty(task.DataCopied),
        DataTotal = NullIfEmpty(task.DataTotal),
        CreatedAt = task.CreatedTime,
        CreatedBy = NullIfEmpty(task.CreatedBy),
        Outcome = outcome,
    };

    private static string? NullIfEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    private static string StateName(int? id) => id switch
    {
        FogTaskStates.Queued => "queued",
        FogTaskStates.CheckedIn => "checkedIn",
        FogTaskStates.InProgress => "inProgress",
        FogTaskStates.Complete => "complete",
        FogTaskStates.Cancelled => "cancelled",
        FogTaskStates.Failed => "failed",
        _ => "unknown",
    };

    private static string TypeName(int? id) => id switch
    {
        FogTaskTypes.Deploy or FogTaskTypes.DeployNoSnapins or FogTaskTypes.DeployDebug => "deploy",
        FogTaskTypes.Capture or FogTaskTypes.CaptureDebug => "capture",
        FogTaskTypes.Multicast => "multicast",
        FogTaskTypes.AllSnapins or FogTaskTypes.SingleSnapin => "snapins",
        _ => "other",
    };
}

/// <summary>Outils communs aux commandes de tâches : hôte désigné par son nom, son adresse MAC ou son numéro, attente, noms.</summary>
internal static class FogTasks
{
    /// <summary>Hôte par nom exact, sinon par adresse MAC, sinon par numéro.</summary>
    /// <exception cref="CliException">Aucun hôte ne correspond.</exception>
    public static async Task<FogHost> FindHostAsync(FogApiClient client, string text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        var key = text.Trim();
        var host = await client.FindHostByNameAsync(key, cancellationToken).ConfigureAwait(false);
        if (host is null && FogMacAddress.TryNormalize(key, out _))
        {
            host = await client.FindHostByMacAsync(key, cancellationToken).ConfigureAwait(false);
        }

        if (host is null && int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0)
        {
            host = await client.GetHostAsync(id, cancellationToken).ConfigureAwait(false);
        }

        return host is { Id: > 0 }
            ? host
            : throw new CliException(
                ExitCodes.RemoteServiceFailed,
                $"Aucun hôte FOG ne correspond à « {key} » (nom, adresse MAC ou numéro).",
                "Hôtes connus : ntlike fog hosts.");
    }

    /// <summary>Lecture facultative : null si le jeton n'a pas le droit de lire l'objet ou s'il n'existe plus.</summary>
    public static async Task<T?> TryGetAsync<T>(Func<Task<T?>> read)
        where T : class
    {
        try
        {
            return await read().ConfigureAwait(false);
        }
        catch (FogApiException)
        {
            return null;
        }
    }

    /// <summary>Attend la fin d'une tâche en affichant chaque changement d'état ou de pourcentage.</summary>
    /// <param name="client">Client de l'API.</param>
    /// <param name="taskId">Tâche.</param>
    /// <param name="interval">Délai entre deux interrogations.</param>
    /// <param name="timeout">Durée maximale ; null = illimitée.</param>
    /// <param name="settings">Options de connexion, répétées dans la commande d'annulation proposée après une interruption.</param>
    /// <param name="output">Reçoit l'avancement.</param>
    /// <param name="cancellationToken">Interrompt l'attente, pas la tâche.</param>
    public static async Task<FogTaskResult> WaitAsync(FogApiClient client, int taskId, TimeSpan interval, TimeSpan? timeout, FogTaskSettings settings, IAnsiConsole output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(settings);
        var progress = new ChangeReporter(output);
        try
        {
            return await client.WaitForTaskAsync(taskId, progress, interval, timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            output.WriteNote($"L'attente est interrompue ; la tâche n° {taskId} continue sur le serveur FOG.");
            output.WriteNote($"Annulation : {settings.FollowUp($"fog task cancel {taskId}")}");
            throw;
        }
    }

    /// <summary>Phrase et code de sortie d'une attente terminée.</summary>
    public static (int ExitCode, string Message) Describe(int taskId, FogTaskOutcome outcome) => outcome switch
    {
        FogTaskOutcome.Completed => (ExitCodes.Success, $"Tâche n° {taskId} terminée."),
        FogTaskOutcome.Cancelled => (ExitCodes.RemoteServiceFailed, $"la tâche n° {taskId} a été annulée."),
        FogTaskOutcome.Failed => (ExitCodes.RemoteServiceFailed, $"la tâche n° {taskId} est en échec : consultez le poste et les journaux du serveur FOG."),
        FogTaskOutcome.TimedOut => (ExitCodes.RemoteServiceFailed, $"délai d'attente écoulé ; la tâche n° {taskId} continue sur le serveur FOG."),
        _ => (ExitCodes.RemoteServiceFailed, $"la tâche FOG n° {taskId} est introuvable."),
    };

    /// <summary>Affiche l'avancement aussitôt (l'implémentation standard le reporterait sur un autre fil d'exécution).</summary>
    private sealed class ChangeReporter(IAnsiConsole output) : IProgress<FogTaskProgress>
    {
        private (string State, int? Percent)? _last;

        public void Report(FogTaskProgress value)
        {
            var current = (value.State, value.Percent);
            if (_last == current)
            {
                return;
            }

            _last = current;
            var details = new List<string>();
            if (value.Percent is > 0)
            {
                details.Add($"{value.Percent} %");
            }

            if (!string.IsNullOrWhiteSpace(value.DataCopied) && !string.IsNullOrWhiteSpace(value.DataTotal))
            {
                details.Add($"{value.DataCopied} sur {value.DataTotal}");
            }

            if (!string.IsNullOrWhiteSpace(value.TimeRemaining))
            {
                details.Add($"reste {value.TimeRemaining}");
            }

            output.WriteNote($"Tâche n° {value.TaskId} : {value.State}" + (details.Count == 0 ? string.Empty : $" ({string.Join(", ", details)})"));
        }
    }
}

/// <summary>Options d'attente d'une tâche.</summary>
internal static class FogWaitOptions
{
    public const int DefaultInterval = 10;

    public static ValidationResult Validate(int interval, int? timeout) =>
        interval is < 1 or > 3600
            ? ValidationResult.Error("--interval attend un nombre de secondes compris entre 1 et 3600.")
            : timeout is < 1
                ? ValidationResult.Error("--timeout attend un nombre de minutes positif.")
                : ValidationResult.Success();
}

/// <summary>Liste les tâches actives (en file d'attente, machine enregistrée ou en cours).</summary>
internal sealed class FogTaskListCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogCommand<FogTaskListCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogTaskSettings
    {
    }

    protected override async Task<int> RunAsync(FogConnection connection, Settings settings, CancellationToken cancellationToken)
    {
        var tasks = await connection.Client.ListActiveTasksAsync(cancellationToken).ConfigureAwait(false);
        var names = await ReadHostNamesAsync(connection.Client, tasks, cancellationToken).ConfigureAwait(false);
        string? HostName(FogTask task) => task.HostId is { } id && names.TryGetValue(id, out var name) ? name : null;
        if (settings.Json)
        {
            Console.WriteJson(tasks.Select(t => FogTaskJson.From(t, HostName(t))));
            return ExitCodes.Success;
        }

        if (tasks.Count == 0)
        {
            Console.WriteRawLine("Aucune tâche active.");
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("N°", "Hôte", "Type", "État", "Avancement", "Créée le");
        foreach (var task in tasks)
        {
            table.AddTextRow(
                task.Id?.ToString(CultureInfo.InvariantCulture),
                HostName(task) ?? (task.HostId is > 0 ? $"n° {task.HostId}" : null),
                FogLabels.TaskType(task.TypeId),
                FogTaskStates.Describe(task.StateId),
                task.Pct is > 0 ? $"{task.Pct} %" : null,
                FogLabels.Date(task.CreatedTime));
        }

        Console.WriteFull(table);
        return ExitCodes.Success;
    }

    /// <summary>Noms des hôtes des tâches ; vide si le jeton n'a pas le droit de lire les hôtes (les numéros sont alors affichés).</summary>
    private static async Task<Dictionary<int, string>> ReadHostNamesAsync(FogApiClient client, IReadOnlyList<FogTask> tasks, CancellationToken cancellationToken)
    {
        if (!tasks.Any(t => t.HostId is > 0))
        {
            return [];
        }

        try
        {
            var hosts = await ReadAllAsync(q => client.ListHostsAsync(q, cancellationToken)).ConfigureAwait(false);
            return hosts.Where(h => h.Id is not null && h.Name is not null).ToDictionary(h => h.Id!.Value, h => h.Name!);
        }
        catch (FogApiException)
        {
            return [];
        }
    }
}

/// <summary>Affiche l'état d'une tâche.</summary>
internal sealed class FogTaskShowCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogCommand<FogTaskShowCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogTaskSettings
    {
        [CommandArgument(0, "<numéro>")]
        [Description("Numéro de la tâche.")]
        public int TaskId { get; set; }

        public override ValidationResult Validate() =>
            TaskId < 1 ? ValidationResult.Error("Le numéro de tâche est un entier positif.") : base.Validate();
    }

    protected override async Task<int> RunAsync(FogConnection connection, Settings settings, CancellationToken cancellationToken)
    {
        var client = connection.Client;
        var task = await client.GetTaskAsync(settings.TaskId, cancellationToken).ConfigureAwait(false)
                   ?? throw new CliException(ExitCodes.RemoteServiceFailed, $"La tâche FOG n° {settings.TaskId} est introuvable.", $"Tâches actives : {settings.FollowUp("fog task list")}");
        var host = task.HostId is > 0 ? await FogTasks.TryGetAsync(() => client.GetHostAsync(task.HostId.Value, cancellationToken)).ConfigureAwait(false) : null;
        var image = task.ImageId is > 0 ? await FogTasks.TryGetAsync(() => client.GetImageAsync(task.ImageId.Value, cancellationToken)).ConfigureAwait(false) : null;
        if (settings.Json)
        {
            Console.WriteJson(FogTaskJson.From(task, host?.Name, image?.Name));
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreatePropertyTable();
        table.AddTextRow("Tâche", $"n° {settings.TaskId}" + (string.IsNullOrWhiteSpace(task.Name) ? string.Empty : $" — {task.Name}"));
        table.AddTextRow("Type", FogLabels.TaskType(task.TypeId));
        table.AddTextRow("État", FogTaskStates.Describe(task.StateId) + (task.Pct is > 0 ? $" ({task.Pct} %)" : string.Empty));
        if (task.HostId is > 0)
        {
            table.AddTextRow("Hôte", FogLabels.Named(host?.Name, task.HostId.Value));
        }

        if (task.ImageId is > 0)
        {
            table.AddTextRow("Image", FogLabels.Named(image?.Name, task.ImageId.Value));
        }

        AddIfAny(table, "Volume", string.IsNullOrWhiteSpace(task.DataCopied) ? null : task.DataCopied + (string.IsNullOrWhiteSpace(task.DataTotal) ? string.Empty : $" sur {task.DataTotal}"));
        AddIfAny(table, "Temps écoulé", task.TimeElapsed);
        AddIfAny(table, "Temps restant", task.TimeRemaining);
        AddIfAny(table, "Créée le", FogLabels.Date(task.CreatedTime));
        AddIfAny(table, "Créée par", task.CreatedBy);
        Console.WriteFull(table);
        return ExitCodes.Success;
    }

    private static void AddIfAny(Table table, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            table.AddTextRow(label, value);
        }
    }
}

/// <summary>Options communes à la création d'une tâche de capture ou de déploiement.</summary>
internal abstract class FogTaskCreationSettings : FogTaskSettings
{
    [CommandArgument(0, "<hôte>")]
    [Description("Hôte FOG : nom, adresse MAC ou numéro.")]
    public string HostKey { get; set; } = string.Empty;

    [CommandOption("-n|--name <NOM>")]
    [Description("Nom de la tâche dans FOG.")]
    public string? TaskName { get; set; }

    [CommandOption("--shutdown")]
    [Description("Éteint le poste à la fin de la tâche (il redémarre sinon).")]
    public bool Shutdown { get; set; }

    [CommandOption("--no-wol")]
    [Description("N'envoie pas de réveil réseau (Wake-on-LAN) au poste.")]
    public bool NoWakeOnLan { get; set; }

    [CommandOption("--wait")]
    [Description("Attend la fin de la tâche ; le code de sortie est 8 si elle échoue ou si elle est annulée.")]
    public bool Wait { get; set; }

    [CommandOption("--interval <SECONDES>")]
    [Description("Avec --wait : délai entre deux interrogations du serveur.")]
    [DefaultValue(FogWaitOptions.DefaultInterval)]
    public int Interval { get; set; } = FogWaitOptions.DefaultInterval;

    [CommandOption("--timeout <MINUTES>")]
    [Description("Avec --wait : durée maximale de l'attente (illimitée par défaut) ; la tâche continue ensuite sur le serveur.")]
    public int? Timeout { get; set; }

    [CommandOption("-y|--yes")]
    [Description("N'affiche pas la demande de confirmation. Obligatoire quand la console n'est pas interactive.")]
    public bool Yes { get; set; }

    public override ValidationResult Validate()
    {
        if (string.IsNullOrWhiteSpace(HostKey))
        {
            return ValidationResult.Error("Indiquez l'hôte FOG : nom, adresse MAC ou numéro.");
        }

        var wait = FogWaitOptions.Validate(Interval, Timeout);
        return wait.Successful ? base.Validate() : wait;
    }
}

/// <summary>Création d'une tâche : hôte et image vérifiés, confirmation, création, attente facultative.</summary>
internal abstract class FogTaskCreationCommand<TSettings>(IAnsiConsole console, ErrorConsole errors, FogConnector connector) : FogCommand<TSettings>(console, errors, connector)
    where TSettings : FogTaskCreationSettings
{
    protected override void BeforeConnection(TSettings settings) =>
        Confirmation.EnsurePossible(Prompts, settings.Yes, "Ajoutez --yes pour créer la tâche sans confirmation.");

    protected override async Task<int> RunAsync(FogConnection connection, TSettings settings, CancellationToken cancellationToken)
    {
        var client = connection.Client;
        var host = await FogTasks.FindHostAsync(client, settings.HostKey, cancellationToken).ConfigureAwait(false);
        if (!host.HasImage)
        {
            throw new CliException(ExitCodes.RemoteServiceFailed, $"L'hôte FOG « {host.Name} » n'a pas d'image associée.", "Associez-lui une image dans FOG avant de créer la tâche.");
        }

        var image = await FogTasks.TryGetAsync(() => client.GetImageAsync(host.ImageId!.Value, cancellationToken)).ConfigureAwait(false);
        var hostLabel = FogLabels.Named(host.Name, host.Id!.Value) + (host.PrimaryMac is null ? string.Empty : $", {host.PrimaryMac}");
        var imageLabel = FogLabels.Named(image?.Name ?? host.ImageName, host.ImageId!.Value);
        if (!settings.Yes)
        {
            Prompts.WriteMarkupLine($"Hôte  : {hostLabel}");
            Prompts.WriteMarkupLine($"Image : {imageLabel}");
            Prompts.WriteWarning(Consequence(host.Name ?? settings.HostKey));
            if (!await Confirmation.AskAsync(Prompts, "Créer la tâche ?", cancellationToken).ConfigureAwait(false))
            {
                Errors.WriteWarning("tâche abandonnée : rien n'a été créé.");
                return ExitCodes.Cancelled;
            }
        }

        var taskId = await CreateAsync(client, host.Id.Value, settings, cancellationToken).ConfigureAwait(false);
        if (!settings.Json)
        {
            Console.WriteMarkupLine($"[green]Tâche n° {taskId} créée[/] ({Kind}) : {hostLabel}, image {imageLabel}.");
        }

        if (!settings.Wait)
        {
            if (settings.Json)
            {
                var created = await FogTasks.TryGetAsync(() => client.GetTaskAsync(taskId, cancellationToken)).ConfigureAwait(false)
                              ?? new FogTask { Id = taskId, HostId = host.Id, ImageId = host.ImageId };
                Console.WriteJson(FogTaskJson.From(created, host.Name, image?.Name ?? host.ImageName));
            }
            else
            {
                Console.WriteNote($"Suivi : {settings.FollowUp($"fog task wait {taskId}")}");
                Console.WriteNote($"Annulation : {settings.FollowUp($"fog task cancel {taskId}")}");
            }

            return ExitCodes.Success;
        }

        var result = await FogTasks.WaitAsync(
            client,
            taskId,
            TimeSpan.FromSeconds(settings.Interval),
            settings.Timeout is { } minutes ? TimeSpan.FromMinutes(minutes) : null,
            settings,
            settings.Json ? Errors : Console,
            cancellationToken).ConfigureAwait(false);
        return FogTaskWaitCommand.Report(Console, Errors, taskId, result, settings.Json, host.Name, image?.Name ?? host.ImageName);
    }

    /// <summary>Nature de la tâche, au milieu d'une phrase.</summary>
    protected abstract string Kind { get; }

    /// <summary>Conséquence irréversible rappelée avant la confirmation.</summary>
    protected abstract string Consequence(string host);

    protected abstract Task<int> CreateAsync(FogApiClient client, int hostId, TSettings settings, CancellationToken cancellationToken);
}

/// <summary>Crée une tâche de capture : l'image de l'hôte est remplacée par le contenu de son disque.</summary>
internal sealed class FogTaskCaptureCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogTaskCreationCommand<FogTaskCaptureCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogTaskCreationSettings
    {
    }

    protected override string Kind => "capture";

    protected override string Consequence(string host) =>
        $"le contenu actuel de cette image sera remplacé par le disque de {host}, qui doit avoir été préparé avec sysprep.";

    protected override Task<int> CreateAsync(FogApiClient client, int hostId, Settings settings, CancellationToken cancellationToken) =>
        client.CreateCaptureTaskAsync(hostId, settings.TaskName, settings.Shutdown, !settings.NoWakeOnLan, cancellationToken);
}

/// <summary>Crée une tâche de déploiement : le disque de l'hôte est effacé.</summary>
internal sealed class FogTaskDeployCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogTaskCreationCommand<FogTaskDeployCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogTaskCreationSettings
    {
        [CommandOption("--no-snapins")]
        [Description("Déploie l'image sans les snapins associés à l'hôte.")]
        public bool NoSnapins { get; set; }
    }

    protected override string Kind => "déploiement";

    protected override string Consequence(string host) => $"le disque de {host} sera effacé et remplacé par cette image.";

    protected override Task<int> CreateAsync(FogApiClient client, int hostId, Settings settings, CancellationToken cancellationToken) =>
        client.CreateDeployTaskAsync(hostId, !settings.NoSnapins, settings.TaskName, settings.Shutdown, !settings.NoWakeOnLan, cancellationToken);
}

/// <summary>Annule une tâche, ou la tâche active d'un hôte.</summary>
internal sealed class FogTaskCancelCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogCommand<FogTaskCancelCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogTaskSettings
    {
        [CommandArgument(0, "[numéro]")]
        [Description("Numéro de la tâche à annuler.")]
        public int? TaskId { get; set; }

        [CommandOption("--host <HOTE>")]
        [Description("Annule la tâche active de cet hôte (nom, adresse MAC ou numéro), au lieu d'une tâche désignée par son numéro.")]
        public string? HostKey { get; set; }

        public override ValidationResult Validate()
        {
            if ((TaskId is null) == string.IsNullOrWhiteSpace(HostKey))
            {
                return ValidationResult.Error("Indiquez soit le numéro de la tâche, soit --host <HOTE>.");
            }

            return TaskId is < 1 ? ValidationResult.Error("Le numéro de tâche est un entier positif.") : base.Validate();
        }
    }

    protected override async Task<int> RunAsync(FogConnection connection, Settings settings, CancellationToken cancellationToken)
    {
        bool cancelled;
        string target;
        if (settings.TaskId is { } taskId)
        {
            target = $"la tâche n° {taskId}";
            cancelled = await connection.Client.CancelTaskAsync(taskId, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var host = await FogTasks.FindHostAsync(connection.Client, settings.HostKey!, cancellationToken).ConfigureAwait(false);
            target = $"la tâche active de l'hôte {host.Name}";
            cancelled = await connection.Client.CancelHostTaskAsync(host.Id!.Value, cancellationToken).ConfigureAwait(false);
        }

        if (settings.Json)
        {
            Console.WriteJson(new { cancelled });
        }
        else if (cancelled)
        {
            Console.WriteMarkupLine($"[green]Annulation acceptée :[/] {target}.");
        }
        else
        {
            Console.WriteNote($"Rien à annuler : {target} n'existe pas ou n'est plus active.");
        }

        return ExitCodes.Success;
    }
}

/// <summary>Attend la fin d'une tâche et traduit son issue en code de sortie.</summary>
internal sealed class FogTaskWaitCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogCommand<FogTaskWaitCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogTaskSettings
    {
        [CommandArgument(0, "<numéro>")]
        [Description("Numéro de la tâche.")]
        public int TaskId { get; set; }

        [CommandOption("--interval <SECONDES>")]
        [Description("Délai entre deux interrogations du serveur.")]
        [DefaultValue(FogWaitOptions.DefaultInterval)]
        public int Interval { get; set; } = FogWaitOptions.DefaultInterval;

        [CommandOption("--timeout <MINUTES>")]
        [Description("Durée maximale de l'attente (illimitée par défaut) ; la tâche continue ensuite sur le serveur.")]
        public int? Timeout { get; set; }

        public override ValidationResult Validate()
        {
            if (TaskId < 1)
            {
                return ValidationResult.Error("Le numéro de tâche est un entier positif.");
            }

            var wait = FogWaitOptions.Validate(Interval, Timeout);
            return wait.Successful ? base.Validate() : wait;
        }
    }

    protected override async Task<int> RunAsync(FogConnection connection, Settings settings, CancellationToken cancellationToken)
    {
        var result = await FogTasks.WaitAsync(
            connection.Client,
            settings.TaskId,
            TimeSpan.FromSeconds(settings.Interval),
            settings.Timeout is { } minutes ? TimeSpan.FromMinutes(minutes) : null,
            settings,
            settings.Json ? Errors : Console,
            cancellationToken).ConfigureAwait(false);
        return Report(Console, Errors, settings.TaskId, result, settings.Json);
    }

    /// <summary>Affiche l'issue d'une attente et retourne le code de sortie.</summary>
    internal static int Report(IAnsiConsole console, IAnsiConsole errors, int taskId, FogTaskResult result, bool json, string? host = null, string? image = null)
    {
        var (exitCode, message) = FogTasks.Describe(taskId, result.Outcome);
        if (json)
        {
            console.WriteJson(FogTaskJson.From(result.LastState ?? new FogTask { Id = taskId }, host, image, result.Outcome));
        }

        if (exitCode != ExitCodes.Success)
        {
            errors.WriteError(message);
        }
        else if (!json)
        {
            console.WriteMarkupLine($"[green]{message}[/]");
        }

        return exitCode;
    }
}

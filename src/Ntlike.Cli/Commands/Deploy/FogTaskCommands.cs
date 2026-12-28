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

    /// <summary><c>deploy</c>, <c>capture</c>, <c>multicast</c>, <c>snapins</c>, un autre nom de <see cref="FogTaskKinds"/> ou <c>other</c>.</summary>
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

    internal static string StateName(int? id) => id switch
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
        _ => FogTaskKinds.NameOf(id) ?? "other",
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
                $"Aucun hôte FOG ne correspond à « {key} » (nom, adresse MAC ou numéro).");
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
            output.WriteNote($"La tâche n° {taskId} continue. Annulation : {settings.FollowUp($"fog task cancel {taskId}")}");
            throw;
        }
    }

    /// <summary>Phrase et code de sortie d'une attente terminée.</summary>
    public static (int ExitCode, string Message) Describe(int taskId, FogTaskOutcome outcome) => outcome switch
    {
        FogTaskOutcome.Completed => (ExitCodes.Success, $"Tâche n° {taskId} terminée."),
        FogTaskOutcome.Cancelled => (ExitCodes.RemoteServiceFailed, $"la tâche n° {taskId} a été annulée."),
        FogTaskOutcome.Failed => (ExitCodes.RemoteServiceFailed, $"la tâche n° {taskId} est en échec."),
        FogTaskOutcome.TimedOut => (ExitCodes.RemoteServiceFailed, $"délai d'attente écoulé ; la tâche n° {taskId} continue."),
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
            // FOG liste deux fois un hôte à deux adresses principales.
            return hosts.Where(h => h.Id is not null && h.Name is not null).DistinctBy(h => h.Id).ToDictionary(h => h.Id!.Value, h => h.Name!);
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
                   ?? throw new CliException(ExitCodes.RemoteServiceFailed, $"La tâche FOG n° {settings.TaskId} est introuvable.");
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

/// <summary>Types de tâche de FOG, sous les noms de la ligne de commande ; un numéro est toujours accepté.</summary>
internal static class FogTaskKinds
{
    public static IReadOnlyList<(string Name, int Id)> Known { get; } =
    [
        ("deploy", FogTaskTypes.Deploy),
        ("deploy-no-snapins", FogTaskTypes.DeployNoSnapins),
        ("deploy-debug", FogTaskTypes.DeployDebug),
        ("capture", FogTaskTypes.Capture),
        ("capture-debug", FogTaskTypes.CaptureDebug),
        ("multicast", FogTaskTypes.Multicast),
        ("snapins", FogTaskTypes.AllSnapins),
        ("snapin", FogTaskTypes.SingleSnapin),
        ("wake", FogTaskTypes.WakeUp),
        ("inventory", FogTaskTypes.HardwareInventory),
        ("password-reset", FogTaskTypes.PasswordReset),
        ("wipe-fast", FogTaskTypes.FastWipe),
        ("wipe", FogTaskTypes.NormalWipe),
        ("wipe-full", FogTaskTypes.FullWipe),
        ("debug", FogTaskTypes.Debug),
        ("memtest", FogTaskTypes.Memtest),
        ("testdisk", FogTaskTypes.TestDisk),
        ("disk-surface", FogTaskTypes.DiskSurfaceTest),
        ("recover", FogTaskTypes.Recover),
        ("disk-diagnostics", FogTaskTypes.DiskDiagnostics),
        ("performance", FogTaskTypes.PerformanceTest),
        ("secureboot-enroll", FogTaskTypes.EnrollSecureBootKey),
        ("secureboot-test", FogTaskTypes.EnrollSecureBootTest),
        ("secureboot-dbx", FogTaskTypes.SecureBootDbxUpdate),
        ("firmware-inventory", FogTaskTypes.FirmwareInventory),
        ("firmware-update", FogTaskTypes.FirmwareUpdate),
        ("network-discovery", FogTaskTypes.NetworkDiscovery),
    ];

    public static int? Parse(string text) =>
        Known.FirstOrDefault(k => string.Equals(k.Name, text.Trim(), StringComparison.OrdinalIgnoreCase)) is { Name: not null } known ? known.Id : FogNames.Number(text);

    public static string? NameOf(int? id) => Known.FirstOrDefault(k => k.Id == id).Name;

    public static bool IsCapture(int id) => id is FogTaskTypes.Capture or FogTaskTypes.CaptureDebug;

    public static bool UsesImage(int id) => IsCapture(id) || id is FogTaskTypes.Deploy or FogTaskTypes.DeployNoSnapins or FogTaskTypes.DeployDebug or FogTaskTypes.Multicast;
}

/// <summary>Options communes au lancement d'une tâche.</summary>
internal abstract class FogTaskCreationSettings : FogTaskSettings
{
    [CommandOption("--image <IMAGE>")]
    [Description("Image à employer au lieu de celle de l'hôte (nom ou numéro) ; un hôte visé seul garde ensuite cette image.")]
    public string? Image { get; set; }

    [CommandOption("-n|--name <NOM>")]
    [Description("Nom de la tâche.")]
    public string? TaskName { get; set; }

    [CommandOption("--shutdown")]
    [Description("Éteint le poste à la fin.")]
    public bool Shutdown { get; set; }

    [CommandOption("--no-wol")]
    [Description("N'allume pas le poste par le réseau.")]
    public bool NoWakeOnLan { get; set; }

    [CommandOption("--at <DATE>")]
    [Description("Planifie la tâche (ex. \"2026-12-24 22:00\", heure de cet ordinateur).")]
    public string? At { get; set; }

    [CommandOption("--cron <EXPRESSION>")]
    [Description("Répète la tâche (ex. \"0 22 * * 1-5\", heure du serveur).")]
    public string? Cron { get; set; }

    [CommandOption("--wait")]
    [Description("Attend la fin ; code de sortie 8 en cas d'échec ou d'annulation.")]
    public bool Wait { get; set; }

    [CommandOption("--interval <SECONDES>")]
    [Description("Délai entre deux interrogations du serveur.")]
    [DefaultValue(FogWaitOptions.DefaultInterval)]
    public int Interval { get; set; } = FogWaitOptions.DefaultInterval;

    [CommandOption("--timeout <MINUTES>")]
    [Description("Durée maximale de l'attente ; la tâche continue ensuite.")]
    public int? Timeout { get; set; }

    [CommandOption("-y|--yes")]
    [Description("Sans confirmation.")]
    public bool Yes { get; set; }

    /// <summary>Hôte visé, ou null avec <c>--group</c>.</summary>
    internal abstract string? HostKey { get; }

    /// <summary>Groupe visé, pour les tâches qui l'acceptent.</summary>
    internal virtual string? GroupKey => null;

    internal abstract FogTaskOptions CreateOptions(int? imageId, int? snapinId);

    internal virtual string? SnapinKey => null;

    internal FogTaskSchedule? Schedule => Cron is not null ? FogTaskSchedule.Cron(Cron) : ParseDate(At) is { } date ? FogTaskSchedule.At(date) : null;

    public override ValidationResult Validate()
    {
        if (At is not null && Cron is not null)
        {
            return ValidationResult.Error("--at et --cron ne s'utilisent pas ensemble.");
        }

        if (At is not null && ParseDate(At) is null)
        {
            return ValidationResult.Error($"--at : date illisible « {At} » (ex. \"2026-12-24 22:00\").");
        }

        if (Cron is not null && FogTaskSchedule.ValidateCron(Cron) is { } problem)
        {
            return ValidationResult.Error(problem);
        }

        if (Wait && (At ?? Cron) is not null)
        {
            return ValidationResult.Error("--wait ne s'utilise pas avec une tâche planifiée.");
        }

        var wait = FogWaitOptions.Validate(Interval, Timeout);
        return wait.Successful ? base.Validate() : wait;
    }

    private static DateTimeOffset? ParseDate(string? text)
    {
        string[] formats = ["yyyy-MM-dd HH:mm", "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mmzzz", "yyyy-MM-dd'T'HH:mm:sszzz", "dd/MM/yyyy HH:mm", "HH:mm"];
        return DateTimeOffset.TryParseExact(text?.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var date) ? date : null;
    }
}

/// <summary>Options d'une tâche qui vise un hôte ou un groupe.</summary>
internal abstract class FogGroupTaskCreationSettings : FogTaskCreationSettings
{
    [CommandOption("--group <GROUPE>")]
    [Description("Vise tous les hôtes d'un groupe (nom ou numéro).")]
    public string? Group { get; set; }

    [CommandOption("--replace")]
    [Description("Avec --group : remplace les tâches en attente (sinon ces hôtes sont ignorés).")]
    public bool Replace { get; set; }

    internal override string? GroupKey => Group;

    public override ValidationResult Validate() => string.IsNullOrWhiteSpace(HostKey) == string.IsNullOrWhiteSpace(Group)
        ? ValidationResult.Error("Indiquez soit un hôte (nom, adresse MAC ou numéro), soit --group <GROUPE>.")
        : base.Validate();
}

/// <summary>Lancement d'une tâche : cible et image vérifiées, confirmation, création, attente facultative.</summary>
internal abstract class FogTaskCreationCommand<TSettings>(IAnsiConsole console, ErrorConsole errors, FogConnector connector) : FogCommand<TSettings>(console, errors, connector)
    where TSettings : FogTaskCreationSettings
{
    protected override void BeforeConnection(TSettings settings) => Confirmation.EnsurePossible(Prompts, settings.Yes, "Ajoutez --yes.");

    protected override async Task<int> RunAsync(FogConnection connection, TSettings settings, CancellationToken cancellationToken)
    {
        var client = connection.Client;
        var snapin = settings.SnapinKey is null ? null : await FogNames.SnapinAsync(client, settings.SnapinKey, cancellationToken).ConfigureAwait(false);
        var chosen = settings.Image is null ? null : await FogNames.ImageAsync(client, settings.Image, cancellationToken).ConfigureAwait(false);
        var options = settings.CreateOptions(chosen?.Id, snapin?.Id);
        var usesImage = FogTaskKinds.UsesImage(options.TaskTypeId);
        FogTaskTarget target;
        string label;
        string name;
        FogHost? host = null;
        var image = chosen;
        if (settings.GroupKey is null)
        {
            host = await FogTasks.FindHostAsync(client, settings.HostKey!, cancellationToken).ConfigureAwait(false);
            if (usesImage && chosen is null)
            {
                if (!host.HasImage)
                {
                    throw new CliException(ExitCodes.RemoteServiceFailed, $"L'hôte FOG « {host.Name} » n'a pas d'image associée.", "Ajoutez --image <IMAGE>.");
                }

                image = await FogTasks.TryGetAsync(() => client.GetImageAsync(host.ImageId!.Value, cancellationToken)).ConfigureAwait(false)
                        ?? new FogImage { Id = host.ImageId, Name = host.ImageName };
            }

            target = FogTaskTarget.Host(host.Id!.Value);
            name = host.Name ?? settings.HostKey!;
            label = FogLabels.Named(host.Name, host.Id.Value) + (host.PrimaryMac is null ? string.Empty : $", {host.PrimaryMac}");
        }
        else
        {
            var group = await FogNames.GroupAsync(client, settings.GroupKey, cancellationToken).ConfigureAwait(false);
            target = FogTaskTarget.Group(group.Id!.Value);
            name = $"tous les hôtes de {group.Name}";
            label = "groupe " + FogLabels.Named(group.Name, group.Id.Value);
        }

        if (options.Validate(target) is { Count: > 0 } problems)
        {
            throw new CliException(ExitCodes.InvalidArguments, string.Join(" ", problems));
        }

        var schedule = settings.Schedule;
        var what = FogLabels.TaskType(options.TaskTypeId) + (snapin is null ? string.Empty : $" {snapin.Name}") + (schedule is null ? string.Empty : $", {schedule}");
        var imageLabel = usesImage && image?.Id is { } imageId ? FogLabels.Named(image.Name, imageId) : null;
        var changesHost = imageLabel is not null && host is not null && host.ImageId != image!.Id;
        var where = label + (imageLabel is null ? string.Empty : $", image {imageLabel}")
            + (changesHost && host!.HasImage ? $" au lieu de {FogLabels.Named(host.ImageName, host.ImageId!.Value)}" : string.Empty);
        if (!settings.Yes)
        {
            Prompts.WriteMarkupLine($"{where}");
            if (changesHost)
            {
                Prompts.WriteWarning($"{imageLabel} devient l'image de l'hôte dans FOG.");
            }

            if (FogTaskKinds.IsCapture(options.TaskTypeId))
            {
                Prompts.WriteWarning($"le contenu de l'image {imageLabel} sera remplacé par le disque de {name}.");
            }
            else if (FogTaskTypes.ErasesDisk(options.TaskTypeId))
            {
                Prompts.WriteWarning($"le disque de {name} sera effacé.");
            }

            if (!await Confirmation.AskAsync(Prompts, $"Lancer la tâche ({what}) ?", cancellationToken).ConfigureAwait(false))
            {
                Errors.WriteWarning("rien n'a été créé.");
                return ExitCodes.Cancelled;
            }
        }

        var launch = await client.LaunchTaskAsync(target, options, schedule, cancellationToken).ConfigureAwait(false);
        if (launch.ScheduledTaskId is { } scheduled)
        {
            return ShowScheduled(settings, scheduled, options, target, what, where);
        }

        if (!settings.Json)
        {
            Console.WriteMarkupLine($"[green]{Created(launch.TaskIds)}[/] ({what}) : {where}.");
        }

        var tasks = new List<FogTaskJson>();
        var exitCode = ExitCodes.Success;
        foreach (var id in launch.TaskIds)
        {
            if (settings.Wait)
            {
                var result = await FogTasks.WaitAsync(
                    client,
                    id,
                    TimeSpan.FromSeconds(settings.Interval),
                    settings.Timeout is { } minutes ? TimeSpan.FromMinutes(minutes) : null,
                    settings,
                    settings.Json ? Errors : Console,
                    cancellationToken).ConfigureAwait(false);
                exitCode = Math.Max(exitCode, FogTaskWaitCommand.Report(Console, Errors, id, result, settings.Json));
                tasks.Add(FogTaskJson.From(result.LastState ?? new FogTask { Id = id }, host?.Name, image?.Name, result.Outcome));
            }
            else if (settings.Json)
            {
                var created = await FogTasks.TryGetAsync(() => client.GetTaskAsync(id, cancellationToken)).ConfigureAwait(false)
                              ?? new FogTask { Id = id, HostId = host?.Id, ImageId = image?.Id, TypeId = options.TaskTypeId };
                tasks.Add(FogTaskJson.From(created, host?.Name, image?.Name));
            }
        }

        if (settings.Json)
        {
            if (host is not null && tasks.Count == 1)
            {
                Console.WriteJson(tasks[0]);
            }
            else
            {
                Console.WriteJson(tasks);
            }
        }

        return exitCode;
    }

    private int ShowScheduled(TSettings settings, int id, FogTaskOptions options, FogTaskTarget target, string what, string where)
    {
        if (settings.Json)
        {
            Console.WriteJson(new FogScheduledTaskJson(id, options.Name, FogTaskKinds.NameOf(options.TaskTypeId) ?? "other", options.TaskTypeId, settings.Schedule!.ToString(), settings.Cron is not null, target.IsGroup ? null : target.Id, target.IsGroup ? target.Id : null, options.ImageId));
        }
        else
        {
            Console.WriteMarkupLine($"[green]Tâche planifiée n° {id}[/] ({what}) : {where}.");
        }

        return ExitCodes.Success;
    }

    private static string Created(IReadOnlyList<int> ids) => ids.Count switch
    {
        0 => "Demande envoyée",
        1 => $"Tâche n° {ids[0]} créée",
        _ => $"{ids.Count} tâches créées, n° {string.Join(", ", ids)}",
    };
}

/// <summary>Capture : l'image de l'hôte est remplacée par le contenu de son disque.</summary>
internal sealed class FogTaskCaptureCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogTaskCreationCommand<FogTaskCaptureCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogTaskCreationSettings
    {
        [CommandArgument(0, "<hôte>")]
        [Description("Hôte : nom, adresse MAC ou numéro.")]
        public string Host { get; set; } = string.Empty;

        internal override string? HostKey => Host;

        internal override FogTaskOptions CreateOptions(int? imageId, int? snapinId) => new()
        {
            TaskTypeId = FogTaskTypes.Capture,
            Name = TaskName,
            ImageId = imageId,
            Shutdown = Shutdown,
            Wake = !NoWakeOnLan,
        };
    }
}

/// <summary>Déploiement : le disque des postes est effacé.</summary>
internal sealed class FogTaskDeployCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogTaskCreationCommand<FogTaskDeployCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogGroupTaskCreationSettings
    {
        [CommandArgument(0, "[hôte]")]
        [Description("Hôte : nom, adresse MAC ou numéro.")]
        public string? Host { get; set; }

        [CommandOption("--no-snapins")]
        [Description("Sans les snapins.")]
        public bool NoSnapins { get; set; }

        internal override string? HostKey => Host;

        internal override FogTaskOptions CreateOptions(int? imageId, int? snapinId) => new()
        {
            TaskTypeId = NoSnapins ? FogTaskTypes.DeployNoSnapins : FogTaskTypes.Deploy,
            Name = TaskName,
            ImageId = imageId,
            Shutdown = Shutdown,
            Wake = !NoWakeOnLan,
            Conflicts = Replace ? FogGroupTaskConflicts.Replace : FogGroupTaskConflicts.Exclude,
        };
    }
}

/// <summary>Lance n'importe quelle tâche de FOG.</summary>
internal sealed class FogTaskStartCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogTaskCreationCommand<FogTaskStartCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogGroupTaskCreationSettings
    {
        [CommandArgument(0, "<type>")]
        [Description("Type de tâche : nom (deploy, inventory, wipe…) ou numéro.")]
        public string Kind { get; set; } = string.Empty;

        [CommandArgument(1, "[hôte]")]
        [Description("Hôte : nom, adresse MAC ou numéro.")]
        public string? Host { get; set; }

        [CommandOption("--snapin <SNAPIN>")]
        [Description("Snapin à exécuter (nom ou numéro).")]
        public string? Snapin { get; set; }

        [CommandOption("--stop-on-failure")]
        [Description("Arrête au premier snapin en échec.")]
        public bool StopOnFailure { get; set; }

        [CommandOption("--account <COMPTE>")]
        [Description("Compte Windows dont le mot de passe est effacé (password-reset).")]
        public string? Account { get; set; }

        [CommandOption("--debug")]
        [Description("Ouvre une console sur le poste avant l'exécution.")]
        public bool Debug { get; set; }

        [CommandOption("--split")]
        [Description("Multicast : une session par groupe de stockage.")]
        public bool Split { get; set; }

        internal override string? HostKey => Host;

        internal override string? SnapinKey => Snapin;

        internal override FogTaskOptions CreateOptions(int? imageId, int? snapinId) => new()
        {
            TaskTypeId = FogTaskKinds.Parse(Kind)!.Value,
            Name = TaskName,
            ImageId = imageId,
            Shutdown = Shutdown,
            Wake = !NoWakeOnLan,
            Debug = Debug ? true : null,
            SnapinId = snapinId,
            StopOnSnapinFailure = StopOnFailure ? true : null,
            AccountToReset = Account,
            Conflicts = Replace ? FogGroupTaskConflicts.Replace : FogGroupTaskConflicts.Exclude,
            SplitByStorageGroup = Split ? true : null,
        };

        public override ValidationResult Validate() => FogTaskKinds.Parse(Kind) is null
            ? ValidationResult.Error($"Type de tâche inconnu : « {Kind} ». Types : {string.Join(", ", FogTaskKinds.Known.Select(k => k.Name))}, ou un numéro.")
            : base.Validate();
    }
}

/// <summary>Annule une tâche : par son numéro, celles d'un hôte ou d'un groupe, une tâche planifiée, une session multicast.</summary>
internal sealed class FogTaskCancelCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogCommand<FogTaskCancelCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogTaskSettings
    {
        [CommandArgument(0, "[numéro]")]
        [Description("Numéro de la tâche.")]
        public int? TaskId { get; set; }

        [CommandOption("--host <HOTE>")]
        [Description("Tâche active de cet hôte (nom, adresse MAC ou numéro).")]
        public string? HostKey { get; set; }

        [CommandOption("--group <GROUPE>")]
        [Description("Tâches actives de ce groupe (nom ou numéro).")]
        public string? Group { get; set; }

        [CommandOption("--scheduled <NUMERO>")]
        [Description("Tâche planifiée.")]
        public int? Scheduled { get; set; }

        [CommandOption("--multicast <NUMERO>")]
        [Description("Session multicast.")]
        public int? Multicast { get; set; }

        [CommandOption("-y|--yes")]
        [Description("Sans confirmation.")]
        public bool Yes { get; set; }

        public override ValidationResult Validate()
        {
            var targets = new[] { TaskId is not null, !string.IsNullOrWhiteSpace(HostKey), !string.IsNullOrWhiteSpace(Group), Scheduled is not null, Multicast is not null }.Count(t => t);
            return targets != 1 ? ValidationResult.Error("Indiquez un numéro de tâche, --host, --group, --scheduled ou --multicast.")
                : TaskId is < 1 || Scheduled is < 1 || Multicast is < 1 ? ValidationResult.Error("Le numéro est un entier positif.")
                : base.Validate();
        }
    }

    protected override async Task<int> RunAsync(FogConnection connection, Settings settings, CancellationToken cancellationToken)
    {
        var client = connection.Client;
        var (target, cancel) = await FindAsync(client, settings, cancellationToken).ConfigureAwait(false);
        if (!settings.Yes && Prompts.Profile.Capabilities.Interactive && !await Confirmation.AskAsync(Prompts, $"Annuler {target} ?", cancellationToken).ConfigureAwait(false))
        {
            return ExitCodes.Cancelled;
        }

        var cancelled = await cancel().ConfigureAwait(false);
        if (settings.Json)
        {
            Console.WriteJson(new { cancelled });
        }
        else if (cancelled)
        {
            Console.WriteMarkupLine($"[green]Annulation acceptée[/] : {target}.");
        }
        else
        {
            Console.WriteRawLine($"Rien à annuler : {target}.");
        }

        return ExitCodes.Success;
    }

    private static async Task<(string Target, Func<Task<bool>> Cancel)> FindAsync(FogApiClient client, Settings settings, CancellationToken cancellationToken)
    {
        if (settings.TaskId is { } task)
        {
            return ($"la tâche n° {task}", () => client.CancelTaskAsync(task, cancellationToken));
        }

        if (settings.Scheduled is { } scheduled)
        {
            return ($"la tâche planifiée n° {scheduled}", () => client.CancelScheduledTaskAsync(scheduled, cancellationToken));
        }

        if (settings.Multicast is { } session)
        {
            return ($"la session multicast n° {session}", () => client.CancelMulticastSessionAsync(session, cancellationToken));
        }

        if (settings.Group is not null)
        {
            var group = await FogNames.GroupAsync(client, settings.Group, cancellationToken).ConfigureAwait(false);
            return ($"les tâches du groupe {group.Name}", () => client.CancelTasksAsync(FogTaskTarget.Group(group.Id!.Value), cancellationToken));
        }

        var host = await FogTasks.FindHostAsync(client, settings.HostKey!, cancellationToken).ConfigureAwait(false);
        return ($"la tâche de l'hôte {host.Name}", () => client.CancelTasksAsync(FogTaskTarget.Host(host.Id!.Value), cancellationToken));
    }
}

/// <summary>Tâche planifiée en JSON.</summary>
internal sealed record FogScheduledTaskJson(int? Id, string? Name, string Type, int? TypeId, string Schedule, bool Recurring, int? HostId, int? GroupId, int? ImageId);

/// <summary>Liste les tâches planifiées.</summary>
internal sealed class FogTaskScheduledCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogCommand<FogTaskScheduledCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogTaskSettings
    {
    }

    protected override async Task<int> RunAsync(FogConnection connection, Settings settings, CancellationToken cancellationToken)
    {
        var tasks = await connection.Client.ListScheduledTasksAsync(cancellationToken).ConfigureAwait(false);
        if (settings.Json)
        {
            Console.WriteJson(tasks.Select(t => new FogScheduledTaskJson(
                t.Id, t.Name, FogTaskKinds.NameOf(t.TaskTypeId) ?? "other", t.TaskTypeId, t.Schedule, t.IsRecurring, t.IsGroupTask == true ? null : t.TargetId, t.IsGroupTask == true ? t.TargetId : null, t.ImageId is > 0 ? t.ImageId : null)));
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("N°", "Nom", "Type", "Quand", "Cible");
        foreach (var task in tasks)
        {
            table.AddTextRow(
                task.Id?.ToString(CultureInfo.InvariantCulture),
                task.Name,
                task.TaskTypeId is null && task.TaskTypeName is not null ? task.TaskTypeName : FogLabels.TaskType(task.TaskTypeId),
                task.Schedule,
                $"{(task.IsGroupTask == true ? "groupe" : "hôte")} n° {task.TargetId}");
        }

        Console.WriteFull(table);
        return ExitCodes.Success;
    }
}

/// <summary>Session multicast en JSON.</summary>
internal sealed record FogMulticastSessionJson(int? Id, string? Name, int? Clients, int? Percent, string State, DateTimeOffset? StartedAt);

/// <summary>Liste les sessions multicast en cours.</summary>
internal sealed class FogTaskMulticastCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogCommand<FogTaskMulticastCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogTaskSettings
    {
    }

    protected override async Task<int> RunAsync(FogConnection connection, Settings settings, CancellationToken cancellationToken)
    {
        var sessions = await connection.Client.ListMulticastSessionsAsync(cancellationToken).ConfigureAwait(false);
        if (settings.Json)
        {
            Console.WriteJson(sessions.Select(s => new FogMulticastSessionJson(s.Id, s.Name, s.Clients, s.Percent, FogTaskJson.StateName(s.StateId), s.StartTime)));
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("N°", "Nom", "Postes", "Avancement", "État", "Début");
        foreach (var session in sessions)
        {
            table.AddTextRow(
                session.Id?.ToString(CultureInfo.InvariantCulture),
                session.Name,
                session.Clients?.ToString(CultureInfo.InvariantCulture),
                session.Percent is { } percent ? $"{percent} %" : null,
                FogTaskStates.Describe(session.StateId),
                FogLabels.Date(session.StartTime));
        }

        Console.WriteFull(table);
        return ExitCodes.Success;
    }
}

/// <summary>Changement d'état d'une tâche en JSON.</summary>
internal sealed record FogTaskHistoryJson(int? TaskId, DateTimeOffset? At, string? Host, string? Type, string? Image, string? State, string? By);

/// <summary>Derniers changements d'état des tâches.</summary>
internal sealed class FogTaskHistoryCommand(IAnsiConsole console, ErrorConsole errors, FogConnector connector)
    : FogCommand<FogTaskHistoryCommand.Settings>(console, errors, connector)
{
    internal sealed class Settings : FogTaskSettings
    {
        [CommandOption("--count <N>")]
        [Description("Nombre de lignes.")]
        [DefaultValue(50)]
        public int Count { get; set; } = 50;

        public override ValidationResult Validate() => Count is < 1 or > 5000 ? ValidationResult.Error("--count attend un nombre de 1 à 5000.") : base.Validate();
    }

    protected override async Task<int> RunAsync(FogConnection connection, Settings settings, CancellationToken cancellationToken)
    {
        var entries = await connection.Client.ListTaskHistoryAsync(settings.Count, cancellationToken).ConfigureAwait(false);
        if (settings.Json)
        {
            Console.WriteJson(entries.Select(e => new FogTaskHistoryJson(e.TaskId, e.CreatedTime, e.HostName, e.TaskTypeName, e.ImageName, e.StateName, e.CreatedBy)));
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("Date", "Tâche", "Hôte", "Type", "Image", "État");
        foreach (var entry in entries)
        {
            table.AddTextRow(
                FogLabels.Date(entry.CreatedTime),
                entry.TaskId?.ToString(CultureInfo.InvariantCulture),
                entry.HostName ?? (entry.HostId is > 0 ? $"n° {entry.HostId}" : null),
                entry.TaskTypeName,
                entry.ImageName,
                FogTaskStates.Describe(entry.StateId));
        }

        Console.WriteFull(table);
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
        [Description("Durée maximale de l'attente ; la tâche continue ensuite.")]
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
        if (settings.Json)
        {
            Console.WriteJson(FogTaskJson.From(result.LastState ?? new FogTask { Id = settings.TaskId }, outcome: result.Outcome));
        }

        return Report(Console, Errors, settings.TaskId, result, settings.Json);
    }

    /// <summary>Affiche l'issue d'une attente et retourne le code de sortie.</summary>
    internal static int Report(IAnsiConsole console, IAnsiConsole errors, int taskId, FogTaskResult result, bool json)
    {
        var (exitCode, message) = FogTasks.Describe(taskId, result.Outcome);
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

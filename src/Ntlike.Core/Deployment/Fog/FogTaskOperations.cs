using System.Globalization;
using System.Text.Json.Nodes;

namespace Ntlike.Core.Deployment.Fog;

/// <summary>Hôte ou groupe visé par une tâche.</summary>
/// <param name="Id">Identifiant de l'hôte ou du groupe.</param>
/// <param name="IsGroup">Vrai pour un groupe.</param>
public readonly record struct FogTaskTarget(int Id, bool IsGroup)
{
    public static FogTaskTarget Host(int id) => new(id, false);

    public static FogTaskTarget Group(int id) => new(id, true);
}

/// <summary>Tâche à lancer, maintenant ou plus tard, pour un hôte ou un groupe. Une valeur null laisse le choix du serveur.</summary>
public sealed class FogTaskOptions
{
    /// <summary>Type de tâche (<see cref="FogTaskTypes"/>).</summary>
    public required int TaskTypeId { get; init; }

    public string? Name { get; init; }

    /// <summary>Image de la tâche ; null = celle de chaque hôte. Pour un hôte, elle remplace la sienne (<see cref="FogApiClient.LaunchTaskAsync"/>).</summary>
    public int? ImageId { get; init; }

    /// <summary>Éteint le poste à la fin, au lieu de le redémarrer.</summary>
    public bool? Shutdown { get; init; }

    /// <summary>Allume le poste par le réseau.</summary>
    public bool? Wake { get; init; }

    /// <summary>Ouvre une console avant l'exécution (tâche immédiate).</summary>
    public bool? Debug { get; init; }

    /// <summary>Snapin à exécuter ; null = tous ceux de l'hôte quand la tâche en exécute.</summary>
    public int? SnapinId { get; init; }

    public bool? StopOnSnapinFailure { get; init; }

    /// <summary>Compte Windows dont le mot de passe est effacé (<see cref="FogTaskTypes.PasswordReset"/>).</summary>
    public string? AccountToReset { get; init; }

    /// <summary>Hôtes d'un groupe déjà occupés : laissés de côté, ou leur tâche en attente est remplacée.</summary>
    public FogGroupTaskConflicts Conflicts { get; init; } = FogGroupTaskConflicts.Exclude;

    /// <summary>Une session multicast par groupe de stockage.</summary>
    public bool? SplitByStorageGroup { get; init; }

    private bool RunsAllSnapins => SnapinId is null && TaskTypeId is FogTaskTypes.Deploy or FogTaskTypes.Multicast or FogTaskTypes.AllSnapins;

    /// <summary>Messages d'erreur (vide si la tâche peut être envoyée).</summary>
    public IReadOnlyList<string> Validate(FogTaskTarget target)
    {
        var errors = new List<string>();
        if (TaskTypeId <= 0)
        {
            errors.Add("Type de tâche FOG manquant.");
        }

        if (TaskTypeId == FogTaskTypes.Multicast && !target.IsGroup)
        {
            errors.Add("Un déploiement multicast vise un groupe.");
        }

        if (TaskTypeId is FogTaskTypes.Capture or FogTaskTypes.CaptureDebug && target.IsGroup)
        {
            errors.Add("Une capture vise un seul hôte.");
        }

        if (TaskTypeId == FogTaskTypes.SingleSnapin && SnapinId is null)
        {
            errors.Add("Choisissez le snapin à exécuter.");
        }

        if (TaskTypeId == FogTaskTypes.PasswordReset && string.IsNullOrWhiteSpace(AccountToReset))
        {
            errors.Add("Indiquez le compte Windows à réinitialiser.");
        }

        return errors;
    }

    internal JsonObject ToJson(FogTaskTarget target)
    {
        var json = new JsonObject { ["taskTypeID"] = TaskTypeId };
        FogRequestJson.Add(json, "taskName", Name);
        FogRequestJson.Add(json, "shutdown", Shutdown);
        FogRequestJson.Add(json, "wol", Wake);
        FogRequestJson.Add(json, "debug", Debug);
        FogRequestJson.Add(json, "passreset", AccountToReset);
        FogRequestJson.Add(json, "snapinAbortOnFailure", StopOnSnapinFailure);
        if (SnapinId is { } snapin)
        {
            json["deploySnapins"] = snapin;
        }
        else if (RunsAllSnapins)
        {
            json["deploySnapins"] = true;
        }

        if (target.IsGroup)
        {
            FogRequestJson.Add(json, "imageID", ImageId);
            json["conflicts"] = Conflicts == FogGroupTaskConflicts.Replace ? "replace" : "exclude";
            FogRequestJson.Add(json, "splitByStorageGroup", SplitByStorageGroup);
        }

        return json;
    }

    /// <summary>Corps de <c>POST scheduledtask</c> ; les champs <c>other1</c> à <c>other4</c> portent les options.</summary>
    internal JsonObject ToScheduledJson(FogTaskTarget target, FogTaskSchedule schedule)
    {
        var json = new JsonObject
        {
            ["name"] = Name ?? FogTaskTypes.Describe(TaskTypeId),
            ["taskTypeID"] = TaskTypeId,
            ["hostID"] = target.Id,
            ["isGroupTask"] = target.IsGroup ? "1" : "0",
            ["isActive"] = "1",
            ["shutdown"] = Shutdown == true ? "1" : "0",
            ["other1"] = StopOnSnapinFailure == true ? "1" : string.Empty,
            ["other2"] = SnapinId is { } snapin ? snapin.ToString(CultureInfo.InvariantCulture) : RunsAllSnapins ? "-1" : string.Empty,
            ["other3"] = AccountToReset ?? string.Empty,
            ["other4"] = Wake == true ? "1" : string.Empty,
        };
        FogRequestJson.Add(json, "imageID", ImageId);
        schedule.AddTo(json);
        return json;
    }
}

/// <summary>Moment d'une tâche planifiée : une date, ou une expression cron à l'heure du serveur FOG.</summary>
public sealed class FogTaskSchedule
{
    private static readonly (string Name, string Label, int Min, int Max)[] CronFields =
    [
        ("minute", "minute", 0, 59),
        ("hour", "heure", 0, 23),
        ("dayOfMonth", "jour du mois", 1, 31),
        ("month", "mois", 1, 12),
        ("dayOfWeek", "jour de la semaine", 0, 7),
    ];

    private readonly DateTimeOffset? _date;
    private readonly string[]? _cron;

    private FogTaskSchedule(DateTimeOffset? date, string[]? cron)
    {
        _date = date;
        _cron = cron;
    }

    /// <summary>Une seule exécution, à cette date.</summary>
    public static FogTaskSchedule At(DateTimeOffset date) => new(date, null);

    /// <summary>Exécution répétée (<c>minute heure jour-du-mois mois jour-de-la-semaine</c>, ex. <c>0 22 * * 1-5</c>).</summary>
    /// <exception cref="ArgumentException">Expression invalide.</exception>
    public static FogTaskSchedule Cron(string expression) => ValidateCron(expression) is { } error
        ? throw new ArgumentException(error, nameof(expression))
        : new(null, Split(expression));

    /// <summary>Message d'erreur d'une expression cron ; null si FOG l'accepte.</summary>
    public static string? ValidateCron(string? expression)
    {
        var fields = Split(expression);
        if (fields.Length != CronFields.Length)
        {
            return "Une expression cron a cinq champs : minute, heure, jour du mois, mois, jour de la semaine.";
        }

        for (var i = 0; i < fields.Length; i++)
        {
            var (_, label, min, max) = CronFields[i];
            if (!fields[i].Split(',').All(part => IsCronPart(part, min, max)))
            {
                return $"Expression cron : « {fields[i]} » ne convient pas pour le champ {label} ({min} à {max}).";
            }
        }

        return null;
    }

    public override string ToString() => _cron is not null
        ? string.Join(' ', _cron)
        : Utilities.FrenchFormat.DateAndTime(_date!.Value);

    internal void AddTo(JsonObject json)
    {
        if (_date is { } date)
        {
            json["type"] = "S";
            json["scheduleTime"] = date.ToUnixTimeSeconds();
            return;
        }

        json["type"] = "C";
        for (var i = 0; i < CronFields.Length; i++)
        {
            json[CronFields[i].Name] = _cron![i];
        }
    }

    private static string[] Split(string? expression) =>
        (expression ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static bool IsCronPart(string part, int min, int max)
    {
        var step = part.Split('/');
        if (step.Length > 2 || (step.Length == 2 && !(TryNumber(step[1], out var every) && every > 0)))
        {
            return false;
        }

        if (step[0] == "*")
        {
            return true;
        }

        var range = step[0].Split('-');
        return range.Length <= 2
            && range.All(r => TryNumber(r, out var value) && value >= min && value <= max)
            && (range.Length == 1 || int.Parse(range[0], CultureInfo.InvariantCulture) <= int.Parse(range[1], CultureInfo.InvariantCulture));
    }

    private static bool TryNumber(string text, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
}

/// <summary>Résultat d'un lancement : tâches créées, ou tâche planifiée.</summary>
/// <param name="TaskIds">Tâches créées aussitôt (une par hôte).</param>
/// <param name="ScheduledTaskId">Tâche planifiée, ou null.</param>
public sealed record FogTaskLaunch(IReadOnlyList<int> TaskIds, int? ScheduledTaskId);

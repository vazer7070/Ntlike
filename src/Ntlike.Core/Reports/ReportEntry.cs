using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ntlike.Core.Reports;

/// <summary>Ce qu'un élément est devenu.</summary>
public enum ReportStatus
{
    /// <summary>Fait, sans plus de précision.</summary>
    Done,

    Removed,

    Added,

    Changed,

    /// <summary>Gardé par une protection, alors que son retrait était demandé.</summary>
    Kept,

    /// <summary>Retiré, puis revenu avant la fin de la construction.</summary>
    Returned,

    /// <summary>Absent de l'image.</summary>
    NotFound,

    /// <summary>Refusé par DISM ou par le système : <see cref="ReportEntry.Detail"/> dit pourquoi.</summary>
    Refused,

    Failed,

    /// <summary>L'étape n'a pas été exécutée.</summary>
    NotRun,

    /// <summary>Simple information.</summary>
    Info,
}

/// <summary>Ligne d'une section du rapport de construction (<see cref="BuildReport"/>).</summary>
/// <remarks>
/// <para>Trois façons d'en ajouter une, sans rien changer au rapport :</para>
/// <list type="bullet">
/// <item>une <see cref="Planning.HostedAction"/> appelle <see cref="Planning.IHostedActionContext.Contribute"/> ;</item>
/// <item>un script (PowerShell ou bash) écrit <see cref="ToLine"/> sur sa sortie :
/// <c>##ntlike report {"section":"protections","status":"kept","name":"Windows Update"}</c> ;</item>
/// <item>un planificateur remplit <see cref="Planning.PlanStep.Report"/> : ces lignes valent si l'étape réussit, et deviennent
/// <see cref="ReportStatus.Failed"/> ou <see cref="ReportStatus.NotRun"/> sinon.</item>
/// </list>
/// Les secrets connus sont masqués dans <see cref="Name"/> et <see cref="Detail"/> ; un nom de compte n'y a pas sa place.
/// </remarks>
/// <param name="Section">Identifiant de la section (<see cref="ReportSections"/>, ou un autre).</param>
/// <param name="Status">Ce que l'élément est devenu.</param>
/// <param name="Name">Élément, tel que l'utilisateur le connaît.</param>
public sealed record ReportEntry(string Section, ReportStatus Status, string Name)
{
    /// <summary>Début de la ligne qu'un script écrit pour ajouter une <see cref="ReportEntry"/> au rapport.</summary>
    public const string LinePrefix = "##ntlike report ";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>Précision d'une ligne : version, raison d'un refus, protection concernée.</summary>
    public string? Detail { get; init; }

    /// <summary>Image concernée (« install.wim #6 — Windows 11 Pro ») ; null = celle de l'étape.</summary>
    public string? Image { get; init; }

    /// <summary>Étape qui a donné la ligne ; remplie par l'exécuteur.</summary>
    public string? StepId { get; init; }

    /// <summary>Ligne qu'un script écrit sur sa sortie.</summary>
    public string ToLine() => LinePrefix + JsonSerializer.Serialize(this, Json);

    /// <summary>Lit la ligne d'un script ; null si ce n'en est pas une, ou si elle est mal formée.</summary>
    public static ReportEntry? TryParse(string? line)
    {
        if (line is null || !line.StartsWith(LinePrefix, StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            var entry = JsonSerializer.Deserialize<ReportEntry>(line[LinePrefix.Length..], Json);
            return string.IsNullOrWhiteSpace(entry?.Section) || string.IsNullOrWhiteSpace(entry.Name) ? null : entry;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>Sections du rapport, dans leur ordre d'affichage. Une section sans ligne n'apparaît pas.</summary>
public static class ReportSections
{
    /// <summary>Applications, capacités, paquets, fichiers retirés.</summary>
    public const string Components = "components";

    /// <summary>Fonctions protégées, et ce qu'elles ont gardé.</summary>
    public const string Protections = "protections";

    public const string Updates = "updates";

    public const string Features = "features";

    /// <summary>Pilotes ajoutés ou retirés, et modèles couverts.</summary>
    public const string Drivers = "drivers";

    public const string SecureBoot = "secureBoot";

    public const string Services = "services";

    public const string Tasks = "tasks";

    public const string Settings = "settings";

    public const string Software = "software";

    public const string Files = "files";

    public const string Commands = "commands";

    public const string Deployment = "deployment";

    /// <summary>Réparations d'un Windows installé.</summary>
    public const string Repair = "repair";

    private static readonly (string Id, string Title)[] Known =
    [
        (Components, "Composants"),
        (Protections, "Protections"),
        (Updates, "Mises à jour"),
        (Features, "Fonctionnalités"),
        (Drivers, "Pilotes"),
        (SecureBoot, "Démarrage sécurisé"),
        (Services, "Services"),
        (Tasks, "Tâches planifiées"),
        (Settings, "Réglages"),
        (Software, "Logiciels"),
        (Files, "Fichiers"),
        (Commands, "Commandes"),
        (Deployment, "Déploiement"),
        (Repair, "Réparation"),
    ];

    /// <summary>Titre d'une section ; son identifiant si elle est inconnue.</summary>
    public static string Title(string id) => Known.FirstOrDefault(k => k.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).Title ?? id;

    /// <summary>Rang d'affichage ; les sections inconnues viennent à la fin.</summary>
    public static int Order(string id) => Array.FindIndex(Known, k => k.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) is >= 0 and var index ? index : Known.Length;
}

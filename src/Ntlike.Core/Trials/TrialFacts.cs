using System.Text.Json;
using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.Installed;
using Ntlike.Core.Serialization;

namespace Ntlike.Core.Trials;

/// <summary>Ce que <c>Guest.ps1</c> a lu dans la machine.</summary>
internal sealed record TrialFacts
{
    public string Name { get; init; } = string.Empty;

    /// <summary>Nom de Windows (« Microsoft Windows 11 Professionnel »).</summary>
    public string System { get; init; } = string.Empty;

    public string Edition { get; init; } = string.Empty;

    public string Version { get; init; } = string.Empty;

    public string BuildId { get; init; } = string.Empty;

    public string Installed { get; init; } = string.Empty;

    public long Size { get; init; }

    public long Free { get; init; }

    public string UserLocale { get; init; } = string.Empty;

    public string SystemLocale { get; init; } = string.Empty;

    public string TimeZone { get; init; } = string.Empty;

    public IReadOnlyList<string> Languages { get; init; } = [];

    public IReadOnlyList<TrialAccountFact> Accounts { get; init; } = [];

    public IReadOnlyList<TrialServiceFact> Services { get; init; } = [];

    /// <summary>Tous les services du registre, pilotes compris.</summary>
    public IReadOnlyList<string> ServiceNames { get; init; } = [];

    public TrialLicenseFact? License { get; init; }

    public IReadOnlyList<TrialEventFact> Events { get; init; } = [];

    public bool AutoLogonPassword { get; init; }

    public IReadOnlyList<string> AnswerFiles { get; init; } = [];

    /// <summary>Applications installées ou prêtes pour un compte.</summary>
    public IReadOnlyList<string> Applications { get; init; } = [];

    /// <summary>Étapes de post-installation faites plus d'une fois.</summary>
    public IReadOnlyList<string> Repeated { get; init; } = [];

    public int SecretsSearched { get; init; }

    public IReadOnlyList<TrialSecretFact> Secrets { get; init; } = [];

    /// <summary>JSON d'<see cref="InstalledComparison"/>.</summary>
    public string? Comparison { get; init; }

    /// <summary>JSON de <see cref="ComputerReport"/>.</summary>
    public string? Report { get; init; }

    /// <summary>Ce qui n'a pas pu être lu.</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    public static TrialFacts Parse(string json)
    {
        try
        {
            var facts = NtlikeJson.Deserialize<TrialFacts>(json) ?? throw new TrialHostException("Contrôle de la machine illisible.");

            // Windows PowerShell écrit [null] pour une liste vide qu'une fonction a rendue.
            return facts with
            {
                Languages = Clean(facts.Languages),
                Accounts = Clean(facts.Accounts),
                Services = Clean(facts.Services),
                ServiceNames = Clean(facts.ServiceNames),
                Events = Clean(facts.Events),
                AnswerFiles = Clean(facts.AnswerFiles),
                Applications = Clean(facts.Applications),
                Repeated = Clean(facts.Repeated),
                Secrets = Clean(facts.Secrets),
                Errors = Clean(facts.Errors),
            };
        }
        catch (JsonException ex)
        {
            throw new TrialHostException("Contrôle de la machine illisible.", ex.Message, ex);
        }
    }

    private static IReadOnlyList<T> Clean<T>(IReadOnlyList<T>? list)
        where T : class => [.. (list ?? []).Where(i => i is not null)];
}

internal sealed record TrialAccountFact(string Name, bool Enabled, bool Administrator);

/// <param name="Name">Nom du service.</param>
/// <param name="Start"><c>Auto</c>, <c>Manual</c>, <c>Disabled</c>…</param>
/// <param name="Running">En marche.</param>
/// <param name="Waits">Attend un événement, ou démarre en différé.</param>
/// <param name="ExitCode">Dernier code d'arrêt.</param>
internal sealed record TrialServiceFact(string Name, string Start, bool Running, bool Waits, long ExitCode);

internal sealed record TrialLicenseFact(int Status, string Name);

internal sealed record TrialEventFact(string Source, int Id, int Count, string Message);

internal sealed record TrialSecretFact(string Secret, string Place, string Form);

/// <summary>Ce que <c>Maintenance.ps1</c> a fait.</summary>
internal sealed record TrialMaintenance
{
    /// <summary>Version avant et après (<c>26200.6584</c>).</summary>
    public string Before { get; init; } = string.Empty;

    public string After { get; init; } = string.Empty;

    public IReadOnlyList<TrialMaintenancePart> Parts { get; init; } = [];

    public static TrialMaintenance Parse(string json)
    {
        try
        {
            return NtlikeJson.Deserialize<TrialMaintenance>(json) ?? new();
        }
        catch (JsonException ex)
        {
            throw new TrialHostException("Résultat de la maintenance illisible.", ex.Message, ex);
        }
    }
}

internal sealed record TrialMaintenancePart(string Name, bool Done, bool Restart, string Message, int Seconds);

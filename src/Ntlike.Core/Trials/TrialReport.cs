using System.Text.Json;
using System.Text.Json.Serialization;
using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;

namespace Ntlike.Core.Trials;

/// <summary>Programme qui fait tourner la machine virtuelle.</summary>
public enum TrialEngine
{
    HyperV,

    /// <summary>QEMU sur l'hôte Linux ; images Linux seulement.</summary>
    Qemu,
}

/// <summary>Ce que la machine reçoit.</summary>
public enum TrialMediaKind
{
    Iso,

    /// <summary>Image d'installation (.wim, .esd) appliquée à un disque.</summary>
    Wim,

    /// <summary>Disque virtuel ; la machine travaille sur une copie.</summary>
    Disk,

    /// <summary>Rien : la machine démarre sur le réseau d'un commutateur (WDS, FOG, kit réseau).</summary>
    Network,
}

/// <summary>Résultat d'un contrôle.</summary>
public enum TrialCheckState
{
    Right,

    /// <summary>À regarder ; l'essai n'échoue pas pour autant.</summary>
    Review,

    Failed,

    /// <summary>Non contrôlé ; <see cref="TrialCheck.Actual"/> dit pourquoi.</summary>
    Skipped,
}

/// <summary>Contrôle fait sur la machine.</summary>
/// <param name="Section">Groupe affiché (« Comptes »).</param>
/// <param name="Name">Ce qui est contrôlé.</param>
/// <param name="State">Résultat.</param>
public sealed record TrialCheck(string Section, string Name, TrialCheckState State)
{
    /// <summary>Attendu, quand il se dit autrement que par le nom.</summary>
    public string Expected { get; init; } = string.Empty;

    /// <summary>Constaté, ou raison d'un contrôle non fait.</summary>
    public string Actual { get; init; } = string.Empty;

    /// <summary>Lignes de journal.</summary>
    public string Detail { get; init; } = string.Empty;

    /// <summary>Écarté du résultat par <see cref="TrialOptions.IgnoredChecks"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Ignored { get; init; }

    /// <summary>Même contrôle dans un autre essai.</summary>
    [JsonIgnore]
    internal string Key => Section + "\n" + Name;
}

/// <summary>Moment de l'essai.</summary>
/// <param name="Seconds">Temps écoulé depuis le démarrage de la machine.</param>
/// <param name="Text">Ce qui s'est passé.</param>
public sealed record TrialMoment(int Seconds, string Text)
{
    /// <summary>Capture d'écran, relative au dossier du rapport.</summary>
    public string? Screen { get; init; }
}

/// <summary>Un scénario, dans sa machine.</summary>
public sealed record TrialResult
{
    public TrialScenario Scenario { get; init; }

    /// <summary>Machine virtuelle ; vide si elle n'a pas été créée.</summary>
    public string Machine { get; init; } = string.Empty;

    /// <summary>La machine et ses disques existent encore.</summary>
    public bool Kept { get; init; }

    public DateTimeOffset Started { get; init; }

    public int Seconds { get; init; }

    /// <summary>Ce que la machine contient, dit par elle.</summary>
    public string System { get; init; } = string.Empty;

    /// <summary>Comment les contrôles ont été faits : dans la machine, ou sur son disque une fois éteinte.</summary>
    public string Reading { get; init; } = string.Empty;

    public IReadOnlyList<TrialCheck> Checks { get; init; } = [];

    public IReadOnlyList<TrialMoment> Moments { get; init; } = [];

    /// <summary>Rapport de l'ordinateur, fait dans la machine.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ComputerReport? Computer { get; init; }

    [JsonIgnore]
    public TrialCheckState State => TrialReport.Worst(Checks);
}

/// <summary>Image essayée.</summary>
public sealed record TrialImage
{
    public TrialMediaKind Kind { get; init; }

    public string Path { get; init; } = string.Empty;

    public PresetSystem System { get; init; }

    /// <summary>Construction qui l'a produite ; vide si elle n'est pas connue.</summary>
    public string BuildId { get; init; } = string.Empty;

    public string Preset { get; init; } = string.Empty;

    public long Bytes { get; init; }
}

/// <summary>Machine demandée.</summary>
public sealed record TrialHardware
{
    public int MemoryMb { get; init; }

    public int Processors { get; init; }

    public int DiskSizeGb { get; init; }

    public TrialSecureBoot SecureBoot { get; init; }

    public bool Tpm { get; init; }

    /// <summary>Commutateur ; vide pour un réseau isolé.</summary>
    public string Switch { get; init; } = string.Empty;
}

/// <summary>Résultat d'un essai : ce qui va, ce qui est à regarder. Aucun secret n'y entre.</summary>
public sealed record TrialReport
{
    public const int CurrentFormat = 1;

    private const string KindName = "ntlike-trial";

    public int Format { get; init; } = CurrentFormat;

    public string Kind { get; init; } = KindName;

    /// <summary>Identifiant, comme celui d'une construction (<c>20261229-221503-4F2A9C</c>).</summary>
    public required string Id { get; init; }

    public string Version { get; init; } = Utilities.NtlikeVersion.Current;

    public DateTimeOffset Started { get; init; }

    public int Seconds { get; init; }

    public TrialEngine Engine { get; init; }

    public TrialImage Image { get; init; } = new();

    public TrialHardware Hardware { get; init; } = new();

    /// <summary>Ce que l'essai a ajouté à côté de l'image.</summary>
    public IReadOnlyList<string> Additions { get; init; } = [];

    public IReadOnlyList<TrialResult> Results { get; init; } = [];

    /// <summary>Arrêté avant la fin : par l'utilisateur, ou par une erreur.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Stopped { get; init; }

    [JsonIgnore]
    public IEnumerable<TrialCheck> Checks => Results.SelectMany(r => r.Checks);

    [JsonIgnore]
    public TrialCheckState State => Stopped is not null ? TrialCheckState.Failed : Worst(Checks);

    /// <summary>Résultat en une phrase.</summary>
    [JsonIgnore]
    public string Verdict
    {
        get
        {
            if (Stopped is not null)
            {
                return Stopped;
            }

            var failed = Checks.Count(c => c.State == TrialCheckState.Failed);
            var review = Checks.Count(c => c.State == TrialCheckState.Review);
            return (failed, review) switch
            {
                (0, 0) when Checks.Any(c => c.State == TrialCheckState.Right) => "Conforme",
                (0, 0) => "Rien n'a été contrôlé",
                (0, _) => $"Conforme, {review} point{Plural(review)} à regarder",
                _ => $"{failed} échec{Plural(failed)}" + (review > 0 ? $", {review} point{Plural(review)} à regarder" : string.Empty),
            };
        }
    }

    internal static TrialCheckState Worst(IEnumerable<TrialCheck> checks)
    {
        var states = checks.Select(c => c.State).ToHashSet();
        return states.Contains(TrialCheckState.Failed) ? TrialCheckState.Failed
            : states.Contains(TrialCheckState.Review) ? TrialCheckState.Review
            : states.Contains(TrialCheckState.Right) ? TrialCheckState.Right
            : TrialCheckState.Skipped;
    }

    /// <summary>Lit un rapport ; null si le texte n'en est pas un, ou vient d'une version plus récente.</summary>
    public static TrialReport? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return NtlikeJson.Deserialize<TrialReport>(json) is { Kind: KindName, Format: <= CurrentFormat, Id.Length: > 0 } report ? report : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public string ToJson() => NtlikeJson.Serialize(this);

    private static string Plural(int count) => count > 1 ? "s" : string.Empty;
}

/// <summary>Noms montrés.</summary>
public static class TrialText
{
    public static string Name(TrialScenario scenario) => scenario switch
    {
        TrialScenario.TwoDisks => "Deux disques",
        TrialScenario.PowerCut => "Coupure de courant",
        TrialScenario.Reinstall => "Réinstallation",
        TrialScenario.Maintenance => "Maintenance",
        _ => "Installation",
    };

    public static string Name(TrialCheckState state) => state switch
    {
        TrialCheckState.Right => "Conforme",
        TrialCheckState.Review => "À regarder",
        TrialCheckState.Failed => "Échec",
        _ => "Non contrôlé",
    };

    public static string Name(TrialEngine engine) => engine == TrialEngine.HyperV ? "Hyper-V" : "QEMU";

    public static string Duration(int seconds) => seconds < 60 ? $"{seconds} s" : seconds < 3600 ? $"{seconds / 60} min" : $"{seconds / 3600} h {seconds % 3600 / 60:00}";
}

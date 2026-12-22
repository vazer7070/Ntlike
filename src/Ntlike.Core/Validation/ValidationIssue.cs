namespace Ntlike.Core.Validation;

public enum IssueSeverity
{
    Info,
    Warning,
    Error,
}

/// <summary>Problème détecté lors de la validation d'un preset ou de la planification.</summary>
/// <param name="Severity">Gravité.</param>
/// <param name="Code">Code stable (ex. <c>NTL-DOMAIN-002</c>) pour la documentation et les tests.</param>
/// <param name="Message">Une phrase courte en français (120 caractères au plus) : ce qui ne va pas, ou l'effet à connaître.</param>
public sealed record ValidationIssue(IssueSeverity Severity, string Code, string Message)
{
    /// <summary>Chemin de la propriété concernée (ex. <c>domain.password</c>), si pertinent.</summary>
    public string? Path { get; init; }

    /// <summary>Précision ou marche à suivre, montrée à la demande (infobulle, <c>--detail</c>) ; null si le message suffit.</summary>
    public string? Detail { get; init; }

    public override string ToString() => $"[{Severity}] {Code} : {Message}" + (Path is null ? string.Empty : $" ({Path})");
}

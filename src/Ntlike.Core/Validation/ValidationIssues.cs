namespace Ntlike.Core.Validation;

/// <summary>Réunion des problèmes de la validation d'un preset et de ceux de la planification : un problème, une ligne.</summary>
public static class ValidationIssues
{
    /// <summary>Règles que la planification (clé) et la validation du preset (valeurs) vérifient toutes les deux.</summary>
    private static readonly Dictionary<string, string[]> SameRules = new(StringComparer.Ordinal)
    {
        ["NTL-COMP-008"] = ["NTL-COMP-112"],
        ["NTL-DISM-014"] = ["NTL-DISM-104"],
        ["NTL-DISM-022"] = ["NTL-MEDIA-109"],
        ["NTL-DISM-023"] = ["NTL-MEDIA-104"],
        ["NTL-DISM-025"] = ["NTL-MEDIA-103"],
        ["NTL-DISM-028"] = ["NTL-MEDIA-105"],
        ["NTL-DOM-011"] = ["NTL-DOM-124"],
        ["NTL-DOM-012"] = ["NTL-DOM-112"],
        ["NTL-DOM-013"] = ["NTL-DOM-109"],
        ["NTL-DOM-014"] = ["NTL-DOM-110"],
        ["NTL-DOM-017"] = ["NTL-DOM-115", "NTL-DOM-117"],
        ["NTL-DOM-018"] = ["NTL-DOM-114"],
        ["NTL-DOM-019"] = ["NTL-DOM-122"],
        ["NTL-DOM-025"] = ["NTL-DOM-118"],
        ["NTL-DOM-027"] = ["NTL-FOG-124"],
        ["NTL-DOM-028"] = ["NTL-DOM-119"],
        ["NTL-FILE-002"] = ["NTL-FILE-102"],
        ["NTL-FILE-003"] = ["NTL-FILE-106"],
        ["NTL-FILE-020"] = ["NTL-FILE-103"],
        ["NTL-FILE-021"] = ["NTL-FILE-103"],
        ["NTL-FILE-030"] = ["NTL-FILE-105"],
        ["NTL-FOG-005"] = ["NTL-FOG-126"],
        ["NTL-FOG-019"] = ["NTL-FOG-201"],
        ["NTL-FOG-022"] = ["NTL-FOG-116"],
        ["NTL-FOG-023"] = ["NTL-FOG-117"],
        ["NTL-FOG-026"] = ["NTL-DOM-115", "NTL-DOM-116"],
        ["NTL-FOG-027"] = ["NTL-DOM-117"],
        ["NTL-ISO-002"] = ["NTL-ISO-104"],
        ["NTL-MEDIA-022"] = ["NTL-MEDIA-122"],
        ["NTL-NET-003"] = ["NTL-NET-104"],
        ["NTL-NET-004"] = ["NTL-NET-105"],
        ["NTL-NET-005"] = ["NTL-NET-103"],
        ["NTL-POST-006"] = ["NTL-POST-107"],
        ["NTL-POST-009"] = ["NTL-POST-108"],
        ["NTL-POST-014"] = ["NTL-POST-116"],
        ["NTL-POST-018"] = ["NTL-POST-120"],
        ["NTL-POST-024"] = ["NTL-POST-113"],
        ["NTL-POST-025"] = ["NTL-POST-101", "NTL-POST-114"],
        ["NTL-POST-031"] = ["NTL-POST-112"],
        ["NTL-POST-037"] = ["NTL-POST-111"],
        ["NTL-POST-039"] = ["NTL-POST-117"],
        ["NTL-POST-053"] = ["NTL-POST-137"],
        ["NTL-REG-003"] = ["NTL-REG-108"],
        ["NTL-REG-006"] = ["NTL-REG-112"],
        ["NTL-REG-007"] = ["NTL-REG-113"],
        ["NTL-REG-016"] = ["NTL-REG-110", "NTL-REG-111"],
        ["NTL-REG-017"] = ["NTL-REG-110"],
        ["NTL-REG-018"] = ["NTL-REG-104"],
        ["NTL-REG-030"] = ["NTL-COMP-107"],
        ["NTL-REG-041"] = ["NTL-MEDIA-108"],
        ["NTL-SVC-003"] = ["NTL-SVC-104", "NTL-SVC-106"],
        ["NTL-SVC-004"] = ["NTL-SVC-105"],
        ["NTL-SVC-005"] = ["NTL-SVC-103"],
        ["NTL-UNATT-004"] = ["NTL-UNATT-103"],
        ["NTL-UNATT-010"] = ["NTL-UNATT-119"],
        ["NTL-UNATT-022"] = ["NTL-UNATT-127"],
        ["NTL-UNATT-023"] = ["NTL-UNATT-126"],
        ["NTL-UNATT-025"] = ["NTL-UNATT-133"],
        ["NTL-UNATT-027"] = ["NTL-UNATT-136"],
        ["NTL-UNATT-028"] = ["NTL-UNATT-129"],
        ["NTL-UNATT-036"] = ["NTL-UNATT-108"],
        ["NTL-UNATT-040"] = ["NTL-UNATT-110"],
        ["NTL-UNATT-041"] = ["NTL-UNATT-111"],
        ["NTL-UNATT-060"] = ["NTL-UNATT-138"],
        ["NTL-UNATT-063"] = ["NTL-UNATT-139"],
        ["NTL-UNATT-080"] = ["NTL-UNATT-143"],
        ["NTL-UNATT-081"] = ["NTL-UNATT-134"],
        ["NTL-UNATT-082"] = ["NTL-UNATT-140"],
        ["NTL-UNATT-086"] = ["NTL-UNATT-128"],
        ["NTL-UPD-004"] = ["NTL-UPD-104"],
        ["NTL-WDS-002"] = ["NTL-WDS-103"],
        ["NTL-WDS-003"] = ["NTL-WDS-104"],
        ["NTL-WDS-004"] = ["NTL-WDS-105"],
        ["NTL-WDS-005"] = ["NTL-WDS-109"],
        ["NTL-WDS-006"] = ["NTL-WDS-111"],
        ["NTL-WDS-007"] = ["NTL-WDS-114"],
        ["NTL-WDS-009"] = ["NTL-WDS-112"],
        ["NTL-WDS-015"] = ["NTL-WDS-107"],
    };

    /// <summary>Règles jumelles dont les deux codes visent des propriétés différentes du même réglage.</summary>
    private static readonly HashSet<string> AnywhereRules = new(StringComparer.Ordinal)
    {
        "NTL-COMP-008", "NTL-DOM-013", "NTL-FOG-005", "NTL-FOG-019", "NTL-FOG-026", "NTL-NET-004", "NTL-POST-009", "NTL-SVC-005",
        "NTL-UNATT-041", "NTL-UNATT-086", "NTL-WDS-006", "NTL-WDS-009",
    };

    /// <summary>
    /// Réunit les deux listes sans dire deux fois la même chose. La phrase de la validation du preset est gardée, sauf si la
    /// planification juge le problème plus grave. Une valeur que la validation refuse n'est pas signalée de nouveau par la
    /// planification : elle doit être corrigée avant tout.
    /// </summary>
    /// <param name="presetIssues">Problèmes de <c>PresetValidator</c>.</param>
    /// <param name="planIssues">Problèmes des planificateurs.</param>
    /// <param name="sameSetting">Vrai si les deux listes ne concernent qu'un réglage : leurs chemins ne sont pas comparés.</param>
    /// <returns>Problèmes du preset d'abord, dans leur ordre, puis ceux de la planification.</returns>
    public static List<ValidationIssue> Merge(IEnumerable<ValidationIssue> presetIssues, IEnumerable<ValidationIssue> planIssues, bool sameSetting = false)
    {
        ArgumentNullException.ThrowIfNull(presetIssues);
        ArgumentNullException.ThrowIfNull(planIssues);
        var known = presetIssues.ToList();
        var added = new List<ValidationIssue>();
        foreach (var issue in planIssues)
        {
            // Une même remarque revient à chaque édition traitée.
            if (added.Exists(a => a.Severity == issue.Severity && a.Code == issue.Code && a.Message == issue.Message && a.Path == issue.Path)
                || known.Exists(k => k.Severity >= issue.Severity && IsRepeated(k, issue, sameSetting)))
            {
                continue;
            }

            known.RemoveAll(k => AreTwins(k, issue, sameSetting));
            added.Add(issue);
        }

        return [.. known, .. added];
    }

    private static bool IsRepeated(ValidationIssue known, ValidationIssue issue, bool sameSetting) =>
        AreTwins(known, issue, sameSetting)
        || (known.Path is { } path && issue.Path is { } other
            && (Same(path, other)
                ? known.Severity == IssueSeverity.Error || known.Message == issue.Message
                : issue.Severity == IssueSeverity.Error && IsWithin(path, other)));

    private static bool AreTwins(ValidationIssue known, ValidationIssue issue, bool sameSetting) =>
        SameRules.TryGetValue(issue.Code, out var codes)
        && codes.Contains(known.Code, StringComparer.Ordinal)
        && (sameSetting || AnywhereRules.Contains(issue.Code) || Overlap(known.Path, issue.Path));

    private static bool Overlap(string? a, string? b) =>
        a is null || b is null ? a == b : Same(a, b) || IsWithin(a, b) || IsWithin(b, a);

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary><paramref name="path"/> est une partie (propriété ou élément) de <paramref name="parent"/>.</summary>
    private static bool IsWithin(string path, string parent) =>
        path.Length > parent.Length && path.StartsWith(parent, StringComparison.OrdinalIgnoreCase) && path[parent.Length] is ('.' or '[');
}

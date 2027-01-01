using Ntlike.Core.Files;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Unattend;

/// <summary>Codes des problèmes signalés par le module Unattend et domaine (documentés dans <c>docs/dev/modules/c-unattend-domain.md</c>).</summary>
public static class UnattendIssueCodes
{
    // ----- Fichier de réponses personnalisé -----
    public const string CustomFileMissing = "NTL-UNATT-001";
    public const string CustomFileInvalid = "NTL-UNATT-002";
    public const string CustomFileUnchecked = "NTL-UNATT-003";
    public const string CustomFileIgnoresSettings = "NTL-UNATT-004";
    public const string CustomFileWithoutWindowsPE = "NTL-UNATT-005";

    // ----- Nom de l'ordinateur -----
    public const string ComputerNameInvalid = "NTL-UNATT-010";
    public const string ComputerNameMissing = "NTL-UNATT-011";
    public const string ComputerNamePattern = "NTL-UNATT-012";
    public const string ComputerNamePrompt = "NTL-UNATT-013";

    // ----- Comptes -----
    public const string AccountNameInvalid = "NTL-UNATT-020";
    public const string AccountDuplicate = "NTL-UNATT-021";
    public const string NoAdministratorAccount = "NTL-UNATT-022";
    public const string AccountWithoutPassword = "NTL-UNATT-023";
    public const string AutoLogonUserMissing = "NTL-UNATT-024";
    public const string AutoLogonUserUnknown = "NTL-UNATT-025";
    public const string AutoLogonCount = "NTL-UNATT-026";
    public const string PlainTextPasswords = "NTL-UNATT-027";
    public const string BuiltInAdministratorWithoutPassword = "NTL-UNATT-028";
    public const string TextTooLong = "NTL-UNATT-029";

    // ----- Édition et clé de produit -----
    public const string ProductKeyInvalid = "NTL-UNATT-030";
    public const string ProductKeyEditionMismatch = "NTL-UNATT-031";
    public const string EditionNotProcessed = "NTL-UNATT-032";
    public const string EditionUnknown = "NTL-UNATT-033";
    public const string EditionSelection = "NTL-UNATT-034";
    public const string GenericKeyInserted = "NTL-UNATT-035";
    public const string EditionIndexAndName = "NTL-UNATT-036";
    public const string EditionIndexInvalid = "NTL-UNATT-037";

    // ----- Disque -----
    public const string DiskNotWiped = "NTL-UNATT-040";
    public const string DiskIdNotStable = "NTL-UNATT-041";
    public const string PartitionSizeInvalid = "NTL-UNATT-042";
    public const string PartitionSizeSmall = "NTL-UNATT-043";
    public const string RecoveryAttributes = "NTL-UNATT-044";
    public const string DiskConfigurationRecentSetup = "NTL-UNATT-045";

    /// <summary>Le client WDS n'applique pas la règle du disque.</summary>
    public const string WdsDiskRule = "NTL-UNATT-095";

    /// <summary>Un fragment décrit déjà le disque : la règle ne sert pas.</summary>
    public const string DiskRuleReplacedByFragment = "NTL-UNATT-096";

    /// <summary>Un script du fichier de réponses installe Windows sur le disque que la règle choisit.</summary>
    public const string DiskRuleScript = "NTL-UNATT-097";

    /// <summary>La règle du disque demande WinPE-StorageWMI, que le boot.wim des supports n'a pas.</summary>
    public const string DiskRuleNeedsStorage = "NTL-UNATT-098";

    /// <summary>Réglages d'un fragment windowsPE que la règle du disque n'applique pas.</summary>
    public const string DiskRuleIgnoresFragment = "NTL-UNATT-099";

    // ----- Langue, région, fuseau -----
    public const string LanguageInvalid = "NTL-UNATT-050";
    public const string LanguageUnknown = "NTL-UNATT-051";
    public const string InputLocaleInvalid = "NTL-UNATT-052";
    public const string TimeZoneUnknown = "NTL-UNATT-053";
    public const string UiLanguageNotDisplayLanguage = "NTL-UNATT-054";
    public const string UiLanguageNotInImage = "NTL-UNATT-055";

    // ----- Commandes et pilotes -----
    public const string CommandEmpty = "NTL-UNATT-060";
    public const string CommandInvalid = "NTL-UNATT-061";
    public const string CommandTooLong = "NTL-UNATT-062";
    public const string CommandWillRebootInvalid = "NTL-UNATT-063";
    public const string CommandCount = "NTL-UNATT-064";
    public const string DriverPathInvalid = "NTL-UNATT-065";

    // ----- Placement et scénarios -----
    public const string EmbeddedAndMedia = "NTL-UNATT-070";
    public const string MediaFileInOutput = "NTL-UNATT-071";
    public const string ArchitectureUnknown = "NTL-UNATT-072";
    public const string WdsNotSupported = "NTL-UNATT-073";
    public const string WdsCredentials = "NTL-UNATT-074";
    public const string WdsImage = "NTL-UNATT-075";
    public const string WdsProductKey = "NTL-UNATT-076";

    // ----- Réglages -----
    public const string CopyProfileWithoutSysprep = "NTL-UNATT-080";
    public const string BypassNetwork = "NTL-UNATT-081";
    public const string UacDisabled = "NTL-UNATT-082";
    public const string SkipRearm = "NTL-UNATT-083";
    public const string ProtectYourPcInvalid = "NTL-UNATT-084";
    public const string RemoteDesktopWithoutNla = "NTL-UNATT-085";
    public const string LocalAccountScreenShown = "NTL-UNATT-086";
    public const string InvalidCharacters = "NTL-UNATT-087";
    public const string DeviceCleanupWithoutPersist = "NTL-UNATT-088";
    public const string FragmentInvalid = "NTL-UNATT-089";

    /// <summary>Avertissement : un fichier de réponses met Windows en mode S.</summary>
    public const string SModeRequired = "NTL-UNATT-182";
}

/// <summary>
/// Vérification du nom d'ordinateur du preset, partagée par le générateur et le planificateur de la jonction (un même
/// problème n'est ainsi signalé qu'une fois).
/// </summary>
internal static class ComputerNameOption
{
    private const string Path = "unattend.computerName";

    /// <summary>
    /// Problème bloquant du nom fixe ou du modèle, ou null s'il est utilisable (ou si le mode n'en demande pas). Avec un
    /// problème, le poste garde le nom aléatoire attribué par Windows. Un texte proposé refusé n'est qu'un avertissement : la question
    /// est posée sans lui.
    /// </summary>
    public static ValidationIssue? Check(UnattendOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var name = options.ComputerName?.Trim();
        switch (options.ComputerNameMode)
        {
            case ComputerNameMode.Fixed when string.IsNullOrEmpty(name):
                return Error(UnattendIssueCodes.ComputerNameMissing, "Aucun nom d'ordinateur indiqué : un nom aléatoire est utilisé.");

            case ComputerNameMode.Fixed when ComputerNameRules.Check(name) is { } reason:
                return Error(UnattendIssueCodes.ComputerNameInvalid, $"Nom {ShortText.Quote(name, 20)} refusé : {reason}. Un nom aléatoire est utilisé.");

            case ComputerNameMode.Pattern when UnattendValidation.CheckComputerNamePattern(name) is { } reason:
                return Error(UnattendIssueCodes.ComputerNameInvalid, $"Modèle de nom refusé : {reason}. Un nom aléatoire est utilisé.");

            case ComputerNameMode.Prompt when !string.IsNullOrEmpty(name) && name != "*" && UnattendValidation.CheckProposedName(name) is { } reason:
                return new ValidationIssue(IssueSeverity.Warning, UnattendIssueCodes.ComputerNameInvalid, $"Nom proposé ignoré : {reason}.") { Path = Path };

            default:
                return null;
        }
    }

    private static ValidationIssue Error(string code, string message) => new(IssueSeverity.Error, code, message) { Path = Path };
}

/// <summary>Collecte des problèmes sans doublon (l'égalité des enregistrements <see cref="ValidationIssue"/> sert de clé).</summary>
internal sealed class IssueSink
{
    private readonly List<ValidationIssue> _issues = new();
    private readonly HashSet<ValidationIssue> _seen = new();

    public IReadOnlyList<ValidationIssue> Issues => _issues;

    public bool HasErrors => _issues.Any(i => i.Severity == IssueSeverity.Error);

    public void Add(ValidationIssue issue)
    {
        issue = ShortText.Fit(issue);
        if (_seen.Add(issue))
        {
            _issues.Add(issue);
        }
    }

    public void AddRange(IEnumerable<ValidationIssue> issues)
    {
        foreach (var issue in issues)
        {
            Add(issue);
        }
    }

    public void Error(string code, string message, string? path = null, string? detail = null) =>
        Add(new ValidationIssue(IssueSeverity.Error, code, message) { Path = path, Detail = detail });

    public void Warn(string code, string message, string? path = null, string? detail = null) =>
        Add(new ValidationIssue(IssueSeverity.Warning, code, message) { Path = path, Detail = detail });

    public void Info(string code, string message, string? path = null, string? detail = null) =>
        Add(new ValidationIssue(IssueSeverity.Info, code, message) { Path = path, Detail = detail });
}

/// <summary>Ajout de problèmes au contexte de planification sans doublon (planificateurs appelés pour chaque édition).</summary>
internal static class PlanIssues
{
    public static void AddOnce(PlanContext context, ValidationIssue issue)
    {
        issue = ShortText.Fit(issue);
        if (!context.Issues.Contains(issue))
        {
            context.Issues.Add(issue);
        }
    }

    public static void AddOnce(PlanContext context, IEnumerable<ValidationIssue> issues)
    {
        foreach (var issue in issues)
        {
            AddOnce(context, issue);
        }
    }

    public static void AddOnce(PlanContext context, IssueSeverity severity, string code, string message, string? path = null, string? detail = null) =>
        AddOnce(context, new ValidationIssue(severity, code, message) { Path = path, Detail = detail });
}

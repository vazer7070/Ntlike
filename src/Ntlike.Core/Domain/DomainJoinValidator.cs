using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Domain;

/// <summary>Codes des problèmes de jonction au domaine (documentés dans <c>docs/dev/modules/c-unattend-domain.md</c>).</summary>
public static class DomainIssueCodes
{
    public const string DomainMissing = "NTL-DOM-001";
    public const string DomainInvalid = "NTL-DOM-002";
    public const string UsernameMissing = "NTL-DOM-003";
    public const string UsernameInvalid = "NTL-DOM-004";
    public const string PasswordMissing = "NTL-DOM-005";
    public const string OrganizationalUnitInvalid = "NTL-DOM-006";
    public const string BlobFileNotConfigured = "NTL-DOM-007";
    public const string BlobFileNotFound = "NTL-DOM-008";
    public const string BlobUnreadable = "NTL-DOM-009";
    public const string BlobInvalid = "NTL-DOM-010";
    public const string BlobComputerName = "NTL-DOM-011";
    public const string BlobSingleMachine = "NTL-DOM-012";
    public const string AnswerFileRequired = "NTL-DOM-013";
    public const string CredentialsInAnswerFile = "NTL-DOM-014";
    public const string WorkgroupInvalid = "NTL-DOM-015";
    public const string OrganizationalUnitDomainMismatch = "NTL-DOM-016";
    public const string FogClient = "NTL-DOM-017";
    public const string RetrySettings = "NTL-DOM-018";
    public const string PostSetupJoin = "NTL-DOM-019";
    public const string PatternWithUnattendJoin = "NTL-DOM-020";
    public const string OrganizationalUnitIgnored = "NTL-DOM-021";
    public const string FogCredentialsIgnored = "NTL-DOM-022";
    public const string UnsecureJoin = "NTL-DOM-023";
    public const string WorkgroupIgnoresDomain = "NTL-DOM-024";
    public const string LocalAdministratorsIgnored = "NTL-DOM-025";
    public const string BlobNotProvided = "NTL-DOM-026";
    public const string FogComputerName = "NTL-DOM-027";
    public const string LocalAdministratorInvalid = "NTL-DOM-028";
    public const string CustomAnswerFile = "NTL-DOM-029";
    public const string CredentialDomainInvalid = "NTL-DOM-030";
    public const string RequestOdj = "NTL-DOM-031";
    public const string WorkgroupPostSetup = "NTL-DOM-032";
    public const string BlobInputsUnavailable = "NTL-DOM-033";
    public const string BlobEncoding = "NTL-DOM-034";
    public const string RebootNotRequested = "NTL-DOM-035";
    public const string ModeUnknown = "NTL-DOM-036";
    public const string JoinMoved = "NTL-DOM-037";
    public const string AccountNotChecked = "NTL-DOM-038";
}

/// <summary>Compte ou groupe du domaine (<c>DOMAINE\Nom</c>, <c>nom@domaine</c> ou <c>Nom</c>).</summary>
/// <param name="Domain">Domaine (NetBIOS ou DNS).</param>
/// <param name="Name">Nom du compte ou du groupe.</param>
public sealed record DomainAccountName(string Domain, string Name)
{
    /// <summary>Forme <c>DOMAINE\Nom</c>.</summary>
    public override string ToString() => $@"{Domain}\{Name}";

    /// <summary>
    /// Analyse une entrée de <see cref="DomainJoinOptions.LocalAdministrators"/> : <c>DOMAINE\Nom</c>, <c>nom@domaine</c>,
    /// ou <c>Nom</c> (domaine par défaut). Retourne null si l'entrée est invalide.
    /// </summary>
    public static DomainAccountName? TryParse(string? value, string? defaultDomain)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl))
        {
            return null;
        }

        var text = value.Trim();
        string? domain;
        string name;
        var slash = text.IndexOf('\\');
        var at = text.IndexOf('@');
        if (slash >= 0)
        {
            if (slash != text.LastIndexOf('\\') || at >= 0)
            {
                return null;
            }

            domain = text[..slash].Trim();
            name = text[(slash + 1)..].Trim();
        }
        else if (at >= 0)
        {
            if (at != text.LastIndexOf('@'))
            {
                return null;
            }

            name = text[..at].Trim();
            domain = text[(at + 1)..].Trim();
        }
        else
        {
            name = text;
            domain = defaultDomain?.Trim();
        }

        if (string.IsNullOrEmpty(domain) || string.IsNullOrEmpty(name)
            || name.IndexOfAny(ForbiddenCharacters) >= 0 || domain.IndexOfAny(ForbiddenCharacters) >= 0)
        {
            return null;
        }

        return new DomainAccountName(domain, name);
    }

    private static readonly char[] ForbiddenCharacters = ['"', '/', '\\', '[', ']', ':', ';', '|', '=', ',', '+', '*', '?', '<', '>', '@'];
}

/// <summary>
/// Validation de la configuration de jonction (<see cref="DomainJoinOptions"/>) selon le mode, indépendamment des fichiers
/// d'entrée : utilisée par <see cref="DomainPlanner"/>, par le générateur de fichiers de réponses et par l'interface.
/// </summary>
public static class DomainJoinValidator
{
    /// <summary>Problèmes de la configuration (vide si le mode est <see cref="DomainJoinMode.None"/>).</summary>
    /// <param name="domain">Configuration de jonction.</param>
    /// <param name="unattend">Options du fichier de réponses (nom de l'ordinateur), facultatives.</param>
    public static IReadOnlyList<ValidationIssue> Validate(DomainJoinOptions domain, UnattendOptions? unattend = null)
    {
        ArgumentNullException.ThrowIfNull(domain);
        var issues = new List<ValidationIssue>();
        void Add(IssueSeverity severity, string code, string message, string? path) =>
            issues.Add(new ValidationIssue(severity, code, message) { Path = path });
        void Explain(IssueSeverity severity, string code, string message, string detail, string? path) =>
            issues.Add(new ValidationIssue(severity, code, message) { Path = path, Detail = detail });

        var nameMode = unattend?.ComputerNameMode ?? ComputerNameMode.Random;
        switch (domain.Mode)
        {
            case DomainJoinMode.None:
                return issues;

            case DomainJoinMode.Workgroup:
                if (UnattendValidation.CheckWorkgroupName(domain.Workgroup) is { } workgroupError)
                {
                    Explain(IssueSeverity.Error, DomainIssueCodes.WorkgroupInvalid, "Le nom du groupe de travail est invalide.", Sentence(workgroupError), "domain.workgroup");
                }

                if (!string.IsNullOrWhiteSpace(domain.Domain) || !string.IsNullOrWhiteSpace(domain.Username) || domain.Password is not null
                    || !string.IsNullOrWhiteSpace(domain.OfflineBlobFile))
                {
                    Add(IssueSeverity.Info, DomainIssueCodes.WorkgroupIgnoresDomain, "Mode groupe de travail : les paramètres de domaine sont ignorés.", "domain.mode");
                }

                break;

            case DomainJoinMode.Unattend:
                ValidateDomainAndOu(domain, issues);
                if (domain.UnsecureJoin)
                {
                    Add(
                        IssueSeverity.Info,
                        DomainIssueCodes.UnsecureJoin,
                        "Jonction sans identifiants : le compte de cet ordinateur doit déjà exister dans l'annuaire.",
                        "domain.unsecureJoin");
                }
                else
                {
                    ValidateCredentials(domain, issues);
                    Explain(
                        IssueSeverity.Warning,
                        DomainIssueCodes.CredentialsInAnswerFile,
                        "Le mot de passe du compte de jonction est en clair dans le fichier de réponses.",
                        "Utilisez un compte limité à la jonction. Windows l'efface de sa copie et la post-installation supprime les fichiers de réponses.",
                        "domain.password");
                }

                if (nameMode == ComputerNameMode.Prompt && domain.UnsecureJoin)
                {
                    Explain(
                        IssueSeverity.Warning,
                        DomainIssueCodes.PatternWithUnattendJoin,
                        "L'ordinateur rejoint le domaine sous un nom aléatoire : le nom saisi n'est pas appliqué.",
                        "Le compte pré-créé ne permet pas la jonction après l'installation : préférez un nom fixe ou un compte de jonction.",
                        "unattend.computerNameMode");
                }
                else if (nameMode == ComputerNameMode.Pattern)
                {
                    Explain(
                        IssueSeverity.Warning,
                        DomainIssueCodes.PatternWithUnattendJoin,
                        "L'ordinateur rejoint le domaine sous un nom aléatoire : le modèle de nom n'est pas appliqué.",
                        "Renommer un membre du domaine exige des identifiants du domaine : préférez un nom fixe ou la jonction après l'installation.",
                        "unattend.computerNameMode");
                }

                break;

            case DomainJoinMode.OfflineBlob:
                if (string.IsNullOrWhiteSpace(domain.OfflineBlobFile))
                {
                    Explain(
                        IssueSeverity.Error,
                        DomainIssueCodes.BlobFileNotConfigured,
                        "Jonction hors ligne : indiquez le fichier de blob.",
                        "Il est créé par djoin /provision /savefile sur une machine du domaine.",
                        "domain.offlineBlobFile");
                }

                if (!string.IsNullOrWhiteSpace(domain.OrganizationalUnit))
                {
                    Explain(
                        IssueSeverity.Warning,
                        DomainIssueCodes.OrganizationalUnitIgnored,
                        "Jonction hors ligne : l'unité d'organisation est ignorée.",
                        "Elle se choisit à la création du blob (djoin /provision /machineou).",
                        "domain.organizationalUnit");
                }

                Add(
                    IssueSeverity.Warning,
                    DomainIssueCodes.BlobSingleMachine,
                    "Un blob correspond à un seul compte ordinateur : l'image produite ne convient qu'à un poste.",
                    "domain.offlineBlobFile");
                if (nameMode != ComputerNameMode.Fixed)
                {
                    Explain(
                        IssueSeverity.Warning,
                        DomainIssueCodes.BlobComputerName,
                        "Jonction hors ligne : le nom de l'ordinateur doit être celui du blob, en nom fixe.",
                        "Ce nom est celui donné à djoin /provision /machine.",
                        "unattend.computerNameMode");
                }

                break;

            case DomainJoinMode.PostSetup:
                ValidateDomainAndOu(domain, issues);
                ValidateCredentials(domain, issues);
                if (domain.RetryCount < 1 || domain.RetryCount > 100)
                {
                    Add(IssueSeverity.Warning, DomainIssueCodes.RetrySettings, "Tentatives de jonction : la valeur est ramenée entre 1 et 100.", "domain.retryCount");
                }

                if (domain.RetryDelaySeconds < 0 || domain.RetryDelaySeconds > 3600)
                {
                    Add(IssueSeverity.Warning, DomainIssueCodes.RetrySettings, "Délai entre deux tentatives : la valeur est ramenée entre 0 et 3600 secondes.", "domain.retryDelaySeconds");
                }

                Explain(
                    IssueSeverity.Info,
                    DomainIssueCodes.PostSetupJoin,
                    "Le mot de passe du compte de jonction est placé dans la post-installation, puis supprimé du poste.",
                    "Le contrôleur de domaine doit être joignable pendant SetupComplete.",
                    "domain.password");
                break;

            case DomainJoinMode.FogClient:
                Explain(
                    IssueSeverity.Info,
                    DomainIssueCodes.FogClient,
                    "Jonction par le client FOG : renseignez Active Directory sur l'hôte dans FOG.",
                    "Aucun identifiant n'est placé dans l'image.",
                    "domain.mode");
                if (!string.IsNullOrWhiteSpace(domain.Username) || domain.Password is not null)
                {
                    Add(
                        IssueSeverity.Warning,
                        DomainIssueCodes.FogCredentialsIgnored,
                        "Jonction par le client FOG : le compte et le mot de passe du preset sont ignorés.",
                        "domain.username");
                }

                if (nameMode != ComputerNameMode.Random)
                {
                    Add(
                        IssueSeverity.Info,
                        DomainIssueCodes.FogComputerName,
                        "Jonction par le client FOG : FOG impose le nom de l'hôte, un nom aléatoire suffit.",
                        "unattend.computerNameMode");
                }

                break;
        }

        if (domain.LocalAdministrators.Count > 0)
        {
            if (domain.Mode is DomainJoinMode.Unattend or DomainJoinMode.OfflineBlob or DomainJoinMode.PostSetup)
            {
                for (var i = 0; i < domain.LocalAdministrators.Count; i++)
                {
                    if (DomainAccountName.TryParse(domain.LocalAdministrators[i], domain.Domain ?? "DOMAINE") is null)
                    {
                        Explain(
                            IssueSeverity.Warning,
                            DomainIssueCodes.LocalAdministratorInvalid,
                            $"Administrateur local invalide, ignoré : « {domain.LocalAdministrators[i]} ».",
                            "Formes acceptées : DOMAINE\\Nom, nom@domaine ou Nom.",
                            $"domain.localAdministrators[{i}]");
                    }
                }
            }
            else
            {
                Explain(
                    IssueSeverity.Warning,
                    DomainIssueCodes.LocalAdministratorsIgnored,
                    "Sans jonction faite par NTLike, les administrateurs locaux du domaine ne sont pas ajoutés.",
                    "Ils le sont avec une jonction par le fichier de réponses, hors ligne ou après l'installation.",
                    "domain.localAdministrators");
            }
        }

        return issues;
    }

    /// <summary>Nombre de tentatives de jonction effectif (1 à 100).</summary>
    public static int EffectiveRetryCount(DomainJoinOptions domain) => Math.Clamp(domain.RetryCount, 1, 100);

    /// <summary>Délai effectif entre deux tentatives (0 à 3600 secondes).</summary>
    public static int EffectiveRetryDelaySeconds(DomainJoinOptions domain) => Math.Clamp(domain.RetryDelaySeconds, 0, 3600);

    /// <summary>Domaine du compte de jonction : <see cref="DomainJoinOptions.CredentialDomain"/> s'il est renseigné, sinon le domaine joint.</summary>
    public static string? CredentialDomain(DomainJoinOptions domain) =>
        string.IsNullOrWhiteSpace(domain.CredentialDomain) ? domain.Domain?.Trim() : domain.CredentialDomain.Trim();

    /// <summary>Explication d'un contrôle (<see cref="UnattendValidation"/>) écrite comme une phrase.</summary>
    private static string Sentence(string text) => char.ToUpperInvariant(text[0]) + text[1..] + ".";

    private static void ValidateDomainAndOu(DomainJoinOptions domain, List<ValidationIssue> issues)
    {
        void Add(IssueSeverity severity, string code, string message, string? path, string? detail = null) =>
            issues.Add(new ValidationIssue(severity, code, message) { Path = path, Detail = detail });

        if (string.IsNullOrWhiteSpace(domain.Domain))
        {
            Add(IssueSeverity.Error, DomainIssueCodes.DomainMissing, "Jonction au domaine : le nom DNS du domaine est obligatoire.", "domain.domain");
        }
        else if (UnattendValidation.CheckDomainName(domain.Domain.Trim()) is { } domainError)
        {
            Add(IssueSeverity.Error, DomainIssueCodes.DomainInvalid, "Le domaine n'est pas un nom DNS valide.", "domain.domain", Sentence(domainError));
        }

        if (string.IsNullOrWhiteSpace(domain.OrganizationalUnit))
        {
            return;
        }

        var ou = domain.OrganizationalUnit.Trim();
        if (UnattendValidation.CheckOrganizationalUnit(ou) is { } ouError)
        {
            Add(IssueSeverity.Error, DomainIssueCodes.OrganizationalUnitInvalid, "Le chemin de l'unité d'organisation est invalide.", "domain.organizationalUnit", Sentence(ouError));
        }
        else if (!string.IsNullOrWhiteSpace(domain.Domain)
            && UnattendValidation.DomainFromDistinguishedName(ou) is { } ouDomain
            && !string.Equals(ouDomain, domain.Domain.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            Add(
                IssueSeverity.Warning,
                DomainIssueCodes.OrganizationalUnitDomainMismatch,
                $"L'unité d'organisation est dans « {ouDomain} », pas dans le domaine joint « {domain.Domain.Trim()} ».",
                "domain.organizationalUnit");
        }
    }

    private static void ValidateCredentials(DomainJoinOptions domain, List<ValidationIssue> issues)
    {
        void Add(IssueSeverity severity, string code, string message, string? path, string? detail = null) =>
            issues.Add(new ValidationIssue(severity, code, message) { Path = path, Detail = detail });

        if (string.IsNullOrWhiteSpace(domain.Username))
        {
            Add(IssueSeverity.Error, DomainIssueCodes.UsernameMissing, "Jonction au domaine : le compte de jonction est obligatoire.", "domain.username");
        }
        else if (UnattendValidation.CheckJoinUsername(domain.Username) is { } userError)
        {
            Add(IssueSeverity.Error, DomainIssueCodes.UsernameInvalid, "Le nom du compte de jonction est invalide.", "domain.username", Sentence(userError));
        }

        if (domain.Password is null || domain.Password.IsEmpty)
        {
            Add(IssueSeverity.Error, DomainIssueCodes.PasswordMissing, "Jonction au domaine : le mot de passe du compte de jonction est obligatoire.", "domain.password");
        }

        if (!string.IsNullOrWhiteSpace(domain.CredentialDomain)
            && UnattendValidation.CheckDomainName(domain.CredentialDomain.Trim()) is not null)
        {
            Add(
                IssueSeverity.Error,
                DomainIssueCodes.CredentialDomainInvalid,
                "Domaine du compte de jonction invalide : indiquez un nom NetBIOS (CORP) ou DNS (corp.contoso.local).",
                "domain.credentialDomain");
        }
    }
}

using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Domain;

/// <summary>Codes des problèmes de jonction au domaine (documentés dans <c>docs/dev/modules/c-unattend-domain.md</c>).</summary>
internal static class DomainIssueCodes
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

        var nameMode = unattend?.ComputerNameMode ?? ComputerNameMode.Random;
        switch (domain.Mode)
        {
            case DomainJoinMode.None:
                return issues;

            case DomainJoinMode.Workgroup:
                if (UnattendValidation.CheckWorkgroupName(domain.Workgroup) is { } workgroupError)
                {
                    Add(IssueSeverity.Error, DomainIssueCodes.WorkgroupInvalid, $"Groupe de travail invalide : {workgroupError}.", "domain.workgroup");
                }

                if (!string.IsNullOrWhiteSpace(domain.Domain) || !string.IsNullOrWhiteSpace(domain.Username) || domain.Password is not null
                    || !string.IsNullOrWhiteSpace(domain.OfflineBlobFile))
                {
                    Add(IssueSeverity.Info, DomainIssueCodes.WorkgroupIgnoresDomain, "Mode groupe de travail : les paramètres de domaine sont ignorés.", "domain.mode");
                }

                break;

            case DomainJoinMode.Unattend:
                ValidateDomainAndOu(domain, Add);
                if (domain.UnsecureJoin)
                {
                    Add(
                        IssueSeverity.Info,
                        DomainIssueCodes.UnsecureJoin,
                        "Jonction sans identifiants (UnsecureJoin) : le compte ordinateur doit être pré-créé dans l'annuaire pour ce nom d'ordinateur.",
                        "domain.unsecureJoin");
                }
                else
                {
                    ValidateCredentials(domain, Add);
                    Add(
                        IssueSeverity.Warning,
                        DomainIssueCodes.CredentialsInAnswerFile,
                        "Jonction par le fichier de réponses : le mot de passe du compte de jonction y figure en clair (il n'est jamais masqué). "
                        + "Utilisez un compte limité à la jonction ; le programme d'installation l'efface de sa copie et le nettoyage de post-installation supprime les fichiers de réponses.",
                        "domain.password");
                }

                if (nameMode == ComputerNameMode.Pattern)
                {
                    Add(
                        IssueSeverity.Warning,
                        DomainIssueCodes.PatternWithUnattendJoin,
                        "Modèle de nom avec une jonction par le fichier de réponses : l'ordinateur rejoint le domaine sous un nom aléatoire et n'est pas renommé "
                        + "ensuite (renommer un membre du domaine exige des identifiants du domaine). Préférez un nom fixe ou la jonction après l'installation (PostSetup).",
                        "unattend.computerNameMode");
                }

                break;

            case DomainJoinMode.OfflineBlob:
                if (string.IsNullOrWhiteSpace(domain.OfflineBlobFile))
                {
                    Add(
                        IssueSeverity.Error,
                        DomainIssueCodes.BlobFileNotConfigured,
                        "Jonction hors ligne : aucun fichier de blob n'est indiqué (fichier produit par djoin /provision /savefile).",
                        "domain.offlineBlobFile");
                }

                if (!string.IsNullOrWhiteSpace(domain.OrganizationalUnit))
                {
                    Add(
                        IssueSeverity.Warning,
                        DomainIssueCodes.OrganizationalUnitIgnored,
                        "Jonction hors ligne : l'unité d'organisation est ignorée ; elle se choisit à la création du blob (djoin /provision /machineou).",
                        "domain.organizationalUnit");
                }

                Add(
                    IssueSeverity.Warning,
                    DomainIssueCodes.BlobSingleMachine,
                    "Un blob de jonction hors ligne correspond à un seul compte ordinateur : l'image ou le support produit ne convient qu'à un seul poste.",
                    "domain.offlineBlobFile");
                if (nameMode != ComputerNameMode.Fixed)
                {
                    Add(
                        IssueSeverity.Warning,
                        DomainIssueCodes.BlobComputerName,
                        "Jonction hors ligne : le compte ordinateur est celui du blob (djoin /provision /machine) ; indiquez ce nom en mode « nom fixe ».",
                        "unattend.computerNameMode");
                }

                break;

            case DomainJoinMode.PostSetup:
                ValidateDomainAndOu(domain, Add);
                ValidateCredentials(domain, Add);
                if (domain.RetryCount < 1 || domain.RetryCount > 100)
                {
                    Add(IssueSeverity.Warning, DomainIssueCodes.RetrySettings, "Le nombre de tentatives de jonction doit être compris entre 1 et 100 : la valeur est ramenée dans cet intervalle.", "domain.retryCount");
                }

                if (domain.RetryDelaySeconds < 0 || domain.RetryDelaySeconds > 3600)
                {
                    Add(IssueSeverity.Warning, DomainIssueCodes.RetrySettings, "Le délai entre deux tentatives doit être compris entre 0 et 3600 secondes : la valeur est ramenée dans cet intervalle.", "domain.retryDelaySeconds");
                }

                Add(
                    IssueSeverity.Info,
                    DomainIssueCodes.PostSetupJoin,
                    "Jonction après l'installation (SetupComplete) : le mot de passe du compte de jonction est inscrit dans le script de post-installation, "
                    + "marqué sensible et supprimé du poste à la fin de la post-installation. Le contrôleur de domaine doit être joignable.",
                    "domain.password");
                break;

            case DomainJoinMode.FogClient:
                Add(
                    IssueSeverity.Info,
                    DomainIssueCodes.FogClient,
                    "Jonction déléguée au client FOG : renseignez les paramètres Active Directory de l'hôte dans FOG ; aucun identifiant n'est placé dans l'image.",
                    "domain.mode");
                if (!string.IsNullOrWhiteSpace(domain.Username) || domain.Password is not null)
                {
                    Add(
                        IssueSeverity.Warning,
                        DomainIssueCodes.FogCredentialsIgnored,
                        "Jonction par le client FOG : le compte et le mot de passe du preset sont ignorés (FOG utilise les paramètres AD de l'hôte).",
                        "domain.username");
                }

                if (nameMode != ComputerNameMode.Random)
                {
                    Add(
                        IssueSeverity.Info,
                        DomainIssueCodes.FogComputerName,
                        "Jonction par le client FOG : FOG impose le nom de l'hôte ; un nom aléatoire (*) suffit dans le fichier de réponses.",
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
                        Add(
                            IssueSeverity.Warning,
                            DomainIssueCodes.LocalAdministratorInvalid,
                            $"Administrateur local du domaine ignoré : « {domain.LocalAdministrators[i]} » n'a pas la forme DOMAINE\\Nom, nom@domaine ou Nom.",
                            $"domain.localAdministrators[{i}]");
                    }
                }
            }
            else
            {
                Add(
                    IssueSeverity.Warning,
                    DomainIssueCodes.LocalAdministratorsIgnored,
                    "Les administrateurs locaux du domaine ne sont ajoutés qu'avec une jonction Unattend, hors ligne ou après l'installation.",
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

    private static void ValidateDomainAndOu(DomainJoinOptions domain, Action<IssueSeverity, string, string, string?> add)
    {
        if (string.IsNullOrWhiteSpace(domain.Domain))
        {
            add(IssueSeverity.Error, DomainIssueCodes.DomainMissing, "Jonction au domaine : le nom DNS du domaine est obligatoire.", "domain.domain");
        }
        else if (UnattendValidation.CheckDomainName(domain.Domain.Trim()) is { } domainError)
        {
            add(IssueSeverity.Error, DomainIssueCodes.DomainInvalid, $"Domaine invalide : {domainError}.", "domain.domain");
        }

        if (string.IsNullOrWhiteSpace(domain.OrganizationalUnit))
        {
            return;
        }

        var ou = domain.OrganizationalUnit.Trim();
        if (UnattendValidation.CheckOrganizationalUnit(ou) is { } ouError)
        {
            add(IssueSeverity.Error, DomainIssueCodes.OrganizationalUnitInvalid, $"Unité d'organisation invalide : {ouError}.", "domain.organizationalUnit");
        }
        else if (!string.IsNullOrWhiteSpace(domain.Domain)
            && UnattendValidation.DomainFromDistinguishedName(ou) is { } ouDomain
            && !string.Equals(ouDomain, domain.Domain.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            add(
                IssueSeverity.Warning,
                DomainIssueCodes.OrganizationalUnitDomainMismatch,
                $"L'unité d'organisation désigne le domaine « {ouDomain} », différent du domaine joint « {domain.Domain.Trim()} ».",
                "domain.organizationalUnit");
        }
    }

    private static void ValidateCredentials(DomainJoinOptions domain, Action<IssueSeverity, string, string, string?> add)
    {
        if (string.IsNullOrWhiteSpace(domain.Username))
        {
            add(IssueSeverity.Error, DomainIssueCodes.UsernameMissing, "Jonction au domaine : le compte de jonction est obligatoire.", "domain.username");
        }
        else if (UnattendValidation.CheckJoinUsername(domain.Username) is { } userError)
        {
            add(IssueSeverity.Error, DomainIssueCodes.UsernameInvalid, $"Compte de jonction invalide : {userError}.", "domain.username");
        }

        if (domain.Password is null || domain.Password.IsEmpty)
        {
            add(IssueSeverity.Error, DomainIssueCodes.PasswordMissing, "Jonction au domaine : le mot de passe du compte de jonction est obligatoire.", "domain.password");
        }

        if (!string.IsNullOrWhiteSpace(domain.CredentialDomain)
            && UnattendValidation.CheckDomainName(domain.CredentialDomain.Trim()) is not null)
        {
            add(
                IssueSeverity.Error,
                DomainIssueCodes.CredentialDomainInvalid,
                "Domaine du compte de jonction invalide : indiquez un nom NetBIOS (CORP) ou DNS (corp.contoso.local).",
                "domain.credentialDomain");
        }
    }
}

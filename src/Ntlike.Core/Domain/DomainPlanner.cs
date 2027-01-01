using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Domain;

/// <summary>
/// Jonction au domaine ou au groupe de travail, pour chaque édition d'install.wim montée (planificateur pur : aucun accès
/// au disque, fichiers d'entrée lus par <see cref="PlanContext.Inputs"/>).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><see cref="DomainJoinMode.Workgroup"/> et <see cref="DomainJoinMode.Unattend"/> : la jonction est écrite par le
/// générateur dans la passe specialize du fichier de réponses ; le planificateur valide la configuration et vérifie qu'un
/// fichier de réponses est produit (sinon, extrait SetupComplete de repli pour un groupe de travail).</item>
/// <item><see cref="DomainJoinMode.OfflineBlob"/> : blob inséré dans le fichier de réponses
/// (<see cref="OfflineBlobMethod.Unattend"/>), ou <c>djoin /requestodj /loadfile … /windowspath …</c> appliqué à l'image
/// montée (<see cref="OfflineBlobMethod.RequestOdj"/>) ; le blob n'est jamais copié dans l'image.</item>
/// <item><see cref="DomainJoinMode.PostSetup"/> : extrait SetupComplete (secret) qui attend le réseau, découvre un
/// contrôleur de domaine, renomme le poste, le joint sous ce nom avec <c>Add-Computer</c> et demande un redémarrage.</item>
/// <item><see cref="DomainJoinMode.FogClient"/> : validation seulement ; le module Déploiement installe le client FOG.</item>
/// <item>Modèle de nom (<see cref="ComputerNameMode.Pattern"/>) sans jonction, en groupe de travail ou avec une jonction après
/// l'installation : extrait SetupComplete initial qui calcule le nom et renomme le poste (<c>Rename-Computer</c>, redémarrage).</item>
/// <item>Nom demandé à l'installation (<see cref="ComputerNameMode.Prompt"/>) : script de la question
/// (<see cref="ComputerNamePrompt"/>), copié dans l'image, et extrait SetupComplete initial qui renomme le poste si Windows ne porte pas
/// le nom saisi.</item>
/// </list>
/// </remarks>
public static class DomainPlanner
{
    /// <summary>Ordre de l'extrait de jonction dans l'étape finale de la post-installation (avant les autres extraits finaux).</summary>
    public const int JoinHookOrder = -100;

    /// <summary>Ordre de l'extrait des administrateurs locaux (après la jonction).</summary>
    public const int LocalAdministratorsHookOrder = -90;

    /// <summary>Libellé de l'extrait de jonction après l'installation.</summary>
    public const string PostSetupJoinLabel = "Jonction au domaine";

    /// <summary>Libellé de l'extrait des administrateurs locaux du domaine.</summary>
    public const string LocalAdministratorsLabel = "Administrateurs locaux du domaine";

    /// <summary>Libellé de l'extrait de groupe de travail (repli sans fichier de réponses).</summary>
    public const string WorkgroupLabel = "Groupe de travail";

    /// <summary>Groupe de travail par défaut de Windows.</summary>
    public const string DefaultWorkgroup = "WORKGROUP";

    /// <summary>Ordre de l'extrait de renommage selon le modèle de nom (étape initiale de la post-installation).</summary>
    public const int ComputerNameHookOrder = -100;

    /// <summary>Libellé de l'extrait de renommage selon le modèle de nom.</summary>
    public const string ComputerNameLabel = "Nom de l'ordinateur";

    /// <summary>Étapes de jonction de l'édition montée (et extraits de post-installation contribués).</summary>
    public static IEnumerable<PlanStep> ApplyOffline(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var target = context.Target;
        if (target is null || target.Kind != ImageTargetKind.Install)
        {
            return [];
        }

        var domain = EffectiveJoin(context.Preset.Unattend, context.Preset.Domain);
        PlanComputerNamePattern(context, domain);
        var steps = new List<PlanStep>();
        if (ComputerNamePrompt.CreateStep(context) is { } question)
        {
            steps.Add(question);
        }

        if (domain.Mode == DomainJoinMode.None)
        {
            return steps;
        }

        if (!Enum.IsDefined(domain.Mode))
        {
            PlanIssues.AddOnce(context, IssueSeverity.Error, DomainIssueCodes.ModeUnknown, $"Mode de jonction inconnu ({domain.Mode}) : aucune jonction n'est planifiée.", "domain.mode");
            return steps;
        }

        // Avec FOG, le compte du preset sert à la publication et à la mise en accord des hôtes.
        var issues = DomainJoinValidator.Validate(domain, context.Preset.Unattend);
        PlanIssues.AddOnce(context, context.Preset.Deployment.Fog.Enabled ? issues.Where(i => i.Code != DomainIssueCodes.FogCredentialsIgnored) : issues);
        PlanNameIssues(context, domain);
        switch (domain.Mode)
        {
            case DomainJoinMode.Workgroup:
                PlanWorkgroup(context, domain);
                break;

            case DomainJoinMode.Unattend:
                RequireAnswerFile(context, "La jonction par le fichier de réponses");
                break;

            case DomainJoinMode.OfflineBlob:
                steps.AddRange(PlanOfflineBlob(context, target, domain));
                break;

            case DomainJoinMode.PostSetup:
                PlanPostSetup(context, domain);
                break;

            case DomainJoinMode.FogClient:
                // Validation seulement (NTL-DOM-017) : l'agent FOG est installé par le module Déploiement.
                break;
        }

        return steps;
    }

    /// <summary>
    /// Un fichier de réponses généré par NTLike porte la passe specialize de l'édition (intégré à l'image ou
    /// <c>autounattend.xml</c> du support), sans fichier personnalisé.
    /// </summary>
    internal static bool GeneratedAnswerFileCarriesSpecialize(UnattendOptions unattend) =>
        unattend.Enabled && (unattend.EmbedInImage || unattend.WriteToMedia) && string.IsNullOrWhiteSpace(unattend.CustomAnswerFile);

    /// <summary>
    /// Jonction réellement faite. Un modèle sans nom de repli (<see cref="ComputerNameFallback.None"/>) n'est connu qu'une fois
    /// Windows installé : le fichier de réponses joindrait le poste sous un nom aléatoire, et la post-installation s'en charge à sa
    /// place, avec le même compte. Il en va de même d'un nom demandé à l'installation (<see cref="ComputerNameMode.Prompt"/>). Un compte ordinateur pré-créé (<see cref="DomainJoinOptions.UnsecureJoin"/>) n'a pas de compte de
    /// jonction : rien n'est changé.
    /// </summary>
    public static DomainJoinOptions EffectiveJoin(UnattendOptions? unattend, DomainJoinOptions domain)
    {
        ArgumentNullException.ThrowIfNull(domain);
        return IsMovedToPostSetup(unattend, domain) ? domain.With(DomainJoinMode.PostSetup) : domain;
    }

    /// <summary>La jonction par le fichier de réponses est remplacée par une jonction après l'installation.</summary>
    internal static bool IsMovedToPostSetup(UnattendOptions? unattend, DomainJoinOptions domain) =>
        domain is { Mode: DomainJoinMode.Unattend, UnsecureJoin: false }
        && (ComputerNamePrompt.IsAsked(unattend)
            || (unattend is { Enabled: true, ComputerNameFallback: ComputerNameFallback.None }
                && string.IsNullOrWhiteSpace(unattend.CustomAnswerFile)
                && ComputerNameRule.FromOptions(unattend) is not null));

    /// <summary>Signalé par le plan, et par le fichier de réponses, qui peut être créé seul.</summary>
    internal static ValidationIssue JoinMovedIssue(UnattendOptions unattend)
    {
        var isAsked = ComputerNamePrompt.IsAsked(unattend);
        return new ValidationIssue(
            IssueSeverity.Info,
            DomainIssueCodes.JoinMoved,
            isAsked ? "La jonction est faite après l'installation, sous le nom saisi." : "La jonction est faite après l'installation, sous le nom du modèle.")
        {
            Path = "domain.mode",
            Detail = isAsked
                ? "Le fichier de réponses joindrait l'ordinateur avant que son nom soit saisi."
                : "Le fichier de réponses joindrait l'ordinateur avant que son adresse ou son numéro de série soit lu.",
        };
    }

    /// <summary>Ce que le nom change à la jonction choisie dans le preset.</summary>
    private static void PlanNameIssues(PlanContext context, DomainJoinOptions domain)
    {
        if (IsMovedToPostSetup(context.Preset.Unattend, context.Preset.Domain))
        {
            PlanIssues.AddOnce(context, JoinMovedIssue(context.Preset.Unattend));
        }

        if (domain.CheckExistingAccount && domain.Mode is not (DomainJoinMode.PostSetup or DomainJoinMode.None or DomainJoinMode.Workgroup))
        {
            PlanIssues.AddOnce(
                context,
                new ValidationIssue(IssueSeverity.Warning, DomainIssueCodes.AccountNotChecked, "Le compte ordinateur existant n'est vérifié qu'avec une jonction après l'installation.")
                {
                    Path = "domain.checkExistingAccount",
                    Detail = "Le programme d'installation, djoin et le client FOG joignent l'ordinateur sans cette vérification.",
                });
        }
    }

    /// <summary>
    /// Modèle de nom (<see cref="ComputerNameMode.Pattern"/>) : le fichier de réponses impose un nom aléatoire, puis un
    /// extrait SetupComplete renomme le poste hors domaine, avant les logiciels et les scripts, dont les conditions portent sur
    /// ce nom. L'extrait de jonction après l'installation reprend ce nom, demande lui-même le redémarrage et ne renomme le poste
    /// que si ce premier essai a échoué. Avec une jonction pendant l'installation (Unattend, hors ligne, FOG), le poste n'est
    /// pas renommé (NTL-DOM-020, NTL-DOM-011, NTL-DOM-027) ; un nom saisi est pourtant comparé à celui d'un compte créé d'avance.
    /// </summary>
    private static void PlanComputerNamePattern(PlanContext context, DomainJoinOptions domain)
    {
        // Une jonction par le fichier de réponses ne reste qu'avec un compte créé d'avance : le nom saisi y est comparé aussi.
        var isAsked = ComputerNamePrompt.IsAsked(context.Preset.Unattend);
        if (domain.Mode is not (DomainJoinMode.None or DomainJoinMode.Workgroup or DomainJoinMode.PostSetup) && !(isAsked && domain.Mode == DomainJoinMode.Unattend))
        {
            return;
        }

        if (isAsked)
        {
            // Le redémarrage n'est demandé que si Windows n'a pas pris le nom saisi.
            context.Contributions.SetupCompleteHooks.Add(new PostSetupHook
            {
                Label = ComputerNameLabel,
                PowerShell = DomainJoinScripts.RenameFromAnswer(reboot: domain.Mode != DomainJoinMode.PostSetup, joinsDuringSetup: domain.Mode == DomainJoinMode.Unattend),
                Stage = PostSetupHookStage.Early,
                Order = ComputerNameHookOrder,
            });
            return;
        }

        if (ResolveComputerName(context) is not { Mode: ComputerNameMode.Pattern, Name: { } }
            || ComputerNameRule.FromOptions(context.Preset.Unattend) is not { } rule)
        {
            return;
        }

        context.Contributions.SetupCompleteHooks.Add(new PostSetupHook
        {
            Label = ComputerNameLabel,
            PowerShell = DomainJoinScripts.RenameFromPattern(rule, reboot: domain.Mode != DomainJoinMode.PostSetup),
            Stage = PostSetupHookStage.Early,
            Order = ComputerNameHookOrder,
        });
        if (domain.Mode != DomainJoinMode.PostSetup)
        {
            context.Contributions.RebootRequired = true;
        }
    }

    /// <summary>
    /// Nom fixe ou modèle que la post-installation doit appliquer, vérifié par les règles communes
    /// (<see cref="ComputerNameRules"/>). Sans nom (mode aléatoire, nom invalide signalé par NTL-UNATT-010/011,
    /// fichier de réponses désactivé ou personnalisé : ses réglages sont alors ignorés), le poste garde son nom.
    /// </summary>
    private static (ComputerNameMode Mode, string? Name) ResolveComputerName(PlanContext context)
    {
        var unattend = context.Preset.Unattend;
        if (!unattend.Enabled
            || !string.IsNullOrWhiteSpace(unattend.CustomAnswerFile)
            || unattend.ComputerNameMode is not (ComputerNameMode.Fixed or ComputerNameMode.Pattern))
        {
            return (ComputerNamePrompt.IsAsked(unattend) ? ComputerNameMode.Prompt : ComputerNameMode.Random, null);
        }

        // Même problème que le générateur : il n'est signalé qu'une fois.
        if (ComputerNameOption.Check(unattend) is { } issue)
        {
            PlanIssues.AddOnce(context, issue);
            return (ComputerNameMode.Random, null);
        }

        return (unattend.ComputerNameMode, unattend.ComputerName!.Trim());
    }

    private static void RequireAnswerFile(PlanContext context, string what)
    {
        var unattend = context.Preset.Unattend;
        if (unattend.Enabled && !string.IsNullOrWhiteSpace(unattend.CustomAnswerFile))
        {
            PlanIssues.AddOnce(
                context,
                new ValidationIssue(IssueSeverity.Warning, DomainIssueCodes.CustomAnswerFile, $"{what} : à écrire dans le fichier de réponses personnalisé.")
                {
                    Path = "unattend.customAnswerFile",
                    Detail = "NTLike ne modifie pas ce fichier : ajoutez-y le composant Microsoft-Windows-UnattendedJoin.",
                });
            return;
        }

        if (!GeneratedAnswerFileCarriesSpecialize(unattend))
        {
            PlanIssues.AddOnce(
                context,
                new ValidationIssue(IssueSeverity.Warning, DomainIssueCodes.AnswerFileRequired, $"{what} exige un fichier de réponses.")
                {
                    Path = "unattend.enabled",
                    Detail = "Activez le fichier de réponses, dans l'image ou sur le support, sauf si le déploiement fournit le sien (FOG).",
                });
        }
    }

    private static void PlanWorkgroup(PlanContext context, DomainJoinOptions domain)
    {
        var workgroup = domain.Workgroup?.Trim();
        if (string.IsNullOrEmpty(workgroup) || UnattendValidation.CheckWorkgroupName(workgroup) is not null)
        {
            // Signalé par DomainJoinValidator (NTL-DOM-015).
            return;
        }

        if (GeneratedAnswerFileCarriesSpecialize(context.Preset.Unattend))
        {
            return;
        }

        var unattend = context.Preset.Unattend;
        if (unattend.Enabled && !string.IsNullOrWhiteSpace(unattend.CustomAnswerFile))
        {
            RequireAnswerFile(context, "Le groupe de travail");
            return;
        }

        if (string.Equals(workgroup, DefaultWorkgroup, StringComparison.OrdinalIgnoreCase))
        {
            // Groupe de travail par défaut de Windows : rien à faire sans fichier de réponses.
            return;
        }

        context.Contributions.SetupCompleteHooks.Add(new PostSetupHook
        {
            Label = WorkgroupLabel,
            PowerShell = DomainJoinScripts.Workgroup(workgroup),
            Stage = PostSetupHookStage.Final,
            Order = JoinHookOrder,
        });
        context.Contributions.RebootRequired = true;
        PlanIssues.AddOnce(
            context,
            IssueSeverity.Info,
            DomainIssueCodes.WorkgroupPostSetup,
            $"Groupe de travail « {workgroup} » : appliqué par la post-installation, avec un redémarrage.",
            "domain.workgroup");
    }

    private static IEnumerable<PlanStep> PlanOfflineBlob(PlanContext context, ImageTarget target, DomainJoinOptions domain)
    {
        var blob = DomainBlobInput.Read(context);
        if (domain.BlobMethod == OfflineBlobMethod.Unattend)
        {
            RequireAnswerFile(context, "La jonction hors ligne par le fichier de réponses");
            if (blob.State == DomainBlobState.Unchecked)
            {
                PlanIssues.AddOnce(context, DomainBlobInput.Unavailable(blob));
            }

            return [];
        }

        if (domain.BlobMethod != OfflineBlobMethod.RequestOdj)
        {
            PlanIssues.AddOnce(
                context,
                IssueSeverity.Error,
                DomainIssueCodes.ModeUnknown,
                $"Méthode de jonction hors ligne inconnue ({domain.BlobMethod}) : aucune jonction n'est planifiée.",
                "domain.blobMethod");
            return [];
        }

        if (blob.State is DomainBlobState.NotConfigured or DomainBlobState.NotFound or DomainBlobState.Invalid || blob.Path is null)
        {
            return [];
        }

        if (blob.State == DomainBlobState.Valid && blob.Content?.Encoding is not (OfflineBlobEncoding.Utf16LittleEndian or OfflineBlobEncoding.Utf16BigEndian))
        {
            PlanIssues.AddOnce(
                context,
                new ValidationIssue(IssueSeverity.Warning, DomainIssueCodes.BlobEncoding, "Le blob de jonction n'est pas en UTF-16 : djoin risque de le refuser.")
                {
                    Path = "domain.offlineBlobFile",
                    Detail = $"Fichier : {blob.Path}. djoin /provision /savefile écrit en UTF-16.",
                });
        }

        PlanIssues.AddOnce(
            context,
            new ValidationIssue(IssueSeverity.Info, DomainIssueCodes.RequestOdj, "Jonction hors ligne par djoin : le poste rejoint le domaine au premier démarrage.")
            {
                Path = "domain.blobMethod",
                Detail = "Le blob n'est pas copié dans l'image. djoin.exe doit être présent sur ce poste.",
            });

        var windowsDirectory = context.InImage("Windows");
        var steps = new List<PlanStep>
        {
            new()
            {
                Id = context.StepId("domain.requestodj"),
                Title = "Jonction hors ligne au domaine (djoin /requestodj)",
                Phase = PlanPhase.Domain,
                TargetLabel = target.Label,
                Actions =
                [
                    new RunProcessAction(
                        context.Tools.DjoinPath,
                        $"/requestodj /loadfile {CommandLine.Quote(blob.Path)} /windowspath {CommandLine.Quote(windowsDirectory)}"),
                ],
            },
        };

        var administrators = LocalAdministratorMembers(domain);
        if (administrators.Count > 0)
        {
            context.Contributions.SetupCompleteHooks.Add(new PostSetupHook
            {
                Label = LocalAdministratorsLabel,
                PowerShell = DomainJoinScripts.LocalAdministrators(administrators),
                Stage = PostSetupHookStage.Final,
                Order = LocalAdministratorsHookOrder,
            });
        }

        return steps;
    }

    private static void PlanPostSetup(PlanContext context, DomainJoinOptions domain)
    {
        var domainName = domain.Domain?.Trim();
        var username = domain.Username?.Trim();
        if (string.IsNullOrEmpty(domainName) || UnattendValidation.CheckDomainName(domainName) is not null
            || string.IsNullOrEmpty(username) || UnattendValidation.CheckJoinUsername(username) is not null
            || domain.Password is null || domain.Password.IsEmpty)
        {
            // Problèmes déjà signalés par DomainJoinValidator : aucune jonction n'est planifiée.
            return;
        }

        var password = ResolveSecretOnce(context, domain.Password, SecretPurposes.DomainJoin, "domain.password");
        if (string.IsNullOrEmpty(password))
        {
            return;
        }

        var ou = domain.OrganizationalUnit?.Trim();
        if (ou is { Length: > 0 } && UnattendValidation.CheckOrganizationalUnit(ou) is not null)
        {
            ou = null;
        }

        var credentialDomain = DomainJoinValidator.CredentialDomain(domain);
        var account = UnattendValidation.IsUserPrincipalName(username) || string.IsNullOrEmpty(credentialDomain)
            ? username
            : $"{credentialDomain}\\{username}";
        var computerName = ResolveComputerName(context);
        var settings = new PostSetupJoinSettings(
            domainName,
            account,
            password,
            ou,
            computerName.Mode,
            computerName.Name,
            DomainJoinValidator.EffectiveRetryCount(domain),
            DomainJoinValidator.EffectiveRetryDelaySeconds(domain),
            context.Preset.PostSetup.NetworkTimeoutSeconds > 0 ? context.Preset.PostSetup.NetworkTimeoutSeconds : 300,
            LocalAdministratorMembers(domain),
            domain.RebootAfterJoin,
            computerName.Mode == ComputerNameMode.Pattern ? ComputerNameRule.FromOptions(context.Preset.Unattend) : null,
            domain.CheckExistingAccount);

        context.Contributions.SetupCompleteHooks.Add(new PostSetupHook
        {
            Label = PostSetupJoinLabel,
            PowerShell = DomainJoinScripts.PostSetupJoin(settings),
            Stage = PostSetupHookStage.Final,
            Order = JoinHookOrder,
            ContainsSecret = true,
            Secrets = [password],
        });

        if (domain.RebootAfterJoin)
        {
            context.Contributions.RebootRequired = true;
        }
        else
        {
            PlanIssues.AddOnce(
                context,
                IssueSeverity.Info,
                DomainIssueCodes.RebootNotRequested,
                "Sans redémarrage après la jonction, elle ne prend effet qu'au prochain démarrage du poste.",
                "domain.rebootAfterJoin");
        }
    }

    /// <summary>
    /// Comme <see cref="PlanContext.ResolveSecret"/>, mais l'échec (NTL-SECRET-001) n'est signalé qu'une fois pour toutes
    /// les éditions traitées.
    /// </summary>
    private static string? ResolveSecretOnce(PlanContext context, SecretValue secret, string purpose, string path)
    {
        try
        {
            return context.Secrets.Resolve(secret, purpose);
        }
        catch (SecretResolutionException ex)
        {
            PlanIssues.AddOnce(context, IssueSeverity.Error, "NTL-SECRET-001", ex.Message, path);
            return null;
        }
    }

    /// <summary>Comptes du domaine valides de <see cref="DomainJoinOptions.LocalAdministrators"/> (<c>DOMAINE\Nom</c>, sans doublon).</summary>
    internal static IReadOnlyList<string> LocalAdministratorMembers(DomainJoinOptions domain)
    {
        var members = new List<string>();
        foreach (var entry in domain.LocalAdministrators ?? [])
        {
            if (DomainAccountName.TryParse(entry, domain.Domain) is { } parsed)
            {
                var member = $"{parsed.Domain}\\{parsed.Name}";
                if (!members.Contains(member, StringComparer.OrdinalIgnoreCase))
                {
                    members.Add(member);
                }
            }
        }

        return members;
    }
}

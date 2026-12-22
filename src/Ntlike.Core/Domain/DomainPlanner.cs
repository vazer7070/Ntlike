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
/// <item>Modèle de nom (<see cref="ComputerNameMode.Pattern"/>) sans jonction ou en groupe de travail : extrait SetupComplete
/// initial qui calcule le nom et renomme le poste (<c>Rename-Computer</c>, redémarrage).</item>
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

        var domain = context.Preset.Domain;
        PlanComputerNamePattern(context, domain);
        if (domain.Mode == DomainJoinMode.None)
        {
            return [];
        }

        if (!Enum.IsDefined(domain.Mode))
        {
            PlanIssues.AddOnce(context, IssueSeverity.Error, DomainIssueCodes.ModeUnknown, $"Mode de jonction inconnu ({domain.Mode}) : aucune jonction n'est planifiée.", "domain.mode");
            return [];
        }

        PlanIssues.AddOnce(context, DomainJoinValidator.Validate(domain, context.Preset.Unattend));
        var steps = new List<PlanStep>();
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
    /// Modèle de nom (<see cref="ComputerNameMode.Pattern"/>) : le fichier de réponses impose un nom aléatoire, puis un
    /// extrait SetupComplete renomme le poste hors domaine. Avec une jonction après l'installation, l'extrait de jonction
    /// renomme lui-même le poste ; avec une jonction pendant l'installation (Unattend, hors ligne, FOG), le poste n'est pas
    /// renommé (NTL-DOM-020, NTL-DOM-011, NTL-DOM-027).
    /// </summary>
    private static void PlanComputerNamePattern(PlanContext context, DomainJoinOptions domain)
    {
        if (domain.Mode is not (DomainJoinMode.None or DomainJoinMode.Workgroup)
            || ResolveComputerName(context) is not { Mode: ComputerNameMode.Pattern, Name: { } pattern })
        {
            return;
        }

        context.Contributions.SetupCompleteHooks.Add(new PostSetupHook
        {
            Label = ComputerNameLabel,
            PowerShell = DomainJoinScripts.RenameFromPattern(pattern),
            Stage = PostSetupHookStage.Early,
            Order = ComputerNameHookOrder,
        });
        context.Contributions.RebootRequired = true;
    }

    /// <summary>
    /// Nom fixe ou modèle que la post-installation doit appliquer, vérifié par les règles communes
    /// (<see cref="ComputerNameRules"/>). Sans nom (mode aléatoire ou saisi, nom invalide signalé par NTL-UNATT-010/011,
    /// fichier de réponses désactivé ou personnalisé : ses réglages sont alors ignorés), le poste garde son nom.
    /// </summary>
    private static (ComputerNameMode Mode, string? Name) ResolveComputerName(PlanContext context)
    {
        var unattend = context.Preset.Unattend;
        if (!unattend.Enabled
            || !string.IsNullOrWhiteSpace(unattend.CustomAnswerFile)
            || unattend.ComputerNameMode is not (ComputerNameMode.Fixed or ComputerNameMode.Pattern))
        {
            return (ComputerNameMode.Random, null);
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
                IssueSeverity.Warning,
                DomainIssueCodes.CustomAnswerFile,
                $"{what} n'est pas ajoutée à un fichier de réponses personnalisé : celui-ci doit contenir lui-même la jonction (Microsoft-Windows-UnattendedJoin).",
                "unattend.customAnswerFile");
            return;
        }

        if (!GeneratedAnswerFileCarriesSpecialize(unattend))
        {
            PlanIssues.AddOnce(
                context,
                IssueSeverity.Warning,
                DomainIssueCodes.AnswerFileRequired,
                $"{what} exige un fichier de réponses : activez Unattend avec EmbedInImage ou WriteToMedia, "
                + "à moins que le déploiement (fichier sysprep de FOG) ne fournisse le sien.",
                "unattend.enabled");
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
            $"Aucun fichier de réponses ne porte le groupe de travail « {workgroup} » : il est appliqué par la post-installation (Add-Computer, redémarrage).",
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
                PlanIssues.AddOnce(
                    context,
                    IssueSeverity.Error,
                    DomainIssueCodes.BlobInputsUnavailable,
                    $"Le blob de jonction ({blob.Path}) ne peut pas être lu pendant la planification : il ne peut pas être inséré dans le fichier de réponses. "
                    + "Planifiez avec accès aux fichiers d'entrée ou choisissez la méthode RequestOdj (djoin sur l'image montée).",
                    "domain.offlineBlobFile");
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
                IssueSeverity.Warning,
                DomainIssueCodes.BlobEncoding,
                $"Le blob {blob.Path} n'est pas au format UTF-16 écrit par djoin /provision /savefile : djoin /requestodj /loadfile risque de le refuser.",
                "domain.offlineBlobFile");
        }

        PlanIssues.AddOnce(
            context,
            IssueSeverity.Info,
            DomainIssueCodes.RequestOdj,
            "Jonction hors ligne par djoin /requestodj sur l'image montée : le poste rejoint le domaine au premier démarrage. "
            + "Le blob reste sur le poste de construction (il n'est pas copié dans l'image) ; djoin.exe doit être disponible (Windows 7 / Server 2008 R2 ou plus récent).",
            "domain.blobMethod");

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
            domain.RebootAfterJoin);

        context.Contributions.SetupCompleteHooks.Add(new PostSetupHook
        {
            Label = PostSetupJoinLabel,
            PowerShell = DomainJoinScripts.PostSetupJoin(settings),
            Stage = PostSetupHookStage.Final,
            Order = JoinHookOrder,
            ContainsSecret = true,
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
                "Jonction après l'installation sans redémarrage (RebootAfterJoin = false) : la jonction ne prend effet qu'au prochain redémarrage du poste.",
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

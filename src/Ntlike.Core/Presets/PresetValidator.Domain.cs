using Ntlike.Core.Domain;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    private sealed partial class Checker
    {
        private void CheckDomain()
        {
            if (P.Domain is not { } d)
            {
                return;
            }

            var joins = d.Mode is DomainJoinMode.Unattend or DomainJoinMode.OfflineBlob or DomainJoinMode.PostSetup or DomainJoinMode.FogClient;
            switch (d.Mode)
            {
                case DomainJoinMode.Workgroup:
                    var workgroup = d.Workgroup?.Trim();
                    if (!Has(workgroup))
                    {
                        Error("NTL-DOM-101", "domain.workgroup", "Nom du groupe de travail manquant.");
                    }
                    else if (UnattendValidation.CheckWorkgroupName(workgroup) is { } workgroupProblem)
                    {
                        Error("NTL-DOM-101", "domain.workgroup", $"Groupe de travail {Show(workgroup)} invalide : {workgroupProblem}.");
                    }

                    break;

                case DomainJoinMode.Unattend:
                case DomainJoinMode.PostSetup:
                    CheckDomainName(d);
                    CheckJoinCredentials(d);
                    break;

                case DomainJoinMode.OfflineBlob:
                    if (!Has(d.OfflineBlobFile))
                    {
                        Error("NTL-DOM-111", "domain.offlineBlobFile", "Jonction hors ligne sans fichier.", "Indiquez le fichier produit par « djoin /provision /savefile ».");
                    }

                    Info("NTL-DOM-112", "domain.offlineBlobFile", "Un fichier de jonction hors ligne ne vaut que pour un ordinateur.");
                    CheckOfflineBlobUse(d);
                    break;

                case DomainJoinMode.FogClient:
                    if (!FogEnabled)
                    {
                        Warning("NTL-DOM-115", "domain.mode", "Jonction par le client FOG, mais l'intégration FOG est désactivée.", "Elle n'aura lieu que si l'image contient déjà ce client.");
                    }
                    else if (Fog!.InstallClient == false)
                    {
                        Warning(
                            "NTL-DOM-116",
                            "deployment.fog.installClient",
                            "Jonction par le client FOG, que ce preset n'installe pas.",
                            "Elle n'aura lieu que si l'image contient déjà ce client.");
                    }

                    Info(
                        "NTL-DOM-117",
                        "domain.mode",
                        "Le client FOG joint le poste avec le domaine indiqué sur son hôte dans FOG.",
                        "Seul un hôte approuvé reçoit les identifiants : déploiement FOG récent, ou approbation dans FOG.");
                    CheckFogRegistrationJoin();
                    if (FogEnabled && Has(d.Domain))
                    {
                        CheckDomainName(d);
                    }

                    break;
            }

            var needsAnswerFile = d.Mode == DomainJoinMode.Unattend || (d.Mode == DomainJoinMode.OfflineBlob && d.BlobMethod == OfflineBlobMethod.Unattend);
            if (needsAnswerFile && !GeneratedAnswerFile)
            {
                Error(
                    "NTL-DOM-109",
                    "domain.mode",
                    "Jonction par un fichier de réponses que ce preset ne produit pas.",
                    UsesCustomAnswerFile
                        ? "Le fichier personnalisé est utilisé tel quel : ajoutez-y la jonction, ou choisissez une autre méthode."
                        : "Activez le fichier de réponses, sur le support ou dans l'image, ou choisissez une autre méthode.");
            }

            if (d.Mode == DomainJoinMode.Unattend && d.UnsecureJoin)
            {
                if (IsSet(d.MachinePassword))
                {
                    Warning(
                        "NTL-DOM-110",
                        "domain.machinePassword",
                        "Le mot de passe du compte ordinateur sera en clair dans le fichier de réponses.",
                        "Supprimez ce fichier après l'installation.");
                }
            }
            else if (d.Mode == DomainJoinMode.Unattend && !JoinMovedToPostSetup)
            {
                Warning(
                    "NTL-DOM-110",
                    "domain.password",
                    "Le mot de passe du compte de jonction sera en clair dans le fichier de réponses.",
                    "Utilisez un compte limité à la jonction, ou une jonction hors ligne ou après installation.");
            }

            if (d.Mode == DomainJoinMode.PostSetup || JoinMovedToPostSetup)
            {
                if (P.PostSetup?.WaitForNetwork == false)
                {
                    Warning("NTL-DOM-113", "postSetup.waitForNetwork", "Jonction après installation sans attendre le réseau : elle échouera s'il n'est pas encore là.");
                }

                if (DomainJoinValidator.EffectiveRetryCount(d) is var count && count != d.RetryCount)
                {
                    Warning("NTL-DOM-114", "domain.retryCount", $"{Number(d.RetryCount)} tentatives de jonction : {Number(count)} seront faites (de 1 à 100).");
                }

                if (DomainJoinValidator.EffectiveRetryDelaySeconds(d) is var delay && delay != d.RetryDelaySeconds)
                {
                    Warning("NTL-DOM-114", "domain.retryDelaySeconds", $"{Number(d.RetryDelaySeconds)} s entre deux tentatives de jonction : {Number(delay)} s seront utilisées (de 0 à 3600).");
                }

                Warning(
                    "NTL-DOM-122",
                    "domain.password",
                    "Le mot de passe du compte de jonction restera dans l'image jusqu'à la fin de la post-installation.",
                    "Utilisez un compte limité à la jonction.");
            }

            // Avec FOG, domaine, unité et compte servent à la publication, à l'extension d'inscription et aux hôtes.
            if (!joins || (d.Mode == DomainJoinMode.FogClient && !FogEnabled) || d.Mode == DomainJoinMode.OfflineBlob)
            {
                var ignored = new List<string>();
                if (d.Mode != DomainJoinMode.FogClient && d.Mode != DomainJoinMode.OfflineBlob && Has(d.Domain))
                {
                    ignored.Add("domaine");
                }

                if (Has(d.Username) || IsSet(d.Password))
                {
                    ignored.Add("compte");
                }

                if (Has(d.OrganizationalUnit))
                {
                    ignored.Add("unité d'organisation");
                }

                if (d.Mode != DomainJoinMode.OfflineBlob && Has(d.OfflineBlobFile))
                {
                    ignored.Add("fichier de jonction");
                }

                if (ignored.Count > 0)
                {
                    Info("NTL-DOM-121", "domain.mode", $"Sans effet avec cette méthode de jonction : {FormatList(ignored)}.");
                }
            }

            if (d.CheckExistingAccount && d.Mode != DomainJoinMode.PostSetup && !JoinMovedToPostSetup)
            {
                Info("NTL-DOM-142", "domain.checkExistingAccount", "Vérification du compte existant : seulement pour une jonction après l'installation.");
            }

            CheckLocalAdministrators(d, joins && d.Mode != DomainJoinMode.FogClient);
        }

        /// <summary>Un poste qui s'inscrit seul n'a dans FOG que ce que l'inscription lui donne.</summary>
        private void CheckFogRegistrationJoin()
        {
            if (Fog is not { Enabled: true, Registration: { Enabled: true } registration })
            {
                return;
            }

            if (!Deployment.Fog.Registration.FogRegistrationPlugin.GivesDomain(P))
            {
                Warning(
                    "NTL-DOM-140",
                    "deployment.fog.registration.plugin.enabled",
                    "FOG ne donne pas de domaine aux postes qui s'inscrivent seuls : ils ne seront pas joints.",
                    "Activez l'extension d'inscription, avec le domaine, ou corrigez ensuite les hôtes : « Appliquer aux postes ».");
            }

            if (!registration.DeployImmediately)
            {
                Warning(
                    "NTL-DOM-141",
                    "deployment.fog.registration.deployImmediately",
                    "Sans déploiement à l'inscription, le client FOG attend une approbation avant de joindre le poste.");
            }
        }

        /// <summary>Un blob de jonction hors ligne ne vaut que pour un poste : déploiement en série et nom d'ordinateur.</summary>
        private void CheckOfflineBlobUse(DomainJoinOptions d)
        {
            var deployments = new List<string>();
            if (WdsEnabled)
            {
                deployments.Add("WDS");
            }

            if (FogEnabled)
            {
                deployments.Add("FOG");
            }

            if (NetworkEnabled)
            {
                deployments.Add("kit de déploiement réseau");
            }

            if (deployments.Count > 0)
            {
                var reminst = WdsEnabled && Wds is { AttachUnattend: true, AttachUnattendSecrets: true } && d.BlobMethod == OfflineBlobMethod.Unattend && GeneratedAnswerFile
                    ? " Le partage REMINST de WDS laisse lire le fichier de réponses, et donc ce secret, à tout utilisateur du domaine."
                    : string.Empty;
                Warning(
                    "NTL-DOM-123",
                    "domain.mode",
                    $"Tous les postes déployés ({FormatList(deployments)}) auraient le même compte ordinateur.",
                    "Un fichier de jonction hors ligne ne vaut que pour un ordinateur : joignez après l'installation ou par le client FOG." + reminst);
            }

            if (GeneratedAnswerFile && U!.ComputerNameMode != ComputerNameMode.Fixed)
            {
                Info(
                    "NTL-DOM-124",
                    "unattend.computerNameMode",
                    "Le poste doit porter le nom indiqué à « djoin /provision /machine ».",
                    "Donnez ce nom fixe à l'ordinateur, sinon il différera de celui de son compte.");
            }
        }

        private void CheckDomainName(DomainJoinOptions d)
        {
            var domain = d.Domain?.Trim();
            if (!Has(domain))
            {
                Error("NTL-DOM-102", "domain.domain", "Nom du domaine manquant (ex. « corp.contoso.local »).");
            }
            else if (UnattendValidation.CheckDomainName(domain) is { } domainProblem)
            {
                Error("NTL-DOM-106", "domain.domain", $"Domaine {Brief(domain, 32)} refusé : {domainProblem}.");
            }
            else if (!domain.Contains('.', StringComparison.Ordinal))
            {
                Warning("NTL-DOM-107", "domain.domain", $"Domaine {Brief(domain)} : préférez le nom DNS complet (ex. « corp.contoso.local »).");
            }

            if (Has(d.OrganizationalUnit) && UnattendValidation.CheckOrganizationalUnit(d.OrganizationalUnit.Trim()) is { } unitProblem)
            {
                Error(
                    "NTL-DOM-108",
                    "domain.organizationalUnit",
                    $"Unité d'organisation {Brief(d.OrganizationalUnit, 28)} refusée : {unitProblem}.",
                    "Exemple : « OU=Postes,DC=corp,DC=contoso,DC=local ».");
            }
        }

        private void CheckJoinCredentials(DomainJoinOptions d)
        {
            // Compte ordinateur créé à l'avance (UnsecureJoin) : la jonction n'utilise aucun identifiant du domaine.
            if (d is { Mode: DomainJoinMode.Unattend, UnsecureJoin: true })
            {
                return;
            }

            if (!Has(d.Username))
            {
                Error("NTL-DOM-103", "domain.username", "Compte de jonction manquant.", "Un compte limité à la jonction suffit.");
            }
            else if (UnattendValidation.CheckJoinUsername(d.Username) is { } userProblem)
            {
                Error(
                    "NTL-DOM-105",
                    "domain.username",
                    $"Compte de jonction {Brief(d.Username, 24)} refusé : {userProblem}.",
                    "Le domaine d'un compte d'un autre domaine s'indique à part.");
            }

            if (Has(d.CredentialDomain) && UnattendValidation.CheckDomainName(d.CredentialDomain.Trim()) is not null)
            {
                Error("NTL-DOM-125", "domain.credentialDomain", $"Domaine du compte de jonction {Brief(d.CredentialDomain, 24)} invalide.", "Nom NetBIOS (« CORP ») ou DNS (« corp.contoso.local ») attendu.");
            }

            if (!IsSet(d.Password))
            {
                Error("NTL-DOM-104", "domain.password", "Mot de passe du compte de jonction manquant.");
            }
        }

        private void CheckLocalAdministrators(DomainJoinOptions d, bool joins)
        {
            if (d.LocalAdministrators is not { Count: > 0 } members)
            {
                return;
            }

            if (!joins)
            {
                Warning(
                    "NTL-DOM-118",
                    "domain.localAdministrators",
                    "Administrateurs locaux ignorés : le poste n'est pas joint au domaine par NTLike.",
                    "Ils sont ajoutés après une jonction par le fichier de réponses, hors ligne ou après installation.");
            }

            foreach (var (i, member) in Items(members))
            {
                var path = Index("domain.localAdministrators", i);
                if (!Has(member))
                {
                    Error("NTL-DOM-120", path, "Entrée vide dans la liste des administrateurs locaux.");
                }
                else if (joins && DomainAccountName.TryParse(member, d.Domain) is null)
                {
                    // Un nom seul désigne un compte du domaine joint ; la jonction hors ligne peut ne pas l'indiquer.
                    Warning("NTL-DOM-119", path, $"Administrateur local {Brief(member)} ignoré : indiquez « DOMAINE\\groupe » ou « groupe@domaine ».", "Le nom seul suffit si le domaine est renseigné.");
                }
            }
        }
    }
}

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
                        Error("NTL-DOM-111", "domain.offlineBlobFile", "Jonction hors ligne sans fichier : indiquez le fichier produit par « djoin /provision /savefile ».");
                    }

                    Info("NTL-DOM-112", "domain.offlineBlobFile", "Un fichier de jonction hors ligne correspond à un seul compte ordinateur : préparez un preset (ou un fichier) par poste.");
                    CheckOfflineBlobUse(d);
                    break;

                case DomainJoinMode.FogClient:
                    if (!FogEnabled)
                    {
                        Warning(
                            "NTL-DOM-115",
                            "domain.mode",
                            "Jonction déléguée au client FOG alors que l'intégration FOG est désactivée (deployment.fog.enabled) : elle n'aura lieu que si "
                            + "l'image source contient déjà ce client ou s'il est installé autrement.");
                    }
                    else if (Fog!.InstallClient == false)
                    {
                        Warning(
                            "NTL-DOM-116",
                            "deployment.fog.installClient",
                            "Jonction déléguée au client FOG, que ce preset n'installe pas (deployment.fog.installClient) : elle n'aura lieu que si l'image "
                            + "source contient déjà ce client ou s'il est installé autrement.");
                    }

                    Info(
                        "NTL-DOM-117",
                        "domain.mode",
                        "Le client FOG joint le poste avec les paramètres Active Directory de l'hôte dans FOG ; les identifiants ne sont remis qu'à un "
                        + "hôte approuvé (déploiement FOG récent ou validation par un administrateur dans FOG). Un poste installé sans FOG (WDS, "
                        + "clé USB) devra donc être approuvé dans FOG, sinon choisissez une autre méthode de jonction.");
                    break;
            }

            var needsAnswerFile = d.Mode == DomainJoinMode.Unattend || (d.Mode == DomainJoinMode.OfflineBlob && d.BlobMethod == OfflineBlobMethod.Unattend);
            if (needsAnswerFile && !GeneratedAnswerFile)
            {
                Error(
                    "NTL-DOM-109",
                    "domain.mode",
                    UsesCustomAnswerFile
                        ? "Cette méthode de jonction passe par le fichier de réponses, mais le fichier personnalisé est utilisé tel quel : ajoutez-y la jonction ou changez de méthode."
                        : "Cette méthode de jonction passe par le fichier de réponses, qui n'est pas produit : activez « unattend » (et « writeToMedia » ou « embedInImage »).");
            }

            if (d.Mode == DomainJoinMode.Unattend && d.UnsecureJoin)
            {
                if (IsSet(d.MachinePassword))
                {
                    Warning(
                        "NTL-DOM-110",
                        "domain.machinePassword",
                        "Le mot de passe du compte ordinateur créé à l'avance sera écrit en clair dans le fichier de réponses (il n'est jamais masqué) : "
                        + "supprimez le fichier après l'installation.");
                }
            }
            else if (d.Mode == DomainJoinMode.Unattend)
            {
                Warning(
                    "NTL-DOM-110",
                    "domain.password",
                    "Le mot de passe du compte de jonction sera écrit en clair dans le fichier de réponses (il n'est jamais masqué) : utilisez un "
                    + "compte limité à la jonction, ou la jonction hors ligne ou après installation.");
            }

            if (d.Mode == DomainJoinMode.PostSetup)
            {
                if (P.PostSetup?.WaitForNetwork == false)
                {
                    Warning("NTL-DOM-113", "postSetup.waitForNetwork", "Jonction après installation sans attente du réseau : elle échouera si le réseau n'est pas encore disponible.");
                }

                if (DomainJoinValidator.EffectiveRetryCount(d) is var count && count != d.RetryCount)
                {
                    Warning("NTL-DOM-114", "domain.retryCount", $"{Number(d.RetryCount)} tentatives de jonction : de 1 à 100 attendues, {Number(count)} sera utilisé.");
                }

                if (DomainJoinValidator.EffectiveRetryDelaySeconds(d) is var delay && delay != d.RetryDelaySeconds)
                {
                    Warning("NTL-DOM-114", "domain.retryDelaySeconds", $"Délai de {Number(d.RetryDelaySeconds)} s entre deux tentatives de jonction : de 0 à 3600 s attendu, {Number(delay)} s sera utilisé.");
                }

                Warning(
                    "NTL-DOM-122",
                    "domain.password",
                    "Le mot de passe du compte de jonction sera stocké dans l'image jusqu'à la fin de la post-installation : utilisez un compte "
                    + "limité à la jonction.");
            }

            if (!joins || d.Mode == DomainJoinMode.FogClient || d.Mode == DomainJoinMode.OfflineBlob)
            {
                var ignored = new List<string>();
                if (d.Mode != DomainJoinMode.FogClient && d.Mode != DomainJoinMode.OfflineBlob && Has(d.Domain))
                {
                    ignored.Add("domain");
                }

                if (Has(d.Username) || IsSet(d.Password))
                {
                    ignored.Add("username/password");
                }

                if (Has(d.OrganizationalUnit))
                {
                    ignored.Add("organizationalUnit");
                }

                if (d.Mode != DomainJoinMode.OfflineBlob && Has(d.OfflineBlobFile))
                {
                    ignored.Add("offlineBlobFile");
                }

                if (ignored.Count > 0)
                {
                    Info("NTL-DOM-121", "domain.mode", $"Mode de jonction « {CamelCase(d.Mode.ToString())} » : paramètres ignorés ({FormatList(ignored)}).");
                }
            }

            CheckLocalAdministrators(d, joins && d.Mode != DomainJoinMode.FogClient);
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
                    ? " De plus, le fichier de réponses associé à l'image WDS, qui contiendrait le secret de ce compte ordinateur, est lisible "
                      + "sur le partage REMINST par tout utilisateur authentifié du domaine."
                    : string.Empty;
                Warning(
                    "NTL-DOM-123",
                    "domain.mode",
                    $"Jonction hors ligne avec un déploiement en série ({FormatList(deployments)}) : le fichier de jonction correspond à un seul "
                    + "compte ordinateur, que tous les postes déployés réutiliseraient. Préférez la jonction après installation ou par le client FOG."
                    + reminst);
            }

            if (GeneratedAnswerFile && U!.ComputerNameMode != ComputerNameMode.Fixed)
            {
                Info(
                    "NTL-DOM-124",
                    "unattend.computerNameMode",
                    "Le fichier de jonction hors ligne est créé pour un nom d'ordinateur précis (« djoin /provision /machine ») : donnez ce même "
                    + "nom au poste (mode « fixed ») pour éviter un nom différent de celui du compte ordinateur.");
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
                Error("NTL-DOM-106", "domain.domain", $"Nom de domaine {Show(domain)} refusé : {domainProblem}.");
            }
            else if (!domain.Contains('.', StringComparison.Ordinal))
            {
                Warning("NTL-DOM-107", "domain.domain", $"Nom de domaine {Show(domain)} sur un seul niveau : préférez le nom DNS complet (ex. « corp.contoso.local »).");
            }

            if (Has(d.OrganizationalUnit) && UnattendValidation.CheckOrganizationalUnit(d.OrganizationalUnit.Trim()) is { } unitProblem)
            {
                Error("NTL-DOM-108", "domain.organizationalUnit", $"Unité d'organisation {Show(d.OrganizationalUnit)} refusée : {unitProblem}. Exemple : « OU=Postes,DC=corp,DC=contoso,DC=local ».");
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
                Error("NTL-DOM-103", "domain.username", "Compte de jonction manquant : indiquez un compte délégué aux seuls droits de jonction.");
            }
            else if (UnattendValidation.CheckJoinUsername(d.Username) is { } userProblem)
            {
                Error(
                    "NTL-DOM-105",
                    "domain.username",
                    $"Compte de jonction {Show(d.Username)} refusé : {userProblem}. Si le compte appartient à un autre domaine, indiquez-le dans « credentialDomain ».");
            }

            if (Has(d.CredentialDomain) && UnattendValidation.CheckDomainName(d.CredentialDomain.Trim()) is not null)
            {
                Error("NTL-DOM-125", "domain.credentialDomain", $"Domaine du compte de jonction {Show(d.CredentialDomain)} invalide : nom NetBIOS (« CORP ») ou DNS (« corp.contoso.local ») attendu.");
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
                    "Comptes du domaine à ajouter aux administrateurs locaux : ignorés, car NTLike ne les ajoute qu'après une jonction par le fichier de réponses, "
                    + "hors ligne ou après l'installation.");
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
                    Warning("NTL-DOM-119", path, $"Administrateur local {Show(member)} ignoré : indiquez « DOMAINE\\groupe », « groupe@domaine » ou, si « domain » est renseigné, le nom seul.");
                }
            }
        }
    }
}

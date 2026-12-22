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

        private void CheckPostSetup()
        {
            if (P.PostSetup is not { } ps)
            {
                return;
            }

            var firstLogon = new List<string>();
            var softwareNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (i, software) in Items(ps.Software))
            {
                if (!software.Enabled)
                {
                    continue;
                }

                var path = Index("postSetup.software", i);
                var label = Has(software.Name) ? Show(software.Name) : $"n° {Number(i + 1)}";
                if (!Has(software.Name))
                {
                    Warning("NTL-POST-101", path + ".name", $"Logiciel {label} sans nom : les journaux lui donneront un nom générique (« Logiciel » et un numéro).");
                }
                else if (!softwareNames.Add(software.Name.Trim()))
                {
                    Warning("NTL-POST-102", path + ".name", $"Le logiciel {label} figure plusieurs fois.");
                }

                var source = software.Source?.Trim();
                var isUrl = Has(source) && source.Contains("://", StringComparison.Ordinal);
                var needsNetwork = software.Kind is SoftwareKind.Winget or SoftwareKind.Chocolatey;
                switch (software.Kind)
                {
                    case SoftwareKind.Msi or SoftwareKind.Exe or SoftwareKind.Msix or SoftwareKind.PowerShell when !Has(source):
                        Error("NTL-POST-103", path + ".source", $"Logiciel {label} : fichier d'installation (« source ») manquant.");
                        break;
                    case SoftwareKind.Winget or SoftwareKind.Chocolatey when !Has(software.PackageId):
                        Error("NTL-POST-104", path + ".packageId", $"Logiciel {label} : identifiant du paquet (« packageId ») manquant.");
                        break;
                    case SoftwareKind.Winget or SoftwareKind.Chocolatey when !PostSetupAnalyzer.IsPackageId(software.PackageId!):
                        Error("NTL-POST-123", path + ".packageId", $"Logiciel {label} : identifiant de paquet {Show(software.PackageId)} invalide (lettres, chiffres, « . », « _ », « + » et « - » uniquement).");
                        break;
                    case SoftwareKind.Winget or SoftwareKind.Chocolatey when Has(software.Version) && !PostSetupAnalyzer.IsPackageVersion(software.Version):
                        Error("NTL-POST-123", path + ".version", $"Logiciel {label} : version de paquet {Show(software.Version)} invalide.");
                        break;
                    case SoftwareKind.Command when !Has(software.Arguments) && !Has(source):
                        Error("NTL-POST-103", path + ".arguments", $"Logiciel {label} : ligne de commande manquante.");
                        break;
                }

                if (Has(software.Sha256) && !PostSetupAnalyzer.IsSha256(software.Sha256))
                {
                    Error("NTL-POST-122", path + ".sha256", $"Logiciel {label} : empreinte SHA-256 invalide (64 caractères hexadécimaux attendus).");
                }

                if (isUrl)
                {
                    needsNetwork = true;
                    if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
                    {
                        Error("NTL-POST-106", path + ".source", $"Logiciel {label} : adresse {Show(source)} non prise en charge (fichier local ou URL https attendus).");
                    }
                    else if (uri.Scheme == Uri.UriSchemeHttp)
                    {
                        Error("NTL-POST-105", path + ".source", $"Logiciel {label} : téléchargement en http refusé, le fichier pourrait être altéré en chemin. Utilisez https ou un fichier local.");
                    }
                    else if (!PostSetupAnalyzer.IsSafeHttpsUrl(source))
                    {
                        Error("NTL-POST-121", path + ".source", $"Logiciel {label} : l'adresse contient des identifiants, qui seraient écrits en clair dans l'image. Utilisez un fichier local.");
                    }

                    if (software.CopyWholeFolder)
                    {
                        Warning("NTL-POST-120", path + ".copyWholeFolder", $"Logiciel {label} : « copyWholeFolder » est ignoré pour une URL (seul le fichier est téléchargé).");
                    }
                }
                else if (Has(source) && software.CopyWholeFolder && WinPath.IsRooted(source) && PostSetupAnalyzer.IsRootFolder(WinPath.GetDirectoryName(WinPath.Normalize(source))))
                {
                    Error("NTL-POST-124", path + ".copyWholeFolder", $"Logiciel {label} : « copyWholeFolder » copierait toute la racine du lecteur ou du partage. Placez l'installateur dans son propre dossier.");
                }
                else if (Has(source) && ExpectedExtensions(software.Kind) is { } extensions
                    && !extensions.Contains(WinPath.GetExtension(source), StringComparer.OrdinalIgnoreCase))
                {
                    Warning("NTL-POST-107", path + ".source", $"Logiciel {label} : extension inattendue pour le type « {CamelCase(software.Kind.ToString())} » ({FormatList(extensions)} attendu).");
                }

                if (needsNetwork && !ps.WaitForNetwork)
                {
                    Warning("NTL-POST-108", path, $"Logiciel {label} : il a besoin du réseau alors que « waitForNetwork » est désactivé.");
                }

                if (software.Phase == PostSetupPhase.FirstLogon)
                {
                    firstLogon.Add(label);
                }

                if (software.Phase == PostSetupPhase.EveryUserFirstLogon && software.Kind is SoftwareKind.Msi or SoftwareKind.Exe or SoftwareKind.Msix or SoftwareKind.Chocolatey)
                {
                    Warning(
                        "NTL-POST-111",
                        path + ".phase",
                        $"Logiciel {label} : la phase « everyUserFirstLogon » s'exécute sans élévation pour chaque utilisateur ; un installateur pour "
                        + "la machine y échouera. Utilisez « setupComplete ».");
                }

                CheckTimeout(software.TimeoutMinutes, path, $"Logiciel {label}");
                if (software.SuccessExitCodes is not { Count: > 0 })
                {
                    Warning("NTL-POST-113", path + ".successExitCodes", $"Logiciel {label} : aucun code de sortie de réussite, seul 0 sera accepté (0, 3010 et 1641 par défaut).");
                }
            }

            if (Items(ps.Software).Any(s => s.Item is { Enabled: true, Kind: SoftwareKind.Chocolatey }) && !PostSetupAnalyzer.IsSafeHttpsUrl(ps.ChocolateyBootstrapUrl))
            {
                Error("NTL-POST-125", "postSetup.chocolateyBootstrapUrl", $"Script d'installation de Chocolatey {Show(ps.ChocolateyBootstrapUrl)} : URL https sans identifiants attendue.");
            }

            var scriptNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (i, script) in Items(ps.Scripts))
            {
                if (!script.Enabled)
                {
                    continue;
                }

                var path = Index("postSetup.scripts", i);
                var label = Has(script.Name) ? Show(script.Name) : $"n° {Number(i + 1)}";
                if (!Has(script.Name))
                {
                    Warning("NTL-POST-114", path + ".name", $"Script {label} sans nom : les journaux lui donneront un nom générique (« Script » et un numéro).");
                }
                else if (!scriptNames.Add(script.Name.Trim()))
                {
                    Warning("NTL-POST-102", path + ".name", $"Le script {label} figure plusieurs fois.");
                }

                if (!Has(script.Path) && !Has(script.Content))
                {
                    Error("NTL-POST-115", path, $"Script {label} : ni fichier (« path ») ni contenu (« content »).");
                }
                else if (Has(script.Path) && Has(script.Content))
                {
                    Warning("NTL-POST-116", path + ".path", $"Script {label} : le contenu en ligne est utilisé, le fichier indiqué est ignoré.");
                }
                else if (Has(script.Path))
                {
                    string[] extensions = script.Kind == ScriptKind.PowerShell ? [".ps1"] : [".cmd", ".bat"];
                    if (!extensions.Contains(WinPath.GetExtension(script.Path.Trim()), StringComparer.OrdinalIgnoreCase))
                    {
                        Warning("NTL-POST-117", path + ".path", $"Script {label} : extension {FormatList(extensions)} attendue pour le type « {CamelCase(script.Kind.ToString())} ».");
                    }
                }

                CheckTimeout(script.TimeoutMinutes, path, $"Script {label}");
                if (script.Phase == PostSetupPhase.FirstLogon)
                {
                    firstLogon.Add(label);
                }
            }

            if (firstLogon.Count > 0 && !GeneratedAnswerFile)
            {
                Warning(
                    UsesCustomAnswerFile ? "NTL-POST-110" : "NTL-POST-109",
                    "postSetup",
                    $"Phase « firstLogon » ({FormatList(firstLogon)}) "
                    + (UsesCustomAnswerFile
                        ? "avec un fichier de réponses personnalisé, dans lequel NTLike n'ajoute rien"
                        : "sans fichier de réponses produit")
                    + " : le script est lancé par une valeur RunOnce, donc à la première ouverture de session d'un administrateur seulement. Choisissez la phase "
                    + "« setupComplete » si ces éléments n'ont pas besoin d'une session"
                    + (UsesCustomAnswerFile ? "." : ", ou activez « unattend »."));
            }

            if (ps.WaitForNetwork && ps.NetworkTimeoutSeconds < 1)
            {
                Error("NTL-POST-118", "postSetup.networkTimeoutSeconds", "Délai d'attente du réseau d'au moins 1 seconde attendu.");
            }

            if (PostSetupAnalyzer.NormalizeLogDirectory(ps.LogDirectory) is null)
            {
                Warning(
                    "NTL-POST-119",
                    "postSetup.logDirectory",
                    $"Dossier des journaux {Show(ps.LogDirectory)} refusé : chemin local absolu attendu, sans accent ni « & | < > ^ \" ! ». Le dossier par défaut "
                    + $"sera utilisé ({PostSetupPaths.DefaultLogDirectory}).");
            }
        }

        /// <summary>Délai maximal d'une étape : 0 ou moins signifie « illimité ».</summary>
        private void CheckTimeout(int minutes, string path, string what)
        {
            if (minutes < 1)
            {
                Warning("NTL-POST-112", path + ".timeoutMinutes", $"{what} : délai illimité ; bloqué (fenêtre invisible en attente), il bloquerait toute la post-installation.");
            }
        }

        private static string[]? ExpectedExtensions(SoftwareKind kind) => kind switch
        {
            SoftwareKind.Msi => [".msi"],
            SoftwareKind.Exe => [".exe"],
            SoftwareKind.Msix => [".msix", ".msixbundle", ".appx", ".appxbundle"],
            SoftwareKind.PowerShell => [".ps1"],
            _ => null,
        };
    }
}

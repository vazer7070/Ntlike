using System.Text.RegularExpressions;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    /// <summary>Caractères refusés dans un nom de groupe de travail.</summary>
    internal const string WorkgroupForbiddenCharacters = "\"/\\[]:;|=,+*?<>";

    [GeneratedRegex(@"^(?=.{1,253}$)[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?)*$", RegexOptions.CultureInvariant)]
    private static partial Regex DomainName();

    [GeneratedRegex(@"^(OU|CN)=[^,]+(,\s*(OU|CN|DC)=[^,]+)*,\s*DC=[^,]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DistinguishedName();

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
                    else if (workgroup.Length > 15 || workgroup.IndexOfAny(WorkgroupForbiddenCharacters.ToCharArray()) >= 0)
                    {
                        Error("NTL-DOM-101", "domain.workgroup", $"Nom de groupe de travail {Show(workgroup)} invalide : 15 caractères au plus, sans \" / \\ [ ] : ; | = , + * ? < >.");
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
                        Error("NTL-DOM-115", "domain.mode", "Jonction déléguée au client FOG alors que l'intégration FOG est désactivée (deployment.fog.enabled).");
                    }
                    else if (Fog!.InstallClient == false)
                    {
                        Error("NTL-DOM-116", "deployment.fog.installClient", "Jonction déléguée au client FOG alors que le client FOG n'est pas installé (deployment.fog.installClient).");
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

            if (d.Mode == DomainJoinMode.Unattend)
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

                if (d.RetryCount < 1 || d.RetryDelaySeconds < 0)
                {
                    Error("NTL-DOM-114", "domain.retryCount", "Nouvelles tentatives de jonction : au moins 1 tentative et un délai positif ou nul attendus.");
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

            CheckLocalAdministrators(d, joins);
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
                var reminst = WdsEnabled && Wds!.AttachUnattend && d.BlobMethod == OfflineBlobMethod.Unattend && GeneratedAnswerFile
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
            else if (!DomainName().IsMatch(domain))
            {
                Error("NTL-DOM-106", "domain.domain", $"Nom de domaine {Show(domain)} invalide : nom DNS attendu (ex. « corp.contoso.local »).");
            }
            else if (!domain.Contains('.', StringComparison.Ordinal))
            {
                Warning("NTL-DOM-107", "domain.domain", $"Nom de domaine {Show(domain)} sur un seul niveau : préférez le nom DNS complet (ex. « corp.contoso.local »).");
            }

            if (Has(d.OrganizationalUnit) && !DistinguishedName().IsMatch(d.OrganizationalUnit.Trim()))
            {
                Warning("NTL-DOM-108", "domain.organizationalUnit", $"Unité d'organisation {Show(d.OrganizationalUnit)} : nom distinctif attendu (ex. « OU=Postes,DC=corp,DC=contoso,DC=local »).");
            }
        }

        private void CheckJoinCredentials(DomainJoinOptions d)
        {
            if (!Has(d.Username))
            {
                Error("NTL-DOM-103", "domain.username", "Compte de jonction manquant : indiquez un compte délégué aux seuls droits de jonction.");
            }
            else if (d.Mode == DomainJoinMode.Unattend && d.Username.Contains('\\', StringComparison.Ordinal))
            {
                Error(
                    "NTL-DOM-105",
                    "domain.username",
                    "La jonction par fichier de réponses refuse la forme DOMAINE\\compte : indiquez le nom seul (ou l'UPN) et, si besoin, « credentialDomain ».");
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
                Warning("NTL-DOM-118", "domain.localAdministrators", "Des comptes du domaine sont ajoutés aux administrateurs locaux sans jonction au domaine : ils ne seront pas résolus.");
            }

            foreach (var (i, member) in Items(members))
            {
                var path = Index("domain.localAdministrators", i);
                if (!Has(member))
                {
                    Error("NTL-DOM-120", path, "Entrée vide dans la liste des administrateurs locaux.");
                }
                else if (!member.Contains('\\', StringComparison.Ordinal) && !member.Contains('@', StringComparison.Ordinal))
                {
                    Warning("NTL-DOM-119", path, $"Administrateur local {Show(member)} : indiquez « DOMAINE\\groupe » ou « groupe@domaine ».");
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
                    Error("NTL-POST-101", path + ".name", "Logiciel sans nom.");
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
                    case SoftwareKind.Command when !Has(software.Arguments) && !Has(source):
                        Error("NTL-POST-103", path + ".arguments", $"Logiciel {label} : ligne de commande manquante.");
                        break;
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
                        Warning("NTL-POST-105", path + ".source", $"Logiciel {label} : téléchargement en http non chiffré, le fichier peut être altéré en chemin. Utilisez https.");
                    }

                    if (software.CopyWholeFolder)
                    {
                        Error("NTL-POST-120", path + ".copyWholeFolder", $"Logiciel {label} : « copyWholeFolder » ne s'applique qu'à un fichier local, pas à une URL.");
                    }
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

                if (software.TimeoutMinutes < 1)
                {
                    Error("NTL-POST-112", path + ".timeoutMinutes", $"Logiciel {label} : délai maximal d'au moins 1 minute attendu.");
                }

                if (software.SuccessExitCodes is not { Count: > 0 })
                {
                    Error("NTL-POST-113", path + ".successExitCodes", $"Logiciel {label} : aucun code de sortie de réussite (0, 3010, 1641 par défaut).");
                }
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
                    Error("NTL-POST-114", path + ".name", "Script sans nom.");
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

                if (script.Phase == PostSetupPhase.FirstLogon)
                {
                    firstLogon.Add(label);
                }
            }

            if (firstLogon.Count > 0 && !GeneratedAnswerFile)
            {
                if (UsesCustomAnswerFile)
                {
                    Warning(
                        "NTL-POST-110",
                        "postSetup",
                        $"Phase « firstLogon » ({FormatList(firstLogon)}) avec un fichier de réponses personnalisé : ajoutez-y vous-même l'appel "
                        + "du script de première ouverture de session.");
                }
                else
                {
                    Error(
                        "NTL-POST-109",
                        "postSetup",
                        $"Phase « firstLogon » ({FormatList(firstLogon)}) : elle passe par le fichier de réponses, qui n'est pas produit. "
                        + "Activez « unattend » ou choisissez la phase « setupComplete ».");
                }
            }

            if (ps.WaitForNetwork && ps.NetworkTimeoutSeconds < 1)
            {
                Error("NTL-POST-118", "postSetup.networkTimeoutSeconds", "Délai d'attente du réseau d'au moins 1 seconde attendu.");
            }

            if (!Has(ps.LogDirectory) || (!WinPath.IsRooted(ps.LogDirectory.Trim()) && !ps.LogDirectory.TrimStart().StartsWith('%')))
            {
                Error("NTL-POST-119", "postSetup.logDirectory", $"Dossier des journaux {Show(ps.LogDirectory)} : chemin absolu attendu sur le poste (ex. « C:\\Windows\\Logs\\NTLike »).");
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

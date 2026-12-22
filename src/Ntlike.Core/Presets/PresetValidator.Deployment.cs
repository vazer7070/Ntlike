using System.Text.RegularExpressions;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Network;
using Ntlike.Core.Deployment.Wds;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    /// <summary>Caractères refusés dans l'étiquette d'un ISO.</summary>
    internal const string IsoLabelForbiddenCharacters = "\"\\/:*?<>|";

    /// <summary>Identifiants de systèmes d'exploitation connus de FOG.</summary>
    internal static readonly int[] FogOsIds = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 50, 51, 99];

    /// <summary>Identifiants FOG des systèmes visés par NTLike : Windows 10 (9), Windows 11 (10), Windows Server (11).</summary>
    internal static readonly int[] FogWindowsOsIds = [9, 10, 11];

    /// <summary>Système « Other » : FOS n'y écrit pas le nom d'ordinateur hors ligne et y refuse les images redimensionnables.</summary>
    internal const int FogOtherOsId = 99;

    private static readonly string[] FogReservedImagePaths = [".", "..", ".chunks", ".fog-pull", "postdownloadscripts", "dev"];

    [GeneratedRegex(@"^fog_[0-9a-f]{128}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FogBearerToken();

    [GeneratedRegex(@"^[A-Za-z0-9+/]{16,}={0,2}$", RegexOptions.CultureInvariant)]
    private static partial Regex FogLegacyToken();

    [GeneratedRegex(@"^[A-Za-z0-9_-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex FogPortableImagePath();

    [GeneratedRegex(@"^[A-Z0-9_]+$", RegexOptions.CultureInvariant)]
    private static partial Regex PortableIsoLabel();

    private sealed partial class Checker
    {
        private void CheckOutput()
        {
            if (P.Output is { } o)
            {
                if (o.SplitImage && o.Compression == CompressionKind.Recovery)
                {
                    Error("NTL-MEDIA-101", "output.splitImage", "Le découpage (.swm) est impossible avec la compression « recovery » (ESD) : choisissez « maximum » ou « fast ».");
                }

                if (o.SplitImage && o.SplitSizeMb < 1)
                {
                    Error("NTL-MEDIA-102", "output.splitSizeMb", $"Taille de découpage {Number(o.SplitSizeMb)} Mo invalide : 1 Mo au minimum, 3800 conseillé.");
                }
                else if (o.SplitImage && o.SplitSizeMb >= 4096)
                {
                    Warning(
                        "NTL-MEDIA-109",
                        "output.splitSizeMb",
                        $"Taille de découpage {Number(o.SplitSizeMb)} Mo : au-delà de 4095 Mo, les fichiers .swm ne tiennent pas sur une clé USB en FAT32 (3800 conseillé).");
                }

                var indexes = new HashSet<int>();
                foreach (var (i, rename) in Items(o.Renames))
                {
                    var path = Index("output.renames", i);
                    if (rename.Index < 1)
                    {
                        Error("NTL-MEDIA-104", path + ".index", $"Index d'édition {Number(rename.Index)} invalide : 1 ou plus attendu.");
                    }
                    else if (!indexes.Add(rename.Index))
                    {
                        Error("NTL-MEDIA-103", path + ".index", $"L'édition {Number(rename.Index)} est renommée plusieurs fois.");
                    }

                    if (!Has(rename.Name) && !Has(rename.Description))
                    {
                        Warning("NTL-MEDIA-105", path, $"Renommage de l'édition {Number(rename.Index)} sans nom ni description : sans effet.");
                    }
                }

                CheckIso(o);
            }

            if (P.BootImage is { } boot)
            {
                if (boot.Enabled && !boot.ProcessWinPE && !boot.ProcessSetup)
                {
                    Warning("NTL-MEDIA-107", "bootImage", "Traitement de boot.wim activé sans index à traiter : activez « processWinPE » ou « processSetup ».");
                }

                if (boot.BypassHardwareRequirements && !ProcessesBootSetup)
                {
                    Warning(
                        "NTL-MEDIA-108",
                        "bootImage.bypassHardwareRequirements",
                        "Le contournement des exigences matérielles s'applique au programme d'installation (boot.wim, index 2) : activez "
                        + "« bootImage.enabled » et « processSetup ».");
                }
            }
        }

        private void CheckIso(OutputOptions o)
        {
            if (!o.CreateIso)
            {
                if (Has(o.IsoPath))
                {
                    Info("NTL-ISO-107", "output.isoPath", "Chemin de l'ISO ignoré : la création d'ISO est désactivée (output.createIso).");
                }

                return;
            }

            var label = o.IsoLabel?.Trim() ?? string.Empty;
            if (label.Length == 0)
            {
                Error("NTL-ISO-101", "output.isoLabel", "Étiquette de l'ISO vide.");
            }
            else if (label.Length > 32)
            {
                Error("NTL-ISO-102", "output.isoLabel", $"Étiquette de l'ISO de {Number(label.Length)} caractères : 32 au maximum.");
            }
            else if (label.Any(c => char.IsControl(c) || IsoLabelForbiddenCharacters.Contains(c)))
            {
                Error("NTL-ISO-103", "output.isoLabel", $"Étiquette {Show(label)} : caractères \" \\ / : * ? < > | et caractères de contrôle interdits.");
            }
            else if (!PortableIsoLabel().IsMatch(label))
            {
                Warning("NTL-ISO-104", "output.isoLabel", $"Étiquette {Show(label)} : majuscules, chiffres et « _ » conseillés (certains micrologiciels et outils n'acceptent que ceux-ci).");
            }

            if (Has(o.IsoPath))
            {
                if (!WinPath.GetExtension(o.IsoPath.Trim()).Equals(".iso", StringComparison.OrdinalIgnoreCase))
                {
                    Warning("NTL-ISO-105", "output.isoPath", $"Chemin de l'ISO {Show(o.IsoPath)} : extension .iso attendue.");
                }

                if (o.IsoPath.Contains("{mount}", StringComparison.OrdinalIgnoreCase))
                {
                    Error("NTL-ISO-106", "output.isoPath", "Le jeton {mount} n'est pas disponible lors de la création de l'ISO (image démontée) : utilisez {output}.");
                }
            }
        }

        private void CheckFog()
        {
            if (Fog is not { Enabled: true } f)
            {
                return;
            }

            if (!FogServerAddress.TryParse(f.ServerUrl, out var server))
            {
                Error("NTL-FOG-101", "deployment.fog.serverUrl", $"Adresse du serveur FOG {Show(f.ServerUrl)} invalide : adresse de l'interface web attendue (ex. « https://fog.exemple.local/fog »).");
            }
            else
            {
                if (!server.IsHttps && (IsSet(f.ApiToken) || IsSet(f.UserToken) || IsSet(f.OAuthClientSecret)))
                {
                    Warning(
                        "NTL-FOG-102",
                        "deployment.fog.serverUrl",
                        "Les identifiants de l'API FOG transiteraient en clair (http) : "
                        + (f.AllowInsecureHttp ? "« allowInsecureHttp » l'autorise, mais " : "NTLike ne les envoie pas sans « allowInsecureHttp », et ")
                        + "FOG 1.8 les refuse hors https (sauf FOG_API_ALLOW_HTTP=1 sur le serveur). Utilisez une adresse https.");
                }

                if (server.Host.Equals("fog-server", StringComparison.OrdinalIgnoreCase))
                {
                    Warning("NTL-FOG-103", "deployment.fog.serverUrl", "Adresse du serveur FOG par défaut (« fog-server ») : indiquez celle de votre serveur.");
                }
            }

            if (f.IgnoreCertificateErrors)
            {
                Warning("NTL-FOG-104", "deployment.fog.ignoreCertificateErrors", "Les erreurs de certificat sont ignorées : un tiers pourrait intercepter les jetons. Installez plutôt le certificat du serveur.");
            }

            CheckFogToken(f.ApiToken, "deployment.fog.apiToken", "jeton d'API");
            CheckFogToken(f.UserToken, "deployment.fog.userToken", "jeton utilisateur");
            CheckFogCredentials(f);
            if (f.InstallClient)
            {
                CheckFogClient(f);
            }

            if (Has(f.ImageName) && f.ImageName.Trim().Length > 40)
            {
                Error("NTL-FOG-110", "deployment.fog.imageName", $"Nom d'image FOG de {Number(f.ImageName.Trim().Length)} caractères : 40 au maximum.");
            }

            if (Has(f.ImagePath))
            {
                var imagePath = f.ImagePath.Trim();
                if (imagePath.Any(char.IsControl) || imagePath.IndexOfAny(['/', '\\']) >= 0
                    || FogReservedImagePaths.Contains(imagePath, StringComparer.OrdinalIgnoreCase))
                {
                    Error("NTL-FOG-111", "deployment.fog.imagePath", $"Dossier d'image FOG {Show(imagePath)} refusé : nom de dossier simple attendu (ni « / », ni nom réservé).");
                }
                else if (!FogPortableImagePath().IsMatch(imagePath))
                {
                    Warning("NTL-FOG-112", "deployment.fog.imagePath", $"Dossier d'image FOG {Show(imagePath)} : lettres, chiffres, « - » et « _ » conseillés.");
                }
            }

            if (f.OsId is { } osId)
            {
                if (!FogOsIds.Contains(osId))
                {
                    Error("NTL-FOG-113", "deployment.fog.osId", $"Identifiant de système FOG {Number(osId)} inconnu (9 = Windows 10, 10 = Windows 11, 11 = Windows Server).");
                }
                else if (osId == FogOtherOsId)
                {
                    Warning(
                        "NTL-FOG-122",
                        "deployment.fog.osId",
                        "Système FOG 99 (« Other ») : FOG n'écrit alors aucun nom d'ordinateur dans le registre du disque déployé (le réglage "
                        + "FOG_CHANGE_HOSTNAME_EARLY reste sans effet) et refuse de capturer ou de déployer une image redimensionnable (type 1, "
                        + "celui utilisé par défaut). Indiquez 9 (Windows 10), 10 (Windows 11) ou 11 (Windows Server).");
                }
                else if (!FogWindowsOsIds.Contains(osId))
                {
                    Warning("NTL-FOG-121", "deployment.fog.osId", $"Identifiant de système FOG {Number(osId)} : 9 (Windows 10), 10 (Windows 11) ou 11 (Windows Server) attendu pour une image Windows récente.");
                }
            }

            if (f.ImageTypeId is { } imageType && imageType is < 1 or > 4)
            {
                Error("NTL-FOG-114", "deployment.fog.imageTypeId", $"Type d'image FOG {Number(imageType)} inconnu (1 à 4).");
            }

            if (f.PartitionTypeId is { } partitionType && partitionType is < 1 or > 12)
            {
                Error("NTL-FOG-114", "deployment.fog.partitionTypeId", $"Type de partition FOG {Number(partitionType)} inconnu (1 à 12).");
            }

            if (f.StorageGroupId is { } storageGroup && storageGroup < 1)
            {
                Error("NTL-FOG-115", "deployment.fog.storageGroupId", $"Groupe de stockage FOG {Number(storageGroup)} invalide : 1 ou plus attendu.");
            }

            if (f.GenerateIpxeMenu && !NetworkEnabled)
            {
                Warning("NTL-FOG-116", "deployment.fog.generateIpxeMenu", "L'entrée de menu iPXE démarre le kit de déploiement réseau, qui n'est pas activé (deployment.network.enabled).");
            }

            if (f.GenerateIpxeMenu)
            {
                if (Has(f.IpxeFilesBaseUrl) && !FogIpxe.IsValidBaseUrl(f.IpxeFilesBaseUrl))
                {
                    Error("NTL-FOG-128", "deployment.fog.ipxeFilesBaseUrl", $"Adresse des fichiers du kit pour iPXE {Show(f.IpxeFilesBaseUrl)} invalide : URL http(s) ou variable iPXE « ${{…}} », en ASCII et sans espace.");
                }

                var name = f.IpxeMenuEntryName?.Trim() ?? string.Empty;
                if (new FogPxeMenuEntryDefinition { Name = name, Params = FogIpxe.WimbootScript() }.Validate() is { Count: > 0 } problems)
                {
                    Error("NTL-FOG-128", "deployment.fog.ipxeMenuEntryName", "Entrée du menu iPXE : " + problems[0]);
                }
            }

            if (f.GenerateSnapins && !Items(P.PostSetup?.Software).Any(s => s.Item.Enabled))
            {
                Warning("NTL-FOG-117", "deployment.fog.generateSnapins", "Génération de snapins FOG sans logiciel de post-installation activé.");
            }

            if (!f.InstallClient && !f.GenerateCaptureKit && !f.GenerateIpxeMenu && !f.GenerateSnapins)
            {
                Warning("NTL-FOG-118", "deployment.fog", "Intégration FOG activée sans rien à produire (client, kit de capture, menu iPXE ou snapins).");
            }

            if (f.GenerateCaptureKit && !Items(P.Registry?.Tweaks).Any(t => string.Equals(t.Item.Trim(), "system.prevent-device-encryption", StringComparison.OrdinalIgnoreCase)))
            {
                Info(
                    "NTL-FOG-120",
                    "registry.tweaks",
                    "Image de référence FOG : ajoutez le réglage « system.prevent-device-encryption » pour éviter le chiffrement automatique "
                    + "du disque, qui empêcherait la capture.");
            }

            // Post-installation exécutée sur la machine de référence, puis supprimée : elle ne se répète pas sur les postes déployés.
            if (f.GenerateCaptureKit && P.Domain?.Mode == DomainJoinMode.PostSetup)
            {
                Warning(
                    "NTL-FOG-123",
                    "domain.mode",
                    "Jonction après l'installation avec le kit de capture FOG : seule la machine de référence est jointe, les postes déployés à partir "
                    + "de son image ne le seront pas. Confiez la jonction au client FOG (« fogClient ») ou au fichier de réponses (« unattend ») ; "
                    + "si vous ne capturez pas d'image, désactivez « deployment.fog.generateCaptureKit ».");
            }

            if (f.GenerateCaptureKit && UnattendEnabled && !UsesCustomAnswerFile && U!.ComputerNameMode == ComputerNameMode.Pattern
                && P.PostSetup?.DeletePayloadWhenDone != false)
            {
                Warning(
                    "NTL-FOG-124",
                    "unattend.computerNameMode",
                    "Modèle de nom avec le kit de capture FOG : seule la machine de référence reçoit ce nom, les postes déployés à partir de son image "
                    + "ont un nom aléatoire jusqu'à ce que le client FOG leur donne celui de leur hôte. Si vous ne capturez pas d'image, désactivez "
                    + "« deployment.fog.generateCaptureKit ».");
            }
        }

        /// <summary>Valeurs exigées par la méthode d'authentification à l'API (déduite des valeurs en mode automatique).</summary>
        private void CheckFogCredentials(FogOptions f)
        {
            const string api = "deployment.fog.apiToken";
            const string user = "deployment.fog.userToken";
            void Missing(string path, string message) => Warning("NTL-FOG-106", path, message + " : les commandes NTLike qui utilisent l'API FOG échoueraient.");

            switch (f.AuthMode)
            {
                case FogAuthMode.BearerToken when !IsSet(f.ApiToken):
                    Missing(api, "Authentification par jeton porteur sans jeton d'API");
                    break;

                case FogAuthMode.OAuthClientCredentials when !Has(f.OAuthClientId):
                    Missing("deployment.fog.oAuthClientId", "Authentification OAuth sans identifiant de client");
                    break;

                case FogAuthMode.OAuthClientCredentials when !IsSet(f.OAuthClientSecret):
                    Missing("deployment.fog.oAuthClientSecret", "Authentification OAuth sans secret de client");
                    break;

                case FogAuthMode.LegacyTokens when !IsSet(f.ApiToken) || !IsSet(f.UserToken):
                    Missing(IsSet(f.ApiToken) ? user : api, "Authentification historique sans les deux jetons (fog-api-token et fog-user-token)");
                    break;

                case FogAuthMode.Auto when Has(f.OAuthClientId) && IsSet(f.OAuthClientSecret):
                    break;

                case FogAuthMode.Auto when Has(f.OAuthClientId) != IsSet(f.OAuthClientSecret):
                    Missing(
                        Has(f.OAuthClientId) ? "deployment.fog.oAuthClientSecret" : "deployment.fog.oAuthClientId",
                        "Client OAuth incomplet (identifiant et secret attendus ensemble)");
                    break;

                case FogAuthMode.Auto when IsSet(f.UserToken) && !IsSet(f.ApiToken):
                    Missing(api, "Jeton utilisateur sans jeton d'API (l'API historique exige les deux)");
                    break;

                // Un jeton d'API seul et illisible ici (variable, saisie, DPAPI) peut être un jeton « fog_… » de l'API v1, qui suffit.
                case FogAuthMode.Auto when !IsSet(f.UserToken) && f.ApiToken is { Storage: SecretStorage.Plain } plain
                    && IsSet(plain) && !FogBearerToken().IsMatch(plain.Data!.Trim()):
                    Missing(user, "Jeton d'API de l'API historique sans jeton utilisateur (seul un jeton « fog_… » de l'API v1 suffit à lui seul)");
                    break;
            }
        }

        /// <summary>Client FOG installé dans l'image : mêmes refus que la planification.</summary>
        private void CheckFogClient(FogOptions f)
        {
            const string msi = "deployment.fog.clientMsiPath";
            const string url = "deployment.fog.clientDownloadUrl";
            const string hash = "deployment.fog.clientMsiSha256";
            if (Has(f.ClientServerAddress) && (f.ClientServerAddress.Contains("://", StringComparison.Ordinal) || f.ClientServerAddress.Trim().Any(c => c is '/' or '\\' or '"' || char.IsWhiteSpace(c))))
            {
                Error("NTL-FOG-107", "deployment.fog.clientServerAddress", $"Adresse du client {Show(f.ClientServerAddress)} : nom d'hôte ou adresse IP seul attendu (sans http:// ni chemin).");
            }

            if (Has(f.ClientMsiPath))
            {
                if (!WinPath.GetExtension(f.ClientMsiPath.Trim()).Equals(".msi", StringComparison.OrdinalIgnoreCase))
                {
                    Error("NTL-FOG-108", msi, $"Client FOG {Show(f.ClientMsiPath)} : paquet .msi attendu.");
                }
            }
            else if (!Has(f.ClientDownloadUrl))
            {
                Error(
                    "NTL-FOG-125",
                    msi,
                    "Client FOG à installer sans paquet : indiquez le MSI (« clientMsiPath ») ou son adresse (« clientDownloadUrl »), ou désactivez « installClient ».");
            }
            else if (!IsHttpUrl(f.ClientDownloadUrl, out var address))
            {
                Error("NTL-FOG-126", url, $"Adresse du client FOG {Show(f.ClientDownloadUrl)} invalide : URL https attendue.");
            }
            else if (address!.Scheme == Uri.UriSchemeHttp && !Has(f.ClientMsiSha256))
            {
                Error("NTL-FOG-126", url, "Téléchargement du client FOG en http non chiffré : utilisez https, ou indiquez l'empreinte du MSI (« clientMsiSha256 »).");
            }

            if (Has(f.ClientMsiSha256) && FogClientPlanner.NormalizeSha256(f.ClientMsiSha256) is null)
            {
                Error("NTL-FOG-127", hash, "Empreinte du MSI du client FOG invalide : SHA-256 attendu (64 caractères hexadécimaux).");
            }

            if (f.ClientKind == FogClientKind.Agent && Has(f.CaFingerprint) && !FogCertificatePinning.TryNormalizeFingerprint(f.CaFingerprint, out _))
            {
                Error("NTL-FOG-127", "deployment.fog.caFingerprint", "Empreinte de l'autorité de FOG invalide : SHA-256 attendu (64 caractères hexadécimaux, « : » accepté).");
            }
        }

        private void CheckFogToken(SecretValue? token, string path, string what)
        {
            if (token is { Storage: SecretStorage.Plain } && !token.IsEmpty)
            {
                var value = token.Data!.Trim();
                if (!FogBearerToken().IsMatch(value) && !FogLegacyToken().IsMatch(value))
                {
                    Warning("NTL-FOG-105", path, $"Format de {what} FOG inattendu : « fog_ » suivi de 128 caractères hexadécimaux (API v1) ou jeton base64 copié depuis l'interface FOG.");
                }
            }
        }

        private void CheckWds()
        {
            if (Wds is not { Enabled: true } w)
            {
                return;
            }

            if (!Has(w.ImageGroup) || !WdsPlanner.WdsName().IsMatch(w.ImageGroup.Trim()))
            {
                Error("NTL-WDS-101", "deployment.wds.imageGroup", $"Groupe d'images WDS {Show(w.ImageGroup)} vide ou invalide : 1 à 64 caractères, sans \\ / : * ? \" < > |.");
            }

            CheckWdsServer(w);

            if (w.ConfigureClientUnattend)
            {
                Warning(
                    "NTL-WDS-102",
                    "deployment.wds.configureClientUnattend",
                    "Le mode « mains libres » de WDS est désactivé par défaut depuis les mises à jour d'avril 2026 (CVE-2026-0386) : le fichier "
                    + "de réponses client ne sera pas utilisé. Préférez le kit de déploiement réseau.");

                if (Has(w.ClientDomain) || Has(w.ClientUsername) || IsSet(w.ClientPassword))
                {
                    Warning(
                        "NTL-WDS-105",
                        "deployment.wds.clientPassword",
                        "Les identifiants du client WDS sont ignorés : NTLike ne les écrit jamais dans le fichier de réponses client, lisible sans "
                        + "authentification (CVE-2026-0386). Le client WDS les demandera ; retirez-les du preset.");
                }
            }

            if (w.AllowHandsFreeOverride)
            {
                Warning(
                    "NTL-WDS-103",
                    "deployment.wds.allowHandsFreeOverride",
                    "Réactiver le mode « mains libres » sur le serveur rouvre la vulnérabilité CVE-2026-0386 : les fichiers de réponses client du "
                    + "serveur deviennent accessibles sans authentification. À réserver à un réseau isolé.");

                if (!w.ConfigureClientUnattend)
                {
                    Warning("NTL-WDS-104", "deployment.wds.allowHandsFreeOverride", "Réactivation du mode « mains libres » sans fichier de réponses client : sans effet.");
                }
            }

            // Fichier de réponses intégré à l'image : rien n'est associé dans WDS (voir NTL-WDS-110 pour les secrets de l'image).
            if (w.ImportInstallImage && w.AttachUnattend && U?.EmbedInImage != true)
            {
                if (!UnattendEnabled)
                {
                    Warning("NTL-WDS-107", "deployment.wds.attachUnattend", "Aucun fichier de réponses à associer à l'image WDS : activez « unattend » ou désactivez « attachUnattend ».");
                }
                else
                {
                    if (JoinPasswordInAnswerFile)
                    {
                        Error(
                            "NTL-WDS-108",
                            "domain.mode",
                            "Le fichier de réponses associé à une image WDS est lisible par tout utilisateur authentifié du domaine (partage REMINST) : "
                            + "NTLike n'associe pas celui-ci, qui contient le mot de passe de jonction, et les postes ne seraient pas joints. Joignez-les "
                            + "après l'installation (compte limité à la jonction) ou par le client FOG, ou désactivez « attachUnattend ».");
                    }

                    if (HasUnattendPasswords)
                    {
                        Warning(
                            "NTL-WDS-109",
                            "deployment.wds.attachUnattend",
                            "Le fichier de réponses contient des mots de passe de comptes : NTLike ne l'associe pas à l'image WDS, car le partage REMINST est "
                            + "lisible par tout utilisateur authentifié du domaine. Intégrez-le à l'image (« embedInImage ») ou créez les comptes par la "
                            + "post-installation.");
                    }
                }
            }

            if (w.ImportInstallImage
                && ((U?.EmbedInImage == true && UnattendEnabled && (HasUnattendPasswords || JoinPasswordInAnswerFile))
                    || P.Domain?.Mode == DomainJoinMode.PostSetup))
            {
                Warning(
                    "NTL-WDS-110",
                    "deployment.wds",
                    "L'image importée dans WDS est lisible sur le partage REMINST par tout utilisateur authentifié : les secrets intégrés à "
                    + "l'image (fichier de réponses, jonction après installation) peuvent en être extraits.");
            }

            if (w.ImportBootImage && !Has(w.BootImagePath) && !NetworkEnabled && (Build is null || Build >= 22000))
            {
                Warning(
                    "NTL-WDS-111",
                    "deployment.wds.importBootImage",
                    "WDS refuse le boot.wim du support de Windows 11 (et des versions récentes de Windows Server) : importez le WinPE du kit de "
                    + "déploiement réseau (deployment.network.enabled) ou une autre image de démarrage (« bootImagePath »).");
            }

            if (w.ImportInstallImage && P.Output?.Compression == CompressionKind.Recovery)
            {
                Error("NTL-WDS-112", "output.compression", "WDS n'importe pas les images ESD (compression « recovery ») : choisissez « maximum » ou « fast ».");
            }
            else if (w.ImportInstallImage && P.Output?.SplitImage == true)
            {
                Error("NTL-WDS-112", "output.splitImage", "WDS n'importe pas les images découpées (.swm) : désactivez « splitImage ».");
            }
        }

        /// <summary>Serveur, dossier de transit et images : mêmes refus que la planification.</summary>
        private void CheckWdsServer(WdsOptions w)
        {
            const string server = "deployment.wds.server";
            if (w.UseRemoting && !Has(w.Server))
            {
                Error("NTL-WDS-113", server, "Exécution à distance demandée sans serveur WDS (deployment.wds.server).");
            }

            if (Has(w.Server) && !WdsPlanner.HostName().IsMatch(w.Server.Trim()))
            {
                Error("NTL-WDS-115", server, $"Serveur WDS {Show(w.Server)} invalide : nom d'hôte ou adresse IP attendu.");
            }

            if (w.RunImport && Has(w.Server) && !w.UseRemoting)
            {
                Error(
                    "NTL-WDS-114",
                    "deployment.wds.useRemoting",
                    "Import demandé (« runImport ») vers un serveur WDS sans « useRemoting » : les commandes s'exécuteraient sur ce poste. Activez « useRemoting », "
                    + "ou videz « server » si ce poste est le serveur WDS.");
            }

            if (!Has(w.StagingPath) || !WdsPlanner.LocalPath().IsMatch(w.StagingPath.Trim()))
            {
                Error("NTL-WDS-115", "deployment.wds.stagingPath", $"Dossier de transit WDS {Show(w.StagingPath)} invalide : chemin local absolu du serveur attendu (ex. « C:\\NTLikeStaging »).");
            }

            if (w.InstallImageIndex is { } index && index < 1)
            {
                Error("NTL-WDS-115", "deployment.wds.installImageIndex", $"Index d'image {Number(index)} invalide : 1 ou plus attendu.");
            }

            if (Has(w.InstallImageName) && !WdsPlanner.WdsImageName().IsMatch(w.InstallImageName.Trim()))
            {
                Error("NTL-WDS-115", "deployment.wds.installImageName", $"Nom d'image WDS {Show(w.InstallImageName)} invalide : 1 à 128 caractères, sans caractère de contrôle.");
            }

            if (w.ImportBootImage && Has(w.BootImagePath) && !WinPath.GetExtension(w.BootImagePath.Trim()).Equals(".wim", StringComparison.OrdinalIgnoreCase))
            {
                Error("NTL-WDS-115", "deployment.wds.bootImagePath", $"Image de démarrage {Show(w.BootImagePath)} : fichier .wim attendu.");
            }
        }

        private void CheckNetworkKit()
        {
            if (Network is not { Enabled: true } n)
            {
                return;
            }

            var share = n.SharePath?.Trim() ?? string.Empty;
            var segments = share.TrimStart('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (!NetworkKitPlanner.IsSharePath(share))
            {
                Error("NTL-NET-101", "deployment.network.sharePath", $"Partage {Show(share)} : chemin réseau attendu (\\\\serveur\\partage ; lettres sans accent, chiffres, espaces et . - _ $ uniquement).");
            }
            else if (segments[0].Equals("serveur", StringComparison.OrdinalIgnoreCase))
            {
                Warning("NTL-NET-102", "deployment.network.sharePath", "Partage par défaut (« \\\\serveur\\… ») : indiquez celui de votre serveur.");
            }

            if (!Has(n.ShareUser))
            {
                Warning(
                    "NTL-NET-103",
                    "deployment.network.shareUser",
                    "Aucun compte pour le partage : le kit demandera le nom d'utilisateur et le mot de passe à chaque démarrage. Indiquez un compte "
                    + "dédié en lecture seule.");
            }
            else if (!NetworkKitPlanner.AccountName().IsMatch(n.ShareUser.Trim()))
            {
                Error("NTL-NET-113", "deployment.network.shareUser", $"Compte du partage {Show(n.ShareUser)} invalide : lettres sans accent, chiffres, espaces et . - _ @ \\ uniquement.");
            }
            else if (!n.ShareUser.Contains('\\', StringComparison.Ordinal) && !n.ShareUser.Contains('@', StringComparison.Ordinal))
            {
                Warning("NTL-NET-106", "deployment.network.shareUser", $"Compte du partage {Show(n.ShareUser)} : indiquez « DOMAINE\\compte » ou « SERVEUR\\compte ».");
            }

            if (n.EmbedSharePassword)
            {
                if (!Has(n.ShareUser) || !IsSet(n.SharePassword))
                {
                    Error(
                        "NTL-NET-104",
                        Has(n.ShareUser) ? "deployment.network.sharePassword" : "deployment.network.shareUser",
                        "Mot de passe du partage à intégrer au kit (« embedSharePassword ») : indiquez le compte et son mot de passe.");
                }
                else
                {
                    Warning(
                        "NTL-NET-105",
                        "deployment.network.sharePassword",
                        "Le mot de passe du partage est intégré au WinPE du kit, lisible par quiconque obtient le kit ou démarre le poste en PXE : "
                        + "compte dédié en lecture seule uniquement.");
                }
            }

            if (n.DiskLayout == DiskLayoutKind.None)
            {
                Error("NTL-NET-107", "deployment.network.diskLayout", "Kit de déploiement sans disposition de disque : choisissez « uefiGpt », « uefiGptWithRecovery », « biosMbr » ou « biosMbrWithRecovery ».");
            }
            else
            {
                Info(
                    "NTL-NET-112",
                    "deployment.network.diskLayout",
                    $"Le kit efface entièrement le disque {Number(n.DiskId)} du poste cible, "
                    + (n.ConfirmBeforeWipe ? "après confirmation au clavier." : "sans confirmation (« confirmBeforeWipe » désactivé)."));
            }

            if (U is { } unattend)
            {
                if (NetworkKitPlanner.EfiPartitionSizeProblem(n, unattend.EfiPartitionSizeMb) is not null)
                {
                    Error("NTL-NET-113", "unattend.efiPartitionSizeMb", $"Partition EFI de {Number(unattend.EfiPartitionSizeMb)} Mo, reprise par le kit de déploiement : 100 à 4096 Mo attendus.");
                }

                if (NetworkKitPlanner.SystemPartitionSizeProblem(n, unattend.SystemPartitionSizeMb) is not null)
                {
                    Error("NTL-NET-113", "unattend.systemPartitionSizeMb", $"Partition système (BIOS) de {Number(unattend.SystemPartitionSizeMb)} Mo, reprise par le kit de déploiement : 100 à 4096 Mo attendus.");
                }

                if (NetworkKitPlanner.RecoveryPartitionSizeProblem(n, unattend.RecoveryPartitionSizeMb) is not null)
                {
                    Error("NTL-NET-113", "unattend.recoveryPartitionSizeMb", $"Partition de récupération de {Number(unattend.RecoveryPartitionSizeMb)} Mo, reprise par le kit de déploiement : 300 à 32768 Mo attendus.");
                }
            }

            if (Has(n.KeyboardLayout) && !NetworkKitPlanner.KeyboardLayoutId().IsMatch(n.KeyboardLayout.Trim()))
            {
                Error("NTL-NET-113", "deployment.network.keyboardLayout", $"Disposition de clavier {Show(n.KeyboardLayout)} invalide : forme « 040c:0000040c » attendue par Windows PE.");
            }

            foreach (var (i, component) in Items(n.WinPEOptionalComponents))
            {
                if (NetworkKitPlanner.OptionalComponentName(component) is null)
                {
                    Error("NTL-NET-113", Index("deployment.network.winPEOptionalComponents", i), $"Composant facultatif de Windows PE {Show(component)} invalide : nom de paquet de l'ADK attendu (ex. « WinPE-WMI »).");
                }
            }

            if (n.DiskId < 0)
            {
                Error("NTL-NET-108", "deployment.network.diskId", $"Numéro de disque {Number(n.DiskId)} invalide : 0 ou plus attendu.");
            }

            if (n.ImageIndex < 1)
            {
                Error("NTL-NET-108", "deployment.network.imageIndex", $"Index d'image {Number(n.ImageIndex)} invalide : 1 ou plus attendu.");
            }

            if (n.ImageFileName is { } imageFile)
            {
                if (!Has(imageFile) || WinPath.IsRooted(imageFile.Trim()) || !NetworkKitPlanner.IsShareRelativePath(WinPath.Normalize(imageFile.Trim())))
                {
                    Error("NTL-NET-109", "deployment.network.imageFileName", $"Fichier image {Show(imageFile)} : chemin relatif au partage attendu (ex. « Images\\install.wim » ; lettres sans accent, chiffres, espaces et . - _ uniquement).");
                }
                else if (WinPath.GetExtension(imageFile.Trim()).ToLowerInvariant() is not (".wim" or ".swm" or ".esd"))
                {
                    Error("NTL-NET-110", "deployment.network.imageFileName", $"Fichier image {Show(imageFile)} : extension .wim, .swm ou .esd attendue.");
                }
            }

            if (!UnattendEnabled)
            {
                Info("NTL-NET-111", "unattend.enabled", "Kit de déploiement sans fichier de réponses : les postes s'arrêteront sur les écrans d'installation (OOBE).");
            }
        }
    }
}

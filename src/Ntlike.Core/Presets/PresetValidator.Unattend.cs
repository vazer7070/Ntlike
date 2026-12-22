using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    /// <summary>Caractères refusés dans un nom d'ordinateur (en plus des espaces).</summary>
    internal const string ComputerNameForbiddenCharacters = "{|}~[\\]^':;<=>?@!\"#$%`()+/.,*&";

    /// <summary>Caractères refusés dans un nom de compte local.</summary>
    internal const string AccountNameForbiddenCharacters = "/\\[]:;|=,+*?<>\"%@";

    /// <summary>Noms de comptes réservés par Windows (casse ignorée).</summary>
    internal static readonly string[] ReservedAccountNames =
    [
        "administrator", "administrateur", "guest", "invité", "defaultaccount", "system", "network service", "local service",
        "none", "wdagutilityaccount", "wsiaccount", "helpassistant", "krbtgt",
    ];

    [GeneratedRegex(@"^[A-Z0-9]{5}(-[A-Z0-9]{5}){4}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProductKeyFormat();

    [GeneratedRegex(@"\{([^{}]*)\}", RegexOptions.CultureInvariant)]
    private static partial Regex NameToken();

    [GeneratedRegex(@"^(SERIAL|MAC|RANDOM)(:(\d{1,2}))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NameTokenFormat();

    private sealed partial class Checker
    {
        private bool HasUnattendPasswords =>
            U is not null
            && (IsSet(U.AdministratorPassword)
                || Items(U.LocalAccounts).Any(a => IsSet(a.Item.Password))
                || (U.AutoLogon is { Enabled: true } autoLogon && IsSet(autoLogon.Password)));

        private void CheckUnattend()
        {
            if (U is not { } u)
            {
                return;
            }

            if (!u.Enabled)
            {
                if (u.LocalAccounts?.Count > 0 || u.AutoLogon?.Enabled == true || u.FirstLogonCommands?.Count > 0
                    || u.SpecializeCommands?.Count > 0 || u.WinPECommands?.Count > 0 || u.AdministratorPassword is not null
                    || u.ComputerNameMode != ComputerNameMode.Random || u.DiskLayout != DiskLayoutKind.None)
                {
                    Info(
                        "NTL-UNATT-102",
                        "unattend.enabled",
                        "Le fichier de réponses est désactivé : les comptes, commandes, disposition de disque et nom d'ordinateur définis "
                        + "dans « unattend » seront ignorés.");
                }

                return;
            }

            if (!AnswerFileProduced)
            {
                Warning(
                    "NTL-UNATT-101",
                    "unattend",
                    "Le fichier de réponses n'est utilisé nulle part : activez « writeToMedia » (support d'installation) ou « embedInImage » "
                    + "(image), ou un déploiement qui l'utilise (WDS, kit réseau, kit de capture FOG).");
            }

            if (UsesCustomAnswerFile)
            {
                Info(
                    "NTL-UNATT-103",
                    "unattend.customAnswerFile",
                    "Fichier de réponses personnalisé utilisé tel quel : les autres réglages d'« unattend », la jonction au domaine et les "
                    + "commandes ajoutées par NTLike n'y sont pas injectés.");
                if (!WinPath.GetExtension(u.CustomAnswerFile!.Trim()).Equals(".xml", StringComparison.OrdinalIgnoreCase))
                {
                    Warning("NTL-UNATT-145", "unattend.customAnswerFile", "Fichier de réponses personnalisé : fichier .xml attendu.");
                }

                return;
            }

            CheckLanguage(u.UILanguage, "unattend.uiLanguage", "NTL-UNATT-104", "NTL-UNATT-146");
            CheckLanguage(u.SystemLocale, "unattend.systemLocale", "NTL-UNATT-104", "NTL-UNATT-146");
            CheckLanguage(u.UserLocale, "unattend.userLocale", "NTL-UNATT-104", "NTL-UNATT-146");
            CheckInputLocale(u.InputLocale, "unattend.inputLocale", "NTL-UNATT-105");
            CheckTimeZone(u.TimeZone, "unattend.timeZone", "NTL-UNATT-106", "NTL-UNATT-147");

            if (Has(u.ProductKey) && !ProductKeyFormat().IsMatch(u.ProductKey.Trim()))
            {
                Error("NTL-UNATT-107", "unattend.productKey", "Clé de produit invalide : 25 caractères en 5 groupes (XXXXX-XXXXX-XXXXX-XXXXX-XXXXX).");
            }

            if (u.EditionIndex is { } editionIndex && editionIndex < 1)
            {
                Error("NTL-UNATT-109", "unattend.editionIndex", $"Index d'édition {Number(editionIndex)} invalide : 1 ou plus attendu.");
            }

            if (u.EditionIndex is not null && Has(u.EditionName))
            {
                Warning("NTL-UNATT-108", "unattend.editionName", "Index et nom d'édition sont tous deux indiqués : un seul critère suffit (l'index est prioritaire).");
            }

            CheckDisk(u);
            CheckComputerName(u);
            CheckAccounts(u);
            CheckCommands(u);

            if (u.BypassNetworkRequirement && Build >= 26200 && Items(u.LocalAccounts).All(a => !Has(a.Item.Name)))
            {
                Warning(
                    "NTL-UNATT-134",
                    "unattend.bypassNetworkRequirement",
                    $"Le contournement de la connexion réseau (BypassNRO) n'est plus fiable à partir de la build 26200 (cible : {Number(Build.Value)}) : "
                    + "définissez un compte local dans « unattend.localAccounts ».");
            }

            if (HasUnattendPasswords)
            {
                if (u.HidePasswords)
                {
                    Info(
                        "NTL-UNATT-135",
                        "unattend.hidePasswords",
                        "Les mots de passe des comptes sont encodés (base64) dans le fichier de réponses : c'est un masquage, pas un chiffrement. "
                        + "Protégez le fichier et laissez le nettoyage après installation activé.");
                }
                else
                {
                    Warning("NTL-UNATT-136", "unattend.hidePasswords", "Les mots de passe des comptes seront écrits en clair dans le fichier de réponses.");
                }

                if (P.PostSetup?.CleanupAnswerFiles == false)
                {
                    Warning(
                        "NTL-UNATT-137",
                        "postSetup.cleanupAnswerFiles",
                        "Le fichier de réponses contient des mots de passe mais ne sera pas supprimé après l'installation (copies dans Windows\\Panther).");
                }
            }

            if (u.DisableUac)
            {
                Warning("NTL-UNATT-140", "unattend.disableUac", "Désactiver le contrôle de compte d'utilisateur est déconseillé : tout programme s'exécute avec les droits administrateur.");
            }

            if (u.CopyProfile)
            {
                Info(
                    "NTL-UNATT-143",
                    "unattend.copyProfile",
                    "CopyProfile copie le profil de l'administrateur personnalisé en mode audit vers le profil par défaut : utile seulement pour "
                    + "une image de référence préparée en mode audit puis capturée.");
            }

            if (Context.TargetIsServer == true && !IsSet(u.AdministratorPassword))
            {
                Warning(
                    "NTL-UNATT-144",
                    "unattend.administratorPassword",
                    "Windows Server : sans mot de passe de l'administrateur dans le fichier de réponses, l'installation s'arrêtera pour le demander.");
            }

            var windowsPeSettings = u.DiskLayout != DiskLayoutKind.None || u.BypassHardwareRequirements || u.DisableDynamicUpdate
                || u.WinPEDriverPaths?.Count > 0 || u.WinPECommands?.Count > 0;
            if (windowsPeSettings && !u.WriteToMedia)
            {
                Warning(
                    "NTL-UNATT-142",
                    "unattend.writeToMedia",
                    "Disposition de disque, contournement matériel, pilotes et commandes de Windows PE ne s'appliquent que depuis "
                    + "l'autounattend.xml du support : activez « writeToMedia » ou retirez ces réglages.");
            }

            foreach (var (i, driverPath) in Items(u.WinPEDriverPaths))
            {
                if (!Has(driverPath))
                {
                    Error("NTL-PRESET-026", Index("unattend.winPEDriverPaths", i), "Chemin vide dans la liste des pilotes de Windows PE.");
                }
            }
        }

        private void CheckDisk(UnattendOptions u)
        {
            if (u.DiskLayout == DiskLayoutKind.None)
            {
                return;
            }

            if (u.DiskId < 0)
            {
                Error("NTL-UNATT-112", "unattend.diskId", $"Numéro de disque {Number(u.DiskId)} invalide : 0 ou plus attendu.");
            }

            if (u.WipeDisk)
            {
                Info("NTL-UNATT-111", "unattend.wipeDisk", $"Le disque {Number(u.DiskId)} sera entièrement effacé pendant l'installation, sans confirmation.");
            }
            else
            {
                Warning(
                    "NTL-UNATT-110",
                    "unattend.wipeDisk",
                    "Disposition de disque sans effacement : la création des partitions échouera si le disque en contient déjà.");
            }

            if (u.DiskLayout is (DiskLayoutKind.UefiGpt or DiskLayoutKind.UefiGptWithRecovery) && u.EfiPartitionSizeMb < 100)
            {
                Error("NTL-UNATT-112", "unattend.efiPartitionSizeMb", $"Partition système EFI de {Number(u.EfiPartitionSizeMb)} Mo : 100 Mo au minimum (260 Mo pour les disques 4K natifs).");
            }

            if (u.DiskLayout is (DiskLayoutKind.BiosMbr or DiskLayoutKind.BiosMbrWithRecovery) && u.SystemPartitionSizeMb < 100)
            {
                Error("NTL-UNATT-112", "unattend.systemPartitionSizeMb", $"Partition système (BIOS) de {Number(u.SystemPartitionSizeMb)} Mo : 100 Mo au minimum.");
            }

            var recovery = u.DiskLayout is DiskLayoutKind.UefiGptWithRecovery or DiskLayoutKind.BiosMbrWithRecovery;
            if (recovery && u.RecoveryPartitionSizeMb < 1)
            {
                Error("NTL-UNATT-112", "unattend.recoveryPartitionSizeMb", $"Taille de la partition de récupération invalide ({Number(u.RecoveryPartitionSizeMb)} Mo).");
            }
            else if (recovery && u.RecoveryPartitionSizeMb < 500)
            {
                Warning(
                    "NTL-UNATT-148",
                    "unattend.recoveryPartitionSizeMb",
                    $"Partition de récupération de {Number(u.RecoveryPartitionSizeMb)} Mo : probablement trop petite pour WinRE et ses mises à jour (1024 Mo par défaut).");
            }
        }

        private void CheckComputerName(UnattendOptions u)
        {
            const string path = "unattend.computerName";
            var name = u.ComputerName?.Trim();
            if (name == "*" && u.ComputerNameMode is ComputerNameMode.Fixed or ComputerNameMode.Pattern)
            {
                Error(
                    "NTL-UNATT-117",
                    path,
                    $"« * » demande un nom aléatoire : choisissez le mode « random » plutôt que « {CamelCase(u.ComputerNameMode.ToString())} ».");
                return;
            }

            switch (u.ComputerNameMode)
            {
                case ComputerNameMode.Random:
                case ComputerNameMode.Prompt:
                    if (Has(name) && (name != "*" || u.ComputerNameMode == ComputerNameMode.Prompt))
                    {
                        var mode = u.ComputerNameMode == ComputerNameMode.Random ? "nom aléatoire" : "nom demandé pendant l'installation";
                        Warning("NTL-UNATT-119", path, $"Le nom {Show(name)} est ignoré en mode « {CamelCase(u.ComputerNameMode.ToString())} » ({mode}).");
                    }

                    break;

                case ComputerNameMode.Fixed:
                    if (!Has(name))
                    {
                        Error("NTL-UNATT-113", path, "Nom d'ordinateur manquant (mode « fixed »).");
                    }
                    else
                    {
                        (string? Deployment, string? Advice) serial =
                            WdsEnabled && (Wds!.AttachUnattend || u.EmbedInImage) ? ("un déploiement WDS", "« pattern » ou « random »")
                            : NetworkEnabled ? ("un déploiement par le kit réseau", "« pattern » ou « random »")
                            : FogCaptureKit ? ("une image de référence capturée par FOG", "« random » (le client FOG donne ensuite au poste le nom de son hôte)")
                            : default;
                        if (serial.Deployment is not null)
                        {
                            Warning(
                                "NTL-UNATT-149",
                                path,
                                $"Nom d'ordinateur fixe {Show(name)} avec {serial.Deployment} : tous les postes installés porteront ce nom "
                                + $"(conflits sur le réseau et dans le domaine). Préférez le mode {serial.Advice}.");
                        }

                        CheckFixedComputerName(name);
                        var account = Items(u.LocalAccounts).FirstOrDefault(a => string.Equals(a.Item.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase)).Item;
                        if (account is not null)
                        {
                            Error("NTL-UNATT-122", path, $"Le nom d'ordinateur {Show(name)} est identique à celui d'un compte local : l'installation échouerait.");
                        }
                    }

                    break;

                case ComputerNameMode.Pattern:
                    if (!Has(name))
                    {
                        Error("NTL-UNATT-113", path, "Modèle de nom d'ordinateur manquant (mode « pattern », ex. « PC-{SERIAL:8} »).");
                        break;
                    }

                    var tokens = NameToken().Matches(name);
                    var length = NameToken().Replace(name, string.Empty).Length;
                    foreach (Match token in tokens)
                    {
                        var format = NameTokenFormat().Match(token.Groups[1].Value);
                        if (!format.Success)
                        {
                            Error("NTL-UNATT-120", path, $"Jeton {Show(token.Value)} inconnu dans le modèle : {{SERIAL:n}}, {{MAC:n}} ou {{RANDOM:n}} attendu.");
                            continue;
                        }

                        var count = format.Groups[3].Success ? int.Parse(format.Groups[3].Value, CultureInfo.InvariantCulture) : 1;
                        if (count is < 1 or > 15)
                        {
                            Error("NTL-UNATT-120", path, $"Jeton {Show(token.Value)} : longueur de 1 à 15 caractères attendue.");
                        }

                        length += Math.Clamp(count, 1, 15);
                    }

                    if (tokens.Count == 0)
                    {
                        Error("NTL-UNATT-121", path, $"Le modèle {Show(name)} ne contient aucun jeton ({{SERIAL:n}}, {{MAC:n}} ou {{RANDOM:n}}) : choisissez le mode « fixed » pour un nom fixe.");
                    }

                    if (length > ComputerNameRules.MaxLength)
                    {
                        Error(
                            "NTL-UNATT-114",
                            path,
                            $"Le modèle prévoit des noms de {Number(length)} caractères : {Number(ComputerNameRules.MaxLength)} au maximum (limite NetBIOS).");
                    }

                    CheckComputerNameCharacters(NameToken().Replace(name, string.Empty));
                    break;
            }
        }

        /// <summary>Nom fixe : règles communes de <see cref="ComputerNameRules"/>, un code par règle.</summary>
        private void CheckFixedComputerName(string name)
        {
            const string path = "unattend.computerName";
            foreach (var problem in ComputerNameRules.Problems(name))
            {
                switch (problem)
                {
                    case ComputerNameProblem.TooLong:
                        Error("NTL-UNATT-114", path, $"Nom d'ordinateur de {Number(name.Length)} caractères : {Number(ComputerNameRules.MaxLength)} au maximum (limite NetBIOS).");
                        break;

                    case ComputerNameProblem.TooShort:
                        Error("NTL-UNATT-150", path, $"Nom d'ordinateur {Show(name)} trop court : {Number(ComputerNameRules.MinLength)} caractères au minimum (nom d'hôte DNS).");
                        break;

                    case ComputerNameProblem.InvalidCharacters:
                        CheckComputerNameCharacters(name);
                        break;

                    case ComputerNameProblem.EdgeHyphen:
                        Error("NTL-UNATT-118", path, $"Nom d'ordinateur {Show(name)} invalide : il ne peut ni commencer ni se terminer par un tiret.");
                        break;

                    case ComputerNameProblem.DigitsOnly:
                        Error("NTL-UNATT-116", path, $"Nom d'ordinateur {Show(name)} invalide : il ne peut pas être composé uniquement de chiffres.");
                        break;

                    case ComputerNameProblem.Reserved:
                        Error("NTL-UNATT-151", path, $"Nom d'ordinateur refusé : {ComputerNameRules.Describe(name, problem)}. Choisissez un autre nom (ex. {Show(ComputerNameRules.SafePrefix + name.ToUpperInvariant())}).");
                        break;
                }
            }
        }

        /// <summary>Caractères du nom fixe ou du texte fixe d'un modèle.</summary>
        private void CheckComputerNameCharacters(string text)
        {
            const string path = "unattend.computerName";
            var forbidden = text.Where(c => char.IsWhiteSpace(c) || char.IsControl(c) || ComputerNameForbiddenCharacters.Contains(c)).Distinct().ToList();
            if (forbidden.Count > 0)
            {
                var shown = FormatList(forbidden.Select(c => char.IsWhiteSpace(c) ? "espace" : "« " + c + " »"));
                Error("NTL-UNATT-115", path, $"Caractères interdits dans le nom d'ordinateur : {shown}. Utilisez lettres, chiffres et tirets.");
            }
            else if (!text.All(ComputerNameRules.IsAllowedCharacter))
            {
                Error(
                    "NTL-UNATT-118",
                    path,
                    "Nom d'ordinateur non conforme au DNS (lettre accentuée, « _ »…) : utilisez uniquement des lettres non accentuées, des chiffres et des tirets.");
            }
        }

        private void CheckAccounts(UnattendOptions u)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var count = 0;
            var administrators = 0;
            foreach (var (i, account) in Items(u.LocalAccounts))
            {
                var path = Index("unattend.localAccounts", i);
                count++;
                administrators += account.IsAdministrator ? 1 : 0;
                var name = account.Name?.Trim();
                if (!Has(name))
                {
                    Error("NTL-UNATT-123", path + ".name", "Nom de compte local vide.");
                    continue;
                }

                if (name.Length > 20)
                {
                    Error("NTL-UNATT-123", path + ".name", $"Nom de compte {Show(name)} trop long : 20 caractères au maximum.");
                }
                else if (name.IndexOfAny(AccountNameForbiddenCharacters.ToCharArray()) >= 0 || name.EndsWith('.') || name.All(c => c is '.' or ' '))
                {
                    Error("NTL-UNATT-123", path + ".name", $"Nom de compte {Show(name)} invalide : caractères / \\ [ ] : ; | = , + * ? < > \" % @ interdits, pas de point final.");
                }

                if (ReservedAccountNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    Error("NTL-UNATT-124", path + ".name", $"Le nom {Show(name)} est réservé par Windows : choisissez-en un autre.");
                }

                if (!names.Add(name))
                {
                    Error("NTL-UNATT-125", path + ".name", $"Le compte {Show(name)} est défini plusieurs fois.");
                }

                if (!IsSet(account.Password))
                {
                    Warning("NTL-UNATT-126", path + ".password", $"Le compte {Show(name)} n'a pas de mot de passe : toute personne ayant accès au poste pourra l'ouvrir.");
                }

                if (account.DisplayName?.Length > 256)
                {
                    Error("NTL-UNATT-141", path + ".displayName", "Nom complet trop long : 256 caractères au maximum.");
                }
            }

            if (count > 0 && administrators == 0 && !u.EnableBuiltInAdministrator)
            {
                Warning("NTL-UNATT-127", "unattend.localAccounts", "Aucun compte local n'est administrateur : le poste n'aura pas d'administrateur local utilisable.");
            }

            if (count == 0 && !u.EnableBuiltInAdministrator)
            {
                Info("NTL-UNATT-128", "unattend.localAccounts", "Aucun compte local n'est défini : l'installation demandera de créer un compte.");
            }

            if (u.EnableBuiltInAdministrator && !IsSet(u.AdministratorPassword))
            {
                Warning("NTL-UNATT-129", "unattend.administratorPassword", "L'administrateur intégré est activé sans mot de passe.");
            }

            if (u.AutoLogon is not { Enabled: true } autoLogon)
            {
                return;
            }

            if (!Has(autoLogon.Username))
            {
                Error("NTL-UNATT-130", "unattend.autoLogon.username", "Ouverture de session automatique sans compte : indiquez « username ».");
            }
            else
            {
                var user = autoLogon.Username.Trim();
                var builtIn = user.Equals("Administrator", StringComparison.OrdinalIgnoreCase) || user.Equals("Administrateur", StringComparison.OrdinalIgnoreCase);
                if (!names.Contains(user) && !(builtIn && u.EnableBuiltInAdministrator) && !Has(autoLogon.Domain))
                {
                    Warning("NTL-UNATT-133", "unattend.autoLogon.username", $"Ouverture de session automatique avec le compte {Show(user)}, qui n'est pas défini dans « localAccounts ».");
                }
            }

            if (!IsSet(autoLogon.Password))
            {
                Warning("NTL-UNATT-131", "unattend.autoLogon.password", "Ouverture de session automatique sans mot de passe : elle échouera si le compte en a un.");
            }

            if (autoLogon.LogonCount < 1)
            {
                Error("NTL-UNATT-132", "unattend.autoLogon.logonCount", $"Nombre d'ouvertures automatiques {Number(autoLogon.LogonCount)} invalide : 1 ou plus attendu.");
            }
        }

        private void CheckCommands(UnattendOptions u)
        {
            foreach (var (list, path) in new[] { (u.WinPECommands, "unattend.winPECommands"), (u.SpecializeCommands, "unattend.specializeCommands"), (u.FirstLogonCommands, "unattend.firstLogonCommands") })
            {
                foreach (var (i, command) in Items(list))
                {
                    if (!Has(command.CommandLine))
                    {
                        Error("NTL-UNATT-138", Index(path, i) + ".commandLine", "Commande vide.");
                    }

                    if (command.WillReboot is { } reboot && !new[] { "Never", "Always", "OnRequest" }.Contains(reboot.Trim(), StringComparer.OrdinalIgnoreCase))
                    {
                        Error("NTL-UNATT-139", Index(path, i) + ".willReboot", $"Valeur {Show(reboot)} invalide : Never, Always ou OnRequest attendu.");
                    }
                }
            }
        }
    }
}

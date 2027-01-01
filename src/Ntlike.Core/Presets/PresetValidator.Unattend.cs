using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Unattend;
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
                    || u.SpecializeCommands?.Count > 0 || u.Fragments?.Count > 0 || u.WinPECommands?.Count > 0 || u.AdministratorPassword is not null
                    || u.ComputerNameMode != ComputerNameMode.Random || u.DiskLayout != DiskLayoutKind.None)
                {
                    InfoDetailed(
                        "NTL-UNATT-102",
                        "unattend.enabled",
                        "Fichier de réponses désactivé : les réglages d'installation définis sont ignorés.",
                        "Comptes, commandes, disposition de disque, nom d'ordinateur et fragments.");
                }

                return;
            }

            if (!AnswerFileProduced)
            {
                WarningDetailed(
                    "NTL-UNATT-101",
                    "unattend",
                    "Le fichier de réponses n'est utilisé nulle part.",
                    "Écrivez-le sur le support, intégrez-le à l'image ou activez un déploiement qui l'utilise (WDS, kit réseau, capture FOG).");
            }

            if (UsesCustomAnswerFile)
            {
                InfoDetailed(
                    "NTL-UNATT-103",
                    "unattend.customAnswerFile",
                    "Fichier de réponses personnalisé utilisé tel quel.",
                    "Les autres réglages d'unattend, la jonction au domaine et les commandes ajoutées par NTLike n'y figurent pas.");
                if (!WinPath.GetExtension(u.CustomAnswerFile!.Trim()).Equals(".xml", StringComparison.OrdinalIgnoreCase))
                {
                    WarningDetailed("NTL-UNATT-145", "unattend.customAnswerFile", "Fichier de réponses personnalisé : fichier .xml attendu.");
                }

                return;
            }

            // Vide : absent du fichier de réponses, comme dans un fichier importé qui laisse Windows choisir.
            static string? Written(string? value) => string.IsNullOrEmpty(value) ? null : value;
            CheckLanguage(Written(u.UILanguage), "unattend.uiLanguage", "NTL-UNATT-104", "NTL-UNATT-146");
            CheckLanguage(Written(u.SystemLocale), "unattend.systemLocale", "NTL-UNATT-104", "NTL-UNATT-146");
            CheckLanguage(Written(u.UserLocale), "unattend.userLocale", "NTL-UNATT-104", "NTL-UNATT-146");
            CheckInputLocale(Written(u.InputLocale), "unattend.inputLocale", "NTL-UNATT-105");
            CheckTimeZone(Written(u.TimeZone), "unattend.timeZone", "NTL-UNATT-106", "NTL-UNATT-147");

            if (Has(u.ProductKey) && !ProductKeyFormat().IsMatch(u.ProductKey.Trim()))
            {
                ErrorDetailed("NTL-UNATT-107", "unattend.productKey", "Clé de produit invalide : XXXXX-XXXXX-XXXXX-XXXXX-XXXXX attendu.");
            }

            if (u.EditionIndex is { } editionIndex && editionIndex < 1)
            {
                ErrorDetailed("NTL-UNATT-109", "unattend.editionIndex", $"Index d'édition {Number(editionIndex)} invalide : 1 ou plus attendu.");
            }

            if (u.EditionIndex is not null && Has(u.EditionName))
            {
                WarningDetailed("NTL-UNATT-108", "unattend.editionName", "Index et nom d'édition indiqués : l'index est utilisé.");
            }

            CheckDisk(u);
            CheckFragments(u);
            CheckComputerName(u);
            CheckAccounts(u);
            CheckCommands(u);

            if (u.BypassNetworkRequirement && Build >= 26200 && Items(u.LocalAccounts).All(a => !Has(a.Item.Name)))
            {
                WarningDetailed(
                    "NTL-UNATT-134",
                    "unattend.bypassNetworkRequirement",
                    "BypassNRO n'est plus fiable sur cette version de Windows : définissez un compte local.",
                    $"Build {Number(Build.Value)} ; non fiable depuis la 26200.");
            }

            if (HasUnattendPasswords)
            {
                if (u.HidePasswords)
                {
                    InfoDetailed(
                        "NTL-UNATT-135",
                        "unattend.hidePasswords",
                        "Mots de passe masqués, pas chiffrés, dans le fichier de réponses.",
                        "Protégez le fichier et laissez le nettoyage après installation activé.");
                }
                else
                {
                    WarningDetailed("NTL-UNATT-136", "unattend.hidePasswords", "Mots de passe écrits en clair dans le fichier de réponses.");
                }

                if (P.PostSetup?.CleanupAnswerFiles == false)
                {
                    WarningDetailed(
                        "NTL-UNATT-137",
                        "postSetup.cleanupAnswerFiles",
                        "Les mots de passe du fichier de réponses resteront sur le poste.",
                        "Le nettoyage de Windows\\Panther après l'installation est désactivé.");
                }
            }

            if (u.DisableUac)
            {
                WarningDetailed("NTL-UNATT-140", "unattend.disableUac", "Sans contrôle de compte, tout programme obtient les droits administrateur.");
            }

            if (u.CopyProfile)
            {
                InfoDetailed(
                    "NTL-UNATT-143",
                    "unattend.copyProfile",
                    "CopyProfile ne sert qu'à une image préparée en mode audit puis capturée.");
            }

            if (Context.TargetIsServer == true && !IsSet(u.AdministratorPassword))
            {
                WarningDetailed(
                    "NTL-UNATT-144",
                    "unattend.administratorPassword",
                    "Windows Server demandera le mot de passe de l'administrateur pendant l'installation.");
            }

            var windowsPeSettings = u.DiskLayout != DiskLayoutKind.None || u.BypassHardwareRequirements || u.DisableDynamicUpdate
                || u.WinPEDriverPaths?.Count > 0 || u.WinPECommands?.Count > 0;
            if (windowsPeSettings && !u.WriteToMedia)
            {
                WarningDetailed(
                    "NTL-UNATT-142",
                    "unattend.writeToMedia",
                    "Réglages de Windows PE sans effet : le fichier de réponses n'est pas écrit sur le support.",
                    "Disposition de disque, contournement matériel, pilotes et commandes de Windows PE demandent un fichier écrit sur le support.");
            }

            foreach (var (i, driverPath) in Items(u.WinPEDriverPaths))
            {
                if (!Has(driverPath))
                {
                    ErrorDetailed("NTL-PRESET-026", Index("unattend.winPEDriverPaths", i), "Chemin vide dans la liste des pilotes de Windows PE.");
                }
            }
        }

        private void CheckFragments(UnattendOptions u)
        {
            var windowsPeRead = u.WriteToMedia || (WdsEnabled && Wds!.AttachUnattend) || NetworkEnabled;
            foreach (var (i, fragment) in Items(u.Fragments))
            {
                if (!fragment.Enabled)
                {
                    continue;
                }

                var path = Index("unattend.fragments", i);
                var name = Brief(Has(fragment.Name) ? fragment.Name : $"Fragment {Number(i + 1)}", 30);
                if (UnattendFragments.Parse(fragment, out var error, out var detail) is not { } components)
                {
                    ErrorDetailed("NTL-UNATT-152", path + ".xml", $"{name} : {error}.", detail);
                    continue;
                }

                if (!windowsPeRead && components.Count > 0 && components.All(c => c.Pass is "windowsPE" or "offlineServicing"))
                {
                    WarningDetailed("NTL-UNATT-153", path + ".pass", $"{name} sans effet : cette passe n'est lue que depuis le support.");
                }

                if (components.Any(c => SMode.IsRequiredBy(c.Element)))
                {
                    WarningDetailed("NTL-UNATT-182", path + ".xml", $"{name} met Windows en mode S.", "Seules les applications du Microsoft Store s'ouvriront.");
                }
            }
        }

        private void CheckDisk(UnattendOptions u)
        {
            if (u.DiskLayout == DiskLayoutKind.None)
            {
                return;
            }

            CheckTargetDisk(u.TargetDisk, "unattend.targetDisk", "NTL-UNATT-180", "NTL-UNATT-181");
            var rule = !u.TargetDisk.IsNumberOnly;
            if (u.DiskId < 0 && u.TargetDisk.Choice == TargetDiskChoice.Number)
            {
                ErrorDetailed("NTL-UNATT-112", "unattend.diskId", $"Numéro de disque {Number(u.DiskId)} invalide : 0 ou plus attendu.");
            }

            if (rule)
            {
                InfoDetailed("NTL-UNATT-111", "unattend.targetDisk", "Le disque choisi sera effacé sans confirmation.", "Disque : " + TargetDiskText.Describe(u.TargetDisk, u.DiskId) + ".");
            }
            else if (u.WipeDisk)
            {
                InfoDetailed("NTL-UNATT-111", "unattend.wipeDisk", $"Le disque {Number(u.DiskId)} sera effacé sans confirmation.");
            }
            else
            {
                WarningDetailed(
                    "NTL-UNATT-110",
                    "unattend.wipeDisk",
                    "Sans effacement, l'installation échoue si le disque a déjà des partitions.");
            }

            if (u.DiskLayout is (DiskLayoutKind.UefiGpt or DiskLayoutKind.UefiGptWithRecovery) && u.EfiPartitionSizeMb < 100)
            {
                ErrorDetailed("NTL-UNATT-112", "unattend.efiPartitionSizeMb", $"Partition EFI de {Number(u.EfiPartitionSizeMb)} Mo : 100 Mo au minimum (260 Mo sur un disque 4K natif).");
            }

            if (u.DiskLayout is (DiskLayoutKind.BiosMbr or DiskLayoutKind.BiosMbrWithRecovery) && u.SystemPartitionSizeMb < 100)
            {
                ErrorDetailed("NTL-UNATT-112", "unattend.systemPartitionSizeMb", $"Partition système (BIOS) de {Number(u.SystemPartitionSizeMb)} Mo : 100 Mo au minimum.");
            }

            var recovery = u.DiskLayout is DiskLayoutKind.UefiGptWithRecovery or DiskLayoutKind.BiosMbrWithRecovery;
            if (recovery && u.RecoveryPartitionSizeMb < 1)
            {
                ErrorDetailed("NTL-UNATT-112", "unattend.recoveryPartitionSizeMb", $"Taille de la partition de récupération invalide ({Number(u.RecoveryPartitionSizeMb)} Mo).");
            }
            else if (recovery && u.RecoveryPartitionSizeMb < 500)
            {
                WarningDetailed(
                    "NTL-UNATT-148",
                    "unattend.recoveryPartitionSizeMb",
                    $"Partition de récupération de {Number(u.RecoveryPartitionSizeMb)} Mo : trop petite pour WinRE et ses mises à jour.");
            }
        }

        private void CheckComputerName(UnattendOptions u)
        {
            const string path = "unattend.computerName";
            CheckComputerNameAddress(u);
            var name = u.ComputerName?.Trim();
            if (name == "*" && u.ComputerNameMode is ComputerNameMode.Fixed or ComputerNameMode.Pattern)
            {
                ErrorDetailed(
                    "NTL-UNATT-117",
                    path,
                    "« * » demande un nom aléatoire : choisissez ce mode de nommage.");
                return;
            }

            switch (u.ComputerNameMode)
            {
                case ComputerNameMode.Random:
                    if (Has(name) && name != "*")
                    {
                        WarningDetailed("NTL-UNATT-119", path, $"Nom {Brief(name)} ignoré : nom aléatoire.");
                    }

                    break;

                case ComputerNameMode.Prompt when name == "*":
                    WarningDetailed("NTL-UNATT-119", path, "Nom « * » ignoré : nom demandé pendant l'installation.");
                    break;

                // Un texte proposé n'est qu'une suggestion, que la personne corrige : il ne bloque rien.
                case ComputerNameMode.Prompt when Has(name) && UnattendValidation.CheckProposedName(name) is { } reason:
                    WarningDetailed("NTL-UNATT-119", path, $"Nom proposé ignoré : {reason}.");
                    break;

                case ComputerNameMode.Fixed:
                    if (!Has(name))
                    {
                        ErrorDetailed("NTL-UNATT-113", path, "Nom d'ordinateur manquant.");
                    }
                    else
                    {
                        (string? Deployment, string? Advice) serial =
                            WdsEnabled && (Wds!.AttachUnattend || u.EmbedInImage) ? ("un déploiement WDS", "modèle de nom ou nom aléatoire")
                            : NetworkEnabled ? ("un déploiement par le kit réseau", "modèle de nom ou nom aléatoire")
                            : FogCaptureKit ? ("une image de référence capturée par FOG", "nom aléatoire (le client FOG donne ensuite au poste le nom de son hôte)")
                            : default;
                        if (serial.Deployment is not null)
                        {
                            WarningDetailed(
                                "NTL-UNATT-149",
                                path,
                                $"Tous les postes installés porteront le nom {Brief(name)}.",
                                $"Conflits sur le réseau et dans le domaine avec {serial.Deployment} ; mode adapté : {serial.Advice}.");
                        }

                        CheckFixedComputerName(name);
                        var account = Items(u.LocalAccounts).FirstOrDefault(a => string.Equals(a.Item.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase)).Item;
                        if (account is not null)
                        {
                            ErrorDetailed("NTL-UNATT-122", path, $"Le nom d'ordinateur {Brief(name)} est aussi celui d'un compte local.");
                        }
                    }

                    break;

                case ComputerNameMode.Pattern:
                    if (!Has(name))
                    {
                        ErrorDetailed("NTL-UNATT-113", path, "Modèle de nom d'ordinateur manquant (ex. « PC-{SERIAL:8} »).");
                        break;
                    }

                    CheckNamePattern(name);
                    break;
            }
        }

        private void CheckNamePattern(string name)
        {
            const string path = "unattend.computerName";
            var tokens = NameToken().Matches(name);
            var length = NameToken().Replace(name, string.Empty).Length;
            foreach (Match token in tokens)
            {
                var format = NameTokenFormat().Match(token.Groups[1].Value);
                if (!format.Success)
                {
                    ErrorDetailed("NTL-UNATT-120", path, $"Jeton {Brief(token.Value, 30)} inconnu : {{SERIAL:n}}, {{MAC:n}} ou {{RANDOM:n}} attendu.");
                    continue;
                }

                var count = format.Groups[3].Success ? int.Parse(format.Groups[3].Value, CultureInfo.InvariantCulture) : 1;
                if (count is < 1 or > 15)
                {
                    ErrorDetailed("NTL-UNATT-120", path, $"Jeton {Brief(token.Value, 30)} : 1 à 15 caractères attendus.");
                }

                length += Math.Clamp(count, 1, 15);
            }

            if (tokens.Count == 0)
            {
                ErrorDetailed("NTL-UNATT-121", path, $"Modèle {Brief(name, 30)} sans jeton {{SERIAL:n}}, {{MAC:n}} ou {{RANDOM:n}}.");
            }

            if (length > ComputerNameRules.MaxLength)
            {
                ErrorDetailed(
                    "NTL-UNATT-114",
                    path,
                    $"Le modèle donne des noms de {Number(length)} caractères : {Number(ComputerNameRules.MaxLength)} au maximum.");
            }

            CheckComputerNameCharacters(NameToken().Replace(name, string.Empty));
        }

        /// <summary>Carte de référence, adresses ignorées et nom de repli d'un modèle.</summary>
        private void CheckComputerNameAddress(UnattendOptions u)
        {
            foreach (var (index, entry) in Items(u.ComputerNameIgnoredAddresses))
            {
                if (NetworkAddress.Digits(entry) is not { Length: >= NetworkAddress.VendorLength })
                {
                    ErrorDetailed(
                        "NTL-UNATT-154",
                        $"unattend.computerNameIgnoredAddresses[{Number(index)}]",
                        $"Adresse ignorée {Show(entry)} : adresse MAC ou préfixe de constructeur attendu.",
                        "De 6 à 12 chiffres hexadécimaux, ex. « 00:50:B6 ».");
                }
            }

            var isProposal = u.ComputerNameMode == ComputerNameMode.Prompt && u.ComputerName?.Contains('{') == true;
            if (u.ComputerNameMode != ComputerNameMode.Pattern && !isProposal)
            {
                if (u.ComputerNameAddress != ComputerNameAddress.BuiltInWiredFirst || u.ComputerNameFallback != ComputerNameFallback.OtherIdentifier)
                {
                    InfoDetailed("NTL-UNATT-156", "unattend.computerNameMode", "Carte de référence et nom de repli : sans effet sans modèle de nom.");
                }

                return;
            }

            if (u.ComputerNameAddress == ComputerNameAddress.FogHost && P.Deployment?.Fog is not { Enabled: true, Ssh.Enabled: true })
            {
                WarningDetailed(
                    "NTL-UNATT-155",
                    "unattend.computerNameAddress",
                    FogEnabled
                        ? "Sans accès SSH, le script qui donne au poste l'adresse de FOG est à installer à la main."
                        : "L'adresse de l'hôte FOG ne sera pas connue du poste : l'intégration FOG est désactivée.",
                    u.ComputerNameFallback != ComputerNameFallback.None ? "Sans elle, le nom vient de la carte filaire intégrée."
                    : isProposal ? "Sans elle, aucun nom n'est proposé."
                    : JoinMovedToPostSetup || P.Domain?.Mode == DomainJoinMode.PostSetup ? "Sans elle, le poste n'est ni renommé ni joint."
                    : "Sans elle, le poste n'est pas renommé.");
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
                        ErrorDetailed("NTL-UNATT-114", path, $"Nom d'ordinateur de {Number(name.Length)} caractères : {Number(ComputerNameRules.MaxLength)} au maximum.");
                        break;

                    case ComputerNameProblem.TooShort:
                        ErrorDetailed("NTL-UNATT-150", path, $"Nom d'ordinateur {Brief(name)} trop court : {Number(ComputerNameRules.MinLength)} caractères au minimum.");
                        break;

                    case ComputerNameProblem.InvalidCharacters:
                        CheckComputerNameCharacters(name);
                        break;

                    case ComputerNameProblem.EdgeHyphen:
                        ErrorDetailed("NTL-UNATT-118", path, $"Nom d'ordinateur {Brief(name)} : pas de tiret au début ni à la fin.");
                        break;

                    case ComputerNameProblem.DigitsOnly:
                        ErrorDetailed("NTL-UNATT-116", path, $"Nom d'ordinateur {Brief(name)} : un nom fait de chiffres seulement est refusé.");
                        break;

                    case ComputerNameProblem.Reserved:
                        ErrorDetailed("NTL-UNATT-151", path, $"Nom d'ordinateur refusé : {ComputerNameRules.Describe(name, problem)}.");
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
                ErrorDetailed("NTL-UNATT-115", path, $"Caractères interdits dans le nom d'ordinateur : {shown}.");
            }
            else if (!text.All(ComputerNameRules.IsAllowedCharacter))
            {
                ErrorDetailed(
                    "NTL-UNATT-118",
                    path,
                    "Nom d'ordinateur : lettres sans accent, chiffres et tirets seulement.");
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
                    ErrorDetailed("NTL-UNATT-123", path + ".name", "Nom de compte local vide.");
                    continue;
                }

                if (name.Length > 20)
                {
                    ErrorDetailed("NTL-UNATT-123", path + ".name", $"Nom de compte {Brief(name)} trop long : 20 caractères au maximum.");
                }
                else if (name.IndexOfAny(AccountNameForbiddenCharacters.ToCharArray()) >= 0 || name.EndsWith('.') || name.All(c => c is '.' or ' '))
                {
                    ErrorDetailed("NTL-UNATT-123", path + ".name", $"Nom de compte {Brief(name, 30)} invalide.",
                        "Caractères / \\ [ ] : ; | = , + * ? < > \" % @ interdits, pas de point final.");
                }

                if (ReservedAccountNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    ErrorDetailed("NTL-UNATT-124", path + ".name", $"Le nom {Brief(name)} est réservé par Windows.");
                }

                if (!names.Add(name))
                {
                    ErrorDetailed("NTL-UNATT-125", path + ".name", $"Le compte {Brief(name)} est défini plusieurs fois.");
                }

                if (!IsSet(account.Password))
                {
                    WarningDetailed("NTL-UNATT-126", path + ".password", $"Le compte {Brief(name)} n'a pas de mot de passe.");
                }

                if (account.DisplayName?.Length > 256)
                {
                    ErrorDetailed("NTL-UNATT-141", path + ".displayName", "Nom complet trop long : 256 caractères au maximum.");
                }
            }

            if (count > 0 && administrators == 0 && !u.EnableBuiltInAdministrator)
            {
                WarningDetailed("NTL-UNATT-127", "unattend.localAccounts", "Aucun compte local n'est administrateur.");
            }

            if (count == 0 && !u.EnableBuiltInAdministrator)
            {
                InfoDetailed("NTL-UNATT-128", "unattend.localAccounts", "Aucun compte local : l'installation demandera d'en créer un.");
            }

            if (u.EnableBuiltInAdministrator && !IsSet(u.AdministratorPassword))
            {
                WarningDetailed("NTL-UNATT-129", "unattend.administratorPassword", "L'administrateur intégré est activé sans mot de passe.");
            }

            if (u.AutoLogon is not { Enabled: true } autoLogon)
            {
                return;
            }

            if (!Has(autoLogon.Username))
            {
                ErrorDetailed("NTL-UNATT-130", "unattend.autoLogon.username", "Ouverture de session automatique sans compte.");
            }
            else
            {
                var user = autoLogon.Username.Trim();
                var builtIn = user.Equals("Administrator", StringComparison.OrdinalIgnoreCase) || user.Equals("Administrateur", StringComparison.OrdinalIgnoreCase);
                if (!names.Contains(user) && !(builtIn && u.EnableBuiltInAdministrator) && !Has(autoLogon.Domain))
                {
                    WarningDetailed("NTL-UNATT-133", "unattend.autoLogon.username", $"Ouverture de session automatique : compte {Brief(user)} non défini.");
                }
            }

            if (!IsSet(autoLogon.Password))
            {
                WarningDetailed("NTL-UNATT-131", "unattend.autoLogon.password", "Ouverture de session automatique sans mot de passe.");
            }

            if (autoLogon.LogonCount < 1)
            {
                ErrorDetailed("NTL-UNATT-132", "unattend.autoLogon.logonCount", $"Nombre d'ouvertures automatiques {Number(autoLogon.LogonCount)} invalide : 1 ou plus attendu.");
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
                        ErrorDetailed("NTL-UNATT-138", Index(path, i) + ".commandLine", "Commande vide.");
                    }

                    if (command.WillReboot is { } reboot && !new[] { "Never", "Always", "OnRequest" }.Contains(reboot.Trim(), StringComparer.OrdinalIgnoreCase))
                    {
                        ErrorDetailed("NTL-UNATT-139", Index(path, i) + ".willReboot", $"Valeur {Brief(reboot)} invalide : Never, Always ou OnRequest attendu.");
                    }
                }
            }
        }
    }
}

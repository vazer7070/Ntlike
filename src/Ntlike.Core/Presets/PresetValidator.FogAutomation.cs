using System.Text.RegularExpressions;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Deployment.Fog.Registration;
using Ntlike.Core.Unattend;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    /// <summary>Longueur maximale du nom d'un groupe FOG.</summary>
    private const int FogGroupNameLength = 50;

    /// <summary>Méthodes de démarrage sur le disque connues de FOG.</summary>
    internal static readonly string[] FogExitTypes =
        ["sanboot", "grub", "grub_first_hdd", "grub_first_cdrom", "grub_first_found_windows", "refind_efi", "exit"];

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex FogProfileSlug();

    [GeneratedRegex("^[A-Za-z0-9-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex WindowsNameCharacters();

    [GeneratedRegex("^/dev/[A-Za-z0-9/_:.-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex FogDiskPath();

    private sealed partial class Checker
    {
        /// <summary>Publication, profil d'inscription et menu (<c>deployment.fog</c>).</summary>
        private void CheckFogAutomation()
        {
            if (Fog is not { Enabled: true } f)
            {
                return;
            }

            if (f.ImageCompression is { } compression && compression is < 0 or > 22)
            {
                FogError("NTL-FOG-201", "deployment.fog.imageCompression", $"Compression FOG {Number(compression)} inconnue : de 0 à 22.");
            }

            var publish = f.Publish ?? new FogPublishOptions();
            var registration = f.Registration is { Enabled: true } r ? r : null;
            var menu = f.Menu is { Enabled: true } m ? m : null;
            if (publish.Enabled)
            {
                CheckFogPublish(f, publish);
            }
            else if (registration is not null || menu is not null)
            {
                FogWarning(
                    "NTL-FOG-202",
                    "deployment.fog.publish.enabled",
                    "Inscription des postes et menu PXE : appliqués seulement à la publication, qui est désactivée.");
            }

            if (registration is not null)
            {
                CheckFogRegistration(publish, registration, menu);
            }

            if (menu is not null)
            {
                CheckFogMenu(f, menu);
            }
        }

        /// <summary>Au moins un logiciel activé peut devenir un snapin.</summary>
        private bool HasSnapin => FogSnapinPackage.Any(P);

        /// <summary>Le preset demande des snapins : fichiers ou envoi sur le serveur.</summary>
        private bool MakesSnapins => P.Deployment?.Fog is { Enabled: true } fog && (fog.GenerateSnapins || fog.Publish is { Enabled: true, UploadSnapins: true });

        private void CheckFogPublish(FogOptions f, FogPublishOptions publish)
        {
            if (!IsSet(f.ApiToken) && !IsSet(f.OAuthClientSecret))
            {
                FogWarning("NTL-FOG-203", "deployment.fog.apiToken", "Publication FOG sans jeton d'API.", "Le jeton se crée dans FOG : Administration > API > API Tokens.");
            }

            if (publish.UploadSnapins && !HasSnapin)
            {
                FogWarning("NTL-FOG-204", "deployment.fog.publish.uploadSnapins", "Envoi de snapins : aucun logiciel à proposer.");
            }

            if (publish.UploadWinPE && P.System == PresetSystem.Windows)
            {
                if (!NetworkEnabled)
                {
                    FogWarning("NTL-FOG-205", "deployment.fog.publish.uploadWinPE", "Envoi du WinPE sans kit de déploiement réseau : il n'y a rien à envoyer.");
                }

                if (!FogWebSession.HasAccount(publish))
                {
                    FogWarning(
                        "NTL-FOG-206",
                        "deployment.fog.publish.userName",
                        "L'envoi du WinPE demande un compte de l'interface web de FOG.",
                        "L'API de FOG n'accepte pas ce fichier. Sans compte, seule l'entrée de menu est créée, si l'adresse du kit est indiquée.");
                }
            }

            if (Has(publish.UserName) != IsSet(publish.Password))
            {
                FogWarning(
                    "NTL-FOG-207",
                    Has(publish.UserName) ? "deployment.fog.publish.password" : "deployment.fog.publish.userName",
                    "Compte de l'interface web de FOG incomplet : nom et mot de passe attendus.");
            }

            CheckFogGroups(publish.Groups, "deployment.fog.publish.groups");
            if (TargetDiskText.SizeProblem(publish.TargetDisk) is { } diskProblem)
            {
                FogError("NTL-FOG-070", "deployment.fog.publish.targetDisk.minSizeGb", diskProblem);
            }

            if (FogTargetDisk.From(publish.TargetDisk) is { Losses.Count: > 0 } disk)
            {
                FogWarning(
                    "NTL-FOG-071",
                    "deployment.fog.publish.targetDisk",
                    "FOG n'applique pas toute la règle du disque" + (disk.AsksOnHost ? " : un poste à plusieurs disques demande lequel." : "."),
                    "Dans FOG : " + string.Join(", ", disk.Losses) + ".");
            }

            var hasGroups = Items(publish.Groups).Any(g => Has(g.Item));
            if ((publish.ActiveDirectoryDefaults || (publish.GroupActiveDirectory && hasGroups)) && !Has(P.Domain?.Domain))
            {
                FogWarning(
                    "NTL-FOG-209",
                    "domain.domain",
                    "Réglages Active Directory de FOG demandés sans domaine.");
            }

            if (FogTargetDisk.From(publish.TargetDisk) is not null && !FogRegistrationPlugin.IsRequested(P))
            {
                if (!hasGroups)
                {
                    Info("NTL-FOG-072", "deployment.fog.publish.targetDisk", "Sans groupe, la règle du disque ne sert qu'à l'import des postes.");
                }

                // FOG déploie un poste inconnu dès son inscription, avant que NTLike puisse écrire la règle dans sa fiche.
                if (f.Registration is { Enabled: true, DeployImmediately: true })
                {
                    FogWarning(
                        "NTL-FOG-073",
                        "deployment.fog.registration.plugin.enabled",
                        "Un poste inconnu est déployé sans la règle du disque.",
                        "Cochez « Finir l'inscription par l'extension NTLike du serveur ».");
                }
            }

            if (!hasGroups && (publish.GroupActiveDirectory || Has(publish.GroupKernelArguments)))
            {
                FogWarning("NTL-FOG-210", "deployment.fog.publish.groups", "Réglages de groupe FOG sans groupe : ils ne s'appliquent à aucun hôte.");
            }
        }

        private void CheckFogGroups(List<string>? groups, string path)
        {
            foreach (var (index, name) in Items(groups))
            {
                if (!Has(name) || name.Trim().Length > FogGroupNameLength || name.Any(char.IsControl))
                {
                    FogError("NTL-FOG-208", $"{path}[{Number(index)}]", $"Groupe FOG {Show(name)} : nom de 1 à {Number(FogGroupNameLength)} caractères attendu.");
                }
            }
        }

        private void CheckFogRegistration(FogPublishOptions publish, FogRegistrationOptions r, FogMenuOptions? menu)
        {
            const string root = "deployment.fog.registration.";
            if (!Has(r.Slug) || !FogProfileSlug().IsMatch(r.Slug.Trim()))
            {
                FogError("NTL-FOG-211", root + "slug", $"Identifiant de profil {Show(r.Slug)} : minuscules, chiffres et tirets, 64 au maximum.");
            }

            if (r.NextNumber < 0)
            {
                FogError("NTL-FOG-212", root + "nextNumber", $"Premier numéro {Number(r.NextNumber)} invalide : 0 ou plus.");
            }

            if (r.Plugin is { Enabled: true } plugin)
            {
                CheckFogPlugin(r, plugin);
            }

            if (r.Plugin is not { Enabled: true } || !FogRegistrationPlugin.UsesWindowsTokens(r.NameMask))
            {
                CheckFogNameMask(r.NameMask, root + "nameMask");
            }

            CheckFogWindowsName(r, root + "nameMask");
            CheckFogGroups(r.Groups, root + "groups");
            var groups = Items(r.Groups).Count(g => Has(g.Item));
            if (Has(r.NameMask))
            {
                if (FogPublisher.UsesProfile(r))
                {
                    if (groups > 0 && !FogWebSession.HasAccount(publish))
                    {
                        FogWarning("NTL-FOG-216", root + "groups", "Les groupes d'un profil d'inscription demandent un compte de l'interface web de FOG.");
                    }
                }
                else if (groups > 1)
                {
                    FogWarning(
                        "NTL-FOG-217",
                        root + "groups",
                        "Sans numéro dans le nom, FOG n'inscrit les postes que dans un groupe : le premier.",
                        "Un nom avec « * » passe par un profil d'inscription, qui accepte plusieurs groupes.");
                }
            }

            if (Has(r.ProductKey))
            {
                FogWarning(
                    "NTL-FOG-218",
                    root + "productKey",
                    "FOG n'enregistre à l'inscription que la clé du firmware : celle-ci est ignorée.",
                    "Utilisez la clé du micrologiciel, ou celle du fichier de réponses.");
            }

            if (r.SmbiosIdentity is not FogSmbiosIdentity.Register && NetworkAddress.Prefixes(P.Unattend?.ComputerNameIgnoredAddresses).Count > 0)
            {
                FogInfo(
                    "NTL-FOG-045",
                    root + "smbiosIdentity",
                    "Un ordinateur neuf sur un dock déjà connu de FOG serait pris pour un autre.",
                    "Inscrivez-le d'après son firmware : FOG lui crée alors son propre hôte.");
            }

            var defaultEntry = menu?.DefaultEntry?.Trim();
            var defaultInMenu = Has(r.Slug) && Has(r.NameMask)
                && (string.Equals(defaultEntry, FogPublisher.RegistrationEntryName(r), StringComparison.OrdinalIgnoreCase)
                    || (!FogPublisher.UsesProfile(r) && string.Equals(defaultEntry, FogPublisher.BuiltInQuickRegistrationEntry, StringComparison.OrdinalIgnoreCase)));
            if (menu is { Hidden: true } && (r.DefaultForUnknownHosts || defaultInMenu))
            {
                FogWarning("NTL-FOG-222", "deployment.fog.menu.hidden", "Menu masqué : un poste inconnu démarre sur son disque, sans s'inscrire.");
            }
            else if (r.DeployImmediately && (r.DefaultForUnknownHosts || defaultInMenu) && menu is not { TimeoutSeconds: 0 })
            {
                FogWarning(
                    "NTL-FOG-219",
                    r.DefaultForUnknownHosts ? root + "defaultForUnknownHosts" : "deployment.fog.menu.defaultEntry",
                    FogPublisher.WipesUnknownHosts);
            }
        }

        /// <summary>
        /// Nom de l'inscription et nom de Windows. L'adresse seule (<c>MAC</c>) n'est pas un nom choisi, et un nom aléatoire sans nom de
        /// repli est remplacé par celui de FOG : rien à comparer.
        /// </summary>
        private void CheckFogWindowsName(FogRegistrationOptions r, string path)
        {
            if (Has(r.NameMask) && ComputerNamePrompt.IsAsked(P.Unattend))
            {
                FogWarning(
                    "NTL-FOG-042",
                    path,
                    "FOG et Windows ne donnent pas le même nom au poste.",
                    $"Inscription : {Show(r.NameMask)} ; fichier de réponses : nom demandé pendant l'installation.");
                return;
            }

            if (!Has(r.NameMask) || ComputerNameRule.FromPreset(P) is not { } windows
                || r.NameMask.Trim().Equals("MAC", StringComparison.OrdinalIgnoreCase)
                || (FogRegistrationPlugin.UsesWindowsTokens(r.NameMask) && FogRegistrationPlugin.MaskError(r) is not null)
                || (windows.TakesNameOfFog && FogWindowsHost.IsRequested(P))
                || windows.Pattern.Equals(r.NameMask.Trim().Replace("{SYSSERIAL}", "{SERIAL}", StringComparison.OrdinalIgnoreCase), StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var waits = windows.IsStrict && FogWindowsHost.IsRequested(P) && Domain.DomainPlanner.EffectiveJoin(P.Unattend, P.Domain).Mode == DomainJoinMode.PostSetup;
            FogWarning(
                "NTL-FOG-042",
                path,
                "FOG et Windows ne donnent pas le même nom au poste.",
                $"Inscription : {Show(r.NameMask)} ; fichier de réponses : {Show(windows.Pattern)}."
                    + (waits ? " L'ordinateur ne rejoindra pas le domaine tant que les noms diffèrent." : string.Empty));
        }

        /// <summary>Extension d'inscription : modèle de nom, installation, domaine et disque.</summary>
        private void CheckFogPlugin(FogRegistrationOptions r, FogRegistrationPluginOptions plugin)
        {
            const string root = "deployment.fog.registration.";
            if (Fog!.Ssh is not { Enabled: true })
            {
                FogWarning(
                    "NTL-FOG-040",
                    "deployment.fog.ssh.enabled",
                    "Sans accès SSH, l'extension d'inscription est à installer à la main.",
                    "Son installateur est écrit avec les fichiers de FOG, dans « Registration ».");
            }

            if (FogRegistrationPlugin.UsesWindowsTokens(r.NameMask))
            {
                if (FogRegistrationPlugin.MaskError(r) is { } problem)
                {
                    FogError("NTL-FOG-041", root + "nameMask", problem);
                }
            }

            if (FogRegistrationPlugin.GivesDomain(P) && Fog.Publish is not { ActiveDirectoryDefaults: true })
            {
                FogInfo(
                    "NTL-FOG-043",
                    "deployment.fog.publish.activeDirectoryDefaults",
                    "Le compte de jonction des postes inscrits est celui déjà réglé dans FOG.",
                    "Pour y mettre celui du preset, cochez les réglages Active Directory par défaut de la publication.");
            }

            if (Has(plugin.PrimaryDisk) && !FogDiskPath().IsMatch(plugin.PrimaryDisk.Trim()))
            {
                FogWarning("NTL-FOG-044", root + "plugin.primaryDisk", $"Disque {Show(plugin.PrimaryDisk)} : chemin Linux attendu (ex. « /dev/nvme0n1 »).");
            }
        }

        /// <summary>Nom donné aux postes : FOG remplace par l'adresse MAC un nom qu'il refuse, et Windows garde alors ce nom.</summary>
        private void CheckFogNameMask(string? mask, string path)
        {
            if (!Has(mask))
            {
                FogError("NTL-FOG-213", path, "Modèle de nom des postes vide.");
                return;
            }

            if (FogHostNames.RegistrationMaskError(mask) is { } problem)
            {
                FogError("NTL-FOG-223", path, problem, FogRegistrationPlugin.UsesWindowsTokens(mask) ? "L'extension d'inscription de NTLike accepte ce modèle." : null);
                return;
            }

            const string serial = "{SYSSERIAL}";
            var text = mask.Trim();
            if (text.Equals("MAC", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var hasSerial = text.Contains(serial, StringComparison.Ordinal);
            var hasNumber = text.Contains('*', StringComparison.Ordinal);
            var fixedPart = text.Replace(serial, string.Empty, StringComparison.Ordinal);
            var letters = fixedPart.Replace("*", string.Empty, StringComparison.Ordinal);
            if (!WindowsNameCharacters().IsMatch(letters) || fixedPart.Length + (hasSerial ? 1 : 0) > FogHostNames.MaxLength
                || (!hasSerial && letters.All(char.IsAsciiDigit)))
            {
                FogWarning(
                    "NTL-FOG-214",
                    path,
                    $"Modèle de nom {Show(text)} : Windows refuserait ces noms.",
                    "15 caractères au maximum : lettres, chiffres et tirets, mais pas seulement des chiffres. Jetons de FOG : {SYSSERIAL}, un « * » par chiffre, ou MAC seul.");
            }

            if (hasSerial && hasNumber)
            {
                FogWarning("NTL-FOG-215", path, "Numéro de série et numéro d'ordre dans le même nom : FOG ne remplit que le numéro d'ordre.");
            }
            else if (!hasSerial && !hasNumber)
            {
                FogWarning("NTL-FOG-215", path, $"Modèle de nom {Show(text)} sans jeton : FOG refusera le deuxième poste, de même nom.");
            }
        }

        private void CheckFogMenu(FogOptions f, FogMenuOptions menu)
        {
            const string root = "deployment.fog.menu.";
            foreach (var (value, name) in new[] { (menu.TimeoutSeconds, "timeoutSeconds"), (menu.HiddenTimeoutSeconds, "hiddenTimeoutSeconds") })
            {
                if (value < 0)
                {
                    FogError("NTL-FOG-220", root + name, $"Durée {Number(value.Value)} invalide : 0 seconde ou plus.");
                }
            }

            foreach (var (value, name) in new[] { (menu.BiosExitType, "biosExitType"), (menu.EfiExitType, "efiExitType") })
            {
                if (Has(value) && !FogExitTypes.Contains(value.Trim(), StringComparer.Ordinal))
                {
                    FogError("NTL-FOG-221", root + name, $"Démarrage sur le disque {Show(value)} inconnu de FOG.", "Valeurs : " + string.Join(", ", FogExitTypes) + ".");
                }
            }

            // FOG montre toujours son menu à un poste inconnu : l'inscription et l'entrée par défaut gardent leur effet.
            if (menu.NoMenu == true && (P.System == PresetSystem.Linux ? f.GenerateIpxeMenu : f.Publish?.UploadWinPE == true))
            {
                FogWarning(
                    "NTL-FOG-222",
                    root + "noMenu",
                    "Sans menu PXE, un poste inscrit démarre sur son disque : les entrées du menu ne lui servent pas.");
            }
        }

        private static string? FogEntryProblem(FogOptions f) =>
            new FogPxeMenuEntryDefinition { Name = f.IpxeMenuEntryName?.Trim() ?? string.Empty, Params = FogIpxe.WimbootScript() }.Validate() is { Count: > 0 } problems
                ? problems[0]
                : null;

        private void FogError(string code, string path, string message, string? detail = null) =>
            _issues.Add(new ValidationIssue(IssueSeverity.Error, code, message) { Path = path, Detail = detail });

        private void FogInfo(string code, string path, string message, string? detail = null) =>
            _issues.Add(new ValidationIssue(IssueSeverity.Info, code, message) { Path = path, Detail = detail });

        private void FogWarning(string code, string path, string message, string? detail = null) =>
            _issues.Add(new ValidationIssue(IssueSeverity.Warning, code, message) { Path = path, Detail = detail });
    }
}

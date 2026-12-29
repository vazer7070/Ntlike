using System.Globalization;
using Ntlike.Core.Catalog.Linux;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Boot;
using Ntlike.Core.Linux.Desktop;
using Ntlike.Core.Linux.Devices;
using Ntlike.Core.Linux.Domain;
using Ntlike.Core.Linux.Files;
using Ntlike.Core.Linux.FirstBoot;
using Ntlike.Core.Linux.Identity;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Kernel;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Network;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Registration;
using Ntlike.Core.Linux.Scripts;
using Ntlike.Core.Linux.Security;
using Ntlike.Core.Linux.Services;
using Ntlike.Core.Linux.Settings;
using Ntlike.Core.Linux.Software;
using Ntlike.Core.Presets;
using LinuxNetworkOptions = Ntlike.Core.Linux.Network.LinuxNetworkOptions;

namespace Ntlike.Cli.Reports;

/// <summary>Résumé de la section <c>linux</c>. Mêmes règles : ni secret, ni contenu de script, ni ligne de commande.</summary>
internal static partial class PresetSummary
{
    private static PresetSummarySection[] LinuxSections(LinuxOptions linux) =>
    [
        Section("linux.image", "Systèmes de l'image", DescribeImage(linux.Image)),
        Section("linux.repositories", "Dépôts", DescribeRepositories(linux.Repositories)),
        Section("linux.registration", "Abonnement", DescribeRegistration(linux.Registration)),
        Section("linux.packages", "Paquets", DescribePackages(linux.Packages)),
        Section("linux.snaps", "Snaps", DescribeSnaps(linux.Snaps)),
        Section("linux.flatpaks", "Flatpak", DescribeFlatpaks(linux.Flatpaks)),
        Section("linux.kernel", "Noyau et pilotes", DescribeKernel(linux.Kernel)),
        Section("linux.identity", "Système", DescribeIdentity(linux.Identity)),
        Section("linux.settings", "Réglages", DescribeSettings(linux.Settings)),
        Section("linux.services", "Services", DescribeServices(linux.Services)),
        Section("linux.network", "Réseau", DescribeNetwork(linux.Network)),
        Section("linux.security", "Sécurité", DescribeSecurity(linux.Security)),
        Section("linux.boot", "Démarrage", DescribeBoot(linux.Boot)),
        Section("linux.desktop", "Bureau", DescribeDesktop(linux.Desktop)),
        Section("linux.files", "Fichiers", DescribeFiles(linux.Files)),
        Section("linux.domain", "Domaine", DescribeDomain(linux.Domain)),
        Section("linux.printers", "Imprimantes", DescribePrinters(linux.Printers)),
        Section("linux.shares", "Partages réseau", DescribeShares(linux.Shares)),
        Section("linux.software", "Logiciels", DescribeSoftware(linux.Software)),
        Section("linux.scripts", "Scripts", DescribeScripts(linux.Scripts)),
        Section("linux.firstBoot", "Premier démarrage", DescribeFirstBoot(linux.FirstBoot)),
        Section("linux.install", "Installation", DescribeInstall(linux.Install)),
        Section("linux.media", "Support", DescribeMedia(linux.Media)),
        Section("linux.output", "Sortie", DescribeOutput(linux.Output)),
    ];

    private static IEnumerable<PresetSummaryGroup?> DescribeImage(LinuxImageOptions options)
    {
        yield return options.Variants.Contains(LinuxTargets.None, StringComparer.OrdinalIgnoreCase)
            ? Statement(true, "Aucun système installé modifié")
            : List("Systèmes modifiés", options.Variants);
        yield return List("Langues gardées", options.Languages);
        yield return Statement(options.RemoveOthers, "Autres systèmes et langues retirés");
        yield return Statement(options.ModifyLive, "Session live modifiée aussi");
        yield return Statement(options.Passphrase is not null, "Disque chiffré ouvert par sa phrase de passe");
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeRepositories(LinuxRepositoryOptions options)
    {
        yield return List("Dépôts ajoutés", options.Add.Select(r => $"{r.Name} — {WithoutUser(r.Url)}" + Details(
            r.Enabled ? null : "désactivé",
            r.BuildOnly ? "pour la construction seulement" : null,
            r.Signature == LinuxSignature.None ? "sans contrôle de signature" : null)));
        yield return List("Dépôts retirés", options.Remove);
        yield return List("Dépôts désactivés", options.Disable);
        yield return List("Dépôts remis en marche", options.Enable);
        var scope = options.MirrorBuildOnly ? " (pour la construction seulement)" : string.Empty;
        yield return Value("Miroir", WithoutUser(options.Mirror) is { Length: > 0 } mirror ? mirror + scope : null);
        yield return Value("Miroir des correctifs de sécurité", WithoutUser(options.SecurityMirror) is { Length: > 0 } security ? security + scope : null);
        yield return List("Suites ajoutées", options.Suites);
        yield return List("Sections activées", options.Components);
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeRegistration(LinuxRegistrationOptions options)
    {
        if (options is { Key: null, Password: null, Enable.Count: 0, Disable.Count: 0 } && string.IsNullOrWhiteSpace(options.Organization + options.Account + options.Email + options.Server))
        {
            yield break;
        }

        yield return Statement(true, "Enregistrement " + (options.When == LinuxRegistrationTime.Install ? "à la fin de l'installation" : "au premier démarrage")
            + (options.Key is not null ? " avec une clé" : string.Empty));
        yield return Value("Organisation", options.Organization);
        yield return Value("Compte", options.Account);
        yield return Value("Adresse électronique", options.Email);
        yield return Value("Serveur", options.Server);
        yield return Value("Autorité du serveur", options.ServerCertificate);
        yield return List("Services, dépôts et modules activés", options.Enable);
        yield return List("Services, dépôts et modules désactivés", options.Disable);
    }

    private static IEnumerable<PresetSummaryGroup?> DescribePackages(LinuxPackageOptions options)
    {
        var catalog = LinuxPackageCatalog.Default;
        yield return List("Groupes retirés", options.RemoveGroups.Select(id => Named(id, catalog.RemovalGroup(id)?.Name)));
        yield return List("Paquets retirés", options.Remove.Where(IsRemoval));
        yield return List("Paquets retirés seuls", options.RemoveOnly.Where(IsRemoval));
        yield return List("Paquets gardés", options.Keep.Concat(options.Remove.Concat(options.RemoveOnly).Where(l => !IsRemoval(l)).Select(l => l[1..])));
        yield return List("Paquets bloqués", options.Block);
        yield return List("Fichiers exclus", options.ExcludeFiles);
        yield return List("Groupes ajoutés", options.InstallGroups.Select(id =>
        {
            var (group, isFull) = catalog.InstallGroup(id);
            return Named(id, group is null ? null : isFull ? group.Name + ", version complète" : group.Name);
        }));
        yield return List("Paquets ajoutés", options.Install);
        yield return List("Fichiers de paquets ajoutés", options.Files);
        yield return List("Traductions ajoutées", options.Languages);
        yield return List("Paquets retenus à leur version", options.Hold);
        yield return options.Recommended is { } recommended ? Statement(true, recommended ? "Paquets recommandés ajoutés aussi" : "Paquets recommandés laissés de côté") : null;
        yield return Statement(!options.RemoveUnused, "Paquets devenus inutiles gardés");
        yield return Statement(options.KeepConfiguration, "Réglages des paquets retirés gardés");
        yield return Value("Mise à jour pendant la construction", options.Upgrade switch
        {
            LinuxUpgrade.Security => "correctifs de sécurité",
            LinuxUpgrade.All => "tous les paquets",
            _ => null,
        });
        yield return Value("Mises à jour automatiques du poste", options.AutomaticUpdates switch
        {
            LinuxAutomaticUpdates.None => "aucune",
            LinuxAutomaticUpdates.Security => "correctifs de sécurité",
            LinuxAutomaticUpdates.All => "tous les paquets",
            _ => null,
        });
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeSnaps(LinuxSnapOptions options)
    {
        yield return Statement(options.RemoveSnapd, "Tous les snaps retirés, snapd compris");
        yield return List("Snaps retirés", options.Remove.Where(IsRemoval));
        yield return List("Snaps gardés", options.Remove.Where(l => !IsRemoval(l)).Select(l => l[1..]));
        yield return List("Snaps ajoutés", options.Install.Select(s => s.Name + Details(s.Channel, s.Classic ? "confinement classique" : null, s.File)));
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeFlatpaks(LinuxFlatpakOptions options)
    {
        yield return List("Dépôts ajoutés", options.Remotes.Select(r => $"{r.Name} — {WithoutUser(r.Url)}"));
        yield return List("Applications retirées", options.Remove.Where(IsRemoval));
        yield return List("Applications gardées", options.Remove.Where(l => !IsRemoval(l)).Select(l => l[1..]));
        yield return List("Applications ajoutées", options.Install);
        yield return List("Fichiers ajoutés", options.Files);
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeKernel(LinuxKernelOptions options)
    {
        yield return List("Noyaux ajoutés", options.Install);
        yield return List("Noyaux retirés", options.Remove);
        yield return Statement(options.Headers, "En-têtes des noyaux ajoutés");
        yield return List("Pilotes ajoutés", options.Drivers.Select(d => (string.IsNullOrWhiteSpace(d.Path) ? d.Package : d.Path) + Details(d.InInitramfs ? "dès l'initramfs" : null)));
        yield return Statement(options.RecommendedDrivers, "Pilotes recommandés installés au premier démarrage");
        yield return List("Microprogrammes ajoutés", options.Firmware);
        yield return List("Modules chargés au démarrage", options.LoadModules);
        yield return List("Modules chargés dès l'initramfs", options.InitramfsModules);
        yield return List("Modules bloqués", options.BlockModules);
        yield return List("Options de modules", options.ModuleOptions.Select(m => $"{m.Module} : {m.Options}"));
        yield return List("Paramètres du noyau", options.Parameters);
        yield return List("Paramètres du noyau retirés", options.RemoveParameters);
        yield return Statement(!string.IsNullOrWhiteSpace(options.Signing.KeyFile), "Modules ajoutés signés" + (options.Signing.EnrollmentPassword is null ? string.Empty : ", certificat inscrit sur les postes"));
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeIdentity(LinuxIdentityOptions options)
    {
        yield return Value("Nom de l'ordinateur", options.HostName);
        yield return Value("Langue", options.Language);
        yield return List("Autres langues", options.Locales);
        yield return Statement(!options.LanguagePacks, "Traductions non ajoutées");
        yield return Value("Clavier", string.Join(' ', new[] { options.KeyboardLayout, options.KeyboardVariant, options.KeyboardOptions }.Where(k => !string.IsNullOrWhiteSpace(k))));
        yield return Value("Fuseau horaire", options.TimeZone);
        yield return List("Serveurs de temps", options.TimeServers);
        yield return List("Comptes créés", options.Accounts.Select(a => a.Name + Details(
            a.Administrator ? a.PasswordlessSudo ? "administrateur, sans mot de passe" : "administrateur" : null,
            a.System ? "compte de service" : null,
            a.Groups.Count > 0 ? "groupes " + string.Join(", ", a.Groups) : null,
            a.SshKeys.Count > 0 ? "clé SSH" : null,
            string.IsNullOrWhiteSpace(a.Picture) ? null : "image " + a.Picture)));
        yield return List("Comptes retirés", options.RemoveAccounts);
        yield return List("Groupes créés", options.Groups.Select(g => g.Name + (g.Members.Count == 0 ? string.Empty : $" : {string.Join(", ", g.Members)}")));
        yield return List("Groupes retirés", options.RemoveGroups);
        yield return Statement(options.RootPassword is not null, "Mot de passe de root changé");
        yield return options.LockRoot is { } locked ? Statement(true, locked ? "Compte root verrouillé" : "Compte root ouvert") : null;
        yield return Statement(options.RootSshKeys.Count > 0, $"Clés SSH de root : {Number(options.RootSshKeys.Count)}");
        yield return List("Règles sudo", options.SudoRules);
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeSettings(LinuxSettingOptions options)
    {
        yield return List("Réglages du catalogue", options.Apply.Select(text =>
        {
            var choice = LinuxSettingChoiceText.Parse(text);
            return LinuxSettingCatalog.Default.Find(choice.Id) is { } setting ? $"{text.Trim()} — {setting.Name}" : $"{text.Trim()} — inconnu du catalogue";
        }));
        yield return List("Paramètres sysctl", options.Sysctl.Select(s => $"{s.Name} = {s.Value}"));
        yield return List("Valeurs de fichiers", options.Values.Select(v =>
            $"{v.File} : {(string.IsNullOrWhiteSpace(v.Section) ? string.Empty : $"[{v.Section}] ")}{v.Key}{(v.Value is null ? " retirée" : v.Separator + Visible(v.Key, v.Value))}"));
        yield return List("Variables d'environnement", options.Environment.Select(v => v.Name));
        yield return List("Limites", options.Limits.Select(l => $"{l.Domain} : {l.Item} = {l.Value}" + Details(l.Kind switch { LinuxLimitKind.Soft => "souple", LinuxLimitKind.Hard => "stricte", _ => null })));
        yield return List("Fichiers temporaires", options.TemporaryFiles);
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeServices(LinuxServiceOptions options)
    {
        yield return List("Activés", options.Enable.Select(Unit));
        yield return List("Désactivés", options.Disable.Select(Unit));
        yield return List("Bloqués", options.Mask.Select(Unit));
        yield return List("Débloqués", options.Unmask.Select(Unit));
        yield return List("Unités ajoutées", options.Add.Select(u => u.Name + Details(u.Enabled ? null : "désactivée")));
        yield return List("Unités complétées", options.Override.Select(u => u.Name));
        yield return List("Tâches planifiées", options.Tasks.Select(t => $"{t.Name} : {t.Schedule}" + Details(t.User == "root" ? null : t.User, t.Enabled ? null : "désactivée")));
        yield return Value("Démarrage du système", options.DefaultTarget);

        static string Unit(string name) => Named(name, LinuxServiceCatalog.Default.Find(name)?.Name);
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeNetwork(LinuxNetworkOptions options)
    {
        yield return Value("Service", options.Renderer switch { LinuxNetworkRenderer.NetworkManager => "NetworkManager", LinuxNetworkRenderer.Networkd => "systemd-networkd", _ => null });
        yield return List("Cartes", options.Interfaces.Select(i => i.Match + Details(
            [.. i.Dhcp ? new[] { "DHCP" } : [], .. i.Addresses, i.Vlan is { } vlan ? $"VLAN {Number(vlan)}" : null, i.WakeOnLan ? "réveil par le réseau" : null])));
        yield return List("Réseaux Wi-Fi", options.Wifi.Select(w => w.Ssid));
        yield return List("Connexions importées", options.Connections);
        yield return List("Serveurs DNS", options.DnsServers);
        yield return List("Domaines de recherche", options.SearchDomains);
        yield return List("Fichier hosts", options.Hosts);
        yield return Value("Proxy", WithoutUser(options.Proxy.Url));
        yield return Value("Configuration automatique du proxy", WithoutUser(options.Proxy.AutoConfigUrl));
        yield return List("Adresses jointes sans proxy", options.Proxy.Exceptions);
        yield return Statement(options.DisableIpv6, "IPv6 désactivé");
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeSecurity(LinuxSecurityOptions options)
    {
        var firewall = options.Firewall;
        yield return firewall.Enabled is { } on ? Statement(true, on ? "Pare-feu actif" : "Pare-feu arrêté") : null;
        yield return Statement(!firewall.BlockIncoming, "Connexions entrantes acceptées sans règle");
        yield return Statement(firewall.BlockOutgoing, "Connexions sortantes refusées sans règle");
        yield return List("Règles de pare-feu", firewall.Rules.Select(LinuxSecurityModule.DescribeRule));
        var ssh = options.Ssh;
        yield return ssh.Enabled is { } server ? Statement(true, server ? "Serveur SSH actif" : "Serveur SSH arrêté") : null;
        yield return ssh.Port is { } port ? Value("Port SSH", Number(port)) : null;
        yield return ssh.PasswordAuthentication is { } passwords ? Statement(true, passwords ? "SSH par mot de passe accepté" : "SSH par mot de passe refusé") : null;
        yield return ssh.RootLogin is { } root ? Statement(true, root ? "SSH de root accepté" : "SSH de root refusé") : null;
        yield return List("Comptes admis par SSH", ssh.Allow);
        yield return List("Autorités de certification", options.Authorities);
        yield return Value("SELinux ou AppArmor", options.AccessControl switch
        {
            LinuxAccessControl.Enforcing => "actif",
            LinuxAccessControl.Permissive => "signale sans bloquer",
            LinuxAccessControl.Disabled => "désactivé",
            _ => null,
        });
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeBoot(LinuxBootOptions options)
    {
        yield return Statement(options.Password is not null, "Menu de démarrage protégé par un mot de passe");
        yield return Value("Fond du menu", options.Background);
        yield return Value("Thème GRUB", options.MenuTheme);
        yield return Value("Logo de l'écran de démarrage", options.Logo);
        yield return Value("Thème Plymouth", options.SplashTheme);
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeDesktop(LinuxDesktopOptions options)
    {
        yield return Value("Environnement", options.Environment is { } environment ? LinuxDesktopModule.DisplayName(environment) : null);
        yield return List("Environnements retirés", options.RemoveEnvironments.Select(LinuxDesktopModule.DisplayName));
        yield return Value("Session par défaut", options.Session);
        yield return Value("Session ouverte sans mot de passe", options.AutoLogin);
        yield return Statement(options.SkipWelcome, "Assistant de première ouverture passé");
        yield return Value("Fond d'écran", options.Wallpaper);
        yield return Value("Écran de verrouillage", options.LockScreen);
        yield return Value("Écran de connexion", options.LoginScreen);
        yield return Value("Image des comptes", options.UserPicture);
        yield return options.Dark is { } dark ? Statement(true, dark ? "Apparence sombre" : "Apparence claire") : null;
        yield return Value("Thème", options.Theme);
        yield return Value("Icônes", options.IconTheme);
        yield return options.Favorites is { } favorites ? List("Applications épinglées", favorites) ?? Statement(true, "Aucune application épinglée") : null;
        yield return List("Applications par défaut", options.DefaultApplications.Select(a => $"{a.Type} : {a.Application}"));
        yield return List("Raccourcis", options.Shortcuts.Select(s => s.Name + Details(s.AtLogin ? "à chaque session" : null)));
        yield return List("Programmes de session arrêtés", options.RemoveAutostart);
        yield return List("Polices", options.Fonts);
        yield return List("Clés dconf", options.Dconf.Select(d => $"{d.Key} = {Visible(d.Key, d.Value)}" + Details(d.Locked ? "verrouillée" : null, d.LoginScreen ? "écran de connexion" : null)));
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeFiles(LinuxFileOptions options)
    {
        yield return List("Éléments retirés", options.Remove.Where(l => !LinuxPathRules.IsKeep(l)));
        yield return List("Éléments gardés", options.Remove.Where(LinuxPathRules.IsKeep).Select(LinuxPathRules.Bare));
        yield return List("Éléments copiés", options.Copy.Select(c => $"{c.Source} -> {c.Path}"));
        yield return List("Fichiers écrits", options.Write.Select(w => w.Path + Details(w.Append ? "à la suite" : null)));
        yield return List("Textes remplacés", options.Edit.Select(e => e.Path));
        yield return List("Liens créés", options.Links.Select(l => $"{l.Path} -> {l.Target}"));
        yield return List("Droits changés", options.Permissions.Select(p => p.Path + Details(p.Mode, p.Owner, p.Recursive ? "avec le contenu" : null)));
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeDomain(LinuxDomainOptions options)
    {
        if (!options.Enabled)
        {
            yield break;
        }

        foreach (var group in options.Directory == LinuxDirectory.Ldap ? DescribeLdap(options) : DescribeJoin(options))
        {
            yield return group;
        }

        var isActiveDirectory = options.Directory == LinuxDirectory.ActiveDirectory;
        var isJoined = options.Directory != LinuxDirectory.Ldap;
        yield return List("Serveurs DNS", options.DnsServers);
        yield return Statement(isActiveDirectory && options.Client == LinuxDomainClient.Winbind, "Service : Winbind");
        yield return List("Sessions autorisées", options.Allow);
        yield return List("Administrateurs du poste", options.Administrators);
        yield return Statement(options.PasswordlessSudo, "Administration sans mot de passe");
        yield return Statement(!options.ShortNames, "Noms d'utilisateurs avec le domaine");
        yield return Value("Dossier personnel", options.HomeFolder);
        yield return Statement(isActiveDirectory && options.GroupPolicyAccess, "Stratégies de groupe d'accès appliquées");
        yield return Value("Nom court du domaine", isActiveDirectory ? options.NetbiosDomain : null);
        yield return Value("Interpréteur de commandes", options.Shell);
        yield return Statement(!options.OfflineLogin, "Sessions refusées hors connexion");
        yield return Statement(!options.CreateHomes, "Dossiers personnels non créés");
        yield return Statement(options.DirectoryIds && (isActiveDirectory || (!isJoined && options.Ldap.Schema == LinuxLdapSchema.ActiveDirectory)), "Numéros d'utilisateurs de l'annuaire");
        yield return Statement(!isActiveDirectory && !options.SudoRules, "Règles sudo de l'annuaire ignorées");
        yield return Statement(!isActiveDirectory && !options.SshKeys, "Clés SSH de l'annuaire ignorées");
        yield return Statement(isJoined && !options.DynamicDns, "Adresse absente du DNS du domaine");
        yield return Statement(isJoined && !options.TimeFromDomain, "Heure indépendante du domaine");
        yield return Statement(isJoined && options.KeepPassword, "Mot de passe de l'ordinateur jamais changé");
        yield return Statement(!options.InstallPackages, "Paquets du domaine non ajoutés");
        yield return Statement(isJoined && !string.IsNullOrWhiteSpace(options.JoinArguments), "Arguments ajoutés à la jonction");
        yield return Statement(options.ExtraLines.Count > 0, $"Lignes ajoutées à la configuration : {Number(options.ExtraLines.Count)}");
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeJoin(LinuxDomainOptions options)
    {
        var isFreeIpa = options.Directory == LinuxDirectory.FreeIpa;
        yield return Statement(true, $"Jonction au domaine {(isFreeIpa ? "FreeIPA " : null)}{options.Domain} {(options.Method == LinuxDomainMethod.Keytab && !isFreeIpa ? "hors ligne" : options.When switch
        {
            LinuxDomainTime.Install => "à la fin de l'installation",
            LinuxDomainTime.Build => "à la construction",
            _ => "au premier démarrage",
        })}");
        yield return Value("Compte", options.Method == LinuxDomainMethod.Account ? options.Account : options.Method == LinuxDomainMethod.OneTimePassword ? "mot de passe à usage unique" : null);
        yield return Value("Fichier", options.Method == LinuxDomainMethod.Keytab ? options.KeytabFile : null);
        yield return Value("Unité d'organisation", isFreeIpa ? null : options.OrganizationalUnit);
        yield return Value(isFreeIpa ? "Serveur" : "Contrôleur", options.Server);
        if (!isFreeIpa)
        {
            yield break;
        }

        yield return Value("Domaine Kerberos", options.Realm);
        yield return Value("Certificat de l'autorité", options.CertificateAuthority);
        yield return Value("Dossiers montés", options.AutomountLocation);
        yield return Statement(!options.ForceJoin, "Poste déjà inscrit refusé");
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeLdap(LinuxDomainOptions options)
    {
        var ldap = options.Ldap;
        var isKerberos = ldap.SignIn == LinuxLdapSignIn.Kerberos;
        yield return Statement(true, $"Comptes de l'annuaire LDAP {LinuxLdapDirectory.Name(options)}");
        yield return List("Serveurs", ldap.Servers);
        yield return Value("Base de recherche", LinuxLdapDirectory.SearchBase(options));
        yield return Value("Schéma", ldap.Schema switch { LinuxLdapSchema.Rfc2307bis => "RFC 2307bis", LinuxLdapSchema.ActiveDirectory => "Active Directory", _ => null });
        yield return Value("Compte de lecture", options.Account);
        yield return Statement(LinuxLdapDirectory.IsClear(options), "Annuaire lu en clair");
        yield return Statement(!ldap.VerifyCertificate, "Certificat du serveur non vérifié");
        yield return Value("Certificat de l'autorité", options.CertificateAuthority);
        yield return Statement(isKerberos, "Mots de passe vérifiés par Kerberos");
        yield return Value("Domaine Kerberos", isKerberos ? options.Realm : null);
        yield return Value("Serveur Kerberos", isKerberos ? ldap.KerberosServer : null);
        yield return Value("Filtre des sessions", ldap.AccessFilter);
    }

    private static IEnumerable<PresetSummaryGroup?> DescribePrinters(IReadOnlyList<LinuxPrinterOptions> printers)
    {
        yield return List("Imprimantes ajoutées", printers.Select(p => $"{p.Name} — {WithoutUser(p.Address)}" + Details(p.IsDefault ? "par défaut" : null, p.Shared ? "partagée" : null)));
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeShares(IReadOnlyList<LinuxShareOptions> shares)
    {
        yield return List("Partages montés", shares.Where(s => s.Opening == LinuxShareOpening.Folder).Select(s =>
            WithoutUser(s.Source) + (string.IsNullOrWhiteSpace(s.Folder) ? string.Empty : " -> " + s.Folder) + Details(s.ReadOnly ? "lecture seule" : null, s.OnDemand ? null : "au démarrage")));
        yield return List("Partages en signet", shares.Where(s => s.Opening == LinuxShareOpening.Bookmark).Select(s => WithoutUser(s.Source)!));
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeSoftware(LinuxSoftwareOptions options)
    {
        yield return List("Logiciels", options.Items.Where(i => i.Enabled).Select(i =>
            $"{i.Name} — {WithoutUser(i.Source)}" + Details(
                i.Snapin == SoftwareSnapin.Only ? "snapin FOG seulement" : Moment(i.Moment),
                i.Embed ? null : "téléchargé par le poste",
                i.Conditions is { IsEmpty: false } ? "sous conditions" : null)));

        static string? Moment(LinuxMoment moment) => moment switch
        {
            LinuxMoment.Install => "à la fin de l'installation",
            LinuxMoment.FirstBoot => "au premier démarrage",
            _ => null,
        };
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeScripts(LinuxScriptOptions options)
    {
        yield return List("Scripts", options.Items.Where(i => i.Enabled).Select(i =>
            $"{i.Name} — {(string.IsNullOrWhiteSpace(i.Content) ? i.Path : "contenu du preset")}" + Details(
                i.Moment switch
                {
                    LinuxScriptMoment.ImageStart => "image, avant les modifications",
                    LinuxScriptMoment.Image => "image, après les modifications",
                    LinuxScriptMoment.Build => "système qui construit",
                    LinuxScriptMoment.Install => "fin de l'installation",
                    LinuxScriptMoment.FirstBoot => "premier démarrage",
                    _ => "première session de chaque utilisateur",
                },
                i.Conditions is { IsEmpty: false } ? "sous conditions" : null)));
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeFirstBoot(LinuxFirstBootOptions options)
    {
        yield return Statement(!options.HoldLogin, "Écran de connexion sans attendre la fin des étapes");
        yield return Statement(options.RestartWhenDone, "Redémarrage à la fin");
        var usual = new LinuxFirstBootOptions();
        yield return options.NetworkTimeoutSeconds == usual.NetworkTimeoutSeconds ? null : Value("Attente du réseau", Number(options.NetworkTimeoutSeconds) + " s");
        yield return options.MaximumRestarts == usual.MaximumRestarts ? null : Value("Redémarrages au plus", Number(options.MaximumRestarts));
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeInstall(LinuxInstallOptions options)
    {
        if (!options.Enabled)
        {
            yield break;
        }

        yield return Statement(true, options.Unattended ? "Installation sans question" : "Installation préparée, confirmation demandée");
        yield return Statement(!options.KeepManual, "Installation manuelle retirée du menu");
        yield return Value("Fichier de réponses", options.AnswerFile);
        yield return Value("Variante", options.Variant);
        if (options.Layout == LinuxDiskLayout.Ask)
        {
            yield return Statement(true, "Disque choisi pendant l'installation");
        }
        else
        {
            var disks = string.Join(", ", options.MoreDisks.Prepend(options.Disk));
            yield return Statement(true, (options.KeepExisting ? $"Place libre du disque {disks}" : $"Disque {disks} effacé")
                + Details(options.Layout == LinuxDiskLayout.Lvm ? ("LVM " + options.VolumeGroup).TrimEnd() : null, options.Raid == LinuxRaid.None ? null : options.Raid.ToString().ToUpperInvariant(), options.FileSystem));
        }

        yield return List("Partitions", options.Layout != LinuxDiskLayout.Custom ? [] : options.Partitions.Select(p =>
            $"{p.Mount} : {(p.Megabytes is { } size ? Number(size) + " Mo" : "le reste")}" + Details(p.FileSystem, p.Keep ? "contenu gardé" : null)));
        yield return options.SwapMegabytes is { } swap ? Value("Espace d'échange", swap == 0 ? "aucun" : Number(swap) + " Mo") : null;
        yield return Statement(options.DiskPassphrase is not null, options.Tpm ? "Disque chiffré, ouvert par le TPM" : "Disque chiffré");
        yield return Statement(options is { DiskPassphrase: not null, RecoveryPassphrase: not null }, "Phrase de passe de secours");
        yield return Statement(options is { DiskPassphrase: not null, EraseDisk: true }, "Disque rempli de données aléatoires avant le chiffrement");
        yield return List("Partitions de démarrage", new[]
        {
            options.Firmware == LinuxFirmware.Automatic ? null : options.Firmware.ToString().ToUpperInvariant(),
            options.EfiMegabytes is { } efi ? $"EFI de {Number(efi)} Mo" : null,
            options.BootMegabytes is { } boot ? boot == 0 ? "sans /boot" : $"/boot de {Number(boot)} Mo" : null,
        }.OfType<string>());
        yield return Value("Chargeur de démarrage", options.Bootloader == "none" ? "aucun" : options.Bootloader);
        yield return Statement(options.RemovableBootloader, "Chargeur copié au chemin de secours de l'UEFI");
        yield return Value("Miroir de l'installeur", WithoutUser(options.Mirror));
        yield return Value("Proxy de l'installeur", WithoutUser(options.Proxy));
        yield return options.Updates is { } updates ? Statement(true, updates ? "Mises à jour pendant l'installation" : "Aucune mise à jour pendant l'installation") : null;
        yield return Statement(options.ThirdParty, "Pilotes propriétaires et codecs");
        yield return options.Offline is { } offline ? Statement(true, offline ? "Installation sans réseau" : "Paquets pris sur un miroir") : null;
        yield return Statement(options.Oem, "Compte créé par l'utilisateur au premier démarrage");
        yield return List("Écrans gardés", options.Questions);
        yield return Statement(options.CommandsBefore.Count > 0, $"Commandes avant le partitionnement : {Number(options.CommandsBefore.Count)}");
        yield return Statement(options.CommandsAfter.Count > 0, $"Commandes à la fin : {Number(options.CommandsAfter.Count)}");
        yield return List("Paquets retirés du support", options.RemoveFromMedia);
        yield return Value("Fin de l'installation", options.End switch { LinuxInstallEnd.ShutDown => "arrêt", LinuxInstallEnd.Wait => "attente", _ => null });
        yield return Statement(!string.IsNullOrWhiteSpace(options.Extra), "Lignes ajoutées au fichier de réponses");
        yield return List("Autres installations du menu", options.Profiles.Select(p => p.Name));
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeMedia(LinuxMediaOptions options)
    {
        yield return List("Éléments ajoutés", options.Copy.Select(c => $"{c.Source} -> {c.Path}"));
        yield return List("Éléments retirés", options.Remove.Where(IsRemoval));
        yield return List("Éléments gardés", options.Remove.Where(l => !IsRemoval(l)).Select(l => l[1..]));
        yield return List("Paquets ajoutés au dépôt", options.Packages);
        yield return Statement(!options.EmbedPackages, "Paquets téléchargés par le poste pendant l'installation");
        yield return Statement(options.InstalledKernel, "Démarrage avec le noyau ajouté");
        yield return List("Fichiers ajoutés à l'initramfs", options.InitrdFiles.Select(c => $"{c.Source} -> {c.Path}"));
        yield return Statement(options.StartCommands.Count > 0, $"Commandes au démarrage : {Number(options.StartCommands.Count)}");
        yield return Value("Présentation de l'installeur", options.Whitelabel);
        yield return List("Paramètres du noyau", options.KernelParameters);
        yield return List("Paramètres du noyau retirés", options.RemoveKernelParameters);
        yield return Value("Attente du menu", options.MenuTimeout switch { null => null, < 0 => "sans fin", 0 => "aucune", var seconds => Number(seconds.Value) + " s" });
        yield return Value("Entrée par défaut", options.MenuDefault);
        yield return List("Entrées retirées du menu", options.RemoveEntries);
    }

    private static IEnumerable<PresetSummaryGroup?> DescribeOutput(LinuxOutputOptions options)
    {
        var (iso, disk, archive, content, wsl) = (options.Iso, options.Disk, options.Archive, options.Content, options.Archive.Wsl);
        yield return iso.Enabled ? Statement(true, "ISO" + Named(iso.Path) + Details(iso.Label is null ? null : "étiquette " + iso.Label, iso.Check ? null : "sans contrôle")) : null;
        yield return disk.Enabled
            ? Statement(true, "Disque" + Named(disk.Path) + Details(
                [.. disk.Formats.Select(f => f == LinuxDiskFormat.VhdFixed ? "vhd fixe" : f.ToString().ToLowerInvariant()),
                disk.Boot switch { LinuxDiskBoot.Uefi => "UEFI", LinuxDiskBoot.Bios => "BIOS", _ => "UEFI et BIOS" },
                disk.Partitions == LinuxDiskPartitions.Install ? "partitions de l'installation" : disk.FileSystem,
                disk.SwapMegabytes > 0 ? $"échange {Number(disk.SwapMegabytes)} Mo" : null,
                disk.Gigabytes is { } size ? Number(size) + " Go" : null,
                disk.Rebuild ? "disque refait" : null,
                disk.Grow ? null : "taille fixe"]))
            : null;
        yield return archive.Enabled
            ? Statement(true, "Archive" + Named(archive.Path) + Details([.. archive.Formats.Select(f => f switch
            {
                LinuxArchiveFormat.TarGz => "tar.gz",
                LinuxArchiveFormat.TarXz => "tar.xz",
                LinuxArchiveFormat.TarZst => "tar.zst",
                LinuxArchiveFormat.Wsl => "distribution WSL",
                LinuxArchiveFormat.Folder => "dossier",
                _ => f.ToString().ToLowerInvariant(),
            })]))
            : null;
        yield return archive.Enabled && archive.Formats.Contains(LinuxArchiveFormat.Wsl)
            && Details(wsl.Name, wsl.User is { } user ? "compte " + user : null, wsl.AskAccount ? null : "sans création de compte",
                wsl.Systemd switch { null => null, true => "avec systemd", _ => "sans systemd" }, wsl.Icon) is { Length: > 0 } details
            ? Statement(true, "Distribution WSL" + details)
            : null;
        yield return content.Enabled
            ? Statement(true, "Contenu de l'ISO" + Named(content.Path) + Details(
                content.Format switch { LinuxContentFormat.Folder => "dossier", LinuxContentFormat.TarGz => "tar.gz", LinuxContentFormat.TarZst => "tar.zst", _ => "zip" },
                content.NetworkOnly ? "démarrage par le réseau seulement" : null,
                content.SplitMegabytes > 0 ? $"fichiers de {Number(content.SplitMegabytes)} Mo au plus" : null))
            : null;
        yield return List("Systèmes en disque et en archive", options.Variants);
        yield return Value("Compression", options.Compression == LinuxCompression.Same ? null : options.Compression.ToString().ToLowerInvariant());
        yield return Statement(options.Compact, "Couches partagées allégées");
        yield return Statement(!options.Generalize, "Identifiant, clés SSH et journaux gardés dans les disques et les archives");

        static string Named(string? path) => string.IsNullOrWhiteSpace(path) ? string.Empty : $" : {path}";
    }

    /// <summary>« ! » devant une ligne garde ce qu'elle désigne.</summary>
    private static bool IsRemoval(string line) => !line.StartsWith('!');

    /// <summary>« identifiant — nom ».</summary>
    private static string Named(string id, string? name) => name is null ? id : $"{id} — {name}";

    /// <summary>Précisions entre parenthèses.</summary>
    private static string Details(params string?[] parts) =>
        string.Join(", ", parts.Where(p => !string.IsNullOrWhiteSpace(p))) is { Length: > 0 } text ? $" ({text})" : string.Empty;

    /// <summary>Valeur montrée, sauf si le nom de sa clé annonce un secret, comme dans une comparaison.</summary>
    private static string Visible(string key, string value) => Ntlike.Core.Execution.SecretMasker.IsSensitiveValue(key, value) ? Ntlike.Core.Execution.SecretMasker.Mask : Shorten(value);

    /// <summary>Adresse sans le compte ni le mot de passe qu'elle peut contenir.</summary>
    private static string? WithoutUser(string? address)
    {
        if (address?.IndexOf("://", StringComparison.Ordinal) is not (> 0 and var start))
        {
            return address;
        }

        var host = address.AsSpan(start + 3);
        var end = host.IndexOfAny('/', '?', '#');
        var at = (end < 0 ? host : host[..end]).LastIndexOf('@');
        return at < 0 ? address : string.Create(CultureInfo.InvariantCulture, $"{address.AsSpan(0, start + 3)}{host[(at + 1)..]}");
    }
}

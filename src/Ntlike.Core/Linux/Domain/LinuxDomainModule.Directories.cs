using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Files;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Network;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Linux.Domain;

/// <content>FreeIPA et LDAP.</content>
public sealed partial class LinuxDomainModule
{
    /// <summary>Nom du certificat de l'autorité parmi les fichiers des étapes.</summary>
    private const string AuthorityInput = "annuaire";

    private static IEnumerable<LinuxStep> PlanFreeIpa(LinuxPlanContext context, LinuxDomainOptions domain)
    {
        var name = domain.Domain.Trim().TrimEnd('.').ToLowerInvariant();
        List<string> settings = [.. FreeIpaSettings(context, name)];
        if (domain.InstallPackages)
        {
            yield return Packages(settings, "ntl_ipa_packages");
        }

        yield return new LinuxStep
        {
            Name = "domain",
            Title = "Domaine",
            Stage = LinuxStage.Domain,
            Body = "ntl_domain \"$@\"\nntl_ipa_configure",
            Arguments = settings,
            Inputs = Authority(context, domain),
            Lines = DirectoryLines(domain, $"{name} (FreeIPA)"),
        };

        var secrets = domain.Method == LinuxDomainMethod.Keytab
            ? HostKeys(context, domain, name)
            : new Dictionary<string, string> { ["PASSWORD"] = Password(context, domain) };
        if (secrets is null)
        {
            yield break;
        }

        var moment = Moment(context, domain);
        yield return Start(settings, name, "join", moment, secrets);
        if (moment != LinuxMoment.FirstBoot)
        {
            // Inscrit à l'installation, le poste a des clés que l'image ne connaît pas : rien à remplacer.
            var isInImage = moment == LinuxMoment.Image && context.Image.HasRoot;
            yield return Start(settings, name, isInImage && !domain.KeepPassword ? "renew" : "check", LinuxMoment.FirstBoot, []);
        }
    }

    private static IEnumerable<LinuxStep> PlanLdap(LinuxPlanContext context, LinuxDomainOptions domain)
    {
        var root = LinuxLdapDirectory.SearchBase(domain);
        if (root.Length == 0)
        {
            yield break;
        }

        List<string> settings = [.. LdapSettings(context, root)];
        if (domain.InstallPackages)
        {
            yield return Packages(settings, "ntl_ldap_packages");
        }

        var secrets = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(domain.Account) && domain.Password is { IsEmpty: false })
        {
            var password = secrets["PASSWORD"] = Password(context, domain);
            if (password.Length > 0 && (char.IsWhiteSpace(password[0]) || char.IsWhiteSpace(password[^1])))
            {
                context.Common.Warn("NTL-LDOM-009", "Mot de passe de lecture bordé d'une espace : SSSD la retire de son fichier.", Root + ".password");
            }
        }

        var name = LinuxLdapDirectory.Name(domain);
        yield return new LinuxStep
        {
            Name = "domain",
            Title = "Annuaire LDAP",
            Stage = LinuxStage.Domain,
            Body = "ntl_domain \"$@\"\nntl_ldap_configure",
            Arguments = settings,
            Inputs = Authority(context, domain),
            Secrets = secrets,
            Lines = DirectoryLines(domain, $"{name} (LDAP)"),
        };

        // Les serveurs DNS dépendent des cartes du poste, que l'installeur a pu régler après la construction.
        if (domain.DnsServers.Any(s => !string.IsNullOrWhiteSpace(s)) || LinuxNetworkModule.IsLocalDomain(context.Options))
        {
            yield return new LinuxStep
            {
                Name = "domain-check",
                Title = "Annuaire LDAP",
                Phase = PlanPhase.PostSetup,
                Moment = LinuxMoment.FirstBoot,
                Stage = LinuxStage.Domain,
                Lines = [name],
                Body = "ntl_domain \"$@\"\nntl_ldap_start",
                Arguments = settings,
                ContinueOnError = true,
            };
        }
    }

    private static List<LinuxInput> Authority(LinuxPlanContext context, LinuxDomainOptions domain) =>
        domain.CertificateAuthority?.Trim() is { Length: > 0 } file ? [new LinuxInput(AuthorityInput, context.HostPath(file))] : [];

    private static IEnumerable<string> FreeIpaSettings(LinuxPlanContext context, string domain)
    {
        var options = context.Options.Domain;
        yield return "directory=freeIpa";
        yield return "domain=" + domain;
        yield return "method=" + options.Method switch { LinuxDomainMethod.OneTimePassword => "oneTimePassword", LinuxDomainMethod.Keytab => "keytab", _ => "account" };
        foreach (var setting in Texts(
            ("server", options.Server), ("realm", options.Realm?.Trim().ToUpperInvariant()), ("account", options.Method == LinuxDomainMethod.Account ? Login(options.Account, domain, null) : null),
            ("host", context.Options.Identity.HostName), ("home", options.HomeFolder), ("shell", options.Shell), ("automount", options.AutomountLocation), ("authority", AuthorityName(options)))
            .Concat(Flags(
                ("short", options.ShortNames), ("homes", options.CreateHomes), ("offline", options.OfflineLogin), ("dynamicDns", options.DynamicDns), ("keep", options.KeepPassword),
                ("passwordless", options.PasswordlessSudo), ("sudo", options.SudoRules), ("ssh", options.SshKeys), ("force", options.ForceJoin),
                ("time", options.TimeFromDomain && context.Options.Identity.TimeServers.Count == 0), ("local", LinuxNetworkModule.IsLocalDomain(context.Options))))
            .Concat(CommonSettings(context, domain, null)))
        {
            yield return setting;
        }
    }

    private static IEnumerable<string> LdapSettings(LinuxPlanContext context, string searchBase)
    {
        var options = context.Options.Domain;
        var ldap = options.Ldap;
        var domain = LinuxLdapDirectory.Domain(options);
        var servers = LinuxLdapDirectory.Servers(options);
        var isKerberos = ldap.SignIn == LinuxLdapSignIn.Kerberos;
        yield return "directory=ldap";
        yield return "name=" + (domain ?? "ldap");
        if (domain is not null)
        {
            yield return "domain=" + domain;
        }

        yield return "uri=" + (servers.Count == 0 ? "_srv_" : string.Join(", ", servers));
        yield return "base=" + searchBase;
        yield return "schema=" + ldap.Schema switch { LinuxLdapSchema.Rfc2307bis => "rfc2307bis", LinuxLdapSchema.ActiveDirectory => "ad", _ => "rfc2307" };
        yield return "signIn=" + (isKerberos ? "krb5" : "ldap");
        foreach (var setting in Texts(
            ("bind", options.Account), ("filter", ldap.AccessFilter), ("server", isKerberos ? ldap.KerberosServer : null), ("realm", isKerberos ? options.Realm?.Trim().ToUpperInvariant() : null),
            ("home", options.HomeFolder), ("shell", options.Shell), ("authority", AuthorityName(options)))
            .Concat(Flags(
                ("startTls", ldap.StartTls && (servers.Count == 0 || servers.Any(s => !s.IsTls))), ("trust", ldap.VerifyCertificate), ("short", options.ShortNames),
                ("homes", options.CreateHomes), ("offline", options.OfflineLogin), ("directoryIds", options.DirectoryIds), ("passwordless", options.PasswordlessSudo),
                ("sudo", options.SudoRules), ("ssh", options.SshKeys), ("local", LinuxNetworkModule.IsLocalDomain(context.Options))))
            .Concat(CommonSettings(context, domain ?? string.Empty, null).Where(s => !s.StartsWith("retries=", StringComparison.Ordinal) && !s.StartsWith("delay=", StringComparison.Ordinal) && !s.StartsWith("join=", StringComparison.Ordinal))))
        {
            yield return setting;
        }
    }

    private static string? AuthorityName(LinuxDomainOptions options) => string.IsNullOrWhiteSpace(options.CertificateAuthority) ? null : AuthorityInput;

    private static IEnumerable<string> Texts(params (string Name, string? Value)[] settings) =>
        settings.Where(s => !string.IsNullOrWhiteSpace(s.Value)).Select(s => $"{s.Name}={s.Value!.Trim()}");

    private static IEnumerable<string> Flags(params (string Name, bool Value)[] settings) => settings.Where(s => s.Value).Select(s => s.Name + "=1");

    /// <summary>Clés d'un ordinateur déjà inscrit dans FreeIPA (<c>host/pc01.exemple.lan</c>).</summary>
    private static Dictionary<string, string>? HostKeys(LinuxPlanContext context, LinuxDomainOptions options, string domain)
    {
        const string Path = Root + ".keytabFile";
        if (options.KeytabFile?.Trim() is not { Length: > 0 } file || context.HostPath(file) is not { } path || ReadKeys(context, path) is not { } bytes)
        {
            return null;
        }

        if (!KerberosKeytab.IsKeytab(bytes) || KerberosKeytab.Read(bytes) is not { Count: > 0 } keys)
        {
            context.Common.AddIssue(IssueSeverity.Error, "NTL-LDOM-004", $"Fichier de clés vide ou illisible : {ShortText.Path(path, 70)}", Path);
            return null;
        }

        var realm = options.Realm?.Trim() is { Length: > 0 } given ? given : domain;
        if (!string.Equals(keys[0].Realm, realm, StringComparison.OrdinalIgnoreCase))
        {
            context.Common.Warn("NTL-LDOM-005", $"Fichier de clés d'un autre domaine : {keys[0].Realm}", Path);
        }

        var hosts = keys.Select(k => k.Principal).Where(p => p.StartsWith("host/", StringComparison.OrdinalIgnoreCase)).Select(p => p[5..]).ToList();
        if (hosts.Count == 0)
        {
            context.Common.Warn("NTL-LDOM-008", "Fichier sans clé d'ordinateur : host/… attendu.", Path);
        }
        else if (Label(context.Options.Identity.HostName) is { } computer && !hosts.Exists(h => string.Equals(h.Split('.')[0], computer, StringComparison.OrdinalIgnoreCase)))
        {
            context.Common.Warn("NTL-LDOM-006", $"Clés de l'ordinateur {hosts[0]}, mais nom choisi : {computer}", "linux.identity.hostName");
        }

        return new Dictionary<string, string> { ["KEYTAB"] = context.SecretFile(bytes, path) };
    }

    private static List<string> DirectoryLines(LinuxDomainOptions options, string first)
    {
        var lines = new List<string> { first };
        if (options.Directory == LinuxDirectory.Ldap)
        {
            Add("Serveurs : ", options.Ldap.Servers.Where(s => !string.IsNullOrWhiteSpace(s)));
            Add("Base : ", [LinuxLdapDirectory.SearchBase(options)]);
        }

        Add("Sessions : ", options.Allow.Count > 0 || options.Directory != LinuxDirectory.Ldap || options.Ldap.AccessFilter is not { Length: > 0 } filter ? options.Allow : [filter.Trim()]);
        Add("Administrateurs : ", options.Administrators);
        return lines;

        void Add(string label, IEnumerable<string> values)
        {
            if (string.Join(", ", values) is { Length: > 0 } text)
            {
                lines.Add(label + text);
            }
        }
    }

    /// <summary>Ce que FreeIPA et LDAP ont en propre.</summary>
    private static void CheckDirectory(LinuxCheckContext context, LinuxDomainOptions domain)
    {
        if (domain.Client == LinuxDomainClient.Winbind)
        {
            context.Warn("NTL-LDOM-134", Root + ".client", "Winbind ne connaît qu'Active Directory : SSSD le remplace.");
        }

        if (domain.CertificateAuthority?.Trim() is { Length: > 0 } authority && WinPath.GetExtension(authority).ToLowerInvariant() is ".p12" or ".pfx" or ".key")
        {
            context.Error("NTL-LDOM-131", Root + ".certificateAuthority", "Fichier avec une clé privée : seul le certificat est attendu.", "Formats lus : PEM, DER, PKCS #7 (.crt, .cer, .pem, .der, .p7b).");
        }

        var hasRealm = domain.Directory == LinuxDirectory.FreeIpa || domain.Ldap.SignIn == LinuxLdapSignIn.Kerberos;
        if (hasRealm && domain.Realm?.Trim() is { Length: > 0 } realm && UnattendValidation.CheckDomainName(realm) is { } problem)
        {
            context.Error("NTL-LDOM-135", Root + ".realm", $"Domaine Kerberos invalide : {ShortText.Cut(realm, 60)}", problem);
        }

        if (domain.Directory == LinuxDirectory.Ldap)
        {
            CheckLdap(context, domain);
        }
        else if (context.Image?.Family is LinuxFamily.Arch or LinuxFamily.Suse)
        {
            context.Warn("NTL-LDOM-125", Root + ".directory", "Client FreeIPA absent des dépôts officiels de ce système.", "Ajoutez le dépôt ou le paquet qui a ipa-client-install, ou choisissez l'annuaire LDAP avec le domaine Kerberos de FreeIPA.");
        }
    }

    private static void CheckLdap(LinuxCheckContext context, LinuxDomainOptions domain)
    {
        const string Path = Root + ".ldap";
        var ldap = domain.Ldap;
        if (ldap.SearchBase?.Trim() is { Length: > 0 } root && UnattendValidation.SplitDistinguishedName(root) is null)
        {
            context.Error("NTL-LDOM-126", Path + ".searchBase", "Base de recherche invalide.", "Composants « type=valeur » séparés par des virgules attendus : dc=exemple,dc=local.");
        }

        for (var i = 0; i < ldap.Servers.Count; i++)
        {
            if (LinuxLdapServer.Parse(ldap.Servers[i]) is null)
            {
                context.Error("NTL-LDOM-127", PresetPath.Index(Path + ".servers", i), $"Serveur LDAP invalide : « {ShortText.Cut(ldap.Servers[i], 60)} »", "Formes acceptées : serveur, ldap://serveur, ldaps://serveur:port.");
            }
        }

        if (ldap.SignIn == LinuxLdapSignIn.Kerberos && ldap.KerberosServer?.Trim() is { Length: > 0 } server
            && LinuxLdapServer.Parse(server.Contains("//", StringComparison.Ordinal) ? null : server) is null)
        {
            context.Error("NTL-LDOM-127", Path + ".kerberosServer", $"Serveur Kerberos invalide : « {ShortText.Cut(server, 60)} »", "Formes acceptées : serveur, serveur:port.");
        }

        if (LinuxLdapDirectory.IsClear(domain))
        {
            CheckClear(context, domain, Path);
        }
        else if (!ldap.VerifyCertificate)
        {
            context.Warn("NTL-LDOM-129", Path + ".verifyCertificate", "Certificat du serveur non vérifié : un autre serveur peut recevoir les mots de passe.");
        }

        var account = domain.Account?.Trim() ?? string.Empty;
        var hasPassword = domain.Password is { IsEmpty: false };
        if (account.Length > 0 && !hasPassword)
        {
            context.Warn("NTL-LDOM-130", Root + ".password", "Compte de lecture sans mot de passe : l'annuaire est lu comme un anonyme.");
        }
        else if (account.Length == 0 && hasPassword)
        {
            context.Warn("NTL-LDOM-130", Root + ".account", "Mot de passe sans compte de lecture : l'annuaire est lu comme un anonyme.");
        }
        else if (account.Length > 0 && UnattendValidation.SplitDistinguishedName(account) is null && (ldap.Schema != LinuxLdapSchema.ActiveDirectory || account.IndexOfAny(['@', '\\']) < 0))
        {
            context.Warn("NTL-LDOM-132", Root + ".account", "Compte de lecture : nom complet attendu, comme cn=lecture,dc=exemple,dc=local.");
        }

        if (ldap.AccessFilter?.Trim() is not { Length: > 0 } filter)
        {
            return;
        }

        if (domain.Allow.Count > 0)
        {
            context.Warn("NTL-LDOM-133", Path + ".accessFilter", "Filtre sans effet : la liste des comptes autorisés décide.");
        }
        else if (filter.Count(c => c == '(') != filter.Count(c => c == ')'))
        {
            context.Warn("NTL-LDOM-133", Path + ".accessFilter", "Filtre LDAP : une parenthèse manque.");
        }
    }

    private static void CheckClear(LinuxCheckContext context, LinuxDomainOptions domain, string path) => context.Warn(
        "NTL-LDOM-128",
        path + ".startTls",
        string.IsNullOrWhiteSpace(domain.Account) || domain.Password is null or { IsEmpty: true } ? "Comptes et groupes lus en clair dans l'annuaire." : "Mot de passe du compte de lecture envoyé en clair à l'annuaire.",
        domain.Ldap.SignIn == LinuxLdapSignIn.Kerberos ? null : "SSSD chiffre toujours l'ouverture de session par StartTLS : elle échoue si le serveur ne l'accepte pas ou si son certificat est inconnu.");
}

using System.Globalization;
using Ntlike.Core.Domain;
using Ntlike.Core.Files;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Identity;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Network;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Scripts;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Linux.Domain;

/// <summary>Jonction à un domaine Active Directory ou FreeIPA, ou comptes d'un annuaire LDAP (<c>linux.domain</c>).</summary>
/// <remarks>
/// La construction ajoute les paquets et écrit tous les fichiers (Kerberos, SSSD ou Samba, PAM, sudo) ; il ne reste que la jonction, au
/// moment choisi. Au premier démarrage, le poste vérifie son compte et remplace le mot de passe que l'image portait. FreeIPA écrit lui-même
/// Kerberos et SSSD à l'inscription ; LDAP n'a pas de jonction.
/// </remarks>
public sealed partial class LinuxDomainModule : LinuxModule
{
    private const string Root = "linux.domain";
    private const string Joined = "Jonction au domaine";

    /// <summary>Longueur maximale du nom d'un ordinateur dans l'annuaire.</summary>
    public const int MaxComputerName = 15;

    public override string Section => "domain";

    public override IEnumerable<string> Describe(LinuxOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Domain is { Enabled: true, Directory: LinuxDirectory.Ldap } ldap)
        {
            yield return "annuaire " + LinuxLdapDirectory.Name(ldap);
        }
        else if (options.Domain is { Enabled: true, Domain: { Length: > 0 } domain })
        {
            yield return "domaine " + domain.Trim();
        }
    }

    public override string? DescribeSecret(LinuxOptions options, string path)
    {
        ArgumentNullException.ThrowIfNull(options);
        return string.Equals(path, Root + ".password", StringComparison.OrdinalIgnoreCase) ? Purpose(options.Domain) : null;
    }

    public override void Check(LinuxCheckContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var domain = context.Options.Domain;
        if (!domain.Enabled)
        {
            return;
        }

        CheckDomain(context, domain);
        if (domain.Directory != LinuxDirectory.ActiveDirectory)
        {
            CheckDirectory(context, domain);
        }

        if (domain.Directory != LinuxDirectory.Ldap)
        {
            CheckMethod(context, domain);
            CheckComputer(context, domain);
        }

        CheckMembers(context, domain, domain.Allow, Root + ".allow");
        CheckMembers(context, domain, domain.Administrators, Root + ".administrators");
        if (domain.Directory != LinuxDirectory.ActiveDirectory)
        {
            // Les stratégies de groupe n'existent que dans Active Directory.
        }
        else if (domain.GroupPolicyAccess && domain.Allow.Count > 0 && domain.Client == LinuxDomainClient.Sssd)
        {
            context.Warn("NTL-LDOM-115", Root + ".groupPolicyAccess", "Stratégies de groupe sans effet : la liste des comptes autorisés décide.");
        }
        else if (domain.GroupPolicyAccess && domain.Client == LinuxDomainClient.Winbind)
        {
            context.Warn("NTL-LDOM-115", Root + ".groupPolicyAccess", "Stratégies de groupe sans effet avec winbind.");
        }

        foreach (var (value, name) in new[] { (domain.HomeFolder, "homeFolder"), (domain.Shell, "shell") })
        {
            if (value?.Trim() is { Length: > 0 } text && LinuxPath.Problem(text) is { } problem)
            {
                context.Error("NTL-LDOM-116", $"{Root}.{name}", $"Chemin « {text} » impossible : {problem}.");
            }
        }

        for (var i = 0; i < domain.ExtraLines.Count; i++)
        {
            var line = domain.ExtraLines[i].Trim();
            if (line.Length > 0 && line[0] is not ('#' or ';' or '[') && !line.Contains('=', StringComparison.Ordinal))
            {
                context.Warn("NTL-LDOM-117", PresetPath.Index(Root + ".extraLines", i), $"Ligne sans « = », ignorée : {ShortText.Cut(line, 60)}");
            }
        }

        if (domain.Directory == LinuxDirectory.Ldap)
        {
            return;
        }

        if (LinuxArguments.Split(domain.JoinArguments) is null)
        {
            context.Error("NTL-LDOM-118", Root + ".joinArguments", "Arguments de jonction : apostrophe ou guillemet non fermé.");
        }

        if (domain.RetryCount is < 1 or > 100)
        {
            context.Warn("NTL-LDOM-119", Root + ".retryCount", "Tentatives ramenées entre 1 et 100.");
        }

        if (domain.RetryDelaySeconds is < 0 or > 3600)
        {
            context.Warn("NTL-LDOM-119", Root + ".retryDelaySeconds", "Délai ramené entre 0 et 3600 secondes.");
        }
    }

    public override IEnumerable<LinuxStep> Plan(LinuxPlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var domain = context.Options.Domain;
        if (!domain.Enabled || context.Target.Kind != LinuxTargetKind.Installed)
        {
            return [];
        }

        return domain.Directory switch
        {
            LinuxDirectory.Ldap => PlanLdap(context, domain),
            _ when string.IsNullOrWhiteSpace(domain.Domain) => [],
            LinuxDirectory.FreeIpa => PlanFreeIpa(context, domain),
            _ => PlanActiveDirectory(context, domain),
        };
    }

    private static IEnumerable<LinuxStep> PlanActiveDirectory(LinuxPlanContext context, LinuxDomainOptions domain)
    {
        var name = domain.Domain.Trim().TrimEnd('.').ToLowerInvariant();
        string? netbios = null;
        var keys = domain.Method == LinuxDomainMethod.Keytab ? Keytab(context, domain, name, out netbios) : null;
        List<string> settings = [.. Settings(context, name, domain.NetbiosDomain?.Trim() is { Length: > 0 } given ? given : netbios)];
        if (domain.InstallPackages)
        {
            yield return Packages(settings, "ntl_domain_packages");
        }

        yield return new LinuxStep
        {
            Name = "domain",
            Title = "Domaine",
            Stage = LinuxStage.Domain,
            Body = "ntl_domain \"$@\"\nntl_domain_configure",
            Arguments = settings,
            Lines = Lines(domain, name),
        };

        var moment = Moment(context, domain);
        if (domain.Method == LinuxDomainMethod.Keytab)
        {
            if (keys is not null)
            {
                yield return new LinuxStep
                {
                    Name = "domain-keys",
                    Title = "Clés de l'ordinateur",
                    Stage = LinuxStage.Domain,
                    Lines = [WinPath.GetFileName(context.HostPath(domain.KeytabFile!.Trim()))],
                    Body = "ntl_domain \"$@\"\nntl_domain_keytab",
                    Arguments = settings,
                    Secrets = keys,
                };
            }
        }
        else
        {
            yield return Start(settings, name, "join", moment, new Dictionary<string, string> { ["PASSWORD"] = Password(context, domain) });
        }

        if (domain.Method == LinuxDomainMethod.Keytab || moment != LinuxMoment.FirstBoot)
        {
            // Joint à l'installation, le poste a des clés que l'image ne connaît pas : rien à remplacer.
            var isInImage = domain.Method == LinuxDomainMethod.Keytab || (moment == LinuxMoment.Image && context.Image.HasRoot);
            yield return Start(settings, name, isInImage && !domain.KeepPassword ? "renew" : "check", LinuxMoment.FirstBoot, []);
        }
    }

    /// <summary>Sans système racine, tout se fait à la fin de l'installation ; sans installeur, rien ne s'y fait.</summary>
    private static LinuxMoment Moment(LinuxPlanContext context, LinuxDomainOptions domain) => domain.When switch
    {
        LinuxDomainTime.Build => LinuxMoment.Image,
        LinuxDomainTime.Install when !context.Image.HasRoot => LinuxMoment.Image,
        LinuxDomainTime.Install when context.Image.Installer != LinuxInstaller.None => LinuxMoment.Install,
        _ => LinuxMoment.FirstBoot,
    };

    private static string Password(LinuxPlanContext context, LinuxDomainOptions domain)
    {
        var password = context.Secret(domain.Password, Purpose(domain), Root + ".password") ?? string.Empty;
        if (password.AsSpan().IndexOfAny('\r', '\n') < 0)
        {
            return password;
        }

        context.Common.AddIssue(IssueSeverity.Error, "NTL-LDOM-001", "Mot de passe de jonction sur plusieurs lignes.", Root + ".password");
        return string.Empty;
    }

    private static LinuxStep Packages(List<string> settings, string function) => new()
    {
        Name = "domain-packages",
        Title = "Paquets du domaine",
        Phase = PlanPhase.EnableFeatures,
        Stage = LinuxStage.Install,
        Body = "ntl_domain \"$@\"\n" + function,
        Arguments = settings,
        NeedsNetwork = true,
        IsLongRunning = true,
    };

    /// <summary>Longueur du nom court d'un modèle de nom ; null si elle n'est pas connue d'avance.</summary>
    internal static int? ShortNameLength(string? hostName)
    {
        var length = 0;
        var position = 0;
        var text = hostName?.Trim() ?? string.Empty;
        var tokens = LinuxHostName.Token().Matches(text);
        foreach (System.Text.RegularExpressions.Match token in tokens)
        {
            var before = text[position..token.Index];
            if (before.Contains('.', StringComparison.Ordinal))
            {
                return length + before.IndexOf('.', StringComparison.Ordinal);
            }

            if (!int.TryParse(token.Groups["count"].Value, CultureInfo.InvariantCulture, out var count))
            {
                return null;
            }

            length += before.Length + count;
            position = token.Index + token.Length;
        }

        var rest = text[position..];
        return length + (rest.IndexOf('.', StringComparison.Ordinal) is var dot and >= 0 ? dot : rest.Length);
    }

    private static string Purpose(LinuxDomainOptions domain) => domain switch
    {
        { Directory: LinuxDirectory.Ldap } => $"Compte de lecture « {domain.Account?.Trim()} »",
        { Method: LinuxDomainMethod.OneTimePassword } => "Mot de passe à usage unique de l'ordinateur",
        _ => $"Compte de jonction « {domain.Account?.Trim()} »",
    };

    private static LinuxStep Start(List<string> settings, string domain, string mode, LinuxMoment moment, Dictionary<string, string> secrets) => new()
    {
        Name = mode == "join" ? "domain-join" : "domain-check",
        Title = mode == "join" ? Joined : "Compte de l'ordinateur",
        Phase = moment == LinuxMoment.Image ? PlanPhase.Settings : PlanPhase.PostSetup,
        Moment = moment,
        Stage = LinuxStage.Domain,
        Lines = [domain],
        Body = $"ntl_domain \"$@\"\nntl_domain_start {mode}",
        Arguments = settings,
        Secrets = secrets,
        NeedsNetwork = true,
        IsLongRunning = true,
        ContinueOnError = mode != "join",
    };

    /// <summary>Secrets de l'étape qui pose les clés fournies : le fichier est lu à la planification, comme celui de djoin pour Windows.</summary>
    private static Dictionary<string, string>? Keytab(LinuxPlanContext context, LinuxDomainOptions options, string domain, out string? netbios)
    {
        netbios = null;
        const string Path = Root + ".keytabFile";
        if (options.KeytabFile?.Trim() is not { Length: > 0 } file)
        {
            return null;
        }

        var path = context.HostPath(file);
        var secrets = new Dictionary<string, string>();
        var computer = Label(context.Options.Identity.HostName) ?? string.Empty;
        if (ReadKeys(context, path) is not { } bytes)
        {
            return secrets;
        }

        if (KerberosKeytab.IsKeytab(bytes))
        {
            var keys = KerberosKeytab.Read(bytes);
            if (keys is not { Count: > 0 })
            {
                context.Common.AddIssue(IssueSeverity.Error, "NTL-LDOM-004", $"Fichier de clés vide ou tronqué : {ShortText.Path(path, 70)}", Path);
                return null;
            }

            var accounts = keys.Where(k => k.Principal.EndsWith('$')).ToList();
            CheckAccount(accounts.Count == 0 ? null : accounts[0].Principal.TrimEnd('$'), keys[0].Realm);
            secrets["KEYTAB"] = context.SecretFile(bytes, path);
            if (options.Client == LinuxDomainClient.Winbind)
            {
                context.Common.Warn("NTL-LDOM-007", "Winbind ne démarre pas avec un fichier .keytab : employez celui de djoin, ou SSSD.", Root + ".client");
            }
        }
        else if (OfflineJoinAccount.Read(OfflineDomainBlob.Read(bytes).Blob) is { } account)
        {
            CheckAccount(account.Computer, account.Domain);
            netbios = account.NetbiosDomain;
            secrets["KEYTAB"] = context.SecretFile(KerberosKeytab.ForComputer(account.Computer, account.Domain, account.Password), null);
            if (options.Client == LinuxDomainClient.Winbind)
            {
                secrets["JOINFILE"] = context.SecretFile(bytes, path);
            }
        }
        else
        {
            context.Common.AddIssue(IssueSeverity.Error, "NTL-LDOM-004", $"Ni fichier de clés, ni fichier de djoin : {ShortText.Path(path, 70)}", Path);
        }

        return secrets;

        void CheckAccount(string? name, string realm)
        {
            if (!string.Equals(realm, domain, StringComparison.OrdinalIgnoreCase))
            {
                context.Common.Warn("NTL-LDOM-005", $"Fichier de clés d'un autre domaine : {realm}", Path);
            }

            if (name is not null && computer.Length > 0 && !string.Equals(name, computer[..Math.Min(computer.Length, MaxComputerName)], StringComparison.OrdinalIgnoreCase))
            {
                context.Common.Warn("NTL-LDOM-006", $"Clés de l'ordinateur {name}, mais nom choisi : {computer}", "linux.identity.hostName");
            }
        }
    }

    /// <summary>Contenu d'un fichier de clés ; null, avec la remarque, s'il ne peut pas être lu.</summary>
    private static byte[]? ReadKeys(LinuxPlanContext context, string path)
    {
        const string Path = Root + ".keytabFile";
        var inputs = context.Common.Inputs;
        if (!inputs.IsAvailable)
        {
            context.Common.AddIssue(IssueSeverity.Error, "NTL-LDOM-002", "Le fichier de clés ne peut pas être lu pendant la planification.", Path, path);
        }
        else if (!inputs.FileExists(path))
        {
            context.Common.AddIssue(IssueSeverity.Error, "NTL-LDOM-003", $"Fichier de clés introuvable : {ShortText.Path(path, 70)}", Path);
        }
        else if (inputs.GetFileSize(path) > KerberosKeytab.MaxFileSizeBytes || inputs.TryReadBytes(path) is not { } bytes)
        {
            context.Common.AddIssue(IssueSeverity.Error, "NTL-LDOM-004", $"Fichier de clés illisible : {ShortText.Path(path, 70)}", Path);
        }
        else
        {
            return bytes;
        }

        return null;
    }

    private static string? Label(string? hostName) => hostName?.Trim() is { Length: > 0 } name && !LinuxAccounts.HasToken(name) ? name.Split('.')[0] : null;

    /// <summary>Arguments de <c>ntl_domain</c>, sans secret.</summary>
    private static IEnumerable<string> Settings(LinuxPlanContext context, string domain, string? netbios)
    {
        var options = context.Options.Domain;
        yield return "domain=" + domain;
        yield return "client=" + (options.Client == LinuxDomainClient.Winbind ? "winbind" : "sssd");
        yield return "method=" + options.Method switch { LinuxDomainMethod.OneTimePassword => "oneTimePassword", LinuxDomainMethod.Keytab => "keytab", _ => "account" };
        foreach (var (name, value) in new[]
        {
            ("netbios", netbios), ("server", options.Server), ("unit", options.OrganizationalUnit),
            ("path", SambaPath(options.OrganizationalUnit)), ("account", options.Method == LinuxDomainMethod.Account ? Login(options.Account, domain, netbios) : null),
            ("host", context.Options.Identity.HostName), ("home", options.HomeFolder), ("shell", options.Shell),
        })
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                yield return $"{name}={value.Trim()}";
            }
        }

        foreach (var (name, value) in new[]
        {
            ("short", options.ShortNames), ("homes", options.CreateHomes), ("offline", options.OfflineLogin), ("directoryIds", options.DirectoryIds),
            ("gpo", options.GroupPolicyAccess), ("dynamicDns", options.DynamicDns), ("keep", options.KeepPassword), ("passwordless", options.PasswordlessSudo),
            ("time", options.TimeFromDomain && context.Options.Identity.TimeServers.Count == 0), ("local", LinuxNetworkModule.IsLocalDomain(context.Options)),
        })
        {
            if (value)
            {
                yield return name + "=1";
            }
        }

        foreach (var setting in CommonSettings(context, domain, netbios))
        {
            yield return setting;
        }
    }

    /// <summary>Fin des arguments, la même pour tous les annuaires.</summary>
    private static IEnumerable<string> CommonSettings(LinuxPlanContext context, string domain, string? netbios)
    {
        var options = context.Options.Domain;
        yield return string.Create(CultureInfo.InvariantCulture, $"retries={Math.Clamp(options.RetryCount, 1, 100)}");
        yield return string.Create(CultureInfo.InvariantCulture, $"delay={Math.Clamp(options.RetryDelaySeconds, 0, 3600)}");
        foreach (var (name, list) in new[] { ("allow", options.Allow), ("admin", options.Administrators) })
        {
            foreach (var member in list.Select(m => LinuxDomainMember.Parse(m, domain, netbios)).OfType<LinuxDomainMember>())
            {
                yield return $"{name}={(member.IsGroup ? "group" : "user")}:{member.Name}{(member.Domain is null ? string.Empty : "@" + member.Domain)}";
            }
        }

        foreach (var line in options.ExtraLines.SelectMany(l => l.ReplaceLineEndings("\n").Split('\n')).Where(l => !string.IsNullOrWhiteSpace(l)))
        {
            yield return "line=" + line;
        }

        foreach (var argument in LinuxArguments.Split(options.JoinArguments) ?? [])
        {
            yield return "join=" + argument;
        }

        if (options.DnsServers.Any(s => !string.IsNullOrWhiteSpace(s)))
        {
            // Ceux du domaine d'abord : le réseau du preset garde les siens après eux.
            foreach (var server in options.DnsServers.Concat(context.Options.Network.DnsServers).Select(s => s.Trim()).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal))
            {
                yield return "dns=" + server;
            }

            foreach (var search in new[] { domain }.Concat(context.Options.Network.SearchDomains).Select(s => s.Trim()).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                yield return "search=" + search;
            }
        }
    }

    /// <summary>Compte au format de Kerberos : nom seul, ou <c>nom@DOMAINE</c> pour un autre domaine.</summary>
    private static string? Login(string? account, string domain, string? netbios)
    {
        var text = account?.Trim() ?? string.Empty;
        var (name, other) = text.IndexOf('\\', StringComparison.Ordinal) is var slash and >= 0
            ? (text[(slash + 1)..], text[..slash])
            : text.LastIndexOf('@') is var at and >= 0 ? (text[..at], text[(at + 1)..]) : (text, string.Empty);
        var isJoined = other.Length == 0 || other.Equals(domain, StringComparison.OrdinalIgnoreCase) || other.Equals(domain.Split('.')[0], StringComparison.OrdinalIgnoreCase)
            || other.Equals(netbios?.Trim(), StringComparison.OrdinalIgnoreCase);
        return isJoined ? name : $"{name}@{other.ToUpperInvariant()}";
    }

    /// <summary>Unité au format de Samba, de la plus haute à la plus basse (<c>Postes/Linux</c>) ; null si elle passe par un conteneur.</summary>
    internal static string? SambaPath(string? unit)
    {
        if (string.IsNullOrWhiteSpace(unit) || UnattendValidation.CheckOrganizationalUnit(unit.Trim()) is not null)
        {
            return null;
        }

        var parts = UnattendValidation.SplitDistinguishedName(unit.Trim())!.Where(p => !p.Type.Equals("DC", StringComparison.OrdinalIgnoreCase)).ToList();
        return parts.All(p => p.Type.Equals("OU", StringComparison.OrdinalIgnoreCase))
            ? string.Join('/', parts.Select(p => p.Value.Replace("/", "\\/", StringComparison.Ordinal)).Reverse())
            : null;
    }

    private static List<string> Lines(LinuxDomainOptions options, string domain)
    {
        var lines = new List<string> { $"{domain} ({(options.Client == LinuxDomainClient.Winbind ? "winbind" : "SSSD")})" };
        Add("Unité : ", options.OrganizationalUnit is { Length: > 0 } unit ? [unit] : []);
        Add("Sessions : ", options.Allow);
        Add("Administrateurs : ", options.Administrators);
        return lines;

        void Add(string label, IReadOnlyCollection<string> values)
        {
            if (values.Count > 0)
            {
                lines.Add(label + string.Join(", ", values));
            }
        }
    }

    private static void CheckDomain(LinuxCheckContext context, LinuxDomainOptions domain)
    {
        var name = domain.Domain.Trim().TrimEnd('.');
        if (name.Length == 0 && domain.Directory == LinuxDirectory.Ldap && (LinuxLdapDirectory.Domain(domain) is not null || LinuxLdapDirectory.IsComplete(domain)))
        {
            // La base de recherche le donne, ou rien ne le demande.
        }
        else if (name.Length == 0)
        {
            context.Error("NTL-LDOM-101", Root + ".domain", "Nom du domaine manquant.");
        }
        else if (UnattendValidation.CheckDomainName(name) is { } problem)
        {
            context.Error("NTL-LDOM-102", Root + ".domain", "Nom de domaine invalide.", problem);
        }
        else if (!name.Contains('.', StringComparison.Ordinal))
        {
            context.Warn("NTL-LDOM-103", Root + ".domain", "Domaine sur un seul niveau : le nom DNS complet est attendu.");
        }

        if (domain.Directory == LinuxDirectory.ActiveDirectory)
        {
            CheckActiveDirectory(context, domain, name);
        }

        if (domain.Directory != LinuxDirectory.Ldap && domain.Server?.Trim() is { Length: > 0 } server)
        {
            CheckServer(context, server, domain.Directory == LinuxDirectory.FreeIpa ? "Serveur" : "Contrôleur", Root + ".server");
        }

        for (var i = 0; i < domain.DnsServers.Count; i++)
        {
            if (!LinuxNetworkAddress.IsIp(domain.DnsServers[i].Trim()))
            {
                context.Error("NTL-LDOM-108", PresetPath.Index(Root + ".dnsServers", i), $"Serveur DNS invalide : {domain.DnsServers[i]}", "Une adresse IP est attendue.");
            }
        }
    }

    private static void CheckServer(LinuxCheckContext context, string server, string kind, string path)
    {
        if (LinuxNetworkAddress.IsIp(server))
        {
            context.Warn("NTL-LDOM-107", path, kind + " donné par son adresse : Kerberos attend son nom complet.");
        }
        else if (UnattendValidation.CheckDomainName(server) is { } bad)
        {
            context.Error("NTL-LDOM-102", path, $"Nom de {kind.ToLowerInvariant()} invalide : {ShortText.Cut(server, 60)}", bad);
        }
    }

    private static void CheckActiveDirectory(LinuxCheckContext context, LinuxDomainOptions domain, string name)
    {
        if (domain.NetbiosDomain?.Trim() is { Length: > 0 } netbios && UnattendValidation.CheckWorkgroupName(netbios) is not null)
        {
            context.Error("NTL-LDOM-104", Root + ".netbiosDomain", $"Nom court « {netbios} » impossible : 15 caractères au plus.");
        }

        if (domain.OrganizationalUnit?.Trim() is { Length: > 0 } unit)
        {
            if (UnattendValidation.CheckOrganizationalUnit(unit) is { } refused)
            {
                context.Error("NTL-LDOM-105", Root + ".organizationalUnit", "Unité d'organisation invalide.", refused);
            }
            else if (domain.Method != LinuxDomainMethod.Account)
            {
                context.Warn("NTL-LDOM-106", Root + ".organizationalUnit", "Unité sans effet : le compte de l'ordinateur existe déjà.");
            }
            else if (name.Length > 0 && !string.Equals(UnattendValidation.DomainFromDistinguishedName(unit), name, StringComparison.OrdinalIgnoreCase))
            {
                context.Warn("NTL-LDOM-106", Root + ".organizationalUnit", $"Unité d'un autre domaine que {name}.");
            }
        }
    }

    private static void CheckMethod(LinuxCheckContext context, LinuxDomainOptions domain)
    {
        switch (domain.Method)
        {
            case LinuxDomainMethod.Account:
                if (string.IsNullOrWhiteSpace(domain.Account) || Login(domain.Account, domain.Domain, domain.NetbiosDomain) is "" or ['@', ..])
                {
                    context.Error("NTL-LDOM-109", Root + ".account", "Compte de jonction manquant.");
                }

                if (domain.Password is null || domain.Password.IsEmpty)
                {
                    context.Error("NTL-LDOM-110", Root + ".password", "Mot de passe du compte de jonction manquant.");
                }

                break;

            case LinuxDomainMethod.OneTimePassword when domain.Directory == LinuxDirectory.FreeIpa && (domain.Password is null || domain.Password.IsEmpty):
                context.Error("NTL-LDOM-110", Root + ".password", "Mot de passe à usage unique manquant.");
                break;

            case LinuxDomainMethod.OneTimePassword when domain.Password is null || domain.Password.IsEmpty:
                context.Info("NTL-LDOM-111", Root + ".password", "Sans mot de passe : le compte de l'ordinateur doit être réinitialisé dans l'annuaire.");
                break;

            case LinuxDomainMethod.Keytab when string.IsNullOrWhiteSpace(domain.KeytabFile):
                context.Error("NTL-LDOM-112", Root + ".keytabFile", "Fichier de clés manquant.");
                break;
        }

        if (domain is { Directory: LinuxDirectory.ActiveDirectory, Method: LinuxDomainMethod.OneTimePassword, Client: LinuxDomainClient.Winbind })
        {
            context.Warn("NTL-LDOM-124", Root + ".client", "Winbind ne démarre pas avec un mot de passe à usage unique : employez SSSD.");
        }

        // FreeIPA inscrit aussi le poste qui a déjà ses clés.
        if (domain is { Directory: LinuxDirectory.ActiveDirectory, Method: LinuxDomainMethod.Keytab } || domain.When == LinuxDomainTime.FirstBoot || context.Image is not { } image)
        {
            return;
        }

        if (domain.When == LinuxDomainTime.Build && !image.HasRoot)
        {
            context.Warn("NTL-LDOM-113", Root + ".when", "Jonction à la fin de l'installation : cette image n'a pas de système à modifier.", domain.Method == LinuxDomainMethod.Keytab ? "Les clés de l'ordinateur sont alors sur le support." : "Le mot de passe du compte est alors sur le support.");
        }
        else if (domain.When == LinuxDomainTime.Install && image.HasRoot && image.Installer == LinuxInstaller.None)
        {
            context.Warn("NTL-LDOM-113", Root + ".when", "Jonction au premier démarrage : cette image n'a pas d'installeur.");
        }
    }

    private static void CheckComputer(LinuxCheckContext context, LinuxDomainOptions domain)
    {
        const string Path = "linux.identity.hostName";
        var name = context.Options.Identity.HostName?.Trim();
        var isSingle = domain.Method == LinuxDomainMethod.Keytab || domain.When == LinuxDomainTime.Build;
        if (string.IsNullOrEmpty(name))
        {
            if (isSingle)
            {
                context.Error("NTL-LDOM-120", Path, "Nom de l'ordinateur manquant : son compte ne vaut que pour lui.");
            }
            else if (context.Options.Install.Enabled || context.Image is { HasRoot: true, Installer: LinuxInstaller.None })
            {
                context.Warn("NTL-LDOM-121", Path, "Sans nom choisi, tous les postes prennent le même compte dans l'annuaire.");
            }

            return;
        }

        if (LinuxAccounts.HasToken(name) && isSingle)
        {
            context.Error("NTL-LDOM-120", Path, "Nom fixe nécessaire : le compte de l'ordinateur ne vaut que pour lui.");
        }
        else if (domain.When == LinuxDomainTime.Install && domain.Method != LinuxDomainMethod.Keytab && name.Contains("{RAND", StringComparison.OrdinalIgnoreCase))
        {
            context.Warn("NTL-LDOM-122", Path, "Nom tiré au hasard une seconde fois au premier démarrage : joignez le domaine à ce moment.");
        }

        if (domain.Directory == LinuxDirectory.ActiveDirectory && ShortNameLength(name) is > MaxComputerName and var length)
        {
            context.Warn("NTL-LDOM-123", Path, $"Nom de {length} caractères : l'annuaire n'en garde que {MaxComputerName}.");
        }
    }

    private static void CheckMembers(LinuxCheckContext context, LinuxDomainOptions domain, List<string> members, string path)
    {
        for (var i = 0; i < members.Count; i++)
        {
            if (LinuxDomainMember.Parse(members[i], domain.Directory == LinuxDirectory.Ldap ? LinuxLdapDirectory.Domain(domain) : domain.Domain, domain.NetbiosDomain) is null)
            {
                context.Error("NTL-LDOM-114", PresetPath.Index(path, i), $"Nom impossible dans l'annuaire : « {ShortText.Cut(members[i], 60)} »", "Formes acceptées : dupont, @groupe, DOMAINE\\nom.");
            }
        }
    }
}

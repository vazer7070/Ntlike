using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Network;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Security;

/// <summary>Pare-feu, SSH, certificats, SELinux et AppArmor (<c>linux.security</c>).</summary>
public sealed partial class LinuxSecurityModule : LinuxModule
{
    public override string Section => "security";

    public override IEnumerable<string> Describe(LinuxOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var security = options.Security;
        if (HasFirewall(security.Firewall))
        {
            yield return security.Firewall.Enabled switch
            {
                true => "pare-feu actif",
                false => "pare-feu arrêté",
                _ => security.Firewall.Rules.Count == 1 ? "1 règle de pare-feu" : $"{security.Firewall.Rules.Count} règles de pare-feu",
            };
        }

        if (HasSsh(security.Ssh))
        {
            yield return security.Ssh.Enabled == false ? "SSH arrêté" : "SSH";
        }

        if (security.Authorities.Count > 0)
        {
            yield return security.Authorities.Count == 1 ? "1 autorité de certification" : $"{security.Authorities.Count} autorités de certification";
        }

        if (security.AccessControl != LinuxAccessControl.Unchanged)
        {
            yield return "SELinux ou AppArmor";
        }
    }

    public override void Check(LinuxCheckContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var security = context.Options.Security;
        CheckFirewall(context, security);
        CheckSsh(context, security.Ssh);
        for (var i = 0; i < security.Authorities.Count; i++)
        {
            if (WinPath.GetExtension(security.Authorities[i].Trim()).ToLowerInvariant() is ".p12" or ".pfx" or ".key")
            {
                context.Error("NTL-LSEC-120", $"linux.security.authorities[{i}]", "Fichier avec une clé privée : seul le certificat est attendu.", "Formats lus : PEM, DER, PKCS #7 (.crt, .cer, .pem, .der, .p7b).");
            }
        }
    }

    public override void PlanMedia(LinuxMediaContent content, LinuxPlanContext context)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(context);

        // Un paramètre inconnu du noyau est sans effet : les deux conviennent quand la famille est inconnue.
        string[] parameters = context.Image.Family switch
        {
            LinuxFamily.RedHat => ["selinux=0"],
            LinuxFamily.Debian => ["apparmor=0"],
            _ => ["selinux=0", "apparmor=0"],
        };
        switch (context.Options.Security.AccessControl)
        {
            case LinuxAccessControl.Disabled:
                content.InstalledKernelParameters.AddRange(parameters);
                break;
            case LinuxAccessControl.Enforcing or LinuxAccessControl.Permissive:
                content.RemovedInstalledKernelParameters.AddRange(["selinux=0", "apparmor=0", "enforcing=0"]);
                break;
        }
    }

    public override IEnumerable<LinuxStep> Plan(LinuxPlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var security = context.Options.Security;

        // Avant les logiciels, qui téléchargent parfois d'un serveur signé par ces autorités.
        if (security.Authorities.Where(a => !string.IsNullOrWhiteSpace(a)).ToList() is { Count: > 0 } authorities)
        {
            var inputs = authorities.Select((path, i) => new LinuxInput($"autorite-{i + 1}", context.HostPath(path.Trim()))).ToList();
            yield return new LinuxStep
            {
                Name = "security-authorities",
                Title = "Autorités de certification",
                Stage = LinuxStage.Start,
                Body = "ntl_authorities " + string.Join(' ', inputs.Select((input, i) => $"{input.Name} {LinuxShell.Quote(WinPath.GetFileNameWithoutExtension(authorities[i].Trim()))}")),
                Lines = authorities.Select(WinPath.GetFileName).ToList(),
                Inputs = inputs,
            };
        }

        if (HasSsh(security.Ssh))
        {
            yield return Ssh(security.Ssh);
        }

        if (HasFirewall(security.Firewall))
        {
            yield return Firewall(security.Firewall);
        }

        if (security.AccessControl != LinuxAccessControl.Unchanged)
        {
            yield return new LinuxStep
            {
                Name = "security-access",
                Title = "SELinux et AppArmor",
                Stage = LinuxStage.Network,
                Body = "ntl_access_control " + security.AccessControl.ToString().ToLowerInvariant(),
                Lines =
                [
                    security.AccessControl switch
                    {
                        LinuxAccessControl.Enforcing => "bloque",
                        LinuxAccessControl.Permissive => "signale sans bloquer",
                        _ => "désactivé",
                    },
                ],
            };
        }
    }

    private static bool HasSsh(LinuxSshOptions ssh) =>
        ssh.Enabled is not null || ssh.Port is not null || ssh.PasswordAuthentication is not null || ssh.RootLogin is not null || ssh.Allow.Count > 0;

    private static bool HasFirewall(LinuxFirewallOptions firewall) => firewall.Enabled is not null || firewall.Rules.Count > 0;

    private static LinuxStep Ssh(LinuxSshOptions ssh)
    {
        string[] arguments =
        [
            "enabled=" + (ssh.Enabled switch { true => "1", false => "0", _ => string.Empty }),
            "port=" + ssh.Port?.ToString(CultureInfo.InvariantCulture),
            "password=" + YesNo(ssh.PasswordAuthentication),
            "root=" + YesNo(ssh.RootLogin),
            .. ssh.Allow.Select(a => a.Trim()).Where(a => a.Length > 0).Select(a => "allow=" + a),
        ];
        var lines = new List<string>();
        void Add(bool? value, string yes, string no)
        {
            if (value is { } known)
            {
                lines.Add(known ? yes : no);
            }
        }

        Add(ssh.Enabled, "démarré", "arrêté");
        if (ssh.Port is { } port)
        {
            lines.Add(FormattableString.Invariant($"port {port}"));
        }

        Add(ssh.PasswordAuthentication, "mots de passe acceptés", "mots de passe refusés");
        Add(ssh.RootLogin, "root accepté", "root refusé");
        lines.AddRange(ssh.Allow);
        return new LinuxStep
        {
            Name = "security-ssh",
            Title = "Serveur SSH",
            Stage = LinuxStage.Network,
            Body = "ntl_ssh " + string.Join(' ', arguments.Select(LinuxShell.Quote)),
            Lines = lines,
        };
    }

    private static string YesNo(bool? value) => value switch { true => "yes", false => "no", _ => string.Empty };

    private static LinuxStep Firewall(LinuxFirewallOptions firewall)
    {
        var enabled = firewall.Enabled switch { true => "1", false => "0", _ => string.Empty };
        var body = new StringBuilder($"ntl_firewall_begin {LinuxShell.Quote(enabled)} {(firewall.BlockIncoming ? 1 : 0)}\n");

        // Les refus d'abord : ufw et nftables appliquent la première règle qui convient, firewalld les refus avant tout.
        var rules = firewall.Rules.OrderByDescending(r => r.Block).ToList();
        foreach (var rule in rules)
        {
            body.Append("ntl_firewall_rule ").AppendJoin(' ', new[] { rule.Port.Trim(), rule.Protocol?.Trim().ToLowerInvariant(), rule.Source?.Trim(), rule.Block ? "1" : "0" }.Select(LinuxShell.Quote)).Append('\n');
        }

        IEnumerable<string> state = firewall.Enabled switch
        {
            true => [firewall.BlockIncoming ? "actif, refuse ce qui arrive sans règle" : "actif"],
            false => ["arrêté"],
            _ => [],
        };
        return new LinuxStep
        {
            Name = "security-firewall",
            Title = "Pare-feu",
            Stage = LinuxStage.Network,
            Body = body.Append("ntl_firewall_end").ToString(),
            Lines = [.. state, .. rules.Select(Describe)],
        };
    }

    private static string Describe(LinuxFirewallRule rule) =>
        $"{(rule.Block ? "refuse" : "autorise")} {rule.Port}{(string.IsNullOrWhiteSpace(rule.Protocol) ? string.Empty : "/" + rule.Protocol.Trim())}{(string.IsNullOrWhiteSpace(rule.Source) ? string.Empty : " depuis " + rule.Source.Trim())}";

    private static void CheckFirewall(LinuxCheckContext context, LinuxSecurityOptions security)
    {
        var firewall = security.Firewall;
        for (var i = 0; i < firewall.Rules.Count; i++)
        {
            var rule = firewall.Rules[i];
            var path = $"linux.security.firewall.rules[{i}]";
            var port = rule.Port.Trim();
            if (Range().Match(port) is { Success: true } range)
            {
                var first = Number(range.Groups[1].Value);
                var last = range.Groups[2].Success ? Number(range.Groups[2].Value) : first;
                if (first is < 1 or > 65535 || last > 65535 || last < first)
                {
                    context.Error("NTL-LSEC-101", path + ".port", $"Port invalide : {port}");
                }
            }
            else if (!Service().IsMatch(port))
            {
                context.Error("NTL-LSEC-101", path + ".port", $"Port invalide : {port}", "Port (22), plage (6000-6010) ou service (ssh).");
            }

            if (rule.Protocol?.Trim().ToLowerInvariant() is not (null or "" or "tcp" or "udp" or "sctp"))
            {
                context.Error("NTL-LSEC-102", path + ".protocol", $"Protocole inconnu : {rule.Protocol}");
            }

            if (rule.Source?.Trim() is { Length: > 0 } source && !LinuxNetworkAddress.IsIp(source) && !LinuxNetworkAddress.IsPrefix(source))
            {
                context.Error("NTL-LSEC-103", path + ".source", $"Origine invalide : {source}", "Exemple : 192.168.1.0/24");
            }
        }

        if (firewall is { Enabled: false, Rules.Count: > 0 })
        {
            context.Info("NTL-LSEC-104", "linux.security.firewall.rules", "Règles sans effet : le pare-feu est arrêté.");
        }

        var sshPort = security.Ssh.Port ?? 22;
        if (firewall is { Enabled: true, BlockIncoming: true } && security.Ssh.Enabled == true && !firewall.Rules.Any(r => !r.Block && Opens(r.Port.Trim(), sshPort)))
        {
            context.Warn("NTL-LSEC-105", "linux.security.firewall.rules", $"SSH injoignable : aucune règle n'ouvre le port {sshPort}.");
        }
    }

    private static bool Opens(string port, int wanted) => Range().Match(port) is { Success: true } range
        ? Number(range.Groups[1].Value) <= wanted && wanted <= Number(range.Groups[2].Success ? range.Groups[2].Value : range.Groups[1].Value)
        : wanted == 22 && port.Equals("ssh", StringComparison.OrdinalIgnoreCase);

    private static int Number(string text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : int.MaxValue;

    private static void CheckSsh(LinuxCheckContext context, LinuxSshOptions ssh)
    {
        if (ssh.Port is < 1 or > 65535)
        {
            context.Error("NTL-LSEC-110", "linux.security.ssh.port", "Port SSH hors de 1 à 65535.");
        }

        for (var i = 0; i < ssh.Allow.Count; i++)
        {
            if (!Account().IsMatch(ssh.Allow[i].Trim()))
            {
                context.Error("NTL-LSEC-111", $"linux.security.ssh.allow[{i}]", $"Utilisateur ou groupe invalide : {ssh.Allow[i]}", "sshd n'accepte ni espace ni guillemet dans un nom ; ? remplace un caractère.");
            }
        }

        var identity = context.Options.Identity;
        var isRootOpen = identity.RootSshKeys.Count > 0 && ssh.RootLogin != false;
        if (ssh is { PasswordAuthentication: false, Enabled: not false } && !isRootOpen && identity.Accounts.All(a => a.SshKeys.Count == 0))
        {
            context.Warn("NTL-LSEC-112", "linux.security.ssh.passwordAuthentication", "SSH sans mot de passe, et aucun compte n'a de clé.");
        }
    }

    [GeneratedRegex(@"^(\d+)(?:-(\d+))?$")]
    private static partial Regex Range();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9 _.+-]*$")]
    private static partial Regex Service();

    [GeneratedRegex(@"^@?[^\s'""@,\\#]+(@[^\s'""@,\\#]+)?$")]
    private static partial Regex Account();
}
